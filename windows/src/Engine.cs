using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aegis.Windows
{
    public static class StateQuery
    {
        public static List<TaskItem> OpenTasks(AegisState state)
        {
            return state.Tasks.Where(t => t.IsOpen).ToList();
        }

        public static int EffectiveEstimate(SharedSettings settings, TaskItem task)
        {
            if (task.EstimateMinutes > 0) return task.EstimateMinutes;
            return Math.Max(5, settings.DefaultTaskMinutes);
        }

        public static string ProjectTitle(AegisState state, string projectId)
        {
            ProjectItem project = state.FindProject(projectId);
            return project == null ? "" : project.Title;
        }

        public static int ClampImportance(int value)
        {
            return Math.Max(1, Math.Min(5, value));
        }
    }

    public sealed class PriorityBreakdown
    {
        public PriorityBreakdown()
        {
            Reasons = new List<string>();
            Label = "Low";
        }

        public double Score { get; set; }
        public string Label { get; set; }
        public List<string> Reasons { get; set; }
    }

    public static class PriorityEngine
    {
        public static double Score(AegisState state, TaskItem task, long now)
        {
            return Explain(state, task, now).Score;
        }

        public static PriorityBreakdown Explain(AegisState state, TaskItem task, long now)
        {
            PriorityBreakdown result = new PriorityBreakdown();
            if (task == null || !task.IsOpen)
            {
                result.Label = "Done";
                result.Reasons.Add("Task is closed");
                return result;
            }

            SharedSettings settings = state.Settings;
            double score = StateQuery.ClampImportance(task.Importance) * 12.0;
            result.Reasons.Add("importance " + StateQuery.ClampImportance(task.Importance) + "/5");

            if (task.DueAt > 0)
            {
                if (task.DueAt <= now)
                {
                    double overdueDays = TimeUtil.DaysBetween(task.DueAt, now);
                    score += 45.0 + Math.Min(20.0, overdueDays * 4.0);
                    result.Reasons.Add(overdueDays >= 1.0 ? "overdue by " + ((int)overdueDays) + " day(s)" : "due now");
                }
                else
                {
                    double hours = (task.DueAt - now) / 3600000.0;
                    double days = hours / 24.0;
                    if (hours <= 24.0) { score += 35.0; result.Reasons.Add("due within 24 hours"); }
                    else if (hours <= 72.0) { score += 25.0; result.Reasons.Add("due within 3 days"); }
                    else if (days <= 7.0) { score += 15.0; result.Reasons.Add("due within 7 days"); }
                    else if (days <= 14.0) { score += 6.0; result.Reasons.Add("due within 14 days"); }
                }
            }

            ProjectItem project = state.FindProject(task.ProjectId);
            if (project != null)
            {
                int projectImportance = StateQuery.ClampImportance(project.Importance);
                score += projectImportance * 3.0;
                result.Reasons.Add("project '" + project.Title + "' importance " + projectImportance + "/5");
                if (project.Deadline > 0 && project.Deadline <= now + 7L * 86400000L)
                {
                    score += 4.0;
                    result.Reasons.Add("project deadline is near");
                }
            }
            GoalItem goal = state.FindGoal(task.GoalId);
            if (goal == null && project != null) goal = state.FindGoal(project.GoalId);
            if (goal != null)
            {
                int goalImportance = StateQuery.ClampImportance(goal.Importance);
                score += goalImportance * 2.0;
                result.Reasons.Add("goal '" + goal.Title + "' importance " + goalImportance + "/5");
            }

            int estimate = StateQuery.EffectiveEstimate(settings, task);
            if (task.EstimateMinutes > 0 && estimate <= 15)
            {
                score += 2.0;
                result.Reasons.Add("quick win (" + estimate + " min)");
            }

            long lastTouch = task.LastWorkedAt > 0 ? task.LastWorkedAt : task.CreatedAt;
            if (lastTouch > 0)
            {
                double idleDays = TimeUtil.DaysBetween(lastTouch, now);
                if (idleDays >= 3.0)
                {
                    double boost = Math.Min(10.0, idleDays);
                    score += boost;
                    result.Reasons.Add("untouched for " + ((int)idleDays) + " day(s)");
                }
            }

            if (task.Tags != null)
            {
                foreach (string tag in task.Tags)
                {
                    if (String.Equals(tag, "urgent", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10.0;
                        result.Reasons.Add("tagged urgent");
                        break;
                    }
                }
            }

            result.Score = Math.Round(score, 2);
            if (score >= 85.0) result.Label = "Critical";
            else if (score >= 60.0) result.Label = "High";
            else if (score >= 36.0) result.Label = "Medium";
            else result.Label = "Low";
            return result;
        }
    }

    public sealed class MinuteRange
    {
        public MinuteRange(int start, int end)
        {
            Start = start;
            End = end;
        }

        public int Start { get; set; }
        public int End { get; set; }
    }

    public sealed class DayAvailability
    {
        public DayAvailability()
        {
            FreeIntervals = new List<MinuteRange>();
            EventSummaries = new List<string>();
        }

        public DateTime Date { get; set; }
        public bool WorkingDay { get; set; }
        public int CapacityMinutes { get; set; }
        public int EventMinutes { get; set; }
        public int AvailableMinutes { get; set; }
        public int WindowStartMinute { get; set; }
        public int WindowEndMinute { get; set; }
        public List<MinuteRange> FreeIntervals { get; set; }
        public List<string> EventSummaries { get; set; }
    }

    public sealed class PlanItem
    {
        public string TaskId { get; set; }
        public string Title { get; set; }
        public string DateKey { get; set; }
        public int DayOffset { get; set; }
        public int StartMinute { get; set; }
        public int EndMinute { get; set; }
        public int Minutes { get; set; }
        public string ProjectId { get; set; }
        public double PriorityScore { get; set; }
        public string PriorityLabel { get; set; }
    }

    public sealed class DayPlan
    {
        public DayPlan()
        {
            Items = new List<PlanItem>();
            EventSummaries = new List<string>();
        }

        public DateTime Date { get; set; }
        public string DateKey { get; set; }
        public int CapacityMinutes { get; set; }
        public int EventMinutes { get; set; }
        public int AvailableMinutes { get; set; }
        public int PlannedMinutes { get; set; }
        public double LoadRatio { get; set; }
        public List<PlanItem> Items { get; set; }
        public List<string> EventSummaries { get; set; }
    }

    public sealed class UnscheduledTask
    {
        public string TaskId { get; set; }
        public string Title { get; set; }
        public int RemainingMinutes { get; set; }
        public long DueAt { get; set; }
        public string Reason { get; set; }
        public bool DeadlineAtRisk { get; set; }
    }

    public sealed class PlanResult
    {
        public PlanResult()
        {
            Days = new List<DayPlan>();
            Unscheduled = new List<UnscheduledTask>();
        }

        public List<DayPlan> Days { get; set; }
        public List<UnscheduledTask> Unscheduled { get; set; }
        public int TotalAvailableMinutes { get; set; }
        public int TotalPlannedMinutes { get; set; }
        public int TotalDueMinutes { get; set; }
    }

    public sealed class RiskWarning
    {
        public RiskWarning()
        {
            Kind = "";
            TargetId = "";
            Title = "";
            Detail = "";
        }

        public string Kind { get; set; }
        public int Severity { get; set; }
        public string TargetId { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Deterministic capacity estimation, scheduling and overcommitment analysis. All values come from
    /// the user's own tasks, events and capacity settings; nothing about a particular timetable is hardcoded.
    /// </summary>
    public static class CapacityEngine
    {
        public static DayAvailability GetDayAvailability(AegisState state, DateTime date, long now)
        {
            SharedSettings settings = state.Settings;
            DateTime nowLocal = TimeUtil.MillsToLocal(now);
            DayAvailability availability = new DayAvailability();
            availability.Date = date.Date;
            availability.WorkingDay = settings.WorkingDays.Contains(TimeUtil.IsoWeekday(date));
            availability.CapacityMinutes = availability.WorkingDay ? settings.DailyCapacityMinutes : settings.WeekendCapacityMinutes;
            availability.WindowStartMinute = Math.Max(0, Math.Min(1440, settings.WorkdayStartMinute));
            availability.WindowEndMinute = Math.Max(availability.WindowStartMinute, Math.Min(1440, settings.WorkdayEndMinute));

            if (date.Date < nowLocal.Date)
            {
                availability.AvailableMinutes = 0;
                return availability;
            }
            if (date.Date == nowLocal.Date)
            {
                int currentMinute = nowLocal.Hour * 60 + nowLocal.Minute;
                int roundedUp = ((currentMinute + 4) / 5) * 5;
                availability.WindowStartMinute = Math.Max(availability.WindowStartMinute, roundedUp);
            }

            List<MinuteRange> busy = new List<MinuteRange>();
            long dayStartMs = TimeUtil.DayStart(date);
            long dayEndMs = dayStartMs + 86400000L;

            foreach (CalendarEvent item in state.Events.Where(e => !e.Deleted && e.Busy && !e.AllDay && e.EndAt > e.StartAt))
            {
                if (item.EndAt <= dayStartMs + availability.WindowStartMinute * 60000L || item.StartAt >= dayStartMs + availability.WindowEndMinute * 60000L)
                    continue;
                int startMinute = (int)Math.Floor((item.StartAt - dayStartMs) / 60000.0);
                int endMinute = (int)Math.Ceiling((item.EndAt - dayStartMs) / 60000.0);
                startMinute = Math.Max(availability.WindowStartMinute, Math.Min(availability.WindowEndMinute, startMinute));
                endMinute = Math.Max(availability.WindowStartMinute, Math.Min(availability.WindowEndMinute, endMinute));
                if (endMinute > startMinute)
                    busy.Add(new MinuteRange(startMinute, endMinute));
            }

            availability.EventSummaries.AddRange(SummarizeEvents(state, date));
            availability.EventMinutes = MergeAndClip(busy, availability.WindowStartMinute, availability.WindowEndMinute, availability.FreeIntervals, false);

            int windowStart = availability.WindowStartMinute;
            int windowEnd = availability.WindowEndMinute;
            if (windowEnd > windowStart)
            {
                List<MinuteRange> merged = new List<MinuteRange>();
                MergeAndClip(busy, windowStart, windowEnd, merged, true);
                int cursor = windowStart;
                foreach (MinuteRange range in merged.OrderBy(r => r.Start))
                {
                    if (range.Start > cursor)
                        availability.FreeIntervals.Add(new MinuteRange(cursor, range.Start));
                    cursor = Math.Max(cursor, range.End);
                }
                if (cursor < windowEnd)
                    availability.FreeIntervals.Add(new MinuteRange(cursor, windowEnd));
            }

            int freeTotal = availability.FreeIntervals.Sum(r => r.End - r.Start);
            int usable = Math.Min(Math.Max(0, availability.CapacityMinutes), freeTotal);
            usable = Math.Max(0, usable - Math.Max(0, settings.BufferMinutes));
            availability.AvailableMinutes = usable;
            return availability;
        }

        private static int MergeAndClip(List<MinuteRange> busy, int windowStart, int windowEnd, List<MinuteRange> mergedOutput, bool fillMerged)
        {
            int eventMinutes = 0;
            if (busy.Count == 0) return 0;
            List<MinuteRange> sorted = busy.OrderBy(r => r.Start).ThenBy(r => r.End).ToList();
            int currentStart = sorted[0].Start;
            int currentEnd = sorted[0].End;
            for (int i = 1; i < sorted.Count; i++)
            {
                MinuteRange next = sorted[i];
                if (next.Start <= currentEnd)
                {
                    if (next.End > currentEnd) currentEnd = next.End;
                }
                else
                {
                    AddMerged(fillMerged, mergedOutput, currentStart, currentEnd);
                    eventMinutes += Math.Max(0, Math.Min(windowEnd, currentEnd) - Math.Max(windowStart, currentStart));
                    currentStart = next.Start;
                    currentEnd = next.End;
                }
            }
            AddMerged(fillMerged, mergedOutput, currentStart, currentEnd);
            eventMinutes += Math.Max(0, Math.Min(windowEnd, currentEnd) - Math.Max(windowStart, currentStart));
            return eventMinutes;
        }

        private static void AddMerged(bool fillMerged, List<MinuteRange> output, int start, int end)
        {
            if (fillMerged && output != null && end > start)
                output.Add(new MinuteRange(start, end));
        }

        private static List<string> SummarizeEvents(AegisState state, DateTime date)
        {
            List<string> summaries = new List<string>();
            long dayStart = TimeUtil.DayStart(date);
            long dayEnd = dayStart + 86400000L - 1;
            foreach (CalendarEvent item in state.Events.Where(e => !e.Deleted && e.EndAt >= dayStart && e.StartAt <= dayEnd).OrderBy(e => e.StartAt))
            {
                string time = item.AllDay ? "all day" : TimeUtil.FormatTime(item.StartAt) + "–" + TimeUtil.FormatTime(item.EndAt);
                summaries.Add(item.Title + " (" + time + ")");
            }
            return summaries;
        }

        private sealed class Candidate
        {
            public TaskItem Task;
            public int Remaining;
            public double Score;
            public string Label;
            public DateTime DeadlineDay;
            public bool HasDeadline;
        }

        public static PlanResult BuildPlan(AegisState state, long now, int horizonDays)
        {
            if (horizonDays < 1) horizonDays = 1;
            if (horizonDays > 60) horizonDays = 60;
            SharedSettings settings = state.Settings;
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            DateTime horizonEnd = today.AddDays(horizonDays - 1);
            PlanResult result = new PlanResult();

            List<Candidate> candidates = new List<Candidate>();
            foreach (TaskItem task in StateQuery.OpenTasks(state))
            {
                PriorityBreakdown breakdown = PriorityEngine.Explain(state, task, now);
                Candidate candidate = new Candidate();
                candidate.Task = task;
                candidate.Remaining = StateQuery.EffectiveEstimate(settings, task);
                candidate.Score = breakdown.Score;
                candidate.Label = breakdown.Label;
                candidate.HasDeadline = task.DueAt > 0;
                // Overdue work is treated as due today for planning.
                if (task.DueAt > 0)
                {
                    DateTime dueDay = TimeUtil.DateOnly(task.DueAt);
                    candidate.DeadlineDay = dueDay < today ? today : dueDay;
                }
                else
                {
                    candidate.DeadlineDay = today.AddDays(horizonDays + 1);
                }
                candidates.Add(candidate);
                if (candidate.HasDeadline && candidate.DeadlineDay <= horizonEnd)
                    result.TotalDueMinutes += candidate.Remaining;
            }

            candidates = candidates
                .OrderBy(c => c.HasDeadline ? c.DeadlineDay : DateTime.MaxValue)
                .ThenByDescending(c => c.Score)
                .ThenBy(c => c.Task.DueAt > 0 ? c.Task.DueAt : long.MaxValue)
                .ThenBy(c => c.Task.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int offset = 0; offset < horizonDays; offset++)
            {
                DateTime date = today.AddDays(offset);
                long dayStartMs = TimeUtil.DayStart(date);
                DayAvailability availability = GetDayAvailability(state, date, now);
                DayPlan day = new DayPlan();
                day.Date = date;
                day.DateKey = TimeUtil.DateKey(date);
                day.CapacityMinutes = availability.CapacityMinutes;
                day.EventMinutes = availability.EventMinutes;
                day.AvailableMinutes = availability.AvailableMinutes;
                day.EventSummaries = availability.EventSummaries;

                int dayBudget = availability.AvailableMinutes;
                int dayAllocated = 0;
                foreach (MinuteRange interval in availability.FreeIntervals)
                {
                    int cursor = interval.Start;
                    while (cursor < interval.End && dayAllocated < dayBudget)
                    {
                        Candidate chosen = null;
                        int chosenMaxEnd = cursor;
                        foreach (Candidate candidate in candidates)
                        {
                            if (candidate.Remaining <= 0) continue;
                            int maxEnd = interval.End;
                            if (candidate.HasDeadline)
                            {
                                DateTime dueDay = candidate.DeadlineDay;
                                if (dueDay < date) continue;
                                if (dueDay == date && candidate.Task.DueAt > now)
                                {
                                    int dueMinute = TimeUtil.MinuteOfDay(candidate.Task.DueAt);
                                    if (dueMinute < maxEnd) maxEnd = dueMinute;
                                }
                            }
                            if (maxEnd <= cursor) continue;
                            chosen = candidate;
                            chosenMaxEnd = maxEnd;
                            break;
                        }
                        if (chosen == null) break;

                        int slotMinutes = Math.Min(chosen.Remaining, Math.Min(chosenMaxEnd - cursor, dayBudget - dayAllocated));
                        if (slotMinutes <= 0) break;
                        PlanItem item = new PlanItem();
                        item.TaskId = chosen.Task.Id;
                        item.Title = chosen.Task.Title;
                        item.DateKey = day.DateKey;
                        item.DayOffset = offset;
                        item.StartMinute = cursor;
                        item.EndMinute = cursor + slotMinutes;
                        item.Minutes = slotMinutes;
                        item.ProjectId = chosen.Task.ProjectId;
                        item.PriorityScore = chosen.Score;
                        item.PriorityLabel = chosen.Label;
                        day.Items.Add(item);
                        cursor += slotMinutes;
                        dayAllocated += slotMinutes;
                        chosen.Remaining -= slotMinutes;
                    }
                }

                day.PlannedMinutes = dayAllocated;
                day.LoadRatio = availability.AvailableMinutes > 0 ? (double)dayAllocated / availability.AvailableMinutes : 0;
                result.Days.Add(day);
                result.TotalAvailableMinutes += availability.AvailableMinutes;
                result.TotalPlannedMinutes += dayAllocated;
            }

            foreach (Candidate candidate in candidates.Where(c => c.Remaining > 0))
            {
                UnscheduledTask unscheduled = new UnscheduledTask();
                unscheduled.TaskId = candidate.Task.Id;
                unscheduled.Title = candidate.Task.Title;
                unscheduled.RemainingMinutes = candidate.Remaining;
                unscheduled.DueAt = candidate.Task.DueAt;
                if (candidate.HasDeadline && candidate.DeadlineDay <= horizonEnd)
                {
                    unscheduled.Reason = "Not enough free capacity before its deadline (" + TimeUtil.FormatDate(candidate.Task.DueAt) + ").";
                    unscheduled.DeadlineAtRisk = true;
                }
                else if (!candidate.HasDeadline)
                {
                    unscheduled.Reason = "More open work than fits into the next " + horizonDays + " days.";
                    unscheduled.DeadlineAtRisk = false;
                }
                else
                {
                    unscheduled.Reason = "Due beyond the " + horizonDays + "-day planning horizon; not scheduled yet.";
                    unscheduled.DeadlineAtRisk = false;
                }
                result.Unscheduled.Add(unscheduled);
            }
            return result;
        }

        /// <summary>
        /// Compares cumulative work due by each day against cumulative free capacity. Threshold comes from
        /// SharedSettings.OvercommitThreshold.
        /// </summary>
        public static List<RiskWarning> DetectOvercommitment(AegisState state, long now, int horizonDays)
        {
            if (horizonDays < 1) horizonDays = 7;
            SharedSettings settings = state.Settings;
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            List<TaskItem> openDue = StateQuery.OpenTasks(state).Where(t => t.DueAt > 0).ToList();
            int cumulativeAvailable = 0;
            int overloadedDays = 0;
            double worstRatio = 0;
            DateTime worstDate = today;
            int worstDemand = 0;
            int worstAvailable = 0;
            int overloadedDemandGap = 0;

            for (int offset = 0; offset < horizonDays; offset++)
            {
                DateTime date = today.AddDays(offset);
                DayAvailability availability = GetDayAvailability(state, date, now);
                cumulativeAvailable += availability.AvailableMinutes;
                int cumulativeDemand = openDue.Where(t => TimeUtil.DateOnly(t.DueAt) <= date).Sum(t => StateQuery.EffectiveEstimate(settings, t));
                if (cumulativeDemand <= 0) continue;
                double ratio = cumulativeAvailable > 0 ? (double)cumulativeDemand / cumulativeAvailable : 999.0;
                if (ratio > settings.OvercommitThreshold)
                {
                    overloadedDays++;
                    if (cumulativeDemand - cumulativeAvailable > overloadedDemandGap)
                        overloadedDemandGap = cumulativeDemand - cumulativeAvailable;
                }
                if (ratio > worstRatio)
                {
                    worstRatio = ratio;
                    worstDate = date;
                    worstDemand = cumulativeDemand;
                    worstAvailable = cumulativeAvailable;
                }
            }

            List<RiskWarning> warnings = new List<RiskWarning>();
            if (worstRatio > settings.OvercommitThreshold && worstDemand > 0)
            {
                int severity = worstRatio >= 2.0 ? 3 : (worstRatio >= 1.4 ? 2 : 1);
                RiskWarning warning = new RiskWarning();
                warning.Kind = "overcommit";
                warning.Severity = severity;
                warning.Title = "Overcommitment risk";
                if (worstAvailable <= 0)
                {
                    warning.Detail = "By " + TimeUtil.FormatDate(worstDate) + ", " + worstDemand + " minutes of work is due but no free capacity remains in the plan.";
                }
                else
                {
                    double percent = worstRatio * 100.0;
                    warning.Detail = "By " + TimeUtil.FormatDate(worstDate) + ", " + worstDemand + " minutes of work is due but only " + worstAvailable
                        + " minutes of free capacity remains (" + ((int)Math.Round(percent)) + "% of capacity).";
                }
                if (overloadedDays > 1)
                    warning.Detail += " " + overloadedDays + " of the next " + horizonDays + " days are over capacity.";
                warnings.Add(warning);
            }
            return warnings;
        }
    }

    public static class RiskEngine
    {
        public static List<RiskWarning> DetectAll(AegisState state, long now, int horizonDays)
        {
            List<RiskWarning> warnings = new List<RiskWarning>();
            warnings.AddRange(CapacityEngine.DetectOvercommitment(state, now, horizonDays));
            warnings.AddRange(DetectOverdue(state, now));
            warnings.AddRange(DetectNeglect(state, now));
            return warnings.OrderByDescending(w => w.Severity).ToList();
        }

        public static List<RiskWarning> DetectOverdue(AegisState state, long now)
        {
            List<RiskWarning> warnings = new List<RiskWarning>();
            foreach (TaskItem task in StateQuery.OpenTasks(state).Where(t => t.DueAt > 0 && t.DueAt < now).OrderBy(t => t.DueAt))
            {
                double days = TimeUtil.DaysBetween(task.DueAt, now);
                RiskWarning warning = new RiskWarning();
                warning.Kind = "overdue";
                warning.TargetId = task.Id;
                warning.Severity = (days >= 3.0 || task.Importance >= 4) ? 3 : 2;
                warning.Title = "Overdue task";
                warning.Detail = "'" + task.Title + "' was due " + TimeUtil.FormatDateTime(task.DueAt) + " (" + (days >= 1.0 ? ((int)days) + " day(s) ago" : "earlier today") + ").";
                warnings.Add(warning);
            }
            return warnings;
        }

        public static long LatestProjectActivity(AegisState state, ProjectItem project)
        {
            long last = project.CreatedAt > 0 ? project.CreatedAt : project.UpdatedAt;
            HashSet<string> projectTaskIds = new HashSet<string>(state.Tasks.Where(t => t.ProjectId == project.Id).Select(t => t.Id));
            foreach (WorkLog log in state.WorkLogs.Where(l => !l.Deleted))
            {
                bool matches = (String.Equals(log.EntityType, "project", StringComparison.OrdinalIgnoreCase) && log.EntityId == project.Id)
                    || (String.Equals(log.EntityType, "task", StringComparison.OrdinalIgnoreCase) && projectTaskIds.Contains(log.EntityId));
                if (matches)
                {
                    long at = log.At > 0 ? log.At : log.CreatedAt;
                    if (at > last) last = at;
                }
            }
            foreach (TaskItem task in state.Tasks.Where(t => t.ProjectId == project.Id))
            {
                if (task.LastWorkedAt > last) last = task.LastWorkedAt;
                if (task.CompletedAt > last) last = task.CompletedAt;
            }
            return last;
        }

        public static long LatestGoalActivity(AegisState state, GoalItem goal)
        {
            long last = goal.CreatedAt > 0 ? goal.CreatedAt : goal.UpdatedAt;
            List<ProjectItem> projects = state.Projects.Where(p => !p.Deleted && p.GoalId == goal.Id).ToList();
            foreach (ProjectItem project in projects)
            {
                long projectActivity = LatestProjectActivity(state, project);
                if (projectActivity > last) last = projectActivity;
            }
            HashSet<string> taskIds = new HashSet<string>(state.Tasks.Where(t => t.GoalId == goal.Id || projects.Any(p => p.Id == t.ProjectId)).Select(t => t.Id));
            foreach (WorkLog log in state.WorkLogs.Where(l => !l.Deleted))
            {
                bool matches = (String.Equals(log.EntityType, "goal", StringComparison.OrdinalIgnoreCase) && log.EntityId == goal.Id)
                    || (String.Equals(log.EntityType, "task", StringComparison.OrdinalIgnoreCase) && taskIds.Contains(log.EntityId));
                if (matches)
                {
                    long at = log.At > 0 ? log.At : log.CreatedAt;
                    if (at > last) last = at;
                }
            }
            foreach (TaskItem task in state.Tasks.Where(t => t.Deleted == false && (t.GoalId == goal.Id || projects.Any(p => p.Id == t.ProjectId))))
            {
                if (task.LastWorkedAt > last) last = task.LastWorkedAt;
                if (task.CompletedAt > last) last = task.CompletedAt;
            }
            return last;
        }

        public static List<RiskWarning> DetectNeglect(AegisState state, long now)
        {
            List<RiskWarning> warnings = new List<RiskWarning>();
            SharedSettings settings = state.Settings;
            int neglectDays = Math.Max(1, settings.NeglectDays);

            foreach (ProjectItem project in state.Projects.Where(p => p.IsActive))
            {
                long last = LatestProjectActivity(state, project);
                double idleDays = last > 0 ? TimeUtil.DaysBetween(last, now) : 0;
                if (last > 0 && idleDays >= neglectDays)
                {
                    RiskWarning warning = new RiskWarning();
                    warning.Kind = "neglect";
                    warning.TargetId = project.Id;
                    warning.Severity = (idleDays >= neglectDays * 2.0 || project.Importance >= 5) ? 3 : 2;
                    warning.Title = "Neglected project";
                    warning.Detail = "Project '" + project.Title + "' has had no logged work or completed tasks for " + ((int)idleDays) + " days.";
                    warnings.Add(warning);
                }
            }

            foreach (GoalItem goal in state.Goals.Where(g => g.IsActive))
            {
                long last = LatestGoalActivity(state, goal);
                double idleDays = last > 0 ? TimeUtil.DaysBetween(last, now) : 0;
                double limit = neglectDays * 2.0;
                if (last > 0 && idleDays >= limit)
                {
                    RiskWarning warning = new RiskWarning();
                    warning.Kind = "neglect";
                    warning.TargetId = goal.Id;
                    warning.Severity = idleDays >= limit * 1.5 || goal.Importance >= 5 ? 3 : 2;
                    warning.Title = "Neglected goal";
                    warning.Detail = "Goal '" + goal.Title + "' has had no related activity for " + ((int)idleDays) + " days.";
                    warnings.Add(warning);
                }
            }

            foreach (TaskItem task in StateQuery.OpenTasks(state).Where(t => t.DueAt == 0))
            {
                long last = Math.Max(task.LastWorkedAt, task.CreatedAt);
                double idleDays = last > 0 ? TimeUtil.DaysBetween(last, now) : 0;
                if (last > 0 && idleDays >= neglectDays * 2.0)
                {
                    RiskWarning warning = new RiskWarning();
                    warning.Kind = "stale";
                    warning.TargetId = task.Id;
                    warning.Severity = idleDays >= neglectDays * 4.0 ? 2 : 1;
                    warning.Title = "Stale task";
                    warning.Detail = "Task '" + task.Title + "' has been open without a deadline for " + ((int)idleDays) + " days.";
                    warnings.Add(warning);
                }
            }
            return warnings;
        }
    }

    public sealed class FocusSuggestion
    {
        public FocusSuggestion()
        {
            Alternatives = new List<TaskItem>();
            Warnings = new List<RiskWarning>();
        }

        public bool HasSuggestion { get; set; }
        public TaskItem Task { get; set; }
        public PriorityBreakdown Priority { get; set; }
        public List<TaskItem> Alternatives { get; set; }
        public List<RiskWarning> Warnings { get; set; }
        public string Message { get; set; }
        public string ShortMessage { get; set; }
    }

    public static class FocusEngine
    {
        public static FocusSuggestion Suggest(AegisState state, long now)
        {
            FocusSuggestion suggestion = new FocusSuggestion();
            List<TaskItem> open = StateQuery.OpenTasks(state);
            suggestion.Warnings = RiskEngine.DetectAll(state, now, 7).Take(2).ToList();
            if (open.Count == 0)
            {
                suggestion.HasSuggestion = false;
                suggestion.ShortMessage = "Nothing urgent is waiting.";
                suggestion.Message = "Nothing urgent is waiting. Add a task or use push-to-talk.";
                return suggestion;
            }

            List<TaskItem> ranked = open
                .Select(t => new { Task = t, Priority = PriorityEngine.Explain(state, t, now) })
                .OrderByDescending(x => x.Priority.Score)
                .ThenBy(x => x.Task.DueAt > 0 ? x.Task.DueAt : long.MaxValue)
                .ThenBy(x => x.Task.Title, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Task)
                .ToList();

            TaskItem top = ranked[0];
            PriorityBreakdown breakdown = PriorityEngine.Explain(state, top, now);
            suggestion.HasSuggestion = true;
            suggestion.Task = top;
            suggestion.Priority = breakdown;
            suggestion.Alternatives = ranked.Skip(1).Take(3).ToList();
            string reason = String.Join("; ", breakdown.Reasons.Take(2).ToArray());
            suggestion.ShortMessage = "Suggested next: " + top.Title;
            string message = "Start with '" + top.Title + "' (" + breakdown.Label + " priority: " + reason + ").";
            string projectTitle = StateQuery.ProjectTitle(state, top.ProjectId);
            if (projectTitle.Length > 0) message += " Project: " + projectTitle + ".";
            if (breakdown.Reasons.Any(r => r.StartsWith("overdue", StringComparison.OrdinalIgnoreCase)))
                message += " It is overdue; do a small first step or reschedule it realistically.";
            if (suggestion.Warnings.Count > 0)
                message += " Note: " + suggestion.Warnings[0].Detail;
            suggestion.Message = message;
            return suggestion;
        }
    }
}
