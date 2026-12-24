using System;
using System.Collections.Generic;
using System.Linq;

namespace Hallway
{
    /// The emoji picker's contents. Emoji are only ever inserted from the picker: text like :) or ;-) is never
    /// turned into an emoji, so code, paths and passwords arrive exactly as typed.
    public static class Emoji
    {
        public sealed class Category
        {
            public string Name;
            public string Icon;
            public string[] Items;
        }

        // Space-separated, so sequences such as 👨‍💻 or ❤️ stay in one piece.
        public static readonly Category[] Categories =
        {
            Make("Smileys", "😀",
                "😀 😃 😄 😁 😆 😅 😂 🤣 😊 😇 🙂 🙃 😉 😌 😍 🥰 😘 😗 😙 😚 😋 😛 😝 😜 🤪 🤨 🧐 🤓 😎 🥳 😏 😒 😞 😔 😟 😕 🙁 😣 😖 😫 😩 🥺 " +
                "😢 😭 😤 😠 😡 🤯 😳 🥵 🥶 😱 😨 😰 😥 😓 🤗 🤔 🤭 🤫 🤥 😶 😐 😑 😬 🙄 😯 😦 😧 😮 😲 🥱 😴 🤤 😪 😵 🤐 🥴 🤢 🤮 🤧 😷 🤒 🤕 🤑 🤠 😈 👻 💀 🤖 💩"),
            Make("People", "👍",
                "👍 👎 👌 🤌 🤏 ✌️ 🤞 🤟 🤘 🤙 👈 👉 👆 👇 ☝️ ✋ 🤚 🖐️ 🖖 👋 👏 🙌 👐 🤲 🤝 🙏 ✍️ 💪 ✊ 👊 🤛 🤜 🧠 👀 👂 👃 👄 " +
                "👶 🧒 👦 👧 🧑 👨 👩 🧓 👴 👵 🙋 🙅 🙆 💁 🤷 🤦 🙇 🧑‍💻 👨‍💻 👩‍💻 🧑‍💼 👨‍💼 👩‍💼 🧑‍🔧 🧑‍🏫 🧑‍🍳 🏃 🚶 💃 🕺"),
            Make("Hearts and symbols", "❤️",
                "❤️ 🧡 💛 💚 💙 💜 🖤 🤍 🤎 💔 ❣️ 💕 💞 💓 💗 💖 💘 💝 💯 💢 💥 💫 💦 💨 🔥 ✨ ⭐ 🌟 ⚡ ✅ ☑️ ✔️ ❌ ❎ ❗ ❓ ‼️ ⁉️ ⚠️ 🚫 ♻️ " +
                "➕ ➖ ✖️ ➗ 🆗 🆕 🆒 🔴 🟠 🟡 🟢 🔵 🟣 ⚫ ⚪ 🔺 🔻 🔸 🔹 ▶️ ⏸️ ⏹️ 🔁 🔔 🔕 💤 💬 💭 🗨️"),
            Make("Work", "💼",
                "💼 📁 📂 📄 📃 📑 📊 📈 📉 🗂️ 📅 📆 🗓️ 📇 📋 📌 📍 📎 🖇️ 📏 📐 ✂️ 🗃️ 🗄️ 🗑️ 🔒 🔓 🔑 🔨 🛠️ ⚙️ 🖥️ 💻 ⌨️ 🖱️ 🖨️ " +
                "📱 ☎️ 📞 📠 📧 ✉️ 📨 📩 📤 📥 📦 ✏️ ✒️ 🖊️ 📝 🔍 🔎 💡 🔦 🕐 ⏰ ⏱️ ⏳ ⌛ 💰 💵 💳 🧾 🏷️ 📢 📣 🧮 🔋 🔌"),
            Make("Food and drink", "☕",
                "☕ 🍵 🧃 🥤 🧋 🍺 🍻 🥂 🍷 🍕 🍔 🍟 🌭 🥪 🌮 🌯 🥗 🍝 🍜 🍲 🍛 🍣 🍱 🥟 🍤 🍚 🍙 🍘 🍢 🍡 🍧 🍨 🍦 🥧 🧁 🍰 🎂 " +
                "🍮 🍭 🍬 🍫 🍩 🍪 🍎 🍊 🍋 🍌 🍉 🍇 🍓 🍒 🍑 🥭 🍍 🥝 🍅 🥑 🥕 🌽 🥐 🍞 🧀 🥚 🍳 🥞 🍯 🥜"),
            Make("Nature", "🌸",
                "🐶 🐱 🐭 🐹 🐰 🦊 🐻 🐼 🐨 🐯 🦁 🐮 🐷 🐸 🐵 🐔 🐧 🐦 🐤 🦆 🦅 🦉 🐴 🦄 🐝 🦋 🐌 🐞 🐢 🐍 🐙 🐬 🐳 🐟 " +
                "🌸 🌹 🌻 🌼 🌷 🌱 🌲 🌳 🌴 🌵 🍀 🍁 🍂 ☀️ 🌤️ ⛅ ☁️ 🌧️ ⛈️ ❄️ ☃️ 🌈 🌙 🌍 🌊"),
            Make("Activities and places", "🎉",
                "🎉 🎊 🎈 🎁 🏆 🥇 🥈 🥉 🏅 ⚽ 🏀 🏐 🎾 🏓 🎮 🎯 🎲 🧩 🎵 🎶 🎤 🎧 🎬 📷 🎨 🚗 🚕 🚌 🚲 🛵 ✈️ 🚀 🚢 🚦 " +
                "🏠 🏢 🏥 🏦 🏫 ⛺ 🗺️ 🏁 🚩 🏳️"),
        };

