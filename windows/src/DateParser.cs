using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    /// <summary>
    /// Natural-language date, time and duration parsing. Supports relative dates (today, tomorrow, next week,
    /// weekdays), ISO dates, English month names and explicit times such as 3pm or 15:30.
    /// </summary>
    public static class DateParser
    {
        private static readonly string[] Weekdays = { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" };
        private static readonly Regex TimeRegex = new Regex(@"^(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ampm>am|pm|a\.m\.|p\.m\.)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DurationRegex = new Regex(@"(?<n>\d+(?:\.\d+)?)\s*(?<u>hours?|hrs?|hr|h|minutes?|mins?|min|m)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RelativeRegex = new Regex(@"^(?<base>today|tomorrow|tonight|yesterday)(?:\s+(?:at\s+)?(?<time>.+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NextWeekRegex = new Regex(@"^(?<base>next\s+week)(?:\s+(?:at\s+)?(?<time>.+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex IsoRegex = new Regex(@"^(?<base>(?:on\s+)?\d{4}-\d{1,2}-\d{1,2})(?:\s+(?:at\s+)?(?<time>.+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex WeekdayRegex = new Regex(@"^(?<base>(?:on\s+)?(?:this\s+coming\s+|next\s+|this\s+)?(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday))(?:\s+(?:at\s+)?(?<time>.+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MonthNameRegex = new Regex(@"^(?<base>[A-Za-z]{3,9}\s+\d{1,2}(?:,?\s+\d{4})?|\d{1,2}\s+[A-Za-z]{3,9}(?:,?\s+\d{4})?|\d{1,2}/\d{1,2}(?:/\d{2,4})?)(?:\s+(?:at\s+)?(?<time>.+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool TryParseTime(string value, out int minuteOfDay)
        {
            minuteOfDay = 0;
            string text = Normalize(value);
            if (text.StartsWith("at ", StringComparison.Ordinal)) text = text.Substring(3).Trim();
            if (text == "noon") { minuteOfDay = 12 * 60; return true; }
            if (text == "midnight") { minuteOfDay = 0; return true; }
            Match match = TimeRegex.Match(text);
            if (!match.Success) return false;
            int hour = Int32.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
            bool hasMinute = match.Groups["m"].Success;
            int minute = hasMinute ? Int32.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            string ampm = match.Groups["ampm"].Value.Replace(".", "").ToLowerInvariant();
            if (minute > 59) return false;
            if (ampm.Length > 0)
            {
                if (hour < 1 || hour > 12) return false;
                if (ampm == "pm" && hour != 12) hour += 12;
                if (ampm == "am" && hour == 12) hour = 0;
            }
            else
            {
                if (!hasMinute || hour < 0 || hour > 23) return false;
            }
            minuteOfDay = hour * 60 + minute;
            return true;
        }

        /// <summary>Parses a date (and optional time) expression. Returns epoch milliseconds in local time.</summary>
        public static bool TryParseDateTime(string value, long now, int defaultMinuteOfDay, out long millis, out bool hasExplicitTime)
        {
            return TryParseDateTime(value, now, defaultMinuteOfDay, out millis, out hasExplicitTime, true);
        }

        private static bool TryParseDateTime(string value, long now, int defaultMinuteOfDay, out long millis, out bool hasExplicitTime, bool rollPastYearForward)
        {
            millis = 0;
            hasExplicitTime = false;
            string text = Normalize(value);
            text = Regex.Replace(text, @"^(?:due|by|on)\s+(?=\d{4}-)", "");
            text = Regex.Replace(text, @"^(?:due|by)\s+", "");
            if (text.Length == 0) return false;
            DateTime nowLocal = TimeUtil.MillsToLocal(now);
            DateTime date = nowLocal.Date;
            string baseText = "";
            string timeText = "";
            bool baseIsToday = false;
            bool baseIsTonight = false;
            bool hasYear = false;

            Match match = RelativeRegex.Match(text);
            if (match.Success)
            {
                baseText = match.Groups["base"].Value.ToLowerInvariant();
                timeText = match.Groups["time"].Value;
                if (baseText == "today") { date = nowLocal.Date; baseIsToday = true; }
                else if (baseText == "tonight") { date = nowLocal.Date; baseIsTonight = true; }
                else if (baseText == "yesterday") { date = nowLocal.Date.AddDays(-1); }
                else { date = nowLocal.Date.AddDays(1); }
            }
            else
            {
                match = NextWeekRegex.Match(text);
                if (match.Success)
                {
                    baseText = "next week";
                    timeText = match.Groups["time"].Value;
                    date = nowLocal.Date.AddDays(7);
                }
                else
                {
                    match = IsoRegex.Match(text);
                    if (match.Success)
                    {
                        baseText = match.Groups["base"].Value;
                        timeText = match.Groups["time"].Value;
                        string iso = baseText.StartsWith("on ", StringComparison.Ordinal) ? baseText.Substring(3).Trim() : baseText;
                        DateTime parsedIso;
                        if (!DateTime.TryParseExact(iso, new string[] { "yyyy-M-d", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedIso))
                            return false;
                        date = parsedIso.Date;
                        hasYear = true;
                    }
                    else
                    {
                        match = WeekdayRegex.Match(text);
                        if (match.Success)
                        {
                            baseText = match.Groups["base"].Value.ToLowerInvariant();
                            timeText = match.Groups["time"].Value;
                            string day = baseText.Replace("on ", "").Replace("this coming ", "").Replace("next ", "").Replace("this ", "").Trim();
                            int target = Array.IndexOf(Weekdays, day);
                            if (target < 0) return false;
                            int offset = (target - (int)nowLocal.DayOfWeek + 7) % 7;
                            if (offset == 0 || baseText.StartsWith("next ", StringComparison.Ordinal)) offset += 7;
                            date = nowLocal.Date.AddDays(offset);
                        }
                        else
                        {
                            match = MonthNameRegex.Match(text);
                            if (!match.Success) return false;
                            baseText = match.Groups["base"].Value;
                            timeText = match.Groups["time"].Value;
                            hasYear = Regex.IsMatch(baseText, @"\d{4}");
                            DateTime parsedNatural;
                            if (!DateTime.TryParse(baseText, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsedNatural)
                                && !DateTime.TryParse(baseText, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out parsedNatural))
                                return false;
                            date = parsedNatural.Date;
                            if (rollPastYearForward && !hasYear && date < nowLocal.Date)
                                date = date.AddYears(1);
                        }
                    }
                }
            }

            int minuteOfDay = defaultMinuteOfDay;
            if (!String.IsNullOrWhiteSpace(timeText))
            {
                int parsedMinute;
                if (!TryParseTime(timeText, out parsedMinute))
                    return false;
                minuteOfDay = parsedMinute;
                hasExplicitTime = true;
            }
            if (!hasExplicitTime && baseIsTonight)
                minuteOfDay = Math.Max(minuteOfDay, 20 * 60);

            DateTime candidate = date.AddMinutes(minuteOfDay);
            if (!hasExplicitTime && (baseIsToday || baseIsTonight) && candidate <= nowLocal)
            {
                // "today" with no time and the default time already passed: give a realistic window before midnight.
                DateTime adjusted = baseIsTonight ? nowLocal.AddMinutes(60) : nowLocal.AddMinutes(120);
                DateTime endOfDay = date.AddHours(23).AddMinutes(59);
                if (adjusted > endOfDay) adjusted = endOfDay;
                if (adjusted <= nowLocal) adjusted = endOfDay;
                candidate = adjusted;
            }
            millis = TimeUtil.DateTimeToMillis(candidate);
            return true;
        }

        /// <summary>
        /// Finds a date/time expression at the end of text (up to 6 trailing words) and returns the remaining title.
        /// </summary>
        public static bool ExtractTrailingDate(string text, long now, int defaultMinuteOfDay, out long millis, out string remaining, out bool hasExplicitTime)
        {
            millis = 0;
            remaining = (text ?? "").Trim();
            hasExplicitTime = false;
            if (remaining.Length == 0) return false;
            string[] tokens = remaining.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int max = Math.Min(6, tokens.Length);
            for (int k = max; k >= 1; k--)
            {
                string suffix = String.Join(" ", tokens.Skip(tokens.Length - k).ToArray());
                string rest = String.Join(" ", tokens.Take(tokens.Length - k).ToArray()).Trim();
                if (rest.Length == 0) continue;
                long parsed;
                bool time;
                if (TryParseDateTime(suffix, now, defaultMinuteOfDay, out parsed, out time))
                {
                    millis = parsed;
                    remaining = rest;
                    hasExplicitTime = time;
                    return true;
                }
            }
            return false;
        }

        public static bool TryParseDuration(string value, out int minutes)
        {
            minutes = 0;
            string text = Normalize(value);
            if (text.StartsWith("for ", StringComparison.Ordinal)) text = text.Substring(4).Trim();
            if (text.Length == 0) return false;
            if (text == "half an hour" || text == "half hour") { minutes = 30; return true; }
            if (text == "an hour" || text == "one hour" || text == "a hour") { minutes = 60; return true; }
            if (text == "a minute" || text == "one minute") { minutes = 1; return true; }
            MatchCollection matches = DurationRegex.Matches(text);
            if (matches.Count == 0) return false;
            double total = 0;
            foreach (Match match in matches)
            {
                double number = Double.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
                string unit = match.Groups["u"].Value.ToLowerInvariant();
                if (unit.StartsWith("h")) total += number * 60.0;
                else total += number;
            }
            int rounded = (int)Math.Round(total);
            if (rounded <= 0 || rounded > 24 * 60) return false;
            // Reject expressions with unexpected trailing text such as "30 minutes maybe".
            string leftover = DurationRegex.Replace(text, "").Replace("and", "").Replace(",", "").Trim();
            if (leftover.Length > 0) return false;
            minutes = rounded;
            return true;
        }

        private static string Normalize(string value)
        {
            return Regex.Replace((value ?? "").Trim().ToLowerInvariant(), @"\s+", " ").TrimEnd('.', '!', '?', ',');
        }
    }
}
