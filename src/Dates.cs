using System;
using System.Globalization;
using System.Text;

namespace Hallway
{
    /// Dates and times as shown in the app: Persian (solar calendar, Persian names and digits) or Western.
    /// The Persian names are written out here on purpose: Windows' own data for the Persian region gives .NET
    /// Arabic day and month names ("الثلاثاء", "ديسمبر") and the Gregorian calendar.
    public static class Dates
    {
        /// Chosen in Settings; applies to the whole app.
        public static bool Persian;

        /// What the app draws for the Persian half-space (ZWNJ). The Mac and Linux app sets a narrow space here, because
        /// Avalonia puts text around a real ZWNJ in the wrong place.
        public static string HalfSpace = "\u200C";

        static readonly PersianCalendar Solar = new PersianCalendar();
        static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
        // DayOfWeek order: Sunday first.
        static readonly string[] Days = { "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه", "شنبه" };
        static readonly string[] Months =
            { "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند" };

        /// Settings value ("persian", "western" or null = decide by the computer's region) to on/off.
        public static bool IsPersian(string style)
        {
            if (style == "persian") return true;
            if (style == "western") return false;
            return CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "fa";
        }

        /// Separator between days in a chat.
        public static string Day(DateTime d)
        {
            var today = DateTime.Today;
            if (Persian)
            {
                if (d.Date == today) return "امروز";
                if (d.Date == today.AddDays(-1)) return "دیروز";
                return Rtl(Days[(int)d.DayOfWeek] + " " + PersianDate(d, Solar.GetYear(d) != Solar.GetYear(today)));
            }
            if (d.Date == today) return "Today";
            if (d.Date == today.AddDays(-1)) return "Yesterday";
            return d.ToString(d.Year == today.Year ? "dddd, d MMMM" : "d MMMM yyyy", Western);
        }

        /// Next to a message: the time, with the day when it isn't today.
        public static string Time(DateTime d)
        {
            var today = DateTime.Today;
            if (Persian)
            {
                var clock = PersianClock(d);
                if (d.Date == today) return Rtl(clock);
                if (d.Date == today.AddDays(-1)) return Rtl("دیروز " + clock);
                if (d.Date > today.AddDays(-7)) return Rtl(Days[(int)d.DayOfWeek] + " " + clock);
                return Rtl(PersianDate(d, Solar.GetYear(d) != Solar.GetYear(today)) + "، " + clock);
            }
            var time = Clock(d);
            if (d.Date == today) return time;
            if (d.Date == today.AddDays(-1)) return "Yesterday " + time;
            if (d.Date > today.AddDays(-7)) return d.ToString("ddd", Western) + " " + time;
            return d.ToString(d.Year == today.Year ? "d MMM" : "d MMM yyyy", Western) + " " + time;
        }

        /// Only the time (exported chats).
        public static string Clock(DateTime d)
        {
            if (Persian) return Rtl(PersianClock(d));
            return Western == English ? d.ToString(Is24Hour ? "HH:mm" : "h:mm tt", English) : d.ToString("t", Western);
        }

        /// The full date (exported chats).
        public static string Full(DateTime d)
        {
            return Persian ? Rtl(Days[(int)d.DayOfWeek] + " " + PersianDate(d, true)) : d.ToString("dddd, d MMMM yyyy", Western);
        }

        /// "۸ دی ۱۴۰۵", whatever the setting says (the changelog is always Persian).
        public static string PersianDate(DateTime d, bool withYear)
        {
            return PersianDigits(Solar.GetDayOfMonth(d) + " " + Months[Solar.GetMonth(d) - 1] + (withYear ? " " + Solar.GetYear(d) : ""));
        }

        public static string PersianDigits(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c >= '0' && c <= '9' ? (char)('۰' + (c - '0')) : c);
            return sb.ToString();
        }

        static string PersianClock(DateTime d)
        {
            if (Is24Hour) return PersianDigits(d.ToString("HH:mm", CultureInfo.InvariantCulture));
            return PersianDigits(d.ToString("h:mm", CultureInfo.InvariantCulture)) + (d.Hour < 12 ? " ق.ظ" : " ب.ظ");
        }

        /// 12 or 24 hours: as set on this computer.
        static bool Is24Hour { get { return CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.IndexOf('H') >= 0; } }

        /// The computer's own language for Western dates, except where that would bring back another calendar or Arabic names.
        static CultureInfo Western
        {
            get
            {
                var c = CultureInfo.CurrentCulture;
                return c.TextInfo.IsRightToLeft || !(c.Calendar is GregorianCalendar) ? English : c;
            }
        }

        /// Keeps the words in Persian order inside the app's left-to-right lines ("…  ·  edited").
        static string Rtl(string s) { return "\u200F" + s.Replace("\u200C", HalfSpace) + "\u200F"; }
    }
}
