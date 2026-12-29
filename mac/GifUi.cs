using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Hallway
{
    /// Plays a GIF, but only while it can be seen: scrolled away or with the window in the background it stands still,
    /// and after a while it lets go of the file's data too. (The Windows app has the same in src/GifUI.cs.)
    public sealed class GifView : Control
    {
        public static readonly StyledProperty<string> PathProperty = AvaloniaProperty.Register<GifView, string>(nameof(Path));
        public string Path { get => GetValue(PathProperty); set => SetValue(PathProperty, value); }

        /// Fill the space and crop, for the library's tiles; otherwise its own size, up to MaxWidth × MaxHeight.
        public bool Crop { get; set; }

        /// Settings → Play GIFs automatically. Off: they play under the pointer.
        public static bool AutoPlay = true;
        /// They stand still while this window is in the background.
        public static Window Host;

        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
        GifPlayer player;
        WriteableBitmap bitmap;
        int width, height, away;
        bool busy, failed, attached;

        public GifView() { timer.Tick += (s, e) => Step(); }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == PathProperty || e.Property == IsVisibleProperty) Reset();
            else if (e.Property == IsPointerOverProperty) { InvalidateVisual(); Wake(); }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); attached = true; Wake(); }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); attached = false; timer.Stop(); player = null; }

        void Reset()
        {
            player = null;
            bitmap = null;
            failed = false;
            width = height = 0;
            timer.Stop();
            // Every message has one of these, hidden unless it's a GIF: don't touch other files.
            if (IsVisible && !string.IsNullOrEmpty(Path)) failed = !GifPlayer.SizeOf(Path, out width, out height);
            InvalidateMeasure();
            InvalidateVisual();
            Wake();
        }

        void Wake()
        {
            if (!attached || !IsVisible || failed || width == 0) return;
            timer.Interval = TimeSpan.FromMilliseconds(15);
            timer.Start();
        }

        bool ShouldPlay => (AutoPlay || IsPointerOver) && Host != null && Host.IsActive;

        bool OnScreen()
        {
            if (!IsEffectivelyVisible) return false;
            var scroller = this.FindAncestorOfType<ScrollViewer>();
            if (scroller == null) return true;
            var m = this.TransformToVisual(scroller);
            return m != null && new Rect(Bounds.Size).TransformToAABB(m.Value).Intersects(new Rect(scroller.Bounds.Size));
        }

        async void Step()
        {
            if (busy) return;
            if (!attached || !IsVisible || failed) { timer.Stop(); return; }
            if (!OnScreen() || (bitmap != null && !ShouldPlay))
            {
                if (++away > 20) player = null;
                timer.Interval = TimeSpan.FromMilliseconds(300);
                return;
            }
            away = 0;
            busy = true;
            timer.Stop();
            var path = Path;
            var p = player;
            int delay = 0;
            var started = Environment.TickCount64;
            try
            {
                await Task.Run(() =>
                {
                    p ??= GifPlayer.Open(path);
                    if (p != null) delay = p.Next();
                });
            }
            catch (Exception ex) { NetCore.Log?.Invoke("gif: " + ex.Message); p = null; }
            busy = false;
            if (path != Path || !IsVisible) { Wake(); return; }
            if (p == null) { failed = true; InvalidateVisual(); return; }
            var size = new PixelSize(p.Width, p.Height);
            if (bitmap == null || bitmap.PixelSize != size) bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = bitmap.Lock())
                for (int y = 0; y < p.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(p.Pixels, y * p.Width * 4, fb.Address + y * fb.RowBytes, p.Width * 4);
            InvalidateVisual();
            if (!attached) return;
            if (p.FrameCount == 1) return;
            player = p;
            // The next picture is decoded when it's due, so take off about how long that takes.
            timer.Interval = TimeSpan.FromMilliseconds(Math.Max(10, delay - (Environment.TickCount64 - started)));
            timer.Start();
        }

        protected override Size MeasureOverride(Size available)
        {
            if (Crop) return default;
            if (width == 0) return new Size(Math.Min(220, available.Width), 60);
            double k = Math.Min(1, Math.Min(Math.Min(MaxWidth, available.Width) / width, Math.Min(MaxHeight, available.Height) / height));
            return new Size(Math.Max(width * k, 24), Math.Max(height * k, 24));
        }

        IBrush Brush(string key, IBrush other) => this.TryFindResource(key, ActualThemeVariant, out var b) && b is IBrush r ? r : other;

        public override void Render(DrawingContext dc)
        {
            var all = new Rect(Bounds.Size);
            if (all.Width < 1 || all.Height < 1) return;
            using (dc.PushClip(new RoundedRect(all, 8)))
            {
                dc.FillRectangle(Brush("Hover", Brushes.Transparent), all);
                if (bitmap != null)
                {
                    double w = bitmap.PixelSize.Width, h = bitmap.PixelSize.Height;
                    double k = Crop ? Math.Max(all.Width / w, all.Height / h) : Math.Min(all.Width / w, all.Height / h);
                    dc.DrawImage(bitmap, new Rect(0, 0, w, h), new Rect((all.Width - w * k) / 2, (all.Height - h * k) / 2, w * k, h * k));
                }
                if (failed) Label(dc, "This GIF isn't available any more", Brush("SubText", Brushes.Gray), all.Center, all.Width - 12);
                else if (!AutoPlay && !IsPointerOver && all.Width > 50)
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, new RoundedRect(new Rect(8, 8, 34, 20), 5));
                    Label(dc, "GIF", Brushes.White, new Point(25, 18), 40);
                }
            }
        }

        static void Label(DrawingContext dc, string text, IBrush brush, Point center, double max)
        {
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 12, brush)
                { MaxTextWidth = Math.Max(max, 10), TextAlignment = TextAlignment.Center };
            dc.DrawText(t, new Point(center.X - t.MaxTextWidth / 2, center.Y - t.Height / 2));
        }
    }

    /// The GIF library, above the message box.
    public partial class MainWindow
    {
        Flyout gifFlyout;
        WrapPanel gifGrid;
        TextBlock gifHint;

        void InitGifs()
        {
            GifView.Host = this;
            GifView.AutoPlay = svc.Settings.PlayGifs ?? true;
            GifButton.Click += (s, e) =>
            {
                if (gifFlyout == null) BuildGifFlyout();
                ShowGifs();
                gifFlyout.ShowAt(GifButton);
            };
        }

        void BuildGifFlyout()
        {
            var add = UI.Btn("Add GIFs…", "secondary");
            add.Focusable = false;
            add.Click += async (s, e) => await AddGifs();
            DockPanel.SetDock(add, Dock.Right);
            var title = UI.Text("My GIFs", 14, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            var top = new DockPanel { Margin = new Thickness(6, 2, 4, 8), Children = { add, title } };
            gifHint = UI.Text("Nothing here yet. Add GIFs from this computer, or right-click one in a chat and choose \"Save to my GIFs\".", 12.5, false)
                .Res(TextBlock.ForegroundProperty, "SubText");
            gifHint.TextWrapping = TextWrapping.Wrap;
            gifHint.TextAlignment = TextAlignment.Center;
            gifHint.Margin = new Thickness(30, 80, 30, 0);
            gifGrid = new WrapPanel();
            DockPanel.SetDock(top, Dock.Top);
            var root = new DockPanel
            {
                Width = 344,
                Children = { top, new ScrollViewer { Height = 270, Content = new StackPanel { Children = { gifHint, gifGrid } } } }
            };
            gifFlyout = new Flyout { Content = root, Placement = PlacementMode.TopEdgeAlignedRight };
            gifFlyout.Closed += (s, e) => { gifGrid.Children.Clear(); if (current != null && current.CanPost) Composer.Focus(); };
        }

        void ShowGifs()
        {
            gifGrid.Children.Clear();
            gifHint.IsVisible = svc.Gifs.Items.Count == 0;
            foreach (var g in svc.Gifs.Items)
            {
                var tile = new Button
                {
                    Content = new GifView { Crop = true, Width = 104, Height = 90, Path = g.Path }, Padding = default, Margin = new Thickness(4), Focusable = false,
                    Width = 104, Height = 90
                };
                tile.Classes.Add("quote");
                ToolTip.SetTip(tile, g.Name);
                Avalonia.Automation.AutomationProperties.SetName(tile, "GIF " + g.Name);
                tile.Click += async (s, e) => await SendGif(g);
                var remove = new MenuItem { Header = "Remove from my GIFs" };
                remove.Click += (s, e) => { svc.Gifs.Remove(g); ShowGifs(); };
                tile.ContextMenu = new ContextMenu { Items = { remove } };
                gifGrid.Children.Add(tile);
            }
        }

        async Task SendGif(SavedGif g)
        {
            gifFlyout.Hide();
            if (current == null || !current.CanSendFiles) return;
            if (!current.IsOnline) { await Dialogs.Info(this, Brand.Name, current.Title + " is offline. GIFs can only be sent while they're online."); return; }
            svc.SendGif(current, g);
        }

        async Task AddGifs()
        {
            gifFlyout.Hide(); // it would cover the dialog
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true, Title = "Add to my GIFs",
                FileTypeFilter = new[] { new FilePickerFileType("GIF pictures") { Patterns = new[] { "*.gif", "*.GIF" }, AppleUniformTypeIdentifiers = new[] { "com.compuserve.gif" }, MimeTypes = new[] { "image/gif" } } }
            });
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p != null).Reverse().ToList();
            if (paths.Count == 0) return;
            var problems = paths.Select(p => svc.Gifs.Add(p, null)).Where(e => e != null).ToList();
            if (problems.Count > 0) await Dialogs.Info(this, Brand.Name, string.Join("\n", problems.Take(8)));
            ShowGifs();
            gifFlyout.ShowAt(GifButton);
        }

        Control GifItem(ChatMessage m)
        {
            var saved = svc.Gifs.Find(m.LocalPath);
            return saved != null ? Item("Remove from my GIFs", "trash", () => svc.Gifs.Remove(saved))
                                 : Item("Save to my GIFs", "star", () => ShowToast(svc.Gifs.Add(m.LocalPath, m.FileName) ?? "Saved to my GIFs"));
        }

        /// Screenshots only.
        internal Control DemoGifContent()
        {
            BuildGifFlyout();
            ShowGifs();
            var c = (Control)gifFlyout.Content;
            gifFlyout.Content = null;
            return c;
        }
    }
}
