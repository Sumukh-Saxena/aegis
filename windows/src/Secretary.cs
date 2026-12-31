using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows
{
    public sealed class SecretarySignal
    {
        public SecretarySignal()
        {
            Kind = "";
            Title = "";
            Detail = "";
            SuggestedAction = "";
            TargetId = "";
        }

        /// <summary>calendar_conflict | freed_block | urgent_deadline | pre_meeting | neglect_approaching | recovery_plan | overrun</summary>
        public string Kind { get; set; }
        public int Severity { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string SuggestedAction { get; set; }
        public string TargetId { get; set; }
        public long DetectedAt { get; set; }
    }

    /// <summary>
    /// Autonomous secretary observer. Reacts to changes in calendar events, deadlines, cancellations,
    /// missed commitments, and upcoming meetings using generic data-driven logic. Never modifies
    /// external calendars or sends messages without explicit authorization.
    /// </summary>
    public static class SecretaryEngine
    {
        public static List<SecretarySignal> Scan(AegisState state, long now, List<CalendarEvent> previousEvents)
        {
            List<SecretarySignal> signals = new List<SecretarySignal>();
            DetectCalendarConflicts(state, now, signals);
            DetectFreedBlocks(state, previousEvents, now, signals);
            DetectPreMeetingBriefings(state, now, signals);
            DetectNewlyUrgentDeadlines(state, now, signals);
            DetectApproachingNeglect(state, now, signals);
            DetectRecoveryNeeded(state, now, signals);
            return signals.OrderByDescending(s => s.Severity).ToList();
        }

        private static void DetectCalendarConflicts(AegisState state, long now, List<SecretarySignal> signals)
        {
            long windowEnd = now + 7L * 86400000L;
            List<CalendarEvent> events = state.Events
                .Where(e => !e.Deleted && e.Busy && !e.AllDay && e.EndAt > now && e.StartAt < windowEnd)
                .OrderBy(e => e.StartAt)
                .ToList();
            for (int i = 0; i < events.Count - 1; i++)
            {
                CalendarEvent a = events[i];
                CalendarEvent b = events[i + 1];
                if (b.StartAt < a.EndAt)
                {
                    signals.Add(new SecretarySignal
                    {
                        Kind = "calendar_conflict",
                        Severity = 3,
                        Title = "Overlapping calendar events",
                        Detail = "'" + a.Title + "' (" + TimeUtil.FormatDateTime(a.StartAt) + ") overlaps '" + b.Title + "' (" + TimeUtil.FormatTime(b.StartAt) + ").",
                        SuggestedAction = "Decide which event to attend and check whether affected tasks need moving.",
                        TargetId = a.Id,
                        DetectedAt = now
                    });
                }
            }
        }

        private static void DetectFreedBlocks(AegisState state, List<CalendarEvent> previousEvents, long now, List<SecretarySignal> signals)
        {
            if (previousEvents == null || previousEvents.Count == 0) return;
            long windowEnd = now + 2L * 86400000L;
            HashSet<string> activeIds = new HashSet<string>(state.Events.Where(e => !e.Deleted).Select(e => e.Id));
            foreach (CalendarEvent old in previousEvents.Where(e => !e.Deleted && e.Busy && !e.AllDay && e.StartAt > now && e.StartAt < windowEnd))
            {
                if (activeIds.Contains(old.Id)) continue;
                int freedMin = (int)Math.Max(0, (old.EndAt - old.StartAt) / 60000L);
                if (freedMin < 20) continue;
                FocusSuggestion suggestion = FocusEngine.Suggest(state, now);
                string recommendation = suggestion.HasSuggestion && suggestion.Task != null
                    ? "Your highest-priority match is '" + suggestion.Task.Title + "'."
                    : "Consider using this window for recovery or a neglected project.";
                signals.Add(new SecretarySignal
                {
                    Kind = "freed_block",
                    Severity = 2,
                    Title = "Freed calendar block (" + freedMin + " min)",
                    Detail = "'" + old.Title + "' was removed/cancelled, freeing " + freedMin + " minutes starting " + TimeUtil.FormatDateTime(old.StartAt) + ". " + recommendation,
                    SuggestedAction = "Re-plan today to use this block.",
                    TargetId = old.Id,
                    DetectedAt = now
                });
            }
        }

        private static void DetectPreMeetingBriefings(AegisState state, long now, List<SecretarySignal> signals)
        {
            long soonEnd = now + 30L * 60000L;
            foreach (CalendarEvent ev in state.Events.Where(e => !e.Deleted && !e.AllDay && e.Busy && e.StartAt > now && e.StartAt <= soonEnd))
            {
                int mins = Math.Max(1, (int)Math.Round((ev.StartAt - now) / 60000.0));
                signals.Add(new SecretarySignal
                {
                    Kind = "pre_meeting",
                    Severity = 2,
                    Title = "Upcoming: " + ev.Title + " in " + mins + " min",
                    Detail = ev.Title + " starts at " + TimeUtil.FormatTime(ev.StartAt) + " (" + ((ev.EndAt - ev.StartAt) / 60000L) + " min)." + (String.IsNullOrWhiteSpace(ev.Notes) ? "" : " Notes: " + ev.Notes),
                    SuggestedAction = "Wrap up your current step and open relevant notes.",
                    TargetId = ev.Id,
                    DetectedAt = now
                });
            }
        }

        private static void DetectNewlyUrgentDeadlines(AegisState state, long now, List<SecretarySignal> signals)
        {
            long urgentEnd = now + 24L * 3600000L;
            foreach (TaskItem t in StateQuery.OpenTasks(state).Where(t => t.DueAt > now && t.DueAt <= urgentEnd && t.Importance >= 4).Take(3))
            {
                int rem = StateQuery.RemainingEstimate(state.Settings, t);
                signals.Add(new SecretarySignal
                {
                    Kind = "urgent_deadline",
                    Severity = 3,
                    Title = "Deadline within 24h: " + t.Title,
                    Detail = "'" + t.Title + "' (importance " + t.Importance + "/5, ~" + rem + " min remaining) is due " + TimeUtil.FormatDateTime(t.DueAt) + ".",
                    SuggestedAction = "Protect a block today or renegotiate the deadline.",
                    TargetId = t.Id,
                    DetectedAt = now
                });
            }
        }

        private static void DetectApproachingNeglect(AegisState state, long now, List<SecretarySignal> signals)
        {
            int limit = Math.Max(2, state.Settings.NeglectDays);
            foreach (ProjectItem p in state.Projects.Where(p => p.IsActive))
            {
                int tolerance = p.NeglectToleranceDays > 0 ? p.NeglectToleranceDays : limit;
                long last = RiskEngine.LatestProjectActivity(state, p);
                if (last <= 0) continue;
                double idle = TimeUtil.DaysBetween(last, now);
                if (idle >= tolerance * 0.75 && idle < tolerance)
                {
                    signals.Add(new SecretarySignal
                    {
                        Kind = "neglect_approaching",
                        Severity = 1,
                        Title = "Approaching neglect: " + p.Title,
                        Detail = "'" + p.Title + "' has been idle for " + (int)idle + " of " + tolerance + " tolerance days.",
                        SuggestedAction = "Schedule a 20-minute check-in block before it slips.",
                        TargetId = p.Id,
                        DetectedAt = now
                    });
                }
            }
        }

        private static void DetectRecoveryNeeded(AegisState state, long now, List<SecretarySignal> signals)
        {
            int overdueCount = StateQuery.OpenTasks(state).Count(t => t.DueAt > 0 && t.DueAt < now);
            if (overdueCount >= 3)
            {
                signals.Add(new SecretarySignal
                {
                    Kind = "recovery_plan",
                    Severity = 3,
                    Title = "Recovery plan recommended (" + overdueCount + " overdue)",
                    Detail = "You have " + overdueCount + " overdue tasks. Trying to finish everything at once risks more misses.",
                    SuggestedAction = "Pick the top 1–2 essentials for today and realistically reschedule or drop the rest.",
                    DetectedAt = now
                });
            }
        }
    }
}
