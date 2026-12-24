// Packs a "dotnet publish" Linux folder two ways:
//   pejvak-messenger_<version>_<arch>.deb       for Ubuntu, Debian, Mint, Pop!_OS… (installs to /opt, adds a menu entry)
//   pejvak-messenger-<version>-<label>.tar.gz   for any distro: unpack and run install.sh (no admin rights needed)
// File modes, the launcher symlink and root ownership are written explicitly, since this runs on Windows.
// Usage: dotnet run --file tools/PackLinux.cs -- <publish dir> <output dir> <version> <icons dir> <deb arch> <label>
using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

if (args.Length < 6)
{
    Console.Error.WriteLine("usage: PackLinux <publish dir> <output dir> <version> <icons dir> <amd64|arm64> <x64|arm64>");
    return 1;
}
string publish = Path.GetFullPath(args[0]), outDir = Path.GetFullPath(args[1]), version = args[2], icons = Path.GetFullPath(args[3]);
string debArch = args[4], label = args[5];
const string Id = "pejvak-messenger";
int[] iconSizes = { 32, 48, 64, 128, 256, 512 };
const UnixFileMode Exec = (UnixFileMode)0b111_101_101;  // 755
const UnixFileMode Plain = (UnixFileMode)0b110_100_100; // 644
var now = DateTimeOffset.UtcNow;
Directory.CreateDirectory(outDir);

var appFiles = Directory.GetFiles(publish, "*", SearchOption.AllDirectories)
    .Select(f => Path.GetRelativePath(publish, f).Replace('\\', '/'))
    .Where(f => !f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
    .OrderBy(f => f, StringComparer.Ordinal).ToList();
var appDirs = Directory.GetDirectories(publish, "*", SearchOption.AllDirectories)
    .Select(d => Path.GetRelativePath(publish, d).Replace('\\', '/')).OrderBy(d => d, StringComparer.Ordinal).ToList();
bool IsExec(string rel) => rel == "PejvakMessenger" || rel == "createdump" || rel.EndsWith(".so", StringComparison.Ordinal);

string Desktop(string exec) =>
    "[Desktop Entry]\nType=Application\nName=Pejvak Messenger\nGenericName=Office chat\nComment=Chat, files and screen sharing on your office network\n" +
    "Exec=" + exec + "\nIcon=" + Id + "\nTerminal=false\nCategories=Network;InstantMessaging;Chat;\nKeywords=chat;messenger;lan;office;pejvak;\n" +
    "StartupWMClass=" + Id + "\nStartupNotify=true\n";

// ================================================================ .deb

PaxTarEntry Entry(TarEntryType type, string name, UnixFileMode mode) =>
    new PaxTarEntry(type, name) { Mode = mode, ModificationTime = now, Uid = 0, Gid = 0, UserName = "root", GroupName = "root" };

byte[] TarGz(Action<TarWriter> fill)
{
    using var ms = new MemoryStream();
    using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
    using (var tar = new TarWriter(gz, TarEntryFormat.Pax, true))
        fill(tar);
    return ms.ToArray();
}

long installedBytes = 0;
var data = TarGz(tar =>
{
    var dirs = new SortedSet<string>(StringComparer.Ordinal) { "./opt/", "./opt/" + Id + "/", "./usr/", "./usr/bin/", "./usr/share/", "./usr/share/applications/",
        "./usr/share/icons/", "./usr/share/icons/hicolor/", "./usr/share/doc/", "./usr/share/doc/" + Id + "/" };
    foreach (var s in iconSizes) { dirs.Add($"./usr/share/icons/hicolor/{s}x{s}/"); dirs.Add($"./usr/share/icons/hicolor/{s}x{s}/apps/"); }
    foreach (var d in appDirs) dirs.Add("./opt/" + Id + "/" + d + "/");
    foreach (var d in dirs) tar.WriteEntry(Entry(TarEntryType.Directory, d, Exec));

    void File(string name, byte[] bytes, UnixFileMode mode)
    {
        var e = Entry(TarEntryType.RegularFile, name, mode);
        e.DataStream = new MemoryStream(bytes);
        tar.WriteEntry(e);
        installedBytes += bytes.Length;
    }
    foreach (var rel in appFiles) File("./opt/" + Id + "/" + rel, System.IO.File.ReadAllBytes(Path.Combine(publish, rel)), IsExec(rel) ? Exec : Plain);
    File("./usr/share/applications/" + Id + ".desktop", Encoding.UTF8.GetBytes(Desktop("/opt/" + Id + "/PejvakMessenger")), Plain);
    foreach (var s in iconSizes)
        File($"./usr/share/icons/hicolor/{s}x{s}/apps/{Id}.png", System.IO.File.ReadAllBytes(Path.Combine(icons, $"{Id}-{s}.png")), Plain);
    File("./usr/share/doc/" + Id + "/copyright", Encoding.UTF8.GetBytes("Pejvak Messenger\nCopyright Pejvak. Built for internal office use.\n"), Plain);
    var link = Entry(TarEntryType.SymbolicLink, "./usr/bin/" + Id, (UnixFileMode)0b111_111_111);
    link.LinkName = "/opt/" + Id + "/PejvakMessenger";
    tar.WriteEntry(link);
});

var control =
    "Package: " + Id + "\n" +
    "Version: " + version + "\n" +
    "Architecture: " + debArch + "\n" +
    "Maintainer: Pejvak Messenger <" + Id + "@localhost>\n" +
    "Installed-Size: " + (installedBytes / 1024 + 1) + "\n" +
    "Depends: libc6, libgcc-s1 | libgcc1, libstdc++6, libx11-6, libice6, libsm6, libfontconfig1, " +
    "libicu76 | libicu75 | libicu74 | libicu73 | libicu72 | libicu71 | libicu70 | libicu69 | libicu67 | libicu66 | libicu63\n" +
    "Recommends: libnotify-bin, libxss1, libxfixes3, pulseaudio-utils\n" +
    "Section: net\n" +
    "Priority: optional\n" +
    "Homepage: https://pejvakshop.ir\n" +
    "Description: Office chat on your local network\n" +
    " Pejvak Messenger finds colleagues on the office network automatically, with no\n" +
    " server or internet: chats, groups, channels, files and screen sharing.\n" +
    " Works together with the Windows and Mac versions.\n";
var controlTar = TarGz(tar =>
{
    tar.WriteEntry(Entry(TarEntryType.Directory, "./", Exec));
    var e = Entry(TarEntryType.RegularFile, "./control", Plain);
    e.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(control));
    tar.WriteEntry(e);
});