        static Category Make(string name, string icon, string items)
        {
            return new Category { Name = name, Icon = icon, Items = items.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries) };
        }

        // ---------------------------------------------------------------- finding emoji in text

        // Symbols below U+1F000 that show as emoji even without the emoji selector (U+FE0F).
        static readonly HashSet<int> DefaultEmojiBmp = new HashSet<int>(new[]
        {
            0x231A, 0x231B, 0x23E9, 0x23EA, 0x23EB, 0x23EC, 0x23F0, 0x23F3, 0x25FD, 0x25FE, 0x2614, 0x2615, 0x267F, 0x2693, 0x26A1,
            0x26AA, 0x26AB, 0x26BD, 0x26BE, 0x26C4, 0x26C5, 0x26CE, 0x26D4, 0x26EA, 0x26F2, 0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705,
            0x270A, 0x270B, 0x2728, 0x274C, 0x274E, 0x2753, 0x2754, 0x2755, 0x2757, 0x2795, 0x2796, 0x2797, 0x27B0, 0x27BF,
            0x2B1B, 0x2B1C, 0x2B50, 0x2B55
        }.Concat(Enumerable.Range(0x2648, 12)));

        static bool BmpSymbol(int cp)
        {
            return (cp >= 0x2190 && cp <= 0x21FF) || (cp >= 0x2300 && cp <= 0x23FF) || (cp >= 0x25A0 && cp <= 0x27BF) ||
                   (cp >= 0x2900 && cp <= 0x297F) || (cp >= 0x2B00 && cp <= 0x2BFF) || cp == 0x203C || cp == 0x2049 || cp == 0x2122 ||
                   cp == 0x2139 || cp == 0x24C2 || cp == 0x3030 || cp == 0x303D || cp == 0x3297 || cp == 0x3299 || cp == 0xA9 || cp == 0xAE;
        }

        static int CodePointAt(string s, int i, out int len)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { len = 2; return char.ConvertToUtf32(s[i], s[i + 1]); }
            len = 1;
            return s[i];
        }

        /// Length of the emoji starting at i (0 if there's none): the base character plus its variation selector,
        /// skin tone, keycap, tags and any zero-width-joined parts (e.g. 👩‍💻, 👍🏽, 🇮🇷, #️⃣).
        static int EmojiLength(string s, int i)
        {
            int len;
            int cp = CodePointAt(s, i, out len);
            int j = i + len;
            int next = j < s.Length ? s[j] : 0;
            bool isEmoji;
            if ((cp >= '0' && cp <= '9') || cp == '#' || cp == '*')
            {
                // Keycap: 1️⃣ (with or without the selector)
                int k = j;
                if (k < s.Length && s[k] == '️') k++;
                if (k < s.Length && s[k] == '⃣') return k + 1 - i;
                return 0;
            }
            if (cp >= 0x1F000 && cp <= 0x1FAFF) isEmoji = next != 0xFE0E;
            else if (BmpSymbol(cp)) isEmoji = next == 0xFE0F || (DefaultEmojiBmp.Contains(cp) && next != 0xFE0E);
            else return 0;
            if (!isEmoji) return 0;
            bool regional = cp >= 0x1F1E6 && cp <= 0x1F1FF;
            while (j < s.Length)
            {
                int l2;
                int c2 = CodePointAt(s, j, out l2);
                if (c2 == 0xFE0F || c2 == 0x20E3 || (c2 >= 0x1F3FB && c2 <= 0x1F3FF) || (c2 >= 0xE0020 && c2 <= 0xE007F)) { j += l2; continue; }
                if (regional && c2 >= 0x1F1E6 && c2 <= 0x1F1FF) { j += l2; regional = false; continue; }
                if (c2 == 0x200D && j + 1 < s.Length)
                {
                    int l3;
                    int c3 = CodePointAt(s, j + 1, out l3);
                    if ((c3 >= 0x1F000 && c3 <= 0x1FAFF) || BmpSymbol(c3)) { j += 1 + l3; continue; }
                }
                break;
            }
            return j - i;
        }

        public static bool Contains(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 0x2000 || char.IsHighSurrogate(c) || c == 0xA9 || c == 0xAE || c == '#' || c == '*' || (c >= '0' && c <= '9')) && EmojiLength(s, i) > 0) return true;
            }
            return false;
        }

        /// Splits text into plain parts and emoji (Value = true for an emoji).
        public static List<KeyValuePair<string, bool>> Split(string s)
        {
            var parts = new List<KeyValuePair<string, bool>>();
            if (string.IsNullOrEmpty(s)) return parts;
            int start = 0, i = 0;
            while (i < s.Length)
            {
                int n = EmojiLength(s, i);
                if (n > 0)
                {
                    if (i > start) parts.Add(new KeyValuePair<string, bool>(s.Substring(start, i - start), false));
                    parts.Add(new KeyValuePair<string, bool>(s.Substring(i, n), true));
                    i += n;
                    start = i;
                }
                else i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1;
            }
            if (start < s.Length) parts.Add(new KeyValuePair<string, bool>(s.Substring(start), false));
            return parts;
        }

        /// Puts an emoji at the front of the recently used list (kept short).
        public static List<string> Remember(List<string> recent, string emoji)
        {
            var list = (recent ?? new List<string>()).Where(e => e != emoji).ToList();
            list.Insert(0, emoji);
            return list.Take(24).ToList();
        }
    }
}
