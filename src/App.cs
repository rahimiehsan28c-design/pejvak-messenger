using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Pejvak Messenger")]
[assembly: AssemblyProduct("Pejvak Messenger")]
[assembly: AssemblyCompany("Pejvak")]
[assembly: AssemblyCopyright("Copyright © 2026 Pejvak")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyDescription("Pejvak Messenger, office chat for the local network")]
[assembly: AssemblyVersion("1.12.0.0")]
[assembly: AssemblyFileVersion("1.12.0.0")]

namespace Hallway
{
    public static class Program
    {
        public static string Profile { get; private set; }

        [STAThread]
        public static int Main(string[] args)
        {
            var snapshot = Arg(args, "--snapshot");
            if (snapshot != null) return Snapshot.Run(snapshot, args.Contains("--dark"), Arg(args, "--view") ?? "chat");

            // Copies in C:\Program Files are updated by running themselves as administrator for a moment.
            var update = Arg(args, "--install-update");
            if (update != null) return MainWindow.InstallElevated(update);
            // Restarted by an update: the old copy has to finish first (only one runs at a time).
            int oldPid;
            if (int.TryParse(Arg(args, "--wait-pid"), NumberStyles.None, CultureInfo.InvariantCulture, out oldPid))
            {
                try { using (var p = System.Diagnostics.Process.GetProcessById(oldPid)) p.WaitForExit(20000); }
                catch { } // already gone
            }

            Profile = Arg(args, "--profile");
            if (Profile != null && !Util.ValidId(Profile)) Profile = null;
            bool minimized = args.Contains("--minimized");
            string tag = Profile ?? "default";

            bool createdNew;
            var mutex = new Mutex(true, @"Local\Hallway-" + tag, out createdNew);
            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Hallway-show-" + tag);
            if (!createdNew)
            {
                showEvent.Set(); // bring the running copy to the front instead
                return 0;
            }

            var store = new Store(Store.DefaultDir(Profile));
            Log.Init(store.Dir);
            NetCore.Log = Log.Write;
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Fatal: " + e.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (s, e) => { Log.Write("Task: " + e.Exception); e.SetObserved(); };
            // The tray icon and its menu are WinForms. An error inside them would otherwise pop up the
            // ".NET Framework: Unhandled exception" box with Details/Continue/Quit; log it instead.
            WF.Application.SetUnhandledExceptionMode(WF.UnhandledExceptionMode.CatchException);
            WF.Application.ThreadException += (s, e) => Log.Write("Tray: " + e.Exception);

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { Log.Write("UI: " + e.Exception); e.Handled = true; };
            App.InitResources(app);

            var svc = new ChatService(store, a => app.Dispatcher.BeginInvoke(a));
#if UPDATE_TEST
            svc.UdpPort = 47970; // a trial copy never talks to the real office
            svc.TcpBasePort = 47971;
#endif
            svc.Load();
            Theme.Apply(svc.Settings.Dark);
            Theme.ApplyFont(svc.Settings.FontName, svc.Settings.FontSize);
            // Start with Windows (on unless switched off in Settings). Re-applied on every launch so the
            // entry follows Hallway.exe if it's moved and comes back if something removes it.
            if (Profile == null)
            {
                try { Startup.Set(null, svc.Settings.StartWithWindows ?? true); } catch (Exception ex) { Log.Write("startup: " + ex.Message); }
            }
            try { svc.Start(); }
            catch (Exception ex)
            {
                Log.Write("start: " + ex);
                MessageBox.Show(Brand.Name + " couldn't start its network connection.\n\n" + ex.Message, Brand.Name,
                                MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            Log.Write("Started on TCP port " + svc.Net.TcpPort + " as " + svc.Settings.Name);

            var win = new MainWindow(svc, false);
            app.SessionEnding += (s, e) => { win.PrepareForExit(); svc.Shutdown(); };
            var waiter = new Thread(() =>
            {
                while (true)
                {
                    showEvent.WaitOne();
                    app.Dispatcher.BeginInvoke(new Action(win.ShowFromTray));
                }
            }) { IsBackground = true };
            waiter.Start();

            if (!minimized) win.W.Show();
            if (store.IsNew) app.Dispatcher.BeginInvoke(new Action(win.FirstRun), DispatcherPriority.ApplicationIdle);
            app.Run();
            svc.Shutdown();
            GC.KeepAlive(mutex);
            return 0;
        }

        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    static class App
    {
        public static void InitResources(Application app)
        {
            QuietAutomation.Install();
            app.Resources["ThumbConv"] = new ThumbConverter();
            app.Resources["EmojiImg"] = new EmojiImageConverter();
            app.Resources["MsgMenu"] = new ContextMenu();
            app.Resources["UiFontSize"] = 13.5;
            try { app.Resources["LogoImage"] = LoadLogo(); } catch { }
            app.Resources.MergedDictionaries.Add((ResourceDictionary)Res.Xaml("Styles.xaml"));
        }

        /// Builds the logo from the embedded logo.svg (rounded rect + paths filled via .cls-N classes).
        static DrawingImage LoadLogo()
        {
            string text;
            using (var s = Res.Open("logo.svg"))
            using (var r = new StreamReader(s)) text = r.ReadToEnd();
            var fills = new Dictionary<string, Brush>();
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(text, @"\.(cls-\d+)\s*\{\s*fill:\s*(#[0-9a-fA-F]{3,6})"))
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(m.Groups[2].Value));
                b.Freeze();
                fills[m.Groups[1].Value] = b;
            }
            var doc = new System.Xml.XmlDocument();
            doc.LoadXml(text);
            var ns = new System.Xml.XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("s", "http://www.w3.org/2000/svg");
            var group = new DrawingGroup();
            foreach (System.Xml.XmlElement el in doc.SelectNodes("//s:rect | //s:path", ns))
            {
                Brush fill;
                if (!fills.TryGetValue(el.GetAttribute("class"), out fill)) fill = Brushes.Black;
                Geometry geo;
                if (el.LocalName == "rect")
                {
                    Func<string, double> num = a => el.HasAttribute(a) ? double.Parse(el.GetAttribute(a), CultureInfo.InvariantCulture) : 0;
                    double rx = num("rx"), ry = el.HasAttribute("ry") ? num("ry") : rx;
                    geo = new RectangleGeometry(new Rect(num("x"), num("y"), num("width"), num("height")), rx, ry);
                }
                else geo = Geometry.Parse("F1 " + el.GetAttribute("d"));
                group.Children.Add(new GeometryDrawing(fill, null, geo));
            }
            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }
    }

