using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Hallway
{
    /// When to show the buttons over a screen being controlled. They'd be in the way of what's under them there, so they
    /// go away, and come back when the pointer rests at the top edge, in the middle (corners have close buttons).
    public sealed class EdgeBar
    {
        long since = -1, hideAt;
        public bool Visible { get; private set; }

        public void Show(long now, int ms) { Visible = true; hideAt = now + ms; since = -1; }

        /// x is measured from the middle, y from the top. edge: how close to the top counts; bottom and half: the space
        /// the buttons take up, where the pointer keeps them open.
        public void Update(double x, double y, bool inside, bool pressed, double edge, double bottom, double half, long now)
        {
            x = Math.Abs(x);
            if (!Visible)
            {
                if (!inside || pressed || y > edge || x > half) { since = -1; return; }
                if (since < 0) since = now;
                if (now - since >= 250) Show(now, 800);
                return;
            }
            if (inside && !pressed && y <= bottom && x <= half) hideAt = Math.Max(hideAt, now + 800);
            if (now >= hideAt) { Visible = false; since = -1; }
        }
    }

    /// Captures a monitor as a JPEG. Each app supplies its own (Windows: GDI, Mac: screencapture).
    public interface IScreenCapture
    {
        List<ScreenInfo> Screens();
        /// JPEG of the screen, scaled down to at most maxWidth pixels wide (0 = full size). Null if it couldn't be captured.
        byte[] Capture(int index, int maxWidth, int quality, bool cursor);
    }

    public class ScreenInfo
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Primary { get; set; }
        public string Label { get { return Name + " · " + Width + " × " + Height; } }
        public string LongLabel { get { return Label + (Primary ? " (main)" : ""); } }
    }

    /// My running screen share.
    public sealed class ScreenShare
    {
        public string Id;
        public Conversation Conv;
        public int Monitor;
        public string MonitorName;
        /// Peer ids allowed to watch; null = anyone (shared to Everyone).
        public HashSet<string> Allowed;
        public ChatMessage Msg;
        public readonly List<string> ViewerNames = new List<string>();
        public DateTime Started = DateTime.Now;

        internal readonly object Gate = new object();
        internal byte[] Latest;
        internal int Seq;
        internal int Viewers;
        internal bool Capturing;
        internal volatile bool Stopped;
        internal readonly List<TcpClient> Clients = new List<TcpClient>();

        /// Remote control: the viewer allowed to use my mouse and keyboard right now (null = nobody).
        volatile string controlledBy;
        public string ControlledBy { get { return controlledBy; } internal set { controlledBy = value; } }
        public string ControlledByName;
        /// Peer ids watching right now.
        internal readonly HashSet<string> ViewerIds = new HashSet<string>();
        /// Messages waiting to go to each viewer (e.g. clipboard text), sent by that viewer's stream loop.
        internal readonly Dictionary<string, Queue<Dictionary<string, object>>> Outboxes = new Dictionary<string, Queue<Dictionary<string, object>>>();
    }

    public partial class ChatService
    {
        /// Set by the app; null means this computer can't share its screen.
        public IScreenCapture ScreenCapture;
        ScreenShare share;
        public ScreenShare ActiveShare { get { return share; } }
        /// My share started, stopped, or someone started/stopped watching.
        /// A message was added somewhere (the chat list re-sorts, newest first).
        public event Action ActivityChanged;
        public event Action ShareChanged;
        /// Someone asked to see my screen (only raised when I'm not Busy and requests are allowed).
        public event Action<Peer> ScreenAsked;
        /// A share I may be watching has ended (screen id).
        public event Action<string> ScreenEnded;

        readonly Dictionary<string, ChatMessage> liveScreens = new Dictionary<string, ChatMessage>();
        readonly Dictionary<string, DateTime> screenAskSent = new Dictionary<string, DateTime>();
        readonly Dictionary<string, DateTime> screenAskReceived = new Dictionary<string, DateTime>();

        public static readonly int[] FpsChoices = { 4, 8, 15 };

        void RaiseShareChanged() { var h = ShareChanged; if (h != null) h(); }

        public bool CanShareScreen(Conversation c)
        {
            if (ScreenCapture == null || c == null) return false;
            if (c.Kind == ConvKind.Person) return c.IsOnline;
            return c.Kind == ConvKind.Group || c.Kind == ConvKind.Everyone;
        }

        public List<ScreenInfo> Screens()
        {
            if (ScreenCapture == null) return new List<ScreenInfo>();
            try { return ScreenCapture.Screens(); }
            catch (Exception ex) { L("screens: " + ex.Message); return new List<ScreenInfo>(); }
        }

        /// The screen to share without asking (from Settings), or -1 if the user should pick one.
        public int PreferredScreen(List<ScreenInfo> screens)
        {
            if (screens.Count == 0) return -1;
            if (screens.Count == 1) return screens[0].Index;
            var want = Settings.ScreenMonitor;
            if (want == null) return -1;
            var match = screens.FirstOrDefault(s => s.Index == want.Value);
            return match != null ? match.Index : -1;
        }

        /// Starts sharing a monitor with a person, a group or Everyone. Replaces any share already running.
        public ScreenShare StartShare(Conversation c, int monitor)
        {
            if (!CanShareScreen(c)) return null;
            var screens = Screens();
            if (screens.Count == 0) return null;
            var scr = screens.FirstOrDefault(x => x.Index == monitor) ?? screens.FirstOrDefault(x => x.Primary) ?? screens[0];
            StopShare();
            var s = new ScreenShare
            {
                Id = Util.NewId(), Conv = c, Monitor = scr.Index, MonitorName = scr.Label,
                Allowed = c.Kind == ConvKind.Everyone ? null : new HashSet<string>(Targets(c))
            };
            var m = new ChatMessage
            {
                Id = Util.NewId(), ConvId = c.Id, Kind = "screen", FromId = MyId, FromName = Settings.Name, Mine = true,
                Time = DateTime.Now, Text = "🖥 You shared your screen", ScreenId = s.Id, ScreenInfo = scr.Label
            };
            m.ScreenLive = true;
            s.Msg = m;
            share = s;
            AddMessage(c, m);
            var f = new Dictionary<string, object> { { "t", "screen" }, { "sid", s.Id }, { "id", m.Id }, { "info", scr.Label } };
            Decorate(c, f);
            foreach (var id in Targets(c)) Send(id, f, null);
            RaiseShareChanged();
            return s;
        }

        public void StopShare()
        {
            var s = share;
            if (s == null) return;
            share = null;
            s.Stopped = true;
            if (s.ControlledBy != null) { s.ControlledBy = null; ReleaseHeld(); }
            lock (s.Gate)
            {
                foreach (var cl in s.Clients) { try { cl.Close(); } catch { } }
                Monitor.PulseAll(s.Gate);
            }
            s.Msg.ScreenLive = false;
            s.Msg.ScreenViewers = null;
            var ids = s.Allowed != null ? s.Allowed.ToList() : peers.Values.Where(p => p.Online).Select(p => p.Id).ToList();
            foreach (var id in ids) Send(id, new Dictionary<string, object> { { "t", "screenend" }, { "sid", s.Id } }, null);
            RaiseShareChanged();
        }

        void UpdateViewers(ScreenShare s)
        {
            var n = s.ViewerNames;
            s.Msg.ScreenViewers = n.Count == 0 ? null
                : n.Count == 1 ? n[0] + " is watching"
                : n.Count == 2 ? n[0] + " and " + n[1] + " are watching"
                : n.Count + " people are watching";
            RaiseShareChanged();
        }

        // ---------------------------------------------------------------- sharer: streaming

        /// Runs on a network thread for as long as one viewer watches.
        void OnScreenWatch(TcpClient client, NetworkStream stream, Dictionary<string, object> f, IPAddress from)
        {
            var sid = Json.Str(f, "sid");
            var fromId = Json.Str(f, "from");
            // Check on the UI thread (that's where peers and the share live).
            var check = new TaskCompletionSource<Tuple<ScreenShare, Peer>>();
            Post(() =>
            {
                var s = share;
                Peer p;
                if (s == null || s.Stopped || s.Id != sid || fromId == null || !peers.TryGetValue(fromId, out p) ||
                    p.Address == null || !p.Address.Equals(from) || (s.Allowed != null && !s.Allowed.Contains(fromId)))
                {
                    check.TrySetResult(null);
                    return;
                }
                s.ViewerNames.Add(p.Name);
                UpdateViewers(s);
                check.TrySetResult(Tuple.Create(s, p));
            });
            if (!check.Task.Wait(5000) || check.Task.Result == null)
            {
                try { NetCore.SendRefused(stream); } catch { }
                return;
            }
            var share0 = check.Task.Result.Item1;
            var viewer = check.Task.Result.Item2;
            try
            {
                stream.WriteTimeout = 15000;
                NetCore.SendReady(stream);
                bool startCapture = false;
                var outbox = new Queue<Dictionary<string, object>>();
                lock (share0.Gate)
                {
                    share0.Clients.Add(client);
                    share0.Viewers++;
                    share0.ViewerIds.Add(viewer.Id);
                    share0.Outboxes[viewer.Id] = outbox;
                    if (!share0.Capturing) { share0.Capturing = true; startCapture = true; }
                }
                if (startCapture) new Thread(() => CaptureLoop(share0)) { IsBackground = true, Name = "screen-capture" }.Start();
                // Their mouse, keys and clipboard come back on the same connection (used only while they're allowed control).
                new Thread(() => InputLoop(stream, share0, viewer)) { IsBackground = true, Name = "screen-input" }.Start();

                int seen = 0;
                var lastClipCheck = DateTime.MinValue;
                while (!share0.Stopped)
                {
                    byte[] img = null;
                    var messages = new List<Dictionary<string, object>>();
                    bool controlling = share0.ControlledBy == viewer.Id;
                    lock (share0.Gate)
                    {
                        if (share0.Seq == seen && outbox.Count == 0 && !share0.Stopped) Monitor.Wait(share0.Gate, controlling ? 500 : 2000);
                        if (share0.Seq != seen) { img = share0.Latest; seen = share0.Seq; }
                        while (outbox.Count > 0) messages.Add(outbox.Dequeue());
                    }
                    if (share0.Stopped) break;
                    if (controlling && (DateTime.UtcNow - lastClipCheck).TotalMilliseconds >= 700)
                    {
                        lastClipCheck = DateTime.UtcNow;
                        var clip = ClipboardChanged(viewer.Id);
                        if (clip != null) messages.Add(new Dictionary<string, object> { { "t", "clip" }, { "s", clip } });
                    }
                    foreach (var m in messages) NetCore.WriteStreamMessage(stream, m);
                    if (img != null || messages.Count == 0) NetCore.WriteImage(stream, img); // null = keep-alive
                }
            }
            catch (Exception ex) { if (!share0.Stopped) L("screen viewer left: " + ex.Message); }
            finally
            {
                lock (share0.Gate)
                {
                    share0.Clients.Remove(client);
                    share0.Viewers--;
                    share0.ViewerIds.Remove(viewer.Id);
                    share0.Outboxes.Remove(viewer.Id);
                    Monitor.PulseAll(share0.Gate);
                }
                Post(() =>
                {
                    if (share0.ControlledBy == viewer.Id) EndControl(share0, viewer.Name + " stopped watching, so they no longer control your screen");
                    share0.ViewerNames.Remove(viewer.Name);
                    if (!share0.Stopped) UpdateViewers(share0); else RaiseShareChanged();
                });
            }
        }

        /// Captures while at least one person watches; unchanged screens aren't sent again.
        void CaptureLoop(ScreenShare s)
        {
            string lastHash = null;
            while (true)
            {
                lock (s.Gate)
                {
                    if (s.Stopped || s.Viewers <= 0) { s.Capturing = false; return; }
                }
                int started = Environment.TickCount;
                int fps = Math.Max(1, Math.Min(30, Settings.ScreenFps ?? 8));
                int maxWidth, quality;
                switch (Settings.ScreenQuality ?? 2)
                {
                    case 1: maxWidth = 1280; quality = 50; break;
                    case 3: maxWidth = 0; quality = 85; break;
                    default: maxWidth = 1920; quality = 70; break;
                }
                byte[] img = null;
                try { img = ScreenCapture.Capture(s.Monitor, maxWidth, quality, Settings.ScreenCursor ?? true); }
                catch (Exception ex) { L("capture: " + ex.Message); }
                if (img != null && img.Length > 0 && img.Length <= NetCore.MaxImage)
                {
                    var h = Util.ShortHash(img);
                    if (h != lastHash)
                    {
                        lastHash = h;
                        lock (s.Gate)
                        {
                            s.Latest = img;
                            s.Seq++;
                            Monitor.PulseAll(s.Gate);
                        }
                    }
                }
                int wait = 1000 / fps - (Environment.TickCount - started);
                if (wait > 0) Thread.Sleep(wait);
            }
        }

        // ---------------------------------------------------------------- viewer

        /// Watches a live share. onFrame gets each JPEG on a background thread; onEnd(reason) is called on the UI thread.
        /// Cancel the returned token source to stop watching.
        public ScreenWatch WatchScreen(ChatMessage m, Action<byte[]> onFrame, Action<string> onEnd)
        {
            return WatchScreen(m, onFrame, onEnd, null);
        }

        /// onMessage gets messages from the sharer (clipboard text while you control their screen), on the UI thread.
        public ScreenWatch WatchScreen(ChatMessage m, Action<byte[]> onFrame, Action<string> onEnd, Action<Dictionary<string, object>> onMessage)
        {
            Peer p;
            if (m == null || !m.ScreenLive || Net == null || !peers.TryGetValue(m.FromId ?? "", out p) || p.Address == null)
            {
                onEnd("This screen share has ended.");
                return null;
            }
            var watch = new ScreenWatch();
            var cts = watch.Cts;
            var net = Net;
            var addr = p.Address;
            int port = p.Port;
            var name = p.Name;
            var sid = m.ScreenId;
            new Thread(() =>
            {
                string reason = null;
                try
                {
                    string err;
                    var c = net.OpenScreen(addr, port, sid, out err);
                    if (c == null) reason = err == "refused" ? "This screen share has ended." : "Couldn't reach " + name + "'s computer.";
                    else
                    {
                        using (c)
                        using (cts.Token.Register(() => { try { c.Close(); } catch { } }))
                        {
                            var s = c.GetStream();
                            s.ReadTimeout = 15000;
                            watch.Stream = s;
                            while (!cts.IsCancellationRequested)
                            {
                                Dictionary<string, object> msg;
                                var img = NetCore.ReadStreamItem(s, out msg);
                                if (img == null) { reason = name + " stopped sharing."; break; }
                                if (msg != null) { if (onMessage != null) { var copy = msg; Post(() => onMessage(copy)); } }
                                else if (img.Length > 0) onFrame(img);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!cts.IsCancellationRequested) reason = name + " stopped sharing, or the connection dropped. (" + ex.Message + ")";
                }
                if (cts.IsCancellationRequested) return;
                Post(() =>
                {
                    if (reason != null && !reason.StartsWith("Couldn't", StringComparison.Ordinal)) EndLive(sid);
                    onEnd(reason ?? "The screen share ended.");
                });
            }) { IsBackground = true, Name = "screen-view" }.Start();
            return watch;
        }

        void EndLive(string sid)
        {
            ChatMessage m;
            if (sid == null || !liveScreens.TryGetValue(sid, out m)) return;
            liveScreens.Remove(sid);
            m.ScreenLive = false;
            var h = ScreenEnded;
            if (h != null) h(sid);
        }

        // ---------------------------------------------------------------- incoming frames

        void OnScreen(Peer p, Dictionary<string, object> f)
        {
            var sid = Json.Str(f, "sid");
            var id = Json.Str(f, "id");
            if (!Util.ValidId(sid) || !Util.ValidId(id) || !MarkSeen(id)) return;
            Conversation c;
            var g = Json.Obj(f, "group");
            if (g != null) c = GroupFromInfo(g, p);
            else if (Json.Bool(f, "everyone")) c = Everyone;
            else c = PersonConv(p);
            if (c == null) return;
            // Only one live share per person: a new one ends their previous one.
            foreach (var old in liveScreens.Where(kv => kv.Value.FromId == p.Id).Select(kv => kv.Key).ToList()) EndLive(old);
            var m = new ChatMessage
            {
                Id = id, ConvId = c.Id, Kind = "screen", FromId = p.Id, FromName = p.Name, Time = DateTime.Now,
                Text = "🖥 Sharing their screen", ScreenId = sid, ScreenInfo = Util.Clean(Json.Str(f, "info"), 80)
            };
            m.ScreenLive = true;
            liveScreens[sid] = m;
            AddIncoming(c, m);
            if (c.Kind == ConvKind.Person) RemoteShareArrived(p, m);
        }

        void OnScreenEnd(Peer p, Dictionary<string, object> f)
        {
            var sid = Json.Str(f, "sid");
            ChatMessage m;
            if (sid != null && liveScreens.TryGetValue(sid, out m) && m.FromId == p.Id) EndLive(sid);
        }

        /// Shares from people who went offline are over.
        void EndSharesFromOffline()
        {
            foreach (var kv in liveScreens.ToList())
            {
                Peer p;
                if (!peers.TryGetValue(kv.Value.FromId ?? "", out p) || !p.Online) EndLive(kv.Key);
            }
        }

        static void L(string s) { var h = NetCore.Log; if (h != null) h(s); }

        // ---------------------------------------------------------------- "can I see your screen?"

        public int ScreenAskWait(Conversation c)
        {
            DateTime last;
            if (c == null || !screenAskSent.TryGetValue(c.Id, out last)) return 0;
            var left = 30 - (DateTime.UtcNow - last).TotalSeconds;
            return left > 0 ? (int)Math.Ceiling(left) : 0;
        }

        public bool AskForScreen(Conversation c) { return AskForScreen(c, false); }

        /// control: ask to see and control it in one go (see AskForRemote).
        bool AskForScreen(Conversation c, bool control)
        {
            if (c == null || c.Kind != ConvKind.Person || !c.IsOnline || ScreenAskWait(c) > 0) return false;
            screenAskSent[c.Id] = DateTime.UtcNow;
            var f = new Dictionary<string, object> { { "t", "screenask" } };
            if (control) f["control"] = true; // versions before 1.10 ignore this and just ask to see the screen
            Send(c.Peer.Id, f, null);
            AddSystem(c, control ? "You asked to control " + c.Peer.Name + "'s computer" : "You asked to see " + c.Peer.Name + "'s screen");
            return true;
        }

        void OnScreenAsk(Peer p, Dictionary<string, object> f)
        {
            var now = DateTime.UtcNow;
            DateTime last;
            if (screenAskReceived.TryGetValue(p.Id, out last) && (now - last).TotalSeconds < 30) return;
            screenAskReceived[p.Id] = now;
            var c = PersonConv(p);
            bool control = Json.Bool(f, "control");
            var wanted = control ? " asked to control your computer" : " asked to see your screen";
            string why = null;
            if (control && ScreenInput == null) why = "nocontrol";
            else if (ScreenCapture == null) why = "unsupported";
            else if (!(Settings.ScreenRequests ?? true)) why = "off";
            else if (Settings.Status == "busy") why = "busy";
            if (why != null)
            {
                Send(p.Id, new Dictionary<string, object> { { "t", "screendeny" }, { "why", why } }, null);
                AddSystem(c, p.Name + wanted +
                             (why == "busy" ? " while you were Busy" : why == "off" ? " (screen requests are turned off in Settings)" : ""));
                return;
            }
            AddSystem(c, (control ? "🖱 " : "🖥 ") + p.Name + wanted);
            if (c != ActiveConversation || !AppActive) c.Unread++;
            var h = control ? RemoteAsked : ScreenAsked;
            if (h != null) h(p);
        }

        public void DeclineScreen(Peer p)
        {
            if (p == null) return;
            Send(p.Id, new Dictionary<string, object> { { "t", "screendeny" }, { "why", "declined" } }, null);
            AddSystem(PersonConv(p), "You didn't share your screen with " + p.Name);
        }

        void OnScreenDeny(Peer p, Dictionary<string, object> f)
        {
            var why = Json.Str(f, "why");
            bool control = remoteWanted.Remove(p.Id);
            string text;
            switch (why)
            {
                case "busy": text = p.Name + " is Busy and can't share their screen right now"; break;
                case "off": text = p.Name + " isn't accepting screen requests"; break;
                case "unsupported": text = p.Name + "'s computer can't share its screen"; break;
                case "nocontrol": text = p.Name + "'s computer can't be controlled remotely (only Windows PCs can, for now)"; break;
                default: text = p.Name + (control ? " didn't allow remote control" : " didn't share their screen"); break;
            }
            AddSystem(PersonConv(p), text);
        }
    }
}