// A .deb is an "ar" archive: debian-binary, control.tar.gz, data.tar.gz (in that order).
var debPath = Path.Combine(outDir, $"{Id}_{version}_{debArch}.deb");
using (var fs = File.Create(debPath))
{
    void Ascii(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }
    void Member(string name, byte[] bytes)
    {
        Ascii(name.PadRight(16) + now.ToUnixTimeSeconds().ToString().PadRight(12) + "0".PadRight(6) + "0".PadRight(6) +
              "100644".PadRight(8) + bytes.Length.ToString().PadRight(10) + "`\n");
        fs.Write(bytes, 0, bytes.Length);
        if (bytes.Length % 2 == 1) Ascii("\n");
    }
    Ascii("!<arch>\n");
    Member("debian-binary", Encoding.ASCII.GetBytes("2.0\n"));
    Member("control.tar.gz", controlTar);
    Member("data.tar.gz", data);
}
Console.WriteLine("Wrote " + debPath + " (" + (new FileInfo(debPath).Length / 1048576.0).ToString("0.0") + " MB, " + appFiles.Count + " files)");

// ================================================================ .tar.gz + install.sh

var install = """
#!/bin/sh
# Installs Pejvak Messenger for the current user. No admin rights needed.
set -e
here="$(cd "$(dirname "$0")" && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
dest="$data/pejvak-messenger"
if pgrep -f "$dest/PejvakMessenger" >/dev/null 2>&1; then
  echo "Pejvak Messenger is running. Quit it first (Ctrl+Q, or Quit in its tray menu), then run this again."
  exit 1
fi
rm -rf "$dest"
mkdir -p "$dest" "$data/applications" "$HOME/.local/bin"
cp -R "$here/app/." "$dest/"
chmod +x "$dest/PejvakMessenger"
for s in 32 48 64 128 256 512; do
  mkdir -p "$data/icons/hicolor/${s}x${s}/apps"
  cp "$here/icons/pejvak-messenger-$s.png" "$data/icons/hicolor/${s}x${s}/apps/pejvak-messenger.png"
done
cat > "$data/applications/pejvak-messenger.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Pejvak Messenger
GenericName=Office chat
Comment=Chat, files and screen sharing on your office network
Exec="$dest/PejvakMessenger"
Icon=pejvak-messenger
Terminal=false
Categories=Network;InstantMessaging;Chat;
Keywords=chat;messenger;lan;office;pejvak;
StartupWMClass=pejvak-messenger
StartupNotify=true
EOF
ln -sf "$dest/PejvakMessenger" "$HOME/.local/bin/pejvak-messenger"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$data/icons/hicolor" >/dev/null 2>&1 || true
echo "Installed. Open Pejvak Messenger from your apps menu (or run: pejvak-messenger)."
""";

