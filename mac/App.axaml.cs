using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Hallway
{
    public partial class App : Application
    {
        public static string[] Args = new string[0];
        public static ChatService Svc;
        /// Linux: another launch asked this copy to show its window.
        public static Action ShowRequested;
        MainWindow win;
        IClassicDesktopStyleApplicationLifetime desktop;

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        static string Arg(string name)
        {
            int i = Array.IndexOf(Args, name);
            return i >= 0 && i + 1 < Args.Length ? Args[i + 1] : null;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop != null)
            {
                Dates.HalfSpace = "\u202F";
                Resources["RevealLabel"] = Platform.RevealLabel;
                Resources["SettingsTip"] = "Settings (" + Platform.Cmd + ",)";
                Resources["ChatSearchTip"] = "Search in this chat (" + Platform.Cmd + "F)";
                MacTheme.Apply(false);
                MacTheme.ApplyFont(null, 0);
                var snap = Arg("--snapshot");
                if (snap != null) Snapshot.Run(desktop, snap, Args.Contains("--dark"), Arg("--view") ?? "chat");
                else Start();
            }
            base.OnFrameworkInitializationCompleted();
        }

        void Start()
        {
            var profile = Arg("--profile");
            if (profile != null && !Util.ValidId(profile)) profile = null;
            var store = new Store(Store.DefaultDir(profile));
            MacLog.Init(store.Dir);
            NetCore.Log = MacLog.Write;
            AppDomain.CurrentDomain.UnhandledException += (s, e) => MacLog.Write("Fatal: " + e.ExceptionObject);
            Dispatcher.UIThread.UnhandledException += (s, e) => { MacLog.Write("UI: " + e.Exception); e.Handled = true; };
            if (Platform.IsMac || Platform.IsLinux) Util.IdleProvider = Platform.IdleSeconds;

            Svc = new ChatService(store, a => Dispatcher.UIThread.Post(a));
            Svc.PlatformName = Platform.IsMac ? "Mac" : Platform.IsLinux ? "Linux" : "Windows";
            Svc.Load();
            MacTheme.Apply(Svc.Settings.Dark);
            MacTheme.ApplyFont(Svc.Settings.FontName, Svc.Settings.FontSize);
            if (profile == null) Platform.SetStartAtLogin(Svc.Settings.StartWithWindows ?? true);
            try { Svc.Start(); }
            catch (Exception ex) { MacLog.Write("start: " + ex); }

            win = new MainWindow(Svc);
            ShowRequested = () => Dispatcher.UIThread.Post(() => win.ShowFromTray());
            desktop.ShutdownRequested += (s, e) => { win.PrepareForExit(); Svc.Shutdown(); };
            desktop.Exit += (s, e) => Svc.Shutdown();
            SetupTray();
            SetupAppMenu();
            if (this.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime act)
                act.Activated += (s, e) => { if (e.Kind == ActivationKind.Reopen) win.ShowFromTray(); };

            if (!Args.Contains("--minimized")) win.Show();
            if (store.IsNew) Dispatcher.UIThread.Post(() => win.FirstRun(), DispatcherPriority.Background);
        }

        public void Quit()
        {
            win?.PrepareForExit();
            desktop?.Shutdown();
        }

        // ---------------------------------------------------------------- menu-bar (tray) icon

        void SetupTray()
        {
            var menu = new NativeMenu();
            menu.NeedsUpdate += (s, e) => FillTrayMenu(menu);
            FillTrayMenu(menu);
            WindowIcon icon = null;
            try { icon = new WindowIcon(new Bitmap(Res("logo-512.png"))); } catch { }
            var tray = new TrayIcon { Icon = icon, ToolTipText = Brand.Name, Menu = menu, IsVisible = true };
            tray.Clicked += (s, e) => win.ShowFromTray();
            TrayIcon.SetIcons(this, new TrayIcons { tray });
        }

        /// Who's online right now (click to chat), my status, open and quit.
        void FillTrayMenu(NativeMenu menu)
        {
            menu.Items.Clear();
            var people = Svc.OnlinePeers.ToList();
            menu.Items.Add(new NativeMenuItem(people.Count == 0 ? "No one else is online" : "Online now · " + people.Count) { IsEnabled = false });
            foreach (var p in people.Take(25))
            {
                var peer = p;
                var dot = p.Status == "busy" ? "🔴 " : p.Status == "away" ? "🟠 " : "🟢 ";
                menu.Items.Add(Item(dot + p.Name, () => { win.ShowFromTray(); win.Open(Svc.ConversationWith(peer)); }));
            }
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Open " + Brand.Name, () => win.ShowFromTray()));
            var status = new NativeMenuItem("My status") { Menu = new NativeMenu() };
            foreach (var st in new[] { "available", "away", "busy" })
            {
                var copy = st;
                var item = Item(Util.StatusLabel(st), () => Svc.SetStatus(copy));
                item.ToggleType = NativeMenuItemToggleType.Radio;
                item.IsChecked = Svc.Settings.Status == st;
                status.Menu.Items.Add(item);
            }
            menu.Items.Add(status);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Quit " + Brand.Name, Quit));
        }

        static NativeMenuItem Item(string header, Action click)
        {
            var item = new NativeMenuItem(header);
            item.Click += (s, e) => click();
            return item;
        }

        /// The "Pejvak Messenger" menu next to the Apple menu: Settings… (⌘,).
        void SetupAppMenu()
        {
            var appMenu = new NativeMenu();
            var settings = Item("Settings…", () => { win.ShowFromTray(); win.OpenSettings(); });
            settings.Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta);
            appMenu.Items.Add(settings);
            NativeMenu.SetMenu(this, appMenu);
        }

        public static Stream Res(string name)
        {
            var s = typeof(App).Assembly.GetManifestResourceStream(name);
            if (s == null) throw new FileNotFoundException("Missing resource " + name);
            return s;
        }
    }

    /// Pejvak palette (same as the Windows app), light and dark, plus the chosen font.
    static class MacTheme
    {
        public static bool Dark { get; private set; }

        static readonly string[] Keys =
            { "Bg", "Sidebar", "Card", "Line", "Text", "SubText", "Accent", "AccentHover", "AccentSoft", "Hover",
              "BubbleIn", "BubbleOut", "BubbleOutText", "BubbleOutSub", "InputBg", "Scroll", "Danger", "QuoteBg", "Mention" };
        static readonly string[] LightColors =
            { "#F7F7FA", "#FFFFFF", "#FFFFFF", "#E8E9EF", "#1A1A1A", "#5F6677", "#EA6E01", "#D45F00", "#FFF0E2", "#F2F3F6",
              "#FFFFFF", "#FFE3C7", "#1A1A1A", "#8A5A2B", "#FFFFFF", "#CDD0D8", "#D93A3F", "#12000000", "#FFB500" };
        static readonly string[] DarkColors =
            { "#141518", "#1B1C20", "#1B1C20", "#2B2D33", "#ECECEE", "#9DA2AD", "#F58220", "#FF9640", "#3A2716", "#25272C",
              "#222429", "#6B3A12", "#FFF3E8", "#F0C79E", "#1F2125", "#3B3E45", "#F06469", "#1CFFFFFF", "#FFB500" };

        public static void Apply(bool dark)
        {
            Dark = dark;
            var app = Application.Current;
            app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var colors = dark ? DarkColors : LightColors;
            for (int i = 0; i < Keys.Length; i++) app.Resources[Keys[i]] = new SolidColorBrush(Color.Parse(colors[i]));
        }

        static List<string> fonts;

        public static List<string> InstalledFonts()
        {
            if (fonts == null)
            {
                try { fonts = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList(); }
                catch { fonts = new List<string>(); }
            }
            return fonts;
        }

        /// Vazirmatn/Vazir (Pejvak's font) when installed, otherwise the system font.
        public static string DefaultFontName()
        {
            var installed = InstalledFonts();
            foreach (var n in new[] { "Vazir", "Vazirmatn" }) // static Vazir first: variable fonts only render one weight here
                if (installed.Any(f => string.Equals(f, n, StringComparison.OrdinalIgnoreCase))) return n;
            return null;
        }

        public static void ApplyFont(string name, double size)
        {
            var app = Application.Current;
            var n = !string.IsNullOrEmpty(name) && InstalledFonts().Contains(name) ? name : DefaultFontName();
            app.Resources["UiFont"] = n == null ? FontFamily.Default : new FontFamily(n);
            app.Resources["UiFontSize"] = size >= 10 && size <= 24 ? size : 13.5;
        }
    }

    static class MacLog
    {
        static string path;
        static readonly object gate = new object();

        public static void Init(string dir)
        {
            path = Path.Combine(dir, "messenger.log");
            try { var fi = new FileInfo(path); if (fi.Exists && fi.Length > 1000000) fi.Delete(); } catch { }
        }

        public static void Write(string s)
        {
            if (path == null) return;
            lock (gate)
            {
                try { File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); } catch { }
            }
        }
    }
}