    static class Res
    {
        public static Stream Open(string name)
        {
            var s = typeof(Res).Assembly.GetManifestResourceStream("Hallway." + name);
            if (s == null) throw new FileNotFoundException("Missing resource " + name);
            return s;
        }

        public static object Xaml(string name)
        {
            using (var s = Open(name)) return XamlReader.Load(s);
        }

        public static System.Drawing.Icon TrayIcon()
        {
            using (var s = Open("app.ico")) return new System.Drawing.Icon(s, WF.SystemInformation.SmallIconSize);
        }
    }

    /// Turns a file path into a small, cached thumbnail (decoded at the requested width, file not locked).
    /// Photo previews in messages, decoded in the background so opening a chat full of phone photos doesn't
    /// freeze the window. The picture's size is read from its header first, so the layout doesn't jump.
    public static class AsyncThumb
    {
        public static readonly DependencyProperty PathProperty =
            DependencyProperty.RegisterAttached("Path", typeof(string), typeof(AsyncThumb), new PropertyMetadata(null, OnPathChanged));
        public static string GetPath(DependencyObject d) { return (string)d.GetValue(PathProperty); }
        public static void SetPath(DependencyObject d, string v) { d.SetValue(PathProperty, v); }

        const int DecodeWidth = 640;
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();

