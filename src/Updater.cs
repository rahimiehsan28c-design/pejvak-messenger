using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Hallway
{
    /// What changed in one version, in Persian (CHANGELOG.fa.md).
    public sealed class ChangeEntry
    {
        public string Version;
        public DateTime Date;
        public readonly List<string> Items = new List<string>();

        /// "نسخهٔ ۱.۱۰.۰"
        public string Title { get { return "نسخهٔ " + Dates.PersianDigits(Version); } }
        public string DateText { get { return Date == DateTime.MinValue ? "" : Dates.PersianDate(Date, true); } }
    }

    public static class Changelog
    {
        static readonly Regex Heading = new Regex(@"^##\s+(\d+(?:\.\d+){1,3})\s*(?:\((\d{4}-\d\d-\d\d)\))?\s*$", RegexOptions.CultureInvariant);

        /// Reads "## 1.10.0 (2026-12-29)" headings followed by "- …" lines; everything else is ignored.
        public static List<ChangeEntry> Parse(string markdown)
        {
            var r = new List<ChangeEntry>();
            foreach (var raw in (markdown ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                var m = Heading.Match(line);
                if (m.Success)
                {
                    r.Add(new ChangeEntry { Version = m.Groups[1].Value, Date = ParseDate(m.Groups[2].Value) });
                    continue;
                }
                if (line.StartsWith("- ", StringComparison.Ordinal) && r.Count > 0) r[r.Count - 1].Items.Add(line.Substring(2).Trim());
            }
            return r;
        }

        /// The changelog built into this copy of the app.
        public static List<ChangeEntry> BuiltIn()
        {
            foreach (var name in new[] { "Hallway.changelog", "changelog" })
            {
                using (var s = typeof(Changelog).Assembly.GetManifestResourceStream(name))
                {
                    if (s == null) continue;
                    using (var r = new StreamReader(s, Encoding.UTF8)) return Parse(r.ReadToEnd());
                }
            }
            return new List<ChangeEntry>();
        }

        internal static DateTime ParseDate(string s)
        {
            DateTime d;
            return DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }
    }

    public sealed class UpdateFile
    {
        public string Name;
        public long Size;
        public string Sha256;
    }

    /// update.json, made with every release: the version, its files with their checksums, and the Persian changelog.
    public sealed class UpdateInfo
    {
        public string Version;
        /// Pushed by the publisher: installs after a short countdown instead of when it suits.
        public bool Push;
        public readonly Dictionary<string, UpdateFile> Files = new Dictionary<string, UpdateFile>();
        public List<ChangeEntry> Notes = new List<ChangeEntry>();

        static readonly Regex VersionRx = new Regex(@"^\d{1,5}(\.\d{1,5}){1,3}$", RegexOptions.CultureInvariant);
        static readonly Regex HashRx = new Regex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
        static readonly Regex NameRx = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,150}$", RegexOptions.CultureInvariant);
        public const long MaxFile = 400L * 1024 * 1024;

        public static bool IsVersion(string s) { return s != null && VersionRx.IsMatch(s); }

        /// Null when it isn't a valid update description.
        public static UpdateInfo Parse(string json)
        {
            Dictionary<string, object> d;
            try { d = Json.Read(json); } catch { return null; }
            if (d == null) return null;
            var u = new UpdateInfo { Version = Json.Str(d, "version"), Push = Json.Bool(d, "push") };
            if (u.Version == null || !VersionRx.IsMatch(u.Version)) return null;
            var files = Json.Obj(d, "files");
            if (files == null) return null;
            foreach (var key in files.Keys)
            {
                var f = Json.Obj(files, key);
                if (f == null) continue;
                var file = new UpdateFile { Name = Json.Str(f, "name"), Size = Json.Long(f, "size", 0), Sha256 = (Json.Str(f, "sha256") ?? "").ToLowerInvariant() };
                if (file.Name == null || !NameRx.IsMatch(file.Name) || !HashRx.IsMatch(file.Sha256) || file.Size <= 0 || file.Size > MaxFile) continue;
                u.Files[key] = file;
            }
            var notes = Json.List(d, "notes");
            if (notes != null)
                foreach (var o in notes)
                {
                    var n = o as Dictionary<string, object>;
                    if (n == null || u.Notes.Count >= 30) continue;
                    var e = new ChangeEntry { Version = Json.Str(n, "version"), Date = Changelog.ParseDate(Json.Str(n, "date") ?? "") };
                    if (e.Version == null || !VersionRx.IsMatch(e.Version)) continue;
                    var items = Json.List(n, "items");
                    if (items != null) foreach (var i in items) { var t = Util.Clean(i as string, 600); if (t != null && e.Items.Count < 60) e.Items.Add(t); }
                    u.Notes.Add(e);
                }
            return u;
        }

        /// True when version a is newer than b ("1.10.0" is newer than "1.9.0").
        public static bool IsNewer(string a, string b)
        {
            int[] x = Parts(a), y = Parts(b);
            for (int i = 0; i < 4; i++) if (x[i] != y[i]) return x[i] > y[i];
            return false;
        }

        static int[] Parts(string v)
        {
            var r = new int[4];
            var p = (v ?? "").Split('.');
            for (int i = 0; i < 4 && i < p.Length; i++) int.TryParse(p[i], NumberStyles.None, CultureInfo.InvariantCulture, out r[i]);
            return r;
        }
    }

    public enum UpdateState { Idle, UpToDate, Downloading, Ready, Failed }

    /// A new version kept on this computer: its signed description and the files we have of it.
    public sealed class UpdateOffer
    {
        public UpdateInfo Info;
        public string Json, Signature;
        /// Platform ("windows", "mac-arm64"…) → the checked file on this disk.
        public readonly Dictionary<string, string> Files = new Dictionary<string, string>();
    }

    /// A colleague's computer that says it has a new version.
    public sealed class UpdateSource
    {
        public string Id, Name, Version;
        public string[] Platforms;
        public bool Push;
        /// Returns { json, signature }; throws when they can't be reached.
        public Func<string[]> Describe;
        /// Writes the file to the stream, reporting bytes so far.
        public Action<UpdateFile, Stream, Action<long>> Download;
    }

    /// Spreads new versions over the office network; the internet is never used. One computer is given the release
    /// (Settings → Push to everyone), the others copy it from there, and each one that has it passes it on.
    /// Anyone on the network could offer a file, so the only thing trusted is the signature: update.json must be signed
    /// with the private key that belongs to UpdateKey.Public, and every file must match the checksum in it.
    public sealed class Updater
    {
        /// Only changed by tests.
        internal static string PublicKey = UpdateKey.Public;
        const int MaxDescription = 500000, MaxUploads = 4;

        readonly string dir, platform, current;
        readonly Action<Action> post;
        readonly Dictionary<string, DateTime> skipUntil = new Dictionary<string, DateTime>();
        volatile UpdateOffer offer;
        int busy, uploads;

        public UpdateState State { get; private set; }
        /// The newer version found (while downloading and once ready).
        public UpdateInfo Update { get; private set; }
        /// The checked file, when ready.
        public string FilePath { get; private set; }
        public int Percent { get; private set; }
        public string Error { get; private set; }
        /// What this computer can pass on to others (null: nothing).
        public UpdateOffer Offer { get { return offer; } }
        /// False for builds without a signing key: they can't check an update, so they never take one.
        public static bool Enabled { get { return !string.IsNullOrEmpty(PublicKey); } }
        /// Raised on the UI thread.
        public event Action Changed;

        /// platform: the key in update.json's "files", e.g. "windows" or "mac-arm64".
        public Updater(string dataDir, string platform, string currentVersion, Action<Action> post)
        {
            dir = Path.Combine(dataDir, "updates");
            this.platform = platform;
            current = currentVersion;
            this.post = post;
            // What was downloaded or shared earlier is offered again after a restart.
            Work("Reading the saved update failed: ", () =>
            {
                string json, sig;
                ReadSigned(dir, out json, out sig);
                var o = Load(dir, json, sig, true);
                if (o != null && UpdateInfo.IsNewer(current, o.Info.Version)) o = null;
                if (o == null) { Clean(null); return; }
                offer = o;
                post(ShowOffer);
            }, null);
        }

        /// The version another computer must beat to be interesting.
        string Baseline
        {
            get
            {
                var o = offer;
                return o != null && o.Files.ContainsKey(platform) && UpdateInfo.IsNewer(o.Info.Version, current) ? o.Info.Version : current;
            }
        }

        /// Newer than what we have, or the same new version now pushed.
        bool Better(string version, bool push)
        {
            var o = offer;
            return UpdateInfo.IsNewer(version, Baseline) || push && o != null && !o.Info.Push && version == o.Info.Version && version == Baseline && version != current;
        }

        bool Interesting(UpdateSource s, bool ignoreSkips)
        {
            if (!Better(s.Version, s.Push) || !s.Platforms.Contains(platform)) return false;
            DateTime until;
            lock (skipUntil) return ignoreSkips || !skipUntil.TryGetValue(s.Id, out until) || DateTime.UtcNow >= until;
        }

        /// Someone has a newer version worth getting now.
        public bool Wants(IEnumerable<UpdateSource> sources) { return Enabled && sources.Any(s => Interesting(s, false)); }

        /// Gets the newest version the sources have. Does nothing if that's already going on.
        /// asked: the person clicked "Check for updates".
        public void Check(List<UpdateSource> sources, bool asked)
        {
            Work("update: ", () =>
            {
                if (!Enabled) throw new InvalidDataException("This copy was built without an update key, so it can't update itself.");
                string problem = null;
                foreach (var s in sources.Where(x => Interesting(x, asked)).OrderByDescending(x => x.Version, new VersionOrder()).ToList())
                {
                    try
                    {
                        if (Get(s)) { post(ShowOffer); return; }
                    }
                    catch (Exception ex)
                    {
                        Log("update from " + s.Name + ": " + ex.Message);
                        problem = ex is InvalidDataException ? ex.Message : "Couldn't get version " + s.Version + " from " + s.Name + ". It will be tried again.";
                        lock (skipUntil) skipUntil[s.Id] = DateTime.UtcNow.AddMinutes(ex is InvalidDataException ? 30 : 2);
                    }
                }
                post(() => { if (!ShowReady()) SetState(problem == null ? UpdateState.UpToDate : UpdateState.Failed, problem); });
            }, null);
        }

        sealed class VersionOrder : IComparer<string>
        {
            public int Compare(string a, string b) { return UpdateInfo.IsNewer(a, b) ? 1 : UpdateInfo.IsNewer(b, a) ? -1 : 0; }
        }

        bool Get(UpdateSource s)
        {
            var d = s.Describe();
            var info = Verify(d[0], d[1]);
            if (info == null) throw new InvalidDataException("The update offered by " + s.Name + " isn't signed by the publisher, so it wasn't used.");
            UpdateFile f;
            if (!Better(info.Version, info.Push) || !info.Files.TryGetValue(platform, out f))
                throw new InvalidDataException("The update offered by " + s.Name + " isn't for this computer.");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, info.Version + "-" + f.Name);
            if (!Matches(path, f))
            {
                post(() => { Update = info; FilePath = null; Percent = 0; SetState(UpdateState.Downloading, null); });
                var part = path + ".part";
                try
                {
                    int shown = 0;
                    using (var fs = File.Create(part))
                        s.Download(f, fs, done =>
                        {
                            int pct = (int)(done * 100 / f.Size);
                            if (pct < shown + 2) return;
                            shown = pct;
                            post(() => { Percent = pct; RaiseChanged(); });
                        });
                    if (!Matches(part, f)) throw new InvalidDataException("The update from " + s.Name + " was damaged, so it wasn't used.");
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(part, path);
                }
                finally { try { File.Delete(part); } catch { } }
            }
            var o = new UpdateOffer { Info = info, Json = d[0], Signature = d[1] };
            o.Files[platform] = path;
            Keep(o);
            Log("update: version " + info.Version + " copied from " + s.Name + " and checked");
            return true;
        }

        /// Takes a release folder (made by release.cmd: update.json and the programs), signs it and offers it to the
        /// network. sign: turns the description into its signature (null: update.sig is already there).
        /// push: everyone installs it after a countdown. done gets null, or what went wrong.
        public void Share(string folder, Func<string, string> sign, bool push, Action<string> done)
        {
            bool started = Work("update: sharing failed: ", () =>
            {
                if (!Enabled) throw new InvalidDataException("This copy was built without an update key. Build it with release.cmd first.");
                string json, sig;
                if (sign == null) ReadSigned(folder, out json, out sig);
                else
                {
                    var path = Path.Combine(folder, "update.json");
                    var d = File.Exists(path) ? Json.Read(File.ReadAllText(path, Encoding.UTF8)) : null;
                    if (d == null) throw new InvalidDataException("There's no update.json in that folder. Choose the folder release.cmd made.");
                    d["push"] = push;
                    json = Json.Write(d);
                    sig = sign(json);
                }
                var from = Load(folder, json, sig, false);
                if (from == null) throw new InvalidDataException("This isn't a complete release for the key in this app. Make it again with release.cmd.");
                if (UpdateInfo.IsNewer(current, from.Info.Version)) throw new InvalidDataException("That's version " + from.Info.Version + ", older than this one (" + current + ").");
                Directory.CreateDirectory(dir);
                var o = new UpdateOffer { Info = from.Info, Json = from.Json, Signature = from.Signature };
                foreach (var kv in from.Files)
                {
                    var f = from.Info.Files[kv.Key];
                    var path = Path.Combine(dir, from.Info.Version + "-" + f.Name);
                    if (!Matches(path, f))
                    {
                        File.Copy(kv.Value, path, true);
                        if (!Matches(path, f)) throw new IOException("Copying " + f.Name + " failed.");
                    }
                    o.Files[kv.Key] = path;
                }
                Keep(o);
                Log("update: sharing version " + o.Info.Version + " (" + string.Join(", ", o.Files.Keys.ToArray()) + ")");
                post(() => { ShowOffer(); done(null); });
            }, done);
            if (!started) done("An update is being copied right now. Try again in a moment.");
        }

        // ---------------------------------------------------------------- passing it on

        /// Answers a colleague's computer, on a network thread: "info" gets the signed description, a checksum gets that file.
        public void Serve(Stream s, string what)
        {
            var o = offer;
            if (o == null) { NetCore.SendRefused(s); return; }
            if (what == "info")
            {
                NetCore.WriteMessage(s, new Dictionary<string, object> { { "app", NetCore.AppTag }, { "t", "ready" }, { "json", o.Json }, { "sig", o.Signature } });
                return;
            }
            var key = o.Files.Keys.FirstOrDefault(k => o.Info.Files[k].Sha256 == what);
            if (key == null) { NetCore.SendRefused(s); return; }
            try
            {
                if (Interlocked.Increment(ref uploads) > MaxUploads) { NetCore.SendRefused(s); return; } // they'll try someone else, or again later
                using (var fs = new FileStream(o.Files[key], FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    NetCore.SendReady(s);
                    fs.CopyTo(s, 1 << 16);
                    s.Flush();
                }
            }
            finally { Interlocked.Decrement(ref uploads); }
        }

        // ---------------------------------------------------------------- checking and keeping files

        /// The description, if it's signed with the publisher's key; otherwise null.
        internal static UpdateInfo Verify(string json, string signature)
        {
            if (!Enabled || json == null || signature == null || json.Length > MaxDescription) return null;
            try
            {
                using (var rsa = RSA.Create())
                {
                    rsa.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(PublicKey), Exponent = new byte[] { 1, 0, 1 } });
                    if (!rsa.VerifyData(Encoding.UTF8.GetBytes(json), Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return null;
                }
            }
            catch (FormatException) { return null; }
            catch (CryptographicException) { return null; }
            return UpdateInfo.Parse(json);
        }

        /// Reads the signed update.json in a folder (null when it's missing or the signature is wrong).
        internal static UpdateInfo ReadSigned(string folder, out string json, out string signature)
        {
            json = signature = null;
            string j = Path.Combine(folder, "update.json"), g = Path.Combine(folder, "update.sig");
            if (!File.Exists(j) || !File.Exists(g) || new FileInfo(j).Length > MaxDescription || new FileInfo(g).Length > 10000) return null;
            json = Encoding.UTF8.GetString(File.ReadAllBytes(j));
            signature = Encoding.UTF8.GetString(File.ReadAllBytes(g)).Trim();
            return Verify(json, signature);
        }

        /// The release in a folder, with the files that are there and match; null if there's nothing usable.
        static UpdateOffer Load(string folder, string json, string sig, bool kept)
        {
            var info = Verify(json, sig);
            if (info == null) return null;
            var o = new UpdateOffer { Info = info, Json = json, Signature = sig };
            foreach (var kv in info.Files)
            {
                var path = Path.Combine(folder, (kept ? info.Version + "-" : "") + kv.Value.Name);
                if (Matches(path, kv.Value)) o.Files[kv.Key] = path;
            }
            return o.Files.Count > 0 ? o : null;
        }

        void Keep(UpdateOffer o)
        {
            File.WriteAllBytes(Path.Combine(dir, "update.json"), Encoding.UTF8.GetBytes(o.Json));
            File.WriteAllBytes(Path.Combine(dir, "update.sig"), Encoding.UTF8.GetBytes(o.Signature));
            offer = o;
            Clean(o);
        }

        void Clean(UpdateOffer keep)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var p in Directory.GetFiles(dir))
                {
                    var name = Path.GetFileName(p);
                    if (keep != null && (name == "update.json" || name == "update.sig" || keep.Files.Values.Contains(p))) continue;
                    try { File.Delete(p); } catch { }
                }
            }
            catch { }
        }

        static bool Matches(string path, UpdateFile f)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != f.Size) return false;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path)) return Hex(sha.ComputeHash(fs)) == f.Sha256;
            }
            catch { return false; }
        }

        public static string HashOf(byte[] data)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(data));
        }

        static string Hex(byte[] hash) { return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant(); }

        // ---------------------------------------------------------------- state

        /// Runs one job at a time in the background. False if another is running.
        bool Work(string what, Action job, Action<string> failed)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
            new Thread(() =>
            {
                try { job(); }
                catch (Exception ex)
                {
                    Log(what + ex.Message);
                    var text = ex.Message;
                    post(() =>
                    {
                        if (failed != null) failed(text);
                        else if (!ShowReady()) SetState(UpdateState.Failed, text);
                    });
                }
                finally { Interlocked.Exchange(ref busy, 0); }
            }) { IsBackground = true, Name = "updater" }.Start();
            return true;
        }

        void ShowOffer() { if (!ShowReady()) SetState(UpdateState.UpToDate, null); }

        /// UI thread: "ready" if what we have is newer than what's running.
        bool ShowReady()
        {
            var o = offer;
            string path;
            if (o == null || !UpdateInfo.IsNewer(o.Info.Version, current) || !o.Files.TryGetValue(platform, out path)) { Update = null; FilePath = null; return false; }
            Update = o.Info;
            FilePath = path;
            Percent = 100;
            SetState(UpdateState.Ready, null);
            return true;
        }

        void SetState(UpdateState s, string error)
        {
            State = s;
            Error = error;
            RaiseChanged();
        }

        void RaiseChanged() { var h = Changed; if (h != null) h(); }
        static void Log(string s) { var h = NetCore.Log; if (h != null) h(s); }

        /// The text after "Version 1.10.0" in Settings.
        public string StatusText
        {
            get
            {
                if (!Enabled) return " · automatic updates aren't set up in this copy";
                var o = offer;
                var sharing = o != null ? " · passing " + o.Info.Version + " on to other computers" : "";
                switch (State)
                {
                    case UpdateState.Downloading: return " · copying " + Update.Version + " (" + Percent + "%)";
                    case UpdateState.Ready: return " · " + Update.Version + " is ready: close Settings to install it";
                    case UpdateState.Failed: return " · " + Error;
                    case UpdateState.UpToDate: return " · no newer version on the network" + sharing;
                    default: return sharing;
                }
            }
        }
    }

    /// Replaces the running Windows program file. Windows lets a running .exe be renamed (not overwritten), so the
    /// old one is moved aside, the new one takes its name, and the old one is deleted the next time the app starts.
    public static class ExeSwap
    {
        /// Reads the new file once, checks exactly those bytes, and puts them in place. Throws if anything fails,
        /// leaving the program that was there.
        public static void Install(string target, string newFile, UpdateFile expected)
        {
            var data = File.ReadAllBytes(newFile);
            if (data.Length != expected.Size || Updater.HashOf(data) != expected.Sha256) throw new InvalidDataException("The update file was changed after it was downloaded.");
            if (data.Length < 2 || data[0] != 'M' || data[1] != 'Z') throw new InvalidDataException("The update file isn't a Windows program.");
            CleanOld(target);
            string fresh = target + ".new", old = target + ".old";
            for (int i = 2; File.Exists(old); i++) old = target + ".old" + i; // still running for someone else
            File.WriteAllBytes(fresh, data);
            try
            {
                File.Move(target, old);
                try { Retry(() => File.Move(fresh, target)); }
                catch
                {
                    Retry(() => File.Move(old, target));
                    throw;
                }
            }
            finally { try { File.Delete(fresh); } catch { } }
        }

        /// Antivirus programs often hold a new .exe for a moment.
        static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException) { if (i >= 10) throw; }
                catch (UnauthorizedAccessException) { if (i >= 10) throw; }
                Thread.Sleep(200);
            }
        }

        public static void CleanOld(string target)
        {
            try
            {
                foreach (var p in Directory.GetFiles(Path.GetDirectoryName(target), Path.GetFileName(target) + ".old*"))
                    try { File.Delete(p); } catch { }
            }
            catch { }
        }

        /// False for folders like C:\Program Files, where replacing the program needs an administrator.
        public static bool CanWrite(string target)
        {
            try
            {
                var probe = Path.Combine(Path.GetDirectoryName(target), "pejvak-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch { return false; }
        }
    }
}
