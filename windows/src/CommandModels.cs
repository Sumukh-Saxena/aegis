using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows
{
    public enum CommandIntent
    {
        Unknown,
        Help,
        Pause,
        CreateTask,
        CompleteTask,
        RescheduleTask,
        DeleteTask,
        Forget,
        SetPriority,
        SetEstimate,
        LogProgress,
        CreateProject,
        CompleteProject,
        CreateGoal,
        CompleteGoal,
        CreateEvent,
        Remember,
        Recall,
        Briefing,
        ListTasks,
        Agenda,
        Focus,
        Council,
        Conversation,
        PauseSeries,
        StartFocus,
        TakeBreak
    }

    public sealed class ParsedCommand
    {
        internal bool ReviewProposal { get; set; }
        public ParsedCommand()
        {
            Intent = CommandIntent.Unknown;
            RawText = "";
            Title = "";
            Text = "";
            BriefingKind = "";
            Range = "";
            Query = "";
            MemoryCategory = "";
            ProjectTitle = "";
            GoalTitle = "";
            Recurrence = "";
            Hint = "";
            TargetId = "";
            TargetType = "";
            TargetTitle = "";
            Importance = 3;
            EstimateMinutes = 0;
        }

        public CommandIntent Intent { get; set; }
        public string RawText { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public int Minutes { get; set; }
        public long DueAt { get; set; }
        public long StartAt { get; set; }
        public long EndAt { get; set; }
        public int Importance { get; set; }
        public int EstimateMinutes { get; set; }
        public string ProjectTitle { get; set; }
        public string GoalTitle { get; set; }
        public string Recurrence { get; set; }
        public string BriefingKind { get; set; }
        public string Range { get; set; }
        public string Query { get; set; }
        public string MemoryCategory { get; set; }
        public string Hint { get; set; }
        public string TargetId { get; set; }
        public string TargetType { get; set; }
        public string TargetTitle { get; set; }
        public bool AllDay { get; set; }
    }

    public sealed class CandidateRef
    {
        public CandidateRef()
        {
            Id = "";
            EntityType = "";
            Title = "";
            Detail = "";
        }

        public CandidateRef(string entityType, string id, string title, string detail)
        {
            EntityType = entityType;
            Id = id;
            Title = title;
            Detail = detail;
        }

        public string EntityType { get; set; }
        public string Id { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
    }

    public sealed class CommandOutcome
    {
        internal string TaskId { get; set; }
        public CommandOutcome()
        {
            Message = "";
            Candidates = new List<CandidateRef>();
        }

        public bool Success { get; set; }
        public bool NeedsChoice { get; set; }
        public bool NeedsConfirmation { get; set; }
        public bool StopSpeech { get; set; }
        public string Message { get; set; }
        public ParsedCommand Pending { get; set; }
        public List<CandidateRef> Candidates { get; set; }
        public Briefing Briefing { get; set; }
    }

    public static class RecurrenceRules
    {
        private static readonly string[] DayTokens = { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
        private static readonly string[] DayNames = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

        public static string Normalize(string raw)
        {
            string text = (raw ?? "").Trim().ToLowerInvariant();
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
            if (text.Length == 0) return "";
            if (text == "every day" || text == "daily") return "daily";
            if (text == "every weekday" || text == "weekdays" || text == "every weekdays") return "weekdays";
            if (text == "every week" || text == "weekly") return "weekly";
            if (text == "every month" || text == "monthly") return "monthly";
            // Accept both natural input ("every monday and wednesday") and the canonical stored form ("weekly:MON,WED").
            string tail;
            if (text.StartsWith("every ", StringComparison.Ordinal)) tail = text.Substring(6).Trim();
            else if (text.StartsWith("weekly:", StringComparison.Ordinal)) tail = text.Substring(7).Trim();
            else return "";
            string[] parts = System.Text.RegularExpressions.Regex.Split(tail, @"\s*(?:,|and)\s*");
            List<int> days = new List<int>();
            foreach (string part in parts)
            {
                string token = part.Trim();
                int index = -1;
                for (int i = 0; i < DayTokens.Length; i++)
                {
                    string full = DayNames[i].ToLowerInvariant();
                    if (token == full || token == DayTokens[i].ToLowerInvariant())
                    {
                        index = i;
                        break;
                    }
                }
                if (index < 0) return "";
                if (!days.Contains(index)) days.Add(index);
            }
            if (days.Count == 0) return "";
            days.Sort();
            return "weekly:" + String.Join(",", days.Select(d => DayTokens[d]).ToArray());
        }

        private static int DotNetWeekdayFromToken(string token)
        {
            for (int i = 0; i < DayTokens.Length; i++)
                if (DayTokens[i] == token) return i;
            return -1;
        }

        public static bool IsValid(string rule)
        {
            string r = Normalize(rule);
            return r.Length > 0;
        }

        /// <summary>First future occurrence at the given default minute of day.</summary>
        public static long FirstDue(string rule, long now, int defaultMinuteOfDay)
        {
            string r = Normalize(rule);
            if (r.Length == 0) return 0;
            DateTime nowLocal = TimeUtil.MillsToLocal(now);
            int minute = Math.Max(0, Math.Min(1439, defaultMinuteOfDay));
            if (r == "daily")
            {
                for (int offset = 0; offset <= 2; offset++)
                {
                    DateTime candidate = nowLocal.Date.AddDays(offset).AddMinutes(minute);
                    if (candidate > nowLocal) return TimeUtil.DateTimeToMillis(candidate);
                }
            }
            else if (r == "weekdays")
            {
                for (int offset = 0; offset <= 10; offset++)
                {
                    DateTime date = nowLocal.Date.AddDays(offset);
                    int iso = TimeUtil.IsoWeekday(date);
                    if (iso > 5) continue;
                    DateTime candidate = date.AddMinutes(minute);
                    if (candidate > nowLocal) return TimeUtil.DateTimeToMillis(candidate);
                }
            }
            else if (r == "weekly")
            {
                DateTime candidate = nowLocal.Date.AddMinutes(minute);
                if (candidate <= nowLocal) candidate = candidate.AddDays(7);
                return TimeUtil.DateTimeToMillis(candidate);
            }
            else if (r == "monthly")
            {
                DateTime candidate = nowLocal.Date.AddMinutes(minute);
                if (candidate <= nowLocal) candidate = nowLocal.Date.AddMonths(1).AddMinutes(minute);
                return TimeUtil.DateTimeToMillis(candidate);
            }
            else if (r.StartsWith("weekly:", StringComparison.Ordinal))
            {
                List<int> isoDays = ParseIsoDays(r);
                for (int offset = 0; offset <= 14; offset++)
                {
                    DateTime date = nowLocal.Date.AddDays(offset);
                    if (!isoDays.Contains(TimeUtil.IsoWeekday(date))) continue;
                    DateTime candidate = date.AddMinutes(minute);
                    if (candidate > nowLocal) return TimeUtil.DateTimeToMillis(candidate);
                }
            }
            return 0;
        }

        private static List<int> ParseIsoDays(string rule)
        {
            List<int> isoDays = new List<int>();
            foreach (string token in rule.Substring("weekly:".Length).Split(','))
            {
                int sundayBased = DotNetWeekdayFromToken(token.Trim());
                if (sundayBased < 0) continue;
                int iso = ((sundayBased + 6) % 7) + 1;
                if (!isoDays.Contains(iso)) isoDays.Add(iso);
            }
            return isoDays;
        }

        public static long NextDue(long dueAt, string rule)
        {
            string r = Normalize(rule);
            if (r.Length == 0) return 0;
            long baseMillis = dueAt > 0 ? dueAt : TimeUtil.Now();
            DateTime local = TimeUtil.MillsToLocal(baseMillis);
            int minute = local.Hour * 60 + local.Minute;
            DateTime date = local.Date;
            DateTime next;
            if (r == "daily") next = date.AddDays(1).AddMinutes(minute);
            else if (r == "weekdays")
            {
                next = date.AddDays(1).AddMinutes(minute);
                while (TimeUtil.IsoWeekday(next) > 5) next = next.AddDays(1);
            }
            else if (r == "weekly") next = date.AddDays(7).AddMinutes(minute);
            else if (r == "monthly") next = date.AddMonths(1).AddMinutes(minute);
            else if (r.StartsWith("weekly:", StringComparison.Ordinal))
            {
                List<int> isoDays = ParseIsoDays(r);
                next = date.AddDays(1).AddMinutes(minute);
                int guard = 0;
                while (!isoDays.Contains(TimeUtil.IsoWeekday(next)) && guard++ < 8) next = next.AddDays(1);
            }
            else next = date.AddDays(7).AddMinutes(minute);
            return TimeUtil.DateTimeToMillis(next);
        }

        public static string Describe(string rule)
        {
            string r = Normalize(rule);
            if (r == "daily") return "every day";
            if (r == "weekdays") return "every weekday";
            if (r == "weekly") return "every week";
            if (r == "monthly") return "every month";
            if (r.StartsWith("weekly:", StringComparison.Ordinal))
            {
                List<string> names = new List<string>();
                foreach (string token in r.Substring("weekly:".Length).Split(','))
                {
                    int index = DotNetWeekdayFromToken(token.Trim());
                    if (index >= 0) names.Add(DayNames[index]);
                }
                if (names.Count > 0) return "every " + String.Join(" and ", names.ToArray());
            }
            return "";
        }
    }
}
