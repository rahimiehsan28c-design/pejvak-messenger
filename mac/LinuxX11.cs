using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using SkiaSharp;

namespace Hallway
{
    /// Small set of Xlib calls for Linux X11 (Xorg) desktops: screen capture and idle time.
    /// Every call goes through one lock and one private display connection, separate from Avalonia's.
    static class X11
    {
        const string LibX11 = "libX11.so.6", LibXss = "libXss.so.1", LibXfixes = "libXfixes.so.3";

        [DllImport(LibX11)] static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport(LibX11)] static extern nuint XDefaultRootWindow(IntPtr display);
        [DllImport(LibX11)] static extern int XDefaultScreen(IntPtr display);
        [DllImport(LibX11)] static extern int XDisplayWidth(IntPtr display, int screen);
        [DllImport(LibX11)] static extern int XDisplayHeight(IntPtr display, int screen);
        [DllImport(LibX11)] static extern IntPtr XGetImage(IntPtr display, nuint drawable, int x, int y, uint width, uint height, nuint planeMask, int format);
        [DllImport(LibX11)] static extern int XFree(IntPtr data);
        [DllImport(LibXss)] static extern IntPtr XScreenSaverAllocInfo();
        [DllImport(LibXss)] static extern int XScreenSaverQueryInfo(IntPtr display, nuint drawable, IntPtr info);
        [DllImport(LibXfixes)] static extern IntPtr XFixesGetCursorImage(IntPtr display);

        [StructLayout(LayoutKind.Sequential)]
        struct XImage
        {
            public int width, height, xoffset, format;
            public IntPtr data;
            public int byte_order, bitmap_unit, bitmap_bit_order, bitmap_pad, depth, bytes_per_line, bits_per_pixel;
            public nuint red_mask, green_mask, blue_mask;
            public IntPtr obdata;
        }

        static readonly object gate = new object();
        static IntPtr display;
        static bool noCursor;

        static IntPtr Display()
        {
            if (display == IntPtr.Zero) display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero) throw new InvalidOperationException("Can't open the X display");
            return display;
        }

        public static bool Available
        {
            get
            {
                if (!Platform.X11Session) return false;
                try
                {
                    if (!NativeLibrary.TryLoad(LibX11, out _)) return false;
                    lock (gate) Display();
                    return true;
                }
                catch { return false; }
            }
        }

        public static long IdleMilliseconds()
        {
            lock (gate)
            {
                var d = Display();
                var info = XScreenSaverAllocInfo();
                if (info == IntPtr.Zero) return 0;
                try
                {
                    if (XScreenSaverQueryInfo(d, XDefaultRootWindow(d), info) == 0) return 0;
                    return Marshal.ReadInt64(info, 24); // XScreenSaverInfo.idle (after window, state, kind, til_or_since)
                }
                finally { XFree(info); }
            }
        }

        /// Copies part of the desktop into a new bitmap (null if it couldn't).
        public static SKBitmap Grab(int x, int y, int width, int height, bool cursor)
        {
            lock (gate)
            {
                var d = Display();
                int scr = XDefaultScreen(d);
                int rootW = XDisplayWidth(d, scr), rootH = XDisplayHeight(d, scr);
                // Stay inside the root window: asking for pixels outside it is an X error.
                int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
                int x1 = Math.Min(rootW, x + width), y1 = Math.Min(rootH, y + height);
                if (x1 <= x0 || y1 <= y0) return null;
                var ptr = XGetImage(d, XDefaultRootWindow(d), x0, y0, (uint)(x1 - x0), (uint)(y1 - y0), unchecked((nuint)ulong.MaxValue), 2 /* ZPixmap */);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    var img = Marshal.PtrToStructure<XImage>(ptr);
                    if (img.bits_per_pixel != 32 || img.data == IntPtr.Zero) return null;
                    var bmp = new SKBitmap(new SKImageInfo(img.width, img.height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                    int rowBytes = img.width * 4;
                    var dst = bmp.GetPixels();
                    var row = new byte[rowBytes];
                    for (int r = 0; r < img.height; r++)
                    {
                        Marshal.Copy(img.data + r * img.bytes_per_line, row, 0, rowBytes);
                        Marshal.Copy(row, 0, dst + r * bmp.RowBytes, rowBytes);
                    }
                    if (cursor && !noCursor) DrawCursor(d, bmp, x0, y0);
                    return bmp;
                }
                finally
                {
                    var img = Marshal.PtrToStructure<XImage>(ptr);
                    if (img.data != IntPtr.Zero) XFree(img.data);
                    XFree(ptr);
                }
            }
        }

        /// The mouse pointer, from the XFixes extension (skipped if it isn't installed).
        static void DrawCursor(IntPtr d, SKBitmap target, int originX, int originY)
        {
            IntPtr ci;
            try { ci = XFixesGetCursorImage(d); }
            catch (DllNotFoundException) { noCursor = true; return; }
            catch (EntryPointNotFoundException) { noCursor = true; return; }
            if (ci == IntPtr.Zero) return;
            try
            {
                // XFixesCursorImage: short x, y; ushort width, height, xhot, yhot; ulong serial; ulong* pixels (one ARGB value per ulong)
                int cx = Marshal.ReadInt16(ci, 0), cy = Marshal.ReadInt16(ci, 2);
                int w = (ushort)Marshal.ReadInt16(ci, 4), h = (ushort)Marshal.ReadInt16(ci, 6);
                int hx = (ushort)Marshal.ReadInt16(ci, 8), hy = (ushort)Marshal.ReadInt16(ci, 10);
                var pixels = Marshal.ReadIntPtr(ci, 24);
                if (w <= 0 || h <= 0 || w > 256 || h > 256 || pixels == IntPtr.Zero) return;
                using (var cur = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)))
                {
                    var argb = new int[w * h];
                    for (int i = 0; i < argb.Length; i++) argb[i] = (int)Marshal.ReadInt64(pixels, i * 8);
                    Marshal.Copy(argb, 0, cur.GetPixels(), argb.Length);
                    using (var canvas = new SKCanvas(target))
                        canvas.DrawBitmap(cur, cx - hx - originX, cy - hy - originY);
                }
            }
            finally { XFree(ci); }
        }
    }

    /// Screen sharing from a Linux X11 desktop. (Wayland desktops don't allow this kind of capture.)
    sealed class X11ScreenCapture : IScreenCapture
    {
        readonly Func<IReadOnlyList<Screen>> screens;
        volatile List<PixelRect> rects = new List<PixelRect>();

        public X11ScreenCapture(Func<IReadOnlyList<Screen>> screens) { this.screens = screens; }

        public List<ScreenInfo> Screens()
        {
            var ordered = screens().OrderByDescending(s => s.IsPrimary).ThenBy(s => s.Bounds.X).ToList();
            rects = ordered.Select(s => s.Bounds).ToList();
            var list = new List<ScreenInfo>();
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
            var r = rects;
            if (index < 0 || index >= r.Count) return null;
            var b = r[index];
            using (var bmp = X11.Grab(b.X, b.Y, b.Width, b.Height, cursor))
                return bmp == null ? null : MacScreenCapture.Encode(bmp, maxWidth, quality);
        }
    }
}
