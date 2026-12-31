using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Aegis.Windows
{
    public enum BriefingKind
    {
        Morning,
        Evening,
        Weekly
    }

    public sealed class Briefing
    {
        public BriefingKind Kind { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public string Spoken { get; set; }
        public long GeneratedAt { get; set; }
    }

    public static class BriefingEngine
    {
        public static Briefing Generate(AegisState state, long now, BriefingKind kind)
        {
            switch (kind)
            {
                case BriefingKind.Evening: return GenerateEvening(state, now);
                case BriefingKind.Weekly: return GenerateWeekly(state, now);
                default: return GenerateMorning(state, now);
            }
        }

        public static BriefingKind ResolveAny(AegisState state, long now)
        {
            int hour = TimeUtil.MillsToLocal(now).Hour;
            return hour < 16 ? BriefingKind.Morning : BriefingKind.Evening;
        }

        private static string Greeting(AegisState state, string fallback)
        {
            string name = (state.Settings.UserName ?? "").Trim();
            return name.Length > 0 ? fallback + ", " + name : fallback;
        }

        private static string DueText(long dueAt)
        {
            if (dueAt <= 0) return "no deadline";
            return "due " + TimeUtil.FormatDateTime(dueAt);
        }

        private static void AppendSection(List<string> lines, List<string> speech, string heading, IEnumerable<string> items)
        {
            List<string> list = items.Where(i => !String.IsNullOrWhiteSpace(i)).ToList();
            if (list.Count == 0) return;
            lines.Add("");
            lines.Add(heading);
            foreach (string item in list)
            {
                lines.Add("• " + item);
                speech.Add(CleanForSpeech(item));
            }
        }

        private static string CleanForSpeech(string text)
        {
            return (text ?? "").Replace("•", "").Trim();
        }

        private static Briefing GenerateMorning(AegisState state, long now)
        {
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            Briefing briefing = new Briefing();
            briefing.Kind = BriefingKind.Morning;
            briefing.Title = "Morning briefing";
            briefing.GeneratedAt = now;

            List<string> lines = new List<string>();
            List<string> speech = new List<string>();
            string greeting = Greeting(state, "Good morning") + ". Today is " + TimeUtil.FormatDayLong(today) + ".";
            lines.Add(greeting);
            speech.Add(greeting);

            PlanResult plan = CapacityEngine.BuildPlan(state, now, 3);
            DayPlan todayPlan = plan.Days[0];
            List<string> events = todayPlan.EventSummaries;
            AppendSection(lines, speech, "Today's schedule", events.Count > 0 ? events : new List<string> { "No events are scheduled today." });

            List<string> planItems = todayPlan.Items.Take(5).Select(i =>
                TimeUtil.FormatMinuteOfDay(i.StartMinute) + "–" + TimeUtil.FormatMinuteOfDay(i.EndMinute) + "  " + i.Title
                + " (" + i.Minutes + " min, " + i.PriorityLabel + ")").ToList();
            int unplannedToday = plan.Unscheduled.Where(u => u.DeadlineAtRisk).Sum(u => u.RemainingMinutes);
            StringBuilder planHeading = new StringBuilder();
            planHeading.Append("Today's plan: ").Append(todayPlan.AvailableMinutes).Append(" min available, ")
                .Append(todayPlan.PlannedMinutes).Append(" min allocated");
            if (todayPlan.AvailableMinutes > 0)
                planHeading.Append(" (").Append((int)Math.Round(todayPlan.LoadRatio * 100)).Append("% of capacity)");
            planHeading.Append(".");
            lines.Add("");
            lines.Add(planHeading.ToString());
            speech.Add(planHeading.ToString());
            if (planItems.Count == 0)
            {
                lines.Add("• Nothing is scheduled yet.");
                speech.Add("Nothing is scheduled yet.");
            }
            else
            {
                foreach (string item in planItems)
                {
                    lines.Add("• " + item);
                    speech.Add(CleanForSpeech(item));
                }
            }

            List<TaskItem> open = StateQuery.OpenTasks(state);
            List<string> priorities = open
                .Select(t => new { Task = t, Priority = PriorityEngine.Explain(state, t, now) })
                .OrderByDescending(x => x.Priority.Score)
                .ThenBy(x => x.Task.DueAt > 0 ? x.Task.DueAt : long.MaxValue)
                .Take(3)
                .Select(x => x.Task.Title + " — " + x.Priority.Label + " priority (" + String.Join(", ", x.Priority.Reasons.Take(2).ToArray()) + ")")
                .ToList();
            if (priorities.Count > 0)
                AppendSection(lines, speech, "Top priorities", priorities);

            List<RiskWarning> risks = RiskEngine.DetectAll(state, now, 7);
            List<string> warnings = new List<string>();
            int overdueCount = open.Count(t => t.DueAt > 0 && t.DueAt < now);
            if (overdueCount > 0) warnings.Add(overdueCount + " overdue task(s) need a realistic new date or a small first step.");
            foreach (RiskWarning warning in risks.Where(w => w.Kind == "overcommit" || w.Kind == "neglect").Take(2))
                warnings.Add(warning.Detail);
            if (warnings.Count > 0) AppendSection(lines, speech, "Watch out", warnings);

            FocusSuggestion suggestion = FocusEngine.Suggest(state, now);
            lines.Add("");
            lines.Add(suggestion.Message);
            speech.Add(suggestion.Message);

            briefing.Text = String.Join(Environment.NewLine, lines.ToArray()).Trim();
            briefing.Spoken = String.Join(" ", speech.ToArray());
            return briefing;
        }

        private static Briefing GenerateEvening(AegisState state, long now)
        {
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            long dayStart = TimeUtil.DayStart(today);
            long dayEnd = dayStart + 86400000L - 1;
            Briefing briefing = new Briefing();
            briefing.Kind = BriefingKind.Evening;
            briefing.Title = "Evening review";
            briefing.GeneratedAt = now;

            List<string> lines = new List<string>();
            List<string> speech = new List<string>();
            string greeting = Greeting(state, "Good evening") + ". Here is your evening review for " + TimeUtil.FormatDayLong(today) + ".";
            lines.Add(greeting);
            speech.Add(greeting);

            List<TaskItem> completedToday = state.Tasks.Where(t => !t.Deleted && t.CompletedAt >= dayStart && t.CompletedAt <= dayEnd).ToList();
            AppendSection(lines, speech, "Completed today",
                completedToday.Count > 0
                    ? completedToday.Take(6).Select(t => t.Title).ToList()
                    : new List<string> { "No tasks were marked complete today." });

            List<WorkLog> logsToday = state.WorkLogs.Where(l => !l.Deleted && EffectiveLogTime(l) >= dayStart && EffectiveLogTime(l) <= dayEnd).ToList();
            int minutesToday = logsToday.Sum(l => Math.Max(0, l.Minutes));
            List<string> progress = new List<string>();
            if (minutesToday > 0)
            {
                progress.Add(minutesToday + " minutes logged across " + logsToday.Count + " entr" + (logsToday.Count == 1 ? "y" : "ies") + ".");
                progress.AddRange(logsToday.OrderByDescending(l => l.Minutes).Take(3).Select(l => l.Title + ": " + l.Minutes + " min" + (String.IsNullOrWhiteSpace(l.Note) ? "" : " (" + l.Note + ")")));
            }
            else progress.Add("No progress was logged today.");
            AppendSection(lines, speech, "Progress", progress);

            List<TaskItem> stillDue = StateQuery.OpenTasks(state)
                .Where(t => t.DueAt > 0 && t.DueAt <= dayEnd)
                .OrderBy(t => t.DueAt)
                .ToList();
            List<string> dueItems = stillDue.Count == 0
                ? new List<string> { "Nothing is due today or overdue." }
                : stillDue.Take(4).Select(t => t.Title + " (" + (t.DueAt < now ? "overdue since " + TimeUtil.FormatDateTime(t.DueAt) : "due " + TimeUtil.FormatDateTime(t.DueAt)) + ")").ToList();
            if (stillDue.Count > 4) dueItems.Add("And " + (stillDue.Count - 4) + " more.");
            AppendSection(lines, speech, "Still open from today", dueItems);

            DateTime tomorrow = today.AddDays(1);
            PlanResult plan = CapacityEngine.BuildPlan(state, now, 2);
            DayPlan tomorrowPlan = plan.Days.Count > 1 ? plan.Days[1] : plan.Days[0];
            List<string> tomorrowItems = new List<string>();
            if (tomorrowPlan.EventSummaries.Count > 0)
                tomorrowItems.Add("Events: " + String.Join("; ", tomorrowPlan.EventSummaries.Take(3).ToArray()));
            if (tomorrowPlan.Items.Count > 0)
                tomorrowItems.AddRange(tomorrowPlan.Items.Take(3).Select(i => TimeUtil.FormatMinuteOfDay(i.StartMinute) + "–" + TimeUtil.FormatMinuteOfDay(i.EndMinute) + "  " + i.Title));
            else
                tomorrowItems.Add("Nothing is planned yet.");
            tomorrowItems.Add(tomorrowPlan.AvailableMinutes + " minutes of free capacity.");
            AppendSection(lines, speech, "Tomorrow (" + TimeUtil.FormatDate(tomorrow) + ")", tomorrowItems);

            string reflection = "Before you stop: log what you worked on, and move anything you will not finish to a realistic day.";
            lines.Add("");
            lines.Add(reflection);
            speech.Add(reflection);

            briefing.Text = String.Join(Environment.NewLine, lines.ToArray()).Trim();
            briefing.Spoken = String.Join(" ", speech.ToArray());
            return briefing;
        }

        private static long EffectiveLogTime(WorkLog log)
        {
            return log.At > 0 ? log.At : log.CreatedAt;
        }

        private static Briefing GenerateWeekly(AegisState state, long now)
        {
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            long from = now - 7L * 86400000L;
            Briefing briefing = new Briefing();
            briefing.Kind = BriefingKind.Weekly;
            briefing.Title = "Weekly review";
            briefing.GeneratedAt = now;

            List<string> lines = new List<string>();
            List<string> speech = new List<string>();
            string greeting = Greeting(state, "Weekly review") + " for the week ending " + TimeUtil.FormatDayLong(today) + ".";
            lines.Add(greeting);
            speech.Add(greeting);

            int completed = state.Tasks.Count(t => !t.Deleted && t.CompletedAt >= from && t.CompletedAt <= now);
            int created = state.Tasks.Count(t => !t.Deleted && t.CreatedAt >= from && t.CreatedAt <= now);
            List<WorkLog> logs = state.WorkLogs.Where(l => !l.Deleted && EffectiveLogTime(l) >= from && EffectiveLogTime(l) <= now).ToList();
            int loggedMinutes = logs.Sum(l => Math.Max(0, l.Minutes));
            List<ActivityRecord> activities = state.Activities.Where(a => !a.Deleted && a.StartedAt >= from && a.StartedAt <= now).ToList();
            int trackedMinutes = activities.Sum(a => Math.Max(0, a.Minutes));
            int distractionMinutes = activities.Where(a => String.Equals(a.Category, "distraction", StringComparison.OrdinalIgnoreCase)).Sum(a => Math.Max(0, a.Minutes));
            List<string> summary = new List<string>();
            summary.Add("Tasks: " + completed + " completed, " + created + " added, " + StateQuery.OpenTasks(state).Count + " open.");
            summary.Add("Work logged: " + loggedMinutes + " minutes.");
            if (trackedMinutes > 0)
                summary.Add("Device activity tracked: " + trackedMinutes + " minutes, of which " + distractionMinutes + " minutes were distraction-classified.");
            AppendSection(lines, speech, "Past 7 days", summary);

            Dictionary<string, int> byProject = BehaviorEngine.WorkMinutesByProject(state, from, now);
            List<string> projectLines = new List<string>();
            foreach (KeyValuePair<string, int> pair in byProject.OrderByDescending(p => p.Value).Take(5))
            {
                ProjectItem project = state.Projects.FirstOrDefault(p => p.Id == pair.Key);
                double share = loggedMinutes > 0 ? (double)pair.Value / loggedMinutes : 0;
                projectLines.Add((project != null ? project.Title : "Unknown project") + ": " + pair.Value + " min (" + ((int)Math.Round(share * 100)) + "% of logged work)");
            }
            if (projectLines.Count == 0) projectLines.Add("No project work was logged this week.");
            AppendSection(lines, speech, "Where the work went", projectLines);

            List<BehavioralInsight> insights = BehaviorEngine.Analyze(state, now);
            List<string> insightLines = insights.Take(4).Select(i => i.Title + ": " + i.Detail).ToList();
            if (insightLines.Count == 0) insightLines.Add("Not enough data for behavioural insights yet. Keep adding tasks, logging progress and enabling activity tracking.");
            AppendSection(lines, speech, "Patterns and insights", insightLines);

            PlanResult plan = CapacityEngine.BuildPlan(state, now, 7);
            int eventsCount = state.Events.Count(e => !e.Deleted && e.EndAt >= now && e.StartAt <= now + 7L * 86400000L);
            List<string> nextWeek = new List<string>();
            nextWeek.Add(plan.TotalAvailableMinutes + " minutes of free capacity; " + plan.TotalDueMinutes + " minutes of work due within 7 days.");
            if (plan.TotalAvailableMinutes > 0 && plan.TotalDueMinutes > 0)
                nextWeek.Add("Due load is " + ((int)Math.Round((double)plan.TotalDueMinutes / plan.TotalAvailableMinutes * 100)) + "% of free capacity.");
            nextWeek.Add(eventsCount + " calendar event(s) in the next 7 days.");
            List<TaskItem> top = StateQuery.OpenTasks(state)
                .Select(t => new { Task = t, Priority = PriorityEngine.Explain(state, t, now) })
                .OrderByDescending(x => x.Priority.Score).ThenBy(x => x.Task.DueAt > 0 ? x.Task.DueAt : long.MaxValue)
                .Take(3).Select(x => x.Task).ToList();
            if (top.Count > 0)
                nextWeek.Add("Top priorities: " + String.Join("; ", top.Select(t => t.Title + " (" + DueText(t.DueAt) + ")").ToArray()) + ".");
            int atRisk = plan.Unscheduled.Where(u => u.DeadlineAtRisk).Sum(u => u.RemainingMinutes);
            if (atRisk > 0)
                nextWeek.Add("At least " + atRisk + " minutes of due work does not fit before its deadline.");
            AppendSection(lines, speech, "Next 7 days", nextWeek);

            List<string> carry = new List<string>();
            int overdue = StateQuery.OpenTasks(state).Count(t => t.DueAt > 0 && t.DueAt < now);
            if (overdue > 0) carry.Add(overdue + " overdue task(s) to renegotiate, split, or complete first.");
            int neglected = RiskEngine.DetectNeglect(state, now).Count(w => w.Kind == "neglect");
            if (neglected > 0) carry.Add(neglected + " neglected project(s) or goal(s) need a deliberate decision.");
            if (carry.Count > 0) AppendSection(lines, speech, "Decisions before the new week", carry);

            string intention;
            if (plan.TotalAvailableMinutes > 0 && plan.TotalDueMinutes > plan.TotalAvailableMinutes * state.Settings.OvercommitThreshold)
                intention = "Weekly intention: before adding anything new, reduce or move due work until it fits inside " + plan.TotalAvailableMinutes + " minutes.";
            else if (top.Count > 0)
                intention = "Weekly intention: protect your best focus block for '" + top[0].Title + "' and log progress after every session.";
            else
                intention = "Weekly intention: add your real commitments, then let Aegis build the plan.";
            lines.Add("");
            lines.Add(intention);
            speech.Add(intention);

            briefing.Text = String.Join(Environment.NewLine, lines.ToArray()).Trim();
            briefing.Spoken = String.Join(" ", speech.ToArray());
            return briefing;
        }

        /// <summary>Returns which scheduled briefing (if any) is due now, based on shared schedule and local delivery dates.</summary>
        public static BriefingKind? DueScheduledBriefing(AegisState state, DeviceSettings device, long now)
        {
            SharedSettings settings = state.Settings;
            DateTime local = TimeUtil.MillsToLocal(now);
            string today = TimeUtil.DateKey(local);
            int minute = local.Hour * 60 + local.Minute;
            if (settings.MorningBriefingEnabled && minute >= settings.MorningBriefingMinute && device.LastMorningBriefingDate != today)
                return BriefingKind.Morning;
            if (settings.EveningBriefingEnabled && minute >= settings.EveningBriefingMinute && device.LastEveningBriefingDate != today)
                return BriefingKind.Evening;
            if (settings.WeeklyBriefingEnabled && TimeUtil.IsoWeekday(local.Date) == settings.WeeklyBriefingDay
                && minute >= settings.WeeklyBriefingMinute && device.LastWeeklyBriefingDate != today)
                return BriefingKind.Weekly;
            return null;
        }

        public static void MarkDelivered(DeviceSettings device, BriefingKind kind, long now)
        {
            string today = TimeUtil.DateKey(now);
            if (kind == BriefingKind.Morning) device.LastMorningBriefingDate = today;
            else if (kind == BriefingKind.Evening) device.LastEveningBriefingDate = today;
            else if (kind == BriefingKind.Weekly) device.LastWeeklyBriefingDate = today;
        }
    }
}