var uninstall = """
#!/bin/sh
# Removes Pejvak Messenger installed by install.sh. Chats and settings in ~/.config/Pejvak Messenger are kept.
data="${XDG_DATA_HOME:-$HOME/.local/share}"
rm -rf "$data/pejvak-messenger"
rm -f "$data/applications/pejvak-messenger.desktop" "$HOME/.local/bin/pejvak-messenger"
rm -f "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/pejvak-messenger.desktop"
for s in 32 48 64 128 256 512; do rm -f "$data/icons/hicolor/${s}x${s}/apps/pejvak-messenger.png"; done
echo "Pejvak Messenger was removed. Your chats are still in ~/.config/Pejvak Messenger (delete that folder to remove them too)."
""";

var readme = """
Pejvak Messenger for Linux
==========================

Ubuntu, Debian, Linux Mint, Pop!_OS, Zorin…: the .deb file is easiest. Double-click it, or run
    sudo apt install ./pejvak-messenger_VERSION_ARCH.deb

Any other distro (Fedora, openSUSE, Arch…) or without admin rights: unpack this folder and run
    ./install.sh
(./uninstall.sh removes it again.)

Then open Pejvak Messenger from the apps menu. It starts automatically at login (turn that off in Settings).

If colleagues can't see you, the firewall is probably blocking it:
    Ubuntu (ufw):   sudo ufw allow 47800/udp && sudo ufw allow 47801:47840/tcp
    Fedora:         sudo firewall-cmd --permanent --add-port=47800/udp --add-port=47801-47840/tcp && sudo firewall-cmd --reload

Good to know
- On plain GNOME (e.g. Fedora) there's no tray icon unless the "AppIndicator" extension is installed. Closing the window
  keeps it running so messages arrive; open it again from the apps menu, and quit with Ctrl+Q or the menu under your name.
- Sharing your screen works in an Xorg (X11) session. On Wayland you can still watch other people's screens; to share,
  pick "Ubuntu on Xorg" (or similar) at the login screen.
- Chats are kept in ~/.config/Pejvak Messenger, and received files go to ~/Downloads/Pejvak Messenger.
""".Replace("VERSION", version).Replace("ARCH", debArch);

var folder = $"{Id}-{version}-{label}/";
var tgzPath = Path.Combine(outDir, $"{Id}-{version}-{label}.tar.gz");
using (var fs = File.Create(tgzPath))
using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
{
    void Dir(string name) => tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name) { Mode = Exec, ModificationTime = now });
    void Put(string name, byte[] bytes, UnixFileMode mode) =>
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Mode = mode, ModificationTime = now, DataStream = new MemoryStream(bytes) });
    byte[] Text(string s) => Encoding.UTF8.GetBytes(s.Replace("\r\n", "\n"));

    Dir(folder);
    Dir(folder + "app/");
    foreach (var d in appDirs) Dir(folder + "app/" + d + "/");
    foreach (var rel in appFiles) Put(folder + "app/" + rel, File.ReadAllBytes(Path.Combine(publish, rel)), IsExec(rel) ? Exec : Plain);
    Dir(folder + "icons/");
    foreach (var s in iconSizes) Put(folder + $"icons/{Id}-{s}.png", File.ReadAllBytes(Path.Combine(icons, $"{Id}-{s}.png")), Plain);
    Put(folder + "install.sh", Text(install), Exec);
    Put(folder + "uninstall.sh", Text(uninstall), Exec);
    Put(folder + "README.txt", Text(readme), Plain);
}
Console.WriteLine("Wrote " + tgzPath + " (" + (new FileInfo(tgzPath).Length / 1048576.0).ToString("0.0") + " MB)");
return 0;
