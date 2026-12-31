using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows
{
    public sealed class BehavioralInsight
    {
        public BehavioralInsight()
        {
            Id = "";
            Category = "";
            Title = "";
            Detail = "";
            Recommendation = "";
            Evidence = new List<string>();
            Kind = "inference";
            Confidence = "medium";
            ObservationDays = 7;
        }

        public string Id { get; set; }
        public string Category { get; set; }
        public int Severity { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Recommendation { get; set; }
        public List<string> Evidence { get; set; }
        public long GeneratedAt { get; set; }
        /// <summary>fact | inference | confirmed | speculation</summary>
        public string Kind { get; set; }
        /// <summary>low | medium | high</summary>
        public string Confidence { get; set; }
        public int ObservationDays { get; set; }
    }

    /// <summary>
    /// Generic behavioural analysis driven only by the user's own tasks, work logs, activity samples and settings.
    /// Patterns are statistical and adaptive; they never rely on hardcoded courses, projects or timetables.
    /// </summary>
    public static class BehaviorEngine
    {
        private const long DayMs = 86400000L;

        public static List<BehavioralInsight> Analyze(AegisState state, long now)
        {
            SharedSettings settings = state.Settings;
            List<BehavioralInsight> insights = new List<BehavioralInsight>();

            AddOvercommitment(state, now, insights);
            AddNeglect(state, now, insights);
            AddBacklog(state, now, insights);
            AddConcentration(state, now, insights);
            AddRescheduling(state, now, insights);
            AddAvoidance(state, now, insights);
            AddDistraction(state, now, insights);
            AddLateNight(state, now, insights);
            AddUnderestimation(state, now, insights);
            AddFocusStrength(state, now, insights);

            foreach (BehavioralInsight insight in insights)
            {
                if (insight.GeneratedAt <= 0) insight.GeneratedAt = now;
            }
            return insights.OrderByDescending(i => i.Severity).ThenBy(i => i.Category, StringComparer.Ordinal).ToList();
        }

        private static BehavioralInsight NewInsight(string id, string category, int severity, string title, string detail, string recommendation)
        {
            BehavioralInsight insight = new BehavioralInsight();
            insight.Id = id;
            insight.Category = category;
            insight.Severity = Math.Max(1, Math.Min(3, severity));
            insight.Title = title;
            insight.Detail = detail;
            insight.Recommendation = recommendation;
            return insight;
        }

        private static void AddOvercommitment(AegisState state, long now, List<BehavioralInsight> insights)
        {
            List<RiskWarning> warnings = CapacityEngine.DetectOvercommitment(state, now, 7);
            if (warnings.Count == 0) return;
            RiskWarning warning = warnings[0];
            BehavioralInsight insight = NewInsight(
                "overcommitment", "overcommit", warning.Severity, warning.Title, warning.Detail,
                "Reduce, delegate, postpone or drop commitments until due work fits inside free capacity. Keep a buffer instead of planning every minute.");
            insight.Evidence.Add(warning.Detail);
            insights.Add(insight);
        }

        private static void AddNeglect(AegisState state, long now, List<BehavioralInsight> insights)
        {
            List<RiskWarning> warnings = RiskEngine.DetectNeglect(state, now).Where(w => w.Kind == "neglect").ToList();
            if (warnings.Count == 0) return;
            int severity = warnings.Max(w => w.Severity);
            string names = String.Join("; ", warnings.Take(3).Select(w => w.Detail).ToArray());
            BehavioralInsight insight = NewInsight(
                "neglect", "neglect", severity,
                warnings.Count == 1 ? "A project or goal is being neglected" : warnings.Count + " projects or goals are being neglected",
                names + (warnings.Count > 3 ? " And " + (warnings.Count - 3) + " more." : ""),
                "Give each neglected item a small next step (15 to 30 minutes) this week, or deliberately pause or close it so your plan reflects reality.");
            insight.Evidence.AddRange(warnings.Take(5).Select(w => w.Detail));
            insights.Add(insight);
        }

        private static void AddBacklog(AegisState state, long now, List<BehavioralInsight> insights)
        {
            long from = now - 14L * DayMs;
            int created = state.Tasks.Count(t => !t.Deleted && t.CreatedAt >= from && t.CreatedAt <= now);
            int completed = state.Tasks.Count(t => !t.Deleted && t.CompletedAt >= from && t.CompletedAt <= now);
            int open = StateQuery.OpenTasks(state).Count;
            if (created >= 5 && created - completed >= 5 && open >= 5)
            {
                BehavioralInsight insight = NewInsight(
                    "backlog-growth", "backlog", created - completed >= 8 ? 3 : 2,
                    "Open commitments are growing faster than you close them",
                    "In the last 14 days you added " + created + " tasks and completed " + completed + ". You now have " + open + " open tasks.",
                    "Pause new commitments until the open list fits your capacity, or renegotiate deadlines you cannot meet.");
                insight.Evidence.Add("created=" + created + ", completed=" + completed + ", open=" + open);
                insights.Add(insight);
            }
        }

        public static long LoggedWorkMinutes(AegisState state, long from, long to)
        {
            return state.WorkLogs.Where(log => !log.Deleted && EffectiveLogTime(log) >= from && EffectiveLogTime(log) <= to)
                .Sum(log => (long)Math.Max(0, log.Minutes));
        }

        public static Dictionary<string, int> WorkMinutesByProject(AegisState state, long from, long to)
        {
            Dictionary<string, int> byProject = new Dictionary<string, int>();
            Dictionary<string, TaskItem> tasksById = new Dictionary<string, TaskItem>();
            foreach (TaskItem task in state.Tasks)
                if (!String.IsNullOrEmpty(task.Id)) tasksById[task.Id] = task;

            foreach (WorkLog log in state.WorkLogs.Where(l => !l.Deleted))
            {
                long at = EffectiveLogTime(log);
                if (at < from || at > to) continue;
                string projectId = "";
                if (String.Equals(log.EntityType, "project", StringComparison.OrdinalIgnoreCase)) projectId = log.EntityId ?? "";
                else if (String.Equals(log.EntityType, "task", StringComparison.OrdinalIgnoreCase))
                {
                    TaskItem task;
                    if (tasksById.TryGetValue(log.EntityId ?? "", out task)) projectId = task.ProjectId ?? "";
                }
                if (String.IsNullOrEmpty(projectId)) continue;
                if (!byProject.ContainsKey(projectId)) byProject[projectId] = 0;
                byProject[projectId] += Math.Max(0, log.Minutes);
            }
            return byProject;
        }

        private static long EffectiveLogTime(WorkLog log)
        {
            return log.At > 0 ? log.At : log.CreatedAt;
        }

        private static void AddConcentration(AegisState state, long now, List<BehavioralInsight> insights)
        {
            SharedSettings settings = state.Settings;
            long from = now - 14L * DayMs;
            Dictionary<string, int> byProject = WorkMinutesByProject(state, from, now);
            int total = byProject.Values.Sum();
            if (total < 120) return;
            KeyValuePair<string, int> top = byProject.OrderByDescending(p => p.Value).First();
            double share = (double)top.Value / total;
            if (share < settings.ConcentrationThreshold) return;

            List<ProjectItem> active = state.Projects.Where(p => p.IsActive).ToList();
            if (active.Count < 2) return;
            ProjectItem topProject = active.FirstOrDefault(p => p.Id == top.Key);
            List<ProjectItem> others = active.Where(p => p.Id != top.Key).ToList();
            List<TaskItem> openTasks = StateQuery.OpenTasks(state);
            List<string> pressured = others.Where(p => openTasks.Any(t => t.ProjectId == p.Id)).Select(p => p.Title).ToList();
            List<RiskWarning> neglected = RiskEngine.DetectNeglect(state, now)
                .Where(w => w.Kind == "neglect" && w.TargetId != top.Key).ToList();
            if (pressured.Count == 0 && neglected.Count == 0) return;

            string topTitle = topProject != null ? topProject.Title : "one project";
            int severity = share >= 0.75 || neglected.Count >= 2 ? 3 : 2;
            string percent = ((int)Math.Round(share * 100)) + "%";
            string detail = "'" + topTitle + "' received " + percent + " of your logged project work in the last 14 days ("
                + top.Value + " of " + total + " minutes).";
            if (pressured.Count > 0)
                detail += " " + pressured.Count + " other active project(s) still have open tasks: " + String.Join(", ", pressured.Take(3).ToArray()) + ".";
            if (neglected.Count > 0)
                detail += " " + neglected.Count + " other project(s) or goal(s) are neglected.";
            BehavioralInsight insight = NewInsight(
                "project-concentration", "concentration", severity,
                "Work time is concentrated in one project", detail,
                "Before giving more time to '" + topTitle + "', protect blocks this week for the other active commitments, or explicitly pause them.");
            foreach (KeyValuePair<string, int> pair in byProject.OrderByDescending(p => p.Value).Take(5))
            {
                ProjectItem project = state.Projects.FirstOrDefault(p => p.Id == pair.Key);
                insight.Evidence.Add((project != null ? project.Title : pair.Key) + ": " + pair.Value + " min");
            }
            insights.Add(insight);
        }

        private static void AddRescheduling(AegisState state, long now, List<BehavioralInsight> insights)
        {
            SharedSettings settings = state.Settings;
            int threshold = Math.Max(1, settings.RescheduleAlertCount);
            List<TaskItem> tasks = state.Tasks.Where(t => !t.Deleted && t.RescheduleCount > 0).ToList();
            List<TaskItem> repeated = tasks.Where(t => t.RescheduleCount >= threshold).OrderByDescending(t => t.RescheduleCount).ToList();
            int totalReschedules = tasks.Sum(t => t.RescheduleCount);
            if (repeated.Count == 0 && totalReschedules < 3) return;

            int severity = repeated.Count >= 3 || totalReschedules >= 6 ? 3 : 2;
            string detail = repeated.Count == 0
                ? "Open and recent tasks have been rescheduled " + totalReschedules + " times in total."
                : repeated.Count + " task(s) have each been rescheduled at least " + threshold + " times (" + totalReschedules + " reschedules in total): "
                    + String.Join(", ", repeated.Take(3).Select(t => "'" + t.Title + "' (" + t.RescheduleCount + ")").ToArray()) + ".";
            BehavioralInsight insight = NewInsight(
                "repeated-rescheduling", "rescheduling", severity,
                "Tasks keep getting pushed back", detail,
                "A task moved more than once is usually too big, unclear, or not actually important. Define a 15-minute first step, schedule it, or drop it deliberately.");
            foreach (TaskItem task in repeated.Take(5))
                insight.Evidence.Add(task.Title + ": rescheduled " + task.RescheduleCount + " time(s), status " + task.Status);
            insights.Add(insight);
        }

        private static void AddAvoidance(AegisState state, long now, List<BehavioralInsight> insights)
        {
            List<TaskItem> important = StateQuery.OpenTasks(state)
                .Where(t => t.Importance >= 4 && (t.LastWorkedAt == 0 || now - t.LastWorkedAt >= 7L * DayMs) && t.CreatedAt > 0 && now - t.CreatedAt >= 5L * DayMs)
                .OrderByDescending(t => t.Importance)
                .ToList();
            if (important.Count == 0) return;

            long from = now - 7L * DayMs;
            Dictionary<string, TaskItem> tasksById = state.Tasks.ToDictionary(t => t.Id, t => t);
            int lowPriorityMinutes = state.WorkLogs
                .Where(l => !l.Deleted && EffectiveLogTime(l) >= from && EffectiveLogTime(l) <= now && String.Equals(l.EntityType, "task", StringComparison.OrdinalIgnoreCase))
                .Where(l => tasksById.ContainsKey(l.EntityId ?? "") && tasksById[l.EntityId].Importance <= 2)
                .Sum(l => Math.Max(0, l.Minutes));
            if (lowPriorityMinutes < 60) return;

            TaskItem first = important[0];
            int ageDays = (int)TimeUtil.DaysBetween(first.CreatedAt, now);
            int severity = important.Count >= 2 || ageDays >= 10 ? 3 : 2;
            string detail = "'" + first.Title + "'" + (important.Count > 1 ? " and " + (important.Count - 1) + " other important task(s)" : "")
                + " have waited " + ageDays + " day(s) without logged progress, while low-priority tasks received " + lowPriorityMinutes + " minutes in the last 7 days.";
            BehavioralInsight insight = NewInsight(
                "important-work-avoidance", "avoidance", severity,
                "Important work is waiting while low-priority work gets time", detail,
                "Give the most important task a fixed block when your energy is highest, and shrink it to a first step you cannot avoid.");
            foreach (TaskItem task in important.Take(4))
                insight.Evidence.Add(task.Title + ": importance " + task.Importance + ", created " + TimeUtil.FormatDate(task.CreatedAt) + ", last worked " + (task.LastWorkedAt > 0 ? TimeUtil.FormatDate(task.LastWorkedAt) : "never"));
            insights.Add(insight);
        }

        private static void AddDistraction(AegisState state, long now, List<BehavioralInsight> insights)
        {
            SharedSettings settings = state.Settings;
            long from = now - 7L * DayMs;
            List<ActivityRecord> activities = state.Activities.Where(a => !a.Deleted && a.StartedAt >= from && a.StartedAt <= now).ToList();
            int total = activities.Sum(a => Math.Max(0, a.Minutes));
            if (total < 60) return;
            List<ActivityRecord> distractions = activities.Where(a => String.Equals(a.Category, "distraction", StringComparison.OrdinalIgnoreCase)).ToList();
            int distractionMinutes = distractions.Sum(a => Math.Max(0, a.Minutes));
            double ratio = (double)distractionMinutes / total;
            if (distractionMinutes < settings.DistractionAlertMinutes && ratio < settings.DistractionRatioThreshold) return;
            if (ratio < settings.DistractionRatioThreshold && distractionMinutes < settings.DistractionAlertMinutes * 2) return;

            int severity = ratio >= 0.5 ? 3 : (ratio >= 0.3 ? 2 : 1);
            List<string> topApps = distractions.GroupBy(a => a.AppName)
                .Select(g => new { App = g.Key, Minutes = g.Sum(x => x.Minutes) })
                .OrderByDescending(x => x.Minutes).Take(3)
                .Select(x => x.App + " " + x.Minutes + " min").ToList();
            string detail = "Distraction-classified activity was " + ((int)Math.Round(ratio * 100)) + "% of tracked time in the last 7 days ("
                + distractionMinutes + " of " + total + " minutes).";
            if (topApps.Count > 0) detail += " Top: " + String.Join(", ", topApps.ToArray()) + ".";
            BehavioralInsight insight = NewInsight(
                "distraction-share", "distraction", severity,
                "Distracting apps take a large share of tracked time", detail,
                "Put distracting apps out of reach during scheduled task blocks (close them, sign out, or use Android app limits). Review your top distraction after each block.");
            foreach (string app in topApps) insight.Evidence.Add(app);
            insights.Add(insight);
        }

        private static void AddLateNight(AegisState state, long now, List<BehavioralInsight> insights)
        {
            long from = now - 7L * DayMs;
            List<long> timestamps = new List<long>();
            foreach (WorkLog log in state.WorkLogs.Where(l => !l.Deleted))
            {
                long at = EffectiveLogTime(log);
                if (at >= from && at <= now) timestamps.Add(at);
            }
            foreach (ActivityRecord activity in state.Activities.Where(a => !a.Deleted && a.StartedAt >= from && a.StartedAt <= now && a.Minutes > 0))
                timestamps.Add(activity.StartedAt);
            int lateMinutes = 0;
            HashSet<string> nights = new HashSet<string>();
            foreach (long timestamp in timestamps)
            {
                DateTime local = TimeUtil.MillsToLocal(timestamp);
                if (local.Hour >= 23 || local.Hour < 5)
                {
                    nights.Add(local.Hour < 5 ? TimeUtil.DateKey(local.Date) : TimeUtil.DateKey(local.Date.AddDays(1)));
                    WorkLog log = state.WorkLogs.FirstOrDefault(l => EffectiveLogTime(l) == timestamp);
                    if (log != null) lateMinutes += Math.Max(0, log.Minutes);
                    else
                    {
                        ActivityRecord activity = state.Activities.FirstOrDefault(a => a.StartedAt == timestamp);
                        if (activity != null) lateMinutes += Math.Max(0, Math.Min(60, activity.Minutes));
                    }
                }
            }
            if (nights.Count < 2 || lateMinutes < 60) return;
            int severity = nights.Count >= 4 || lateMinutes >= 300 ? 3 : 2;
            BehavioralInsight insight = NewInsight(
                "late-night-load", "late-night", severity,
                "Late-night work pattern",
                nights.Count + " nights in the last 7 days included work or tracked activity between 23:00 and 05:00 (" + lateMinutes + " late minutes in total).",
                "Protect sleep: move late work into an earlier planned block, and plan lighter loads for the day after a short night.");
            insight.Evidence.Add("nights=" + nights.Count + ", lateMinutes=" + lateMinutes);
            insights.Add(insight);
        }

        private static void AddUnderestimation(AegisState state, long now, List<BehavioralInsight> insights)
        {
            AdaptiveProfile profile = AdaptiveEngine.Compute(state, now);
            if (profile.SampleCount < 5 || profile.EstimationRatio < 1.25) return;
            BehavioralInsight insight = NewInsight(
                "systematic-underestimation", "estimation", profile.EstimationRatio >= 1.5 ? 3 : 2,
                "Tasks consistently take longer than estimated",
                "Across " + profile.SampleCount + " completed tasks with logged time, actual duration was ~" + Math.Round(profile.EstimationRatio * 100) + "% of the original estimate.",
                "Add buffer to new estimates or let Aegis apply the conservative ×" + profile.EstimateMultiplier + " adjustment.");
            insight.Kind = "inference";
            insight.Confidence = profile.Confidence;
            insight.ObservationDays = 28;
            insight.Evidence.Add("samples=" + profile.SampleCount + ", medianRatio=" + profile.EstimationRatio);
            insights.Add(insight);
        }

        private static void AddFocusStrength(AegisState state, long now, List<BehavioralInsight> insights)
        {
            long from = now - 7L * DayMs;
            List<ActivityRecord> activities = state.Activities.Where(a => !a.Deleted && a.StartedAt >= from && a.StartedAt <= now).ToList();
            int total = activities.Sum(a => Math.Max(0, a.Minutes));
            if (total < 120) return;
            int focus = activities.Where(a => String.Equals(a.Category, "focus", StringComparison.OrdinalIgnoreCase)).Sum(a => Math.Max(0, a.Minutes));
            double ratio = (double)focus / total;
            if (ratio < 0.6) return;
            BehavioralInsight insight = NewInsight(
                "focus-strength", "positive", 1,
                "Strong focus time",
                ((int)Math.Round(ratio * 100)) + "% of tracked time in the last 7 days was classified as focus (" + focus + " of " + total + " minutes).",
                "Keep protecting the conditions that made this focus possible, and schedule demanding tasks inside these periods.");
            insight.Evidence.Add("focus=" + focus + " min, total=" + total + " min");
            insights.Add(insight);
        }
    }
}
