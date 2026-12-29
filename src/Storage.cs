using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Hallway
{
    public class Settings
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Note { get; set; }
        public string Status { get; set; }
        public string DownloadDir { get; set; }
        public bool Sounds { get; set; }
        public bool Popups { get; set; }
        public bool Dark { get; set; }
        public bool AutoAway { get; set; }
        public bool TrayHintShown { get; set; }
        public List<string> ExtraAddresses { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        /// Installed font family to use, or null for the default.
        public string FontName { get; set; }
        /// Base text size in points (0 = default).
        public double FontSize { get; set; }
        /// Start with Windows; null means "not decided" and counts as on.
        public bool? StartWithWindows { get; set; }
        /// Version id of my profile photo (the file is avatar-{hash}.jpg in the data folder), or null.
        public string AvatarHash { get; set; }
        /// Let senders know when I've seen their messages (null = on).
        public bool? ReadReceipts { get; set; }
        /// Accept incoming files without asking (programs and scripts always ask).
        public bool AutoAcceptFiles { get; set; }
        /// Size limit for auto-accept in MB: 0 = any size, null = default (1 GB).
        public int? AutoAcceptMaxMB { get; set; }
        /// GIFs up to 10 MB arrive without asking, like text (null = on).
        public bool? AutoGifs { get; set; }
        /// GIFs in view play by themselves (null = on); otherwise only under the pointer.
        public bool? PlayGifs { get; set; }
        /// Look up links I send and show their previews (null = on).
        public bool? LinkPreviews { get; set; }
        /// Our Jira, e.g. "http://192.168.1.5:8080", and my personal access token for it (encrypted).
        public string JiraUrl { get; set; }
        public string JiraToken { get; set; }
        /// Show the window minimised in the taskbar when a message arrives while it's hidden (null = on).
        public bool? TaskbarOnMessage { get; set; }
        // screen sharing
        /// Monitor to share (index into the screen list); null = ask each time when there's more than one.
        public int? ScreenMonitor { get; set; }
        public int? ScreenFps { get; set; }
        /// 1 = data saver, 2 = balanced, 3 = sharp.
        public int? ScreenQuality { get; set; }
        public bool? ScreenCursor { get; set; }
        /// Colleagues may ask to see my screen (I still have to agree each time).
        public bool? ScreenRequests { get; set; }
        /// Most recently picked emoji first.
        public List<string> RecentEmoji { get; set; }
        /// People whose direct messages, files, buzzes and screen requests are ignored.
        public List<string> Blocked { get; set; }
        /// "persian" or "western" dates; null = Persian when the computer's region is Iran.
        public string DateStyle { get; set; }
        /// Look for new versions and install them (null = on).
        public bool? AutoUpdate { get; set; }
        /// The version that ran last, to show what's new after an update.
        public string LastVersion { get; set; }
        /// Chats kept at the top of the list, in this order.
        public List<string> PinnedChats { get; set; }
    }

    /// Everything lives as small JSON files under %APPDATA%\Hallway.
    /// Chat history is one append-only JSON-lines file per conversation.
    public class Store
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        public readonly string Dir;
        public readonly string AvatarDir;
        readonly string historyDir;
        readonly object fileLock = new object();

        public bool IsNew { get; private set; }

        public Store(string dir)
        {
            Dir = dir;
            historyDir = Path.Combine(dir, "history");
            Directory.CreateDirectory(historyDir);
            AvatarDir = Path.Combine(dir, "avatars");
            Directory.CreateDirectory(AvatarDir);
        }

        public static string DefaultDir(string profile)
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            // macOS: the usual place for app data is ~/Library/Application Support.
            var library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library");
            if (!Util.IsWindows && Directory.Exists(library)) root = Path.Combine(library, "Application Support");
            var suffix = string.IsNullOrEmpty(profile) ? "" : "-" + profile;
            var dir = Path.Combine(root, Brand.Name + suffix);
            // Moving from the old "Hallway" name: bring chats, contacts and settings along.
            var old = Path.Combine(root, "Hallway" + suffix);
            if (!Directory.Exists(dir) && Directory.Exists(old))
            {
                try { Directory.Move(old, dir); }
                catch { return old; }
            }
            return dir;
        }

        string P(string name) { return Path.Combine(Dir, name); }
        string H(string convId) { return Path.Combine(historyDir, convId + ".jsonl"); }

        public Settings LoadSettings()
        {
            Settings s = null;
            try
            {
                var path = P("settings.json");
                if (File.Exists(path)) s = Json.Read<Settings>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { }
            if (s == null)
            {
                IsNew = true;
                s = new Settings { Sounds = true, Popups = true, AutoAway = true };
            }
            if (!Util.ValidId(s.Id)) s.Id = Util.NewId();
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = Util.DefaultDisplayName();
            if (s.Status != "busy") s.Status = "available";
            if (s.ExtraAddresses == null) s.ExtraAddresses = new List<string>();
            SaveSettings(s);
            return s;
        }

        public void SaveSettings(Settings s) { WriteAtomic(P("settings.json"), Json.Write(s)); }

        public List<Dictionary<string, object>> LoadList(string name)
        {
            try
            {
                var path = P(name);
                if (!File.Exists(path)) return new List<Dictionary<string, object>>();
                return Json.Read<List<Dictionary<string, object>>>(File.ReadAllText(path, Encoding.UTF8))
                       ?? new List<Dictionary<string, object>>();
            }
            catch { return new List<Dictionary<string, object>>(); }
        }

        public void SaveList(string name, IEnumerable<Dictionary<string, object>> items)
        {
            WriteAtomic(P(name), Json.Write(items.ToList()));
        }

        public void AppendHistory(string convId, Dictionary<string, object> d)
        {
            if (!Util.ValidId(convId)) return;
            lock (fileLock)
            {
                try { File.AppendAllText(H(convId), Json.Write(d) + "\n", Utf8); }
                catch { }
            }
        }

        /// Reads a conversation's history, applying later state updates ("upd" lines) to their messages
        /// and dropping messages that were deleted.
        public List<Dictionary<string, object>> ReadHistory(string convId)
        {
            var result = new List<Dictionary<string, object>>();
            if (!Util.ValidId(convId)) return result;
            var path = H(convId);
            string[] lines;
            lock (fileLock)
            {
                if (!File.Exists(path)) return result;
                try { lines = File.ReadAllLines(path, Encoding.UTF8); }
                catch { return result; }
            }
            var byId = new Dictionary<string, Dictionary<string, object>>();
            foreach (var line in lines)
            {
                if (line.Length == 0) continue;
                Dictionary<string, object> d;
                try { d = Json.Read(line); } catch { continue; }
                if (d == null) continue;
                var upd = Json.Str(d, "upd");
                if (upd != null)
                {
                    Dictionary<string, object> target;
                    if (byId.TryGetValue(upd, out target))
                        foreach (var kv in d) if (kv.Key != "upd") target[kv.Key] = kv.Value;
                    continue;
                }
                var id = Json.Str(d, "id");
                if (id == null || byId.ContainsKey(id)) continue;
                byId[id] = d;
                result.Add(d);
            }
            return result.Where(d => !Json.Bool(d, "deleted")).ToList();
        }

        /// Time of the newest message in a conversation (UTC), read from the end of its history file.
        public DateTime LastMessageTime(string convId)
        {
            var d = LastMessage(convId);
            return d == null ? DateTime.MinValue : Util.FromUnixMs(Json.Long(d, "ts", 0));
        }

        /// The newest message in a conversation (with later edits applied), read from the end of its history file.
        public Dictionary<string, object> LastMessage(string convId)
        {
            if (!Util.ValidId(convId)) return null;
            var path = H(convId);
            byte[] tail;
            lock (fileLock)
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int n = (int)Math.Min(fs.Length, 16384);
                        fs.Seek(-n, SeekOrigin.End);
                        tail = new byte[n];
                        int read = 0;
                        while (read < n) { int r = fs.Read(tail, read, n - read); if (r <= 0) break; read += r; }
                    }
                }
                catch { return null; }
            }
            var lines = Encoding.UTF8.GetString(tail).Split('\n');
            // Newest first. Later "upd" lines change or delete earlier messages, so collect them on the way.
            var deleted = new HashSet<string>();
            var changes = new Dictionary<string, Dictionary<string, object>>();
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '{') continue;
                Dictionary<string, object> d;
                try { d = Json.Read(line); } catch { continue; } // the first line may be cut in half
                if (d == null) continue;
                var upd = Json.Str(d, "upd");
                if (upd != null)
                {
                    if (Json.Bool(d, "deleted")) deleted.Add(upd);
                    Dictionary<string, object> ch;
                    if (!changes.TryGetValue(upd, out ch)) changes[upd] = ch = new Dictionary<string, object>();
                    foreach (var kv in d) if (kv.Key != "upd" && !ch.ContainsKey(kv.Key)) ch[kv.Key] = kv.Value; // newest wins
                    continue;
                }
                var id = Json.Str(d, "id");
                if (id == null || deleted.Contains(id) || Json.Long(d, "ts", 0) <= 0) continue;
                Dictionary<string, object> later;
                if (changes.TryGetValue(id, out later)) foreach (var kv in later) d[kv.Key] = kv.Value;
                return d;
            }
            return null;
        }

        public void DeleteHistory(string convId)
        {
            if (!Util.ValidId(convId)) return;
            lock (fileLock)
            {
                try { File.Delete(H(convId)); } catch { }
            }
        }

        void WriteAtomic(string path, string content)
        {
            lock (fileLock)
            {
                var tmp = path + ".tmp";
                try
                {
                    File.WriteAllText(tmp, content, Utf8);
                    if (File.Exists(path))
                    {
                        try { File.Replace(tmp, path, null); }
                        catch { File.Copy(tmp, path, true); File.Delete(tmp); }
                    }
                    else File.Move(tmp, path);
                }
                catch { }
            }
        }
    }
}
