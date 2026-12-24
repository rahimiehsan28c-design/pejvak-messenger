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

        void WatchScreen(ChatMessage m)
        {
            if (m == null || string.IsNullOrEmpty(m.ScreenId)) return;
            if (viewers.TryGetValue(m.ScreenId, out var v)) { v.Activate(); return; }
            v = new ScreenViewer(svc, m);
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
        readonly Button fitButton;
        CancellationTokenSource cts;
        int pending;
        bool fit = true, ended;
        WindowState before;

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
                Background = new SolidColorBrush(Color.Parse("#E6202124")), CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 14),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = overlayText
            };
            fitButton = ToolButton("Actual size", () => SetFit(!fit));
            var tools = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 12, 0), Children = { fitButton, ToolButton("Full screen", ToggleFull) }
            };
            Content = new Grid { Children = { scroller, overlay, tools } };
            ShowStatus("Connecting to " + m.FromName + "'s screen…");

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && WindowState == WindowState.FullScreen) { ToggleFull(); e.Handled = true; }
                else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Meta) && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { ToggleFull(); e.Handled = true; }
            };
            image.DoubleTapped += (s, e) => ToggleFull();
            Closed += (s, e) => cts?.Cancel();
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
            cts = svc.WatchScreen(msg, OnFrame, OnEnd);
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
            overlay.IsVisible = false;
        }

        void OnEnd(string reason)
        {
            ended = true;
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
            if (WindowState == WindowState.FullScreen) WindowState = before == WindowState.FullScreen ? WindowState.Normal : before;
            else { before = WindowState; WindowState = WindowState.FullScreen; }
        }
    }
}
