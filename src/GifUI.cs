using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Hallway
{
    /// Plays a GIF. It only works while it can be seen: scrolled away, in another chat, or with the window in the
    /// background, it stands still, and after a while it lets go of the file's data too. New pictures are drawn into the
    /// same bitmap, so playing never causes a layout pass.
    public sealed class GifView : FrameworkElement
    {
        public static readonly DependencyProperty PathProperty = DependencyProperty.Register("Path", typeof(string), typeof(GifView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((GifView)d).Reset()));
        public string Path { get { return (string)GetValue(PathProperty); } set { SetValue(PathProperty, value); } }

        /// Fill the space and crop, for the library's tiles; otherwise its own size, up to MaxWidth × MaxHeight.
        public bool Crop { get; set; }

        /// Settings → Play GIFs automatically. Off: they play under the pointer.
        public static bool AutoPlay = true;
        /// They stand still while this window is in the background.
        public static Window Host;

        readonly DispatcherTimer timer;
        GifPlayer player;
        WriteableBitmap bitmap;
        ScrollViewer scroller;
        int width, height, away;
        bool busy, failed;

        public GifView()
        {
            timer = new DispatcherTimer(DispatcherPriority.Background);
            timer.Tick += (s, e) => Step();
            IsVisibleChanged += (s, e) => { if (IsVisible) Wake(); else { timer.Stop(); player = null; } };
            Loaded += (s, e) => { scroller = null; Wake(); };
            Unloaded += (s, e) => { timer.Stop(); player = null; };
        }

        void Reset()
        {
            player = null;
            bitmap = null;
            failed = false;
            if (!GifPlayer.SizeOf(Path ?? "", out width, out height)) { width = height = 0; failed = true; }
            Wake();
        }

        void Wake()
        {
            if (!IsVisible || !IsLoaded || failed) return;
            timer.Interval = TimeSpan.FromMilliseconds(15);
            timer.Start();
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); Wake(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }

        bool ShouldPlay { get { return (AutoPlay || IsMouseOver) && Host != null && Host.IsActive; } }

        bool OnScreen()
        {
            if (scroller == null)
                for (DependencyObject d = this; d != null && scroller == null; d = VisualTreeHelper.GetParent(d)) scroller = d as ScrollViewer;
            if (scroller == null) return true;
            try
            {
                var r = TransformToAncestor(scroller).TransformBounds(new Rect(RenderSize));
                return r.IntersectsWith(new Rect(scroller.RenderSize));
            }
            catch (InvalidOperationException) { return false; }
        }

        async void Step()
        {
            if (busy) return;
            if (!IsVisible || failed) { timer.Stop(); return; }
            bool seen = OnScreen();
            if (!seen || (bitmap != null && !ShouldPlay))
            {
                if (++away > 20) player = null;
                timer.Interval = TimeSpan.FromMilliseconds(300);
                return;
            }
            away = 0;
            busy = true;
            timer.Stop();
            string path = Path;
            var p = player;
            int delay = 0;
            var started = Environment.TickCount;
            try
            {
                await Task.Run(() =>
                {
                    if (p == null) p = GifPlayer.Open(path);
                    if (p != null) delay = p.Next();
                });
            }
            catch (Exception ex) { Log.Write("gif: " + ex.Message); p = null; }
            busy = false;
            if (path != Path) { Wake(); return; }
            if (p == null) { failed = true; InvalidateVisual(); return; }
            if (bitmap == null || bitmap.PixelWidth != p.Width || bitmap.PixelHeight != p.Height)
            {
                bitmap = new WriteableBitmap(p.Width, p.Height, 96, 96, PixelFormats.Pbgra32, null);
                InvalidateVisual();
            }
            bitmap.WritePixels(new Int32Rect(0, 0, p.Width, p.Height), p.Pixels, p.Width * 4, 0);
            if (!IsVisible) return;
            player = p;
            if (p.FrameCount == 1) { player = null; return; }
            // The next picture is decoded when it's due, so take off about how long that takes.
            timer.Interval = TimeSpan.FromMilliseconds(Math.Max(10, delay - Math.Max(0, Environment.TickCount - started)));
            timer.Start();
        }

        protected override Size MeasureOverride(Size available)
        {
            if (Crop) return new Size(0, 0);
            if (width == 0) return new Size(Math.Min(220, available.Width), 60);
            double k = Math.Min(1, Math.Min(Math.Min(MaxWidth, available.Width) / width, Math.Min(MaxHeight, available.Height) / height));
            return new Size(Math.Max(width * k, 24), Math.Max(height * k, 24));
        }

        protected override void OnRender(DrawingContext dc)
        {
            var all = new Rect(RenderSize);
            if (all.Width < 1 || all.Height < 1) return;
            dc.PushClip(new RectangleGeometry(all, 8, 8));
            dc.DrawRectangle((Brush)TryFindResource("Hover") ?? Brushes.Transparent, null, all);
            if (bitmap != null)
            {
                double w = bitmap.PixelWidth, h = bitmap.PixelHeight;
                double k = Crop ? Math.Max(all.Width / w, all.Height / h) : Math.Min(all.Width / w, all.Height / h);
                dc.DrawImage(bitmap, new Rect((all.Width - w * k) / 2, (all.Height - h * k) / 2, w * k, h * k));
            }
            if (failed) Label(dc, "This GIF isn't available any more", (Brush)TryFindResource("SubText") ?? Brushes.Gray, new Point(all.Width / 2, all.Height / 2), all.Width - 12);
            else if (!AutoPlay && !IsMouseOver && all.Width > 50)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, new Rect(8, 8, 34, 20), 5, 5);
                Label(dc, "GIF", Brushes.White, new Point(25, 18), 40);
            }
            dc.Pop();
        }

        static void Label(DrawingContext dc, string text, Brush brush, Point center, double max)
        {
#pragma warning disable 618
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 12, brush)
                { MaxTextWidth = Math.Max(max, 10), TextAlignment = TextAlignment.Center };
