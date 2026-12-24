using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Hallway
{
    /// <summary>macOS and Linux integration (with plain fallbacks so the app also runs on Windows for testing).</summary>
    static class Platform
    {
        public static readonly bool IsMac = OperatingSystem.IsMacOS();
        public static readonly bool IsLinux = OperatingSystem.IsLinux();

        /// "Mac" or "computer", for messages like "removed from this Mac".
        public static string Device => IsMac ? "Mac" : "computer";
        /// Shortcut prefix shown in tooltips.
        public static string Cmd => IsMac ? "⌘" : "Ctrl+";

        /// Name of the installed .desktop file and icon on Linux.
        public const string LinuxAppId = "pejvak-messenger";

        // ---------------------------------------------------------------- files & links

        public static void Open(string pathOrUrl)
        {
            if (IsMac) Run("open", pathOrUrl);
            else if (IsLinux) Run("xdg-open", pathOrUrl);
            else try { Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true }); } catch { }
        }

        /// Shows a file or folder selected in Finder / the file manager (Explorer on Windows).
        public static void Reveal(string path)
        {
            if (IsMac) Run("open", "-R", path);
            else if (IsLinux)
            {
                Task.Run(() =>
                {
                    // Most file managers (Nautilus, Dolphin, Nemo, Caja, Thunar) answer this and select the file.
                    var uri = new Uri(path).AbsoluteUri.Replace("'", "%27");
                    int code = RunWait(4000, out _, "gdbus", "call", "--session", "--dest", "org.freedesktop.FileManager1",
                                       "--object-path", "/org/freedesktop/FileManager1", "--method", "org.freedesktop.FileManager1.ShowItems",
                                       "['" + uri + "']", "''");
                    if (code != 0) Run("xdg-open", Directory.Exists(path) ? path : Path.GetDirectoryName(path));
                });
            }
            else try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }

        public static string RevealLabel => IsMac ? "Show in Finder" : "Show in folder";

        /// A colleague's shared folders: Finder (smb://) on a Mac, the file manager on Linux, Explorer (\\IP) on Windows.
        public static void OpenShares(string ip)
        {
            if (IsMac || IsLinux) Open("smb://" + ip + "/");
            else try { Process.Start("explorer.exe", "\\\\" + ip); } catch { }
        }

        /// System Settings → Privacy & Security → Local Network (macOS 15+; older versions open Privacy & Security).
        public static void OpenLocalNetworkSettings()
        {
            if (IsMac) Run("open", "x-apple.systempreferences:com.apple.preference.security?Privacy_LocalNetwork");
        }

        // ---------------------------------------------------------------- notifications & sounds

        /// A desktop notification (Notification Center on Mac, notify-send on Linux; no-op on Windows).
        public static void Notify(string title, string body, bool sound)
        {
            if (IsMac)
            {
                Run("osascript", "-e", "display notification " + Quote(Trim(body, 200)) + " with title " + Quote(Trim(title, 80)) +
                                       (sound ? " sound name \"Glass\"" : ""));
            }
            else if (IsLinux)
            {
                Task.Run(() =>
                {
                    if (!TryStart("notify-send", "-a", Brand.Name, "-i", LinuxAppId, Trim(title, 80), Trim(body, 200)))
                        RunWait(4000, out _, "gdbus", "call", "--session", "--dest", "org.freedesktop.Notifications",
                                "--object-path", "/org/freedesktop/Notifications", "--method", "org.freedesktop.Notifications.Notify",
                                Brand.Name, "0", LinuxAppId, Trim(title, 80), Trim(body, 200), "[]", "{}", "-1");
                });
                if (sound) PlaySound("Glass");
            }
        }

        static string Quote(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string Trim(string s, int max)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > max ? s.Substring(0, max - 1) + "…" : s;
        }

        /// A short alert sound: "Glass" for messages, "Funk" for a buzz (macOS names; mapped on Linux).
        public static void PlaySound(string name)
        {
            if (IsMac) Run("afplay", "/System/Library/Sounds/" + name + ".aiff");
            else if (IsLinux)
            {
                var id = name == "Funk" ? "bell" : "message-new-instant";
                Task.Run(() =>
                {
                    var file = "/usr/share/sounds/freedesktop/stereo/" + (id == "bell" ? "bell" : "message") + ".oga";
                    if (!(File.Exists(file) && TryStart("paplay", file))) TryStart("canberra-gtk-play", "-i", id);
                });
            }
        }

        // ---------------------------------------------------------------- Dock / launcher

        static string lastBadge = "";

        /// Unread count on the Dock icon (Mac) or the launcher/taskbar icon (Ubuntu dock, KDE, Plank…). Null clears it.
        public static void SetDockBadge(string text)
        {
            if ((text ?? "") == lastBadge) return;
            lastBadge = text ?? "";
            if (IsMac)
            {
                try
                {
                    var tile = ObjC.Send(ObjC.NSApp, ObjC.Sel("dockTile"));
                    ObjC.Send(tile, ObjC.Sel("setBadgeLabel:"), string.IsNullOrEmpty(text) ? IntPtr.Zero : ObjC.NSString(text));
                }
                catch { }
            }
            else if (IsLinux)
            {
                int n = 0;
                if (!string.IsNullOrEmpty(text)) int.TryParse(text.TrimEnd('+'), out n);
                LauncherEntry("{'count': <int64 " + n + ">, 'count-visible': <" + (n > 0 ? "true" : "false") + ">}");
            }
        }

        /// Asks for attention: bounces the Dock icon (Mac) or highlights the launcher icon (Linux).
        public static void BounceDock()
        {
            if (IsMac)
            {
                try { ObjC.SendLong(ObjC.NSApp, ObjC.Sel("requestUserAttention:"), 10 /* NSInformationalRequest */); } catch { }
            }
            else if (IsLinux)
            {
                LauncherEntry("{'urgent': <true>}");
                Task.Delay(4000).ContinueWith(_ => LauncherEntry("{'urgent': <false>}"));
            }
        }

        /// Unity LauncherEntry signal, understood by the Ubuntu dock (Dash to Dock), KDE Plasma and others.
        static void LauncherEntry(string props)
        {
            Run("gdbus", "emit", "--session", "--object-path", "/ir/pejvak/messenger",
                "--signal", "com.canonical.Unity.LauncherEntry.Update", "application://" + LinuxAppId + ".desktop", props);
        }

        public static void ActivateApp()
        {
            if (!IsMac) return;
            try { ObjC.SendBool(ObjC.NSApp, ObjC.Sel("activateIgnoringOtherApps:"), true); } catch { }
        }

        // ---------------------------------------------------------------- idle time (auto-away)

        static double idleSample;
        static DateTime idleAt = DateTime.MinValue;

        /// Seconds since the last keyboard/mouse input, sampled every 10 s (asking the system is a little slow).
        public static double IdleSeconds()
        {
            var now = DateTime.UtcNow;
            if ((now - idleAt).TotalSeconds < 10) return idleSample + (now - idleAt).TotalSeconds;
            idleAt = now;
            try { idleSample = IsMac ? MacIdle() : IsLinux ? LinuxIdle() : 0; }
            catch { idleSample = 0; }
            return idleSample;
        }

        static double MacIdle()
        {
            RunWait(2000, out var output, "ioreg", "-c", "IOHIDSystem");
            var m = Regex.Match(output ?? "", "\"HIDIdleTime\"\\s*=\\s*(\\d+)");
            return m.Success ? long.Parse(m.Groups[1].Value) / 1e9 : 0;
        }

        static bool xssMissing;

        static double LinuxIdle()
        {
            // GNOME (X11 and Wayland): Mutter's idle monitor.
            if (RunWait(2000, out var output, "gdbus", "call", "--session", "--dest", "org.gnome.Mutter.IdleMonitor",
                        "--object-path", "/org/gnome/Mutter/IdleMonitor/Core", "--method", "org.gnome.Mutter.IdleMonitor.GetIdletime") == 0)
            {
                var m = Regex.Match(output ?? "", "uint64 (\\d+)");
                if (m.Success) return long.Parse(m.Groups[1].Value) / 1000.0;
            }
            // Other X11 desktops: the XScreenSaver extension.
            if (!xssMissing && X11Session)
            {
                try { return X11.IdleMilliseconds() / 1000.0; }
                catch (DllNotFoundException) { xssMissing = true; }
                catch (EntryPointNotFoundException) { xssMissing = true; }
            }
            return 0;
        }

        /// An X11 (Xorg) desktop session, as opposed to Wayland.
        public static bool X11Session
        {
            get
            {
                if (!IsLinux) return false;
                var type = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
                if (!string.IsNullOrEmpty(type)) return type == "x11";
                return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
                       !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
            }
        }

        // ---------------------------------------------------------------- start at login

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// macOS: a per-user LaunchAgent. Linux: an XDG autostart entry. Both start the app minimised.
        public static void SetStartAtLogin(bool on)
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (IsMac)
                {
                    var path = Path.Combine(Home, "Library", "LaunchAgents", "ir.pejvak.messenger.plist");
                    if (!on || string.IsNullOrEmpty(exe)) { if (File.Exists(path)) File.Delete(path); return; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    // Launch the .app through LaunchServices ("open -a"), not the binary inside it: started directly,
                    // macOS doesn't treat it as the app for permissions such as Local Network.
                    int app = exe.IndexOf(".app/", StringComparison.Ordinal);
                    var args = app > 0
                        ? new[] { "/usr/bin/open", "-g", "-a", exe.Substring(0, app + 4), "--args", "--minimized" }
                        : new[] { exe, "--minimized" };
                    File.WriteAllText(path,
                        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                        "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
                        "<plist version=\"1.0\"><dict>\n" +
                        "  <key>Label</key><string>ir.pejvak.messenger</string>\n" +
                        "  <key>ProgramArguments</key><array>" +
                        string.Concat(Array.ConvertAll(args, a => "<string>" + System.Security.SecurityElement.Escape(a) + "</string>")) + "</array>\n" +
                        "  <key>RunAtLoad</key><true/>\n" +
                        "</dict></plist>\n");
                }
                else if (IsLinux)
                {
                    var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                    if (string.IsNullOrEmpty(config)) config = Path.Combine(Home, ".config");
                    var path = Path.Combine(config, "autostart", LinuxAppId + ".desktop");
                    if (!on || string.IsNullOrEmpty(exe)) { if (File.Exists(path)) File.Delete(path); return; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path,
                        "[Desktop Entry]\nType=Application\nName=" + Brand.Name + "\nComment=Office chat on your local network\n" +
                        "Exec=\"" + exe.Replace("\"", "\\\"") + "\" --minimized\nIcon=" + LinuxAppId + "\nTerminal=false\n" +
                        "X-GNOME-Autostart-enabled=true\n");
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- one copy at a time (Linux)

        static Socket instanceSocket;

        /// Linux has no app bundle to stop a second copy, so the first one listens on a local socket.
        /// Returns false if another copy is already running (it's asked to show its window instead).
        public static bool ClaimSingleInstance(string profile, Action showRequested)
        {
            if (!IsLinux) return true;
            var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Path.GetTempPath();
            var path = Path.Combine(dir, LinuxAppId + "-" + Environment.UserName + (string.IsNullOrEmpty(profile) ? "" : "-" + profile) + ".sock");
            var endpoint = new UnixDomainSocketEndPoint(path);
            try
            {
                using (var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                {
                    s.Connect(endpoint);
                    s.Send(Encoding.ASCII.GetBytes("show"));
                    return false;
                }
            }
            catch (SocketException) { }
            try
            {
                if (File.Exists(path)) File.Delete(path); // left over from a crash
                instanceSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                instanceSocket.Bind(endpoint);
                instanceSocket.Listen(4);
                new Thread(() =>
                {
                    while (true)
                    {
                        try
                        {
                            using (var c = instanceSocket.Accept())
                            {
                                var buf = new byte[16];
                                c.ReceiveTimeout = 2000;
                                if (c.Receive(buf) > 0) showRequested();
                            }
                        }
                        catch (ObjectDisposedException) { return; }
                        catch { }
                    }
                }) { IsBackground = true, Name = "single-instance" }.Start();
            }
            catch { }
            return true;
        }

        // ---------------------------------------------------------------- helpers

        static void Run(string file, params string[] args) => TryStart(file, args);

        static bool TryStart(string file, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                var p = Process.Start(psi);
                if (p == null) return false;
                p.Dispose();
                return true;
            }
            catch { return false; }
        }

        /// Runs a command and waits for it; returns its exit code (-1 if it couldn't run or timed out).
        static int RunWait(int timeoutMs, out string output, string file, params string[] args)
        {
            output = null;
            try
            {
                var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi))
                {
                    var read = p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -1; }
                    output = read.Result;
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    /// Minimal Objective-C runtime calls for the Dock badge and bounce.
    static class ObjC
    {
        const string Lib = "/usr/lib/libobjc.A.dylib";

        [DllImport(Lib)] static extern IntPtr objc_getClass(string name);
        [DllImport(Lib)] static extern IntPtr sel_registerName(string name);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr arg);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern long SendLong(IntPtr receiver, IntPtr selector, long arg);
        [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendBool(IntPtr receiver, IntPtr selector, bool arg);

        public static IntPtr Sel(string name) => sel_registerName(name);
        public static IntPtr NSApp => Send(objc_getClass("NSApplication"), Sel("sharedApplication"));

        public static IntPtr NSString(string s)
        {
            var utf8 = Marshal.StringToCoTaskMemUTF8(s);
            try { return Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), utf8); }
            finally { Marshal.FreeCoTaskMem(utf8); }
        }
    }
}
