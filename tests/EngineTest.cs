// End-to-end test of the messaging engine: runs two (or three) Hallway "instances" in one process,
// each on its own thread with its own data folder, talking over the real network stack.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Hallway;

class Node
{
    readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
    public ChatService Svc;
    public readonly string Dir;
    public readonly string Name;

    public Node(string name, string dir)
    {
        Name = name;
        Dir = dir;
        var t = new Thread(() =>
        {
            foreach (var a in queue.GetConsumingEnumerable())
            {
                try { a(); } catch (Exception ex) { Console.WriteLine("  [" + name + " error] " + ex); }
            }
        }) { IsBackground = true };
        t.Start();
    }

    public void Post(Action a) { queue.Add(a); }

    public T Run<T>(Func<T> f)
    {
        T r = default(T);
        var done = new ManualResetEventSlim();
        queue.Add(() => { try { r = f(); } finally { done.Set(); } });
        if (!done.Wait(15000)) throw new TimeoutException("node " + Name + " is stuck");
        return r;
    }

    public void Do(Action a) { Run(() => { a(); return 0; }); }

    public void Start() { Start(null); }

    public void Start(Action<ChatService> configure)
    {
        Do(() =>
        {
            Svc = new ChatService(new Store(Dir), Post);
            // Separate ports so the test never talks to a real Hallway running on this PC or network.
            Svc.UdpPort = 47950;
            Svc.TcpBasePort = 47951;
            if (configure != null) configure(Svc);
            Svc.Load();
            Svc.Settings.Name = Name;
            Svc.Settings.DownloadDir = Path.Combine(Dir, "downloads");
            Svc.AppActive = true;
            Svc.Start();
        });
    }

    public void Stop() { Do(() => Svc.Shutdown()); }
    public string Id { get { return Run(() => Svc.MyId); } }

    public Conversation Conv(string id) { return Run(() => Svc.Conversations.FirstOrDefault(c => c.Id == id)); }
    public Peer Peer(string id) { return Run(() => Svc.KnownPeers.FirstOrDefault(p => p.Id == id)); }
    public bool Sees(string id) { return Run(() => Svc.KnownPeers.Any(p => p.Id == id && p.Online)); }
}

/// Records what a remote controller does instead of moving the real mouse.
/// Writes GIFs for the tests, with a full LZW dictionary like real ones have.
static class Gif
{
    public static byte Pixel(int x, int y, int frame) { return (byte)((x * 7 + y * 13 + x * y + frame * 31) & 127); }

    public static byte[] Make(int w, int h, int frames, bool interlaced)
    {
        var o = new List<byte>();
        o.AddRange(System.Text.Encoding.ASCII.GetBytes("GIF89a"));
        o.AddRange(new byte[] { (byte)w, (byte)(w >> 8), (byte)h, (byte)(h >> 8), 0xF6, 0, 0 });
        for (int i = 0; i < 128; i++) { o.Add((byte)(i * 2)); o.Add((byte)(255 - i)); o.Add((byte)i); }
        for (int f = 0; f < frames; f++)
        {
            var idx = new List<byte>();
            var rows = Enumerable.Range(0, h);
            if (interlaced) rows = rows.Where(y => y % 8 == 0).Concat(rows.Where(y => y % 8 == 4)).Concat(rows.Where(y => y % 4 == 2)).Concat(rows.Where(y => y % 2 == 1)).ToList();
            foreach (var y in rows) for (int x = 0; x < w; x++) idx.Add(Pixel(x, y, f));
            Frame(o, 0, 0, w, h, interlaced, 0, -1, 5, idx);
        }
        o.Add(0x3B);
        return o.ToArray();
    }

    public static void Frame(List<byte> o, int x, int y, int w, int h, bool interlaced, int disposal, int transparent, int hundredths, List<byte> idx)
    {
        o.AddRange(new byte[] { 0x21, 0xF9, 4, (byte)(disposal << 2 | (transparent >= 0 ? 1 : 0)), (byte)hundredths, 0, (byte)Math.Max(transparent, 0), 0 });
        o.AddRange(new byte[] { 0x2C, (byte)x, (byte)(x >> 8), (byte)y, (byte)(y >> 8), (byte)w, (byte)(w >> 8), (byte)h, (byte)(h >> 8), (byte)(interlaced ? 0x40 : 0), 7 });
        var bytes = new List<byte>();
        int acc = 0, count = 0, size = 8;
        Action<int> put = c => { acc |= c << count; count += size; while (count >= 8) { bytes.Add((byte)acc); acc >>= 8; count -= 8; } };
        var dict = new Dictionary<int, int>();
        int avail = 130, cur = idx[0];
        put(128);
        for (int i = 1; i < idx.Count; i++)
        {
            int key = cur << 8 | idx[i], code;
            if (dict.TryGetValue(key, out code)) { cur = code; continue; }
            put(cur);
            if (avail < 4096) { dict[key] = avail; if (avail == 1 << size && size < 12) size++; avail++; }
            else { put(128); dict.Clear(); avail = 130; size = 8; }
            cur = idx[i];
        }
        put(cur);
        put(129);
        if (count > 0) bytes.Add((byte)acc);
        for (int i = 0; i < bytes.Count; i += 255) { int n = Math.Min(255, bytes.Count - i); o.Add((byte)n); o.AddRange(bytes.GetRange(i, n)); }
        o.Add(0);
    }
}

class FakeInput : IScreenInput
{
    public readonly List<string> Log = new List<string>();
    public string Clip = "";
    public void Mouse(int monitor, double x, double y, string action, int button, int delta)
    {
        lock (Log) Log.Add("mouse " + action + " " + monitor + " " + x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "," + y.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " b" + button);
    }
    public void Key(int vk, bool down) { lock (Log) Log.Add("key " + vk + (down ? " down" : " up")); }
    public string GetClipboardText() { return Clip; }
    public void SetClipboardText(string text) { Clip = text; lock (Log) Log.Add("clip " + text); }
    public bool Has(string s) { lock (Log) return Log.Contains(s); }
}

/// Two pretend monitors whose picture changes every capture.
class FakeScreen : IScreenCapture
{
    int n;
    public List<ScreenInfo> Screens()
    {
        return new List<ScreenInfo>
        {
            new ScreenInfo { Index = 0, Name = "Screen 1", Width = 1920, Height = 1080, Primary = true },
            new ScreenInfo { Index = 1, Name = "Screen 2", Width = 2560, Height = 1440 }
        };
    }
    public byte[] Capture(int index, int maxWidth, int quality, bool cursor)
    {
        var b = new byte[5000];
        new Random(Interlocked.Increment(ref n)).NextBytes(b);
        b[0] = 0xFF; b[1] = 0xD8; b[2] = (byte)index;
        return b;
    }
}

