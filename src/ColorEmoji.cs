using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Hallway
{
    /// Colour emoji for WPF, which on its own only draws emoji in one colour. Windows' emoji font (Segoe UI Emoji)
    /// stores each emoji as stacked layers with a colour each (its COLR and CPAL tables); we read those tables and
    /// draw the layers ourselves. Nothing is downloaded or bundled: these are Windows' own emoji.
    static class ColorEmoji
    {
        static bool loaded, available;
        static GlyphTypeface face;
        static readonly Dictionary<ushort, KeyValuePair<int, int>> bases = new Dictionary<ushort, KeyValuePair<int, int>>(); // glyph → (first layer, count)
        static ushort[] layerGlyphs, layerColors;
        static Color[] palette;
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();
        static readonly Typeface EmojiTypeface = new Typeface(new FontFamily("Segoe UI Emoji"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        public static bool Available { get { Load(); return available; } }

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
                if (!File.Exists(path)) return;
                face = new GlyphTypeface(new Uri(path));
                using (var fs = File.OpenRead(path))
                using (var r = new BinaryReader(fs))
                {
                    fs.Position = 4;
                    int tables = U16(r);
                    long colr = -1, cpal = -1;
                    for (int i = 0; i < tables; i++)
                    {
                        fs.Position = 12 + 16 * i;
                        var tag = Encoding.ASCII.GetString(r.ReadBytes(4));
                        fs.Position += 4;
                        long offset = U32(r);
                        if (tag == "COLR") colr = offset;
                        if (tag == "CPAL") cpal = offset;
                    }
                    if (colr < 0 || cpal < 0) return;

                    // COLR (version 0 records, which Windows 11's font still includes alongside version 1)
                    fs.Position = colr + 2;
                    int numBase = U16(r);
                    long baseOffset = U32(r), layerOffset = U32(r);
                    int numLayers = U16(r);
                    fs.Position = colr + baseOffset;
                    for (int i = 0; i < numBase; i++)
                    {
                        ushort g = (ushort)U16(r);
                        int first = U16(r), count = U16(r);
                        bases[g] = new KeyValuePair<int, int>(first, count);
                    }
                    layerGlyphs = new ushort[numLayers];
                    layerColors = new ushort[numLayers];
                    fs.Position = colr + layerOffset;
                    for (int i = 0; i < numLayers; i++) { layerGlyphs[i] = (ushort)U16(r); layerColors[i] = (ushort)U16(r); }

                    // CPAL: the first palette
                    fs.Position = cpal + 2;
                    int entries = U16(r);
                    U16(r); // palettes
                    int records = U16(r);
                    long recordsOffset = U32(r);
                    int firstIndex = U16(r);
                    palette = new Color[entries];
                    fs.Position = cpal + recordsOffset + 4L * firstIndex;
                    for (int i = 0; i < entries && i + firstIndex < records; i++)
                    {
                        byte b = r.ReadByte(), g = r.ReadByte(), rr = r.ReadByte(), a = r.ReadByte();
                        palette[i] = Color.FromArgb(a, rr, g, b);
                    }
                }
                available = bases.Count > 0;
            }
            catch (Exception ex) { Log.Write("emoji font: " + ex.Message); available = false; }
        }

        static int U16(BinaryReader r) { var b = r.ReadBytes(2); return (b[0] << 8) | b[1]; }
        static long U32(BinaryReader r) { var b = r.ReadBytes(4); return ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3]; }

        /// The emoji as a colour picture (null if this PC's font has no colour version).
        public static ImageSource Get(string emoji)
        {
            if (string.IsNullOrEmpty(emoji) || !Available) return null;
            ImageSource img;
            if (cache.TryGetValue(emoji, out img)) return img;
            img = Render(emoji);
            if (cache.Count > 2000) cache.Clear();
            cache[emoji] = img;
            return img;
        }

        static ImageSource Render(string emoji)
        {
            const double size = 64;
            // Let WPF shape the text (variation selectors, skin tones, joined sequences) and give us the glyphs.
#pragma warning disable 618
            var ft = new FormattedText(emoji, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, EmojiTypeface, size, Brushes.Black);
#pragma warning restore 618
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(0, 0));
            var group = new DrawingGroup();
            bool coloured = false;
            // A clear box the size of the text line keeps every emoji the same size and baseline.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Math.Max(ft.WidthIncludingTrailingWhitespace, 1), ft.Height))));
            foreach (var run in Runs(VisualTreeHelper.GetDrawing(dv)))
            {
                var gr = run.GlyphRun;
                bool ours = gr.GlyphTypeface.FontUri == face.FontUri;
                double x = gr.BaselineOrigin.X;
                for (int i = 0; i < gr.GlyphIndices.Count; i++)
                {
                    ushort g = gr.GlyphIndices[i];
                    double adv = gr.AdvanceWidths[i];
                    var offset = gr.GlyphOffsets != null && i < gr.GlyphOffsets.Count ? gr.GlyphOffsets[i] : new Point();
                    var origin = new Point(x + offset.X, gr.BaselineOrigin.Y - offset.Y);
                    KeyValuePair<int, int> layers;
                    if (ours && bases.TryGetValue(g, out layers))
                    {
                        coloured = true;
                        for (int l = layers.Key; l < layers.Key + layers.Value && l < layerGlyphs.Length; l++)
                        {
                            var ci = layerColors[l];
                            var brush = ci == 0xFFFF || ci >= palette.Length ? Brushes.Black : new SolidColorBrush(palette[ci]);
                            group.Children.Add(new GlyphRunDrawing(brush, Single(gr.GlyphTypeface, gr.FontRenderingEmSize, layerGlyphs[l], origin, adv)));
                        }
                    }
                    else group.Children.Add(new GlyphRunDrawing(Brushes.Black, Single(gr.GlyphTypeface, gr.FontRenderingEmSize, g, origin, adv)));
                    x += adv;
                }
            }
            if (!coloured) return null;
            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }

        static IEnumerable<GlyphRunDrawing> Runs(Drawing d)
        {
            var g = d as GlyphRunDrawing;
            if (g != null) { yield return g; yield break; }
            var group = d as DrawingGroup;
            if (group == null) yield break;
            foreach (var child in group.Children)
                foreach (var r in Runs(child)) yield return r;
        }

        static GlyphRun Single(GlyphTypeface tf, double em, ushort glyph, Point origin, double advance)
        {
#pragma warning disable 618
            return new GlyphRun(tf, 0, false, em, new[] { glyph }, origin, new[] { advance }, null, null, null, null, null, null);
#pragma warning restore 618
        }

        /// An emoji picture sized to sit in a line of text.
        public static FrameworkElement Picture(string emoji, double fontSize, double scale = 1.3)
        {
            var src = Get(emoji);
            if (src == null) return null;
            double h = Math.Round(fontSize * scale);
            return new Image { Source = src, Height = h, Stretch = Stretch.Uniform, Tag = emoji, Margin = new Thickness(0.5, 0, 0.5, 0), SnapsToDevicePixels = true };
        }
    }

    /// Message text with colour emoji: a read-only, selectable rich text box. Copying gives back the real
    /// emoji characters (not pictures).
    public static class EmojiText
    {
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached("Text", typeof(string), typeof(EmojiText), new PropertyMetadata(null, OnTextChanged));
        public static string GetText(DependencyObject d) { return (string)d.GetValue(TextProperty); }
        public static void SetText(DependencyObject d, string v) { d.SetValue(TextProperty, v); }

        // Emoji are drawn larger than the letters around them, so they're easy to make out.
        const double InMessage = 1.7, InLine = 1.5;

        /// One-line and system text (a TextBlock or a Span in one): like Text, with the emoji in colour.
        public static readonly DependencyProperty InlineProperty =
            DependencyProperty.RegisterAttached("Inline", typeof(string), typeof(EmojiText), new PropertyMetadata(null, OnInlineChanged));
        public static string GetInline(DependencyObject d) { return (string)d.GetValue(InlineProperty); }
        public static void SetInline(DependencyObject d, string v) { d.SetValue(InlineProperty, v); }

        static void OnInlineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            FillInline(d);
            if (!Emoji.Contains((string)e.NewValue)) return;
            // The pictures are sized to the text, whose size may only be known once it's on screen.
            var tb = d as TextBlock;
            var span = d as Span;
            if (tb != null && !tb.IsLoaded) { tb.Loaded -= OnInlineLoaded; tb.Loaded += OnInlineLoaded; }
            if (span != null && !span.IsLoaded) { span.Loaded -= OnInlineLoaded; span.Loaded += OnInlineLoaded; }
        }

        static void OnInlineLoaded(object sender, RoutedEventArgs e)
        {
            var tb = sender as TextBlock;
            if (tb != null) tb.Loaded -= OnInlineLoaded; else ((Span)sender).Loaded -= OnInlineLoaded;
            FillInline((DependencyObject)sender);
        }

        static void FillInline(DependencyObject d)
        {
            var text = GetInline(d) ?? "";
            var tb = d as TextBlock;
            var span = d as Span;
            if (tb == null && span == null) return;
            if (tb != null && !Emoji.Contains(text)) { tb.Text = text; return; }
            var inlines = tb != null ? tb.Inlines : span.Inlines;
            double fs = tb != null ? tb.FontSize : span.FontSize;
            inlines.Clear();
            foreach (var part in Emoji.Split(text))
            {
                var pic = part.Value ? ColorEmoji.Picture(part.Key, fs, InLine) : null;
                if (pic == null) { inlines.Add(new Run(part.Key)); continue; }
                pic.Margin = new Thickness(0.5, -2, 0.5, -2); // don't make the line taller than its text
                inlines.Add(new InlineUIContainer(pic) { BaselineAlignment = BaselineAlignment.Center });
            }
        }

        const double MaxWidth = 556; // message bubble width minus its padding

        static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = d as RichTextBox;
            if (box == null) return;
            if (box.Tag == null)
            {
                box.Tag = "init";
                DataObject.AddCopyingHandler(box, OnCopy);
                box.Loaded += (s, ev) => Build(box);
                box.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, ev) => CopySelection(box), (s, ev) => { ev.CanExecute = !box.Selection.IsEmpty; ev.Handled = true; }));
            }
            if (box.IsLoaded) Build(box);
        }

        /// Opens a link that was clicked in a message.
        public static System.Action<string> OpenLink;

        static void Build(RichTextBox box)
        {
            var text = GetText(box) ?? "";
            double fs = box.FontSize;
            var p = new Paragraph { Margin = new Thickness(0), LineHeight = double.NaN };
            var measure = new TextBlock { FontFamily = box.FontFamily, FontSize = fs, FontWeight = box.FontWeight, TextWrapping = TextWrapping.Wrap };
            var msg = box.DataContext as ChatMessage;
            foreach (var piece in Util.SplitLinks(text).SelectMany(k => k.Value ? new[] { new KeyValuePair<string, bool?>(k.Key, null) }
                                                                              : Emoji.Split(k.Key).Select(x => new KeyValuePair<string, bool?>(x.Key, x.Value))))
            {
                if (piece.Value == null)
                {
                    var url = piece.Key;
                    var link = new Hyperlink(new Run(url)) { Cursor = Cursors.Hand, ToolTip = "Open in your browser" };
                    if (msg != null && msg.AccentBubble) link.SetBinding(TextElement.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = box }); else link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    link.Click += (s, e) => { if (OpenLink != null) OpenLink(url); };
                    p.Inlines.Add(link);
                    measure.Inlines.Add(new Run(url));
                    continue;
                }
                var part = new KeyValuePair<string, bool>(piece.Key, piece.Value.Value);
                var pic = part.Value ? ColorEmoji.Picture(part.Key, fs, InMessage) : null;
                if (pic == null)
                {
                    p.Inlines.Add(new Run(part.Key));
                    measure.Inlines.Add(new Run(part.Key));
                }
                else
                {
                    p.Inlines.Add(new InlineUIContainer(pic) { BaselineAlignment = BaselineAlignment.Center });
                    var stand = ColorEmoji.Picture(part.Key, fs, InMessage);
                    measure.Inlines.Add(new InlineUIContainer(stand) { BaselineAlignment = BaselineAlignment.Center });
                }
            }
            box.Document = new FlowDocument(p) { PagePadding = new Thickness(0), FontFamily = box.FontFamily, FontSize = fs, TextAlignment = TextAlignment.Left };
            // A rich text box always fills the available width; size it to its text like a normal message.
            measure.Measure(new Size(MaxWidth, double.PositiveInfinity));
            box.Width = Math.Min(MaxWidth, Math.Ceiling(measure.DesiredSize.Width) + 6);
        }

        static void OnCopy(object sender, DataObjectCopyingEventArgs e)
        {
            var box = sender as RichTextBox;
            if (box == null) return;
            e.CancelCommand();
            CopySelection(box);
        }

        static void CopySelection(RichTextBox box)
        {
            var text = SelectedText(box);
            if (!string.IsNullOrEmpty(text)) try { Clipboard.SetText(text); } catch { }
        }

        /// The selected text with emoji pictures turned back into their characters.
        public static string SelectedText(RichTextBox box)
        {
            var sel = box.Selection;
            if (sel == null || sel.IsEmpty) return "";
            var sb = new StringBuilder();
            var p = sel.Start;
            while (p != null && p.CompareTo(sel.End) < 0)
            {
                var ctx = p.GetPointerContext(LogicalDirection.Forward);
                if (ctx == TextPointerContext.Text)
                {
                    var run = p.GetTextInRun(LogicalDirection.Forward);
                    int max = p.GetOffsetToPosition(sel.End);
                    sb.Append(run.Length > max ? run.Substring(0, max) : run);
                }
                else if (ctx == TextPointerContext.EmbeddedElement)
                {
                    var c = p.GetAdjacentElement(LogicalDirection.Forward) as FrameworkElement;
                    if (c != null && c.Tag is string) sb.Append((string)c.Tag);
                }
                else if (ctx == TextPointerContext.ElementStart)
                {
                    var ui = p.GetAdjacentElement(LogicalDirection.Forward) as InlineUIContainer;
                    var fe = ui != null ? ui.Child as FrameworkElement : null;
                    if (fe != null && fe.Tag is string) { sb.Append((string)fe.Tag); p = ui.ElementEnd; continue; }
                }
                p = p.GetNextContextPosition(LogicalDirection.Forward);
            }
            return sb.ToString();
        }
    }
}

