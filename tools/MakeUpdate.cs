// Run by release.cmd:
//   MakeUpdate.exe key <UpdateKey.cs> <update-key.enc> <old unlocked key>
//                                                          makes the signing key the first time, checks it afterwards
//   MakeUpdate.exe <release folder> <CHANGELOG.fa.md>      writes update.json and notes.md (the app signs when pushing)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Hallway;

static class MakeUpdate
{
    static int Key(string source, string file, string oldFile)
    {
        string pub;
        if (File.Exists(file)) pub = SigningKey.PublicIn(File.ReadAllText(file));
        else
        {
            bool old = File.Exists(oldFile);
            if (!old && UpdateKey.Public.Length > 0)
            {
                Console.WriteLine("The signing key is missing: " + Path.GetFullPath(file));
                Console.WriteLine("Put your backup of it there. Without it the installed copies won't accept this release.");
                Console.WriteLine("If it's lost for good: empty the text in src\\UpdateKey.cs, run this again, and replace the program on every PC by hand once.");
                return 1;
            }
            var xml = old ? File.ReadAllText(oldFile) : SigningKey.Create();
            pub = SigningKey.PublicOf(xml);
            if (UpdateKey.Public.Length > 0 && pub != UpdateKey.Public) { Console.WriteLine(oldFile + " isn't the key in src\\UpdateKey.cs."); return 1; }
            Console.WriteLine();
            Console.WriteLine("Choose the password for pushing updates (at least " + SigningKey.MinPassword + " characters; five random words are good).");
            Console.WriteLine("Whoever has it can put a program on every PC. It can't be recovered, so keep it in a password manager.");
            string password;
            while (true)
            {
                password = Ask("Password: ");
                if (password == null) return 1;
                if (password.Length < SigningKey.MinPassword) { Console.WriteLine("That's too short."); continue; }
                if (Ask("Again:    ") == password) break;
                Console.WriteLine("Those weren't the same.");
            }
            var text = SigningKey.Lock(xml, password);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            if (SigningKey.Unlock(File.ReadAllText(file), password) != xml) { File.Delete(file); Console.WriteLine("Locking the key failed."); return 1; }
            Console.WriteLine("Your signing key is in " + Path.GetFullPath(file) + ", locked with that password.");
            if (old)
            {
                File.Delete(oldFile);
                Console.WriteLine("The unlocked copy (" + oldFile + ") has been deleted. Delete any other copies you made of it.");
                try { Directory.Delete(Path.GetDirectoryName(oldFile)); } catch { } // only when it's empty
            }
        }
        if (string.IsNullOrEmpty(pub)) { Console.WriteLine("The key file is damaged: " + Path.GetFullPath(file)); return 1; }
        if (pub == UpdateKey.Public) return 0;
        if (UpdateKey.Public.Length > 0) { Console.WriteLine("The signing key isn't the one in src\\UpdateKey.cs, so the installed copies won't accept this release."); return 1; }
        var code = File.ReadAllText(source, Encoding.UTF8);
        File.WriteAllText(source, code.Replace("Public = \"\"", "Public = \"" + pub + "\""), new UTF8Encoding(false));
        return 0;
    }

    /// Reads a password without showing it.
    static string Ask(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) { var line = Console.ReadLine(); Console.WriteLine(); return line; }
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); return sb.ToString(); }
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (k.KeyChar >= ' ') sb.Append(k.KeyChar);
        }
    }

    static int Main(string[] args)
    {
        if (args[0] == "key") return Key(args[1], args[2], args[3]);
        string dir = args[0], v = Brand.Version;
        var log = Changelog.Parse(File.ReadAllText(args[1], Encoding.UTF8));
        if (log.Count == 0 || log[0].Version != v || log[0].Items.Count == 0)
        {
            Console.WriteLine("CHANGELOG.fa.md has no entry for version " + v + " at the top. Write it first.");
            return 1;
        }
        var names = new Dictionary<string, string>
        {
            { "windows", "PejvakMessenger.exe" },
            { "mac-arm64", "Pejvak-Messenger-" + v + "-mac-apple-silicon.tar.gz" },
            { "mac-x64", "Pejvak-Messenger-" + v + "-mac-intel.tar.gz" },
            { "linux-x64", "pejvak-messenger-" + v + "-x64.tar.gz" },
            { "linux-arm64", "pejvak-messenger-" + v + "-arm64.tar.gz" },
            { "linux-deb-x64", "pejvak-messenger_" + v + "_amd64.deb" },
            { "linux-deb-arm64", "pejvak-messenger_" + v + "_arm64.deb" }
        };
        var files = new Dictionary<string, object>();
        foreach (var kv in names)
        {
            var path = Path.Combine(dir, kv.Value);
            if (!File.Exists(path)) { Console.WriteLine("  not included: " + kv.Value); continue; }
            var data = File.ReadAllBytes(path);
            files[kv.Key] = new Dictionary<string, object> { { "name", kv.Value }, { "size", data.LongLength }, { "sha256", Updater.HashOf(data) } };
        }
        if (!files.ContainsKey("windows")) { Console.WriteLine("PejvakMessenger.exe is missing."); return 1; }
        var notes = log.Take(15).Select(e => (object)new Dictionary<string, object>
        {
            { "version", e.Version }, { "date", e.Date == DateTime.MinValue ? "" : e.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }, { "items", e.Items.Cast<object>().ToList() }
        }).ToList();
        var json = Json.Write(new Dictionary<string, object> { { "version", v }, { "files", files }, { "notes", notes } });
        var back = UpdateInfo.Parse(json);
        if (back == null || back.Files.Count != files.Count || back.Notes.Count != notes.Count) { Console.WriteLine("update.json came out wrong."); return 1; }
        File.WriteAllText(Path.Combine(dir, "update.json"), json, new UTF8Encoding(false));

        var md = new StringBuilder("<div dir=\"rtl\">\n\n## " + log[0].Title + "\n\n");
        foreach (var i in log[0].Items) md.Append("- " + i + "\n");
        md.Append("\n</div>\n");
        File.WriteAllText(Path.Combine(dir, "notes.md"), md.ToString(), new UTF8Encoding(false));
        Console.WriteLine("Wrote update.json for version " + v + " (" + files.Count + " files)");
        return 0;
    }
}
