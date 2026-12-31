using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows
{
    public sealed class AdaptiveProfile
    {
        public AdaptiveProfile()
        {
            Notes = new List<string>();
            DayOfWeekProductivity = new Dictionary<int, double>();
            Confidence = "insufficient";
        }

        /// <summary>Bounded multiplier applied to estimates (0.8 .. 1.6). 1.0 = no adjustment.</summary>
        public double EstimateMultiplier { get; set; }
        /// <summary>Learned conservative daily usable minutes (0 = use manual setting).</summary>
        public int SuggestedDailyCapacityMinutes { get; set; }
        /// <summary>Suggested buffer minutes based on reschedule/interruption rate.</summary>
        public int SuggestedBufferMinutes { get; set; }
        /// <summary>0..1 ratio of completed tasks to scheduled/due tasks over observation window.</summary>
        public double CompletionRate { get; set; }
        /// <summary>Average actual / estimate ratio across completed tasks with logs.</summary>
        public double EstimationRatio { get; set; }
        /// <summary>Number of data points behind the estimate adjustment.</summary>
        public int SampleCount { get; set; }
        /// <summary>insufficient | low | medium | high</summary>
        public string Confidence { get; set; }
        /// <summary>ISO weekday (1..7) -> average completed minutes.</summary>
        public Dictionary<int, double> DayOfWeekProductivity { get; set; }
        public List<string> Notes { get; set; }
        public bool ManualOverrideActive { get; set; }
    }

    /// <summary>
    /// Transparent, conservative, bounded statistical learning from actual completions and work logs.
    /// Never increases working hours automatically above the user's configured capacity and never makes
    /// strong conclusions from small samples.
    /// </summary>
    public static class AdaptiveEngine
    {
        private const long DayMs = 86400000L;
        private const int MinSamplesForLow = 5;
        private const int MinSamplesForMedium = 12;
        private const int MinSamplesForHigh = 25;

        public static AdaptiveProfile Compute(AegisState state, long now)
        {
            AdaptiveProfile profile = new AdaptiveProfile();
            profile.EstimateMultiplier = 1.0;
            profile.EstimationRatio = 1.0;
            profile.SuggestedDailyCapacityMinutes = state.Settings.DailyCapacityMinutes;
            profile.SuggestedBufferMinutes = state.Settings.BufferMinutes;
            profile.ManualOverrideActive = state.Settings.ManualCapacityOverride;

            long from = now - 28L * DayMs;
            List<TaskItem> completed = state.Tasks
                .Where(t => !t.Deleted && t.IsCompleted && t.CompletedAt >= from && t.CompletedAt <= now)
                .ToList();

            // Estimate accuracy from tasks that have both an estimate and logged actual minutes.
            List<double> ratios = new List<double>();
            foreach (TaskItem task in completed)
            {
                int est = task.EstimateMinutes > 0 ? task.EstimateMinutes : 0;
                int actual = task.ActualMinutes;
                if (actual <= 0)
                {
                    actual = state.WorkLogs
                        .Where(l => !l.Deleted && String.Equals(l.EntityType, "task", StringComparison.OrdinalIgnoreCase) && l.EntityId == task.Id)
                        .Sum(l => Math.Max(0, l.Minutes));
                }
                if (est > 0 && actual > 0)
                {
                    double ratio = Math.Max(0.4, Math.Min(3.0, (double)actual / est));
                    ratios.Add(ratio);
                }
            }

            profile.SampleCount = ratios.Count;
            if (ratios.Count >= MinSamplesForHigh) profile.Confidence = "high";
            else if (ratios.Count >= MinSamplesForMedium) profile.Confidence = "medium";
            else if (ratios.Count >= MinSamplesForLow) profile.Confidence = "low";
            else profile.Confidence = "insufficient";

            if (ratios.Count >= MinSamplesForLow)
            {
                // Median is more resilient to single outlier sessions than the mean.
                double median = Median(ratios);
                profile.EstimationRatio = Math.Round(median, 2);
                // Conservative shrinkage toward 1.0 when confidence is low/medium.
                double weight = profile.Confidence == "high" ? 0.75 : (profile.Confidence == "medium" ? 0.5 : 0.3);
                double blended = 1.0 + (median - 1.0) * weight;
                profile.EstimateMultiplier = Math.Round(Math.Max(0.85, Math.Min(1.6, blended)), 2);
                if (median > 1.15)
                    profile.Notes.Add("Tasks with logged work take ~" + Math.Round(median * 100) + "% of their original estimate (median of " + ratios.Count + "). Applying conservative ×" + profile.EstimateMultiplier + " adjustment.");
                else if (median < 0.85)
                    profile.Notes.Add("Tasks finish faster than estimated (~" + Math.Round(median * 100) + "% of estimate, n=" + ratios.Count + ").");
            }
            else
            {
                profile.Notes.Add("Not enough completed tasks with logged time yet (" + ratios.Count + "/" + MinSamplesForLow + " needed) to adjust duration estimates.");
            }

            // Completion rate over past 28 days (completed / (completed + overdue open)).
            int overdueOpen = StateQuery.OpenTasks(state).Count(t => t.DueAt > 0 && t.DueAt < now);
            int denom = completed.Count + overdueOpen;
            profile.CompletionRate = denom > 0 ? Math.Round((double)completed.Count / denom, 2) : 1.0;

            // Day-of-week productivity from work logs.
            Dictionary<int, int> minutesByDay = new Dictionary<int, int>();
            Dictionary<int, HashSet<string>> datesByDay = new Dictionary<int, HashSet<string>>();
            for (int d = 1; d <= 7; d++) { minutesByDay[d] = 0; datesByDay[d] = new HashSet<string>(); }

            foreach (WorkLog log in state.WorkLogs.Where(l => !l.Deleted && l.Minutes > 0))
            {
                long at = log.At > 0 ? log.At : log.CreatedAt;
                if (at < from || at > now) continue;
                DateTime local = TimeUtil.MillsToLocal(at);
                int iso = TimeUtil.IsoWeekday(local.Date);
                minutesByDay[iso] += log.Minutes;
                datesByDay[iso].Add(TimeUtil.DateKey(local.Date));
            }
            for (int d = 1; d <= 7; d++)
            {
                int count = datesByDay[d].Count;
                profile.DayOfWeekProductivity[d] = count > 0 ? Math.Round((double)minutesByDay[d] / count, 1) : 0.0;
            }

            // Conservative capacity learning: never exceed configured DailyCapacityMinutes!
            int totalActiveDays = datesByDay.Values.Sum(s => s.Count);
            if (!profile.ManualOverrideActive && totalActiveDays >= 7)
            {
                double avgWorkday = datesByDay.Where(kv => state.Settings.WorkingDays.Contains(kv.Key))
                    .SelectMany(kv => Enumerable.Repeat(profile.DayOfWeekProductivity[kv.Key], kv.Value.Count))
                    .DefaultIfEmpty(0.0)
                    .Average();
                if (avgWorkday > 0 && avgWorkday < state.Settings.DailyCapacityMinutes * 0.8)
                {
                    int blended = (int)Math.Round(state.Settings.DailyCapacityMinutes * 0.5 + avgWorkday * 0.5);
                    profile.SuggestedDailyCapacityMinutes = Math.Max(60, Math.Min(state.Settings.DailyCapacityMinutes, blended));
                    profile.Notes.Add("Observed average workday output is " + Math.Round(avgWorkday) + " min vs configured " + state.Settings.DailyCapacityMinutes + " min. Suggested realistic cap: " + profile.SuggestedDailyCapacityMinutes + " min.");
                }
            }

            // Buffer suggestion from reschedule frequency.
            int recentReschedules = state.Tasks.Where(t => !t.Deleted && t.UpdatedAt >= from).Sum(t => t.RescheduleCount);
            if (recentReschedules >= 5)
            {
                int bump = Math.Min(30, recentReschedules * 2);
                profile.SuggestedBufferMinutes = Math.Min(60, Math.Max(state.Settings.BufferMinutes, state.Settings.BufferMinutes + bump));
                profile.Notes.Add("Frequent rescheduling (" + recentReschedules + " moves) suggests increasing daily buffer to ~" + profile.SuggestedBufferMinutes + " min.");
            }

            return profile;
        }

        public static int AdjustedEstimate(SharedSettings settings, TaskItem task, AdaptiveProfile profile)
        {
            int raw = StateQuery.RemainingEstimate(settings, task);
            if (settings.ManualCapacityOverride || profile == null || profile.Confidence == "insufficient")
                return raw;
            return Math.Max(5, (int)Math.Round(raw * profile.EstimateMultiplier));
        }

        private static double Median(List<double> values)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            int n = sorted.Count;
            if (n == 0) return 1.0;
            if (n % 2 == 1) return sorted[n / 2];
            return (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
        }
    }
}
