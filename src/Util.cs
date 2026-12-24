using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Hallway
{
    public static class Brand
    {
        public const string Name = "Pejvak Messenger";
        /// Shown to colleagues next to your IP address (both apps use the same number).
        public const string Version = "1.7.0";
    }

    public static class Json
    {
        // A small JSON reader/writer that works the same on Windows and macOS.
        // Objects become Dictionary<string, object>, arrays List<object>, whole numbers int/long,
        // other numbers double. Plain classes (like Settings) are written/read by their public properties.

        const int MaxDepth = 64;

        public static string Write(object o)
        {
            var sb = new StringBuilder();
            WriteValue(sb, o, 0);
            return sb.ToString();
        }

        public static Dictionary<string, object> Read(string text) { return Parse(text) as Dictionary<string, object>; }

        public static T Read<T>(string text) { return (T)ConvertTo(Parse(text), typeof(T)); }

        static void WriteValue(StringBuilder sb, object v, int depth)
        {
            if (depth > MaxDepth) throw new InvalidOperationException("JSON nested too deeply");
            if (v == null) { sb.Append("null"); return; }
            var s = v as string;
            if (s != null) { WriteString(sb, s); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is char || v is Enum) { WriteString(sb, v.ToString()); return; }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong || v is ushort || v is sbyte)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is decimal) { sb.Append(((decimal)v).ToString(CultureInfo.InvariantCulture)); return; }
            var dict = v as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry e in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, e.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }
            var list = v as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var x in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, x, depth + 1);
                }
                sb.Append(']');
                return;
            }
            sb.Append('{');
            bool f = true;
            foreach (var p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (!f) sb.Append(',');
                f = false;
                WriteString(sb, p.Name);
                sb.Append(':');
                WriteValue(sb, p.GetValue(v, null), depth + 1);
            }
            sb.Append('}');
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        static object Parse(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            var p = new JsonParser(text);
            var v = p.Value(0);
            p.SkipSpace();
            if (!p.AtEnd) throw new FormatException("Unexpected text after JSON value");
            return v;
        }

        static object ConvertTo(object v, Type t)
        {
            if (t == typeof(object)) return v;
            var nt = Nullable.GetUnderlyingType(t);
            if (v == null) return t.IsValueType && nt == null ? Activator.CreateInstance(t) : null;
            if (nt != null) t = nt;
            if (t == typeof(string)) return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (t.IsPrimitive || t == typeof(decimal)) return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
            if (t == typeof(Dictionary<string, object>)) return v as Dictionary<string, object>;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var src = v as IList;
                if (src == null) return null;
                var et = t.GetGenericArguments()[0];
                var list = (IList)Activator.CreateInstance(t);
                foreach (var x in src) list.Add(ConvertTo(x, et));
                return list;
            }
            var d = v as Dictionary<string, object>;
            if (d != null && t.IsClass)
            {
                var o = Activator.CreateInstance(t);
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!p.CanWrite) continue;
                    var key = d.Keys.FirstOrDefault(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase));
                    if (key == null) continue;
                    try { p.SetValue(o, ConvertTo(d[key], p.PropertyType), null); } catch { }
                }
                return o;
            }
            return v;
        }

        sealed class JsonParser
        {
            readonly string s;
            int i;

            public JsonParser(string s) { this.s = s; }
            public bool AtEnd { get { return i >= s.Length; } }

            public void SkipSpace() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

            char Peek()
            {
                if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
                return s[i];
            }

            public object Value(int depth)
            {
                if (depth > MaxDepth) throw new FormatException("JSON nested too deeply");
                SkipSpace();
                char c = Peek();
                switch (c)
                {
                    case '{': return Obj(depth);
                    case '[': return Arr(depth);
                    case '"': return Str();
                    case 't': Word("true"); return true;
                    case 'f': Word("false"); return false;
                    case 'n': Word("null"); return null;
                    default: return Number();
                }
            }

            void Word(string w)
            {
                if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) throw new FormatException("Bad JSON literal");
                i += w.Length;
            }

            Dictionary<string, object> Obj(int depth)
            {
                i++;
                var d = new Dictionary<string, object>();
                SkipSpace();
                if (Peek() == '}') { i++; return d; }
                while (true)
                {
                    SkipSpace();
                    if (Peek() != '"') throw new FormatException("Expected a property name");
                    var k = Str();
                    SkipSpace();
                    if (Peek() != ':') throw new FormatException("Expected ':'");
                    i++;
                    d[k] = Value(depth + 1);
                    SkipSpace();
                    char c = Peek();
                    i++;
                    if (c == ',') continue;
                    if (c == '}') return d;
                    throw new FormatException("Expected ',' or '}'");
                }
            }

            List<object> Arr(int depth)
            {
                i++;
                var l = new List<object>();
                SkipSpace();
                if (Peek() == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(depth + 1));
                    SkipSpace();
                    char c = Peek();
                    i++;
                    if (c == ',') continue;
                    if (c == ']') return l;
                    throw new FormatException("Expected ',' or ']'");
                }
            }

            string Str()
            {
                i++;
                var sb = new StringBuilder();
                while (true)
                {
                    char c = Peek();
                    i++;
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    char e = Peek();
                    i++;
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException("Bad \\u escape");
                            sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            i += 4;
                            break;
                        default: throw new FormatException("Bad escape");
                    }
                }
            }

            object Number()
            {
                int start = i;
                while (i < s.Length && ("+-.eE".IndexOf(s[i]) >= 0 || char.IsDigit(s[i]))) i++;
                var t = s.Substring(start, i - start);
                if (t.Length == 0) throw new FormatException("Unexpected character in JSON");
                if (t.IndexOfAny(new[] { '.', 'e', 'E' }) < 0)
                {
                    long l;
                    if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                        return l >= int.MinValue && l <= int.MaxValue ? (object)(int)l : l;
                }
                return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        public static string Str(IDictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static long Long(IDictionary<string, object> d, string key, long def)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return def; }
        }

        public static bool Bool(IDictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out b) && b;
        }

        public static Dictionary<string, object> Obj(IDictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static IList List(IDictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as IList;
        }
    }

    public abstract class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise(params string[] names)
        {
            var h = PropertyChanged;
            if (h == null) return;
            foreach (var n in names) h(this, new PropertyChangedEventArgs(n));
        }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public static class Util
    {
        static readonly Regex IdRx = new Regex("^[A-Za-z0-9-]{1,64}$");
        static readonly string[] Palette =
        {
            "#0F7B6C", "#2F6FDE", "#B4529A", "#D9730D", "#5B5BD6",
            "#2E8540", "#C2410C", "#0E7490", "#A3346A", "#4D6B1F"
        };
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static bool ValidId(string id) { return id != null && IdRx.IsMatch(id); }
        public static string NewId() { return Guid.NewGuid().ToString("N"); }

        /// Removes control characters, trims and truncates. Returns null for empty input.
        public static string Clean(string s, int max)
        {
            if (s == null) return null;
            var sb = new StringBuilder(Math.Min(s.Length, max));
            foreach (char c in s)
            {
                if (char.IsControl(c)) continue;
                sb.Append(c);
                if (sb.Length >= max) break;
            }
            var r = sb.ToString().Trim();
            return r.Length == 0 ? null : r;
        }

        public static string Initials(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            var parts = name.Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "?";
            string a = StringInfo.GetNextTextElement(parts[0]);
            string b = parts.Length > 1 ? StringInfo.GetNextTextElement(parts[parts.Length - 1]) : "";
            // Persian/Arabic letters would join into one shape; a zero-width non-joiner keeps them apart.
            if (b.Length > 0 && (IsRtl(a) || IsRtl(b))) return a + "‌" + b;
            return (a + b).ToUpperInvariant();
        }

        /// True when the first strong character is right-to-left (Persian, Arabic, Hebrew...).
        public static bool IsRtl(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if (char.IsDigit(c)) continue;
                if ((c >= 0x0590 && c <= 0x08FF) || (c >= 0xFB1D && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF)) return true;
                if (char.IsLetter(c)) return false;
            }
            return false;
        }

        /// Folds text for searching: case, Arabic vs Persian letter forms, ZWNJ, diacritics and digits.
        public static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                char c = ch;
                if (c == '‌' || c == '‍' || c == '‎' || c == '‏' || c == 'ـ') continue;
                if (c >= 'ً' && c <= 'ْ') continue;
                if (c == 'ي' || c == 'ى') c = 'ی';
                else if (c == 'ك') c = 'ک';
                else if (c == 'ة') c = 'ه';
                else if (c == 'أ' || c == 'إ') c = 'ا';
                else if (c >= '۰' && c <= '۹') c = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩') c = (char)('0' + (c - '٠'));
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        static readonly HashSet<string> PhotoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".jfif" };
        static readonly HashSet<string> VideoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".webm", ".m4v", ".3gp" };
        static readonly HashSet<string> AudioExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".flac", ".wma", ".opus", ".amr" };

        /// photo | video | audio | doc
        public static string MediaKind(string fileName)
        {
            var ext = Path.GetExtension(fileName ?? "");
            if (PhotoExt.Contains(ext)) return "photo";
            if (VideoExt.Contains(ext)) return "video";
            if (AudioExt.Contains(ext)) return "audio";
            return "doc";
        }

        static readonly Regex LinkRx = new Regex(@"\b(?:https?://|www\.)[^\s<>""']+", RegexOptions.IgnoreCase);

        public static List<string> FindLinks(string text)
        {
            var r = new List<string>();
            if (string.IsNullOrEmpty(text)) return r;
            foreach (Match m in LinkRx.Matches(text))
            {
                var link = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '،', '؛');
                if (link.Length > 7) r.Add(link);
            }
            return r;
        }

        static uint ToUInt(IPAddress a)
        {
            var b = a.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        static IPAddress FromUInt(uint v)
        {
            return new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        }

        public static bool TryParseIPv4(string s, out IPAddress ip)
        {
            ip = null;
            if (s == null || s.Count(c => c == '.') != 3) return false;
            return IPAddress.TryParse(s.Trim(), out ip) && ip.AddressFamily == AddressFamily.InterNetwork;
        }

        /// Expands "192.168.2.0/24", "10.0.0.5-10.0.0.40" or "10.0.0.5-40" into host addresses
        /// (at most 1024). Returns null if the text isn't a range.
        public static List<IPAddress> ExpandRange(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            uint first, last;
            IPAddress a, b;
            int slash = s.IndexOf('/'), dash = s.IndexOf('-');
            if (slash > 0)
            {
                int bits;
                if (!TryParseIPv4(s.Substring(0, slash), out a) || !int.TryParse(s.Substring(slash + 1), out bits) || bits < 22 || bits > 32) return null;
                uint mask = bits == 0 ? 0 : uint.MaxValue << (32 - bits);
                uint net = ToUInt(a) & mask;
                first = net; last = net | ~mask;
                if (bits <= 30) { first++; last--; } // skip network and broadcast addresses
            }
            else if (dash > 0)
            {
                if (!TryParseIPv4(s.Substring(0, dash), out a)) return null;
                var rest = s.Substring(dash + 1).Trim();
                int lastOctet;
                if (TryParseIPv4(rest, out b)) last = ToUInt(b);
                else if (int.TryParse(rest, out lastOctet) && lastOctet >= 0 && lastOctet <= 255) last = (ToUInt(a) & 0xFFFFFF00) | (uint)lastOctet;
                else return null;
                first = ToUInt(a);
                if (last < first || last - first >= 1024) return null;
            }
            else return null;
            var r = new List<IPAddress>();
            for (uint v = first; v <= last && r.Count < 1024; v++)
            {
                r.Add(FromUInt(v));
                if (v == uint.MaxValue) break;
            }
            return r;
        }

        /// A single IPv4 address or a range accepted by ExpandRange.
        public static bool IsValidTarget(string s)
        {
            IPAddress ip;
            return TryParseIPv4(s, out ip) || ExpandRange(s) != null;
        }

        public static string ShortHash(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").Substring(0, 16).ToLowerInvariant();
        }

        /// JPEG or PNG, judged by the first bytes.
        public static bool LooksLikeImage(byte[] d)
        {
            if (d == null || d.Length < 8) return false;
            if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return true;
            return d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47;
        }

        public static string FormatDay(DateTime local)
        {
            var today = DateTime.Today;
            if (local.Date == today) return "Today";
            if (local.Date == today.AddDays(-1)) return "Yesterday";
            return local.ToString(local.Year == today.Year ? "dddd, d MMMM" : "d MMMM yyyy", CultureInfo.CurrentCulture);
        }

        public static string AvatarColor(string id)
        {
            uint h = 2166136261;
            foreach (char c in id ?? "") { h ^= c; h *= 16777619; }
            return Palette[h % Palette.Length];
        }

        public static string StatusColor(string status)
        {
            switch (status)
            {
                case "available": return "#2FB67C";
                case "away": return "#F2A93B";
                case "busy": return "#E5484D";
                default: return "#9AA0A6";
            }
        }

        public static string StatusLabel(string status)
        {
            switch (status)
            {
                case "available": return "Available";
                case "away": return "Away";
                case "busy": return "Busy";
                default: return "Offline";
            }
        }

        public static long UnixMs(DateTime utc) { return (long)(utc.ToUniversalTime() - Epoch).TotalMilliseconds; }
        public static DateTime FromUnixMs(long ms)
        {
            try { return Epoch.AddMilliseconds(ms); }
            catch { return Epoch; }
        }

        public static string FormatSize(long b)
        {
            if (b < 1024) return b + " B";
            double k = b / 1024.0;
            if (k < 1024) return k.ToString("0") + " KB";
            double m = k / 1024.0;
            if (m < 1024) return m.ToString(m < 10 ? "0.0" : "0") + " MB";
            return (m / 1024.0).ToString("0.00") + " GB";
        }

        public static string FormatTime(DateTime local)
        {
            var time = local.ToString("t", CultureInfo.CurrentCulture);
            var today = DateTime.Today;
            if (local.Date == today) return time;
            if (local.Date == today.AddDays(-1)) return "Yesterday " + time;
            if (local.Date > today.AddDays(-7)) return local.ToString("ddd", CultureInfo.CurrentCulture) + " " + time;
            return local.ToString("d MMM", CultureInfo.CurrentCulture) + " " + time;
        }

        /// True on Windows; false on macOS (and Linux).
        public static readonly bool IsWindows = Path.DirectorySeparatorChar == '\\';

        // Characters not allowed in file names on Windows; used everywhere so names work on both systems.
        const string BadNameChars = "<>:\"/\\|?*";

        public static string SafeFileName(string name)
        {
            name = Clean(name, 200) ?? "file";
            name = name.Replace('\\', '/').TrimEnd('/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            var sb = new StringBuilder();
            foreach (char c in name) sb.Append(c < 0x20 || BadNameChars.IndexOf(c) >= 0 ? '_' : c);
            name = sb.ToString().Trim(' ', '.');
            if (name.Length == 0) name = "file";
            var stem = Path.GetFileNameWithoutExtension(name);
            if (Reserved.Contains(stem)) name = "_" + name;
            return name;
        }

        public static string UniquePath(string dir, string fileName)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            var path = Path.Combine(dir, fileName);
            for (int i = 1; File.Exists(path) || File.Exists(path + ".part"); i++)
                path = Path.Combine(dir, stem + " (" + i + ")" + ext);
            return path;
        }

        public static string UniqueDir(string parent, string name)
        {
            name = SafeFileName(name);
            var path = Path.Combine(parent, name);
            for (int i = 1; Directory.Exists(path) || File.Exists(path); i++)
                path = Path.Combine(parent, name + " (" + i + ")");
            return path;
        }

        static readonly HashSet<string> RiskyExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".ps1", ".vbs", ".vbe", ".js", ".jse",
            ".wsf", ".hta", ".lnk", ".pif", ".reg", ".cpl", ".jar", ".msc", ".appref-ms",
            ".app", ".command", ".pkg", ".dmg", ".sh", ".scpt", ".workflow"   // macOS
        };
        public static bool IsRisky(string path) { return path != null && RiskyExt.Contains(Path.GetExtension(path)); }

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        /// Set by the Mac app (Windows uses GetLastInputInfo).
        public static Func<double> IdleProvider;

        public static double IdleSeconds()
        {
            if (IdleProvider != null)
            {
                try { return IdleProvider(); } catch { return 0; }
            }
            if (!IsWindows) return 0;
            try
            {
                var l = new LASTINPUTINFO();
                l.cbSize = (uint)Marshal.SizeOf(l);
                if (!GetLastInputInfo(ref l)) return 0;
                return unchecked((uint)Environment.TickCount - l.dwTime) / 1000.0;
            }
            catch { return 0; }
        }

        [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserNameEx(int format, StringBuilder name, ref uint size);

        public static string DefaultDisplayName()
        {
            try
            {
                if (IsWindows)
                {
                    var sb = new StringBuilder(256);
                    uint size = 256;
                    if (GetUserNameEx(3 /* NameDisplay */, sb, ref size))
                    {
                        var s = Clean(sb.ToString(), 64);
                        if (!string.IsNullOrEmpty(s)) return s;
                    }
                }
                else
                {
                    // macOS: the account's full name.
                    var psi = new System.Diagnostics.ProcessStartInfo("id", "-F")
                    {
                        RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
                    };
                    using (var p = System.Diagnostics.Process.Start(psi))
                    {
                        var s = Clean(p.StandardOutput.ReadToEnd(), 64);
                        p.WaitForExit(2000);
                        if (!string.IsNullOrEmpty(s)) return s;
                    }
                }
            }
            catch { }
            var u = Environment.UserName ?? "";
            return u.Length > 0 ? char.ToUpper(u[0]) + u.Substring(1) : "User";
        }
    }
}