static class Program
{
    static void Dates_()
    {
        Console.WriteLine("Dates");
        bool was = Dates.Persian;
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fa-IR");
            Func<string, string> plain = s => s.Replace("\u200F", "");
            Check(Dates.IsPersian(null) && !Dates.IsPersian("western"), "A PC set to Iran gets Persian dates unless Western is chosen");
            Dates.Persian = true;
            var tue = new DateTime(2024, 12, 31, 15, 5, 0);
            Check(plain(Dates.Full(tue)) == "سه‌شنبه ۱۱ دی ۱۴۰۳", "31 Dec 2024 is سه‌شنبه ۱۱ دی ۱۴۰۳");
            Check(plain(Dates.Full(new DateTime(2025, 3, 21))) == "جمعه ۱ فروردین ۱۴۰۴", "Nowruz 1404 is جمعه ۱ فروردین");
            Check(plain(Dates.Full(new DateTime(2025, 3, 20))) == "پنجشنبه ۳۰ اسفند ۱۴۰۳", "The day before is the leap day ۳۰ اسفند");
            Check(Dates.Day(DateTime.Today) == "امروز" && Dates.Day(DateTime.Today.AddDays(-1)) == "دیروز", "Today and yesterday");
            Dates.Persian = false;
            Check(Dates.Full(tue) == "Tuesday, 31 December 2024", "Western dates are English on that PC, not Arabic");
            Check(Dates.Clock(tue) == "3:05 PM" || Dates.Clock(tue) == "15:05", "Western time");
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Check(!Dates.IsPersian(null) && Dates.Full(tue).StartsWith("Dienstag"), "Other regions keep their own day names");
        }
        finally { Thread.CurrentThread.CurrentCulture = culture; Dates.Persian = was; }
    }

    static void Updates(string root, Node a, Node b, Node c)
    {
        Console.WriteLine("Updates");
        Check(UpdateInfo.IsNewer("1.10.0", "1.9.0") && !UpdateInfo.IsNewer("1.9.0", "1.10.0") && !UpdateInfo.IsNewer("1.10", "1.10.0"), "1.10.0 is newer than 1.9.0");
        var log = Changelog.Parse("# x\n## 1.2.0 (2026-12-29)\r\n- یک\n- دو\n\ntext\n## 1.1.0\n- سه\n");
        Check(log.Count == 2 && log[0].Items.Count == 2 && log[0].DateText == "۸ دی ۱۴۰۵" && log[0].Title.EndsWith("۱.۲.۰") && log[1].Items[0] == "سه", "Persian changelog is read, with Persian dates");

        var exe = new byte[200000];
        new Random(5).NextBytes(exe);
        exe[0] = (byte)'M'; exe[1] = (byte)'Z';
        var good = Updater.HashOf(exe);
        var oldKey = Updater.PublicKey;
        using (var key = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
        using (var stranger = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
        try
        {
            Func<System.Security.Cryptography.RSACryptoServiceProvider, string, string> sign = (k, text) => Convert.ToBase64String(k.SignData(System.Text.Encoding.UTF8.GetBytes(text),
                System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
            Func<string, string, long, string> describe = (v, hash, size) =>
                "{\"version\":\"" + v + "\",\"files\":{\"windows\":{\"name\":\"App.exe\",\"size\":" + size + ",\"sha256\":\"" + hash + "\"}},\"notes\":[{\"version\":\"" + v + "\",\"date\":\"2026-12-29\",\"items\":[\"تازه\"]}]}";
            int folders = 0;
            Func<string, string, string> release = (json, sig) =>
            {
                var d = Path.Combine(root, "release" + folders++);
                Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, "update.json"), json, new System.Text.UTF8Encoding(false));
                File.WriteAllText(Path.Combine(d, "update.sig"), sig);
                File.WriteAllBytes(Path.Combine(d, "App.exe"), exe);
                return d;
            };
            Func<Node, Updater> give = n =>
            {
                var u = new Updater(n.Dir, "windows", "1.10.0", n.Post);
                n.Do(() => n.Svc.Updates = u);
                return u;
            };
            Func<Node, string, string> share = (n, from) =>
            {
                string result = "none";
                // Right after starting it may still be reading its folder.
                WaitUntil(() =>
                {
                    result = "none";
                    n.Do(() => n.Svc.Updates.Share(from, null, false, e => result = e ?? "ok"));
                    WaitUntil(() => n.Run(() => result != "none"), 5000);
                    return !result.Contains("Try again");
                }, 5000);
                n.Do(() => n.Svc.AnnounceUpdate());
                return result;
            };
            Func<Node, Node, bool> sees = (n, from) => WaitUntil(() => n.Run(() => n.Svc.UpdateSources().Any(s => s.Name == from.Name)), 3000);
            Action<Node> check = n => WaitUntil(() => n.Run(() =>
            {
                var u = n.Svc.Updates;
                if (u.State == UpdateState.Ready || u.State == UpdateState.Failed) return true;
                u.Check(n.Svc.UpdateSources(), true);
                return false;
            }), 8000);

            var good9 = describe("9.0.0", good, exe.Length);
            Updater.PublicKey = "";
            give(a);
            Check(share(a, release(good9, sign(key, good9))) != "ok", "A copy without an update key takes no updates at all");
            Updater.PublicKey = Convert.ToBase64String(key.ExportParameters(false).Modulus);
            Check(Updater.Verify(good9, sign(key, good9)) != null && Updater.Verify(good9, sign(stranger, good9)) == null &&
                  Updater.Verify(good9.Replace("9.0.0", "9.0.1"), sign(key, good9)) == null && Updater.Verify(good9, "x") == null, "Only an unchanged description signed with the publisher's key counts");
            Check(share(a, release(good9, sign(stranger, good9))) != "ok", "A release signed with another key can't be shared");
            var wrongHash = describe("9.0.0", new string('0', 64), exe.Length);
            Check(share(a, release(wrongHash, sign(key, wrongHash))) != "ok", "Nor one whose file doesn't match its checksum");
            var old = describe("1.2.0", good, exe.Length);
            Check(share(a, release(old, sign(key, old))) != "ok", "Nor an older version");
            var outside = good9.Replace("App.exe", "../App.exe");
            Check(share(a, release(outside, sign(key, outside))) != "ok", "File names can't point outside the updates folder");

            // From Alice's PC to Bob's, over the network.
            Check(share(a, release(good9, sign(key, good9))) == "ok" && a.Run(() => a.Svc.Updates.State) == UpdateState.Ready, "The publisher shares a signed release");
            var ub = give(b);
            Check(sees(b, a), "Bob's computer hears that Alice's has a new version");
            Check(b.Run(() => ub.Wants(b.Svc.UpdateSources())), "…and wants it");
            check(b);
            var u9 = ub;
            Check(u9.State == UpdateState.Ready && Updater.HashOf(File.ReadAllBytes(u9.FilePath)) == good && u9.Update.Notes[0].Items[0] == "تازه", "It's copied from her and checked, with its Persian notes");
            Check(!b.Run(() => ub.Wants(b.Svc.UpdateSources())), "Already there: not copied again");

            // The same version, now pushed. The description is signed on the way, with the key from its password-locked file.
            Check(!b.Run(() => ub.Update.Push), "Shared normally: installs when it suits");
            var locked = SigningKey.Lock(key.ToXmlString(true), "correct horse battery", 2000);
            Check(!locked.Contains("<P>") && SigningKey.Unlock(locked, "wrong horse battery") == null, "The key file doesn't open with a wrong password");
            Check(SigningKey.PublicIn(locked) == Updater.PublicKey && SigningKey.Unlock(locked, "correct horse battery") == key.ToXmlString(true), "…and does with the right one");
            string pushed = "none";
            var unsigned = release(good9, "");
            File.Delete(Path.Combine(unsigned, "update.sig"));
            a.Do(() => a.Svc.Updates.Share(unsigned, json => SigningKey.Sign(SigningKey.Unlock(locked, "correct horse battery"), json), true, e => pushed = e ?? "ok"));
            Check(WaitUntil(() => a.Run(() => pushed) == "ok", 5000), "The publisher pushes it: " + pushed);
            a.Do(() => a.Svc.AnnounceUpdate());
            Check(WaitUntil(() => b.Run(() => { var l = b.Svc.UpdateSources(); if (ub.Wants(l)) ub.Check(l, false); return ub.State == UpdateState.Ready && ub.Update.Push; }), 8000), "Bob's computer learns it was pushed, though it had the files already");
            Check(!b.Run(() => ub.Wants(b.Svc.UpdateSources())), "…once");

            // Alice's PC is out of the picture; Cara gets it from Bob.
            a.Do(() => { a.Svc.Updates = null; a.Svc.AnnounceUpdate(); });
            b.Do(() => b.Svc.AnnounceUpdate());
            Check(sees(c, b) && WaitUntil(() => c.Run(() => c.Svc.UpdateSources().Count) == 1, 3000), "Bob's computer passes it on");
            var uc = give(c);
            check(c);
            Check(uc.State == UpdateState.Ready && Updater.HashOf(File.ReadAllBytes(uc.FilePath)) == good, "Cara gets it from Bob, with the publisher's PC gone");
            var again = give(c);
            Check(WaitUntil(() => c.Run(() => again.State) == UpdateState.Ready, 5000), "It's still there after a restart");
            var updated = new Updater(c.Dir, "windows", "9.0.0", x => x());
            Check(WaitUntil(() => updated.State == UpdateState.UpToDate, 5000) && updated.Offer != null, "…and still passed on after being installed");
            var newer = new Updater(c.Dir, "windows", "9.1.0", x => x());
            Check(WaitUntil(() => Directory.GetFiles(Path.Combine(c.Dir, "updates")).Length == 0, 5000) && newer.Offer == null, "Once a newer version runs, it's cleaned up");

            // Someone on the network offers their own program.
            Func<string, string, byte[], UpdateSource> evil = (json, sig, bytes) => new UpdateSource
            {
                Id = "evil", Name = "Mallory", Version = "99.0.0", Platforms = new[] { "windows" },
                Describe = () => new[] { json, sig }, Download = (f, s, p) => s.Write(bytes, 0, bytes.Length)
            };
            Func<UpdateSource, Updater> from1 = s =>
            {
                var u = new Updater(Path.Combine(root, "upd"), "windows", "1.10.0", x => x());
                WaitUntil(() => { u.Check(new List<UpdateSource> { s }, true); return u.State == UpdateState.Failed || u.State == UpdateState.Ready; }, 5000);
                return u;
            };
            var fake = good9.Replace("9.0.0", "99.0.0");
            Func<bool> nothingKept = () => !Directory.Exists(Path.Combine(root, "upd", "updates")) || Directory.GetFiles(Path.Combine(root, "upd", "updates")).Length == 0;
            var m1 = from1(evil(fake, sign(stranger, fake), exe));
            Check(m1.State == UpdateState.Failed && m1.FilePath == null && nothingKept(), "A program offered by a stranger is refused");
            Check(!m1.Wants(new[] { evil(fake, "", exe) }), "…and they're left alone for a while");
            var swapped = (byte[])exe.Clone();
            swapped[5000] ^= 1;
            var m2 = from1(evil(good9, sign(key, good9), swapped));
            Check(m2.State == UpdateState.Failed && m2.FilePath == null && nothingKept(), "So is a changed file sent with a genuine description");

            var folder = Path.Combine(root, "program");
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, "App.exe");
            File.WriteAllText(target, "old version");
            Check(ExeSwap.CanWrite(target) && Directory.GetFiles(folder).Length == 1, "The folder can be written to");
            var tampered = Path.Combine(root, "tampered.exe");
            File.WriteAllBytes(tampered, new byte[] { (byte)'M', (byte)'Z', 1 });
            bool refused = false;
            try { ExeSwap.Install(target, tampered, u9.Update.Files["windows"]); } catch (InvalidDataException) { refused = true; }
            Check(refused && File.ReadAllText(target) == "old version", "A file changed after the download is refused and the program stays");
            ExeSwap.Install(target, u9.FilePath, u9.Update.Files["windows"]);
            Check(Updater.HashOf(File.ReadAllBytes(target)) == good && File.ReadAllText(target + ".old") == "old version" && !File.Exists(target + ".new"), "The new version takes its place");
            ExeSwap.CleanOld(target);
            Check(Directory.GetFiles(folder).Length == 1, "The old one is removed on the next start");
        }
        finally
        {
            Updater.PublicKey = oldKey;
            foreach (var n in new[] { a, b, c }) { var node = n; node.Do(() => { node.Svc.Updates = null; node.Svc.AnnounceUpdate(); }); }
        }
    }

    static int failures;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what);
        if (!ok) failures++;
    }

    static bool WaitUntil(Func<bool> cond, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (cond()) return true;
            Thread.Sleep(25);
        }
        return cond();
    }

    static string Hash(string path)
    {
        using (var sha = SHA256.Create())
        using (var fs = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(fs));
    }

    static string MakeFile(string dir, string name, long size)
    {
        var path = Path.Combine(dir, name);
        var rnd = new Random(42);
        var buf = new byte[1 << 20];
        using (var fs = File.Create(path))
        {
            long left = size;
            while (left > 0)
            {
                rnd.NextBytes(buf);
                int n = (int)Math.Min(buf.Length, left);
                fs.Write(buf, 0, n);
                left -= n;
            }
        }
        return path;
    }

    /// A pretend Jira and website on this computer.
    static void TestCards(Node a, Node b, Conversation aToB, Conversation bobConv)
    {
        string site, key;
        Check(LinkLookup.JiraJob("http://192.168.1.5:8000/browse/ABC-268?orderby=created+DESC%2C+priority+DESC", out site, out key) && site == "http://192.168.1.5:8000" && key == "ABC-268"
              && LinkLookup.JiraJob("https://x.ir/jira/browse/a1-2", out site, out key) && site == "https://x.ir/jira" && key == "A1-2"
              && !LinkLookup.JiraJob("http://x.ir/browse/ABC", out site, out key) && !LinkLookup.JiraJob("http://user@evil.ir/browse/ABC-1", out site, out key), "Links to Jira jobs are recognised");
        Check(LinkLookup.CleanSite(" 192.168.1.5:8000/ ") == "http://192.168.1.5:8000" && LinkLookup.CleanSite("http://j:8000/browse/ABC-1?x") == "http://j:8000"
              && LinkLookup.CleanSite("https://x.ir/jira/secure/Dashboard.jspa") == "https://x.ir/jira" && LinkLookup.CleanSite("ftp://x") == null && LinkLookup.CleanSite("") == null, "A typed Jira address is tidied up");
        Check(new[] { "http://10.1.2.3/", "http://192.168.1.9/", "http://172.20.0.1/", "http://localhost/", "http://jira/", "http://[::1]/", "http://169.254.1.1/" }.All(u => LinkLookup.IsLocal(new Uri(u)))
              && !new[] { "http://8.8.8.8/", "http://172.32.0.1/", "https://pejvakshop.ir/" }.Any(u => LinkLookup.IsLocal(new Uri(u))), "Office addresses are told apart from outside ones");

        Uri pic;
        var pg = LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), "<head><title>No</title><META content='Tom &amp; Jerry &#1587;' property=\"og:title\"><meta name=description content=\"Two\n lines\"><meta property=og:image content=/p.jpg></head>", out pic);
        Check(pg.Title == "Tom & Jerry س" && pg.Desc == "Two lines" && pic.AbsoluteUri == "http://x.ir/p.jpg" && pg.Host == "x.ir", "Titles, descriptions and pictures are read from a page");
        Check(LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), "<title> Plain\n page </title>", out pic).Title == "Plain page" && LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/login?to=a"), "<title>Log in</title>", out pic) == null
              && LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), "<p>nothing", out pic) == null, "Pages without a preview use their title; sign-in pages give none");
        LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), "<title>a</title><meta property='og:image' content='http://192.168.1.1/reboot'>", out pic);
        Check(pic == null, "A page outside can't make this PC open an address inside the office");
        var watch = Stopwatch.StartNew();
        LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), string.Concat(Enumerable.Repeat("<meta a=' <meta b=\" ", 50000).ToArray()), out pic);
        foreach (var bad in new[] { "<meta ", "<meta content=", "<title ", "a", "<meta " + new string('a', 5000) + ">", "<meta " + new string(' ', 5000) + ">" })
            LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), string.Concat(Enumerable.Repeat(bad, 1000000 / bad.Length).ToArray()), out pic);
        Check(LinkLookup.ReadPage("http://x.ir/a", new Uri("http://x.ir/a"), "<meta property='og:title' content='a > b'>", out pic).Title == "a > b", "A > inside a title is fine");
        Check(watch.ElapsedMilliseconds < 3000, "A page made to be slow isn't (" + watch.ElapsedMilliseconds + " ms)");

        var jpeg = new byte[4000];
        new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 74, 70, 73, 70 }.CopyTo(jpeg, 0);
        var web = new System.Net.HttpListener();
        int port = 47990;
        for (; ; port++) try { web = new System.Net.HttpListener(); web.Prefixes.Add("http://localhost:" + port + "/"); web.Start(); break; } catch (System.Net.HttpListenerException) { if (port > 48010) throw; }
        var home = "http://localhost:" + port;
        var tokens = new List<string>();
        int pageHits = 0;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                while (true)
                {
                    var ctx = web.GetContext();
                    var path = ctx.Request.Url.AbsolutePath;
                    var auth = ctx.Request.Headers["Authorization"];
                    if (auth != null) lock (tokens) tokens.Add(path + " " + auth);
                    byte[] body = new byte[0];
                    if (path.StartsWith("/rest/"))
                    {
                        ctx.Response.ContentType = "application/json;charset=UTF-8";
                        if (auth != "Bearer good") ctx.Response.StatusCode = 401;
                        else if (path.EndsWith("/myself")) body = System.Text.Encoding.UTF8.GetBytes("{\"displayName\":\"مریم\"}");
                        else if (path.EndsWith("/ABC-268")) body = System.Text.Encoding.UTF8.GetBytes("{\"key\":\"ABC-268\",\"fields\":{\"summary\":\"اصلاح قیمت\",\"project\":{\"name\":\"Pejvak Shop\"},\"status\":{\"name\":\"In Progress\"},\"assignee\":null}}");
                        else if (path.EndsWith("/ABC-9")) { ctx.Response.StatusCode = 302; ctx.Response.RedirectLocation = home + "/steal"; }
                        else ctx.Response.StatusCode = 404;
                    }
                    else if (path == "/moved") { ctx.Response.StatusCode = 302; ctx.Response.RedirectLocation = "/page"; }
                    else if (path == "/page") { pageHits++; ctx.Response.ContentType = "text/html"; body = System.Text.Encoding.UTF8.GetBytes("<html><head><meta charset=utf-8><meta property='og:title' content='خانهٔ تازه'><meta property='og:image' content='/pic.jpg'></head>"); }
                    else if (path == "/pic.jpg") { ctx.Response.ContentType = "image/jpeg"; body = jpeg; }
                    else ctx.Response.StatusCode = 404;
                    ctx.Response.OutputStream.Write(body, 0, body.Length);
                    ctx.Response.Close();
                }
            }
            catch (Exception) { } // stopped
        });
        foreach (var n in new[] { a, b }) n.Do(() => { n.Svc.MakePreviewPicture = x => x; n.Svc.ProtectSecret = s => "#" + s; n.Svc.UnprotectSecret = s => s.Substring(1); });
        Func<Node, Conversation, string, ChatMessage> last = (n, c, text) => n.Run(() => c.Messages.LastOrDefault(m => m.Text == text && m.HasCard));
        Func<string, ChatMessage> sent = text => { a.Do(() => a.Svc.SendText(aToB, text)); ChatMessage got = null; WaitUntil(() => (got = last(b, bobConv, text)) != null && last(a, aToB, text) != null, 9000); return got; };

        string err;
        Check(LinkLookup.CheckJira(home, "good", out err) == "مریم" && LinkLookup.CheckJira(home, "bad", out err) == null && err.Contains("token") && LinkLookup.CheckJira("http://localhost:1", "good", out err) == null && err.Contains("reach"), "The Check button says who you are, or what's wrong");

        lock (tokens) tokens.Clear();
        var job = home + "/browse/ABC-268?orderby=x";
        var got1 = sent(job);
        Check(got1 != null && b.Run(() => got1.Card.Jira && got1.Card.Key == "ABC-268" && !got1.Card.HasDetails && !got1.ShowText) && tokens.Count == 0, "Without a token, a job link becomes a card with its number");
        Check(a.Run(() => a.Svc.Settings.JiraUrl) == home && b.Run(() => b.Svc.Settings.JiraUrl) == null, "The Jira address is remembered from a link you send, never from one you get");
        a.Do(() => a.Svc.SetJira(home, "good"));
        Check(a.Run(() => a.Svc.Settings.JiraToken) == "#good" && !File.ReadAllText(Path.Combine(a.Dir, "settings.json")).Contains("\"good\""), "The token is only stored encrypted");
        var got2 = sent("ببین " + job);
        Check(got2 != null && b.Run(() => got2.Card.Title == "اصلاح قیمت" && got2.Card.Heading.StartsWith("ABC-268") && got2.Card.Project == "Pejvak Shop" && got2.Card.Status == "In Progress" && !got2.Card.HasAssignee && got2.ShowText),
              "With a token, Bob sees the title, number, project and status, with no Jira set up");
        sent(home + "/browse/ABC-9");
        Check(tokens.All(t => t.StartsWith("/rest/")), "The token never follows a redirect");

        var got3 = sent(home + "/moved");
        Check(got3 != null && b.Run(() => got3.Card.Title == "خانهٔ تازه" && got3.Card.Host == "localhost" && got3.Card.HasImage) && File.ReadAllBytes(b.Run(() => got3.Card.ImagePath)).SequenceEqual(jpeg) && pageHits == 1,
              "Other links get the page's title and picture; only the sender's PC opened the page");
        Check(tokens.All(t => t.StartsWith("/rest/")), "…and the token isn't sent to it");
        a.Do(() => a.Svc.EditMessage(aToB, aToB.Messages.Last(m => m.HasCard), "never mind"));
        Check(WaitUntil(() => b.Run(() => got3.Text == "never mind" && !got3.HasCard && got3.ShowText), 4000), "Editing the link away removes the card");
        a.Do(() => a.Svc.Forward(aToB.Messages.First(m => m.HasCard && m.Card.HasDetails), new List<Conversation> { aToB }));
        Check(WaitUntil(() => b.Run(() => bobConv.Messages.Last().Forwarded != null && bobConv.Messages.Last().HasCard && bobConv.Messages.Last().Card.HasDetails), 4000), "A forwarded link keeps its card");
        Check(new Store(b.Dir).ReadHistory(bobConv.Id).Select(ChatMessage.FromDict).Any(m => m.HasCard && m.Card.HasDetails && m.Card.Project == "Pejvak Shop"), "Cards are kept in the history");
        a.Do(() => { a.Svc.SetJira(home, ""); });
        b.Do(() => b.Svc.SetJira(home, "good"));
        a.Do(() => a.Svc.SendText(aToB, job + "&own"));
        Check(WaitUntil(() => { var m = last(b, bobConv, job + "&own"); return m != null && b.Run(() => m.Card.HasDetails); }, 9000), "When the sender has no token, Bob's app uses his own");
        int refused = 0;
        a.Do(() => { a.Svc.JiraTokenRefused += () => refused++; a.Svc.SetJira(home, "expired"); });
        sent(job + "&3"); sent(job + "&4");
        Check(refused == 1, "A token that stopped working is reported once");
        a.Do(() => a.Svc.SetJira("http://localhost:1", null));
        Check(a.Run(() => !a.Svc.HasJiraToken), "Changing the address drops the old token");
        a.Do(() => { a.Svc.SetJira(null, ""); a.Svc.Settings.LinkPreviews = false; a.Svc.SendText(aToB, home + "/page"); });
        Thread.Sleep(700);
        Check(pageHits == 1 && a.Run(() => !aToB.Messages.Last().HasCard), "With previews off, nothing is looked up");
        b.Do(() => b.Svc.SetJira(null, ""));
        web.Stop();
    }

    static void TestGifs(string root)
    {
        foreach (var lace in new[] { false, true })
        {
            var g = GifPlayer.Open(Gif.Make(300, 200, 3, lace));
            bool same = g != null && g.FrameCount == 3 && g.Width == 300 && g.Height == 200;
            for (int f = 0; same && f < 4; f++) // the fourth is the first again
            {
                same = g.Next() == 50;
                for (int y = 0; same && y < 200; y++)
                    for (int x = 0; same && x < 300; x++)
                    {
                        int c = Gif.Pixel(x, y, f % 3), o = (y * 300 + x) * 4;
                        same = g.Pixels[o] == c && g.Pixels[o + 1] == 255 - c && g.Pixels[o + 2] == c * 2 && g.Pixels[o + 3] == 255;
                    }
            }
            Check(same, "Every pixel of " + (lace ? "an interlaced" : "a") + " GIF is right, and it starts over at the end");
        }

        // A 4×1 picture: all 10; pixel 0 becomes 20 and is put back; pixel 1 becomes 30 and is cleared; pixel 2 becomes 40, pixel 3 see-through.
        var o2 = new List<byte>(System.Text.Encoding.ASCII.GetBytes("GIF89a"));
        o2.AddRange(new byte[] { 4, 0, 1, 0, 0xF6, 0, 0 });
        for (int i = 0; i < 128; i++) o2.AddRange(new byte[] { 0, 0, (byte)i });
        Gif.Frame(o2, 0, 0, 4, 1, false, 1, -1, 0, new List<byte> { 10, 10, 10, 10 });
        Gif.Frame(o2, 0, 0, 1, 1, false, 3, -1, 10, new List<byte> { 20 });
        Gif.Frame(o2, 1, 0, 1, 1, false, 2, -1, 10, new List<byte> { 30 });
        Gif.Frame(o2, 2, 0, 9, 1, false, 0, 99, 10, new List<byte> { 40, 99, 1, 1, 1, 1, 1, 1, 1 });
        o2.Add(0x3B);
        var p = GifPlayer.Open(o2.ToArray());
        Func<string> row = () => { int d = p.Next(); return d + ":" + string.Join(",", Enumerable.Range(0, 4).Select(i => p.Pixels[i * 4 + 3] == 0 ? "-" : p.Pixels[i * 4].ToString()).ToArray()); };
        Check(row() == "100:10,10,10,10" && row() == "100:20,10,10,10" && row() == "100:10,30,10,10" && row() == "100:10,-,40,10" && row() == "100:10,10,10,10",
              "Partial frames, clearing, putting back and see-through pixels work, also past the edge");

        // Files from other people can be damaged or made to cause trouble: never an exception, never endless.
        var good = Gif.Make(60, 50, 4, false);
        var rnd = new Random(7);
        var sw = Stopwatch.StartNew();
        string trouble = null;
        for (int i = 0; i < 3000 && trouble == null; i++)
        {
            var bad = (byte[])good.Clone();
            if (i % 3 == 0) Array.Resize(ref bad, rnd.Next(bad.Length));
            else for (int k = 0; k < 1 + i % 20; k++) bad[rnd.Next(i % 2 == 0 ? 460 : bad.Length)] = (byte)rnd.Next(256);
            try { var g = GifPlayer.Open(bad); if (g != null) for (int k = 0; k < Math.Min(g.FrameCount, 5) + 1; k++) g.Next(); }
            catch (Exception ex) { trouble = ex.GetType().Name + " " + ex.StackTrace; }
        }
        Check(trouble == null, "3000 damaged GIFs do no harm (" + sw.ElapsedMilliseconds + " ms) " + trouble);
        var giant = (byte[])good.Clone();
        giant[6] = giant[7] = giant[8] = giant[9] = 255;
        Check(GifPlayer.Open(giant) == null, "One that claims to be 65535 × 65535 is refused");
    }

    static int Main()
    {
        NetCore.Log = s => { if (Environment.GetEnvironmentVariable("HALLWAY_TRACE") == "1") Console.WriteLine("    net: " + s); };
        var root = Path.Combine(Path.GetTempPath(), "hallway-test-" + DateTime.Now.Ticks);
        Directory.CreateDirectory(root);
        var a = new Node("Alice", Path.Combine(root, "a"));
        var b = new Node("Bob", Path.Combine(root, "b"));
        var c = new Node("Cara", Path.Combine(root, "c"));

        Console.WriteLine("JSON (shared by Windows and Mac)");
        var sample = new Dictionary<string, object>
        {
            { "text", "سلام \"quoted\" \\ back\nline\ttab 👋 <b>" }, { "n", 42 }, { "big", 1797747112446L }, { "f", 3.25 },
            { "yes", true }, { "none", null }, { "list", new List<object> { 1, "two", new Dictionary<string, object> { { "k", "v" } } } }
        };
        var round = Json.Read(Json.Write(sample));
        Check(Json.Str(round, "text") == (string)sample["text"] && Json.Long(round, "n", 0) == 42 && Json.Long(round, "big", 0) == 1797747112446L
              && Math.Abs(Convert.ToDouble(round["f"]) - 3.25) < 1e-9 && Json.Bool(round, "yes") && round["none"] == null
              && Json.List(round, "list").Count == 3 && Json.Str((Dictionary<string, object>)Json.List(round, "list")[2], "k") == "v",
              "Text, Persian, emoji, escapes, numbers and nesting survive a round trip");
        var legacy = Json.Read("{\"t\":\"msg\",\"html\":\"\\u003cb\\u003e\",\"ts\":1797747112446,\"ok\":true}");
        Check(Json.Str(legacy, "html") == "<b>" && Json.Long(legacy, "ts", 0) == 1797747112446L, "Reads \\u escapes the old Windows JSON library wrote");
        var st = new Settings { Name = "مریم", Sounds = true, ExtraAddresses = new List<string> { "192.168.2.0/24" }, AutoAcceptMaxMB = 100, ReadReceipts = null, FontSize = 15 };
        var st2 = Json.Read<Settings>(Json.Write(st));
        Check(st2.Name == "مریم" && st2.Sounds && st2.ExtraAddresses.Count == 1 && st2.AutoAcceptMaxMB == 100 && st2.ReadReceipts == null && st2.FontSize == 15,
              "Settings save and load correctly");
        var lst = Json.Read<List<Dictionary<string, object>>>("[{\"id\":\"a\"},{\"id\":\"b\"}]");
        Check(lst.Count == 2 && Json.Str(lst[1], "id") == "b", "Lists of records (contacts, groups) load");
        bool badRejected;
        try { Json.Read("{\"a\":1"); badRejected = false; } catch (FormatException) { badRejected = true; }
        Check(badRejected, "Broken JSON is rejected, not half-read");

        Console.WriteLine("Discovery");
        a.Start();
        var sw = Stopwatch.StartNew();
        b.Start();
        string aId = a.Id, bId = b.Id;
        Check(WaitUntil(() => a.Sees(bId) && b.Sees(aId), 5000), "Alice and Bob find each other (" + sw.ElapsedMilliseconds + " ms)");
        c.Start();
        string cId = c.Id;
        Check(WaitUntil(() => a.Sees(cId) && b.Sees(cId) && c.Sees(aId) && c.Sees(bId), 5000), "Cara joins and everyone sees everyone");
        Check(a.Run(() => a.Svc.Net.TcpPort) != b.Run(() => b.Svc.Net.TcpPort), "Each instance got its own TCP port");

        Console.WriteLine("Direct message");
        var aToB = a.Conv(bId);
        sw.Restart();
        a.Do(() => a.Svc.SendText(aToB, "Hi Bob! 👋 Lunch at 12?"));
        Check(WaitUntil(() => b.Run(() => { var cv = b.Svc.Conversations.FirstOrDefault(x => x.Id == aId); return cv != null && cv.Messages.Any(m => m.Text == "Hi Bob! 👋 Lunch at 12?"); }), 3000),
              "Bob receives Alice's message (" + sw.ElapsedMilliseconds + " ms)");
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last().State == "delivered"), 3000), "Alice sees 'Delivered'");
        Check(b.Run(() => b.Svc.Conversations.First(x => x.Id == aId).Unread) == 1, "Bob has 1 unread");

        Console.WriteLine("Status");
        a.Do(() => a.Svc.SetStatus("busy"));
        Check(WaitUntil(() => b.Peer(aId).Status == "busy", 3000), "Bob sees Alice as Busy");
        a.Do(() => a.Svc.SetStatus("available"));

        Console.WriteLine("Typing");
        a.Do(() => a.Svc.UserTyping(aToB));
        Check(WaitUntil(() => b.Run(() => b.Svc.Conversations.First(x => x.Id == aId).Typing != null), 2000), "Bob sees 'Alice is typing'");

        Console.WriteLine("Group");
        var grp = a.Run(() => a.Svc.CreateGroup("Lunch crew", a.Svc.KnownPeers.Where(p => p.Id == bId || p.Id == cId).ToList()));
        string gid = grp.Id;
        Check(WaitUntil(() => b.Conv(gid) != null && c.Conv(gid) != null, 3000), "Bob and Cara get the group");
        var bGroup = b.Conv(gid);
        b.Do(() => b.Svc.SendText(bGroup, "Pizza?"));
        Check(WaitUntil(() => a.Run(() => grp.Messages.Any(m => m.Text == "Pizza?")) && c.Run(() => c.Svc.Conversations.First(x => x.Id == gid).Messages.Any(m => m.Text == "Pizza?")), 3000),
              "Bob's group message reaches Alice and Cara");
        Check(a.Run(() => grp.Messages.First(m => m.Text == "Pizza?").ShowSender), "Group messages show the sender's name");

        Console.WriteLine("Everyone");
        c.Do(() => c.Svc.SendText(c.Svc.Everyone, "Fire drill at 3pm"));
        Check(WaitUntil(() => a.Run(() => a.Svc.Everyone.Messages.Any(m => m.Text == "Fire drill at 3pm")) && b.Run(() => b.Svc.Everyone.Messages.Any(m => m.Text == "Fire drill at 3pm")), 3000),
              "Broadcast reaches everyone");

        Console.WriteLine("Channels");
        var chan = a.Run(() => a.Svc.CreateChannel("Office news", true, null));
        string chId = chan.Id;
        Check(WaitUntil(() => b.Conv(chId) != null && c.Conv(chId) != null, 3000), "Everyone on the network gets the new channel");
        a.Do(() => a.Svc.SendText(chan, "Wifi password changes on Monday"));
        Check(WaitUntil(() => b.Run(() => b.Svc.FindConversation(chId).Messages.Any(m => m.Text == "Wifi password changes on Monday"))
                           && c.Run(() => c.Svc.FindConversation(chId).Messages.Any(m => m.Text == "Wifi password changes on Monday")), 3000),
              "Channel post reaches followers");
        Check(!b.Run(() => b.Svc.FindConversation(chId).CanPost), "Followers can't post in a channel");
        b.Do(() => b.Svc.SendText(b.Svc.FindConversation(chId), "spam"));
        Thread.Sleep(300);
        Check(!a.Run(() => chan.Messages.Any(m => m.Text == "spam")), "A follower's attempt to post goes nowhere");
        c.Do(() => c.Svc.LeaveChannel(c.Svc.FindConversation(chId)));
        Check(WaitUntil(() => a.Run(() => chan.Unsubscribed.Contains(cId)), 3000), "Leaving a channel tells the admin");
        a.Do(() => a.Svc.SendText(chan, "Second post"));
        Check(WaitUntil(() => b.Run(() => b.Svc.FindConversation(chId).Messages.Any(m => m.Text == "Second post")), 3000), "Later posts still reach remaining followers");
        Thread.Sleep(300);
        Check(c.Conv(chId) == null, "…but not the person who left");
        var priv = a.Run(() => a.Svc.CreateChannel("Managers", false, a.Svc.KnownPeers.Where(p => p.Id == bId).ToList()));
        string privId = priv.Id;
        a.Do(() => a.Svc.SendText(priv, "Budget meeting moved"));
        Check(WaitUntil(() => b.Run(() => { var cv = b.Svc.FindConversation(privId); return cv != null && cv.Messages.Any(m => m.Text == "Budget meeting moved"); }), 3000),
              "Selected-people channel reaches its members");
        Thread.Sleep(300);
        Check(c.Conv(privId) == null, "…and nobody else");

        Console.WriteLine("Profile photos");
        var photo = new byte[6000];
        new Random(7).NextBytes(photo);
        photo[0] = 0xFF; photo[1] = 0xD8; photo[2] = 0xFF;
        a.Do(() => a.Svc.SetAvatar(photo));
        Check(WaitUntil(() => { var pa = b.Peer(aId); return pa != null && pa.AvatarPath != null && File.Exists(pa.AvatarPath); }, 12000),
              "Bob fetches Alice's new photo");
        Check(File.ReadAllBytes(b.Peer(aId).AvatarPath).SequenceEqual(photo), "…and it's byte-identical");
        Check(WaitUntil(() => { var pa = c.Peer(aId); return pa != null && pa.HasPhoto; }, 12000), "Cara gets it too");
        a.Do(() => a.Svc.SetAvatar(null));
        Check(WaitUntil(() => !b.Peer(aId).HasPhoto, 12000), "Removing the photo removes it for others");
        a.Do(() => a.Svc.SetAvatar(photo));
        Check(!a.Run(() => { a.Svc.SetAvatar(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }); return a.Svc.Settings.AvatarHash == null; }) &&
              a.Run(() => a.Svc.MyAvatarPath != null), "Files that aren't images are refused");

        Console.WriteLine("Buzz");
        int buzzes = 0;
        b.Do(() => b.Svc.Buzzed += (cv, p) => buzzes++);
        Check(a.Run(() => a.Svc.SendBuzz(aToB)), "Alice buzzes Bob");
        Check(WaitUntil(() => b.Run(() => buzzes) == 1, 3000) &&
              b.Run(() => b.Svc.FindConversation(aId).Messages.Any(m => m.IsSystem && m.Text.Contains("buzzed you"))), "Bob's Hallway gets the buzz");
        Check(!a.Run(() => a.Svc.SendBuzz(aToB)) && a.Run(() => a.Svc.BuzzWait(aToB)) > 20, "A second buzz straight away is blocked for 30 s");

        Console.WriteLine("Screen sharing");
        a.Do(() => a.Svc.ScreenCapture = new FakeScreen());
        var share = a.Run(() => a.Svc.StartShare(aToB, 1));
        Check(share != null && share.Monitor == 1, "Alice starts sharing Screen 2 with Bob");
        ChatMessage bScreen = null;
        Check(WaitUntil(() => { bScreen = b.Run(() => b.Svc.FindConversation(aId).Messages.LastOrDefault(m => m.IsScreen)); return bScreen != null && bScreen.ScreenLive; }, 3000),
              "Bob gets a live \"Watch\" card");
        Check(c.Run(() => { var cv = c.Svc.FindConversation(aId); return cv == null || !cv.Messages.Any(m => m.IsScreen); }), "Cara doesn't");
        int frames = 0;
        string ended = null;
        b.Do(() => b.Svc.WatchScreen(bScreen, img => Interlocked.Increment(ref frames), r => ended = r));
        Check(WaitUntil(() => frames >= 3, 6000), "Bob receives a stream of frames (" + frames + " so far)");
        Check(WaitUntil(() => a.Run(() => share.Msg.ScreenStatus) == "Bob is watching", 3000), "Alice sees \"Bob is watching\"");
        int cFrames = 0;
        string cEnd = null;
        var forged = new ChatMessage { Kind = "screen", FromId = aId, FromName = "Alice", ScreenId = share.Id };
        forged.ScreenLive = true;
        c.Do(() => c.Svc.WatchScreen(forged, img => Interlocked.Increment(ref cFrames), r => cEnd = r));
        Check(WaitUntil(() => cEnd != null, 6000) && cFrames == 0, "Cara can't watch a screen that wasn't shared with her");
        a.Do(() => a.Svc.StopShare());
        Check(WaitUntil(() => ended != null, 5000), "Stopping ends Bob's stream (\"" + ended + "\")");
        Check(WaitUntil(() => b.Run(() => !bScreen.ScreenLive), 3000), "Bob's card switches to Ended");
        Check(a.Run(() => a.Svc.ActiveShare == null && !share.Msg.ScreenLive), "Alice's share is over");

        int asks = 0;
        a.Do(() => a.Svc.ScreenAsked += p => asks++);
        var bToA = b.Conv(aId);
        Check(b.Run(() => b.Svc.AskForScreen(bToA)) && WaitUntil(() => a.Run(() => asks) == 1, 3000), "Bob asks to see Alice's screen; Alice is asked");
        var bobPeer = a.Peer(bId);
        a.Do(() => a.Svc.DeclineScreen(bobPeer));
        Check(WaitUntil(() => b.Run(() => bToA.Messages.Any(m => m.IsSystem && m.Text.Contains("didn't share"))), 3000), "Bob is told she declined");
        Check(!b.Run(() => b.Svc.AskForScreen(bToA)), "Asking again straight away is blocked");
        a.Do(() => a.Svc.SetStatus("busy"));
        var cToA = c.Run(() => c.Svc.ConversationWith(c.Svc.KnownPeers.First(p => p.Id == aId)));
        c.Do(() => c.Svc.AskForScreen(cToA));
        Check(WaitUntil(() => c.Run(() => cToA.Messages.Any(m => m.IsSystem && m.Text.Contains("Busy"))), 3000) && a.Run(() => asks) == 1,
              "While Alice is Busy, requests are declined automatically");
        a.Do(() => a.Svc.SetStatus("available"));

        Console.WriteLine("Remote control");
        var input = new FakeInput();
        a.Do(() => a.Svc.ScreenInput = input);
        var rshare = a.Run(() => a.Svc.StartShare(aToB, 1));
        ChatMessage rcard = null;
        Check(WaitUntil(() => (rcard = b.Run(() => b.Svc.FindConversation(aId).Messages.LastOrDefault(m => m.IsScreen && m.ScreenLive))) != null, 3000), "Alice shares her screen again");
        var fromAlice = new List<string>();
        ScreenWatch rwatch = b.Run(() => b.Svc.WatchScreen(rcard, img => { }, r => { }, m => { lock (fromAlice) fromAlice.Add(Json.Str(m, "s")); }));
        Check(WaitUntil(() => a.Run(() => rshare.Msg.ScreenStatus) == "Bob is watching", 4000), "Bob is watching");
        rwatch.Key(65, true);
        Thread.Sleep(600);
        Check(!input.Has("key 65 down"), "Before Alice allows it, Bob's keys do nothing on her computer");
        Peer asker = null;
        a.Do(() => a.Svc.ControlAsked += p => asker = p);
        string answer = null;
        b.Do(() => b.Svc.ControlAnswered += (sid, ok, why) => answer = ok ? "ok" : why);
        b.Do(() => b.Svc.AskControl(rcard));
        Check(WaitUntil(() => asker != null && asker.Id == bId, 3000), "Bob asks for control; Alice is asked");
        a.Do(() => a.Svc.AnswerControl(asker, true));
        Check(WaitUntil(() => answer == "ok", 3000) && a.Run(() => rshare.ControlledBy) == bId, "Alice allows it; Bob is told");
        rwatch.Mouse(0.5, 0.25, "move", 0, 0);
        rwatch.Mouse(0.5, 0.25, "down", 1, 0);
        rwatch.Mouse(0.5, 0.25, "up", 1, 0);
        rwatch.Key(0x11, true);
        rwatch.Clipboard("copied on Bob's PC");
        Check(WaitUntil(() => input.Has("mouse move 1 0.5,0.25 b0") && input.Has("mouse down 1 0.5,0.25 b1") && input.Has("mouse up 1 0.5,0.25 b1"), 3000),
              "Bob's mouse lands at the same spot on the shared screen (Screen 2), right-click included");
        Check(WaitUntil(() => input.Has("key 17 down") && input.Clip == "copied on Bob's PC", 3000), "His keys and copied text reach Alice's computer");
        input.Clip = "copied on Alice's PC";
        Check(WaitUntil(() => { lock (fromAlice) return fromAlice.Contains("copied on Alice's PC"); }, 4000), "Text Alice copies reaches Bob");
        a.Do(() => a.Svc.TakeBackControl());
        Check(WaitUntil(() => answer == "revoked", 3000) && a.Run(() => rshare.ControlledBy) == null, "Alice takes back control; Bob is told");
        Check(input.Has("key 17 up"), "…and the Ctrl key Bob was holding is released, so it doesn't stay stuck");
        int before = 0;
        lock (input.Log) before = input.Log.Count;
        rwatch.Key(66, true);
        Thread.Sleep(600);
        Check(!input.Has("key 66 down"), "After that, his keys do nothing again");
        a.Do(() => a.Svc.SetStatus("busy"));
        answer = null;
        b.Do(() => b.Svc.AskControl(rcard));
        Thread.Sleep(11000); // asking again is limited to once every 10 s
        b.Do(() => b.Svc.AskControl(rcard));
        Check(WaitUntil(() => answer == "busy", 4000), "While Alice is Busy, requests are declined automatically");
        a.Do(() => a.Svc.SetStatus("available"));
        rwatch.Cancel();
        a.Do(() => a.Svc.StopShare());

        Console.WriteLine("One-step remote control");
        var bPeerOfA = b.Peer(aId);
        Check(ChatService.CanBeControlled(bPeerOfA) && !ChatService.CanBeControlled(new Peer { Version = "1.10.0 · Mac" }), "Macs are known not to be controllable");
        Peer remoteAsker = null;
        int plainAsks = 0, controlAsks = 0;
        ChatMessage ready = null;
        a.Do(() => { a.Svc.RemoteAsked += p => remoteAsker = p; a.Svc.ScreenAsked += p => plainAsks++; a.Svc.ControlAsked += p => controlAsks++; });
        b.Do(() => b.Svc.RemoteReady += m => ready = m);
        WaitUntil(() => b.Run(() => b.Svc.ScreenAskWait(bToA)) == 0, 31000);
        // Alice's side limits requests to one per 30 seconds as well; be past that.
        Thread.Sleep(1000);
        Check(b.Run(() => b.Svc.AskForRemote(bToA)) && WaitUntil(() => remoteAsker != null && remoteAsker.Id == bId, 3000) && plainAsks == 0, "Bob asks once; Alice gets one question about seeing and controlling");
        var oneShare = a.Run(() => { var s = a.Svc.StartShare(aToB, 0); a.Svc.AllowRemote(remoteAsker, s); return s; });
        Check(WaitUntil(() => ready != null && ready.ScreenId == oneShare.Id, 3000), "Alice says yes: her screen is ready to open at Bob's side");
        answer = null;
        int frames1 = 0;
        var oneWatch = b.Run(() => b.Svc.WatchScreen(ready, img => Interlocked.Increment(ref frames1), r => { }));
        WaitUntil(() => frames1 > 0, 5000);
        b.Do(() => b.Svc.AskControl(ready));
        Check(WaitUntil(() => answer == "ok", 3000) && controlAsks == 0 && a.Run(() => oneShare.ControlledBy) == bId, "Bob is in control without Alice being asked a second time");
        a.Do(() => a.Svc.TakeBackControl());
        Check(WaitUntil(() => answer == "revoked", 3000), "Alice takes back control");
        Thread.Sleep(300);
        b.Do(() => b.Svc.AskControl(ready));
        Check(WaitUntil(() => controlAsks == 1, 3000) && a.Run(() => oneShare.ControlledBy) == null, "Her yes was for once: asking again needs a new answer");
        oneWatch.Cancel();
        a.Do(() => a.Svc.StopShare());
        // A yes for one person and one share is no use to anybody else, or for a later share.
        ready = null;
        var later = a.Run(() => { var old = a.Svc.StartShare(aToB, 0); a.Svc.AllowRemote(remoteAsker, old); return a.Svc.StartShare(aToB, 0); });
        ChatMessage laterCard = null;
        WaitUntil(() => (laterCard = b.Run(() => b.Svc.LiveScreenFrom(bPeerOfA))) != null && laterCard.ScreenId == later.Id, 3000);
        Check(ready == null, "Screens shared without a request don't open by themselves");
        frames1 = 0;
        oneWatch = b.Run(() => b.Svc.WatchScreen(laterCard, img => Interlocked.Increment(ref frames1), r => { }));
        WaitUntil(() => frames1 > 0, 5000);
        Thread.Sleep(10500); // control requests are limited to one per 10 s
        answer = null;
        b.Do(() => b.Svc.AskControl(laterCard));
        Check(WaitUntil(() => controlAsks == 2, 3000) && answer == null, "Permission doesn't carry over to a later share");
        oneWatch.Cancel();
        a.Do(() => a.Svc.StopShare());
        WaitUntil(() => b.Run(() => b.Svc.ScreenAskWait(bToA)) == 0, 31000);
        Thread.Sleep(1000);
        a.Do(() => a.Svc.ScreenInput = null);
        remoteAsker = null;
        b.Do(() => b.Svc.AskForRemote(bToA));
        Check(WaitUntil(() => b.Run(() => bToA.Messages.Any(m => m.IsSystem && m.Text.Contains("can't be controlled remotely"))), 3000) && remoteAsker == null, "A computer that can't be controlled says so");

        Dates_();
        Updates(root, a, b, c);

        Console.WriteLine("Reply, forward, @mentions");
        var bobConv = b.Conv(aId);
        var orig = b.Run(() => bobConv.Messages.First(m => m.Text == "Hi Bob! 👋 Lunch at 12?"));
        b.Do(() => b.Svc.SendText(bobConv, "Sure, 12 works", orig, null, null));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Any(m => m.Text == "Sure, 12 works" && m.ReplyId == orig.Id && m.ReplyName == "Alice")), 3000),
              "Reply arrives quoting the original message");
        var bGrp = b.Conv(gid);
        var cGrp = c.Conv(gid);
        b.Do(() => b.Svc.Forward(orig, new List<Conversation> { bGrp }));
        Check(WaitUntil(() => c.Run(() => cGrp.Messages.Any(m => m.Text == "Hi Bob! 👋 Lunch at 12?" && m.Forwarded == "Alice")), 3000),
              "Forwarded into the group, labelled \"Forwarded from Alice\"");
        b.Do(() => b.Svc.SendText(bGrp, "@Alice can you book the table?", null, new List<string> { aId }, null));
        Check(WaitUntil(() => a.Run(() => grp.Messages.Any(m => m.Text.StartsWith("@Alice") && m.MentionsMe)), 3000), "@mention flags the message for Alice");
        Check(c.Run(() => !cGrp.Messages.First(m => m.Text.StartsWith("@Alice")).MentionsMe), "…but not for Cara");
        b.Do(() => b.Svc.SendText(bGrp, "and @Cara too", null, null, null));
        Check(WaitUntil(() => c.Run(() => cGrp.Messages.Any(m => m.Text == "and @Cara too" && m.MentionsMe)), 3000), "A typed @Name counts too");

        Console.WriteLine("Seen receipts");
        a.Do(() => a.Svc.SendText(aToB, "Did you see this?"));
        WaitUntil(() => b.Run(() => bobConv.Messages.Any(m => m.Text == "Did you see this?")), 3000);
        b.Do(() => b.Svc.MarkRead(bobConv));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.Text == "Did you see this?").Footer.EndsWith("Seen")), 3000),
              "Opening the chat shows \"Seen\" to the sender");
        a.Do(() => a.Svc.SendText(grp, "Group check"));
        WaitUntil(() => b.Run(() => bGrp.Messages.Any(m => m.Text == "Group check")) && c.Run(() => cGrp.Messages.Any(m => m.Text == "Group check")), 3000);
        b.Do(() => b.Svc.MarkRead(bGrp));
        c.Do(() => c.Svc.MarkRead(cGrp));
        Check(WaitUntil(() => a.Run(() => grp.Messages.Last(m => m.Text == "Group check").Footer.EndsWith("Seen by 2")), 3000), "Groups show \"Seen by 2\"");
        c.Do(() => { c.Svc.Settings.ReadReceipts = false; });
        a.Do(() => a.Svc.SendText(grp, "Quiet reader?"));
        WaitUntil(() => c.Run(() => cGrp.Messages.Any(m => m.Text == "Quiet reader?")), 3000);
        c.Do(() => c.Svc.MarkRead(cGrp));
        Thread.Sleep(500);
        Check(!a.Run(() => grp.Messages.Last(m => m.Text == "Quiet reader?").SeenIds.Contains(cId)), "Turning read receipts off stops sending them");
        c.Do(() => { c.Svc.Settings.ReadReceipts = true; });

        Console.WriteLine("Pins");
        var toPin = a.Run(() => grp.Messages.First(m => m.Text == "Pizza?"));
        a.Do(() => a.Svc.PinMessage(grp, toPin, true));
        Check(WaitUntil(() => b.Run(() => bGrp.HasPin && bGrp.CurrentPin.MsgId == toPin.Id) && c.Run(() => cGrp.HasPin), 3000),
              "Pinned message shows for everyone in the group");
        b.Do(() => b.Svc.SetPin(bGrp, toPin.Id, "Pizza?", false));
        Check(WaitUntil(() => !a.Run(() => grp.HasPin) && !c.Run(() => cGrp.HasPin), 3000), "Anyone in the group can unpin it");
        Check(!b.Run(() => b.Svc.FindConversation(chId).CanPin), "Only admins can pin in a channel");

        Console.WriteLine("Saved messages, search, delete");
        var savedCopy = a.Run(() => a.Svc.SaveToSaved(aToB, aToB.Messages.First(m => m.Text == "Hi Bob! 👋 Lunch at 12?")));
        Check(a.Run(() => a.Svc.Saved.Messages.Contains(savedCopy)) && savedCopy.Origin == "You · Bob", "Message copied to Saved messages with where it came from");
        a.Do(() => a.Svc.SendText(a.Svc.Saved, "Note to self: كتاب order"));
        Check(a.Run(() => a.Svc.Saved.Messages.Last().State == null), "Notes to self stay on this PC");
        Check(a.Run(() => a.Svc.Search("lunch", null, 50).Count) >= 2, "Global search finds the message and its saved copy");
        Check(a.Run(() => a.Svc.Search("کتاب", null, 50).Any(h => h.Conv.Kind == ConvKind.Saved)), "Search treats Arabic ك and Persian ک as the same letter");
        Check(a.Run(() => a.Svc.Search("pizza", grp, 50).Count) == 1, "Per-chat search stays inside that chat");
        a.Do(() => a.Svc.DeleteMessage(a.Svc.Saved, savedCopy));
        Check(!a.Run(() => a.Svc.Saved.Messages.Contains(savedCopy)), "Delete for me removes it");
        Check(Util.IsRtl("سلام دنیا") && !Util.IsRtl("Hello سلام") && Util.IsRtl("۱۲ سلام"), "Right-to-left text is detected by its first letter");

        Console.WriteLine("Other IP ranges");
        Check(Util.ExpandRange("192.168.2.0/24").Count == 254 && Util.ExpandRange("10.0.0.5-10.0.0.9").Count == 5
              && Util.ExpandRange("10.0.0.5-9").Count == 5 && Util.ExpandRange("10.0.0.0/16") == null
              && Util.IsValidTarget("192.168.3.7") && !Util.IsValidTarget("hello"), "Ranges like 192.168.2.0/24 and 10.0.0.5-40 are understood");
        // Dan can't hear any broadcasts (as if on another subnet) and only knows one address.
        var d = new Node("Dan", Path.Combine(root, "d"));
        sw.Restart();
        d.Start(s => { s.NoUdp = true; });
        d.Do(() => d.Svc.ApplySettings("Dan", "", null, true, true, true, false, new List<string> { "127.0.0.1" }, null, 0));
        string dId = d.Id;
        Check(WaitUntil(() => d.Sees(aId) && d.Sees(bId) && d.Sees(cId), 8000),
              "A PC on another range finds everyone from one known address (" + sw.ElapsedMilliseconds + " ms)");
        Check(WaitUntil(() => a.Sees(dId) && b.Sees(dId) && c.Sees(dId), 8000), "…and everyone finds it");
        d.Do(() => d.Svc.SendText(d.Svc.ConversationWith(d.Svc.KnownPeers.First(p => p.Id == cId)), "Hello from the other floor"));
        Check(WaitUntil(() => c.Run(() => { var cv = c.Svc.FindConversation(dId); if (cv == null) return false; c.Svc.EnsureHistory(cv); return cv.Messages.Any(m => m.Text == "Hello from the other floor"); }), 5000),
              "Messages flow between the two ranges");
        d.Stop();

        Console.WriteLine("History paging");
        a.Do(() => { for (int i = 0; i < 260; i++) a.Svc.SendText(a.Svc.Saved, "note " + i); });
        var reader = new ChatService(new Store(a.Dir), x => { });
        reader.Load();
        reader.EnsureHistory(reader.Saved);
        Check(reader.Saved.Messages.Count == ChatService.FirstPage && reader.Saved.HasOlder, "Opens with the latest " + ChatService.FirstPage + " messages, older ones on request");
        int total = reader.Saved.Messages.Count + reader.Saved.Older.Count;
        reader.RevealOlder(reader.Saved, ChatService.PageSize);
        Check(reader.Saved.Messages.Count == ChatService.FirstPage + ChatService.PageSize && reader.Saved.HasOlder, "Show earlier messages adds " + ChatService.PageSize + " more");
        while (reader.Saved.HasOlder) reader.RevealOlder(reader.Saved, ChatService.PageSize);
        Check(reader.Saved.Messages.Count == total && reader.Saved.Messages.First().ShowDay &&
              reader.Saved.Messages.Last().Text == "note 259", "…until everything is shown, in order");

        Console.WriteLine("File transfer (100 MB)");
        var src = MakeFile(root, "big file.bin", 100L * 1024 * 1024);
        var srcHash = Hash(src);
        a.Do(() => a.Svc.SendFile(aToB, src));
        ChatMessage offer = null;
        Check(WaitUntil(() => (offer = b.Run(() => b.Svc.Conversations.First(x => x.Id == aId).Messages.LastOrDefault(m => m.IsFile && m.FileState == "offered"))) != null, 3000), "Bob gets the file offer");
        sw.Restart();
        b.Do(() => b.Svc.AcceptFile(offer));
        Check(WaitUntil(() => b.Run(() => offer.FileState) == "done", 60000), "Transfer completes on Bob's side (" + sw.ElapsedMilliseconds + " ms)");
        var secs = sw.Elapsed.TotalSeconds;
        Console.WriteLine("        throughput ≈ " + (100 / secs).ToString("0") + " MB/s (loopback)");
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.IsFile).FileState) == "done", 5000), "Alice sees 'Sent'");
        var saved = b.Run(() => offer.LocalPath);
        Check(File.Exists(saved) && Hash(saved) == srcHash, "Saved file is byte-identical");
        a.Do(() => a.Svc.SendText(aToB, "Docs are at https://pejvakshop.ir/docs."));
        var media = a.Run(() => a.Svc.Media(aToB));
        Check(media.Any(i => i.Kind == "doc" && i.Title == "big file.bin") && media.Any(i => i.Kind == "link" && i.Url == "https://pejvakshop.ir/docs"),
              "Media browser lists the sent file and the shared link");

        Console.WriteLine("Folder transfer");
        var folder = Path.Combine(root, "Project docs");
        Directory.CreateDirectory(Path.Combine(folder, "drawings"));
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "hello");
        MakeFile(Path.Combine(folder, "drawings"), "plan.bin", 3L * 1024 * 1024);
        MakeFile(folder, "data.bin", 1024 * 1024);
        a.Do(() => a.Svc.SendFile(aToB, folder));
        ChatMessage fOffer = null;
        Check(WaitUntil(() => (fOffer = b.Run(() => bobConv.Messages.LastOrDefault(m => m.IsFile && m.IsFolder && m.FileState == "offered"))) != null, 10000),
              "Bob gets a folder offer (zipped automatically)");
        b.Do(() => b.Svc.AcceptFile(fOffer));
        Check(WaitUntil(() => b.Run(() => fOffer.FileState) == "done", 20000), "Folder transfer completes");
        var got = b.Run(() => fOffer.LocalPath);
        Check(Directory.Exists(got) && Path.GetFileName(got) == "Project docs"
              && Hash(Path.Combine(got, "drawings", "plan.bin")) == Hash(Path.Combine(folder, "drawings", "plan.bin"))
              && File.ReadAllText(Path.Combine(got, "readme.txt")) == "hello", "Folder arrives unpacked, every file intact, subfolders kept");
        Check(!File.Exists(got + ".zip"), "…and the temporary zip is cleaned up");
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.IsFolder).FileState) == "done", 3000), "Alice sees it as sent");

        Console.WriteLine("Buttons while controlling a screen");
        var bar = new EdgeBar();
        long clock = 0;
        Func<double, double, bool, int, bool> rest = (x, y, held, ms) => { for (int i = 0; i < ms; i += 50) { clock += 50; bar.Update(x, y, true, held, 3, 70, 230, clock); } return bar.Visible; };
        bar.Show(clock, 3000);
        Check(rest(0, 500, false, 2500) && !rest(0, 500, false, 600), "They show at first, then go away");
        Check(!rest(0, 1, false, 150) && !rest(0, 300, false, 100) && !rest(700, 0, false, 2000) && !rest(0, 0, true, 2000), "Passing the edge, the corners and dragging don't bring them back");
        Check(rest(0, 0, false, 400) && rest(100, 40, false, 5000) && !rest(0, 200, false, 1000), "Resting at the top middle does, and they stay while the pointer is on them");

        Console.WriteLine("Links");
        Func<string, string> marked = t => string.Concat(Util.SplitLinks(t).Select(p => p.Value ? "[" + p.Key + "]" : p.Key).ToArray());
        Check(marked("see https://a.ir/x?y=1, and (www.b.com).") == "see [https://a.ir/x?y=1], and ([www.b.com])." && marked("نقشه: http://a.ir/نقشه، ممنون") == "نقشه: [http://a.ir/نقشه]، ممنون"
              && marked("https://a.ir https://b.ir") == "[https://a.ir] [https://b.ir]", "Links are found without the punctuation after them");
        Check(!Util.HasLink("no link, file.txt, javascript:alert(1) or file://server/x") && !Util.HasLink(null) && marked("www.") == "www.", "Other text isn't turned into links");

        Console.WriteLine("Link cards");
        TestCards(a, b, aToB, bobConv);
        Console.WriteLine("GIFs");
        TestGifs(root);
        var gifData = Gif.Make(40, 30, 6, false);
        var gifFile = Path.Combine(root, "party.gif");
        File.WriteAllBytes(gifFile, gifData);
        Check(a.Run(() => a.Svc.Gifs.Add(gifFile, null)) == null && a.Run(() => a.Svc.Gifs.Items.Count) == 1, "Alice adds a GIF to her library");
        a.Do(() => a.Svc.SendGif(aToB, a.Svc.Gifs.Items[0]));
        ChatMessage gifMsg = null;
        Check(WaitUntil(() => (gifMsg = b.Run(() => bobConv.Messages.LastOrDefault(m => m.IsGif))) != null && b.Run(() => gifMsg.ShowGif), 8000), "It arrives and shows without clicking Accept, though Bob's PC asks for files");
        Check(b.Run(() => gifMsg.FileName == "party.gif" && gifMsg.LocalPath.StartsWith(b.Svc.Gifs.ReceivedDir) && !gifMsg.ShowFileCard && !gifMsg.IsNewFile) && Hash(b.Run(() => gifMsg.LocalPath)) == Hash(gifFile), "…intact, under its own name, and not in the downloads folder");
        Check(b.Run(() => b.Svc.Gifs.Find(gifMsg.LocalPath)) == null, "It isn't in Bob's library yet");
        Check(b.Run(() => b.Svc.Gifs.Add(gifMsg.LocalPath, gifMsg.FileName) ?? b.Svc.Gifs.Add(gifMsg.LocalPath, null)) == null && b.Run(() => b.Svc.Gifs.Items.Count == 1 && b.Svc.Gifs.Find(gifMsg.LocalPath) != null), "Bob saves it; saving it twice keeps one");
        Check(b.Run(() => new GifLibrary(b.Svc.Store).Items.Count(i => i.Name == "party.gif")) == 1, "The library is still there after a restart");
        b.Do(() => b.Svc.SendGif(bobConv, b.Svc.Gifs.Items[0]));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Any(m => m.IsGif && !m.Mine && m.ShowGif)), 8000), "Bob sends it back from his library");
        a.Do(() => a.Svc.Forward(aToB.Messages.First(m => m.IsGif && m.Mine), new List<Conversation> { aToB }));
        Check(WaitUntil(() => b.Run(() => bobConv.Messages.Last().IsGif && bobConv.Messages.Last().Forwarded != null && bobConv.Messages.Last().FileName == "party.gif" && bobConv.Messages.Last().ShowGif), 8000), "A forwarded GIF keeps its name");
        b.Do(() => b.Svc.Gifs.Remove(b.Svc.Gifs.Items[0]));
        Check(b.Run(() => b.Svc.Gifs.Items.Count == 0 && bobConv.Messages.Where(m => m.IsGif).All(m => File.Exists(m.LocalPath))), "Removing it from the library leaves the messages alone");
        b.Do(() => b.Svc.Settings.AutoGifs = false);
        a.Do(() => a.Svc.SendGif(aToB, a.Svc.Gifs.Items[0]));
        Check(WaitUntil(() => b.Run(() => bobConv.Messages.Last().IsGif && bobConv.Messages.Last().FileState == "offered" && bobConv.Messages.Last().ShowFileCard), 5000), "With the setting off, a GIF asks first like other files");
        b.Do(() => { b.Svc.DeclineFile(bobConv.Messages.Last()); b.Svc.Settings.AutoGifs = null; });
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.Mine && m.IsFile).HasGifStatus), 3000), "…and Alice sees it was declined");
        var fakeGif = MakeFile(root, "fake.gif", 5000);
        var bigGif = MakeFile(root, "big.gif", GifPlayer.MaxBytes + 1);
        Check(a.Run(() => a.Svc.Gifs.Add(fakeGif, null) != null && a.Svc.Gifs.Add(bigGif, null) != null && a.Svc.Gifs.Items.Count == 1), "Files that aren't GIFs, and ones over 10 MB, aren't added");
        a.Do(() => a.Svc.SendFile(aToB, bigGif));
        Check(WaitUntil(() => b.Run(() => bobConv.Messages.Last().FileName == "big.gif" && bobConv.Messages.Last().FileState == "offered"), 5000), "A GIF over 10 MB is an ordinary file");
        b.Do(() => b.Svc.DeclineFile(bobConv.Messages.Last()));

        Console.WriteLine("Auto-accept");
        b.Do(() => { b.Svc.Settings.AutoAcceptFiles = true; b.Svc.Settings.AutoAcceptMaxMB = 1; });
        var smallAuto = MakeFile(root, "minutes.docx", 200 * 1024);
        a.Do(() => a.Svc.SendFile(aToB, smallAuto));
        ChatMessage autoMsg = null;
        Check(WaitUntil(() => (autoMsg = b.Run(() => bobConv.Messages.LastOrDefault(m => m.IsFile && m.FileName == "minutes.docx"))) != null
                              && b.Run(() => autoMsg.FileState) == "done", 8000), "Small file is accepted and saved without clicking Accept");
        Check(Hash(b.Run(() => autoMsg.LocalPath)) == Hash(smallAuto), "…and arrives intact");
        Check(b.Run(() => autoMsg.IsNewFile && !fOffer.IsNewFile && !offer.IsNewFile), "The file received last is marked as new, the ones before it aren't any more");
        Check(a.Run(() => !aToB.Messages.Any(m => m.IsNewFile)), "…and files you send never are");
        b.Do(() => b.Svc.NewFileFor = TimeSpan.Zero);
        Check(WaitUntil(() => b.Run(() => !autoMsg.IsNewFile), 3000), "…until its time (5 minutes) is up");
        b.Do(() => b.Svc.NewFileFor = TimeSpan.FromMinutes(5));

        Console.WriteLine("Chat list sections");
        int listRefreshes = 0;
        b.Do(() => b.Svc.PeersChanged += () => listRefreshes++);
        Check(b.Run(() => bobConv.SectionTitle) == "Online", "Someone available is under Online");
        a.Do(() => a.Svc.SetStatus("away"));
        Check(WaitUntil(() => b.Run(() => bobConv.SectionTitle == "Away" && listRefreshes > 0), 3000), "They move to Away when their status changes, and the list is told");
        a.Do(() => a.Svc.SetStatus("busy"));
        Check(WaitUntil(() => b.Run(() => bobConv.SectionTitle) == "Busy (DND)", 3000), "…to Busy (DND)");
        Check(b.Run(() => ChatService.CompareForList(bobConv, b.Svc.Everyone) < 0), "…which is listed above groups and channels");
        a.Do(() => a.Svc.SetStatus("available"));
        Check(WaitUntil(() => b.Run(() => bobConv.SectionTitle) == "Online", 3000), "…and back to Online");
        var bigAuto = MakeFile(root, "video.mp4", 3L * 1024 * 1024);
        var exe = MakeFile(root, "tool.exe", 50 * 1024);
        a.Do(() => { a.Svc.SendFile(aToB, bigAuto); a.Svc.SendFile(aToB, exe); });
        Check(WaitUntil(() => b.Run(() => bobConv.Messages.Count(m => m.IsFile && (m.FileName == "video.mp4" || m.FileName == "tool.exe"))) == 2, 5000), "Bob gets both offers");
        Thread.Sleep(600);
        Check(b.Run(() => bobConv.Messages.Last(m => m.FileName == "video.mp4").FileState) == "offered", "A file over the size limit still asks first");
        Check(b.Run(() => bobConv.Messages.Last(m => m.FileName == "tool.exe").FileState) == "offered", "Programs (.exe) always ask first");
        b.Do(() =>
        {
            foreach (var m in bobConv.Messages.Where(x => x.IsFile && x.FileState == "offered").ToList()) b.Svc.DeclineFile(m);
            b.Svc.Settings.AutoAcceptFiles = false;
        });
        WaitUntil(() => a.Run(() => aToB.Messages.Where(m => m.IsFile).All(m => m.FileState != "waiting")), 3000);

        Console.WriteLine("File decline + cancel");
        var small = MakeFile(root, "notes.txt", 1000);
        a.Do(() => a.Svc.SendFile(aToB, small));
        ChatMessage offer2 = null;
        WaitUntil(() => (offer2 = b.Run(() => b.Svc.Conversations.First(x => x.Id == aId).Messages.LastOrDefault(m => m.IsFile && m.FileState == "offered"))) != null, 3000);
        b.Do(() => b.Svc.DeclineFile(offer2));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.IsFile).FileState) == "declined", 3000), "Alice sees the decline");

        var huge = MakeFile(root, "huge.bin", 600L * 1024 * 1024);
        a.Do(() => a.Svc.SendFile(aToB, huge));
        ChatMessage offer3 = null;
        WaitUntil(() => (offer3 = b.Run(() => b.Svc.Conversations.First(x => x.Id == aId).Messages.LastOrDefault(m => m.IsFile && m.FileState == "offered"))) != null, 3000);
        b.Do(() => b.Svc.AcceptFile(offer3));
        WaitUntil(() => b.Run(() => offer3.Progress) > 3, 20000);
        b.Do(() => b.Svc.CancelFile(offer3));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last(m => m.IsFile).FileState) == "cancelled", 5000), "Receiver cancels mid-transfer; sender sees it");
        Check(a.Run(() => aToB.Messages.Last(m => m.IsFile).Error) == "Cancelled by Bob", "…and is told who cancelled, not shown an error");
        Thread.Sleep(500);
        Check(!Directory.GetFiles(Path.Combine(b.Dir, "downloads"), "*.part").Any(), "No partial files left behind");

        Console.WriteLine("Offline delivery");
        b.Do(() => b.Svc.DeleteMessage(b.Svc.Everyone, b.Svc.Everyone.Messages.First(m => m.Text == "Fire drill at 3pm")));
        b.Stop();
        Check(WaitUntil(() => !a.Sees(bId), 3000), "Alice sees Bob go offline right away");
        a.Do(() => a.Svc.SendText(aToB, "Sent while you were away"));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last().State) == "queued", 3000), "Message is queued");
        var b2 = new Node("Bob", b.Dir);
        b2.Start();
        Check(WaitUntil(() => b2.Run(() => { var cv = b2.Svc.Conversations.FirstOrDefault(x => x.Id == aId); if (cv == null) return false; b2.Svc.EnsureHistory(cv); return cv.Messages.Any(m => m.Text == "Sent while you were away"); }), 5000),
              "Bob gets it when he comes back");
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Last().State) == "delivered", 3000), "Alice's message flips to Delivered");
        Check(a.Run(() => a.Svc.PendingCount) == 0, "Queue is empty");

        Console.WriteLine("Previews, versions, delete for everyone, block, pin");
        var bobA = b2.Run(() => b2.Svc.ConversationWith(b2.Svc.KnownPeers.First(p => p.Id == aId)));
        a.Do(() => a.Svc.SendText(aToB, "Typo here, ignore me"));
        Check(WaitUntil(() => b2.Run(() => { b2.Svc.EnsureHistory(bobA); return bobA.Messages.Any(m => m.Text == "Typo here, ignore me"); }), 5000), "Bob gets Alice's message");
        Check(b2.Run(() => bobA.Preview) == "Typo here, ignore me" && a.Run(() => aToB.Preview) == "You: Typo here, ignore me",
              "The chat list shows the start of the last message (\"You: …\" for your own)");
        Check(WaitUntil(() => b2.Run(() => bobA.HeaderSubtitle).Contains("v" + Brand.Version), 12000), "Bob's chat header shows Alice's app version");
        var typo = a.Run(() => aToB.Messages.Last(m => m.Text == "Typo here, ignore me"));
        Check(a.Run(() => a.Svc.CanDeleteForEveryone(aToB, typo)) && !b2.Run(() => b2.Svc.CanDeleteForEveryone(bobA, bobA.Messages.Last(m => m.Text == "Typo here, ignore me"))),
              "Only the sender can delete a message for everyone");
        a.Do(() => a.Svc.DeleteForEveryone(aToB, typo));
        Check(a.Run(() => aToB.Messages.Any(m => m.Id == typo.Id && m.IsDeleted && m.DeletedText == "You deleted this message")), "Alice sees \"You deleted this message\"");
        Check(WaitUntil(() => b2.Run(() => bobA.Messages.Any(m => m.Id == typo.Id && m.IsDeleted && m.DeletedText == "This message was deleted")), 5000),
              "Bob sees \"This message was deleted\" in its place");
        Check(b2.Run(() => !bobA.Messages.Any(m => m.Text == "Typo here, ignore me") && bobA.Preview == "Message deleted"), "…the text is gone from his chat and preview");
        Check(b2.Run(() => bobA.Messages.Any(m => m.Mine && !m.IsDeleted)), "(Bob has messages of his own)");
        var reread = new ChatService(new Store(b2.Dir), x => { });
        reread.Load();
        var rereadConv = reread.FindConversation(aId);
        reread.EnsureHistory(rereadConv);
        Check(rereadConv.Messages.Any(m => m.Id == typo.Id && m.IsDeleted) && rereadConv.Preview == "Message deleted", "The deletion is kept in Bob's history and preview after a restart");

        a.Do(() => a.Svc.SetBlocked(aToB.Peer, true));
        Check(a.Run(() => aToB.IsBlocked && !aToB.CanPost && aToB.ListSubtitle == "Blocked"), "Alice blocks Bob: his chat says Blocked and she can't write there");
        b2.Do(() => b2.Svc.SendText(bobA, "Are you ignoring me?"));
        Thread.Sleep(1500);
        Check(!a.Run(() => aToB.Messages.Any(m => m.Text == "Are you ignoring me?")), "Bob's messages to her are dropped while he's blocked");
        a.Do(() => a.Svc.SetBlocked(aToB.Peer, false));
        b2.Do(() => b2.Svc.SendText(bobA, "Hello again"));
        Check(WaitUntil(() => a.Run(() => aToB.Messages.Any(m => m.Text == "Hello again")), 5000) && a.Run(() => aToB.CanPost), "After unblocking, his messages arrive again");

        a.Do(() => a.Svc.SetPinned(a.Svc.Saved, true));
        Check(a.Run(() => { var l = a.Svc.Conversations.ToList(); l.Sort(ChatService.CompareForList); return l[0] == a.Svc.Saved && a.Svc.Saved.IsPinned; }),
              "A pinned chat stays at the top of the list");
        a.Do(() => a.Svc.SetPinned(a.Svc.Saved, false));
        Check(a.Run(() => !a.Svc.Saved.IsPinned && (a.Svc.Settings.PinnedChats == null || a.Svc.Settings.PinnedChats.Count == 0)), "…and can be unpinned");

        Console.WriteLine("Reactions, edits, must-read announcements, files in groups");
        var lunch = a.Run(() => a.Svc.SendText(aToB, "Lunch at 1?", null, null, null));
        ChatMessage bobLunch = null;
        Check(WaitUntil(() => (bobLunch = b2.Run(() => bobA.Messages.FirstOrDefault(m => m.Id == lunch.Id))) != null, 5000), "Bob gets \"Lunch at 1?\"");
        b2.Do(() => b2.Svc.ToggleReaction(bobA, bobLunch, "👍"));
        Check(WaitUntil(() => a.Run(() => lunch.Reactions.Any(r => r.Emoji == "👍" && r.Count == 1 && r.Names.Contains("Bob"))), 4000), "Bob reacts 👍; Alice sees it with his name");
        Check(b2.Run(() => bobLunch.Reactions.Single().Mine), "…and on Bob's side the chip is marked as his");
        b2.Do(() => b2.Svc.ToggleReaction(bobA, bobLunch, "👍"));
        Check(WaitUntil(() => a.Run(() => !lunch.HasReactions), 4000), "Clicking it again takes the reaction away for both");
        Check(!b2.Run(() => b2.Svc.CanEdit(bobA, bobLunch)) && a.Run(() => a.Svc.CanEdit(aToB, lunch)), "Only the sender can edit a message");
        a.Do(() => a.Svc.EditMessage(aToB, lunch, "Lunch at 1:30?"));
        Check(WaitUntil(() => b2.Run(() => bobLunch.Text == "Lunch at 1:30?" && bobLunch.Edited && bobLunch.Footer.Contains("edited")), 4000),
              "Alice edits it: Bob sees the new text, marked \"edited\"");
        Check(b2.Run(() => bobA.Preview) == "Lunch at 1:30?", "…and the chat list preview updates");

        var cGrpConv = c.Conv(gid);
        ChatMessage arrived = null;
        c.Do(() => c.Svc.MustReadArrived += (cv, m) => arrived = m);
        var drill = a.Run(() => a.Svc.SendText(grp, "Fire drill Friday at 10", null, null, null, true));
        Check(a.Run(() => drill.MustRead && drill.AckText == "Read by 0 of 2"), "Alice posts a must-read announcement to the group (read by 0 of 2)");
        Check(WaitUntil(() => arrived != null && arrived.NeedsAck, 4000), "Cara gets it as an announcement that needs \"Got it\"");
        c.Do(() => c.Svc.ConfirmRead(cGrpConv, arrived));
        Check(WaitUntil(() => a.Run(() => drill.AckText) == "Read by 1 of 2", 4000) && a.Run(() => drill.AckTip).Contains("Not yet: Bob"),
              "Cara confirms: Alice sees \"Read by 1 of 2\", with Bob listed as not yet");
        Check(c.Run(() => !arrived.NeedsAck && arrived.AckedByMe), "Cara's copy shows she confirmed");

        var shareFile = Path.Combine(root, "agenda.txt");
        File.WriteAllText(shareFile, "Agenda for the move: boxes, labels, keys.");
        var gfile = a.Run(() => a.Svc.SendFile(grp, shareFile, null));
        Check(a.Run(() => gfile.FileState) == "shared", "Alice shares a file in the group");
        ChatMessage cOffer = null;
        Check(WaitUntil(() => (cOffer = c.Run(() => cGrpConv.Messages.FirstOrDefault(m => m.IsFile && m.FileName == "agenda.txt"))) != null, 4000), "Cara sees it in the group");
        c.Do(() => c.Svc.AcceptFile(cOffer));
        Check(WaitUntil(() => c.Run(() => cOffer.FileState) == "done", 6000) && File.ReadAllText(c.Run(() => cOffer.LocalPath)) == File.ReadAllText(shareFile),
              "Cara downloads it from Alice, byte for byte");
        Check(WaitUntil(() => a.Run(() => gfile.Downloads) == 1, 3000) && a.Run(() => gfile.FileStatus).Contains("1 download"), "Alice sees \"Shared · 1 download\"");

        Console.WriteLine("Behind a router that rewrites addresses (NAT)");
        // "Far" only listens on 127.0.0.1 but its connections arrive from 127.0.0.3, like a PC on another range
        // whose router puts its own address on everything. Nothing listens on 127.0.0.3, so replying to the
        // address the packets came from fails: before the fix, messages to Far waited forever.
        var far = new Node("Far", Path.Combine(root, "far"));
        far.Start(s =>
        {
            s.NoUdp = true;
            s.ConfigureNet = n => { n.ListenOn = System.Net.IPAddress.Parse("127.0.0.1"); n.SourceAddress = System.Net.IPAddress.Parse("127.0.0.3"); n.AdvertiseOverride = new List<string> { "127.0.0.1" }; };
        });
        var near = new Node("Near", Path.Combine(root, "near"));
        near.Start(s => { s.NoUdp = true; s.ConfigureNet = n => n.AdvertiseOverride = new List<string> { "127.0.0.1" }; });
        string farId = far.Id, nearId = near.Id;
        int farPort = far.Run(() => far.Svc.Net.TcpPort);
        near.Do(() => near.Svc.Net.HelloTcp(System.Net.IPAddress.Loopback, farPort));
        Check(WaitUntil(() => near.Sees(farId) && far.Sees(nearId), 5000), "They find each other");
        Check(near.Run(() => near.Svc.KnownPeers.First(p => p.Id == farId).Observed.ToString()) == "127.0.0.3", "Near sees Far's packets arriving from the router's address");
        Check(near.Run(() => near.Svc.KnownPeers.First(p => p.Id == farId).Address.ToString()) == "127.0.0.1", "…but uses Far's own address");
        var nearToFar = near.Run(() => near.Svc.ConversationWith(near.Svc.KnownPeers.First(p => p.Id == farId)));
        near.Do(() => near.Svc.SendText(nearToFar, "Can you hear me across the router?"));
        Check(WaitUntil(() => far.Run(() => { var cv = far.Svc.FindConversation(nearId); if (cv == null) return false; far.Svc.EnsureHistory(cv); return cv.Messages.Any(m => m.Text == "Can you hear me across the router?"); }), 8000),
              "Near's message reaches Far (no more \"waiting\")");
        Check(WaitUntil(() => near.Run(() => nearToFar.Messages.Last().State) == "delivered", 5000), "…and shows Delivered");
        far.Do(() => far.Svc.SendText(far.Svc.ConversationWith(far.Svc.KnownPeers.First(p => p.Id == nearId)), "Yes, loud and clear"));
        Check(WaitUntil(() => near.Run(() => nearToFar.Messages.Any(m => m.Text == "Yes, loud and clear")), 5000), "Replies work the other way too");
        Check(near.Run(() => nearToFar.HeaderSubtitle).Contains("127.0.0.1") && !near.Run(() => nearToFar.HeaderSubtitle).Contains("127.0.0.3"), "The chat header shows Far's real address, not the router's");
        far.Stop(); near.Stop();

        Console.WriteLine("Someone we can hear but can't connect to");
        // A pretend colleague whose presence arrives but whose TCP port answers nothing (like a Mac blocked by
        // Local Network privacy, or a firewall). They must not flicker offline, and messages must wait.
        var ghostId = "0123456789abcdef0123456789abcdef";
        Action ghostHere = () =>
        {
            using (var u = new System.Net.Sockets.UdpClient())
            {
                var pkt = System.Text.Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object>
                {
                    { "app", "hallway" }, { "v", 1 }, { "t", "here" }, { "id", ghostId }, { "port", 47999 }, { "name", "Ghost" }, { "host", "GHOST-PC" }
                }));
                u.Send(pkt, pkt.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 47950));
            }
        };
        ghostHere();
        Check(WaitUntil(() => a.Run(() => a.Svc.KnownPeers.Any(p => p.Id == ghostId && p.Online)), 3000), "Alice hears Ghost's presence");
        var ghostConv = a.Run(() => a.Svc.ConversationWith(a.Svc.KnownPeers.First(p => p.Id == ghostId)));
        int flips = 0;
        a.Do(() => a.Svc.PeersChanged += () => { if (!a.Svc.KnownPeers.First(p => p.Id == ghostId).Online) flips++; });
        a.Do(() => a.Svc.SendText(ghostConv, "Are you there?"));
        for (int i = 0; i < 6; i++) { Thread.Sleep(500); ghostHere(); }
        Check(a.Run(() => ghostConv.Peer.Online) && flips == 0, "Failed connections don't flip them to offline while they're heard (no flashing)");
        Check(WaitUntil(() => a.Run(() => ghostConv.Messages.Last().State) == "queued", 8000), "The message waits in the queue");
        Check(!a.Run(() => a.Svc.NetworkBlocked), "\"Connection refused\" isn't mistaken for a blocked local network");

        Console.WriteLine("History");
        var hist = b2.Run(() => new[] { b2.Svc.Conversations.First(x => x.Id == aId) }.SelectMany(x => x.Older.Concat(x.Messages)).Select(m => m.Kind + ":" + (m.Text ?? m.FileName) + ":" + (m.FileState ?? "")).ToList());
        Check(hist.Contains("text:Hi Bob! 👋 Lunch at 12?:"), "Earlier messages are still there after restart");
        Check(hist.Contains("file:big file.bin:done"), "Completed file keeps its state");
        Check(b2.Run(() => { var cv = b2.Svc.FindConversation(aId); return cv != null && cv.LastActivity > DateTime.Now.AddMinutes(-10) && cv.LastActivity <= DateTime.Now.AddSeconds(5); }),
              "Chat order survives a restart (last message time read back from history)");
        Check(b2.Run(() => ChatService.CompareForList(b2.Svc.FindConversation(aId), b2.Svc.Saved) < 0), "Chats with recent messages sort above ones without");
        Check(b2.Conv(gid) != null, "Group survives restart");
        Check(b2.Run(() => { var cv = b2.Svc.FindConversation(chId); return cv != null && cv.Kind == ConvKind.Channel && !cv.CanPost; }), "Channel survives restart, still read-only");
        Check(!b2.Run(() => { b2.Svc.EnsureHistory(b2.Svc.Everyone); return b2.Svc.Everyone.Messages.Any(m => m.Text == "Fire drill at 3pm"); }), "Deleted message stays deleted after restart");

        a.Stop(); b2.Stop(); c.Stop();
        try { Directory.Delete(root, true); } catch { }
        Console.WriteLine(failures == 0 ? "\nALL PASSED" : "\n" + failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
