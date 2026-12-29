using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Hallway
{
    // ================================================================ main window: screen sharing

    public partial class MainWindow
    {
        Button screenButton;
        ShareBar shareBar;
        readonly Dictionary<string, ScreenViewer> viewers = new Dictionary<string, ScreenViewer>();

        void InitScreenShare()
        {
            svc.ScreenCapture = new WinScreenCapture();
            svc.ScreenInput = new WinScreenInput(W.Dispatcher);
            screenButton = Find<Button>("ScreenButton");
            screenButton.Click += (s, e) => ShowScreenMenu();
            svc.ShareChanged += OnShareChanged;
            svc.ScreenAsked += OnScreenAsked;
            svc.ControlAsked += OnControlAsked;
            svc.RemoteAsked += OnRemoteAsked;
            svc.RemoteReady += m => { if (!demo) WatchScreen(m, true); };
            Find<Button>("RemoteButton").Click += (s, e) => { if (current != null) ControlTheirComputer(current); };
            svc.PeersChanged += UpdateScreenButton;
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

        /// One question for both seeing and controlling this computer; nothing happens without a yes.
        void OnRemoteAsked(Peer p)
        {
            UpdateUnreadBadge();
            if (demo) return;
            var c = svc.ConversationWith(p);
            if (!W.IsVisible) ShowInTaskbar();
            Native.Flash(W);
            if (svc.Settings.Sounds) Sound.Play();
            W.Dispatcher.BeginInvoke(new Action(() =>
            {
                var text = p.Name + " wants to see your screen and control your computer: your mouse, keyboard and copied text.\n\n" +
                           "Allow it? You can take back control or stop sharing at any time with the bar at the top of your screen.";
                var r = W.IsVisible ? MessageBox.Show(W, text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                                    : MessageBox.Show(text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                var share = r == MessageBoxResult.Yes ? StartScreenShare(c) : null;
                if (share != null) svc.AllowRemote(p, share);
                else svc.DeclineScreen(p);
            }), DispatcherPriority.Background);
        }

        /// A viewer asks to use my mouse and keyboard: always my decision, every time.
        void OnControlAsked(Peer p)
        {
            if (demo) return;
            Native.Flash(W);
            if (svc.Settings.Sounds) Sound.Play();
            W.Dispatcher.BeginInvoke(new Action(() =>
            {
                var text = p.Name + " wants to control your screen: your mouse, keyboard and copied text.\n\n" +
                           "Allow it? You can take back control at any time with the button at the top of your screen, or by stopping sharing.";
                var owner = W.IsVisible ? W : null;
                var r = owner != null ? MessageBox.Show(owner, text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                                      : MessageBox.Show(text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                svc.AnswerControl(p, r == MessageBoxResult.Yes);
            }), DispatcherPriority.Background);
        }

        void UpdateScreenButton()
        {
            if (screenButton == null) return;
            bool show = current != null && (current.Kind == ConvKind.Person || current.Kind == ConvKind.Group || current.Kind == ConvKind.Everyone);
            screenButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        void ShowScreenMenu()
        {
            if (current == null) return;
            var menu = new ContextMenu();
            AddScreenItems(menu, current);
            if (menu.Items.Count == 0) return;
            menu.PlacementTarget = screenButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        void AddScreenItems(ItemsControl menu, Conversation c)
        {
            if (svc.ActiveShare != null) AddItem(menu, "Stop sharing your screen", svc.StopShare);
            else if (svc.CanShareScreen(c))
                AddItem(menu, "Share my screen " + (c.Kind == ConvKind.Person ? "with " + c.Title : c.Kind == ConvKind.Group ? "with the group" : "with everyone") + "…",
                        () => StartScreenShare(c));
            if (c.Kind == ConvKind.Person && c.IsOnline) AddItem(menu, "Ask to see " + c.Title + "'s screen", () => AskScreen(c));
        }

        /// The new share, or null when cancelled or not possible.
        ScreenShare StartScreenShare(Conversation c)
        {
            if (c.Kind == ConvKind.Person && !c.IsOnline) { ShowToast(c.Title + " is offline"); return null; }
            var screens = svc.Screens();
            if (screens.Count == 0) { ShowToast("Couldn't find a screen to share"); return null; }
            int index = svc.PreferredScreen(screens);
            if (index < 0) index = ScreenPicker.Pick(W, svc, screens, c);
            if (index < 0) return null;
            var share = svc.StartShare(c, index);
            if (share == null) ShowToast("Couldn't start sharing");
            return share;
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
                if (shareBar != null) { shareBar.Close(); shareBar = null; }
                return;
            }
            if (demo) return;
            if (shareBar == null || shareBar.ShareId != sh.Id)
            {
                if (shareBar != null) shareBar.Close();
                shareBar = new ShareBar(svc, sh);
            }
            shareBar.Update(sh);
        }

        void OnScreenAsked(Peer p)
        {
            UpdateUnreadBadge();
            if (demo) return;
            var c = svc.ConversationWith(p);
            if (!W.IsVisible) ShowInTaskbar();
            Native.Flash(W);
            if (svc.Settings.Sounds) Sound.Play();
            W.Dispatcher.BeginInvoke(new Action(() =>
            {
                var text = p.Name + " would like to see your screen.\n\nShare it now? You choose which screen, and you can stop at any time.";
                var r = W.IsVisible ? MessageBox.Show(W, text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Question)
                                    : MessageBox.Show(text, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) StartScreenShare(c);
                else svc.DeclineScreen(p);
            }), DispatcherPriority.Background);
        }

        void WatchScreen(ChatMessage m) { WatchScreen(m, false); }

        void WatchScreen(ChatMessage m, bool control)
        {
            if (m == null || string.IsNullOrEmpty(m.ScreenId)) return;
            ScreenViewer v;
            if (viewers.TryGetValue(m.ScreenId, out v)) { v.W.Activate(); if (control) v.RequestControl(); return; }
            v = new ScreenViewer(svc, m);
            if (control) v.RequestControl();
            viewers[m.ScreenId] = v;
            v.W.Closed += (s, e) => viewers.Remove(m.ScreenId);
            v.Start();
        }
    }

    // ================================================================ small WPF helpers

    static class Ui
    {
        public static T Res<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement
        {
            e.SetResourceReference(p, key);
            return e;
        }

        public static Button Btn(string text, string style)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(FrameworkElement.StyleProperty, style);
            return b;
        }

        public static Window Dialog(string title, double width, Window owner)
        {
            var w = new Window
            {
                Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, UseLayoutRounding = true
            };
            w.Res(Control.BackgroundProperty, "Bg").Res(Control.ForegroundProperty, "Text")
             .Res(Control.FontFamilyProperty, "UiFont").Res(Control.FontSizeProperty, "UiFontSize");
            if (owner != null && owner.IsVisible) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.SourceInitialized += (s, e) => Theme.ApplyTitleBar(w);
            return w;
        }

        public static BitmapImage Decode(byte[] data)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = new MemoryStream(data);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
    }

    // ================================================================ pick a monitor

    static class ScreenPicker
    {
        /// Shows every screen with a live thumbnail; returns the chosen index, or -1.
        public static int Pick(Window owner, ChatService svc, List<ScreenInfo> screens, Conversation c)
        {
            var w = Ui.Dialog("Share your screen", Math.Min(260 * screens.Count + 80, 900), owner);
            var root = new StackPanel { Margin = new Thickness(26, 20, 26, 22) };
            root.Children.Add(new TextBlock { Text = "Which screen do you want to share?", FontSize = 18, FontWeight = FontWeights.SemiBold });
            root.Children.Add(new TextBlock
            {
                Text = (c.Kind == ConvKind.Person ? c.Title : c.Kind == ConvKind.Group ? "Everyone in " + c.Title : "Everyone on the network") +
                       " will be able to watch it until you stop sharing.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14)
            }.Res(TextBlock.ForegroundProperty, "SubText"));

            int chosen = -1;
            var cards = new WrapPanel();
            var buttons = new List<ToggleButton>();
            foreach (var scr in screens)
            {
                var info = scr;
                BitmapImage thumb = null;
                try { var data = svc.ScreenCapture.Capture(scr.Index, 400, 60, false); if (data != null) thumb = Ui.Decode(data); } catch { }
                var card = new StackPanel { Width = 220 };
                var frame = new Border { Height = 124, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) }
                    .Res(Border.BackgroundProperty, "Hover");
                if (thumb != null) frame.Child = new Image { Source = thumb, Stretch = Stretch.Uniform };
                card.Children.Add(frame);
                card.Children.Add(new TextBlock { Text = scr.Name + (scr.Primary ? " (main)" : ""), FontWeight = FontWeights.SemiBold });
                card.Children.Add(new TextBlock { Text = scr.Width + " × " + scr.Height, FontSize = 12 }.Res(TextBlock.ForegroundProperty, "SubText"));
                var b = new ToggleButton { Content = card, Padding = new Thickness(10), Margin = new Thickness(0, 0, 12, 12), Cursor = Cursors.Hand, BorderThickness = new Thickness(2) };
                b.Template = CardTemplate();
                b.Click += (s, e) =>
                {
                    chosen = info.Index;
                    foreach (var o in buttons) o.IsChecked = o == b;
                };
                b.MouseDoubleClick += (s, e) => { chosen = info.Index; w.DialogResult = true; };
                buttons.Add(b);
                cards.Children.Add(b);
            }
            root.Children.Add(cards);

            var always = new CheckBox { Content = "Always share this screen (change it in Settings)", Margin = new Thickness(0, 4, 0, 0) };
            root.Children.Add(always);
            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var cancel = Ui.Btn("Cancel", "SecondaryButton");
            cancel.IsCancel = true;
            var ok = Ui.Btn("Share", "PrimaryButton");
            ok.IsDefault = true;
            ok.Margin = new Thickness(8, 0, 0, 0);
            ok.Click += (s, e) => { if (chosen >= 0) w.DialogResult = true; };
            foot.Children.Add(cancel);
            foot.Children.Add(ok);
            root.Children.Add(foot);
            w.Content = root;

            var primary = screens.FirstOrDefault(x => x.Primary) ?? screens[0];
            int pi = screens.IndexOf(primary);
            buttons[pi].IsChecked = true;
            chosen = primary.Index;
            if (Dialogs.RenderTo != null)
            {
                var path = Dialogs.RenderTo;
                Dialogs.RenderTo = null;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -20000;
                w.ShowActivated = false;
                w.ContentRendered += (s, e) => w.Dispatcher.BeginInvoke(new Action(() => { Snapshot.Render(w, path); w.Close(); }), DispatcherPriority.ApplicationIdle);
                w.ShowDialog();
                return -1;
            }
            if (w.ShowDialog() != true || chosen < 0) return -1;
            if (always.IsChecked == true) { svc.Settings.ScreenMonitor = chosen; svc.SaveSettings(); }
            return chosen;
        }

        static ControlTemplate CardTemplate()
        {
            var t = new ControlTemplate(typeof(ToggleButton));
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            border.SetValue(Border.PaddingProperty, new Thickness(10));
            border.SetResourceReference(Border.BorderBrushProperty, "Line");
            border.SetResourceReference(Border.BackgroundProperty, "Card");
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            border.AppendChild(cp);
            t.VisualTree = border;
            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Accent"), "bd"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("AccentSoft"), "bd"));
            t.Triggers.Add(on);
            return t;
        }
    }

    // ================================================================ "you're sharing" bar

    /// Always-on-top strip on the shared screen: what's shared, who's watching, and a Stop button.
    /// It's hidden from screen capture, so viewers don't see it.
    sealed class ShareBar
    {
        public readonly string ShareId;
        readonly Window w;
        readonly TextBlock title, sub;
        readonly int monitor;
        readonly Button takeBack;
        readonly bool placeOnScreen;

        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// Screenshots only.
        internal static void Demo(ChatService svc, Conversation c, string path)
        {
            var msg = new ChatMessage { Kind = "screen", Mine = true, ScreenId = "x" };
            msg.ScreenLive = true;
            msg.ScreenViewers = "Marcus Webb is watching";
            var s = new ScreenShare { Id = "x", Conv = c, MonitorName = "Screen 1 · 1920 × 1080", Msg = msg };
            s.ControlledBy = "x";
            s.ControlledByName = "Marcus Webb";
            var bar = new ShareBar(svc, s, false);
            bar.Update(s);
            ((FrameworkElement)bar.w.Content).UpdateLayout();
            bar.w.Background = new SolidColorBrush(Color.FromRgb(0x6B, 0x8C, 0xAE)); // stand-in desktop behind the bar
            Snapshot.Render(bar.w, path);
            bar.Close();
        }

        public ShareBar(ChatService svc, ScreenShare s) : this(svc, s, true) { }

        ShareBar(ChatService svc, ScreenShare s, bool place)
        {
            ShareId = s.Id;
            monitor = s.Monitor;
            placeOnScreen = place;
            w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                Title = Brand.Name + " screen sharing", WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = 0
            };
            w.Res(Control.FontFamilyProperty, "UiFont");
            var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xF0, 0x4A, 0x4A)), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            title = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13 };
            sub = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCB, 0xD2)), FontSize = 12 };
            var stop = new Button
            {
                Content = "Stop sharing", Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3F)),
                BorderThickness = new Thickness(0), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(16, 0, 0, 0), Cursor = Cursors.Hand,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center
            };
            stop.Template = RoundButton();
            stop.Click += (sn, e) => svc.StopShare();
            takeBack = new Button
            {
                Content = "Take back control", Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0xEA, 0x6E, 0x01)),
                BorderThickness = new Thickness(0), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(16, 0, 0, 0), Cursor = Cursors.Hand,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
            };
            takeBack.Template = RoundButton();
            takeBack.Click += (sn, e) => svc.TakeBackControl();
            var row = new DockPanel();
            DockPanel.SetDock(stop, Dock.Right);
            DockPanel.SetDock(takeBack, Dock.Right);
            row.Children.Add(stop);
            row.Children.Add(takeBack);
            row.Children.Add(dot);
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, sub } });
            w.Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x20, 0x21, 0x24)), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 8, 8, 8), Child = row, Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 }
            };
            w.MouseLeftButtonDown += (sn, e) => { try { w.DragMove(); } catch { } };
            w.SourceInitialized += (sn, e) =>
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                try { SetWindowDisplayAffinity(hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE, Windows 10 2004+ */); } catch { }
            };
            if (place) w.ContentRendered += (sn, e) => Place();
            w.Show();
        }

        static ControlTemplate RoundButton()
        {
            var t = new ControlTemplate(typeof(Button));
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            b.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            b.AppendChild(cp);
            t.VisualTree = b;
            return t;
        }

        /// Top centre of the shared screen (in real pixels).
        void Place()
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            var bounds = WinScreenCapture.Bounds(monitor);
            var src = PresentationSource.FromVisual(w);
            double scale = src != null && src.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1;
            int width = (int)(w.ActualWidth * scale);
            SetWindowPos(hwnd, IntPtr.Zero, bounds.X + (bounds.Width - width) / 2, bounds.Y + 6, 0, 0, 0x0001 | 0x0004 | 0x0010 /* NOSIZE|NOZORDER|NOACTIVATE */);
        }

        public void Update(ScreenShare s)
        {
            var c = s.Conv;
            title.Text = "Sharing " + s.MonitorName + " with " + (c.Kind == ConvKind.Person ? c.Title : c.Kind == ConvKind.Group ? c.Title : "everyone");
            bool controlled = s.ControlledBy != null;
            sub.Text = controlled ? "🖱 " + s.ControlledByName + " is controlling your mouse and keyboard" : s.Msg.ScreenStatus;
            sub.Foreground = controlled ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB5, 0x00)) : new SolidColorBrush(Color.FromRgb(0xC8, 0xCB, 0xD2));
            takeBack.Visibility = controlled ? Visibility.Visible : Visibility.Collapsed;
            if (placeOnScreen && w.IsLoaded) w.Dispatcher.BeginInvoke(new Action(Place), DispatcherPriority.Background);
        }

        public void Close() { w.Close(); }
    }

    // ================================================================ watching someone's screen

    sealed class ScreenViewer
    {
        public readonly Window W;
        readonly ChatService svc;
        readonly ChatMessage msg;
        readonly Image image;
        readonly ScrollViewer scroller;
        readonly Border overlay;
        readonly TextBlock overlayText;
        readonly Button fitButton, controlButton;
        ScreenWatch watch;
        int pending;
        // remote control
        bool controlling, asking;
        readonly HashSet<int> keysDown = new HashSet<int>();
        DispatcherTimer clipTimer, toastTimer;
        string lastClip;
        int lastMoveTick;
        readonly Action<string, bool, string> onAnswer;
        bool fit = true, full, autoFull, ended;
        WindowState before;
        Rect beforeRect;
        // while controlling, the buttons only show when the pointer goes to the top
        readonly StackPanel tools;
        readonly Button fullButton;
        readonly EdgeBar bar = new EdgeBar();
        readonly DispatcherTimer barTimer;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Point pointer;
        bool pointerInside, pointerPressed;

        public ScreenViewer(ChatService svc, ChatMessage m)
        {
            this.svc = svc;
            msg = m;
            W = new Window { Title = m.FromName + "'s screen · " + Brand.Name, Width = 1180, Height = 760, UseLayoutRounding = true };
            W.Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x13));
            W.Res(Control.FontFamilyProperty, "UiFont");
            W.SourceInitialized += (s, e) => Theme.ApplyTitleBar(W, true);

            image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = image, Focusable = false
            };
            overlayText = new TextBlock { Foreground = Brushes.White, FontSize = 15, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460 };
            overlay = new Border
            {
                IsHitTestVisible = false,
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x21, 0x24)), CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 14, 22, 14),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = overlayText
            };
            fitButton = ToolButton("Actual size", () => SetFit(!fit));
            fullButton = ToolButton("Full screen", ToggleFull);
            controlButton = ToolButton("Request control", ToggleControl);
            tools = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 12, 0), Opacity = 0.9, Children = { controlButton, fitButton, fullButton }
            };
            var grid = new Grid();
            grid.Children.Add(scroller);
            grid.Children.Add(overlay);
            grid.Children.Add(tools);
            W.Content = grid;
            ShowStatus("Connecting to " + m.FromName + "'s screen…");

            W.KeyDown += (s, e) =>
            {
                if (controlling) return;
                if (e.Key == Key.F11 || (e.Key == Key.Escape && full)) { ToggleFull(); e.Handled = true; }
            };
            image.MouseLeftButtonDown += (s, e) => { if (!controlling && e.ClickCount == 2) ToggleFull(); };

            // ---- remote control: while allowed, mouse and keys go to their computer
            image.MouseMove += (s, e) =>
            {
                if (!controlling || watch == null) return;
                if (Environment.TickCount - lastMoveTick < 25) return; // about 40 moves a second is plenty
                lastMoveTick = Environment.TickCount;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "move", 0, 0);
            };
            image.MouseDown += (s, e) =>
            {
                if (!controlling || watch == null) return;
                image.CaptureMouse();
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "down", Button(e.ChangedButton), 0);
                e.Handled = true;
            };
            image.MouseUp += (s, e) =>
            {
                if (!controlling || watch == null) return;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "up", Button(e.ChangedButton), 0);
                if (Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released && Mouse.MiddleButton == MouseButtonState.Released)
                    image.ReleaseMouseCapture();
                e.Handled = true;
            };
            image.MouseWheel += (s, e) =>
            {
                if (!controlling || watch == null) return;
                var p = Relative(e);
                watch.Mouse(p.X, p.Y, "wheel", 0, e.Delta);
                e.Handled = true;
            };
            W.PreviewKeyDown += (s, e) => { if (controlling) { SendKey(e, true); e.Handled = true; } };
            W.PreviewKeyUp += (s, e) => { if (controlling) { SendKey(e, false); e.Handled = true; } };
            W.PreviewMouseMove += (s, e) =>
            {
                pointer = e.GetPosition(grid);
                pointerInside = true;
                pointerPressed = e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed;
            };
            W.MouseLeave += (s, e) => pointerInside = false;
            barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            barTimer.Tick += (s, e) =>
            {
                bar.Update(pointer.X - grid.ActualWidth / 2, pointer.Y, pointerInside, pointerPressed, full ? 3 : 14, 70, 230, clock.ElapsedMilliseconds);
                tools.Visibility = bar.Visible ? Visibility.Visible : Visibility.Collapsed;
            };
            W.Deactivated += (s, e) => ReleaseKeys(); // don't leave Alt or Ctrl held down on their computer
            clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            clipTimer.Tick += (s, e) => PushClipboard();
            toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); if (!ended && image.Source != null) overlay.Visibility = Visibility.Collapsed; };
            onAnswer = (sid, ok, why) => { if (sid == msg.ScreenId) W.Dispatcher.BeginInvoke(new Action(() => OnAnswer(ok, why))); };
            svc.ControlAnswered += onAnswer;

            W.Closed += (s, e) =>
            {
                svc.ControlAnswered -= onAnswer;
                if (controlling) { ReleaseKeys(); svc.StopControlling(msg); }
                clipTimer.Stop();
                barTimer.Stop();
                if (watch != null) watch.Cancel();
            };
        }

        Point Relative(MouseEventArgs e)
        {
            var p = e.GetPosition(image);
            double w = image.ActualWidth, h = image.ActualHeight;
            return w > 0 && h > 0 ? new Point(Math.Max(0, Math.Min(1, p.X / w)), Math.Max(0, Math.Min(1, p.Y / h))) : new Point(0.5, 0.5);
        }

        static int Button(MouseButton b) { return b == MouseButton.Right ? 1 : b == MouseButton.Middle ? 2 : 0; }

        void SendKey(KeyEventArgs e, bool down)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk <= 0 || vk > 254 || watch == null) return;
            if (down) keysDown.Add(vk); else keysDown.Remove(vk);
            watch.Key(vk, down);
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
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            timeout.Tick += (s, e) =>
            {
                timeout.Stop();
                if (!asking) return;
                asking = false;
                controlButton.Content = "Request control";
                Toast(msg.FromName + " didn't answer. (Their app may be older than version 1.9.)");
            };
            timeout.Start();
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

        void SetControlling(bool on)
        {
            controlling = on;
            controlButton.Content = on ? "Stop control" : "Request control";
            controlButton.Background = on ? new SolidColorBrush(Color.FromRgb(0xEA, 0x6E, 0x01)) : new SolidColorBrush(Color.FromArgb(0xCC, 0x2A, 0x2C, 0x31));
            if (on)
            {
                lastClip = null;
                PushClipboard(); // what you copied before is ready to paste over there
                clipTimer.Start();
                W.Activate();
                if (!full) { ToggleFull(); autoFull = true; }
                tools.HorizontalAlignment = HorizontalAlignment.Center;
                bar.Show(clock.ElapsedMilliseconds, 3000);
                barTimer.Start();
            }
            else
            {
                clipTimer.Stop();
                keysDown.Clear();
                barTimer.Stop();
                tools.Visibility = Visibility.Visible;
                tools.HorizontalAlignment = HorizontalAlignment.Right;
                if (full && autoFull) ToggleFull();
            }
        }

        void PushClipboard()
        {
            if (!controlling || watch == null) return;
            try
            {
                if (!Clipboard.ContainsText()) return;
                var text = Clipboard.GetText();
                if (text == lastClip) return;
                lastClip = text;
                watch.Clipboard(text);
            }
            catch { }
        }

        void OnMessage(Dictionary<string, object> m)
        {
            if (!controlling || Json.Str(m, "t") != "clip") return;
            var text = Json.Str(m, "s");
            if (text == null) return;
            lastClip = text;
            try { Clipboard.SetText(text); } catch { }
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
                Content = text, Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x2A, 0x2C, 0x31)),
                BorderThickness = new Thickness(0), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand, FontSize = 12.5
            };
            var t = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            t.VisualTree = bd;
            b.Template = t;
            b.Click += (s, e) => click();
            return b;
        }

        /// Screenshots only: shows a real capture of this PC's main screen in the viewer.
        internal static void Demo(ChatService svc, ChatMessage m, string path)
        {
            var v = new ScreenViewer(svc, m);
            v.W.WindowStartupLocation = WindowStartupLocation.Manual;
            v.W.Left = -20000;
            v.W.ShowActivated = false;
            v.W.ShowInTaskbar = false;
            v.W.Show();
            var data = svc.ScreenCapture.Capture(0, 1920, 70, true);
            if (data != null)
            {
                v.image.Source = Ui.Decode(data);
                v.overlay.Visibility = Visibility.Collapsed;
            }
            Snapshot.Render(v.W, path);
            v.W.Close();
        }

        public void Start()
        {
            W.Show();
            watch = svc.WatchScreen(msg, OnFrame, OnEnd, OnMessage);
        }

        void ShowStatus(string text)
        {
            overlayText.Text = text;
            overlay.Visibility = Visibility.Visible;
        }

        /// Background thread: decode, then show (dropping frames if the screen can't keep up).
        void OnFrame(byte[] data)
        {
            if (Interlocked.CompareExchange(ref pending, 1, 0) != 0) return;
            BitmapImage bmp;
            try { bmp = Ui.Decode(data); }
            catch { Interlocked.Exchange(ref pending, 0); return; }
            W.Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                if (ended) return;
                image.Source = bmp;
                if (!fit) { image.Width = bmp.PixelWidth; image.Height = bmp.PixelHeight; }
                if (!toastTimer.IsEnabled) overlay.Visibility = Visibility.Collapsed;
                if (controlWanted) { controlWanted = false; RequestControl(); }
            }), DispatcherPriority.Render);
        }

        void OnEnd(string reason)
        {
            ended = true;
            if (controlling) SetControlling(false);
            controlButton.Visibility = Visibility.Collapsed;
            image.Opacity = 0.35;
            ShowStatus(reason);
        }

        void SetFit(bool on)
        {
            fit = on;
            var bmp = image.Source as BitmapSource;
            if (fit)
            {
                image.Width = double.NaN;
                image.Height = double.NaN;
                scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                // One screen pixel per device pixel.
                var src = PresentationSource.FromVisual(W);
                double scale = src != null && src.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1;
                if (bmp != null) { image.Width = bmp.PixelWidth / scale; image.Height = bmp.PixelHeight / scale; }
                scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            fitButton.Content = fit ? "Actual size" : "Fit to window";
        }

        void ToggleFull()
        {
            full = !full;
            autoFull = false;
            fullButton.Content = full ? "Exit full screen" : "Full screen";
            if (full)
            {
                // Exactly the size of the monitor: that's what makes Windows put the taskbar behind it.
                before = W.WindowState;
                beforeRect = W.RestoreBounds;
                var h = new System.Windows.Interop.WindowInteropHelper(W).Handle;
                var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MonitorInfo)) };
                bool known = GetMonitorInfo(MonitorFromWindow(h, 2), ref info);
                W.WindowStyle = WindowStyle.None;
                W.ResizeMode = ResizeMode.NoResize;
                W.WindowState = WindowState.Normal;
                if (known) SetWindowPos(h, IntPtr.Zero, info.Left, info.Top, info.Right - info.Left, info.Bottom - info.Top, 0x24); // no z-order change, frame changed
                else W.WindowState = WindowState.Maximized;
            }
            else
            {
                W.WindowState = WindowState.Normal;
                W.WindowStyle = WindowStyle.SingleBorderWindow;
                W.ResizeMode = ResizeMode.CanResize;
                if (!beforeRect.IsEmpty) { W.Left = beforeRect.Left; W.Top = beforeRect.Top; W.Width = beforeRect.Width; W.Height = beforeRect.Height; }
                W.WindowState = before;
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MonitorInfo { public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    }
}
