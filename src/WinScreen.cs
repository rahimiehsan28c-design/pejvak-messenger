using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Hallway
{
    /// Remote control on Windows: the controller's mouse and keys go in through SendInput, like a real mouse and
    /// keyboard. (Windows doesn't let any app press Ctrl+Alt+Del or type into programs running as administrator.)
    sealed class WinScreenInput : IScreenInput
    {
        readonly System.Windows.Threading.Dispatcher ui;
        public WinScreenInput(System.Windows.Threading.Dispatcher ui) { this.ui = ui; }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

        static void Send(INPUT i) { SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT))); }

        public void Mouse(int monitor, double x, double y, string action, int button, int delta)
        {
            if (x >= 0 && y >= 0)
            {
                var b = WinScreenCapture.Bounds(monitor);
                SetCursorPos(b.X + (int)Math.Round(x * (b.Width - 1)), b.Y + (int)Math.Round(y * (b.Height - 1)));
            }
            uint flags = 0, data = 0;
            if (action == "down") flags = button == 1 ? 0x0008u : button == 2 ? 0x0020u : 0x0002u;
            else if (action == "up") flags = button == 1 ? 0x0010u : button == 2 ? 0x0040u : 0x0004u;
            else if (action == "wheel") { flags = 0x0800; data = unchecked((uint)delta); }
            if (flags == 0) return;
            Send(new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags, mouseData = data } } });
        }

        static readonly HashSet<int> Extended = new HashSet<int> { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5, 0x2C };

        public void Key(int vk, bool down)
        {
            uint flags = (down ? 0u : 0x0002u) | (Extended.Contains(vk) ? 0x0001u : 0u);
            Send(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)MapVirtualKey((uint)vk, 0), dwFlags = flags } } });
        }

        public string GetClipboardText()
        {
            try
            {
                return ui.Invoke(() => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null,
                                 System.Windows.Threading.DispatcherPriority.Normal, System.Threading.CancellationToken.None, TimeSpan.FromSeconds(2));
            }
            catch { return null; }
        }

        public void SetClipboardText(string text)
        {
            ui.BeginInvoke(new Action(() => { try { System.Windows.Clipboard.SetText(text); } catch { } }));
        }
    }

    /// Windows screen capture (GDI). The app is per-monitor DPI aware, so bounds are real pixels.
    sealed class WinScreenCapture : IScreenCapture
    {
        static System.Windows.Forms.Screen[] Sorted()
        {
            // Left to right, then top to bottom, so "Screen 1" is the left-most one.
            return System.Windows.Forms.Screen.AllScreens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        }

        public List<ScreenInfo> Screens()
        {
            var list = new List<ScreenInfo>();
            var all = Sorted();
            for (int i = 0; i < all.Length; i++)
                list.Add(new ScreenInfo
                {
                    Index = i, Name = "Screen " + (i + 1), Width = all[i].Bounds.Width, Height = all[i].Bounds.Height, Primary = all[i].Primary
                });
            return list;
        }

        public static Rectangle Bounds(int index)
        {
            var all = Sorted();
            return index >= 0 && index < all.Length ? all[index].Bounds : System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        }

        public byte[] Capture(int index, int maxWidth, int quality, bool cursor)
        {
            var b = Bounds(index);
            using (var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb))
            {
                try
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
                        if (cursor) DrawCursor(g, b);
                    }
                }
                catch (System.ComponentModel.Win32Exception) { return null; } // locked screen or a secure desktop
                if (maxWidth > 0 && b.Width > maxWidth)
                {
                    int h = (int)Math.Round(b.Height * (double)maxWidth / b.Width);
                    using (var small = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb))
                    {
                        using (var g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(bmp, new Rectangle(0, 0, maxWidth, h));
                        }
                        return Jpeg(small, quality);
                    }
                }
                return Jpeg(bmp, quality);
            }
        }

        static ImageCodecInfo jpegCodec;

        static byte[] Jpeg(Bitmap bmp, int quality)
        {
            if (jpegCodec == null) jpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var ps = new EncoderParameters(1))
            using (var ms = new MemoryStream())
            {
                ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                bmp.Save(ms, jpegCodec, ps);
                return ms.ToArray();
            }
        }

        // ---------------------------------------------------------------- mouse pointer

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }

        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHotspot; public int yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }

        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO pci);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static void DrawCursor(Graphics g, Rectangle b)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
            if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
            int hx = 0, hy = 0;
            ICONINFO ii;
            if (GetIconInfo(ci.hCursor, out ii))
            {
                hx = ii.xHotspot;
                hy = ii.yHotspot;
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }
            int x = ci.ptScreenPos.X - hx - b.X, y = ci.ptScreenPos.Y - hy - b.Y;
            if (x < -64 || y < -64 || x > b.Width || y > b.Height) return;
            var hdc = g.GetHdc();
            try { DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3 /* DI_NORMAL */); }
            finally { g.ReleaseHdc(hdc); }
        }
    }
}
