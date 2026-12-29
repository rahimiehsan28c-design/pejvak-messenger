using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace Hallway
{
    // ================================================================ capture

    /// macOS capture via the built-in screencapture tool (needs Screen Recording permission the first time),
    /// scaled and re-encoded with SkiaSharp. About 2–5 frames a second, which is plenty for showing a screen.
    sealed class MacScreenCapture : IScreenCapture
    {
        readonly Func<IReadOnlyList<Screen>> screens;
        readonly string tempDir = Path.Combine(Path.GetTempPath(), "PejvakMessenger-screen");

        public MacScreenCapture(Func<IReadOnlyList<Screen>> screens) { this.screens = screens; }

        public List<ScreenInfo> Screens()
        {
            var all = screens();
            var list = new List<ScreenInfo>();
            // screencapture numbers displays from the main one (1), the same order macOS lists them in.
            var ordered = all.OrderByDescending(s => s.IsPrimary).ToList();
            for (int i = 0; i < ordered.Count; i++)
                list.Add(new ScreenInfo
                {
                    Index = i, Name = ordered.Count == 1 ? "Screen" : "Screen " + (i + 1),
                    Width = ordered[i].Bounds.Width, Height = ordered[i].Bounds.Height, Primary = ordered[i].IsPrimary
                });
            return list;
        }

        public byte[] Capture(int index, int maxWidth, int quality, bool cursor)
        {
            Directory.CreateDirectory(tempDir);
            var file = Path.Combine(tempDir, "frame-" + Thread.CurrentThread.ManagedThreadId + ".jpg");
            try
            {
                var psi = new ProcessStartInfo("screencapture") { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-x");
                if (cursor) psi.ArgumentList.Add("-C");
                psi.ArgumentList.Add("-D");
                psi.ArgumentList.Add((index + 1).ToString());
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add("jpg");
                psi.ArgumentList.Add(file);
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(6000)) { try { p.Kill(); } catch { } return null; }
                    if (p.ExitCode != 0 || !File.Exists(file)) return null;
                }
                return Encode(File.ReadAllBytes(file), maxWidth, quality);
            }
            finally { try { File.Delete(file); } catch { } }
        }

        /// Scales down to maxWidth (0 = keep) and re-encodes as JPEG.
        public static byte[] Encode(byte[] image, int maxWidth, int quality)
        {
            using (var src = SKBitmap.Decode(image))
                return src == null ? null : Encode(src, maxWidth, quality);
        }

        public static byte[] Encode(SKBitmap src, int maxWidth, int quality)
        {
            SKBitmap scaled = null;
            try
            {
                var bmp = src;
                if (maxWidth > 0 && src.Width > maxWidth)
                {
                    int h = (int)Math.Round(src.Height * (double)maxWidth / src.Width);
                    scaled = src.Resize(new SKImageInfo(maxWidth, h), SKFilterQuality.Medium);
                    if (scaled != null) bmp = scaled;
                }
                using (var img = SKImage.FromBitmap(bmp))
                using (var data = img.Encode(SKEncodedImageFormat.Jpeg, quality))
                    return data.ToArray();
            }
            finally { scaled?.Dispose(); }
        }
    }

    // ================================================================ main window: screen sharing

    public partial class MainWindow
    {
        ShareBar shareBar;
        readonly Dictionary<string, ScreenViewer> viewers = new Dictionary<string, ScreenViewer>();

        void InitScreenShare()
        {
            if (svc.ScreenCapture == null)
            {
                if (Platform.IsMac) svc.ScreenCapture = new MacScreenCapture(() => Screens.All);
                else if (Platform.IsLinux && X11.Available) svc.ScreenCapture = new X11ScreenCapture(() => Screens.All);
            }
            ScreenButton.Click += (s, e) => ShowScreenMenu();
            svc.ShareChanged += OnShareChanged;
            svc.ScreenAsked += OnScreenAsked;
            svc.RemoteReady += m => { if (!demo) WatchScreen(m, true); };
            RemoteButton.Click += (s, e) => { if (current != null) ControlTheirComputer(current); };
            svc.PeersChanged += UpdateScreenButton;
        }

        void UpdateScreenButton()
        {
            ScreenButton.IsVisible = current != null &&
                (current.Kind == ConvKind.Person || current.Kind == ConvKind.Group || current.Kind == ConvKind.Everyone);
        }

        void ShowScreenMenu()
        {
            if (current == null) return;
            var items = ScreenItems(current);
            if (items.Count > 0) ShowMenu(ScreenButton, false, items.ToArray());
        }

        List<Control> ScreenItems(Conversation c)
        {
            var items = new List<Control>();
            if (svc.ActiveShare != null) items.Add(Item("Stop sharing your screen", "stop", svc.StopShare));
            else if (svc.CanShareScreen(c))
                items.Add(Item("Share my screen " + (c.Kind == ConvKind.Person ? "with " + c.Title : c.Kind == ConvKind.Group ? "with the group" : "with everyone") + "…",
                               "monitor", async () => await StartScreenShare(c)));
            else if (svc.ScreenCapture == null && Platform.IsLinux)
                items.Add(new MenuItem { Header = "Sharing your screen needs an Xorg (X11) session; on Wayland you can still watch others", IsEnabled = false });
            if (c.Kind == ConvKind.Person && c.IsOnline) items.Add(Item("Ask to see " + c.Title + "'s screen", "eye", () => AskScreen(c)));
            return items;
        }

        async Task StartScreenShare(Conversation c)
        {
            if (c.Kind == ConvKind.Person && !c.IsOnline) { ShowToast(c.Title + " is offline"); return; }
            var screens = svc.Screens();
            if (screens.Count == 0) { ShowToast("Couldn't find a screen to share"); return; }
            int index = svc.PreferredScreen(screens);
            if (index < 0) index = await ScreenPicker.Pick(this, svc, screens, c);
            if (index < 0) return;
            if (svc.StartShare(c, index) == null) ShowToast("Couldn't start sharing");
        }

        /// The one-step way: ask once, and when they agree their screen opens here, already under control.
        void ControlTheirComputer(Conversation c)
        {
            if (c.Kind != ConvKind.Person) return;
            if (!c.IsOnline) { ShowToast(c.Title + " is offline"); return; }
            if (!ChatService.CanBeControlled(c.Peer)) { ShowToast(c.Title + "'s computer can't be controlled remotely (only Windows PCs can, for now)"); return; }
            var live = svc.LiveScreenFrom(c.Peer);
            if (live != null) { WatchScreen(live, true); return; } // they're sharing already: only the control question is left
            if (svc.AskForRemote(c)) ShowToast("Asked " + c.Title + " to let you control their computer");
            else ShowToast("You can ask again in " + svc.ScreenAskWait(c) + " s");
        }

        void AskScreen(Conversation c)
        {
            if (svc.AskForScreen(c)) ShowToast("Asked " + c.Title + " to share their screen");
            else if (!c.IsOnline) ShowToast(c.Title + " is offline");
            else ShowToast("You can ask again in " + svc.ScreenAskWait(c) + " s");
        }

        void OnShareChanged()
        {
            var sh = svc.ActiveShare;
            if (sh == null)
            {
                shareBar?.Close();
                shareBar = null;
                return;
            }
            if (demo) return;
            if (shareBar == null || shareBar.ShareId != sh.Id)
            {
                shareBar?.Close();
                shareBar = new ShareBar(svc, sh, Screens.All.OrderByDescending(s => s.IsPrimary).ElementAtOrDefault(sh.Monitor));
                shareBar.Show();
            }
            shareBar.Update(sh);
        }

        async void OnScreenAsked(Peer p)
        {
            UpdateUnreadBadge();
            if (demo) return;
            var c = svc.ConversationWith(p);
            ShowFromTray();
            Platform.BounceDock();
            if (svc.Settings.Sounds) Platform.PlaySound("Glass");
            if (await Dialogs.Confirm(this, "Screen request",
                    p.Name + " would like to see your screen.\n\nShare it now? You choose which screen, and you can stop at any time.", "Share screen", false))
                await StartScreenShare(c);
            else svc.DeclineScreen(p);
        }

        void WatchScreen(ChatMessage m) => WatchScreen(m, false);

        void WatchScreen(ChatMessage m, bool control)
        {
            if (m == null || string.IsNullOrEmpty(m.ScreenId)) return;
            if (viewers.TryGetValue(m.ScreenId, out var v)) { v.Activate(); if (control) v.RequestControl(); return; }
            v = new ScreenViewer(svc, m);
            if (control) v.RequestControl();
            viewers[m.ScreenId] = v;
            v.Closed += (s, e) => viewers.Remove(m.ScreenId);
            v.Start();
        }
    }

    // ================================================================ pick a monitor

    static class ScreenPicker
    {
        public static async Task<int> Pick(Window owner, ChatService svc, List<ScreenInfo> screens, Conversation c)
        {
            var d = new Dlg("Share your screen", "Share", Math.Min(250 * screens.Count + 70, 900));
            d.Body.Children.Add(UI.Text("Which screen do you want to share? " +
                (c.Kind == ConvKind.Person ? c.Title : c.Kind == ConvKind.Group ? "Everyone in " + c.Title : "Everyone on the network") +
                " will be able to watch it until you stop sharing.").Res(TextBlock.ForegroundProperty, "SubText"));
            int chosen = (screens.FirstOrDefault(x => x.Primary) ?? screens[0]).Index;
            var cards = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            var borders = new List<(Border b, int index)>();
            Action paint = () =>
            {
                foreach (var (b, i) in borders)
                {
                    b.Res(Border.BorderBrushProperty, i == chosen ? "Accent" : "Line");
                    b.Res(Border.BackgroundProperty, i == chosen ? "AccentSoft" : "Card");
                }
            };
            foreach (var scr in screens)
            {
                var info = scr;
                Bitmap thumb = null;
                try
                {
                    var data = await Task.Run(() => svc.ScreenCapture.Capture(info.Index, 400, 60, false));
                    if (data != null) thumb = new Bitmap(new MemoryStream(data));
                }
                catch { }
                var frame = new Border { Height = 120, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) }
                    .Res(Border.BackgroundProperty, "Hover");
                if (thumb != null) frame.Child = new Image { Source = thumb, Stretch = Stretch.Uniform };
                var card = new Border
                {
                    Width = 220, Padding = new Thickness(10), Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(2), Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new StackPanel { Children = { frame, UI.Text(scr.Name + (scr.Primary ? " (main)" : ""), bold: true), UI.Hint(scr.Width + " × " + scr.Height) } }
                };
                card.PointerPressed += (s, e) =>
                {
                    chosen = info.Index;
                    paint();
                    if (e.ClickCount == 2) d.Accept();
                };
                borders.Add((card, scr.Index));
                cards.Children.Add(card);
            }
            paint();
            d.Body.Children.Add(cards);
            var always = UI.Check("Always share this screen (change it in Settings)", false);
            d.Body.Children.Add(always);
            if (Platform.IsMac)
                d.Body.Children.Add(UI.Hint("The first time, macOS asks you to allow Screen Recording for " + Brand.Name +
                                            " (System Settings → Privacy & Security). Turn it on, then share again."));
            if (!await d.Show(owner)) return -1;
            if (always.IsChecked == true) { svc.Settings.ScreenMonitor = chosen; svc.SaveSettings(); }
            return chosen;
        }
    }

    // ================================================================ "you're sharing" bar

    /// Floating strip at the top of the shared screen: what's shared, who's watching, and a Stop button.
    /// Kept out of screen captures, so viewers don't see it.
    sealed class ShareBar : Window
    {
        public readonly string ShareId;
        readonly TextBlock title, sub;
        internal bool NoPlace;
        readonly Screen screen;

        public ShareBar(ChatService svc, ScreenShare s, Screen screen)
        {
            ShareId = s.Id;
            this.screen = screen;
            SystemDecorations = SystemDecorations.None;
            Topmost = true;
            ShowActivated = false;
            ShowInTaskbar = false;
            CanResize = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = Brushes.Transparent;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Title = Brand.Name + " screen sharing";

            title = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 13 };
            sub = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#C8CBD2")), FontSize = 12 };
            var stop = new Button
            {
                Content = "Stop sharing", Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#D93A3F")),
                Padding = new Thickness(14, 6), Margin = new Thickness(16, 0, 0, 0), CornerRadius = new CornerRadius(8),
                FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand)
            };
            stop.Click += (sn, e) => svc.StopShare();
            var row = new DockPanel();
            DockPanel.SetDock(stop, Dock.Right);
            row.Children.Add(stop);
            row.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 10, Height = 10, Fill = new SolidColorBrush(Color.Parse("#F04A4A")), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, sub } });
            Content = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F2202124")), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 8, 8, 8), Child = row, Margin = new Thickness(6),
                BoxShadow = BoxShadows.Parse("0 2 14 0 #59000000")
            };
            PointerPressed += (sn, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
            Opened += (sn, e) =>
            {
                HideFromCapture();
                FitToContent();
                if (!NoPlace) Dispatcher.UIThread.Post(Place, DispatcherPriority.Background);
            };
        }

        /// Borderless windows don't always honour SizeToContent, so size it explicitly.
        public void FitToContent()
        {
            if (Content is not Control c) return;
            c.Measure(Size.Infinity);
            SizeToContent = SizeToContent.Manual;
            Width = Math.Ceiling(c.DesiredSize.Width);
            Height = Math.Ceiling(c.DesiredSize.Height);
        }

        void Place()
        {
            var area = screen?.WorkingArea ?? Screens.Primary?.WorkingArea;
            if (area == null) return;
            double scale = screen?.Scaling ?? 1;
            int width = (int)(Bounds.Width * scale);
            Position = new PixelPoint(area.Value.X + (area.Value.Width - width) / 2, area.Value.Y + (int)(6 * scale));
        }

        /// NSWindow.sharingType = none: screen recordings skip this window.
        void HideFromCapture()
        {
            if (!Platform.IsMac) return;
            try
            {
                var h = TryGetPlatformHandle();
                if (h != null && h.Handle != IntPtr.Zero) ObjC.SendLong(h.Handle, ObjC.Sel("setSharingType:"), 0);
            }
            catch { }
        }

        public void Update(ScreenShare s)
        {
            var c = s.Conv;
            title.Text = "Sharing " + s.MonitorName + " with " + (c.Kind == ConvKind.Everyone ? "everyone" : c.Title);
            sub.Text = s.Msg.ScreenStatus;
            if (IsVisible) FitToContent();
        }
    }

    // ================================================================ watching someone's screen

    sealed class ScreenViewer : Window
    {
        readonly ChatService svc;
        readonly ChatMessage msg;
        readonly Image image;
        readonly ScrollViewer scroller;
        readonly Border overlay;
        readonly TextBlock overlayText;
        readonly Button fitButton, controlButton;
        ScreenWatch watch;
        int pending;
        bool fit = true, autoFull, ended;
        WindowState before;
        // while controlling, the buttons only show when the pointer goes to the top
        readonly StackPanel tools;
        readonly Button fullButton;
        readonly EdgeBar bar = new EdgeBar();
        readonly DispatcherTimer barTimer;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Point pointer;
        bool pointerInside, pointerPressed;
        // remote control
        bool controlling, asking;
        readonly HashSet<int> keysDown = new HashSet<int>();
        readonly DispatcherTimer clipTimer, toastTimer;
        string lastClip;
        int lastMoveTick;
        readonly Action<string, bool, string> onAnswer;

        public ScreenViewer(ChatService svc, ChatMessage m)
        {
            this.svc = svc;
            msg = m;
            Title = m.FromName + "'s screen";
            Width = 1180;
            Height = 760;
            Background = new SolidColorBrush(Color.Parse("#101113"));
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;

            image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = image
            };
            overlayText = new TextBlock { Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460 };
            overlay = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#E6202124")), IsHitTestVisible = false, CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 14),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = overlayText
            };
            fitButton = ToolButton("Actual size", () => SetFit(!fit));
            controlButton = ToolButton("Request control", ToggleControl);
            fullButton = ToolButton("Full screen", ToggleFull);
            tools = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 12, 0), Children = { controlButton, fitButton, fullButton }
            };
            Content = new Grid { Children = { scroller, overlay, tools } };
            ShowStatus("Connecting to " + m.FromName + "'s screen…");

            KeyDown += (s, e) =>
            {
                if (controlling) return;
                if (e.Key == Key.Escape && WindowState == WindowState.FullScreen) { ToggleFull(); e.Handled = true; }
                else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Meta) && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { ToggleFull(); e.Handled = true; }
            };
            image.DoubleTapped += (s, e) => { if (!controlling) ToggleFull(); };

            // ---- remote control: while allowed, mouse and keys go to their computer
            image.PointerMoved += (s, e) =>
            {
                if (!controlling || watch == null || Environment.TickCount - lastMoveTick < 25) return;
                lastMoveTick = Environment.TickCount;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "move", 0, 0);
            };
            image.PointerPressed += (s, e) =>
            {
                if (!controlling || watch == null) return;
                e.Pointer.Capture(image);
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "down", ButtonOf(e.GetCurrentPoint(image).Properties.PointerUpdateKind), 0);
                e.Handled = true;
            };
            image.PointerReleased += (s, e) =>
            {
                if (!controlling || watch == null) return;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "up", ButtonOf(e.GetCurrentPoint(image).Properties.PointerUpdateKind), 0);
                e.Pointer.Capture(null);
                e.Handled = true;
            };
            image.PointerWheelChanged += (s, e) =>
            {
                if (!controlling || watch == null) return;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "wheel", 0, (int)Math.Round(e.Delta.Y * 120));
                e.Handled = true;
            };
            AddHandler(KeyDownEvent, (s, e) => { if (controlling) { SendKey(e.Key, true); e.Handled = true; } }, RoutingStrategies.Tunnel);
            AddHandler(KeyUpEvent, (s, e) => { if (controlling) { SendKey(e.Key, false); e.Handled = true; } }, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, (s, e) =>
            {
                pointer = e.GetPosition(this);
                pointerInside = true;
                var b = e.GetCurrentPoint(this).Properties;
                pointerPressed = b.IsLeftButtonPressed || b.IsRightButtonPressed || b.IsMiddleButtonPressed;
            }, RoutingStrategies.Tunnel);
            PointerExited += (s, e) => pointerInside = false;
            barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            barTimer.Tick += (s, e) =>
            {
                // On a Mac in full screen the menu bar comes down from the top edge too: stay below it.
                bool full = WindowState == WindowState.FullScreen;
                double top = full && Platform.IsMac ? 46 : 10;
                tools.Margin = new Thickness(0, top, 0, 0);
                bar.Update(pointer.X - Bounds.Width / 2, pointer.Y, pointerInside, pointerPressed, full ? 3 : 14, top + 60, 230, clock.ElapsedMilliseconds);
                tools.IsVisible = bar.Visible;
            };
            PropertyChanged += (s, e) => { if (e.Property == WindowStateProperty) fullButton.Content = WindowState == WindowState.FullScreen ? "Exit full screen" : "Full screen"; };
            Deactivated += (s, e) => ReleaseKeys();
            clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            clipTimer.Tick += async (s, e) => await PushClipboard();
            toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); if (!ended && image.Source != null) overlay.IsVisible = false; };
            onAnswer = (sid, ok, why) => { if (sid == msg.ScreenId) Dispatcher.UIThread.Post(() => OnAnswer(ok, why)); };
            svc.ControlAnswered += onAnswer;
            Closed += (s, e) =>
            {
                svc.ControlAnswered -= onAnswer;
                if (controlling) { ReleaseKeys(); svc.StopControlling(msg); }
                clipTimer.Stop();
                barTimer.Stop();
                watch?.Cancel();
            };
        }

        Point Relative(PointerEventArgs e)
        {
            var p = e.GetPosition(image);
            double w = image.Bounds.Width, h = image.Bounds.Height;
            if (w <= 0 || h <= 0) return new Point(0.5, 0.5);
            // With Stretch.Uniform the picture may not fill the control: work out where it actually is.
            double iw = image.Source?.Size.Width ?? w, ih = image.Source?.Size.Height ?? h;
            double scale = fit ? Math.Min(w / iw, h / ih) : 1;
            double dw = iw * scale, dh = ih * scale, ox = (w - dw) / 2, oy = (h - dh) / 2;
            return new Point(Math.Max(0, Math.Min(1, (p.X - ox) / dw)), Math.Max(0, Math.Min(1, (p.Y - oy) / dh)));
        }

        static int ButtonOf(PointerUpdateKind k)
        {
            switch (k)
            {
                case PointerUpdateKind.RightButtonPressed: case PointerUpdateKind.RightButtonReleased: return 1;
                case PointerUpdateKind.MiddleButtonPressed: case PointerUpdateKind.MiddleButtonReleased: return 2;
                default: return 0;
            }
        }

        void SendKey(Key key, bool down)
        {
            int vk = VirtualKey(key);
            if (vk <= 0 || watch == null) return;
            if (down) keysDown.Add(vk); else keysDown.Remove(vk);
            watch.Key(vk, down);
        }

        /// Avalonia key → Windows virtual-key code (the computer being controlled is Windows). On a Mac, ⌘ is sent as
        /// Ctrl so ⌘C / ⌘V copy and paste over there as expected.
        static int VirtualKey(Key k)
        {
            if (k >= Key.A && k <= Key.Z) return 0x41 + (k - Key.A);
            if (k >= Key.D0 && k <= Key.D9) return 0x30 + (k - Key.D0);
            if (k >= Key.F1 && k <= Key.F24) return 0x70 + (k - Key.F1);
            if (k >= Key.NumPad0 && k <= Key.NumPad9) return 0x60 + (k - Key.NumPad0);
            switch (k)
            {
                case Key.Back: return 0x08; case Key.Tab: return 0x09; case Key.Enter: return 0x0D; case Key.Escape: return 0x1B;
                case Key.Space: return 0x20; case Key.PageUp: return 0x21; case Key.PageDown: return 0x22; case Key.End: return 0x23;
                case Key.Home: return 0x24; case Key.Left: return 0x25; case Key.Up: return 0x26; case Key.Right: return 0x27;
                case Key.Down: return 0x28; case Key.Insert: return 0x2D; case Key.Delete: return 0x2E; case Key.PrintScreen: return 0x2C;
                case Key.Pause: return 0x13; case Key.CapsLock: return 0x14; case Key.NumLock: return 0x90; case Key.Scroll: return 0x91;
                case Key.LeftShift: return 0xA0; case Key.RightShift: return 0xA1;
                case Key.LeftCtrl: return 0xA2; case Key.RightCtrl: return 0xA3;
                case Key.LeftAlt: return 0xA4; case Key.RightAlt: return 0xA5;
                case Key.LWin: return Platform.IsMac ? 0xA2 : 0x5B; case Key.RWin: return Platform.IsMac ? 0xA3 : 0x5C;
                case Key.Apps: return 0x5D;
                case Key.Multiply: return 0x6A; case Key.Add: return 0x6B; case Key.Subtract: return 0x6D; case Key.Decimal: return 0x6E; case Key.Divide: return 0x6F;
                case Key.OemSemicolon: return 0xBA; case Key.OemPlus: return 0xBB; case Key.OemComma: return 0xBC; case Key.OemMinus: return 0xBD;
                case Key.OemPeriod: return 0xBE; case Key.OemQuestion: return 0xBF; case Key.OemTilde: return 0xC0; case Key.OemOpenBrackets: return 0xDB;
                case Key.OemPipe: return 0xDC; case Key.OemCloseBrackets: return 0xDD; case Key.OemQuotes: return 0xDE; case Key.OemBackslash: return 0xE2;
                default: return 0;
            }
        }

        void ReleaseKeys()
        {
            if (watch != null) foreach (var vk in keysDown) watch.Key(vk, false);
            keysDown.Clear();
        }

        bool controlWanted;

        /// Asks for control as soon as their picture arrives (before that they don't know we're watching).
        public void RequestControl()
        {
            if (image.Source == null) controlWanted = true;
            else if (!controlling && !asking) ToggleControl();
        }

        void ToggleControl()
        {
            if (ended || watch == null) return;
            if (controlling)
            {
                ReleaseKeys();
                svc.StopControlling(msg);
                SetControlling(false);
                Toast("You stopped controlling " + msg.FromName + "'s screen.");
                return;
            }
            if (asking) return;
            if (!svc.AskControl(msg)) { Toast("Couldn't reach " + msg.FromName + "."); return; }
            asking = true;
            controlButton.Content = "Waiting for " + msg.FromName + "…";
            DispatcherTimer.RunOnce(() =>
            {
                if (!asking) return;
                asking = false;
                controlButton.Content = "Request control";
                Toast(msg.FromName + " didn't answer. (Their app may be older than version 1.9.)");
            }, TimeSpan.FromSeconds(60));
        }

        void OnAnswer(bool ok, string why)
        {
            asking = false;
            if (ok)
            {
                SetControlling(true);
                Toast("You're controlling " + msg.FromName + "'s screen. Move the mouse to the top middle for the buttons. Copied text is shared.");
                return;
            }
            bool was = controlling;
            SetControlling(false);
            switch (why)
            {
                case "revoked": Toast(was ? msg.FromName + " took back control." : msg.FromName + " ended remote control."); break;
                case "busy": Toast(msg.FromName + " is Busy and can't be controlled right now."); break;
                case "unsupported": Toast(msg.FromName + "'s computer can't be controlled remotely (only Windows can, for now)."); break;
                default: Toast(msg.FromName + " said no."); break;
            }
        }

        async void SetControlling(bool on)
        {
            controlling = on;
            controlButton.Content = on ? "Stop control" : "Request control";
            controlButton.Background = new SolidColorBrush(Color.Parse(on ? "#EA6E01" : "#CC2A2C31"));
            if (on)
            {
                Activate();
                if (WindowState != WindowState.FullScreen) { ToggleFull(); autoFull = true; }
                tools.HorizontalAlignment = HorizontalAlignment.Center;
                bar.Show(clock.ElapsedMilliseconds, 3000);
                barTimer.Start();
                lastClip = null;
                clipTimer.Start();
                await PushClipboard();
            }
            else
            {
                clipTimer.Stop();
                keysDown.Clear();
                barTimer.Stop();
                tools.IsVisible = true;
                tools.HorizontalAlignment = HorizontalAlignment.Right;
                tools.Margin = new Thickness(0, 10, 12, 0);
                if (autoFull && WindowState == WindowState.FullScreen) ToggleFull();
            }
        }

        async System.Threading.Tasks.Task PushClipboard()
        {
            if (!controlling || watch == null || Clipboard == null) return;
            try
            {
                var text = await Clipboard.GetTextAsync();
                if (string.IsNullOrEmpty(text) || text == lastClip) return;
                lastClip = text;
                watch.Clipboard(text);
            }
            catch { }
        }

        async void OnMessage(Dictionary<string, object> m)
        {
            if (!controlling || Json.Str(m, "t") != "clip") return;
            var text = Json.Str(m, "s");
            if (text == null || Clipboard == null) return;
            lastClip = text;
            try { await Clipboard.SetTextAsync(text); } catch { }
        }

        void Toast(string text)
        {
            if (ended) return;
            ShowStatus(text);
            toastTimer.Stop();
            toastTimer.Start();
        }

        static Button ToolButton(string text, Action click)
        {
            var b = new Button
            {
                Content = text, Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#CC2A2C31")),
                Padding = new Thickness(12, 6), Margin = new Thickness(6, 0, 0, 0), CornerRadius = new CornerRadius(8), FontSize = 12.5,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            b.Click += (s, e) => click();
            return b;
        }

        public void Start()
        {
            Show();
            watch = svc.WatchScreen(msg, OnFrame, OnEnd, OnMessage);
        }

        void ShowStatus(string text)
        {
            overlayText.Text = text;
            overlay.IsVisible = true;
        }

        /// Background thread: decode, then show (dropping frames if the screen can't keep up).
        void OnFrame(byte[] data)
        {
            if (Interlocked.CompareExchange(ref pending, 1, 0) != 0) return;
            Bitmap bmp;
            try { bmp = new Bitmap(new MemoryStream(data)); }
            catch { Interlocked.Exchange(ref pending, 0); return; }
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                if (ended) { bmp.Dispose(); return; }
                ShowFrame(bmp);
            }, DispatcherPriority.Render);
        }

        internal void ShowFrame(Bitmap bmp)
        {
            var old = image.Source as Bitmap;
            image.Source = bmp;
            old?.Dispose();
            if (!toastTimer.IsEnabled) overlay.IsVisible = false;
            if (controlWanted) { controlWanted = false; RequestControl(); }
        }

        void OnEnd(string reason)
        {
            ended = true;
            if (controlling) SetControlling(false);
            controlButton.IsVisible = false;
            image.Opacity = 0.35;
            ShowStatus(reason);
        }

        void SetFit(bool on)
        {
            fit = on;
            image.Stretch = fit ? Stretch.Uniform : Stretch.None;
            var bars = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            scroller.HorizontalScrollBarVisibility = bars;
            scroller.VerticalScrollBarVisibility = bars;
            fitButton.Content = fit ? "Actual size" : "Fit to window";
        }

        void ToggleFull()
        {
            autoFull = false;
            if (WindowState == WindowState.FullScreen) WindowState = before == WindowState.FullScreen ? WindowState.Normal : before;
            else { before = WindowState; WindowState = WindowState.FullScreen; }
        }
    }
}
