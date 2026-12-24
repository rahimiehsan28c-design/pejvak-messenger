// Wraps a "dotnet publish" output folder into "Pejvak Messenger.app" and writes it as a .tar.gz
// with macOS file permissions (a zip made on Windows loses the executable bit).
// Usage: dotnet run tools/Pack.cs -- <publish folder> <output .tar.gz> <version> <icns file> <arch label>
using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

if (args.Length < 5)
{
    Console.Error.WriteLine("usage: Pack <publish dir> <out.tar.gz> <version> <AppIcon.icns> <arch label>");
    return 1;
}
string publish = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]), version = args[2], icns = args[3], arch = args[4];
const string App = "Pejvak Messenger.app/";
const UnixFileMode Exec = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                          UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
const UnixFileMode Plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

var plist = $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Pejvak Messenger</string>
  <key>CFBundleDisplayName</key><string>Pejvak Messenger</string>
  <key>CFBundleIdentifier</key><string>ir.pejvak.messenger</string>
  <key>CFBundleVersion</key><string>{version}</string>
  <key>CFBundleShortVersionString</key><string>{version}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>PejvakMessenger</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.business</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
  <key>NSLocalNetworkUsageDescription</key><string>Pejvak Messenger finds your colleagues and sends messages and files over the office network.</string>
</dict>
</plist>
""";

var installer = """
#!/bin/bash
# Installs Pejvak Messenger into Applications and signs it on this Mac, so macOS can ask for
# (and remember) the Local Network permission. Without that, everyone shows as offline.
cd "$(dirname "$0")" || exit 1
APP="Pejvak Messenger.app"
DEST="/Applications/$APP"
if [ ! -d "$APP" ]; then echo "Can't find \"$APP\" next to this script."; read -r -p "Press Return to close."; exit 1; fi
if pgrep -x PejvakMessenger >/dev/null; then
  echo "Closing the running Pejvak Messenger..."
  osascript -e 'quit app "Pejvak Messenger"' >/dev/null 2>&1; sleep 2; pkill -x PejvakMessenger 2>/dev/null; sleep 1
fi
echo "Installing to $DEST ..."
if ! { rm -rf "$DEST" && cp -R "$APP" /Applications/; } 2>/dev/null; then
  echo "Needs your Mac password to write to Applications:"
  sudo rm -rf "$DEST" && sudo cp -R "$APP" /Applications/ || { read -r -p "Install failed. Press Return to close."; exit 1; }
  sudo chown -R "$(id -un)" "$DEST"
fi
xattr -dr com.apple.quarantine "$DEST" 2>/dev/null
codesign --force --deep --sign - "$DEST" 2>/dev/null || echo "(Couldn't sign the app; it may not be allowed on the local network.)"
open "$DEST"
echo
echo "Done. When macOS asks to find devices on your local network, click Allow."
echo "You can close this window."
""";

var howTo = """
Pejvak Messenger for Mac
========================

Easiest: right-click (Control-click) "Install Pejvak Messenger.command" and choose Open (then Open again).
It copies the app into Applications, prepares it for macOS and opens it. Then click Allow when macOS
asks about finding devices on your local network.

Or by hand:
1. Drag "Pejvak Messenger" into Applications.
2. Open it from Applications. The first time, macOS may say it can't check the app for malicious software,
   because it isn't from the App Store:
     - macOS 15 or newer: open System Settings > Privacy & Security, scroll down and click "Open Anyway".
     - macOS 14 or older: right-click (or Control-click) the app, choose Open, then Open again.
3. Click Allow when macOS asks about finding devices on your local network, and about incoming connections.
   Without these, colleagues show as offline and can't see you.
   If everyone shows as offline: System Settings > Privacy & Security > Local Network, switch Pejvak Messenger on,
   then quit and reopen it. If it isn't listed there, run this once in Terminal, then open the app again:
       codesign --force --deep --sign - "/Applications/Pejvak Messenger.app"
4. To share your screen, allow Screen Recording when asked
   (System Settings > Privacy & Security > Screen & System Audio Recording), then quit and reopen the app.

It works with the Windows version of Pejvak Messenger on the same network.
Chats are kept in ~/Library/Application Support/Pejvak Messenger, and received files go to Downloads/Pejvak Messenger.
""";

Directory.CreateDirectory(Path.GetDirectoryName(output));
var now = DateTimeOffset.Now;
using (var fs = File.Create(output))
using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
{
    void Dir(string name) => tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name) { Mode = Exec, ModificationTime = now });
    void Bytes(string name, byte[] data, UnixFileMode mode) =>
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Mode = mode, ModificationTime = now, DataStream = new MemoryStream(data) });

    Dir(App);
    Dir(App + "Contents/");
    Dir(App + "Contents/MacOS/");
    Dir(App + "Contents/Resources/");
    Bytes(App + "Contents/Info.plist", Encoding.UTF8.GetBytes(plist.Replace("\r\n", "\n")), Plain);
    Bytes(App + "Contents/PkgInfo", Encoding.ASCII.GetBytes("APPL????"), Plain);
    Bytes(App + "Contents/Resources/AppIcon.icns", File.ReadAllBytes(icns), Plain);

    int files = 0;
    foreach (var d in Directory.GetDirectories(publish, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        Dir(App + "Contents/MacOS/" + Path.GetRelativePath(publish, d).Replace('\\', '/') + "/");
    foreach (var f in Directory.GetFiles(publish, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
    {
        var rel = Path.GetRelativePath(publish, f).Replace('\\', '/');
        if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
        bool exec = rel == "PejvakMessenger" || rel.EndsWith(".dylib", StringComparison.Ordinal) || rel == "createdump";
        Bytes(App + "Contents/MacOS/" + rel, File.ReadAllBytes(f), exec ? Exec : Plain);
        files++;
    }
    Bytes("How to install (" + arch + ").txt", Encoding.UTF8.GetBytes(howTo.Replace("\r\n", "\n")), Plain);
    Bytes("Install Pejvak Messenger.command", Encoding.UTF8.GetBytes(installer.Replace("\r\n", "\n")), Exec);
    Console.WriteLine($"  {files} files");
}
Console.WriteLine("Wrote " + output + " (" + (new FileInfo(output).Length / 1048576.0).ToString("0.0") + " MB)");
return 0;
