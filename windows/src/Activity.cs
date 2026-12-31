using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Aegis.Windows
{
    public static class ActivityClassifier
    {
        public static string NormalizeCategory(string category)
        {
            string c = (category ?? "").Trim().ToLowerInvariant();
            if (c == "focus" || c == "distraction" || c == "neutral") return c;
            return "neutral";
        }

        /// <summary>First matching rule wins. Matching is a case-insensitive substring test on app name/title.</summary>
        public static string Classify(string appOrTitle, List<ActivityRule> rules)
        {
            string text = (appOrTitle ?? "").ToLowerInvariant();
            if (text.Length == 0 || rules == null) return "neutral";
            foreach (ActivityRule rule in rules)
            {
                if (rule == null || String.IsNullOrWhiteSpace(rule.Pattern)) continue;
                if (text.IndexOf(rule.Pattern.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                    return NormalizeCategory(rule.Category);
            }
            return "neutral";
        }

        public static List<ActivityRule> ParseRules(string text)
        {
            List<ActivityRule> rules = new List<ActivityRule>();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int separator = line.IndexOf('=');
                if (separator <= 0) separator = line.IndexOf(':');
                if (separator <= 0) continue;
                string pattern = line.Substring(0, separator).Trim().ToLowerInvariant();
                string category = NormalizeCategory(line.Substring(separator + 1));
                if (pattern.Length == 0) continue;
                rules.Add(new ActivityRule(pattern, category));
            }
            return rules;
        }

        public static string FormatRules(List<ActivityRule> rules)
        {
            if (rules == null) return "";
            StringBuilder builder = new StringBuilder();
            foreach (ActivityRule rule in rules)
            {
                if (rule == null || String.IsNullOrWhiteSpace(rule.Pattern)) continue;
                if (builder.Length > 0) builder.Append(Environment.NewLine);
                builder.Append(rule.Pattern.Trim().ToLowerInvariant()).Append(" = ").Append(NormalizeCategory(rule.Category));
            }
            return builder.ToString();
        }
    }

    public sealed class AppUsage
    {
        public string AppName { get; set; }
        public string Category { get; set; }
        public int Minutes { get; set; }
    }

    public sealed class ActivitySummary
    {
        public ActivitySummary()
        {
            Apps = new List<AppUsage>();
            DeviceMinutes = new Dictionary<string, int>();
        }

        public int TotalMinutes { get; set; }
        public int FocusMinutes { get; set; }
        public int NeutralMinutes { get; set; }
        public int DistractionMinutes { get; set; }
        public List<AppUsage> Apps { get; set; }
        public Dictionary<string, int> DeviceMinutes { get; set; }
        public double DistractionRatio { get { return TotalMinutes > 0 ? (double)DistractionMinutes / TotalMinutes : 0; } }
    }

    public static class ActivityAnalytics
    {
        public static ActivitySummary Summarize(AegisState state, long fromMillis, long toMillis)
        {
            ActivitySummary summary = new ActivitySummary();
            List<ActivityRecord> records = state.Activities.Where(a => !a.Deleted && a.StartedAt >= fromMillis && a.StartedAt <= toMillis && a.Minutes > 0).ToList();
            summary.TotalMinutes = records.Sum(a => a.Minutes);
            summary.FocusMinutes = records.Where(a => a.Category == "focus").Sum(a => a.Minutes);
            summary.DistractionMinutes = records.Where(a => a.Category == "distraction").Sum(a => a.Minutes);
            summary.NeutralMinutes = records.Where(a => a.Category != "focus" && a.Category != "distraction").Sum(a => a.Minutes);
            summary.Apps = records.GroupBy(a => new { App = String.IsNullOrEmpty(a.AppName) ? "(unknown)" : a.AppName, Category = String.IsNullOrEmpty(a.Category) ? "neutral" : a.Category })
                .Select(g => new AppUsage { AppName = g.Key.App, Category = g.Key.Category, Minutes = g.Sum(x => x.Minutes) })
                .OrderByDescending(a => a.Minutes).ThenBy(a => a.AppName, StringComparer.OrdinalIgnoreCase).ToList();
            summary.DeviceMinutes = records.GroupBy(a => String.IsNullOrEmpty(a.DeviceName) ? "Unknown device" : a.DeviceName)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Minutes));
            return summary;
        }
    }
}
