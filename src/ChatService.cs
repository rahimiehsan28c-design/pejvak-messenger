using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Hallway
{
    /// <summary>
    /// The app's brain: people, conversations, delivery, offline queue, groups, channels, saved messages,
    /// search and file transfers. All state is touched on one thread (the UI thread); network callbacks
    /// are marshalled via post().
    /// </summary>
    public partial class ChatService
    {
        class Pending
        {
            public string PeerId, ConvId, MsgId, Frame;
            public long Created;
        }

        /// Messages shown when a chat opens (kept small so switching chats is quick), and how many more
        /// "Show earlier messages" adds each time.
        public const int FirstPage = 30;
        public const int PageSize = 100;

        /// Network ports; tests use their own so they never reach a real Hallway on this network.
        public int UdpPort = NetCore.DefaultUdpPort;
        public int TcpBasePort = NetCore.DefaultTcpPort;
        /// Tests only: simulate a PC that broadcasts can't reach.
        public bool NoUdp;
        /// Tests: adjust the network layer before it starts.
        public Action<NetCore> ConfigureNet;
        /// Addresses/ranges from networks.txt next to Hallway.exe (set once by IT for the whole office).
        public List<string> SharedTargets = new List<string>();
        readonly Dictionary<string, DateTime> introAttempts = new Dictionary<string, DateTime>();
        DateTime lastSweep;

        public readonly Store Store;
        public Settings Settings { get; private set; }
        public NetCore Net { get; private set; }
        public readonly ObservableCollection<Conversation> Conversations = new ObservableCollection<Conversation>();
        public Conversation Everyone { get; private set; }
        public Conversation Saved { get; private set; }
        public Conversation ActiveConversation { get; set; }
        public bool AppActive { get; set; }

        public event Action<Conversation, ChatMessage> Notify;
        public event Action PeersChanged;
        public event Action ProfileChanged;

        readonly Action<Action> post;
        readonly Dictionary<string, Peer> peers = new Dictionary<string, Peer>();
        readonly Dictionary<string, Conversation> convs = new Dictionary<string, Conversation>();
        readonly Dictionary<string, ChatMessage> outgoingFiles = new Dictionary<string, ChatMessage>();
        readonly Dictionary<string, ChatMessage> incomingFiles = new Dictionary<string, ChatMessage>();
        readonly ConcurrentDictionary<string, IncomingFile> acceptedFiles = new ConcurrentDictionary<string, IncomingFile>();
        readonly Dictionary<string, CancellationTokenSource> transfers = new Dictionary<string, CancellationTokenSource>();
        readonly HashSet<string> seen = new HashSet<string>();
        readonly Queue<string> seenOrder = new Queue<string>();
        readonly HashSet<string> flushing = new HashSet<string>();
        readonly HashSet<string> leftChannels = new HashSet<string>();
        readonly Dictionary<string, DateTime> lastTyping = new Dictionary<string, DateTime>();
        List<Pending> pending = new List<Pending>();
        Timer timer;
        DateTime lastAnnounce;
        bool autoAway, stopped;

        public ChatService(Store store, Action<Action> post)
        {
            Store = store;
            this.post = post;
            Gifs = new GifLibrary(store);
        }

        public readonly GifLibrary Gifs;

        /// Sends a GIF from the library.
        public ChatMessage SendGif(Conversation c, SavedGif g)
        {
            Gifs.Used(g);
            return SendFile(c, g.Path, null, g.Name);
        }

        public string MyId { get { return Settings.Id; } }
        public IEnumerable<Peer> KnownPeers { get { return peers.Values; } }
        public IEnumerable<Peer> OnlinePeers
        {
            get { return peers.Values.Where(p => p.Online).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase); }
        }
        public int OnlineCount { get { return peers.Values.Count(p => p.Online); } }
        public int PendingCount { get { return pending.Count; } }

        void Post(Action a) { post(() => { if (!stopped) a(); }); }

        // ================================================================ lifecycle

        public void Load()
        {
            Settings = Store.LoadSettings();
            Dates.Persian = Dates.IsPersian(Settings.DateStyle);
            ChatMessage.SelfId = Settings.Id;
            Everyone = new Conversation { Id = "everyone", Kind = ConvKind.Everyone };
            AddConv(Everyone);
            Saved = new Conversation { Id = "saved", Kind = ConvKind.Saved };
            AddConv(Saved);

            foreach (var d in Store.LoadList("contacts.json"))
            {
                var id = Json.Str(d, "id");
                if (!Util.ValidId(id) || id == MyId || peers.ContainsKey(id)) continue;
                var p = new Peer
                {
                    Id = id,
                    Name = Json.Str(d, "name") ?? "Unknown",
                    Host = Json.Str(d, "host") ?? "",
                    User = Json.Str(d, "user") ?? "",
                    LastSeen = Util.FromUnixMs(Json.Long(d, "seen", 0)),
                };
                if ((DateTime.UtcNow - p.LastSeen).TotalDays > 90) continue;
                // Remember where they were, so PCs on other subnets can be reached again after a restart.
                IPAddress ip;
                int port = (int)Json.Long(d, "port", 0);
                if (Util.TryParseIPv4(Json.Str(d, "ip"), out ip) && port > 0 && port <= 65535) { p.Address = ip; p.Port = port; }
                var saved = Json.List(d, "ips");
                if (saved != null) foreach (var o in saved) { IPAddress a; if (Util.TryParseIPv4(o as string, out a) && !p.Advertised.Contains(a)) p.Advertised.Add(a); }
                var av = Json.Str(d, "av");
                if (IsHash(av) && File.Exists(AvatarFile(id, av))) { p.AvatarHash = av; p.AvatarPath = AvatarFile(id, av); }
                peers[id] = p;
                PersonConv(p);
            }

            foreach (var d in Store.LoadList("groups.json"))
            {
                var id = Json.Str(d, "id");
                if (!Util.ValidId(id) || convs.ContainsKey(id)) continue;
                bool channel = Json.Str(d, "kind") == "channel";
                var c = new Conversation { Id = id, Kind = channel ? ConvKind.Channel : ConvKind.Group, GroupName = Json.Str(d, "name") ?? "Group" };
                ParseMembers(Json.List(d, "members"), c.Members, c.MemberNames);
                if (channel)
                {
                    ParseMembers(Json.List(d, "admins"), c.Admins, c.MemberNames);
                    c.Audience = Json.Str(d, "audience");
                    c.Closed = Json.Bool(d, "closed");
                    var unsub = Json.List(d, "unsub");
                    if (unsub != null) foreach (var o in unsub) { var s = o as string; if (Util.ValidId(s)) c.Unsubscribed.Add(s); }
                    c.IsAdmin = c.Admins.Contains(MyId);
                }
                AddConv(c);
                UpdateGroupSummary(c);
            }

            LoadPins();

            foreach (var d in Store.LoadList("left.json"))
            {
                var id = Json.Str(d, "id");
                if (Util.ValidId(id)) leftChannels.Add(id);
            }

            try
            {
                var shared = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "networks.txt");
                if (File.Exists(shared))
                {
                    foreach (var line in File.ReadAllLines(shared))
                    {
                        var s = line.Split('#')[0].Trim();
                        if (s.Length > 0 && Util.IsValidTarget(s)) SharedTargets.Add(s);
                    }
                }
            }
            catch { }

            long cutoff = Util.UnixMs(DateTime.UtcNow.AddDays(-7));
            foreach (var d in Store.LoadList("pending.json"))
            {
                var p = new Pending
                {
                    PeerId = Json.Str(d, "peer"), ConvId = Json.Str(d, "conv"), MsgId = Json.Str(d, "msg"),
                    Frame = Json.Str(d, "frame"), Created = Json.Long(d, "created", 0)
                };
                if (p.PeerId != null && p.Frame != null && p.Created > cutoff) pending.Add(p);
            }
        }

        public void Start()
        {
            Net = new NetCore(MyId, UdpPort, TcpBasePort);
            Net.NoUdp = NoUdp;
            if (ConfigureNet != null) ConfigureNet(Net);
            Net.PresenceProvider = MyPresence;
            Net.ExtraTargets = () => (Settings.ExtraAddresses ?? new List<string>()).Concat(SharedTargets).Distinct().ToArray();
            Net.UnicastTargets = RemotePeerAddresses;
            Net.PresenceReceived = (d, a) => Post(() => OnPresence(d, a));
            Net.FrameReceived = (d, a) => Post(() => OnFrame(d, a));
            Net.IncomingFileResolver = ResolveIncoming;
            Net.IncomingFileProgress = (x, done, total) => Post(() => OnIncomingProgress(x, done, total));
            Net.IncomingFileCompleted = (x, ok, err) => Post(() => OnIncomingDone(x, ok, err));
            Net.NetworkChanged = () => Post(() => { Announce("hello"); Sweep(); });
            Net.ScreenWatchRequested = OnScreenWatch;
            Net.UpdateRequested = (s, what) => { var u = Updates; if (u != null) u.Serve(s, what); else NetCore.SendRefused(s); };
            Net.ConnectFailed = (a, err) => Post(() => OnConnectFailed(a, err));
            Net.Start();
            Announce("hello");
            Sweep();
            timer = new Timer(_ => Post(Tick), null, 1000, 1000);
        }

        /// PCs on other subnets we've talked to recently: they get heartbeats directly.
        IEnumerable<IPAddress> RemotePeerAddresses()
        {
            var now = DateTime.UtcNow;
            return peers.Values
                .Where(p => p.Address != null && (now - p.LastSeen).TotalDays < 7 && !Net.IsLocal(p.Address))
                .Select(p => p.Address).Distinct().ToList();
        }

        void Sweep()
        {
            lastSweep = DateTime.UtcNow;
            if (Net == null) return;
            Net.Sweep();
            // Also knock directly on remembered PCs from other subnets that aren't online right now.
            foreach (var p in peers.Values.Where(x => !x.Online && x.Address != null && x.Port > 0 && !Net.IsLocal(x.Address)).ToList())
                Net.HelloTcp(p.Address, p.Port);
        }

        /// Tells a newly seen PC about everyone else we can see, so offices split across
        /// subnets join up even if only one PC knows about the other range.
        void SharePeers(Peer to)
        {
            var list = peers.Values
                .Where(p => p.Online && p.Id != to.Id && p.Address != null)
                .Take(256)
                .Select(p => new Dictionary<string, object> { { "ip", p.Address.ToString() }, { "port", p.Port }, { "ips", p.Advertised.Select(a => a.ToString()).ToList() } })
                .ToList();
            if (list.Count == 0) return;
            Send(to.Id, new Dictionary<string, object> { { "t", "peers" }, { "list", list } }, null);
        }

        void OnPeerList(Dictionary<string, object> f)
        {
            var list = Json.List(f, "list");
            if (list == null) return;
            var now = DateTime.UtcNow;
            int n = 0;
            foreach (var o in list)
            {
                if (++n > 256) break;
                var d = o as Dictionary<string, object>;
                IPAddress ip;
                int port = (int)Json.Long(d, "port", 0);
                if (d == null || !Util.TryParseIPv4(Json.Str(d, "ip"), out ip) || port <= 0 || port > 65535) continue;
                if (peers.Values.Any(p => p.Online && ip.Equals(p.Address) && p.Port == port)) continue;
                var key = ip + ":" + port;
                DateTime last;
                if (introAttempts.TryGetValue(key, out last) && (now - last).TotalSeconds < 60) continue;
                introAttempts[key] = now;
                Net.HelloTcp(ip, port);
                // Their own addresses too, in case the one we were told about is a router's.
                var ips = Json.List(d, "ips");
                if (ips != null)
                    foreach (var item in ips.Cast<object>().Take(4))
                    {
                        IPAddress other;
                        if (Util.TryParseIPv4(item as string, out other) && !other.Equals(ip)) Net.HelloTcp(other, port);
                    }
            }
        }

        public void Shutdown()
        {
            if (stopped) return;
            StopShare();
            stopped = true;
            if (timer != null) timer.Dispose();
            foreach (var cts in transfers.Values) { try { cts.Cancel(); } catch { } }
            if (Net != null)
            {
                try { Net.Announce("bye"); } catch { }
                Net.Dispose();
            }
            SaveContacts();
            SavePending();
            Store.SaveSettings(Settings);
        }

        Dictionary<string, object> MyPresence()
        {
            var d = new Dictionary<string, object>
            {
                { "name", Settings.Name }, { "host", Environment.MachineName }, { "user", Environment.UserName },
                { "status", Settings.Status }, { "note", Settings.Note ?? "" }, { "av", Settings.AvatarHash ?? "" }, { "ver", VersionText }
            };
            var offer = Updates != null ? Updates.Offer : null;
            if (offer != null)
            {
                d["upd"] = offer.Info.Version;
                if (offer.Info.Push) d["updnow"] = true;
                d["updfor"] = string.Join(",", offer.Files.Keys.ToArray());
            }
            return d;
        }

        /// Gets new versions from colleagues' computers and passes them on (set by the window).
        public Updater Updates;

        /// Colleagues online now whose computers have a version to pass on.
        public List<UpdateSource> UpdateSources()
        {
            var r = new List<UpdateSource>();
            foreach (var p in peers.Values.Where(x => x.Online && x.UpdateVersion != null && Net != null))
            {
                var at = Candidates(p);
                int port = p.Port;
                Action<string, Action<Dictionary<string, object>, Stream>> get = (what, read) =>
                {
                    Exception problem = null;
                    bool answered = false;
                    foreach (var ip in at)
                    {
                        try { Net.GetUpdate(ip, port, what, (reply, s) => { answered = true; read(reply, s); }); return; }
                        catch (Exception ex) { problem = ex; if (answered) break; }
                    }
                    throw problem ?? new IOException("No address known");
                };
                r.Add(new UpdateSource
                {
                    Id = p.Id, Name = p.Name, Version = p.UpdateVersion, Push = p.UpdatePush, Platforms = p.UpdatePlatforms,
                    Describe = () =>
                    {
                        string[] d = null;
                        get("info", (reply, s) => d = new[] { Json.Str(reply, "json"), Json.Str(reply, "sig") });
                        return d;
                    },
                    Download = (f, to, progress) => get(f.Sha256, (reply, s) =>
                    {
                        var buf = new byte[1 << 16];
                        long left = f.Size;
                        while (left > 0)
                        {
                            int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (n <= 0) throw new IOException("The connection was closed");
                            to.Write(buf, 0, n);
                            left -= n;
                            progress(f.Size - left);
                        }
                    })
                });
            }
            return r;
        }

        /// Tells the network at once that there's a new version here.
        public void AnnounceUpdate() { Announce("here"); }

        // ================================================================ profile photos

        readonly Dictionary<string, DateTime> avatarRequests = new Dictionary<string, DateTime>();

        static bool IsHash(string s)
        {
            return s != null && s.Length == 16 && s.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }

        string AvatarFile(string peerId, string hash) { return Path.Combine(Store.AvatarDir, peerId + "-" + hash + ".jpg"); }

        public string MyAvatarPath
        {
            get
            {
                if (!IsHash(Settings.AvatarHash)) return null;
                var path = Path.Combine(Store.Dir, "avatar-" + Settings.AvatarHash + ".jpg");
                return File.Exists(path) ? path : null;
            }
        }

        /// Sets (image bytes, already cropped and resized) or removes (null) my profile photo.
        public void SetAvatar(byte[] image)
        {
            string keep = null;
            if (image != null)
            {
                if (!Util.LooksLikeImage(image) || image.Length > 256 * 1024) return;
                var hash = Util.ShortHash(image);
                keep = "avatar-" + hash + ".jpg";
                File.WriteAllBytes(Path.Combine(Store.Dir, keep), image);
                Settings.AvatarHash = hash;
            }
            else Settings.AvatarHash = null;
            foreach (var old in Directory.GetFiles(Store.Dir, "avatar-*.jpg"))
                if (!string.Equals(Path.GetFileName(old), keep, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
            Store.SaveSettings(Settings);
            Announce("here");
            RaiseProfileChanged();
        }

        /// Presence told us which photo version a peer has; fetch it if ours is missing or older.
        void CheckAvatar(Peer p, string av)
        {
            if (!IsHash(av))
            {
                if (p.AvatarHash == null) return;
                p.AvatarHash = null;
                p.AvatarPath = null;
                SaveContacts();
                return;
            }
            if (av == p.AvatarHash && p.AvatarPath != null && File.Exists(p.AvatarPath)) return;
            DateTime last;
            if (avatarRequests.TryGetValue(p.Id, out last) && (DateTime.UtcNow - last).TotalSeconds < 60) return;
            avatarRequests[p.Id] = DateTime.UtcNow;
            Send(p.Id, new Dictionary<string, object> { { "t", "avatarreq" } }, null);
        }

        void OnAvatarRequest(Peer p)
        {
            var path = MyAvatarPath;
            if (path == null) return;
            byte[] data;
            try { data = File.ReadAllBytes(path); } catch { return; }
            Send(p.Id, new Dictionary<string, object> { { "t", "avatar" }, { "hash", Settings.AvatarHash }, { "data", Convert.ToBase64String(data) } }, null);
        }

        void OnAvatar(Peer p, Dictionary<string, object> f)
        {
            var hash = Json.Str(f, "hash");
            var b64 = Json.Str(f, "data");
            if (!IsHash(hash) || b64 == null || b64.Length > 400 * 1024) return;
            byte[] data;
            try { data = Convert.FromBase64String(b64); } catch { return; }
            if (!Util.LooksLikeImage(data) || Util.ShortHash(data) != hash) return;
            var path = AvatarFile(p.Id, hash);
            try
            {
                File.WriteAllBytes(path, data);
                foreach (var old in Directory.GetFiles(Store.AvatarDir, p.Id + "-*.jpg"))
                    if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
            }
            catch { return; }
            p.AvatarHash = hash;
            p.AvatarPath = path;
            SaveContacts();
        }

        void Tick()
        {
            var now = DateTime.UtcNow;
            if ((now - lastAnnounce).TotalSeconds >= 8) Announce("here");
            if ((now - lastSweep).TotalSeconds >= 120) Sweep();
            bool changed = false;
            foreach (var p in peers.Values)
                if (p.Online && (now - p.LastSeen).TotalSeconds > 30) { p.Online = false; changed = true; }
            if (changed) OnPeersChanged();
            if ((now - lastRetry).TotalSeconds >= 15)
            {
                // People who are online but couldn't be reached last time: try their queued messages again.
                lastRetry = now;
                foreach (var p in peers.Values.Where(x => x.Online && x.SendFailures > 0).ToList()) FlushPending(p);
            }
            foreach (var c in convs.Values)
                if (c.Typing != null && now > c.TypingUntil) c.Typing = null;
            if (newFile != null && now - newFileAt >= NewFileFor) MarkNewFile(null);
            AutoAwayCheck();
        }

        void AutoAwayCheck()
        {
            double idle = Util.IdleSeconds();
            if (!autoAway && Settings.AutoAway && Settings.Status == "available" && idle > 600)
            {
                autoAway = true;
                ApplyStatus("away");
            }
            else if (autoAway && idle < 3)
            {
                autoAway = false;
                if (Settings.Status == "away") ApplyStatus("available");
            }
        }

        // ================================================================ profile & settings

        public void SetStatus(string status)
        {
            autoAway = false;
            ApplyStatus(status);
        }

        void ApplyStatus(string status)
        {
            Settings.Status = status == "away" || status == "busy" ? status : "available";
            Store.SaveSettings(Settings);
            Announce("here");
            RaiseProfileChanged();
        }

        public void UpdateProfile(string name, string note)
        {
            Settings.Name = Util.Clean(name, 64) ?? Settings.Name;
            Settings.Note = Util.Clean(note, 140) ?? "";
            Store.SaveSettings(Settings);
            Announce("here");
            RaiseProfileChanged();
        }

        public void ApplySettings(string name, string note, string downloadDir, bool sounds, bool popups,
                                  bool autoAwayOn, bool dark, List<string> extra, string fontName, double fontSize)
        {
            Settings.Name = Util.Clean(name, 64) ?? Settings.Name;
            Settings.Note = Util.Clean(note, 140) ?? "";
            Settings.DownloadDir = string.IsNullOrWhiteSpace(downloadDir) ? null : downloadDir.Trim();
            Settings.Sounds = sounds;
            Settings.Popups = popups;
            Settings.AutoAway = autoAwayOn;
            Settings.Dark = dark;
            Settings.ExtraAddresses = extra ?? new List<string>();
            Settings.FontName = string.IsNullOrWhiteSpace(fontName) ? null : fontName;
            Settings.FontSize = fontSize;
            Store.SaveSettings(Settings);
            if (Net != null) Net.InvalidateTargets();
            Announce("hello");
            Sweep();
            RaiseProfileChanged();
        }

        public void SaveSettings() { Store.SaveSettings(Settings); }

        /// "persian" or "western"; every open chat follows straight away.
        public void SetDateStyle(string style)
        {
            Settings.DateStyle = style;
            SaveSettings();
            bool persian = Dates.IsPersian(style);
            if (persian == Dates.Persian) return;
            Dates.Persian = persian;
            foreach (var c in Conversations) foreach (var m in c.Messages) m.RefreshDates();
        }

        /// Files being sent or received right now.
        public bool HasTransfers { get { return transfers.Count > 0; } }

        void Announce(string type)
        {
            lastAnnounce = DateTime.UtcNow;
            if (Net != null) Net.Announce(type);
        }

        void RaiseProfileChanged() { var h = ProfileChanged; if (h != null) h(); }

        public string DownloadDir()
        {
            if (!string.IsNullOrWhiteSpace(Settings.DownloadDir)) return Settings.DownloadDir;
            return DefaultDownloadDir();
        }

        public static string DefaultDownloadDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Pejvak Messenger");
        }

        // ================================================================ peers & presence

        void OnPresence(Dictionary<string, object> d, IPAddress addr)
        {
            var id = Json.Str(d, "id");
            if (!Util.ValidId(id) || id == MyId) return;
            var t = Json.Str(d, "t");
            Peer p;
            peers.TryGetValue(id, out p);
            if (t == "bye")
            {
                if (p != null && p.Online) { p.Online = false; OnPeersChanged(); }
                return;
            }
            int port = (int)Json.Long(d, "port", 0);
            if (port <= 0 || port > 65535) return;

            bool isNew = p == null;
            if (isNew) { p = new Peer { Id = id }; peers[id] = p; }
            string oldName = p.Name, oldHost = p.Host, oldStatus = p.Status;
            p.Name = Util.Clean(Json.Str(d, "name"), 64) ?? "Unknown";
            p.Host = Util.Clean(Json.Str(d, "host"), 64) ?? "";
            p.User = Util.Clean(Json.Str(d, "user"), 64) ?? "";
            p.Status = NormStatus(Json.Str(d, "status"));
            p.Note = Util.Clean(Json.Str(d, "note"), 140) ?? "";
            p.Version = Util.Clean(Json.Str(d, "ver"), 40);
            var upd = Json.Str(d, "upd");
            p.UpdateVersion = UpdateInfo.IsVersion(upd) ? upd : null;
            p.UpdatePush = Json.Bool(d, "updnow");
            p.UpdatePlatforms = (Json.Str(d, "updfor") ?? "").Split(',');
            p.Port = port;
            NoteAddress(p, addr, d);
            p.LastSeen = DateTime.UtcNow;
            PersonConv(p);

            bool cameOnline = !p.Online;
            p.Online = true;
            if (isNew || cameOnline || oldName != p.Name || oldHost != p.Host) SaveContacts();
            if (cameOnline || oldName != p.Name || oldStatus != p.Status) OnPeersChanged(); // the chat list is grouped by status
            if (cameOnline) { FlushPending(p); SharePeers(p); }
            CheckAvatar(p, Json.Str(d, "av"));
            if (t == "hello") SendVia(p, Net.BuildPresence("presence"), Candidates(p), 0, null);
        }

        static string NormStatus(string s) { return s == "away" || s == "busy" ? s : "available"; }

        /// Any frame proves the sender is online and tells us how to reach them.
        Peer PeerFromFrame(Dictionary<string, object> f, IPAddress addr)
        {
            var id = Json.Str(f, "from");
            if (!Util.ValidId(id) || id == MyId) return null;
            int port = (int)Json.Long(f, "port", 0);
            if (port <= 0 || port > 65535) return null;
            Peer p;
            if (!peers.TryGetValue(id, out p))
            {
                p = new Peer { Id = id, Name = Util.Clean(Json.Str(f, "name"), 64) ?? "Unknown" };
                peers[id] = p;
            }
            else
            {
                var n = Util.Clean(Json.Str(f, "name"), 64);
                if (n != null) p.Name = n;
            }
            p.Port = port;
            NoteAddress(p, addr, f);
            p.LastSeen = DateTime.UtcNow;
            PersonConv(p);
            if (!p.Online)
            {
                p.Online = true;
                SaveContacts();
                OnPeersChanged();
                FlushPending(p);
                SharePeers(p);
            }
            return p;
        }

        void OnPeersChanged()
        {
            EndSharesFromOffline();
            Everyone.OnlineCount = OnlineCount;
            foreach (var c in convs.Values)
                if (c.Kind == ConvKind.Group || c.Kind == ConvKind.Channel) UpdateGroupSummary(c);
            var h = PeersChanged;
            if (h != null) h();
        }

        Conversation PersonConv(Peer p)
        {
            Conversation c;
            if (convs.TryGetValue(p.Id, out c)) return c;
            c = new Conversation { Id = p.Id, Kind = ConvKind.Person, Peer = p };
            AddConv(c);
            return c;
        }

        /// Order of the chat list: by section (pinned, online, away, busy, groups, offline), and within one the most
        /// recent message first. Chats with no messages yet come after, by name.
        public static int CompareForList(Conversation x, Conversation y)
        {
            int r = x.Section.CompareTo(y.Section);
            if (r != 0) return r;
            if (x.IsPinned) return x.PinRank.CompareTo(y.PinRank);
            r = y.LastActivity.CompareTo(x.LastActivity);
            if (r != 0) return r;
            return string.Compare(x.Title, y.Title, StringComparison.CurrentCultureIgnoreCase);
        }

        void AddConv(Conversation c)
        {
            convs[c.Id] = c;
            LoadPreview(c);
            if (c.Kind == ConvKind.Person) c.IsBlocked = IsBlocked(c.Id);
            var pinnedList = Settings != null ? Settings.PinnedChats : null;
            c.PinRank = pinnedList != null ? pinnedList.IndexOf(c.Id) : -1;
            c.IsPinned = c.PinRank >= 0;
            Conversations.Add(c);
        }

        void RemoveConv(Conversation c)
        {
            convs.Remove(c.Id);
            Conversations.Remove(c);
            pending.RemoveAll(x => x.ConvId == c.Id);
            SavePending();
            Store.DeleteHistory(c.Id);
            SaveGroups();
        }

        public Conversation FindConversation(string id)
        {
            Conversation c;
            return id != null && convs.TryGetValue(id, out c) ? c : null;
        }

        public Conversation ConversationWith(Peer p) { return PersonConv(p); }

        string NameOf(Conversation c, string id)
        {
            if (id == MyId) return Settings.Name;
            Peer p;
            if (peers.TryGetValue(id, out p)) return p.Name;
            string n;
            if (c != null && c.MemberNames.TryGetValue(id, out n)) return n;
            return "Unknown";
        }

        // ================================================================ incoming frames

        void OnFrame(Dictionary<string, object> f, IPAddress addr)
        {
            var p = PeerFromFrame(f, addr);
            if (p == null) return;
            if (BlockedFrame(p, f)) return;
            switch (Json.Str(f, "t"))
            {
                case "msg": OnMsg(p, f); break;
                case "typing": OnTyping(p, f); break;
                case "group": GroupFromInfo(Json.Obj(f, "group"), p); break;
                case "groupleave": OnGroupLeave(p, f); break;
                case "channel": ChannelFromInfo(Json.Obj(f, "channel"), p); break;
                case "channelleave": OnChannelLeave(p, f); break;
                case "channelclose": OnChannelClose(p, f); break;
                case "fileoffer": OnFileOffer(p, f); break;
                case "fileresp": OnFileResp(p, f); break;
                case "filecancel": OnFileCancel(p, f); break;
                case "peers": OnPeerList(f); break;
                case "avatarreq": OnAvatarRequest(p); break;
                case "avatar": OnAvatar(p, f); break;
                case "buzz": OnBuzz(p); break;
                case "seen": OnSeen(p, f); break;
                case "pin": OnPin(p, f); break;
                case "unsend": OnUnsend(p, f); break;
                case "controlask": OnControlAsk(p, f); break;
                case "controlanswer": OnControlAnswer(p, f); break;
                case "controlstop": OnControlStop(p, f); break;
                case "react": OnReact(p, f); break;
                case "edit": OnEdit(p, f); break;
                case "card": OnCard(p, f); break;
                case "ack": OnAck(p, f); break;
                case "screen": OnScreen(p, f); break;
                case "screenend": OnScreenEnd(p, f); break;
                case "screenask": OnScreenAsk(p, f); break;
                case "screendeny": OnScreenDeny(p, f); break;
            }
        }

        bool MarkSeen(string id)
        {
            if (!seen.Add(id)) return false;
            seenOrder.Enqueue(id);
            if (seenOrder.Count > 5000) seen.Remove(seenOrder.Dequeue());
            return true;
        }

        void OnMsg(Peer p, Dictionary<string, object> f)
        {
            var id = Json.Str(f, "id");
            if (!Util.ValidId(id) || !MarkSeen(id)) return;
            var text = Json.Str(f, "text") ?? "";
            if (text.Length > 20000) text = text.Substring(0, 20000);
            if (text.Trim().Length == 0) return;

            Conversation c;
            var g = Json.Obj(f, "group");
            var ch = Json.Obj(f, "channel");
            if (ch != null) c = ChannelFromInfo(ch, p);
            else if (g != null) c = GroupFromInfo(g, p);
            else if (Json.Bool(f, "everyone")) c = Everyone;
            else c = PersonConv(p);
            if (c == null) return;
            if (c.Kind != ConvKind.Everyone) c.Typing = null;

            var m = new ChatMessage
            {
                Id = id, ConvId = c.Id, Kind = "text", FromId = p.Id, FromName = p.Name,
                Text = text, Time = DateTime.Now, Mine = false,
                Forwarded = Util.Clean(Json.Str(f, "fwd"), 64)
            };
            ReadReply(f, m);
            var mentions = Json.List(f, "mentions");
            m.MentionsMe = c.Kind != ConvKind.Person &&
                           ((mentions != null && mentions.Cast<object>().Any(o => (o as string) == MyId)) || NameMentioned(text));
            m.MustRead = Json.Bool(f, "must") && c.Kind != ConvKind.Person;
            AddIncoming(c, m);
            CardArrived(p, c, m);
            if (m.MustRead) { var h = MustReadArrived; if (h != null) h(c, m); }
        }

        static void ReadReply(Dictionary<string, object> f, ChatMessage m)
        {
            var r = Json.Obj(f, "reply");
            if (r == null || !Util.ValidId(Json.Str(r, "id"))) return;
            m.ReplyId = Json.Str(r, "id");
            m.ReplyName = Util.Clean(Json.Str(r, "name"), 64) ?? "";
            m.ReplyText = Util.Clean(Json.Str(r, "text"), 160) ?? "";
        }

        /// "@Full Name" or "@FirstName" (as a whole word) in the text.
        bool NameMentioned(string text)
        {
            var t = Util.Normalize(text);
            var name = Util.Normalize(Settings.Name ?? "");
            if (name.Length == 0) return false;
            if (t.Contains("@" + name)) return true;
            var first = name.Split(' ')[0];
            if (first.Length < 2) return false;
            var token = "@" + first;
            for (int i = t.IndexOf(token, StringComparison.Ordinal); i >= 0; i = t.IndexOf(token, i + 1, StringComparison.Ordinal))
            {
                int end = i + token.Length;
                if (end >= t.Length || !char.IsLetterOrDigit(t[end])) return true;
            }
            return false;
        }

        public static string SnippetOf(ChatMessage m)
        {
            if (m == null) return "";
            if (m.Kind == "deleted") return m.Mine ? "You deleted a message" : "Message deleted";
            var s = m.IsGif ? "GIF" : m.Kind == "file" ? "📎 " + m.FileTitle : (m.Text ?? "");
            s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > 140 ? s.Substring(0, 140) + "…" : s;
        }

        /// People who can be @mentioned in a conversation.
        public List<Peer> MentionCandidates(Conversation c)
        {
            IEnumerable<Peer> list;
            if (c == null) return new List<Peer>();
            switch (c.Kind)
            {
                case ConvKind.Group:
                    list = c.Members.Where(id => id != MyId && peers.ContainsKey(id)).Select(id => peers[id]);
                    break;
                case ConvKind.Everyone:
                    list = peers.Values.Where(p => p.Online);
                    break;
                case ConvKind.Channel:
                    list = Targets(c).Where(id => peers.ContainsKey(id)).Select(id => peers[id]);
                    break;
                default:
                    return new List<Peer>();
            }
            return list.OrderByDescending(p => p.Online).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ================================================================ buzz

        public const int BuzzCooldown = 30;
        public event Action<Conversation, Peer> Buzzed;
        readonly Dictionary<string, DateTime> buzzSent = new Dictionary<string, DateTime>();
        readonly Dictionary<string, DateTime> buzzReceived = new Dictionary<string, DateTime>();
        readonly Queue<DateTime> buzzFlood = new Queue<DateTime>();

        /// Seconds until I may buzz this person again (0 = now).
        public int BuzzWait(Conversation c)
        {
            DateTime last;
            if (c == null || !buzzSent.TryGetValue(c.Id, out last)) return 0;
            var left = BuzzCooldown - (DateTime.UtcNow - last).TotalSeconds;
            return left > 0 ? (int)Math.Ceiling(left) : 0;
        }

        public bool SendBuzz(Conversation c)
        {
            if (c == null || c.Kind != ConvKind.Person || !c.IsOnline || BuzzWait(c) > 0) return false;
            buzzSent[c.Id] = DateTime.UtcNow;
            Send(c.Peer.Id, new Dictionary<string, object> { { "t", "buzz" } }, null);
            AddSystem(c, "You buzzed " + c.Peer.Name);
            return true;
        }

        void OnBuzz(Peer p)
        {
            // Anti-spam on the receiving side too: one per person per 30 s, at most 6 in 2 minutes overall.
            var now = DateTime.UtcNow;
            DateTime last;
            if (buzzReceived.TryGetValue(p.Id, out last) && (now - last).TotalSeconds < BuzzCooldown) return;
            while (buzzFlood.Count > 0 && (now - buzzFlood.Peek()).TotalMinutes > 2) buzzFlood.Dequeue();
            if (buzzFlood.Count >= 6) return;
            buzzReceived[p.Id] = now;
            buzzFlood.Enqueue(now);
            var c = PersonConv(p);
            AddSystem(c, "⚡ " + p.Name + " buzzed you");
            if (c != ActiveConversation || !AppActive) c.Unread++;
            var h = Buzzed;
            if (h != null) h(c, p);
        }

        // ================================================================ read receipts

        /// Tells senders that their messages in this conversation have been seen (call while it's on screen).
        public void MarkRead(Conversation c)
        {
            if (c == null || !c.HistoryLoaded || c.Kind == ConvKind.Everyone || c.Kind == ConvKind.Saved) return;
            var unseen = c.Messages.Where(m => !m.Mine && !m.SeenSent && m.Kind != "system" && Util.ValidId(m.FromId)).ToList();
            if (unseen.Count == 0) return;
            bool send = Settings.ReadReceipts ?? true;
            foreach (var g in unseen.GroupBy(m => m.FromId))
            {
                if (send)
                {
                    var f = new Dictionary<string, object> { { "t", "seen" }, { "ids", g.Select(m => m.Id).ToList() } };
                    if (c.Kind == ConvKind.Group) f["gid"] = c.Id;
                    if (c.Kind == ConvKind.Channel) f["cid"] = c.Id;
                    Send(g.Key, f, null);
                }
                foreach (var m in g)
                {
                    m.SeenSent = true;
                    Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "ss", true } });
                }
            }
        }

        void OnSeen(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            var gid = Json.Str(f, "gid") ?? Json.Str(f, "cid");
            if (gid != null) { if (!convs.TryGetValue(gid, out c)) return; }
            else c = PersonConv(p);
            var ids = Json.List(f, "ids");
            if (ids == null) return;
            EnsureHistory(c);
            foreach (var o in ids.Cast<object>().Take(500))
            {
                var m = FindMessage(c, o as string);
                if (m == null || !m.Mine || !m.AddSeen(p.Id, p.Name)) continue;
                Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "seenIds", m.SeenIds.ToList() }, { "seenNames", m.SeenNames.ToList() } });
            }
        }

        // ================================================================ pins

        void LoadPins()
        {
            foreach (var d in Store.LoadList("pins.json"))
            {
                Conversation c;
                if (!convs.TryGetValue(Json.Str(d, "conv") ?? "", out c)) continue;
                var list = Json.List(d, "pins");
                if (list == null) continue;
                foreach (var o in list)
                {
                    var pd = o as Dictionary<string, object>;
                    if (pd == null || !Util.ValidId(Json.Str(pd, "msg"))) continue;
                    c.Pins.Add(new PinInfo { MsgId = Json.Str(pd, "msg"), Text = Json.Str(pd, "text") ?? "", By = Json.Str(pd, "by") ?? "", Time = Json.Long(pd, "time", 0) });
                }
                c.RaisePins();
            }
        }

        void SavePins()
        {
            Store.SaveList("pins.json", convs.Values.Where(c => c.Pins.Count > 0).Select(c => new Dictionary<string, object>
            {
                { "conv", c.Id },
                { "pins", c.Pins.Select(p => new Dictionary<string, object> { { "msg", p.MsgId }, { "text", p.Text }, { "by", p.By }, { "time", p.Time } }).ToList() }
            }));
        }

        public void PinMessage(Conversation c, ChatMessage m, bool pin)
        {
            if (m == null || m.Kind == "system") return;
            SetPin(c, m.Id, SnippetOf(m), pin);
        }

        /// Pins or unpins a message for everyone in the conversation.
        public void SetPin(Conversation c, string msgId, string text, bool pin)
        {
            if (c == null || !c.CanPin || !Util.ValidId(msgId)) return;
            if (!ApplyPin(c, msgId, text, Settings.Name, pin)) return;
            AddSystem(c, pin ? "You pinned “" + Short(text) + "”" : "You unpinned a message");
            if (c.Kind == ConvKind.Saved) return;
            var frame = new Dictionary<string, object> { { "t", "pin" }, { "msg", msgId }, { "text", text ?? "" }, { "pin", pin } };
            if (c.Kind == ConvKind.Group) frame["gid"] = c.Id;
            if (c.Kind == ConvKind.Channel) frame["cid"] = c.Id;
            foreach (var target in Targets(c))
            {
                var pid = target;
                Send(pid, frame, ok => { if (!ok) QueueFrame(pid, c, frame); });
            }
        }

        static string Short(string s)
        {
            s = s ?? "";
            return s.Length > 60 ? s.Substring(0, 60) + "…" : s;
        }

        bool ApplyPin(Conversation c, string msgId, string text, string by, bool pin)
        {
            var existing = c.Pins.FirstOrDefault(x => x.MsgId == msgId);
            if (pin)
            {
                if (existing != null) return false;
                c.Pins.Add(new PinInfo { MsgId = msgId, Text = text ?? "", By = by, Time = Util.UnixMs(DateTime.UtcNow) });
            }
            else
            {
                if (existing == null) return false;
                c.Pins.Remove(existing);
            }
            c.RaisePins();
            SavePins();
            return true;
        }

        void OnPin(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            var gid = Json.Str(f, "gid");
            var cid = Json.Str(f, "cid");
            if (gid != null)
            {
                if (!convs.TryGetValue(gid, out c) || c.Kind != ConvKind.Group || !c.Members.Contains(p.Id)) return;
            }
            else if (cid != null)
            {
                if (!convs.TryGetValue(cid, out c) || c.Kind != ConvKind.Channel || !c.Admins.Contains(p.Id)) return;
            }
            else c = PersonConv(p);
            var id = Json.Str(f, "msg");
            if (!Util.ValidId(id)) return;
            var text = Util.Clean(Json.Str(f, "text"), 160) ?? "";
            bool pin = Json.Bool(f, "pin");
            if (ApplyPin(c, id, text, p.Name, pin))
                AddSystem(c, p.Name + (pin ? " pinned “" + Short(text) + "”" : " unpinned a message"));
        }

        // ================================================================ forwarding

        /// Sends a copy of a message to other conversations. Returns how many got it.
        public int Forward(ChatMessage m, List<Conversation> targets)
        {
            if (m == null || targets == null || m.Kind == "screen") return 0;
            var origin = !string.IsNullOrEmpty(m.Forwarded) ? m.Forwarded : (m.Mine ? Settings.Name : m.FromName);
            int sent = 0;
            foreach (var t in targets)
            {
                if (m.Kind == "text" && t.CanPost)
                {
                    SendText(t, m.Text, null, null, origin, false, m.Card);
                    sent++;
                }
                else if (m.Kind == "file" && m.CanOpen && t.CanSendFiles && (t.Kind == ConvKind.Saved || t.IsOnline))
                {
                    if (SendFile(t, m.LocalPath, origin, m.IsGif ? m.FileName : null) != null) sent++; // library files have made-up names
                }
            }
            return sent;
        }

        void OnTyping(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            var gid = Json.Str(f, "gid");
            if (gid != null)
            {
                if (!convs.TryGetValue(gid, out c) || c.Kind != ConvKind.Group) return;
            }
            else c = PersonConv(p);
            c.Typing = p.Name + " is typing…";
            c.TypingUntil = DateTime.UtcNow.AddSeconds(4.5);
        }

        // ================================================================ history

        static bool ShowSenderFor(Conversation c, ChatMessage m)
        {
            if (m.Kind == "system") return false;
            if (!string.IsNullOrEmpty(m.Origin)) return true;
            return !m.Mine && (c.Kind == ConvKind.Group || c.Kind == ConvKind.Everyone);
        }

        public void EnsureHistory(Conversation c)
        {
            if (c.HistoryLoaded) return;
            c.HistoryLoaded = true;
            var all = new List<ChatMessage>();
            foreach (var d in Store.ReadHistory(c.Id))
            {
                var m = ChatMessage.FromDict(d);
                if (m == null) continue;
                if (m.Kind == "text" && m.State == "sending") m.State = "failed";
                if (m.Kind == "file" && m.FileState == "shared") m.FileState = "done"; // after a restart it isn't offered any more
                if (m.Kind == "file" && (m.FileState == "offered" || m.FileState == "waiting" || m.FileState == "accepted" || m.FileState == "transferring" || m.FileState == "preparing"))
                    m.FileState = "expired";
                m.ConvId = c.Id;
                WithPicture(m.RawCard);
                m.ShowSender = ShowSenderFor(c, m);
                all.Add(m);
            }
            int split = Math.Max(0, all.Count - FirstPage);
            c.Older.AddRange(all.GetRange(0, split));
            for (int i = split; i < all.Count; i++) c.Messages.Add(all[i]);
            c.OlderCount = c.Older.Count;
            RecomputeDays(c);
        }

        /// Moves the next page of older history into view.
        public void RevealOlder(Conversation c, int count)
        {
            if (c.Older.Count == 0) return;
            int n = Math.Min(count, c.Older.Count);
            var chunk = c.Older.GetRange(c.Older.Count - n, n);
            c.Older.RemoveRange(c.Older.Count - n, n);
            for (int i = 0; i < chunk.Count; i++) c.Messages.Insert(i, chunk[i]);
            c.OlderCount = c.Older.Count;
            RecomputeDays(c);
        }

        public void RevealUntil(Conversation c, ChatMessage m)
        {
            while (!c.Messages.Contains(m) && c.Older.Count > 0) RevealOlder(c, PageSize);
        }

        static void RecomputeDays(Conversation c)
        {
            DateTime? prev = c.Older.Count > 0 ? c.Older[c.Older.Count - 1].Time : (DateTime?)null;
            foreach (var m in c.Messages)
            {
                m.ShowDay = prev == null || prev.Value.Date != m.Time.Date;
                prev = m.Time;
            }
        }

        void AddMessage(Conversation c, ChatMessage m)
        {
            EnsureHistory(c);
            m.ShowSender = ShowSenderFor(c, m);
            ChatMessage last = c.Messages.Count > 0 ? c.Messages[c.Messages.Count - 1]
                             : c.Older.Count > 0 ? c.Older[c.Older.Count - 1] : null;
            m.ShowDay = last == null || last.Time.Date != m.Time.Date;
            c.Messages.Add(m);
            c.LastActivity = DateTime.Now;
            c.Preview = PreviewOf(c, m);
            Store.AppendHistory(c.Id, m.ToDict());
            var act = ActivityChanged;
            if (act != null) act();
        }

        void AddIncoming(Conversation c, ChatMessage m)
        {
            AddMessage(c, m);
            if (c != ActiveConversation || !AppActive)
            {
                c.Unread++;
                if (m.MentionsMe) c.MentionUnread = true;
            }
            else MarkRead(c);
            var h = Notify;
            if (h != null) h(c, m);
        }

        void AddSystem(Conversation c, string text)
        {
            AddMessage(c, new ChatMessage { Id = Util.NewId(), ConvId = c.Id, Kind = "system", FromId = "", Text = text, Time = DateTime.Now });
        }

        public ChatMessage FindMessage(Conversation c, string id)
        {
            if (c == null || id == null || !c.HistoryLoaded) return null;
            for (int i = c.Messages.Count - 1; i >= 0; i--)
                if (c.Messages[i].Id == id) return c.Messages[i];
            return c.Older.FirstOrDefault(x => x.Id == id);
        }

        void SetState(Conversation c, ChatMessage m, string state)
        {
            m.State = state;
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "state", state } });
        }

        public void ClearHistory(Conversation c)
        {
            c.Messages.Clear();
            c.Older.Clear();
            c.OlderCount = 0;
            c.HistoryLoaded = true;
            Store.DeleteHistory(c.Id);
            c.Preview = null;
        }

        /// Removes a message from this PC only.
        public void DeleteMessage(Conversation c, ChatMessage m)
        {
            if (c == null || m == null) return;
            if (m.IsFile && m.CanCancel) CancelFile(m);
            c.Messages.Remove(m);
            c.Older.Remove(m);
            c.OlderCount = c.Older.Count;
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "deleted", true } });
            RecomputeDays(c);
            RefreshPreview(c);
        }

        /// Copies a message into Saved messages.
        public ChatMessage SaveToSaved(Conversation from, ChatMessage m)
        {
            if (from == null || m == null || m.Kind == "system" || m.Kind == "screen") return null;
            var sender = m.Mine ? "You" : m.FromName;
            string origin;
            if (from.Kind == ConvKind.Saved) origin = m.Origin;
            else if (from.Kind == ConvKind.Person && !m.Mine) origin = sender;
            else origin = sender + " · " + from.Title;
            var copy = new ChatMessage
            {
                Id = Util.NewId(), ConvId = Saved.Id, Kind = m.Kind, FromId = m.FromId, FromName = m.FromName,
                Text = m.Text, Time = DateTime.Now, Mine = true, Origin = origin, RawCard = m.Card
            };
            if (m.Kind == "file")
            {
                copy.FileName = m.FileName;
                copy.IsFolder = m.IsFolder;
                copy.FileSize = m.FileSize;
                copy.LocalPath = m.LocalPath;
                copy.FileState = m.FileState == "done" ? "done" : "expired";
            }
            AddMessage(Saved, copy);
            return copy;
        }

        /// A day-by-day plain-text transcript of a conversation.
        public string ExportText(Conversation c)
        {
            EnsureHistory(c);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(c.Title);
            sb.AppendLine(new string('=', Math.Max(8, c.Title.Length)));
            DateTime? day = null;
            foreach (var m in c.Older.Concat(c.Messages))
            {
                if (day == null || day.Value.Date != m.Time.Date)
                {
                    day = m.Time;
                    sb.AppendLine();
                    sb.AppendLine("— " + Dates.Full(m.Time) + " —");
                }
                var who = m.Kind == "system" ? "" : (m.Mine ? Settings.Name : m.FromName) + ": ";
                var body = m.Kind == "file" ? "[file] " + m.FileName + " (" + m.FileSizeText + ")" : m.Text;
                sb.AppendLine(Dates.Clock(m.Time) + "  " + who + body);
            }
            return sb.ToString();
        }

        // ================================================================ sending

        public void SendText(Conversation c, string text) { SendText(c, text, null, null, null); }

        /// Sends a message, optionally as a reply, with @mentioned person ids, or as a forward.
        public ChatMessage SendText(Conversation c, string text, ChatMessage replyTo, List<string> mentions, string forwardedFrom, bool mustRead = false, LinkCard card = null)
        {
            text = (text ?? "").Trim();
            if (c == null || text.Length == 0 || !c.CanPost) return null;
            if (text.Length > 20000) text = text.Substring(0, 20000);
            var m = new ChatMessage
            {
                Id = Util.NewId(), ConvId = c.Id, Kind = "text", FromId = MyId, FromName = Settings.Name,
                Text = text, Time = DateTime.Now, Mine = true, State = c.Kind == ConvKind.Saved ? null : "sending",
                Forwarded = forwardedFrom
            };
            if (replyTo != null)
            {
                m.ReplyId = replyTo.Id;
                m.ReplyName = replyTo.Mine ? Settings.Name : replyTo.FromName;
                m.ReplyText = SnippetOf(replyTo);
            }
            if (mustRead && CanSendMustRead(c)) { m.MustRead = true; SetAudience(c, m); }
            AddMessage(c, m);
            if (c.Kind == ConvKind.Saved) { if (card != null) ShareCard(c, m, card); else LookUpCard(c, m); return m; }
            var frame = new Dictionary<string, object> { { "t", "msg" }, { "id", m.Id }, { "text", text }, { "ts", Util.UnixMs(DateTime.UtcNow) } };
            if (m.HasReply) frame["reply"] = new Dictionary<string, object> { { "id", m.ReplyId }, { "name", m.ReplyName }, { "text", m.ReplyText } };
            if (mentions != null && mentions.Count > 0) frame["mentions"] = mentions.Distinct().ToList();
            if (m.MustRead) frame["must"] = true;
            if (m.HasForward) frame["fwd"] = forwardedFrom;
            Decorate(c, frame);
            Deliver(c, m, frame);
            if (card != null) ShareCard(c, m, card); else LookUpCard(c, m);
            return m;
        }

        List<string> Targets(Conversation c)
        {
            switch (c.Kind)
            {
                case ConvKind.Person: return new List<string> { c.Peer.Id };
                case ConvKind.Group: return c.Members.Where(id => id != MyId).ToList();
                case ConvKind.Channel:
                    IEnumerable<string> ids = c.Audience == "list" ? (IEnumerable<string>)c.Members : peers.Keys;
                    return ids.Where(id => id != MyId && !c.Unsubscribed.Contains(id)).Distinct().ToList();
                case ConvKind.Everyone: return peers.Values.Where(p => p.Online).Select(p => p.Id).ToList();
                default: return new List<string>();
            }
        }

        void Decorate(Conversation c, Dictionary<string, object> frame)
        {
            if (c.Kind == ConvKind.Everyone) frame["everyone"] = true;
            if (c.Kind == ConvKind.Group) frame["group"] = GroupInfo(c);
            if (c.Kind == ConvKind.Channel) frame["channel"] = ChannelInfo(c);
        }

        List<Dictionary<string, object>> MemberList(Conversation c, IEnumerable<string> ids)
        {
            return ids.Select(id => new Dictionary<string, object> { { "id", id }, { "name", NameOf(c, id) } }).ToList();
        }

        Dictionary<string, object> GroupInfo(Conversation c)
        {
            return new Dictionary<string, object> { { "id", c.Id }, { "name", c.GroupName }, { "members", MemberList(c, c.Members) } };
        }

        Dictionary<string, object> ChannelInfo(Conversation c)
        {
            return new Dictionary<string, object>
            {
                { "id", c.Id }, { "name", c.GroupName }, { "audience", c.Audience },
                { "admins", MemberList(c, c.Admins) },
                { "members", c.Audience == "list" ? MemberList(c, c.Members) : new List<Dictionary<string, object>>() }
            };
        }

        void Deliver(Conversation c, ChatMessage m, Dictionary<string, object> frame)
        {
            var targets = Targets(c);
            if (targets.Count == 0)
            {
                SetState(c, m, c.Kind == ConvKind.Everyone || c.Kind == ConvKind.Channel ? "nobody" : "delivered");
                return;
            }
            int remaining = targets.Count, okCount = 0, queued = 0;
            foreach (var target in targets)
            {
                var pid = target;
                Send(pid, frame, ok =>
                {
                    if (ok) okCount++;
                    else if (c.Kind != ConvKind.Everyone) { queued++; QueuePending(pid, c, m, frame); }
                    if (--remaining > 0) return;
                    if (c.Kind == ConvKind.Everyone) SetState(c, m, okCount > 0 ? "delivered" : "nobody");
                    else if (queued == 0) SetState(c, m, "delivered");
                    else SetState(c, m, c.Kind != ConvKind.Person && okCount > 0 ? "partial" : "queued");
                });
            }
        }

        // ---------------------------------------------------------------- "can hear them but can't reach them"

        DateTime lastRetry;
        readonly Dictionary<string, DateTime> unreachable = new Dictionary<string, DateTime>();
        int unreachableHits;

        /// True when connections to people we can hear keep failing with "no route to host". On a Mac that's
        /// macOS's Local Network privacy blocking the app (System Settings → Privacy & Security → Local Network).
        public bool NetworkBlocked { get; private set; }
        public event Action NetworkBlockedChanged;

        void OnConnectFailed(IPAddress addr, System.Net.Sockets.SocketError err)
        {
            if (err != System.Net.Sockets.SocketError.HostUnreachable && err != System.Net.Sockets.SocketError.NetworkUnreachable &&
                err != System.Net.Sockets.SocketError.AccessDenied) return;
            var now = DateTime.UtcNow;
            // Only count people we heard from just now: then they're definitely there and it's us being blocked.
            if (!peers.Values.Any(p => addr.Equals(p.Address) && (now - p.LastSeen).TotalSeconds < 20)) return;
            unreachable[addr.ToString()] = now;
            unreachableHits++;
            if (!NetworkBlocked && unreachableHits >= 3) SetNetworkBlocked(true);
        }

        void NoteReachable(IPAddress addr)
        {
            if (addr == null || !unreachable.Remove(addr.ToString())) return;
            if (unreachable.Count == 0) { unreachableHits = 0; SetNetworkBlocked(false); }
        }

        void SetNetworkBlocked(bool on)
        {
            if (NetworkBlocked == on) return;
            NetworkBlocked = on;
            if (Net != null) NetCore.Log2("network " + (on ? "looks blocked: can hear people but can't connect (no route to host)" : "reachable again"));
            var h = NetworkBlockedChanged;
            if (h != null) h();
        }

        /// Sends a frame to a peer; done(ok) is called back on the UI thread.
        void Send(string peerId, Dictionary<string, object> frame, Action<bool> done)
        {
            Peer p;
            if (Net == null || !peers.TryGetValue(peerId, out p) || !p.Online || p.Address == null)
            {
                if (done != null) done(false);
                return;
            }
            var copy = new Dictionary<string, object>(frame);
            copy["name"] = Settings.Name;
            SendVia(p, copy, Candidates(p), 0, done);
        }

        /// Tries each address the peer might be reachable on, in order, until one answers.
        void SendVia(Peer p, Dictionary<string, object> frame, List<IPAddress> addrs, int i, Action<bool> done)
        {
            var addr = addrs[i];
            Net.RequestAsync(addr, p.Port, frame, i == 0 ? 3000 : 2000).ContinueWith(t =>
            {
                bool ok = t.Status == TaskStatus.RanToCompletion && t.Result != null;
                Post(() =>
                {
                    if (ok)
                    {
                        p.SendFailures = 0;
                        if (!addr.Equals(p.Address) || !p.AddressVerified)
                        {
                            if (!addr.Equals(p.Address)) NetCore.Log2("reaching " + p.Name + " at " + addr + " (seen from " + p.Observed + ")");
                            p.Address = addr;
                            p.AddressVerified = true;
                            SaveContacts();
                        }
                        NoteReachable(addr);
                        if (done != null) done(true);
                        return;
                    }
                    if (i + 1 < addrs.Count && Net != null) { SendVia(p, frame, addrs, i + 1, done); return; }
                    p.SendFailures++;
                    p.AddressVerified = false;
                    // One failed connection doesn't make someone offline if we heard from them moments ago:
                    // flipping on every failure made the people list flash. Queued messages are retried in Tick.
                    if (p.Online && (DateTime.UtcNow - p.LastSeen).TotalSeconds > 12) { p.Online = false; OnPeersChanged(); }
                    if (done != null) done(false);
                });
            });
        }

        // ---------------------------------------------------------------- routers that rewrite addresses (NAT)

        /// Records where a peer's packet came from and the addresses they say they have. If a router between
        /// office ranges rewrites the sender's address (so 192.168.4.158 arrives looking like 192.168.3.1), the
        /// address it came from isn't really them: use one of their own addresses instead.
        void NoteAddress(Peer p, IPAddress observed, Dictionary<string, object> f)
        {
            var list = Json.List(f, "ips");
            if (list != null)
            {
                var ips = new List<IPAddress>();
                foreach (var o in list)
                {
                    IPAddress ip;
                    if (Util.TryParseIPv4(o as string, out ip) && !ips.Contains(ip)) ips.Add(ip);
                    if (ips.Count >= 8) break;
                }
                if (ips.Count > 0) p.Advertised = ips;
            }
            p.Observed = observed;
            if (p.Advertised.Count == 0 || p.Advertised.Contains(observed))
            {
                // Seen at one of their own addresses: a direct path.
                if (!observed.Equals(p.Address)) p.AddressVerified = false;
                p.Address = observed;
                return;
            }
            // Behind address translation: keep an address that already worked, otherwise guess the best of theirs.
            if (p.AddressVerified && p.Address != null && (p.Advertised.Contains(p.Address) || p.Address.Equals(observed))) return;
            p.Address = Candidates(p)[0];
        }

        /// Addresses to try for a peer: the one that worked last, then theirs on our own networks, then their other
        /// ones, then where their packets came from.
        List<IPAddress> Candidates(Peer p)
        {
            var list = new List<IPAddress>();
            if (p.Address != null && (p.AddressVerified || p.Advertised.Count == 0)) list.Add(p.Address);
            foreach (var ip in p.Advertised.Where(a => Net != null && Net.IsLocal(a))) if (!list.Contains(ip)) list.Add(ip);
            foreach (var ip in p.Advertised) if (!list.Contains(ip)) list.Add(ip);
            if (p.Observed != null && !list.Contains(p.Observed)) list.Add(p.Observed);
            if (p.Address != null && !list.Contains(p.Address)) list.Add(p.Address);
            return list;
        }

        public void UserTyping(Conversation c)
        {
            if (c == null || Net == null || (c.Kind != ConvKind.Person && c.Kind != ConvKind.Group)) return;
            DateTime last;
            if (lastTyping.TryGetValue(c.Id, out last) && (DateTime.UtcNow - last).TotalSeconds < 3) return;
            lastTyping[c.Id] = DateTime.UtcNow;
            foreach (var id in Targets(c))
            {
                Peer p;
                if (!peers.TryGetValue(id, out p) || !p.Online || p.Address == null) continue;
                var f = new Dictionary<string, object> { { "t", "typing" }, { "name", Settings.Name } };
                if (c.Kind == ConvKind.Group) f["gid"] = c.Id;
                Net.RequestAsync(p.Address, p.Port, f);
            }
        }

        // ================================================================ offline queue

        void QueuePending(string peerId, Conversation c, ChatMessage m, Dictionary<string, object> frame)
        {
            pending.Add(new Pending { PeerId = peerId, ConvId = c.Id, MsgId = m.Id, Frame = Json.Write(frame), Created = Util.UnixMs(DateTime.UtcNow) });
            SavePending();
        }

        /// Queues a non-message frame (e.g. a pin) for someone who's offline.
        void QueueFrame(string peerId, Conversation c, Dictionary<string, object> frame)
        {
            pending.Add(new Pending { PeerId = peerId, ConvId = c.Id, MsgId = null, Frame = Json.Write(frame), Created = Util.UnixMs(DateTime.UtcNow) });
            SavePending();
        }

        void FlushPending(Peer p)
        {
            if (flushing.Contains(p.Id)) return;
            var next = pending.FirstOrDefault(x => x.PeerId == p.Id);
            if (next == null) return;
            flushing.Add(p.Id);
            Send(p.Id, Json.Read(next.Frame), ok =>
            {
                flushing.Remove(p.Id);
                if (!ok) return;
                pending.Remove(next);
                SavePending();
                if (next.MsgId != null && !pending.Any(x => x.MsgId == next.MsgId))
                {
                    Conversation c;
                    if (convs.TryGetValue(next.ConvId, out c))
                    {
                        var m = FindMessage(c, next.MsgId);
                        if (m != null) SetState(c, m, "delivered");
                        else Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", next.MsgId }, { "state", "delivered" } });
                    }
                }
                FlushPending(p);
            });
        }

        // ================================================================ groups

        static void ParseMembers(System.Collections.IList list, List<string> ids, Dictionary<string, string> names)
        {
            if (list == null) return;
            foreach (var o in list)
            {
                var md = o as Dictionary<string, object>;
                if (md == null) continue;
                var mid = Json.Str(md, "id");
                if (!Util.ValidId(mid) || ids.Contains(mid)) continue;
                ids.Add(mid);
                names[mid] = Util.Clean(Json.Str(md, "name"), 64) ?? "Unknown";
                if (ids.Count >= 500) break;
            }
        }

        Conversation GroupFromInfo(Dictionary<string, object> g, Peer from)
        {
            if (g == null) return null;
            var id = Json.Str(g, "id");
            if (!Util.ValidId(id)) return null;
            var name = Util.Clean(Json.Str(g, "name"), 60) ?? "Group";
            var members = new List<string>();
            var names = new Dictionary<string, string>();
            ParseMembers(Json.List(g, "members"), members, names);
            if (!members.Contains(MyId)) return null;

            Conversation c;
            if (convs.TryGetValue(id, out c))
            {
                if (c.Kind != ConvKind.Group) return null;
                if (c.GroupName != name || !c.Members.SequenceEqual(members))
                {
                    c.GroupName = name;
                    c.Members = members;
                    c.MemberNames = names;
                    SaveGroups();
                    UpdateGroupSummary(c);
                    c.Touch();
                }
                return c;
            }
            c = new Conversation { Id = id, Kind = ConvKind.Group, GroupName = name, Members = members, MemberNames = names };
            AddConv(c);
            UpdateGroupSummary(c);
            SaveGroups();
            AddSystem(c, from.Name + " added you to " + name);
            return c;
        }

        public Conversation CreateGroup(string name, List<Peer> members)
        {
            var c = new Conversation { Id = Util.NewId(), Kind = ConvKind.Group, GroupName = Util.Clean(name, 60) ?? "Group", HistoryLoaded = true };
            c.Members.Add(MyId);
            c.MemberNames[MyId] = Settings.Name;
            foreach (var p in members)
            {
                if (c.Members.Contains(p.Id)) continue;
                c.Members.Add(p.Id);
                c.MemberNames[p.Id] = p.Name;
            }
            AddConv(c);
            UpdateGroupSummary(c);
            SaveGroups();
            AddSystem(c, "You created " + c.GroupName + " with " + string.Join(", ", members.Select(p => p.Name)));
            var frame = new Dictionary<string, object> { { "t", "group" }, { "group", GroupInfo(c) } };
            foreach (var id in c.Members.Where(x => x != MyId)) Send(id, frame, null);
            return c;
        }

        public void LeaveGroup(Conversation c)
        {
            if (c == null || c.Kind != ConvKind.Group) return;
            var frame = new Dictionary<string, object> { { "t", "groupleave" }, { "gid", c.Id } };
            foreach (var id in c.Members.Where(x => x != MyId)) Send(id, frame, null);
            RemoveConv(c);
        }

        void OnGroupLeave(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            if (!convs.TryGetValue(Json.Str(f, "gid") ?? "", out c) || c.Kind != ConvKind.Group || !c.Members.Remove(p.Id)) return;
            SaveGroups();
            UpdateGroupSummary(c);
            c.Touch();
            AddSystem(c, p.Name + " left the group");
        }

        void UpdateGroupSummary(Conversation c)
        {
            if (c.Kind == ConvKind.Channel)
            {
                var owners = string.Join(", ", c.Admins.Select(id => id == MyId ? "you" : NameOf(c, id)));
                string reach;
                if (c.Audience == "all") reach = "everyone on the network";
                else
                {
                    int n = c.Members.Count(id => id != MyId && !c.Unsubscribed.Contains(id));
                    reach = n + (n == 1 ? " person" : " people");
                }
                c.MemberSummary = "Channel by " + owners + " · " + reach;
                return;
            }
            c.OnlineMembers = c.Members.Count(id => { Peer p; return id != MyId && peers.TryGetValue(id, out p) && p.Online; });
            c.MemberSummary = string.Join(", ", c.Members.Select(id => id == MyId ? "You" : NameOf(c, id)));
        }

        // ================================================================ channels

        /// Creates a broadcast channel. Only admins post; everyone else reads.
        public Conversation CreateChannel(string name, bool everyone, List<Peer> members)
        {
            var c = new Conversation
            {
                Id = Util.NewId(), Kind = ConvKind.Channel, GroupName = Util.Clean(name, 60) ?? "Channel",
                HistoryLoaded = true, Audience = everyone ? "all" : "list"
            };
            c.Admins.Add(MyId);
            c.Members.Add(MyId);
            c.MemberNames[MyId] = Settings.Name;
            if (!everyone)
            {
                foreach (var p in members)
                {
                    if (c.Members.Contains(p.Id)) continue;
                    c.Members.Add(p.Id);
                    c.MemberNames[p.Id] = p.Name;
                }
            }
            c.IsAdmin = true;
            AddConv(c);
            UpdateGroupSummary(c);
            SaveGroups();
            AddSystem(c, everyone
                ? "You created the channel " + c.GroupName + ". Everyone on the network will receive your posts."
                : "You created the channel " + c.GroupName + " for " + string.Join(", ", members.Select(p => p.Name)) + ".");
            var frame = new Dictionary<string, object> { { "t", "channel" }, { "channel", ChannelInfo(c) } };
            foreach (var id in Targets(c)) Send(id, frame, null);
            return c;
        }

        Conversation ChannelFromInfo(Dictionary<string, object> g, Peer from)
        {
            if (g == null) return null;
            var id = Json.Str(g, "id");
            if (!Util.ValidId(id)) return null;
            if (leftChannels.Contains(id))
            {
                // We unsubscribed; remind the admin so they stop sending.
                Send(from.Id, new Dictionary<string, object> { { "t", "channelleave" }, { "cid", id } }, null);
                return null;
            }
            var name = Util.Clean(Json.Str(g, "name"), 60) ?? "Channel";
            var audience = Json.Str(g, "audience") == "list" ? "list" : "all";
            var admins = new List<string>();
            var members = new List<string>();
            var names = new Dictionary<string, string>();
            ParseMembers(Json.List(g, "admins"), admins, names);
            ParseMembers(Json.List(g, "members"), members, names);
            if (!admins.Contains(from.Id)) return null;
            if (audience == "list" && !members.Contains(MyId)) return null;

            Conversation c;
            if (convs.TryGetValue(id, out c))
            {
                // Only an existing admin may change a channel.
                if (c.Kind != ConvKind.Channel || !c.Admins.Contains(from.Id)) return null;
                if (c.GroupName != name || c.Audience != audience || !c.Admins.SequenceEqual(admins) || !c.Members.SequenceEqual(members))
                {
                    c.GroupName = name;
                    c.Audience = audience;
                    c.Admins = admins;
                    c.Members = members;
                    foreach (var kv in names) c.MemberNames[kv.Key] = kv.Value;
                    c.IsAdmin = admins.Contains(MyId);
                    UpdateGroupSummary(c);
                    SaveGroups();
                }
                return c;
            }
            c = new Conversation { Id = id, Kind = ConvKind.Channel, GroupName = name, Audience = audience, Admins = admins, Members = members, MemberNames = names };
            c.IsAdmin = admins.Contains(MyId);
            AddConv(c);
            UpdateGroupSummary(c);
            SaveGroups();
            AddSystem(c, audience == "all"
                ? "You're now following " + name + ", a channel by " + from.Name
                : from.Name + " added you to the channel " + name);
            return c;
        }

        /// Readers unsubscribe; admins close the channel for everyone.
        public void LeaveChannel(Conversation c)
        {
            if (c == null || c.Kind != ConvKind.Channel) return;
            if (c.IsAdmin)
            {
                var close = new Dictionary<string, object> { { "t", "channelclose" }, { "cid", c.Id } };
                foreach (var id in Targets(c)) Send(id, close, null);
            }
            else
            {
                var leave = new Dictionary<string, object> { { "t", "channelleave" }, { "cid", c.Id } };
                foreach (var id in c.Admins) Send(id, leave, null);
                leftChannels.Add(c.Id);
                Store.SaveList("left.json", leftChannels.Select(x => new Dictionary<string, object> { { "id", x } }));
            }
            RemoveConv(c);
        }

        void OnChannelLeave(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            if (!convs.TryGetValue(Json.Str(f, "cid") ?? "", out c) || c.Kind != ConvKind.Channel || !c.IsAdmin) return;
            if (!c.Unsubscribed.Add(p.Id)) return;
            pending.RemoveAll(x => x.ConvId == c.Id && x.PeerId == p.Id);
            SavePending();
            SaveGroups();
            UpdateGroupSummary(c);
        }

        void OnChannelClose(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            if (!convs.TryGetValue(Json.Str(f, "cid") ?? "", out c) || c.Kind != ConvKind.Channel || !c.Admins.Contains(p.Id) || c.Closed) return;
            c.Closed = true;
            SaveGroups();
            AddSystem(c, p.Name + " closed this channel");
        }

        // ================================================================ search & media

        public List<SearchHit> Search(string query, Conversation only, int max)
        {
            var hits = new List<SearchHit>();
            var q = Util.Normalize((query ?? "").Trim());
            if (q.Length == 0) return hits;
            var list = only != null ? new List<Conversation> { only } : convs.Values.ToList();
            foreach (var c in list)
            {
                EnsureHistory(c);
                foreach (var m in c.Older.Concat(c.Messages))
                {
                    if (m.Kind == "system") continue;
                    var hay = m.Kind == "file" ? m.FileName : m.Text;
                    if (string.IsNullOrEmpty(hay)) continue;
                    int idx = Util.Normalize(hay).IndexOf(q, StringComparison.Ordinal);
                    if (idx < 0) continue;
                    hits.Add(new SearchHit { Conv = c, Msg = m, Snippet = Snippet(c, m, hay, idx) });
                }
            }
            if (only != null) return hits.OrderBy(h => h.Msg.Time).ToList();
            return hits.OrderByDescending(h => h.Msg.Time).Take(max).ToList();
        }

        static string Snippet(Conversation c, ChatMessage m, string text, int idx)
        {
            text = text.Replace('\r', ' ').Replace('\n', ' ');
            if (text.Length > 110)
            {
                int start = Math.Max(0, Math.Min(idx - 35, text.Length - 110));
                text = (start > 0 ? "…" : "") + text.Substring(start, Math.Min(110, text.Length - start)) + "…";
            }
            if (m.Kind == "file") text = "📎 " + text;
            if (m.Mine) return "You: " + text;
            if (c.Kind != ConvKind.Person && !string.IsNullOrEmpty(m.FromName)) return m.FromName + ": " + text;
            return text;
        }

        /// Files and links shared in one conversation, or in all of them, newest first.
        public List<MediaItem> Media(Conversation only)
        {
            var items = new List<MediaItem>();
            var list = only != null ? new List<Conversation> { only } : convs.Values.ToList();
            foreach (var c in list)
            {
                EnsureHistory(c);
                foreach (var m in c.Older.Concat(c.Messages))
                {
                    // ‎ keeps Persian names from swapping places with the size and time around them.
                    var who = (m.Mine ? "You" : m.FromName) + "‎";
                    bool sameAsSender = c.Kind == ConvKind.Person && !m.Mine;
                    var where = only == null && !sameAsSender ? " · " + c.Title + "‎" : "";
                    if (m.Kind == "file" && m.FileState == "done" && !string.IsNullOrEmpty(m.LocalPath))
                    {
                        items.Add(new MediaItem
                        {
                            Conv = c, Msg = m, Kind = Util.MediaKind(m.FileName), Title = m.FileTitle, Path = m.LocalPath, Time = m.Time,
                            Subtitle = Util.FormatSize(m.FileSize) + " · " + who + where
                        });
                    }
                    else if (m.Kind == "text")
                    {
                        foreach (var link in Util.FindLinks(m.Text))
                            items.Add(new MediaItem { Conv = c, Msg = m, Kind = "link", Title = link, Url = link, Time = m.Time, Subtitle = who + where });
                    }
                }
            }
            return items.OrderByDescending(i => i.Time).ToList();
        }

        // ================================================================ files

        public void SendFile(Conversation c, string path) { SendFile(c, path, null); }

        /// Sends a file, or a folder (zipped automatically and unpacked on arrival).
        public ChatMessage SendFile(Conversation c, string path, string forwardedFrom, string name = null)
        {
            if (c == null || !c.CanSendFiles || string.IsNullOrEmpty(path)) return null;
            if (Directory.Exists(path)) return SendFolder(c, path, forwardedFrom);
            FileInfo fi;
            try { fi = new FileInfo(path); if (!fi.Exists) return null; }
            catch { return null; }
            var m = new ChatMessage
            {
                Id = Util.NewId(), ConvId = c.Id, Kind = "file", FromId = MyId, FromName = Settings.Name, Mine = true,
                Time = DateTime.Now, XferId = Util.NewId(), FileName = name ?? fi.Name, FileSize = fi.Length, LocalPath = fi.FullName,
                Forwarded = forwardedFrom
            };
            if (c.Kind == ConvKind.Saved)
            {
                // Saved messages keep a reference to the file on this PC.
                m.FileState = "done";
                AddMessage(c, m);
                return m;
            }
            if (c.Kind == ConvKind.Person) { m.PeerId = c.Peer.Id; m.PeerName = c.Peer.Name; m.FileState = "waiting"; }
            else m.FileState = "shared"; // offered to everyone in the chat; each person downloads it from me
            AddMessage(c, m);
            OfferFile(c, m);
            return m;
        }

        ChatMessage SendFolder(Conversation c, string dir, string forwardedFrom)
        {
            DirectoryInfo di;
            try { di = new DirectoryInfo(dir); } catch { return null; }
            var m = new ChatMessage
            {
                Id = Util.NewId(), ConvId = c.Id, Kind = "file", FromId = MyId, FromName = Settings.Name, Mine = true,
                Time = DateTime.Now, XferId = Util.NewId(), FileName = Util.SafeFileName(di.Name.TrimEnd('\\', ':')) + ".zip",
                LocalPath = di.FullName, IsFolder = true, Forwarded = forwardedFrom
            };
            if (c.Kind == ConvKind.Saved)
            {
                m.FileState = "done";
                AddMessage(c, m);
                return m;
            }
            if (c.Kind == ConvKind.Person) { m.PeerId = c.Peer.Id; m.PeerName = c.Peer.Name; }
            m.FileState = "preparing";
            AddMessage(c, m);
            var tempDir = Path.Combine(Path.GetTempPath(), "PejvakMessenger", Util.NewId());
            var zip = Path.Combine(tempDir, m.FileName);
            Task.Run(() =>
            {
                Directory.CreateDirectory(tempDir);
                System.IO.Compression.ZipFile.CreateFromDirectory(di.FullName, zip, System.IO.Compression.CompressionLevel.Fastest, false);
                return new FileInfo(zip).Length;
            }).ContinueWith(t => Post(() =>
            {
                if (m.FileState != "preparing") { TryDeleteDir(tempDir); return; } // cancelled meanwhile
                if (t.Status != TaskStatus.RanToCompletion)
                {
                    var why = t.Exception != null ? t.Exception.GetBaseException().Message : "unknown error";
                    TryDeleteDir(tempDir);
                    SetFileState(m, "failed", "Couldn't pack the folder (" + why + ")");
                    return;
                }
                m.FileSize = t.Result;
                m.UploadPath = zip;
                Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "size", m.FileSize } });
                m.FileState = c.Kind == ConvKind.Person ? "waiting" : "shared";
                OfferFile(c, m);
            }));
            return m;
        }

        void OfferFile(Conversation c, ChatMessage m)
        {
            outgoingFiles[m.XferId] = m;
            var frame = new Dictionary<string, object> { { "t", "fileoffer" }, { "id", m.Id }, { "xfer", m.XferId }, { "file", m.FileName }, { "size", m.FileSize } };
            if (m.IsFolder) frame["folder"] = true;
            if (m.HasForward) frame["fwd"] = m.Forwarded;
            if (c.Kind != ConvKind.Person)
            {
                groupFiles[m.XferId] = new KeyValuePair<Conversation, ChatMessage>(c, m);
                Decorate(c, frame);
                foreach (var id in Targets(c)) Send(id, frame, null);
                return;
            }
            Send(c.Peer.Id, frame, ok =>
            {
                if (!ok && m.FileState == "waiting") SetFileState(m, "failed", c.Peer.Name + " is offline");
            });
        }

        static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        /// Unpacks a received folder next to the zip, refusing entries that would land outside it.
        static string Unzip(string zip)
        {
            var parent = Path.GetDirectoryName(zip);
            var target = Util.UniqueDir(parent, Path.GetFileNameWithoutExtension(zip));
            Directory.CreateDirectory(target);
            var sep = Path.DirectorySeparatorChar;
            var root = Path.GetFullPath(target).TrimEnd(sep) + sep;
            using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                foreach (var e in archive.Entries)
                {
                    // Zips made on Windows or Mac may use either slash; turn both into this system's separator.
                    var rel = e.FullName.Replace('\\', '/').Replace('/', sep);
                    var full = Path.GetFullPath(Path.Combine(target, rel));
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(full); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(e, full, false);
                }
            }
            return target;
        }

        void OnFileOffer(Peer p, Dictionary<string, object> f)
        {
            var id = Json.Str(f, "id");
            var xfer = Json.Str(f, "xfer");
            if (!Util.ValidId(id) || !Util.ValidId(xfer) || !MarkSeen(id)) return;
            long size = Json.Long(f, "size", -1);
            if (size < 0) return;
            // One-to-one, or shared in a group, channel or Everyone.
            Conversation c;
            var g = Json.Obj(f, "group");
            var ch = Json.Obj(f, "channel");
            if (ch != null) c = ChannelFromInfo(ch, p);
            else if (g != null) c = GroupFromInfo(g, p);
            else if (Json.Bool(f, "everyone")) c = Everyone;
            else c = PersonConv(p);
            if (c == null) return;
            c.Typing = null;
            var m = new ChatMessage
            {
                Id = id, ConvId = c.Id, Kind = "file", FromId = p.Id, FromName = p.Name, Mine = false, Time = DateTime.Now,
                XferId = xfer, FileName = Util.SafeFileName(Json.Str(f, "file")), FileSize = size,
                PeerId = p.Id, PeerName = p.Name, FileState = "offered",
                IsFolder = Json.Bool(f, "folder"), Forwarded = Util.Clean(Json.Str(f, "fwd"), 64)
            };
            if (m.IsFolder && !m.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) m.FileName += ".zip";
            incomingFiles[xfer] = m;
            m.AutoAccepting = ShouldAutoAccept(m);
            AddIncoming(c, m);
            if (m.AutoAccepting) AcceptFile(m);
        }

        /// Auto-accept is on, the file is within the size limit, and it isn't a program or script.
        bool ShouldAutoAccept(ChatMessage m)
        {
            if (m.IsGif && (Settings.AutoGifs ?? true) && Gifs.HasRoom(m.FileSize)) return true;
            if (!Settings.AutoAcceptFiles) return false;
            if (!m.IsFolder && Util.IsRisky(m.FileName)) return false;
            long limitMB = Settings.AutoAcceptMaxMB ?? 1024;
            return limitMB <= 0 || m.FileSize <= limitMB * 1024L * 1024L;
        }

        public void AcceptFile(ChatMessage m)
        {
            if (m == null || m.Mine || m.FileState != "offered") return;
            var dir = m.AutoAccepting && m.IsGif ? Gifs.ReceivedDir : DownloadDir();
            string path;
            try
            {
                Directory.CreateDirectory(dir);
                path = Util.UniquePath(dir, m.FileName);
                File.WriteAllBytes(path + ".part", new byte[0]); // reserve the name
            }
            catch (Exception ex)
            {
                SetFileState(m, "failed", "Can't save to " + dir + " (" + ex.Message + ")");
                return;
            }
            var cts = new CancellationTokenSource();
            transfers[m.XferId] = cts;
            acceptedFiles[m.XferId] = new IncomingFile { Path = path, Size = m.FileSize, FromId = m.PeerId, Token = cts.Token };
            m.LocalPath = path;
            SetFileState(m, "accepted");
            Send(m.PeerId, new Dictionary<string, object> { { "t", "fileresp" }, { "xfer", m.XferId }, { "accept", true } }, ok =>
            {
                if (ok) return;
                IncomingFile r;
                acceptedFiles.TryRemove(m.XferId, out r);
                TryDelete(path + ".part");
                if (m.FileState == "accepted") SetFileState(m, "failed", m.PeerName + " is offline");
            });
        }

        public void DeclineFile(ChatMessage m)
        {
            if (m == null || m.Mine || m.FileState != "offered") return;
            SetFileState(m, "declined");
            Send(m.PeerId, new Dictionary<string, object> { { "t", "fileresp" }, { "xfer", m.XferId }, { "accept", false } }, null);
        }

        public void CancelFile(ChatMessage m)
        {
            if (m == null) return;
            if (m.Mine && groupFiles.ContainsKey(m.XferId ?? "")) { StopGroupFile(m); return; }
            if (!m.Mine && m.FileState == "offered") { DeclineFile(m); return; }
            if (!m.CanCancel) return;
            if (m.FileState == "preparing") { SetFileState(m, "cancelled"); return; } // still zipping; nothing sent yet
            CancellationTokenSource cts;
            transfers.TryGetValue(m.XferId, out cts);
            IncomingFile r;
            if (acceptedFiles.TryRemove(m.XferId, out r)) TryDelete(r.Path + ".part");
            SetFileState(m, "cancelled");
            // Tell the other side first, then drop the connection, so they see "Cancelled by …"
            // rather than a broken-connection error.
            Send(m.PeerId, new Dictionary<string, object> { { "t", "filecancel" }, { "xfer", m.XferId } }, ok =>
            {
                if (cts != null) cts.Cancel();
            });
        }

        void OnFileResp(Peer p, Dictionary<string, object> f)
        {
            KeyValuePair<Conversation, ChatMessage> shared;
            if (groupFiles.TryGetValue(Json.Str(f, "xfer") ?? "", out shared)) { OnGroupFileResp(p, f, shared.Key, shared.Value); return; }
            ChatMessage m;
            if (!outgoingFiles.TryGetValue(Json.Str(f, "xfer") ?? "", out m) || m.PeerId != p.Id || m.FileState != "waiting") return;
            if (!Json.Bool(f, "accept")) { SetFileState(m, "declined"); return; }

            var cts = new CancellationTokenSource();
            transfers[m.XferId] = cts;
            m.TransferStarted = DateTime.UtcNow;
            SetFileState(m, "transferring");
            Net.SendFileAsync(p.Address, p.Port, m.XferId, m.UploadPath ?? m.LocalPath, m.FileSize, cts.Token,
                    (done, total) => Post(() => UpdateProgress(m, done, total)))
               .ContinueWith(t => Post(() =>
               {
                   if (m.FileState != "transferring") return;
                   string err = t.Status == TaskStatus.RanToCompletion ? t.Result : "Transfer failed";
                   if (err == null) { m.Progress = 100; SetFileState(m, "done"); return; }
                   // Give a "cancelled" notice from the receiver a moment to arrive before calling it a failure.
                   var wait = new Timer(_ => Post(() => { if (m.FileState == "transferring") SetFileState(m, "failed", err); }));
                   wait.Change(1500, Timeout.Infinite);
               }));
        }

        void OnFileCancel(Peer p, Dictionary<string, object> f)
        {
            var xfer = Json.Str(f, "xfer") ?? "";
            ChatMessage m;
            if (!incomingFiles.TryGetValue(xfer, out m) && !outgoingFiles.TryGetValue(xfer, out m)) return;
            if (m.PeerId != p.Id || !(m.CanCancel || m.FileState == "offered")) return;
            CancellationTokenSource cts;
            if (transfers.TryGetValue(xfer, out cts)) cts.Cancel();
            IncomingFile r;
            if (acceptedFiles.TryRemove(xfer, out r)) TryDelete(r.Path + ".part");
            SetFileState(m, "cancelled", "Cancelled by " + p.Name);
        }

        /// Called on a network thread when a peer starts streaming file data.
        IncomingFile ResolveIncoming(string xfer, string fromId)
        {
            IncomingFile r;
            if (xfer == null || !acceptedFiles.TryRemove(xfer, out r)) return null;
            if (r.FromId != fromId) { acceptedFiles.TryAdd(xfer, r); return null; }
            Post(() =>
            {
                ChatMessage m;
                if (incomingFiles.TryGetValue(xfer, out m) && m.FileState == "accepted")
                {
                    m.TransferStarted = DateTime.UtcNow;
                    SetFileState(m, "transferring");
                }
            });
            return r;
        }

        void OnIncomingProgress(string xfer, long done, long total)
        {
            ChatMessage m;
            if (incomingFiles.TryGetValue(xfer, out m) && m.FileState == "transferring") UpdateProgress(m, done, total);
        }

        void OnIncomingDone(string xfer, bool ok, string err)
        {
            ChatMessage m;
            if (!incomingFiles.TryGetValue(xfer, out m) || m.FileState == "cancelled") return;
            if (!ok) { SetFileState(m, "failed", err); return; }
            m.Progress = 100;
            if (!m.IsFolder) { SetFileState(m, "done"); return; }
            // A folder arrives as a zip: unpack it, then point the message at the folder.
            var zip = m.LocalPath;
            m.SpeedText = "unpacking…";
            Task.Run(() => Unzip(zip)).ContinueWith(t => Post(() =>
            {
                if (t.Status == TaskStatus.RanToCompletion)
                {
                    TryDelete(zip);
                    m.LocalPath = t.Result;
                    SetFileState(m, "done");
                }
                else SetFileState(m, "failed", "Couldn't unpack the folder");
            }));
        }

        static void UpdateProgress(ChatMessage m, long done, long total)
        {
            m.Progress = total > 0 ? done * 100.0 / total : 100;
            var secs = (DateTime.UtcNow - m.TransferStarted).TotalSeconds;
            m.SpeedText = secs > 0.3 ? Util.FormatSize((long)(done / secs)) + "/s" : "";
        }

        // The file that arrived last stands out in its chat for a few minutes, or until the next one arrives.
        internal TimeSpan NewFileFor = TimeSpan.FromMinutes(5);
        ChatMessage newFile;
        DateTime newFileAt;

        internal void MarkNewFile(ChatMessage m)
        {
            if (newFile != null) newFile.IsNewFile = false;
            newFile = m;
            newFileAt = DateTime.UtcNow;
            if (m != null) m.IsNewFile = true;
        }

        void SetFileState(ChatMessage m, string state, string err = null)
        {
            m.Error = err;
            m.FileState = state;
            if (state == "done" && !m.Mine && !m.IsGif) MarkNewFile(m);
            if (state == "done" || state == "failed" || state == "declined" || state == "cancelled")
            {
                transfers.Remove(m.XferId);
                if (m.UploadPath != null)
                {
                    TryDeleteDir(Path.GetDirectoryName(m.UploadPath)); // temporary zip of a sent folder
                    m.UploadPath = null;
                }
                Store.AppendHistory(m.ConvId, new Dictionary<string, object>
                {
                    { "upd", m.Id }, { "fstate", state }, { "path", m.LocalPath ?? "" }, { "err", err ?? "" }
                });
            }
        }

        static void TryDelete(string path) { try { File.Delete(path); } catch { } }

        // ================================================================ persistence

        void SaveContacts()
        {
            Store.SaveList("contacts.json", peers.Values.Select(p => new Dictionary<string, object>
            {
                { "id", p.Id }, { "name", p.Name }, { "host", p.Host }, { "user", p.User },
                { "ip", p.Address == null ? "" : p.Address.ToString() }, { "port", p.Port }, { "av", p.AvatarHash ?? "" },
                { "ips", p.Advertised.Select(a => a.ToString()).ToList() },
                { "seen", Util.UnixMs(p.LastSeen == default(DateTime) ? DateTime.UtcNow : p.LastSeen) }
            }));
        }

        void SaveGroups()
        {
            Store.SaveList("groups.json", convs.Values
                .Where(c => c.Kind == ConvKind.Group || c.Kind == ConvKind.Channel)
                .Select(c =>
                {
                    if (c.Kind == ConvKind.Group) return GroupInfo(c);
                    var d = ChannelInfo(c);
                    d["kind"] = "channel";
                    d["members"] = MemberList(c, c.Members);
                    d["unsub"] = c.Unsubscribed.ToList();
                    d["closed"] = c.Closed;
                    return d;
                }));
        }

        void SavePending()
        {
            Store.SaveList("pending.json", pending.Select(p => new Dictionary<string, object>
            {
                { "peer", p.PeerId }, { "conv", p.ConvId }, { "msg", p.MsgId }, { "frame", p.Frame }, { "created", p.Created }
            }));
        }

        // ================================================================ demo data (screenshots)

        internal Peer DemoPeer(string name, string status, string note, bool online, string host, string ip)
        {
            var p = new Peer
            {
                Id = Util.NewId(), Name = name, Status = status, Note = note ?? "", Online = online, Host = host,
                Address = ip == null ? null : IPAddress.Parse(ip), LastSeen = DateTime.UtcNow
            };
            peers[p.Id] = p;
            PersonConv(p).HistoryLoaded = true;
            Everyone.OnlineCount = OnlineCount;
            return p;
        }

        internal Conversation DemoConv(string id) { Conversation c; convs.TryGetValue(id, out c); return c; }

        internal void DemoAdd(Conversation c, ChatMessage m)
        {
            c.HistoryLoaded = true;
            m.ConvId = c.Id;
            m.ShowSender = ShowSenderFor(c, m);
            c.Messages.Add(m);
            if (m.Time > c.LastActivity) c.LastActivity = m.Time;
            c.Preview = PreviewOf(c, m);
            RecomputeDays(c);
        }

        internal Conversation DemoGroup(string name, params Peer[] members)
        {
            var c = new Conversation { Id = Util.NewId(), Kind = ConvKind.Group, GroupName = name, HistoryLoaded = true };
            c.Members.Add(MyId);
            foreach (var p in members) c.Members.Add(p.Id);
            AddConv(c);
            UpdateGroupSummary(c);
            return c;
        }

        internal Conversation DemoChannel(string name, Peer owner)
        {
            var c = new Conversation { Id = Util.NewId(), Kind = ConvKind.Channel, GroupName = name, HistoryLoaded = true, Audience = "all" };
            c.Admins.Add(owner == null ? MyId : owner.Id);
            c.IsAdmin = owner == null;
            AddConv(c);
            UpdateGroupSummary(c);
            return c;
        }
    }
}
