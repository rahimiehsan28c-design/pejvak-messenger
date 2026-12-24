using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Hallway
{
    /// "#RRGGBB" → brush.
    public class HexBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var s = value as string;
            return string.IsNullOrEmpty(s) ? null : new SolidColorBrush(Color.Parse(s));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// true → right-to-left (Persian/Arabic text).
    public class RtlConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// Image file path → small cached bitmap, decoded at the width given as the parameter.
    /// Photo previews in messages, decoded in the background so opening a chat full of photos doesn't freeze the
    /// window. The picture's size is read from its header first (via SkiaSharp), so the layout doesn't jump.
    public class AsyncThumb : AvaloniaObject
    {
        public static readonly AttachedProperty<string> PathProperty = AvaloniaProperty.RegisterAttached<AsyncThumb, Image, string>("Path");
        public static string GetPath(Image i) => i.GetValue(PathProperty);
        public static void SetPath(Image i, string v) => i.SetValue(PathProperty, v);

        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();

        static AsyncThumb()
        {
            PathProperty.Changed.AddClassHandler<Image>((img, e) => Load(img, e.NewValue as string));
        }

        static void Load(Image img, string path)
        {
            img.Source = null;
            img.ClearValue(Layoutable.WidthProperty);
            img.ClearValue(Layoutable.HeightProperty);
            if (string.IsNullOrEmpty(path) || Util.MediaKind(path) != "photo") return;
            lock (cache) if (cache.TryGetValue(path, out var done)) { img.Source = done; return; }
            try
            {
                using (var codec = SkiaSharp.SKCodec.Create(path))
                    if (codec != null && codec.Info.Width > 0 && codec.Info.Height > 0)
                    {
                        double w = codec.Info.Width, h = codec.Info.Height;
                        double scale = Math.Min(1, Math.Min(img.MaxWidth / w, img.MaxHeight / h));
                        if (!double.IsInfinity(scale) && !double.IsNaN(scale)) { img.Width = w * scale; img.Height = h * scale; }
                    }
            }
            catch { }
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    using (var fs = File.OpenRead(path)) return Bitmap.DecodeToWidth(fs, 640, BitmapInterpolationMode.MediumQuality);
                }
                catch { return null; }
            }).ContinueWith(t =>
            {
                var bmp = t.Result;
                if (bmp == null) return;
                lock (cache) { if (cache.Count > 300) cache.Clear(); cache[path] = bmp; }
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (GetPath(img) == path) img.Source = bmp; });
            });
        }
    }

    public class ThumbConverter : IValueConverter
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var path = value as string;
            if (string.IsNullOrEmpty(path) || Util.MediaKind(path) != "photo") return null;
            int width = 320;
            if (parameter is string ps) int.TryParse(ps, out width);
            var key = path + "|" + width;
            if (cache.TryGetValue(key, out var bmp)) return bmp;
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = File.OpenRead(path)) bmp = Bitmap.DecodeToWidth(fs, width, BitmapInterpolationMode.MediumQuality);
            }
            catch { bmp = null; }
            if (cache.Count > 400) cache.Clear();
            cache[key] = bmp;
            return bmp;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