#pragma warning restore 618
            dc.DrawText(t, new Point(center.X - t.MaxTextWidth / 2, center.Y - t.Height / 2));
        }
    }

    /// The GIF library, above the message box.
    public partial class MainWindow
    {
        Popup gifPopup;
        WrapPanel gifGrid;
        TextBlock gifHint;

        void InitGifs()
        {
            GifView.Host = W;
            GifView.AutoPlay = svc.Settings.PlayGifs ?? true;
            var btn = Find<Button>("GifButton");
            btn.Click += (s, e) =>
            {
                if (gifPopup == null) BuildGifPopup(btn);
                if (gifPopup.IsOpen) { gifPopup.IsOpen = false; return; }
                ShowGifs();
                gifPopup.IsOpen = true;
            };
        }

        void BuildGifPopup(Button anchor)
        {
            var add = Ui.Btn("Add GIFs…", "SmallSecondary");
            add.Focusable = false;
            add.Click += (s, e) => AddGifs();
            DockPanel.SetDock(add, Dock.Right);
            var top = new DockPanel { Margin = new Thickness(6, 4, 4, 8) };
            top.Children.Add(add);
            top.Children.Add(new TextBlock { Text = "My GIFs", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            gifHint = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(30, 80, 30, 0) }
                .Res(TextBlock.ForegroundProperty, "SubText");
            gifHint.Text = "Nothing here yet. Add GIFs from this PC, or right-click one in a chat and choose \"Save to my GIFs\".";
            gifGrid = new WrapPanel();
            var stack = new StackPanel();
            stack.Children.Add(gifHint);
            stack.Children.Add(gifGrid);
            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            root.Children.Add(new ScrollViewer { Height = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Focusable = false });
            var card = new Border
            {
                Width = 372, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(10),
                Child = root, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.22 }
            }.Res(Border.BackgroundProperty, "Card").Res(Border.BorderBrushProperty, "Line");
            card.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
            card.SetResourceReference(TextElement.ForegroundProperty, "Text");
            gifPopup = new Popup
            {
                Child = card, PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade, HorizontalOffset = -300
            };
            gifPopup.Closed += (s, e) => { gifGrid.Children.Clear(); if (current != null && current.CanPost) composer.Focus(); };
        }

        void ShowGifs()
        {
            gifGrid.Children.Clear();
            gifHint.Visibility = svc.Gifs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var item in svc.Gifs.Items)
            {
                var g = item;
                var tile = Ui.Btn(null, "PlainButton");
                tile.Content = new GifView { Crop = true, Path = g.Path, Width = 104, Height = 90 };
                tile.Padding = new Thickness(0);
                tile.Margin = new Thickness(4);
                tile.Focusable = false;
                tile.ToolTip = g.Name;
                System.Windows.Automation.AutomationProperties.SetName(tile, "GIF " + g.Name);
                tile.Click += (s, e) => SendGif(g);
                tile.ContextMenu = new ContextMenu();
                AddItem(tile.ContextMenu, "Remove from my GIFs", () => { svc.Gifs.Remove(g); ShowGifs(); });
                gifGrid.Children.Add(tile);
            }
        }

        void SendGif(SavedGif g)
        {
            gifPopup.IsOpen = false;
            if (current == null || !current.CanSendFiles) return;
            if (!current.IsOnline) { ShowToast(current.Title + " is offline. GIFs can only be sent while they're online"); return; }
            svc.SendGif(current, g);
        }

        void AddGifs()
        {
            gifPopup.IsOpen = false; // it would cover the dialog
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Add to my GIFs", Filter = "GIF pictures|*.gif" };
            if (dlg.ShowDialog(W) != true) return;
            var problems = dlg.FileNames.Reverse().Select(f => svc.Gifs.Add(f, null)).Where(e => e != null).ToList();
            if (problems.Count > 0) MessageBox.Show(W, string.Join("\n", problems.Take(8)), Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            ShowGifs();
            gifPopup.IsOpen = true;
        }

        void AddGifItems(ItemsControl menu, ChatMessage m)
        {
            var saved = svc.Gifs.Find(m.LocalPath);
            if (saved != null) AddItem(menu, "Remove from my GIFs", () => svc.Gifs.Remove(saved));
            else AddItem(menu, "Save to my GIFs", () => ShowToast(svc.Gifs.Add(m.LocalPath, m.FileName) ?? "Saved to my GIFs"));
        }

        /// Screenshots only.
        internal FrameworkElement DemoGifCard()
        {
            BuildGifPopup(Find<Button>("GifButton"));
            ShowGifs();
            var card = (FrameworkElement)gifPopup.Child;
            gifPopup.Child = null;
            return card;
        }
    }
}
