using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Hallway
{
    /// Decodes an animated GIF one frame at a time, so a long one doesn't fill the memory with pictures.
    /// Not thread-safe: one Next() at a time. Made for files from other people: anything odd ends the decoding quietly.
    public sealed class GifPlayer
    {
        /// Bigger files are sent as ordinary files.
        public const long MaxBytes = 10L * 1024 * 1024;
        const int MaxPixels = 4000000, MaxFrames = 5000;

        sealed class Frame
        {
            public int X, Y, W, H, Delay, Disposal, Transparent, Data;
            public bool Interlaced;
            public byte[] Colors; // r, g, b, …
        }

        readonly byte[] data;
        readonly List<Frame> frames = new List<Frame>();
        readonly ushort[] prefix = new ushort[4096];
        readonly byte[] suffix = new byte[4096], stack = new byte[4097];
        byte[] saved;
        int next;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public int FrameCount { get { return frames.Count; } }
        /// The current picture: blue, green, red, alpha for each pixel. Alpha is 0 or 255.
        public byte[] Pixels { get; private set; }

        GifPlayer(byte[] data) { this.data = data; }

        public static GifPlayer Open(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists && fi.Length <= MaxBytes ? Open(File.ReadAllBytes(path)) : null;
            }
            catch { return null; }
        }

        /// Null when it isn't a GIF we can show.
        public static GifPlayer Open(byte[] data)
        {
            int w, h;
            if (data == null || !ReadSize(data, data.Length, out w, out h)) return null;
            var g = new GifPlayer(data) { Width = w, Height = h };
            try { g.Scan(); } catch (IndexOutOfRangeException) { } // cut short: play what's there
            if (g.frames.Count == 0) return null;
            g.Pixels = new byte[w * h * 4];
            return g;
        }

        /// The size from the file's first bytes, without reading the rest.
        public static bool SizeOf(string path, out int w, out int h)
        {
            w = h = 0;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[10];
                    return ReadSize(b, fs.Read(b, 0, 10), out w, out h);
                }
            }
            catch { return false; }
        }

        static bool ReadSize(byte[] b, int length, out int w, out int h)
        {
            w = h = 0;
            if (length < 10 || b[0] != 'G' || b[1] != 'I' || b[2] != 'F' || b[3] != '8' || (b[4] != '7' && b[4] != '9') || b[5] != 'a') return false;
            w = b[6] | b[7] << 8;
            h = b[8] | b[9] << 8;
            return w > 0 && h > 0 && (long)w * h <= MaxPixels;
        }

        void Scan()
        {
            int p = 13;
            byte[] global = null;
            if ((data[10] & 0x80) != 0) global = Colors(ref p, data[10]);
            int delay = 100, disposal = 0, transparent = -1;
            while (frames.Count < MaxFrames)
            {
                int kind = data[p++];
                if (kind == 0x21)
                {
                    int label = data[p++];
                    if (label == 0xF9 && data[p] >= 4)
                    {
                        disposal = data[p + 1] >> 2 & 7;
                        transparent = (data[p + 1] & 1) != 0 ? data[p + 4] : -1;
                        delay = (data[p + 2] | data[p + 3] << 8) * 10;
                        if (delay < 20) delay = 100; // what browsers do with "as fast as possible"
                    }
                    SkipBlocks(ref p);
                }
                else if (kind == 0x2C)
                {
                    var f = new Frame
                    {
                        X = data[p] | data[p + 1] << 8, Y = data[p + 2] | data[p + 3] << 8, W = data[p + 4] | data[p + 5] << 8, H = data[p + 6] | data[p + 7] << 8,
                        Interlaced = (data[p + 8] & 0x40) != 0, Delay = delay, Disposal = disposal, Transparent = transparent
                    };
                    int flags = data[p + 8];
                    p += 9;
                    f.Colors = (flags & 0x80) != 0 ? Colors(ref p, flags) : global;
                    f.Data = p++;
                    if (f.Colors != null && f.W > 0 && f.H > 0 && (long)f.W * f.H <= MaxPixels) frames.Add(f);
                    SkipBlocks(ref p);
                    delay = 100; disposal = 0; transparent = -1;
                }
                else break; // 0x3B: the end
            }
        }

        byte[] Colors(ref int p, int flags)
        {
            var c = new byte[3 << (flags & 7) + 1];
            if (p + c.Length > data.Length) throw new IndexOutOfRangeException();
            Buffer.BlockCopy(data, p, c, 0, c.Length);
            p += c.Length;
            return c;
        }

        void SkipBlocks(ref int p)
        {
            int n;
            while ((n = data[p++]) != 0) p += n;
        }

        /// Draws the next frame into Pixels (after the last one it starts over) and returns how long to show it, in milliseconds.
        public int Next()
        {
            if (next == 0) { Array.Clear(Pixels, 0, Pixels.Length); saved = null; }
            else
            {
                var before = frames[next - 1];
                if (before.Disposal == 2) Clear(before);
                else if (before.Disposal == 3 && saved != null) Buffer.BlockCopy(saved, 0, Pixels, 0, Pixels.Length);
            }
            var f = frames[next];
            if (f.Disposal == 3)
            {
                if (saved == null) saved = new byte[Pixels.Length];
                Buffer.BlockCopy(Pixels, 0, saved, 0, Pixels.Length);
            }
            try { Draw(f); } catch (IndexOutOfRangeException) { } // cut short
            next = (next + 1) % frames.Count;
            return f.Delay;
        }

        void Clear(Frame f)
        {
            int w = Math.Min(f.W, Width - f.X);
            if (w <= 0) return;
            for (int y = f.Y; y < Math.Min(f.Y + f.H, Height); y++) Array.Clear(Pixels, (y * Width + f.X) * 4, w * 4);
        }

        static readonly int[] PassStart = { 0, 4, 2, 1 }, PassStep = { 8, 8, 4, 2 };

        void Draw(Frame f)
        {
            int p = f.Data, min = data[p++];
            if (min < 1 || min > 8) return;
            int clear = 1 << min, end = clear + 1, avail = clear + 2, size = min + 1, old = -1, first = 0, top = 0;
            for (int i = 0; i < clear; i++) suffix[i] = (byte)i;
            int bits = 0, count = 0, block = 0;
            int x = 0, y = 0, pass = 0;
            while (y < f.H)
            {
                while (count < size)
                {
                    if (block == 0 && (block = data[p++]) == 0) return;
                    bits |= data[p++] << count;
                    count += 8;
                    block--;
                }
                int code = bits & (1 << size) - 1;
                bits >>= size;
                count -= size;
                if (code == clear) { size = min + 1; avail = clear + 2; old = -1; continue; }
                if (code == end || code > avail || (old < 0 && code >= clear)) return;
                int now = code;
                if (code == avail) { stack[top++] = (byte)first; code = old; } // a code that's only being defined right now
                while (code >= clear) { stack[top++] = suffix[code]; code = prefix[code]; }
                first = suffix[code];
                stack[top++] = (byte)first;
                if (old >= 0 && avail < 4096)
                {
                    prefix[avail] = (ushort)old;
                    suffix[avail] = (byte)first;
                    avail++;
                    if (avail == 1 << size && size < 12) size++;
                }
                old = now;
                while (top > 0)
                {
                    int c = stack[--top];
                    int px = f.X + x, py = f.Y + y;
                    if (c != f.Transparent && px < Width && py < Height && c * 3 + 2 < f.Colors.Length)
                    {
                        int o = (py * Width + px) * 4;
                        Pixels[o] = f.Colors[c * 3 + 2];
                        Pixels[o + 1] = f.Colors[c * 3 + 1];
                        Pixels[o + 2] = f.Colors[c * 3];
                        Pixels[o + 3] = 255;
                    }
                    if (++x < f.W) continue;
                    x = 0;
                    if (!f.Interlaced) y++;
                    else
                    {
                        y += PassStep[pass];
                        while (y >= f.H && pass < 3) y = PassStart[++pass];
                    }
                    if (y >= f.H) return;
                }
            }
        }
    }

    public sealed class SavedGif
    {
        public string Path, Name;
    }

    /// The GIFs someone keeps, most recently used first. Files are in the data folder under "gifs", named after their
    /// contents, so saving the same one twice doesn't make a copy. GIFs that arrive in chats go to "gifs\received".
    public sealed class GifLibrary
    {
        const string ListFile = "gifs.json";
        const long MaxReceived = 500L * 1024 * 1024;
        readonly Store store;
        readonly string dir;
        readonly List<SavedGif> items = new List<SavedGif>();

        public GifLibrary(Store store)
        {
            this.store = store;
            dir = Path.Combine(store.Dir, "gifs");
            foreach (var d in store.LoadList(ListFile))
            {
                var file = Json.Str(d, "file");
                if (string.IsNullOrEmpty(file) || file != Path.GetFileName(file)) continue;
                var path = Path.Combine(dir, file);
                if (File.Exists(path)) items.Add(new SavedGif { Path = path, Name = Json.Str(d, "name") ?? "GIF.gif" });
            }
        }

        public List<SavedGif> Items { get { return items; } }
        public string ReceivedDir { get { return Path.Combine(dir, "received"); } }

        /// Room for one more GIF that arrives by itself? (Past the limit they ask first, like other files.)
        public bool HasRoom(long size)
        {
            try
            {
                var d = new DirectoryInfo(ReceivedDir);
                return !d.Exists || d.EnumerateFiles().Sum(f => f.Length) + size <= MaxReceived;
            }
            catch { return false; }
        }

        /// Keeps a copy. Returns null, or what's wrong with the file.
        public string Add(string path, string name)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return "That file isn't there any more.";
                if (fi.Length > GifPlayer.MaxBytes) return fi.Name + " is larger than " + Util.FormatSize(GifPlayer.MaxBytes) + ". You can still send it as a file.";
                var data = File.ReadAllBytes(path);
                if (GifPlayer.Open(data) == null) return fi.Name + " isn't a GIF that can be shown.";
                var target = PathFor(data);
                Directory.CreateDirectory(dir);
                if (!File.Exists(target)) File.WriteAllBytes(target, data);
                items.RemoveAll(i => i.Path == target);
                items.Insert(0, new SavedGif { Path = target, Name = Util.SafeFileName(name ?? fi.Name) });
                Save();
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        string PathFor(byte[] data)
        {
            using (var sha = SHA256.Create())
                return Path.Combine(dir, BitConverter.ToString(sha.ComputeHash(data), 0, 16).Replace("-", "").ToLowerInvariant() + ".gif");
        }

        /// The saved copy of this file, or null.
        public SavedGif Find(string path)
        {
            try
            {
                if (new FileInfo(path).Length > GifPlayer.MaxBytes) return null;
                var target = PathFor(File.ReadAllBytes(path));
                return items.FirstOrDefault(i => i.Path == target);
            }
            catch { return null; }
        }

        /// Takes it off the list. The file stays, because messages it was sent in still show it.
        public void Remove(SavedGif g) { if (items.Remove(g)) Save(); }

        public void Used(SavedGif g)
        {
            if (!items.Remove(g)) return;
            items.Insert(0, g);
            Save();
        }

        void Save()
        {
            store.SaveList(ListFile, items.Select(i => new Dictionary<string, object> { { "file", Path.GetFileName(i.Path) }, { "name", i.Name } }));
        }
    }
}
