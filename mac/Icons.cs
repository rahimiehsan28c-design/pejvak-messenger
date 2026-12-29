using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Hallway
{
    /// <summary>
    /// Line icons drawn as vectors (24×24 grid, round strokes), so they look the same on macOS and Windows
    /// without relying on an icon font. Shapes follow the style of the open-source Lucide set.
    /// </summary>
    public class Icon : Control
    {
        public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Icon, string>(nameof(Kind));
        public static readonly StyledProperty<IBrush> ForegroundProperty = AvaloniaProperty.Register<Icon, IBrush>(nameof(Foreground));
        public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<Icon, double>(nameof(Thickness), 2.0);

        static Icon()
        {
            AffectsRender<Icon>(KindProperty, ForegroundProperty, ThicknessProperty);
        }

        public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public IBrush Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

        public override void Render(DrawingContext ctx)
        {
            var g = Icons.Get(Kind);
            if (g == null) return;
            double size = Math.Min(Bounds.Width, Bounds.Height);
            if (size <= 0) return;
            double s = size / 24.0;
            var brush = Foreground;
            if (brush == null && this.TryFindResource("SubText", ActualThemeVariant, out var r)) brush = r as IBrush;
            var pen = new Pen(brush ?? Brushes.Gray, Thickness, null, PenLineCap.Round, PenLineJoin.Round);
            var m = Matrix.CreateScale(s, s) * Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
            using (ctx.PushTransform(m)) ctx.DrawGeometry(null, pen, g);
        }
    }

    static class Icons
    {
        static readonly Dictionary<string, string> Paths = new Dictionary<string, string>
        {
            ["search"] = "M11 3a8 8 0 1 0 0 16a8 8 0 1 0 0-16z M21 21l-4.35-4.35",
            ["x"] = "M18 6L6 18 M6 6l12 12",
            ["more"] = "M12 11a1 1 0 1 0 0 2a1 1 0 1 0 0-2z M19 11a1 1 0 1 0 0 2a1 1 0 1 0 0-2z M5 11a1 1 0 1 0 0 2a1 1 0 1 0 0-2z",
            ["send"] = "M22 2L11 13 M22 2l-7 20-4-9-9-4 20-7z",
            ["paperclip"] = "M21.44 11.05l-9.19 9.19a6 6 0 0 1-8.49-8.49l8.57-8.57A4 4 0 1 1 18 8.84l-8.59 8.57a2 2 0 0 1-2.83-2.83l8.49-8.48",
            ["zap"] = "M13 2L3 14h9l-1 8 10-12h-9l1-8z",
            ["star"] = "M12 2l3.09 6.26L22 9.27l-5 4.87 1.18 6.88L12 17.77l-6.18 3.25L7 14.14 2 9.27l6.91-1.01L12 2z",
            ["pin"] = "M12 17v5 M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z",
            ["unpin"] = "M12 17v5 M15 9.34V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H7.89 M2 2l20 20 M9 9v1.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h11",
            ["reply"] = "M9 14L4 9l5-5 M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5a5.5 5.5 0 0 1-5.5 5.5H11",
            ["forward"] = "M5 12h14 M12 5l7 7-7 7",
            ["trash"] = "M3 6h18 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2",
            ["copy"] = "M10 8h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H10a2 2 0 0 1-2-2V10a2 2 0 0 1 2-2z M4 16a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2",
            ["image"] = "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M9 7.5a1.5 1.5 0 1 0 0 3a1.5 1.5 0 1 0 0-3z M21 15l-5-5L5 21",
            ["globe"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10a15.3 15.3 0 0 1-4 10a15.3 15.3 0 0 1-4-10a15.3 15.3 0 0 1 4-10z",
            ["megaphone"] = "M3 11v3a1 1 0 0 0 1 1h3l6 4V6L7 10H4a1 1 0 0 0-1 1z M17 9a4 4 0 0 1 0 6 M20 6a8 8 0 0 1 0 12",
            ["folder"] = "M4 20h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.93a2 2 0 0 1-1.66-.9l-.82-1.2A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13c0 1.1.9 2 2 2z",
            ["file"] = "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6",
            ["check"] = "M20 6L9 17l-5-5",
            ["select"] = "M9 11l3 3L22 4 M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11",
            ["settings"] = "M4 21v-7 M4 10V3 M12 21v-9 M12 8V3 M20 21v-5 M20 12V3 M1 14h6 M9 8h6 M17 16h6",
            ["plus"] = "M12 5v14 M5 12h14",
            ["chevron-down"] = "M6 9l6 6 6-6",
            ["chevron-up"] = "M18 15l-6-6-6 6",
            ["users"] = "M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2 M9 3a4 4 0 1 0 0 8a4 4 0 1 0 0-8z M23 21v-2a4 4 0 0 0-3-3.87 M16 3.13a4 4 0 0 1 0 7.75",
            ["edit"] = "M17 3a2.85 2.85 0 1 1 4 4L7.5 20.5 2 22l1.5-5.5z",
            ["camera"] = "M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3z M12 9a4 4 0 1 0 0 8a4 4 0 1 0 0-8z",
            ["link"] = "M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71 M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71",
            ["video"] = "M23 7l-7 5 7 5V7z M3 5h11a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z",
            ["music"] = "M9 18V5l12-2v13 M6 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6z M18 13a3 3 0 1 0 0 6a3 3 0 1 0 0-6z",
            ["download"] = "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5 M12 15V3",
            ["upload"] = "M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M17 8l-5-5-5 5 M12 3v12",
            ["leave"] = "M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4 M16 17l5-5-5-5 M21 12H9",
            ["clear"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M15 9l-6 6 M9 9l6 6",
            ["open"] = "M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6 M15 3h6v6 M10 14L21 3",
            ["message"] = "M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z",
            ["smile"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M8 14s1.5 2 4 2s4-2 4-2 M9 9h.01 M15 9h.01",
            ["clock"] = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20z M12 6v6l4 2",
            ["monitor"] = "M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M8 21h8 M12 17v4",
            ["mouse"] = "M12 2a7 7 0 0 1 7 7v6a7 7 0 0 1-14 0V9a7 7 0 0 1 7-7z M12 6v4",
            ["eye"] = "M1 12s4-8 11-8s11 8 11 8s-4 8-11 8S1 12 1 12z M12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z",
            ["stop"] = "M6 6h12v12H6z",
            ["sun"] = "M12 8a4 4 0 1 0 0 8a4 4 0 1 0 0-8z M12 2v2 M12 20v2 M4.93 4.93l1.41 1.41 M17.66 17.66l1.41 1.41 M2 12h2 M20 12h2",
        };

        static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>();

        public static Geometry Get(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return null;
            if (Cache.TryGetValue(kind, out var g)) return g;
            Paths.TryGetValue(kind, out var d);
            g = d == null ? null : Geometry.Parse(d);
            Cache[kind] = g;
            return g;
        }
    }
}