namespace Hallway
{
    /// Colour emoji in the message box while typing. A TextBox can only draw them in one colour, so this sits on top
    /// of it and covers each emoji with its colour picture; the text itself isn't touched.
    sealed class ComposerEmoji : FrameworkElement
    {
        struct Spot { public Rect Area; public string Emoji; public bool Selected; }

        static readonly DependencyProperty BackProperty = DependencyProperty.Register("Back", typeof(Brush), typeof(ComposerEmoji),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        readonly TextBox box;
        List<KeyValuePair<string, bool>> parts; // null: no emoji in the text
        List<Spot> spots = new List<Spot>();

        public ComposerEmoji(TextBox box, string background)
        {
            this.box = box;
            IsHitTestVisible = false;
            ClipToBounds = true;
            SetResourceReference(BackProperty, background);
            box.TextChanged += (s, e) => { parts = Emoji.Contains(box.Text) ? Emoji.Split(box.Text) : null; };
            box.SelectionChanged += (s, e) => Place();
            // Typing, wrapping, scrolling and resizing all end in a layout pass; the pictures move before it's painted.
            box.LayoutUpdated += (s, e) => Place();
        }

        void Place()
        {
            if (parts == null && spots.Count == 0) return;
            var found = new List<Spot>();
            if (parts != null && box.IsVisible && IsLoaded && box.IsArrangeValid)
            {
                var toHere = box.TransformToVisual(this);
                int at = 0;
                foreach (var part in parts)
                {
                    int start = at;
                    at += part.Key.Length;
                    if (!part.Value || at > box.Text.Length) continue;
                    var a = box.GetRectFromCharacterIndex(start);
                    var b = box.GetRectFromCharacterIndex(at - 1, true);
                    if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Top - b.Top) > 1) continue;
                    var r = toHere.TransformBounds(new Rect(a.TopLeft, b.BottomRight));
                    if (r.Width < 2 || r.Bottom < 0 || r.Top > ActualHeight) continue;
                    found.Add(new Spot { Area = r, Emoji = part.Key, Selected = start >= box.SelectionStart && at <= box.SelectionStart + box.SelectionLength });
                }
            }
            if (found.Count == spots.Count && !found.Where((f, i) => f.Area != spots[i].Area || f.Emoji != spots[i].Emoji || f.Selected != spots[i].Selected).Any()) return;
            spots = found;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            foreach (var s in spots)
            {
                var img = ColorEmoji.Get(s.Emoji);
                if (img == null) continue;
                // Cover the one-colour emoji (not the caret beside it), then draw the coloured one in its place.
                var cover = new Rect(s.Area.X + 1, s.Area.Y, Math.Max(s.Area.Width - 1, 1), s.Area.Height);
                dc.DrawRectangle((Brush)GetValue(BackProperty), null, cover);
                if (s.Selected)
                {
                    dc.PushOpacity(box.SelectionOpacity);
                    dc.DrawRectangle(box.SelectionBrush, null, cover);
                    dc.Pop();
                }
                double w = s.Area.Width * 1.15, h = w * img.Height / img.Width; // a little larger; the font leaves a gap around it
                dc.DrawImage(img, new Rect(s.Area.X + (s.Area.Width - w) / 2, s.Area.Y + (s.Area.Height - h) / 2, w, h));
            }
        }
    }

    /// Binding helper: an emoji string → its colour picture (used for reaction chips).
    public sealed class EmojiImageConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            return ColorEmoji.Get(value as string);
        }
        public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture) { throw new System.NotSupportedException(); }
    }
}
