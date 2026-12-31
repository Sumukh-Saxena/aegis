using System;
using System.Globalization;

namespace Aegis.Windows
{
    /// <summary>
    /// Epoch-millisecond helpers based on the device's local time zone.
    /// Implementations avoid APIs newer than .NET Framework 4.0 where practical.
    /// </summary>
    public static class TimeUtil
    {
        private static readonly DateTime EpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static long Now()
        {
            return DateTimeToMillis(DateTime.Now);
        }

        public static long DateTimeToMillis(DateTime local)
        {
            DateTime unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            long wallClockMillis = (long)(unspecified - EpochUtc).TotalMilliseconds;
            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(unspecified);
            return wallClockMillis - (long)offset.TotalMilliseconds;
        }

        public static DateTime MillsToLocal(long millis)
        {
            return EpochUtc.AddMilliseconds(millis).ToLocalTime();
        }

        public static long DayStart(DateTime localDate)
        {
            return DateTimeToMillis(localDate.Date);
        }

        public static long StartOfDay(long millis)
        {
            return DayStart(MillsToLocal(millis).Date);
        }

        public static long EndOfDay(long millis)
        {
            return DayStart(MillsToLocal(millis).Date.AddDays(1)) - 1;
        }

        public static DateTime DateOnly(long millis)
        {
            return MillsToLocal(millis).Date;
        }

        public static int IsoWeekday(DateTime date)
        {
            return ((int)date.DayOfWeek + 6) % 7 + 1;
        }

        public static int MinuteOfDay(long millis)
        {
            DateTime local = MillsToLocal(millis);
            return local.Hour * 60 + local.Minute;
        }

        public static string DateKey(DateTime date)
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static string DateKey(long millis)
        {
            return DateKey(MillsToLocal(millis));
        }

        public static string FormatDate(long millis)
        {
            if (millis <= 0) return "";
            return MillsToLocal(millis).ToString("ddd, d MMM yyyy", CultureInfo.InvariantCulture);
        }

        public static string FormatDate(DateTime date)
        {
            return date.ToString("ddd, d MMM yyyy", CultureInfo.InvariantCulture);
        }

        public static string FormatTime(long millis)
        {
            return MillsToLocal(millis).ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        public static string FormatDateTime(long millis)
        {
            if (millis <= 0) return "";
            DateTime local = MillsToLocal(millis);
            return local.ToString("ddd, d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        public static string FormatDayLong(DateTime date)
        {
            return date.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);
        }

        public static string FormatMinuteOfDay(int minute)
        {
            minute = Math.Max(0, Math.Min(1439, minute));
            return (minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        public static double DaysBetween(long fromMillis, long toMillis)
        {
            if (toMillis <= fromMillis) return 0;
            return (toMillis - fromMillis) / 86400000.0;
        }
    }
}