        static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var img = d as Image;
            if (img == null) return;
            var path = e.NewValue as string;
            img.Source = null;
            img.ClearValue(FrameworkElement.WidthProperty);
            img.ClearValue(FrameworkElement.HeightProperty);
            if (string.IsNullOrEmpty(path) || Util.MediaKind(path) != "photo") return;
            ImageSource done;
            lock (cache) if (cache.TryGetValue(path, out done)) { img.Source = done; return; }
            try
            {
                // Header only: cheap, and gives the final size straight away.
                var frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                double w = frame.PixelWidth, h = frame.PixelHeight;
                if (w > 0 && h > 0)
                {
                    double scale = Math.Min(1, Math.Min(img.MaxWidth / w, img.MaxHeight / h));
                    if (!double.IsInfinity(scale) && !double.IsNaN(scale)) { img.Width = w * scale; img.Height = h * scale; }
                }
            }
            catch { }
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bi.DecodePixelWidth = DecodeWidth;
                    bi.UriSource = new Uri(path);
                    bi.EndInit();
                    bi.Freeze();
                    return (ImageSource)bi;
                }
                catch { return null; }
            }).ContinueWith(t =>
            {
                var src = t.Result;
                if (src == null) return;
                lock (cache) { if (cache.Count > 300) cache.Clear(); cache[path] = src; }
                img.Dispatcher.BeginInvoke(new Action(() => { if (GetPath(img) == path) img.Source = src; }));
            });
        }
    }

    sealed class ThumbConverter : IValueConverter
    {
        readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var path = value as string;
            if (string.IsNullOrEmpty(path) || Util.MediaKind(path) != "photo") return null;
            int width = 320;
            if (parameter is string) int.TryParse((string)parameter, out width);
            var key = path + "|" + width;
            ImageSource img;
            if (cache.TryGetValue(key, out img)) return img;
            try
            {
                if (!File.Exists(path)) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = width;
                bi.UriSource = new Uri(path);
                bi.EndInit();
                bi.Freeze();
                img = bi;
            }
            catch { img = null; }
            if (cache.Count > 400) cache.Clear();
            cache[key] = img;
            return img;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
    }

    /// Turns any picture into a small square profile photo.
    static class AvatarImage
    {
        const int Size = 160;

        /// Loads the picture, fixes phone-camera rotation, crops the centre square and returns a JPEG.
        public static byte[] FromFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            using (var ms = new MemoryStream(bytes))
            using (var src = System.Drawing.Image.FromStream(ms))
            {
                const int orientation = 0x0112;
                if (src.PropertyIdList.Contains(orientation))
                {
                    switch (src.GetPropertyItem(orientation).Value[0])
                    {
                        case 3: src.RotateFlip(System.Drawing.RotateFlipType.Rotate180FlipNone); break;
                        case 6: src.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipNone); break;
                        case 8: src.RotateFlip(System.Drawing.RotateFlipType.Rotate270FlipNone); break;
                    }
                }
                int side = Math.Min(src.Width, src.Height);
                var crop = new System.Drawing.Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side);
                using (var dst = new System.Drawing.Bitmap(Size, Size))
                {
                    using (var g = System.Drawing.Graphics.FromImage(dst))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                        g.Clear(System.Drawing.Color.White);
                        g.DrawImage(src, new System.Drawing.Rectangle(0, 0, Size, Size), crop, System.Drawing.GraphicsUnit.Pixel);
                    }
                    var jpeg = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
                        .First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                    var ps = new System.Drawing.Imaging.EncoderParameters(1);
                    ps.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
                    using (var outMs = new MemoryStream())
                    {
                        dst.Save(outMs, jpeg, ps);
                        return outMs.ToArray();
                    }
                }
            }
        }

        public static ImageSource ToImage(byte[] data)
        {
            if (data == null) return null;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(data);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }
    }

    /// Pejvak palette: logo orange #F58220, deep orange #EA6E01, amber #FFB500, on clean whites/greys.
    static class Theme
    {
        public static bool Dark { get; private set; }

        static readonly string[] Keys =
            { "Bg", "Sidebar", "Card", "Line", "Text", "SubText", "Accent", "AccentSoft", "Hover",
              "BubbleIn", "BubbleOut", "BubbleOutText", "BubbleOutSub", "InputBg", "Scroll", "Danger", "QuoteBg", "Mention" };
        static readonly string[] LightColors =
            { "#F7F7FA", "#FFFFFF", "#FFFFFF", "#E8E9EF", "#1A1A1A", "#5F6677", "#EA6E01", "#FFF0E2", "#F2F3F6",
              "#FFFFFF", "#FFE3C7", "#1A1A1A", "#8A5A2B", "#FFFFFF", "#CDD0D8", "#D93A3F", "#12000000", "#FFB500" };
        static readonly string[] DarkColors =
            { "#141518", "#1B1C20", "#1B1C20", "#2B2D33", "#ECECEE", "#9DA2AD", "#F58220", "#3A2716", "#25272C",
              "#222429", "#6B3A12", "#FFF3E8", "#F0C79E", "#1F2125", "#3B3E45", "#F06469", "#1CFFFFFF", "#FFB500" };

        public static void Apply(bool dark)
        {
            Dark = dark;
            var res = Application.Current.Resources;
            var colors = dark ? DarkColors : LightColors;
            for (int i = 0; i < Keys.Length; i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
                b.Freeze();
                res[Keys[i]] = b;
            }
            foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
        }

        static HashSet<string> installed;

        public static HashSet<string> InstalledFonts()
        {
            if (installed == null)
            {
                installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try { foreach (var f in Fonts.SystemFontFamilies) installed.Add(f.Source); } catch { }
            }
            return installed;
        }

        /// Vazirmatn/Vazir (Pejvak's font) when installed, otherwise Windows' own UI font.
        public static string DefaultFontName()
        {
            var fonts = InstalledFonts();
            foreach (var n in new[] { "Vazirmatn", "Vazir", "Segoe UI Variable Text", "Segoe UI" })
                if (fonts.Contains(n)) return n;
            return "Segoe UI";
        }

        public static void ApplyFont(string name, double size)
        {
            var res = Application.Current.Resources;
            var n = string.IsNullOrEmpty(name) || !InstalledFonts().Contains(name) ? DefaultFontName() : name;
            res["UiFont"] = new FontFamily(n + ", Segoe UI");
            res["UiFontSize"] = size >= 10 && size <= 24 ? size : 13.5;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void ApplyTitleBar(Window w, bool forceDark = false)
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                int v = Dark || forceDark ? 1 : 0;
                DwmSetWindowAttribute(h, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref v, 4);
            }
            catch { }
        }
    }

    sealed class Tray : IDisposable
    {
        readonly WF.NotifyIcon icon;
        readonly WF.ContextMenuStrip menu;
        readonly List<WF.ToolStripItem> peopleItems = new List<WF.ToolStripItem>();
        readonly Dictionary<string, WF.ToolStripMenuItem> statusItems = new Dictionary<string, WF.ToolStripMenuItem>();
        static readonly Dictionary<string, System.Drawing.Bitmap> dots = new Dictionary<string, System.Drawing.Bitmap>();
        object balloonTag;

        public Func<List<Peer>> PeopleProvider;
        public Func<string> StatusProvider;
        public event Action OpenRequested;
        public event Action QuitRequested;
        public event Action<string> StatusRequested;
        public event Action<Peer> PersonRequested;
        public event Action<object> BalloonClicked;

        public Tray(System.Drawing.Icon ico)
        {
            icon = new WF.NotifyIcon { Icon = ico, Text = Brand.Name, Visible = true };
            menu = new WF.ContextMenuStrip();
            menu.ShowItemToolTips = true;
            menu.Font = new System.Drawing.Font(Theme.InstalledFonts().Contains("Vazirmatn") ? "Vazirmatn" : "Segoe UI", 9.5f);
            menu.Padding = new WF.Padding(4, 6, 4, 6);
            menu.Renderer = new TrayRenderer(false);
            menu.Items.Add("Open " + Brand.Name, null, (s, e) => Fire(OpenRequested));
            var status = new WF.ToolStripMenuItem("My status");
            foreach (var st in new[] { "available", "away", "busy" })
            {
                var copy = st;
                var item = new WF.ToolStripMenuItem(Util.StatusLabel(st), Dot(Util.StatusColor(st)), (s, e) => { var h = StatusRequested; if (h != null) h(copy); });
                statusItems[st] = item;
                status.DropDownItems.Add(item);
            }
            menu.Items.Add(status);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Quit " + Brand.Name, null, (s, e) => Fire(QuitRequested));
            menu.Opening += (s, e) =>
            {
                menu.Renderer = new TrayRenderer(Theme.Dark);
                Rebuild();
            };
            icon.ContextMenuStrip = menu;
            icon.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) Fire(OpenRequested); };
            icon.BalloonTipClicked += (s, e) => { var h = BalloonClicked; if (h != null) h(balloonTag); };
        }

        /// Puts the people who are online right now at the top of the menu; click one to chat.
        void Rebuild()
        {
            foreach (var it in peopleItems) { menu.Items.Remove(it); it.Dispose(); }
            peopleItems.Clear();
            var people = PeopleProvider != null ? PeopleProvider() : new List<Peer>();
            const int max = 25;
            var add = new List<WF.ToolStripItem>();
            add.Add(new WF.ToolStripLabel(people.Count == 0 ? "No one else is online" : "Online now · " + people.Count)
            {
                ForeColor = System.Drawing.Color.FromArgb(95, 102, 119),
                Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold)
            });
            foreach (var p in people.Take(max))
            {
                var peer = p;
                var text = p.Name + (p.Status != "available" ? "   · " + p.StatusLabel : "");
                var item = new WF.ToolStripMenuItem(text, Dot(p.StatusColor), (s, e) => { var h = PersonRequested; if (h != null) h(peer); });
                if (p.Note.Length > 0) item.ToolTipText = p.Note;
                add.Add(item);
            }
            if (people.Count > max) add.Add(new WF.ToolStripMenuItem("+" + (people.Count - max) + " more…", null, (s, e) => Fire(OpenRequested)));
            add.Add(new WF.ToolStripSeparator());
            for (int i = 0; i < add.Count; i++)
            {
                menu.Items.Insert(i, add[i]);
                peopleItems.Add(add[i]);
            }
            var current = StatusProvider != null ? StatusProvider() : "available";
            foreach (var kv in statusItems) kv.Value.Checked = kv.Key == current;
        }

        static System.Drawing.Image Dot(string hex)
        {
            System.Drawing.Bitmap bmp;
            if (dots.TryGetValue(hex, out bmp)) return bmp;
            bmp = new System.Drawing.Bitmap(16, 16);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var b = new System.Drawing.SolidBrush(System.Drawing.ColorTranslator.FromHtml(hex)))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(b, 3, 3, 10, 10);
            }
            dots[hex] = bmp;
            return bmp;
        }

        static void Fire(Action a) { if (a != null) a(); }

        public void Show(string title, string text, object tag)
        {
            balloonTag = tag;
            title = Trim(title, 60);
            text = Trim(text, 220);
            if (text.Length == 0) text = " ";
            icon.ShowBalloonTip(5000, title, text, WF.ToolTipIcon.None);
        }

        public void SetTooltip(string t) { icon.Text = Trim(t, 63); }

        static string Trim(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > max ? s.Substring(0, max - 1) + "…" : s;
        }

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
        }
    }

    /// Draws the tray menu in the app's style: flat card, rounded orange-tinted hover, light or dark.
    sealed class TrayRenderer : WF.ToolStripProfessionalRenderer
    {
        readonly bool dark;

        public TrayRenderer(bool dark) : base(new TrayColors(dark))
        {
            this.dark = dark;
            RoundedEdges = false;
        }

        static System.Drawing.Color C(string hex) { return System.Drawing.ColorTranslator.FromHtml(hex); }

        protected override void OnRenderMenuItemBackground(WF.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new System.Drawing.Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            using (var b = new System.Drawing.SolidBrush(C(dark ? "#3A2716" : "#FFF0E2")))
            {
                const int d = 10;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        protected override void OnRenderItemText(WF.ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is WF.ToolStripLabel) e.TextColor = C(dark ? "#9DA2AD" : "#5F6677");
            else e.TextColor = e.Item.Enabled ? C(dark ? "#ECECEE" : "#1A1A1A") : C("#9DA2AD");
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(WF.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = C(dark ? "#9DA2AD" : "#5F6677");
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using (var pen = new System.Drawing.Pen(C("#EA6E01"), 2f))
                g.DrawLines(pen, new[]
                {
                    new System.Drawing.PointF(r.Left + 3, r.Top + r.Height / 2f),
                    new System.Drawing.PointF(r.Left + r.Width / 2.5f, r.Bottom - 4),
                    new System.Drawing.PointF(r.Right - 3, r.Top + 4)
                });
        }
    }

    sealed class TrayColors : WF.ProfessionalColorTable
    {
        readonly System.Drawing.Color bg, line;

        public TrayColors(bool dark)
        {
            bg = System.Drawing.ColorTranslator.FromHtml(dark ? "#1B1C20" : "#FFFFFF");
            line = System.Drawing.ColorTranslator.FromHtml(dark ? "#2B2D33" : "#E8E9EF");
            UseSystemColors = false;
        }

        public override System.Drawing.Color ToolStripDropDownBackground { get { return bg; } }
        public override System.Drawing.Color ImageMarginGradientBegin { get { return bg; } }
        public override System.Drawing.Color ImageMarginGradientMiddle { get { return bg; } }
        public override System.Drawing.Color ImageMarginGradientEnd { get { return bg; } }
        public override System.Drawing.Color MenuBorder { get { return line; } }
        public override System.Drawing.Color SeparatorDark { get { return line; } }
        public override System.Drawing.Color SeparatorLight { get { return bg; } }
        public override System.Drawing.Color MenuItemBorder { get { return System.Drawing.Color.Transparent; } }
        public override System.Drawing.Color MenuItemSelected { get { return bg; } }
        public override System.Drawing.Color CheckBackground { get { return bg; } }
        public override System.Drawing.Color CheckSelectedBackground { get { return bg; } }
        public override System.Drawing.Color CheckPressedBackground { get { return bg; } }
    }

    static class Sound
    {
        static System.Media.SoundPlayer player;
        static bool loaded;
        static DateTime last;
        static byte[] buzzWav;

        /// A short "bzz-bzz" made on the fly (two pulses of a low, rough tone).
        public static void Buzz()
        {
            try
            {
                if (buzzWav == null) buzzWav = MakeBuzz();
                new System.Media.SoundPlayer(new MemoryStream(buzzWav)).Play();
            }
            catch { }
        }

        static byte[] MakeBuzz()
        {
            const int rate = 22050;
            int n = (int)(rate * 0.5);
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write("RIFF".ToCharArray()); w.Write(36 + n * 2); w.Write("WAVE".ToCharArray());
            w.Write("fmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data".ToCharArray()); w.Write(n * 2);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / rate;
                double env = 0;
                foreach (var start in new[] { 0.0, 0.26 })
                {
                    double local = t - start;
                    if (local >= 0 && local < 0.2) env = Math.Min(1, Math.Min(local, 0.2 - local) / 0.012);
                }
                double f = 140 + 12 * Math.Sin(2 * Math.PI * 30 * t);
                double s = Math.Sin(2 * Math.PI * f * t) + 0.55 * Math.Sin(4 * Math.PI * f * t) + 0.35 * Math.Sin(6 * Math.PI * f * t);
                w.Write((short)(s * env * 0.3 * short.MaxValue / 1.9));
            }
            w.Flush();
            return ms.ToArray();
        }

        public static void Play()
        {
            if ((DateTime.UtcNow - last).TotalSeconds < 1.5) return;
            last = DateTime.UtcNow;
            try
            {
                if (!loaded)
                {
                    loaded = true;
                    var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Notify Messaging.wav");
                    if (File.Exists(p)) { player = new System.Media.SoundPlayer(p); player.Load(); }
                }
                if (player != null) player.Play();
                else System.Media.SystemSounds.Asterisk.Play();
            }
            catch { }
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        public static void Flash(Window w)
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                var f = new FLASHWINFO { hwnd = h, dwFlags = 2 | 12 /* tray, until focused */ };
                f.cbSize = (uint)Marshal.SizeOf(f);
                FlashWindowEx(ref f);
            }
            catch { }
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static string ValueName(string profile) { return string.IsNullOrEmpty(profile) ? Brand.Name : Brand.Name + "-" + profile; }
        static string OldValueName(string profile) { return string.IsNullOrEmpty(profile) ? "Hallway" : "Hallway-" + profile; }

        public static bool IsEnabled(string profile)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(ValueName(profile)) != null;
        }

        public static void Set(string profile, bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                k.DeleteValue(OldValueName(profile), false); // the pre-rebrand "Hallway" entry
                if (on)
                {
                    var exe = Assembly.GetExecutingAssembly().Location;
                    var cmd = "\"" + exe + "\" --minimized" + (string.IsNullOrEmpty(profile) ? "" : " --profile " + profile);
                    k.SetValue(ValueName(profile), cmd);
                }
                else k.DeleteValue(ValueName(profile), false);
            }
        }
    }

    static class Log
    {
        static string path;
        static readonly object gate = new object();

        public static void Init(string dir)
        {
            path = Path.Combine(dir, "messenger.log");
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 1000000) fi.Delete();
            }
            catch { }
        }

        public static void Write(string s)
        {
            if (path == null) return;
            lock (gate)
            {
                try { File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); }
                catch { }
            }
        }
    }

    /// Renders the main window with sample data to a PNG (used to check the design; no networking).
    /// Views: chat, persian, group, channel, saved, search, chatsearch, media, photos.
    static class Snapshot
    {
        /// Lets animations and background loading get somewhere before the picture is taken.
        static void PumpFor(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        static void RenderAfter(Application app, FrameworkElement card, Window owner, string outPath)
        {
            var host = new Window { Content = card, SizeToContent = SizeToContent.WidthAndHeight, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            host.Show();
            PumpFor(1500);
            Render(host, outPath);
        }

        public static int Run(string outPath, bool dark, string viewName)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            App.InitResources(app);
            Theme.Apply(dark);
            Theme.ApplyFont(null, 0);
            var dir = Path.Combine(Path.GetTempPath(), "hallway-snap-" + Util.NewId());
            var svc = new ChatService(new Store(dir), a => app.Dispatcher.BeginInvoke(a));
            svc.Load();
            svc.Settings.Name = "Jordan Lee";

            var today = DateTime.Today;
            var now = DateTime.Now;
            var yesterday = today.AddDays(-1).AddHours(9);
            Func<string, string, string> img = (name, colors) => DemoImage(dir, name, colors);

            var priya = svc.DemoPeer("Priya Raman", "available", "Reviewing contracts", true, "ACCT-PC07", "192.168.1.42");
            var marcus = svc.DemoPeer("Marcus Webb", "busy", "In a meeting until 3", true, "MWEBB-LT", "192.168.1.18");
            marcus.Version = "1.7.0 · Windows";
            var maryam = svc.DemoPeer("مریم احمدی", "available", "حسابداری", true, "FINANCE-03", "192.168.1.27");
            var sofia = svc.DemoPeer("Sofia Alvarez", "away", "", true, "DESIGN-02", "192.168.1.33");
            var tom = svc.DemoPeer("Tom Becker", "available", "", true, "WAREHOUSE-1", "192.168.1.51");
            var reception = svc.DemoPeer("Reception", "available", "Front desk", true, "FRONTDESK", "192.168.1.10");
            svc.DemoPeer("Ana Kowalski", "available", "", false, "AK-LAPTOP", null);
            priya.AvatarPath = DemoAvatar(dir, "priya.jpg", "#B4529A", "#F2A93B");
            sofia.AvatarPath = DemoAvatar(dir, "sofia.jpg", "#2F6FDE", "#7FD1C7");
            maryam.AvatarPath = DemoAvatar(dir, "maryam.jpg", "#0E7490", "#F58220");
            svc.SetAvatar(System.IO.File.ReadAllBytes(DemoAvatar(dir, "me.jpg", "#2C3E50", "#EA6E01")));
            var group = svc.DemoGroup("Office move", priya, sofia, tom);
            var news = svc.DemoChannel("Office news", reception);
            svc.DemoConv(marcus.Id).Unread = 2;

            var p = svc.DemoConv(priya.Id);
            svc.DemoAdd(p, Msg(priya, "Morning! Did the new floor plans come through?", yesterday));
            svc.DemoAdd(p, Mine(svc, "Yes, just got them from the architect. Sending now.", yesterday.AddMinutes(3), "delivered"));
            var plan = File(svc, true, null, "Floor plan rev C.pdf", 4404019, "done", @"C:\Docs\Floor plan rev C.pdf", yesterday.AddMinutes(3), priya.Name);
            svc.DemoAdd(p, plan);
            svc.DemoAdd(p, Msg(priya, "Perfect, thanks. Can we go over the plan at 2? Notes are on https://pejvakshop.ir/plans", now.AddMinutes(-48)));
            svc.DemoAdd(p, Mine(svc, "2 works. Meeting room B?", now.AddMinutes(-47), "delivered"));
            var layout = File(svc, false, priya, "Desk layout.png", 812004, "done", img("Desk layout.png", "#F58220,#FFB500"), now.AddMinutes(-20), priya.Name);
            svc.DemoAdd(p, layout);
            svc.MarkNewFile(layout);
            var zip = File(svc, false, priya, "Site photos.zip", 260046848, "transferring", @"C:\x.zip", now.AddMinutes(-4), priya.Name);
            zip.Progress = 64; zip.SpeedText = "96.4 MB/s";
            svc.DemoAdd(p, zip);
            svc.DemoAdd(p, File(svc, false, priya, "Furniture quote.xlsx", 186368, "offered", null, now.AddMinutes(-1), priya.Name));

            var m = svc.DemoConv(maryam.Id);
            svc.DemoAdd(m, Msg(maryam, "سلام! گزارش فروش این ماه آماده است.", now.AddMinutes(-35)));
            svc.DemoAdd(m, Mine(svc, "ممنون مریم، لطفاً برام بفرستش 🙏", now.AddMinutes(-34), "delivered"));
            svc.DemoAdd(m, File(svc, false, maryam, "گزارش فروش آذر.xlsx", 96256, "done", @"C:\Docs\report.xlsx", now.AddMinutes(-33), maryam.Name));
            svc.DemoAdd(m, Msg(maryam, "فایل رو فرستادم. اگر سوالی بود بپرس.", now.AddMinutes(-33)));
            svc.DemoAdd(m, Mine(svc, "Got it, thanks! I'll check the numbers this afternoon.", now.AddMinutes(-30), "delivered"));

            svc.DemoAdd(group, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "You created Office move with Priya Raman, Sofia Alvarez and Tom Becker", Time = yesterday });
            svc.DemoAdd(group, Msg(sofia, "Movers confirmed for Saturday 8am 🎉", now.AddMinutes(-55)));
            svc.DemoAdd(group, File(svc, false, tom, "Loading bay.png", 640512, "done", img("Loading bay.png", "#2C3E50,#5F6677"), now.AddMinutes(-53), tom.Name));
            svc.DemoAdd(group, Msg(tom, "I'll have the loading bay clear by 7:30.", now.AddMinutes(-52)));
            svc.DemoAdd(group, Mine(svc, "Great. Everyone please label your boxes with your new desk number.", now.AddMinutes(-50), "delivered"));
            svc.DemoAdd(group, Msg(priya, "Where do we get labels?", now.AddMinutes(-12)));
            svc.DemoAdd(group, Msg(sofia, "Stationery cupboard, second shelf. I put a stack there this morning.", now.AddMinutes(-11)));
            var mention = Msg(sofia, "@Jordan Lee can you sign for the delivery at 9? I'm out until 10.", now.AddMinutes(-6));
            mention.MentionsMe = true;
            svc.DemoAdd(group, mention);
            var label = group.Messages.First(x => x.Mine && x.IsText);
            label.AddSeen(priya.Id, priya.Name);
            label.AddSeen(tom.Id, tom.Name);
            group.Pins.Add(new PinInfo { MsgId = label.Id, Text = label.Text, By = "Jordan Lee" });
            group.RaisePins();

            // Marcus: replies, seen, a sent folder, a buzz and a forward
            var mc = svc.DemoConv(marcus.Id);
            var ask = Msg(marcus, "Can you send me the brand assets for the new brochure?", now.AddMinutes(-26));
            svc.DemoAdd(mc, ask);
            var here = Mine(svc, "Here you go, the whole folder:", now.AddMinutes(-25), "delivered");
            here.ReplyId = ask.Id; here.ReplyName = marcus.Name; here.ReplyText = ask.Text;
            here.AddSeen(marcus.Id, marcus.Name);
            svc.DemoAdd(mc, here);
            var folderMsg = File(svc, true, null, "Brand assets.zip", 48234496, "done", @"C:\Docs\Brand assets", now.AddMinutes(-25), marcus.Name);
            folderMsg.IsFolder = true;
            svc.DemoAdd(mc, folderMsg);
            svc.DemoAdd(mc, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "⚡ Marcus Webb buzzed you", Time = now.AddMinutes(-9) });
            var fwd = Msg(marcus, "Reminder: the building is closed on Friday for maintenance. Please take laptops home on Thursday.", now.AddMinutes(-8));
            fwd.Forwarded = "Reception";
            svc.DemoAdd(mc, fwd);
            var thanks = Msg(marcus, "Thanks! Also, did you see this? We should move the shoot to Thursday.", now.AddMinutes(-8));
            thanks.ReplyId = here.Id; thanks.ReplyName = "Jordan Lee"; thanks.ReplyText = here.Text;
            svc.DemoAdd(mc, thanks);
            svc.DemoAdd(mc, new ChatMessage { Id = Util.NewId(), Kind = "deleted", FromId = marcus.Id, FromName = marcus.Name, Time = now.AddMinutes(-7) });
            svc.SetPinned(group, true);
            label.SetReaction("👍", priya.Id, priya.Name, true);
            label.SetReaction("👍", tom.Id, tom.Name, true);
            label.SetReaction("🎉", sofia.Id, sofia.Name, true);
            thanks.Edited = true;
            var notice = Msg(reception, "The office will close at 3pm on Thursday for the holiday. Please log off and take your laptops home.", now.AddMinutes(-3));
            notice.MustRead = true;
            svc.DemoAdd(news, notice);
            var ann = Mine(svc, "Please be in the main room at 10 for the monthly meeting.", now.AddMinutes(-2), "delivered");
            ann.MustRead = true;
            ann.AudienceIds.AddRange(new[] { priya.Id, sofia.Id, tom.Id });
            ann.AudienceNames.AddRange(new[] { priya.Name, sofia.Name, tom.Name });
            ann.AddAck(priya.Id, priya.Name);
            ann.AddAck(tom.Id, tom.Name);
            svc.DemoAdd(group, ann);

            svc.DemoAdd(news, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "You're now following Office news, a channel by Reception", Time = yesterday });
            svc.DemoAdd(news, Msg(reception, "Reminder: the building is closed on Friday for maintenance. Please take laptops home on Thursday.", yesterday.AddHours(2)));
            svc.DemoAdd(news, Msg(reception, "The coffee machine on floor 2 is fixed ☕", now.AddMinutes(-90)));
            svc.DemoAdd(news, Msg(reception, "یادآوری: جلسه ماهانه پنجشنبه ساعت ۱۰ صبح در سالن اصلی برگزار می‌شود.", now.AddMinutes(-15)));
            news.Unread = 1;

            svc.DemoAdd(svc.Everyone, Msg(reception, "Lunch is here! 🍕", now.AddMinutes(-70)));

            var saved = svc.Saved;
            svc.DemoAdd(saved, new ChatMessage { Id = Util.NewId(), Kind = "text", Mine = true, Text = "Wifi password for guests: ask Reception", Time = yesterday.AddHours(1), FromId = svc.MyId });
            svc.DemoAdd(saved, new ChatMessage { Id = Util.NewId(), Kind = "text", Mine = true, FromId = priya.Id, FromName = priya.Name, Origin = "Priya Raman",
                                                 Text = "Perfect, thanks. Can we go over the plan at 2? Notes are on https://pejvakshop.ir/plans", Time = now.AddMinutes(-45) });
            var savedPlan = File(svc, true, null, "Floor plan rev C.pdf", 4404019, "done", @"C:\Docs\Floor plan rev C.pdf", now.AddMinutes(-44), null);
            savedPlan.Origin = "You · Priya Raman";
            svc.DemoAdd(saved, savedPlan);

            if (viewName == "cards")
            {
                foreach (var x in m.Messages.ToList()) m.Messages.Remove(x);
                Func<ChatMessage, string, string, string, string, string, string, ChatMessage> with = (msg, title, desc, project, status, who, pic) =>
                {
                    var url = Util.FindLinks(msg.Text)[0];
                    msg.RawCard = LinkCard.FromDict(new Dictionary<string, object> { { "url", url }, { "jira", project != null }, { "title", title }, { "desc", desc }, { "project", project ?? "" }, { "status", status }, { "who", who } });
                    msg.RawCard.ImagePath = pic;
                    return msg;
                };
                svc.DemoAdd(m, with(Msg(maryam, "https://pejvakshop.ir/blog/new-office", now.AddMinutes(-10)), "Our new office is open", "Three floors, a real kitchen and enough meeting rooms for everyone. Come and see it on Saturday.", null, "", "", img("office.png", "#F58220,#FFB500")));
                svc.DemoAdd(m, with(Msg(maryam, "http://jira.office:8080/browse/SHOP-268?orderby=created", now.AddMinutes(-9)), "اصلاح نمایش قیمت در صفحه محصول", "", "فروشگاه پژواک", "In Progress", "مریم احمدی", null));
                svc.DemoAdd(m, with(Mine(svc, "This one next: http://jira.office:8080/browse/SHOP-271", now.AddMinutes(-8), "delivered"), "Checkout button does nothing when the cart has more than one hundred items", "", "Pejvak Shop", "To Do", "", null));
                svc.DemoAdd(m, with(Msg(maryam, "http://jira.office:8080/browse/SHOP-280", now.AddMinutes(-7)), "", "", "", "", "", null));
            }

            if (viewName.StartsWith("gif"))
            {
                var gifs = Directory.GetFiles(Environment.GetEnvironmentVariable("PEJVAK_DEMO_GIFS"), "*.gif");
                foreach (var g in gifs) svc.Gifs.Add(g, null);
                foreach (var x in m.Messages.ToList()) if (x.IsFile) m.Messages.Remove(x);
                svc.DemoAdd(m, File(svc, false, maryam, "party.gif", new FileInfo(gifs[0]).Length, "done", gifs[0], now.AddMinutes(-9), maryam.Name));
                svc.DemoAdd(m, File(svc, true, null, "ok.gif", new FileInfo(gifs[1]).Length, "waiting", gifs[1], now.AddMinutes(-8), maryam.Name));
                svc.DemoAdd(m, Msg(maryam, "نقشه اینجاست: https://pejvakshop.ir/plans، ممنون 🙏", now.AddMinutes(-7)));
                svc.DemoAdd(m, Mine(svc, "Thanks! See www.pejvakshop.ir/plans?floor=2 (page 3).", now.AddMinutes(-6), "delivered"));
                svc.DemoAdd(m, Msg(maryam, "https://pejvakshop.ir/a/very/long/address/that/goes/on/and/on/and/on/and/needs/more/than/one/line/to/be/shown", now.AddMinutes(-5)));
            }

            ChatMessage liveScreen = null;
            if (viewName == "screen" || viewName == "viewer" || viewName == "picker" || viewName == "sharebar")
            {
                var mine = new ChatMessage { Id = Util.NewId(), Kind = "screen", Mine = true, FromId = svc.MyId, FromName = svc.Settings.Name,
                                             Time = now.AddMinutes(-7), Text = "🖥 You shared your screen", ScreenId = Util.NewId(), ScreenInfo = "Screen 1 · 1920 × 1080" };
                svc.DemoAdd(mc, mine);
                liveScreen = new ChatMessage { Id = Util.NewId(), Kind = "screen", FromId = marcus.Id, FromName = marcus.Name,
                                               Time = now.AddMinutes(-1), Text = "🖥 Sharing their screen", ScreenId = Util.NewId(), ScreenInfo = "Screen 2 · 2560 × 1440" };
                liveScreen.ScreenLive = true;
                svc.DemoAdd(mc, liveScreen);
            }

            Conversation open;
            switch (viewName)
            {
                case "screen":
                case "viewer":
                case "picker":
                case "sharebar": open = mc; mc.Unread = 0; break;
                case "cards":
                case "gif":
                case "gifs":
                case "persian": open = m; break;
                case "group": open = group; break;
                case "features":
                case "select":
                case "reply": open = mc; mc.Unread = 0; break;
                case "channel": open = news; break;
                case "saved": open = saved; break;
                default: open = p; group.Unread = 5; p.Typing = "Priya Raman is typing…"; break;
            }

            // Timing check: how long the window is busy when switching to a long chat and a chat full of big photos.
            Conversation bigChat = null, photoChat = null;
            if (viewName == "perf")
            {
                var longPeer = svc.DemoPeer("Long Chat", "available", "", true, "LONG-PC", "192.168.1.60");
                bigChat = svc.DemoConv(longPeer.Id);
                bigChat.HistoryLoaded = false; // read it from disk like a real chat
                var rnd = new Random(1);
                for (int i = 0; i < 3000; i++)
                {
                    var mine = i % 3 == 0;
                    var text = i % 7 == 0 ? "Sure 👍 see you at " + (i % 12 + 1) + " 😊" : "Message number " + i + ". " + new string('x', rnd.Next(5, 160)).Replace("xxxxx", "word ");
                    var msg = mine ? Mine(svc, text, now.AddMinutes(-3000 + i), "delivered") : Msg(longPeer, text, now.AddMinutes(-3000 + i));
                    msg.ConvId = bigChat.Id;
                    svc.Store.AppendHistory(bigChat.Id, msg.ToDict());
                }
                var photoPeer = svc.DemoPeer("Photo Chat", "available", "", true, "PHOTO-PC", "192.168.1.61");
                photoChat = svc.DemoConv(photoPeer.Id);
                for (int i = 0; i < 8; i++)
                {
                    var path = BigPhoto(dir, "photo" + i + ".jpg", i);
                    svc.DemoAdd(photoChat, File(svc, false, photoPeer, "IMG_" + (4000 + i) + ".jpg", new FileInfo(path).Length, "done", path, now.AddMinutes(-20 + i), photoPeer.Name));
                }
            }

            var mw = new MainWindow(svc, true);
            var w = mw.W;
            if (viewName == "perf")
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -20000; w.Width = 1120; w.Height = 740; w.ShowInTaskbar = false; w.ShowActivated = false;
                w.Show();
                var log = new System.Text.StringBuilder();
                var steps = new[] { p, m, bigChat, photoChat, mc, group, bigChat };
                int step = 0;
                Action next = null;
                next = () =>
                {
                    if (step >= steps.Length) { System.IO.File.WriteAllText(outPath, log.ToString()); app.Shutdown(); return; }
                    var c = steps[step++];
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    mw.Open(c);
                    long opened = sw.ElapsedMilliseconds;
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        log.AppendLine(c.Title + ": Open() " + opened + " ms, ready after " + sw.ElapsedMilliseconds + " ms (" + c.Messages.Count + " messages shown)");
                        next();
                    }), DispatcherPriority.ApplicationIdle);
                };
                app.Dispatcher.BeginInvoke(next, DispatcherPriority.ApplicationIdle);
                app.Run();
                try { Directory.Delete(dir, true); } catch { }
                return 0;
            }
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -20000;
            w.Top = 0;
            w.Width = viewName == "media" || viewName == "photos" ? 1320 : 1120;
            w.Height = 740;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.Show();
            if (viewName != "empty") mw.Open(open);
            if (viewName == "typing" || viewName == "typing-rtl")
                mw.DemoTyping(viewName == "typing" ? "Great work 🎉👏🏽 see you at 2 👩‍💻 ❤️ (room B 🇮🇷)" : "سلام 😊 خسته نباشید 👉 فردا می‌بینمت 🙏");
            if (viewName == "search") mw.DemoSearch("plan");
            if (viewName == "update") mw.DemoUpdate();
            if (viewName == "chatsearch") mw.DemoChatSearch("plan");
            if (viewName == "media") mw.DemoMedia(true, "all");
            if (viewName == "photos") mw.DemoMedia(true, "photo");
            if (viewName == "reply") mw.DemoReply(open.Messages.Last(x => x.IsText && !x.Mine));
            if (viewName == "select") mw.DemoSelect(open.Messages.Where(x => !x.IsSystem).Skip(1).Take(3).ToList());
            var copiedDemo = viewName == "persian" ? open.Messages.LastOrDefault(x => x.Mine && x.IsText) : null;
            if (copiedDemo != null) copiedDemo.Copied = true;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (viewName == "settings") { Dialogs.RenderTo = outPath; Dialogs.ShowSettings(w, svc, null); }
                    else if (viewName == "newchannel") { Dialogs.RenderTo = outPath; Dialogs.NewConversation(w, svc, true); }
                    else if (viewName == "whatsnew") WhatsNew.Demo(outPath);
                    else if (viewName == "push") WhatsNew.Demo(PushDialog.Build(null, svc, null), outPath);
                    else if (viewName == "countdown") WhatsNew.Demo(new PushCountdown("1.11.0", 60, () => true, () => { }, true).W, outPath);
                    else if (viewName == "menu") RenderMenu(MainWindow.DemoMessageMenu(), w, outPath);
                    else if (viewName == "picker") { Dialogs.RenderTo = outPath; ScreenPicker.Pick(w, svc, svc.Screens(), mc); }
                    else if (viewName == "gifs") RenderAfter(app, mw.DemoGifCard(), w, outPath);
                    else if (viewName == "gif" || viewName == "cards") { PumpFor(1500); Render(w, outPath); }
                    else if (viewName == "emoji") RenderElement(mw.DemoEmojiCard(), w, outPath);
                    else if (viewName == "emoji-people") RenderElement(mw.DemoEmojiCard(1), w, outPath);
                    else if (viewName == "viewer") ScreenViewer.Demo(svc, liveScreen, outPath);
                    else if (viewName == "sharebar") ShareBar.Demo(svc, mc, outPath);
                    else Render(w, outPath);
                }
                finally { app.Shutdown(); }
            }), DispatcherPriority.ApplicationIdle);
            app.Run();
            try { Directory.Delete(dir, true); } catch { }
            return 0;
        }

        static ChatMessage Msg(Peer p, string text, DateTime t)
        {
            return new ChatMessage { Id = Util.NewId(), Kind = "text", FromId = p.Id, FromName = p.Name, Text = text, Time = t };
        }

        static ChatMessage Mine(ChatService svc, string text, DateTime t, string state)
        {
            return new ChatMessage { Id = Util.NewId(), Kind = "text", FromId = svc.MyId, FromName = svc.Settings.Name, Text = text, Time = t, Mine = true, State = state };
        }

        static ChatMessage File(ChatService svc, bool mine, Peer from, string name, long size, string state, string path, DateTime t, string peerName)
        {
            return new ChatMessage
            {
                Id = Util.NewId(), Kind = "file", Mine = mine, FromId = mine ? svc.MyId : from.Id, FromName = mine ? svc.Settings.Name : from.Name,
                Time = t, FileName = name, FileSize = size, FileState = state, LocalPath = path, PeerName = peerName
            };
        }

        /// A phone-camera-sized JPEG (4000 × 3000) for timing checks.
        static string BigPhoto(string dir, string name, int seed)
        {
            var path = Path.Combine(dir, name);
            using (var bmp = new System.Drawing.Bitmap(4000, 3000))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Point(0, 0), new System.Drawing.Point(4000, 3000),
                           System.Drawing.Color.FromArgb(40 + seed * 20, 90, 160), System.Drawing.Color.FromArgb(240, 130 + seed * 10, 30)))
                {
                    g.FillRectangle(brush, 0, 0, 4000, 3000);
                    var rnd = new Random(seed);
                    for (int i = 0; i < 4000; i++)
                        using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256))))
                            g.FillEllipse(b, rnd.Next(4000), rnd.Next(3000), rnd.Next(5, 80), rnd.Next(5, 80));
                }
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            return path;
        }

        /// A simple illustrated "portrait" (head and shoulders on a gradient) for screenshots.
        static string DemoAvatar(string dir, string name, string c1, string c2)
        {
            var path = Path.Combine(dir, name);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush((Color)ColorConverter.ConvertFromString(c1), (Color)ColorConverter.ConvertFromString(c2), 60),
                                 null, new Rect(0, 0, 160, 160));
                var fg = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255));
                dc.DrawEllipse(fg, null, new Point(80, 64), 30, 32);
                dc.DrawEllipse(fg, null, new Point(80, 168), 58, 52);
            }
            var rtb = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
            return path;
        }

        static string DemoImage(string dir, string name, string colors)
        {
            var parts = colors.Split(',');
            var path = Path.Combine(dir, name);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var c1 = (Color)ColorConverter.ConvertFromString(parts[0]);
                var c2 = (Color)ColorConverter.ConvertFromString(parts[1]);
                dc.DrawRectangle(new LinearGradientBrush(c1, c2, 35), null, new Rect(0, 0, 640, 420));
                var rnd = new Random(name.Length * 7);
                for (int i = 0; i < 8; i++)
                {
                    double wd = rnd.Next(70, 210);
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), null,
                                            new Rect(rnd.Next(0, 520), rnd.Next(0, 330), wd, wd * 0.62), 14, 14);
                }
            }
            var rtb = new RenderTargetBitmap(640, 420, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
            return path;
        }

        /// Lays out a menu on its own (without opening it on screen) and saves it on the window's background.
        static void RenderMenu(ContextMenu menu, Window w, string path)
        {
            menu.ApplyTemplate();
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            const double scale = 1.5;
            double width = menu.ActualWidth + 40, height = menu.ActualHeight + 40;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(menu) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                                 null, new Rect(20, 20, menu.ActualWidth, menu.ActualHeight));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        }

        static void RenderElement(FrameworkElement el, Window w, string path)
        {
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            el.Arrange(new Rect(el.DesiredSize));
            el.UpdateLayout();
            const double scale = 1.5;
            double width = el.ActualWidth + 40, height = el.ActualHeight + 40;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                                 null, new Rect(20, 20, el.ActualWidth, el.ActualHeight));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        }

        internal static void Render(Window w, string path)
        {
            var root = (FrameworkElement)w.Content;
            root.UpdateLayout();
            const double scale = 1.5;
            double width = root.ActualWidth, height = root.ActualHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        }
    }
}
