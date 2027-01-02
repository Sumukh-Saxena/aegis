using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    public sealed class FocusStatus
    {
        public string State { get; set; }
        public string TaskId { get; set; }
        public string TaskTitle { get; set; }
        public int PlannedMinutes { get; set; }
        public long ElapsedMs { get; set; }
        public long RemainingMs { get; set; }
        public long BreakRemainingMs { get; set; }
        public bool IsOverrun { get; set; }
        public int ElapsedMinutes { get { return (int)Math.Floor(Math.Max(0, ElapsedMs) / 60000.0); } }
    }

    public sealed class FocusOverrunAlert
    {
        public FocusOverrunAlert()
        {
            Title = "";
            Detail = "";
            TaskTitle = "";
            NextTitle = "";
            NextKind = "";
        }

        public string Title { get; set; }
        public string Detail { get; set; }
        public string TaskTitle { get; set; }
        public int OverrunMinutes { get; set; }
        public string NextTitle { get; set; }
        public string NextKind { get; set; }
        public long RecommendedStopAt { get; set; }
        public long PlannedStopAt { get; set; }
    }

    public sealed class WeeklyProgressInfo
    {
        public int FocusMinutes { get; set; }
        public int GoalMinutes { get; set; }
        public int Percent { get; set; }
        public long WeekStartAt { get; set; }
        public long WeekEndAt { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Reliable local focus sessions. Session state lives only in DeviceSettings so the shared
    /// AegisState schema and sync format remain unchanged. Breaks are excluded from elapsed time.
    /// </summary>
    public static class FocusCoach
    {
        public const int DefaultFocusMinutes = 25;
        public const int DefaultBreakMinutes = 5;

        public static int ClampFocusMinutes(int minutes)
        {
            if (minutes <= 0) return DefaultFocusMinutes;
            return Math.Max(5, Math.Min(240, minutes));
        }

        public static int ClampBreakMinutes(int minutes)
        {
            if (minutes <= 0) return DefaultBreakMinutes;
            return Math.Max(1, Math.Min(60, minutes));
        }

        public static long ElapsedMs(DeviceSettings device, long now)
        {
            if (device == null) return 0;
            long elapsed = Math.Max(0, device.FocusElapsedMs);
            if (device.FocusState == "active" && device.FocusSegmentStartedAt > 0 && now > device.FocusSegmentStartedAt)
                elapsed += now - device.FocusSegmentStartedAt;
            return elapsed;
        }

        private static void Accrue(DeviceSettings device, long now)
        {
            if (device.FocusState == "active" && device.FocusSegmentStartedAt > 0 && now > device.FocusSegmentStartedAt)
                device.FocusElapsedMs = Math.Max(0, device.FocusElapsedMs) + (now - device.FocusSegmentStartedAt);
            device.FocusSegmentStartedAt = 0;
        }

        public static string Start(DeviceSettings device, string title, string taskId, int minutes, long now)
        {
            int planned = ClampFocusMinutes(minutes);
            device.FocusState = "active";
            device.FocusTaskId = taskId ?? "";
            device.FocusTaskTitle = (title ?? "").Trim();
            device.FocusPlannedMinutes = planned;
            device.FocusStartedAt = now;
            device.FocusElapsedMs = 0;
            device.FocusSegmentStartedAt = now;
            device.BreakStartedAt = 0;
            device.BreakUntil = 0;
            device.FocusOverrunAlertMinutes = 0;
            string label = device.FocusTaskTitle.Length > 0 ? " on '" + device.FocusTaskTitle + "'" : "";
            return "Focus session started for " + planned + " minutes" + label + ".";
        }

        public static string Pause(DeviceSettings device, long now)
        {
            if (device.FocusState == "active")
            {
                Accrue(device, now);
                device.FocusState = "paused";
                return "Focus paused at " + TimeUtil.FormatTime(now) + ".";
            }
            if (device.FocusState == "paused") return "Focus is already paused.";
            if (device.FocusState == "break") return "You are on a break. Resume when you are ready.";
            return "No focus session is running.";
        }

        public static string Resume(DeviceSettings device, long now)
        {
            if (device.FocusState == "paused" || device.FocusState == "break")
            {
                bool wasBreak = device.FocusState == "break";
                device.BreakStartedAt = 0;
                device.BreakUntil = 0;
                device.FocusOverrunAlertMinutes = 0;
                if (wasBreak && device.FocusStartedAt <= 0)
                {
                    device.FocusState = "idle";
                    device.FocusSegmentStartedAt = 0;
                    return "Break ended.";
                }
                if (device.FocusStartedAt == 0) device.FocusStartedAt = now;
                device.FocusState = "active";
                device.FocusSegmentStartedAt = now;
                return "Focus resumed" + (device.FocusTaskTitle.Length > 0 ? " on '" + device.FocusTaskTitle + "'" : "") + ".";
            }
            if (device.FocusState == "active") return "Focus is already running.";
            return "No focus session to resume.";
        }

        public static string TakeBreak(DeviceSettings device, int minutes, long now)
        {
            int duration = ClampBreakMinutes(minutes);
            if (device.FocusState == "active") Accrue(device, now);
            device.FocusSegmentStartedAt = 0;
            device.FocusState = "break";
            device.BreakStartedAt = now;
            device.BreakUntil = now + duration * 60000L;
            return "Taking a " + duration + "-minute break until " + TimeUtil.FormatTime(device.BreakUntil) + ".";
        }

        public static string Cancel(DeviceSettings device)
        {
            Reset(device);
            return "Focus session cancelled.";
        }

        public static void Reset(DeviceSettings device)
        {
            device.FocusState = "idle";
            device.FocusTaskId = "";
            device.FocusTaskTitle = "";
            device.FocusStartedAt = 0;
            device.FocusElapsedMs = 0;
            device.FocusSegmentStartedAt = 0;
            device.BreakStartedAt = 0;
            device.BreakUntil = 0;
            device.FocusOverrunAlertMinutes = 0;
        }

        public static string Complete(AegisState state, DeviceSettings device, long now)
        {
            if (device.FocusState == "active") Accrue(device, now);
            int minutes = (int)Math.Round(Math.Max(0, device.FocusElapsedMs) / 60000.0, MidpointRounding.AwayFromZero);
            string title = (device.FocusTaskTitle ?? "").Trim();
            string taskId = device.FocusTaskId ?? "";
            if (minutes > 0)
            {
                WorkLog log = new WorkLog
                {
                    EntityType = taskId.Length > 0 ? "task" : "general",
                    EntityId = taskId,
                    Title = title.Length > 0 ? title : "Focus session",
                    Minutes = minutes,
                    At = now,
                    Source = "focus",
                    Note = "Focus session",
                    CreatedAt = now,
                    UpdatedAt = now
                };
                state.WorkLogs.Add(log);
                if (taskId.Length > 0)
                {
                    TaskItem task = state.Tasks.FirstOrDefault(t => !t.Deleted && t.Id == taskId);
                    if (task != null)
                    {
                        task.ActualMinutes = Math.Max(0, task.ActualMinutes) + minutes;
                        task.LastWorkedAt = now;
                        task.UpdatedAt = now;
                    }
                }
            }
            Reset(device);
            FocusSuggestion next = FocusEngine.Suggest(state, now);
            string summary = minutes > 0
                ? "Focus session complete: " + minutes + " minute" + (minutes == 1 ? "" : "s") + " logged" + (title.Length > 0 ? " on '" + title + "'." : ".")
                : "Focus session ended.";
            if (next.HasSuggestion && next.Task != null)
                return summary + " Next useful action: " + next.Task.Title + (next.Task.EstimateMinutes > 0 || next.Task.RemainingMinutes > 0
                    ? " (" + StateQuery.RemainingEstimate(state.Settings, next.Task) + " min)." : ".");
            return summary + " " + (next.ShortMessage ?? "Nothing urgent is waiting.");
        }

        public static FocusStatus Status(DeviceSettings device, long now)
        {
            int planned = ClampFocusMinutes(device.FocusPlannedMinutes);
            long elapsed = ElapsedMs(device, now);
            long plannedMs = planned * 60000L;
            FocusStatus status = new FocusStatus
            {
                State = String.IsNullOrEmpty(device.FocusState) ? "idle" : device.FocusState,
                TaskId = device.FocusTaskId ?? "",
                TaskTitle = device.FocusTaskTitle ?? "",
                PlannedMinutes = planned,
                ElapsedMs = elapsed,
                RemainingMs = Math.Max(0, plannedMs - elapsed),
                BreakRemainingMs = device.FocusState == "break" && device.BreakUntil > now ? device.BreakUntil - now : 0,
                IsOverrun = device.FocusState == "active" && elapsed > plannedMs
            };
            return status;
        }

        public static bool AutoResumeIfBreakEnded(DeviceSettings device, long now)
        {
            if (device.FocusState != "break" || device.BreakUntil <= 0 || now < device.BreakUntil) return false;
            device.BreakStartedAt = 0;
            device.BreakUntil = 0;
            device.FocusOverrunAlertMinutes = 0;
            if (device.FocusStartedAt <= 0)
            {
                device.FocusState = "idle";
                device.FocusSegmentStartedAt = 0;
            }
            else
            {
                if (device.FocusStartedAt == 0) device.FocusStartedAt = now;
                device.FocusState = "active";
                device.FocusSegmentStartedAt = now;
            }
            return true;
        }

        public static FocusOverrunAlert OverrunCheck(AegisState state, DeviceSettings device, long now)
        {
            AutoResumeIfBreakEnded(device, now);
            if (device.FocusState != "active") return null;
            long elapsed = ElapsedMs(device, now);
            int planned = ClampFocusMinutes(device.FocusPlannedMinutes);
            long plannedMs = planned * 60000L;
            if (elapsed <= plannedMs) return null;
            if (device.FocusOverrunAlertMinutes > 0) return null;
            int overrun = Math.Max(1, (int)Math.Floor((elapsed - plannedMs) / 60000.0));
            device.FocusOverrunAlertMinutes = overrun;
            string task = String.IsNullOrWhiteSpace(device.FocusTaskTitle) ? "your focus session" : "'" + device.FocusTaskTitle + "'";
            CalendarEvent nextEvent = state.Events
                .Where(e => !e.Deleted && e.StartAt > now)
                .OrderBy(e => e.StartAt)
                .FirstOrDefault();
            TaskItem nextTask = StateQuery.OpenTasks(state)
                .Where(t => t.Id != device.FocusTaskId && t.DueAt > now)
                .OrderBy(t => t.DueAt)
                .FirstOrDefault();
            string nextTitle = "";
            string nextKind = "";
            string displacement;
            if (nextEvent != null && (nextTask == null || nextEvent.StartAt <= nextTask.DueAt))
            {
                nextTitle = nextEvent.Title;
                nextKind = "event";
                displacement = "It is displacing '" + nextEvent.Title + "' at " + TimeUtil.FormatTime(nextEvent.StartAt) + ".";
            }
            else if (nextTask != null)
            {
                nextTitle = nextTask.Title;
                nextKind = "task";
                displacement = "It is pushing into '" + nextTask.Title + "' due " + TimeUtil.FormatDateTime(nextTask.DueAt) + ".";
            }
            else
            {
                displacement = "No later commitment is scheduled, but protect your recovery time.";
            }
            long recommendedStop = now;
            long plannedStop = Math.Max(device.FocusStartedAt, now - (elapsed - plannedMs));
            FocusOverrunAlert alert = new FocusOverrunAlert
            {
                Title = "Focus overrun",
                TaskTitle = device.FocusTaskTitle ?? "",
                OverrunMinutes = overrun,
                NextTitle = nextTitle,
                NextKind = nextKind,
                RecommendedStopAt = recommendedStop,
                PlannedStopAt = plannedStop,
                Detail = "You are " + overrun + " minute" + (overrun == 1 ? "" : "s") + " over on " + task + ". " + displacement
                    + " Recommended stop time: " + TimeUtil.FormatTime(recommendedStop) + "."
            };
            return alert;
        }

        public static WeeklyProgressInfo WeeklyProgress(AegisState state, DeviceSettings device, long now)
        {
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            int iso = TimeUtil.IsoWeekday(today);
            DateTime monday = today.AddDays(-(iso - 1));
            long weekStart = TimeUtil.DayStart(monday);
            long weekEnd = TimeUtil.DayStart(monday.AddDays(7));
            int minutes = state.WorkLogs
                .Where(l => !l.Deleted && l.Minutes > 0 && l.At >= weekStart && l.At < weekEnd
                    && String.Equals(l.Source, "focus", StringComparison.OrdinalIgnoreCase))
                .Sum(l => l.Minutes);
            int goal = device.WeeklyFocusGoalMinutes > 0 ? device.WeeklyFocusGoalMinutes : 600;
            int percent = (int)Math.Round(minutes * 100.0 / goal);
            string message = "Focus this week: " + minutes + " of " + goal + " minutes (" + percent + "%)."
                + (minutes >= goal ? " Weekly focus goal reached." : "");
            return new WeeklyProgressInfo
            {
                FocusMinutes = minutes,
                GoalMinutes = goal,
                Percent = percent,
                WeekStartAt = weekStart,
                WeekEndAt = weekEnd,
                Message = message
            };
        }
    }

    public sealed class NowItem
    {
        public NowItem()
        {
            Title = "";
            Detail = "";
            Kind = "";
            Time = "";
        }

        public string Title { get; set; }
        public string Detail { get; set; }
        public string Kind { get; set; }
        public string Time { get; set; }
        public long At { get; set; }
        public int Minutes { get; set; }
    }

    public sealed class NowSnapshot
    {
        public NowSnapshot()
        {
            DoThisNow = new NowItem();
            NextCommitment = new NowItem();
            PressingIssues = new List<NowItem>();
            TodayItems = new List<NowItem>();
            ThisWeekItems = new List<NowItem>();
            Focus = new FocusStatus();
            Weekly = new WeeklyProgressInfo();
        }

        public NowItem DoThisNow { get; set; }
        public NowItem NextCommitment { get; set; }
        public List<NowItem> PressingIssues { get; set; }
        public List<NowItem> TodayItems { get; set; }
        public List<NowItem> ThisWeekItems { get; set; }
        public FocusStatus Focus { get; set; }
        public WeeklyProgressInfo Weekly { get; set; }
    }

    /// <summary>Builds the calm, minimal "Now" snapshot: one action, next commitment, pressing issues, today and this week.</summary>
    public static class NowBriefing
    {
        public static NowSnapshot Build(AegisState state, DeviceSettings device, long now)
        {
            NowSnapshot snapshot = new NowSnapshot();
            FocusStatus focus = FocusCoach.Status(device, now);
            snapshot.Focus = focus;
            snapshot.Weekly = FocusCoach.WeeklyProgress(state, device, now);

            if (focus.State == "active" || focus.State == "paused" || focus.State == "break")
            {
                string title = String.IsNullOrWhiteSpace(focus.TaskTitle) ? "Focus session" : focus.TaskTitle;
                string detail;
                if (focus.State == "break")
                    detail = "Break — " + Math.Max(1, (int)Math.Ceiling(focus.BreakRemainingMs / 60000.0)) + " min left";
                else if (focus.State == "paused")
                    detail = "Paused — " + (focus.RemainingMs / 60000) + " min left";
                else
                    detail = "Focus in progress — " + (focus.IsOverrun
                        ? Math.Max(1, (int)Math.Ceiling((focus.ElapsedMs - focus.PlannedMinutes * 60000L) / 60000.0)) + " min over"
                        : Math.Max(1, (int)Math.Ceiling(focus.RemainingMs / 60000.0)) + " min left");
                snapshot.DoThisNow = new NowItem
                {
                    Title = title,
                    Detail = detail,
                    Kind = "focus",
                    Minutes = Math.Max(1, (int)Math.Ceiling(focus.RemainingMs / 60000.0))
                };
            }
            else
            {
                FocusSuggestion suggestion = FocusEngine.Suggest(state, now);
                if (suggestion.HasSuggestion && suggestion.Task != null)
                {
                    int remaining = StateQuery.RemainingEstimate(state.Settings, suggestion.Task);
                    snapshot.DoThisNow = new NowItem
                    {
                        Title = suggestion.Task.Title,
                        Detail = suggestion.Message,
                        Kind = "task",
                        Minutes = remaining
                    };
                }
                else
                {
                    snapshot.DoThisNow = new NowItem
                    {
                        Title = "Nothing urgent is waiting",
                        Detail = suggestion.Message ?? "Add a task or press push-to-talk.",
                        Kind = "empty"
                    };
                }
            }

            CalendarEvent nextEvent = state.Events
                .Where(e => !e.Deleted && e.StartAt > now)
                .OrderBy(e => e.StartAt)
                .FirstOrDefault();
            if (nextEvent != null)
            {
                string prep = "";
                if (!String.IsNullOrWhiteSpace(nextEvent.Notes)) prep += "Notes: " + Shorten(nextEvent.Notes, 140);
                if (prep.Length == 0) prep = "Review what you need before it starts.";
                snapshot.NextCommitment = new NowItem
                {
                    Title = nextEvent.Title,
                    Detail = prep.Trim(),
                    Kind = "event",
                    At = nextEvent.StartAt,
                    Time = TimeUtil.FormatDateTime(nextEvent.StartAt)
                };
            }
            else
            {
                TaskItem nextTask = StateQuery.OpenTasks(state)
                    .Where(t => t.DueAt > now)
                    .OrderBy(t => t.DueAt)
                    .FirstOrDefault();
                if (nextTask != null)
                {
                    snapshot.NextCommitment = new NowItem
                    {
                        Title = nextTask.Title,
                        Detail = "~" + StateQuery.RemainingEstimate(state.Settings, nextTask) + " min remaining. Do a small first step.",
                        Kind = "task",
                        At = nextTask.DueAt,
                        Time = TimeUtil.FormatDateTime(nextTask.DueAt)
                    };
                }
                else
                {
                    snapshot.NextCommitment = new NowItem
                    {
                        Title = "No upcoming commitments",
                        Detail = "Your calendar and deadlines are clear.",
                        Kind = "empty"
                    };
                }
            }

            foreach (RiskWarning warning in RiskEngine.DetectAll(state, now, 7)
                .OrderByDescending(r => r.Severity).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).Take(3))
            {
                snapshot.PressingIssues.Add(new NowItem
                {
                    Title = warning.Title,
                    Detail = warning.Detail,
                    Kind = warning.Kind
                });
            }

            DateTime today = TimeUtil.MillsToLocal(now).Date;
            long dayStart = TimeUtil.DayStart(today);
            long dayEnd = TimeUtil.DayStart(today.AddDays(1));
            var todayItems = new List<NowItem>();
            foreach (CalendarEvent item in state.Events.Where(e => !e.Deleted && e.EndAt >= now && e.StartAt < dayEnd).OrderBy(e => e.StartAt))
            {
                todayItems.Add(new NowItem
                {
                    Title = item.Title,
                    Detail = item.AllDay ? "All day" : TimeUtil.FormatTime(item.StartAt) + " – " + TimeUtil.FormatTime(item.EndAt),
                    Kind = "event",
                    At = item.StartAt
                });
            }
            foreach (TaskItem task in StateQuery.OpenTasks(state).Where(t => t.DueAt >= dayStart && t.DueAt < dayEnd).OrderBy(t => t.DueAt))
            {
                todayItems.Add(new NowItem
                {
                    Title = task.Title,
                    Detail = "Due " + TimeUtil.FormatTime(task.DueAt) + " · ~" + StateQuery.RemainingEstimate(state.Settings, task) + " min",
                    Kind = "task",
                    At = task.DueAt
                });
            }
            snapshot.TodayItems = todayItems.OrderBy(i => i.At).ToList();

            long weekEndAt = TimeUtil.DayStart(today.AddDays(7));
            PlanResult plan = CapacityEngine.BuildPlan(state, now, 7);
            if (plan != null)
            {
                snapshot.ThisWeekItems.Add(new NowItem
                {
                    Title = "Workload",
                    Detail = plan.TotalDueMinutes + " min due / " + plan.TotalAvailableMinutes + " min available over 7 days",
                    Kind = "workload"
                });
            }
            foreach (TaskItem task in StateQuery.OpenTasks(state).Where(t => t.DueAt > now && t.DueAt < weekEndAt).OrderBy(t => t.DueAt).Take(5))
            {
                snapshot.ThisWeekItems.Add(new NowItem
                {
                    Title = task.Title,
                    Detail = "Task due " + TimeUtil.FormatDateTime(task.DueAt),
                    Kind = "task",
                    At = task.DueAt
                });
            }
            foreach (ProjectItem project in state.Projects.Where(p => p.IsActive && p.Deadline > now && p.Deadline < weekEndAt).OrderBy(p => p.Deadline).Take(5))
            {
                snapshot.ThisWeekItems.Add(new NowItem
                {
                    Title = project.Title,
                    Detail = "Project deadline " + TimeUtil.FormatDateTime(project.Deadline),
                    Kind = "project",
                    At = project.Deadline
                });
            }
            if (snapshot.ThisWeekItems.Count == 0)
            {
                snapshot.ThisWeekItems.Add(new NowItem
                {
                    Title = "Clear week",
                    Detail = "No deadlines in the next seven days.",
                    Kind = "empty"
                });
            }
            return snapshot;
        }

        private static string Shorten(string text, int length)
        {
            string value = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return value.Length <= length ? value : value.Substring(0, length - 3) + "...";
        }
    }

    public sealed class DistractionClassification
    {
        public bool Allowed { get; set; }
        public string Category { get; set; }
        public string Reason { get; set; }
    }

    public sealed class DistractionIntervention
    {
        public bool ShouldAlert { get; set; }
        public int Stage { get; set; }
        public string AppName { get; set; }
        public string Message { get; set; }
        public bool SuggestRestriction { get; set; }
        public bool ApplyRestriction { get; set; }
    }

    /// <summary>
    /// Progressive, configurable anti-doomscrolling policy. Focus rules always win, intentional breaks
    /// and recreation are respected, and essential communication or educational use is not treated as doomscrolling.
    /// </summary>
    public static class DistractionPolicy
    {
        private static readonly string[] EssentialTerms =
        {
            "whatsapp", "telegram", "signal", "sms", "messages", "messaging", "phone", "dialer", "call",
            "gmail", "outlook", "mail", "email", "slack", "teams", "zoom", "meet", "work chat", "reply to"
        };
        private static readonly string[] EducationalTerms =
        {
            "lecture", "tutorial", "course", "study", "studying", "homework", "assignment", "documentation",
            "educational", "class", "lesson", "research", "reference", "wikipedia", "khan academy", "coursera",
            "udemy", "stack overflow", "stackoverflow", "textbook", "exam revision", "learning"
        };

        public static DistractionClassification Classify(AegisState state, DeviceSettings device, long now,
            string appName, string contextText, string baseCategory)
        {
            string category = (baseCategory ?? "neutral").Trim().ToLowerInvariant();
            string app = (appName ?? "").Trim();
            string context = (contextText ?? "").Trim();
            string combined = (app + " " + context).ToLowerInvariant();

            if (category == "focus")
                return new DistractionClassification { Allowed = true, Category = "focus", Reason = "Activity rule marks this as focus." };

            if (device != null && (String.Equals(device.FocusState, "break", StringComparison.OrdinalIgnoreCase)
                || device.RecreationUntil > now))
                return new DistractionClassification { Allowed = true, Category = "allowed", Reason = "Intentional break or planned recreation." };

            bool allowComms = device == null || device.AllowEssentialCommunication;
            if (allowComms && ContainsAny(combined, EssentialTerms))
                return new DistractionClassification { Allowed = true, Category = "allowed", Reason = "Essential communication." };

            bool allowEducational = device == null || device.AllowEducationalContent;
            if (allowEducational && ContainsAny(combined, EducationalTerms))
                return new DistractionClassification { Allowed = true, Category = "allowed", Reason = "Educational or reference use." };

            if (category == "distraction")
                return new DistractionClassification { Allowed = false, Category = "distraction", Reason = "Distracting app or site." };

            return new DistractionClassification { Allowed = true, Category = category.Length > 0 ? category : "neutral", Reason = "Not classified as distraction." };
        }

        public static DistractionIntervention Evaluate(AegisState state, DeviceSettings device, long now,
            string appName, string contextText, string baseCategory, int distractionMinutes)
        {
            DistractionIntervention none = new DistractionIntervention { AppName = appName ?? "", Message = "" };
            if (device == null) return none;
            if (!device.DistractionInterventionsEnabled) return none;
            DistractionClassification classification = Classify(state, device, now, appName, contextText, baseCategory);
            if (classification.Allowed) return none;
            string app = String.IsNullOrWhiteSpace(appName) ? "a distracting app" : appName.Trim();
            long sinceAlert = now - device.LastDistractionAlertAt;
            long hourStart = now - (now % 3600000L);
            int stage = StageFor(device, distractionMinutes);
            if (stage == 0 || (sinceAlert >= 0 && sinceAlert < 60000L)) return none;
            if (device.LastDistractionAlertAt >= hourStart && String.Equals(device.LastDistractionApp, app, StringComparison.OrdinalIgnoreCase)
                && stage <= device.DistractionStage) return none;

            string target = ReturnTarget(state, device, now);
            string message;
            if (stage == 1)
                message = "You've been on " + app + " for " + distractionMinutes + " minutes. Reminder: return to " + target + ".";
            else if (stage == 2)
                message = "Direct warning: " + distractionMinutes + " minutes on " + app + " is pulling you away from " + target + ". Close it and return now.";
            else if (stage == 3)
                message = "Step away from " + app + " now. " + target + " needs you — start with one small step.";
            else
                message = distractionMinutes + " minutes on " + app + " is pushing " + target + " back. Stop now and return to it.";

            device.DistractionStage = stage;
            device.LastDistractionAlertAt = now;
            device.LastDistractionApp = app;
            bool restrict = stage == 4;
            return new DistractionIntervention
            {
                ShouldAlert = true,
                Stage = stage,
                AppName = app,
                Message = message,
                SuggestRestriction = restrict,
                ApplyRestriction = restrict && device.DistractionRestrictionEnabled
            };
        }

        public static void MarkRecreation(DeviceSettings device, int minutes, long now)
        {
            int duration = Math.Max(1, Math.Min(480, minutes <= 0 ? 30 : minutes));
            device.RecreationUntil = now + duration * 60000L;
        }

        public static void EndRecreation(DeviceSettings device)
        {
            device.RecreationUntil = 0;
        }

        private static int StageFor(DeviceSettings device, int minutes)
        {
            int s1 = Math.Max(1, device.DistractionStage1Minutes);
            int s2 = Math.Max(s1 + 1, device.DistractionStage2Minutes);
            int s3 = Math.Max(s2 + 1, device.DistractionStage3Minutes);
            int s4 = Math.Max(s3 + 1, device.DistractionStage4Minutes);
            if (minutes >= s4) return 4;
            if (minutes >= s3) return 3;
            if (minutes >= s2) return 2;
            if (minutes >= s1) return 1;
            return 0;
        }

        private static string ReturnTarget(AegisState state, DeviceSettings device, long now)
        {
            if (device != null && !String.IsNullOrWhiteSpace(device.FocusTaskTitle))
                return "'" + device.FocusTaskTitle.Trim() + "'";
            if (state != null)
            {
                FocusSuggestion suggestion = FocusEngine.Suggest(state, now);
                if (suggestion != null && suggestion.Task != null)
                    return "'" + suggestion.Task.Title + "'";
            }
            return "your priority";
        }

        private static bool ContainsAny(string text, string[] terms)
        {
            foreach (string term in terms)
                if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }

    public sealed class OnboardingStep
    {
        public OnboardingStep()
        {
            Id = "";
            Title = "";
        }

        public string Id { get; set; }
        public string Title { get; set; }
        public bool Ready { get; set; }
        public bool Optional { get; set; }
    }

    public sealed class OnboardingStatus
    {
        public OnboardingStatus()
        {
            Steps = new List<OnboardingStep>();
        }

        public bool GroqKeyEntered { get; set; }
        public bool ReasoningReady { get; set; }
        public bool TranscriptionReady { get; set; }
        public bool CloudTtsReady { get; set; }
        public bool FallbackReady { get; set; }
        public bool GoogleConnected { get; set; }
        public bool SyncConfigured { get; set; }
        public bool DistractionConfigured { get; set; }
        public bool Completed { get; set; }
        public List<OnboardingStep> Steps { get; set; }
    }

    public static class Onboarding
    {
        public static bool GroqKeyPresent(LocalSecrets secrets)
        {
            return secrets != null && (!String.IsNullOrWhiteSpace(secrets.LlmApiKey) || !String.IsNullOrWhiteSpace(secrets.TranscriptionApiKey));
        }

        public static void ApplyGroqDefaults(DeviceSettings device, bool enableTranscription)
        {
            if (device == null) return;
            device.LlmBaseUrl = AiProviders.GroqBaseUrl;
            device.LlmModel = AiProviders.GroqReasoningModel;
            device.LlmEnabled = true;
            device.TtsBaseUrl = AiProviders.GroqTtsUrl;
            device.TtsModel = AiProviders.GroqTtsModel;
            if (String.IsNullOrWhiteSpace(device.TtsVoice)) device.TtsVoice = "autumn";
            device.LlmFallbackBaseUrl = AiProviders.OllamaBaseUrl;
            device.LlmFallbackModel = AiProviders.OllamaRecommendedModel;
            device.LlmFallbackEnabled = false;
            if (enableTranscription)
            {
                device.TranscriptionUrl = AiProviders.GroqSttUrl;
                device.TranscriptionModel = AiProviders.GroqSttModel;
                device.TranscriptionReuseGroqKey = true;
                device.TranscriptionEnabled = true;
            }
        }

        public static void Complete(DeviceSettings device)
        {
            if (device == null) return;
            device.OnboardingCompleted = true;
            device.OnboardingVersion = 1;
        }

        public static OnboardingStatus Status(DeviceSettings device, LocalSecrets secrets)
        {
            OnboardingStatus status = new OnboardingStatus();
            if (device == null) device = new DeviceSettings();
            bool key = GroqKeyPresent(secrets);
            status.GroqKeyEntered = key;
            status.ReasoningReady = !String.IsNullOrWhiteSpace(device.LlmBaseUrl) && !String.IsNullOrWhiteSpace(device.LlmModel)
                && (!String.Equals(device.LlmBaseUrl.Trim().TrimEnd('/'), AiProviders.GroqBaseUrl, StringComparison.OrdinalIgnoreCase)
                    || !String.IsNullOrWhiteSpace(secrets == null ? "" : secrets.LlmApiKey));
            bool transcriptionKey = secrets != null && (!String.IsNullOrWhiteSpace(secrets.TranscriptionApiKey)
                || (device.TranscriptionReuseGroqKey && !String.IsNullOrWhiteSpace(secrets.LlmApiKey)));
            status.TranscriptionReady = device.TranscriptionEnabled && !String.IsNullOrWhiteSpace(device.TranscriptionUrl)
                && !String.IsNullOrWhiteSpace(device.TranscriptionModel) && transcriptionKey;
            status.CloudTtsReady = device.UseCloudTts && GroqSpeech.IsEndpoint(device.TtsBaseUrl)
                && !String.IsNullOrWhiteSpace(device.TtsModel)
                && (key || (secrets != null && !String.IsNullOrWhiteSpace(secrets.LlmApiKey)));
            status.FallbackReady = device.LlmFallbackEnabled && AiProviders.IsLoopbackUrl(device.LlmFallbackBaseUrl)
                && !String.IsNullOrWhiteSpace(device.LlmFallbackModel);
            status.GoogleConnected = device.GoogleConnected;
            status.SyncConfigured = device.AutoSyncEnabled && !String.IsNullOrWhiteSpace(device.SyncPeerUrl)
                && secrets != null && !String.IsNullOrWhiteSpace(secrets.SyncPassphrase);
            status.DistractionConfigured = device.ActivityEnabled && device.DistractionInterventionsEnabled;
            status.Completed = device.OnboardingCompleted && device.OnboardingVersion >= 1;

            status.Steps.Add(Step("groq_key", "Add Groq API key", key, false));
            status.Steps.Add(Step("reasoning", "Test reasoning model", status.ReasoningReady, false));
            status.Steps.Add(Step("transcription", "Test speech recognition", status.TranscriptionReady, false));
            status.Steps.Add(Step("cloud_tts", "Optional cloud voice", status.CloudTtsReady, true));
            status.Steps.Add(Step("fallback", "Optional local Ollama fallback", status.FallbackReady, true));
            status.Steps.Add(Step("google", "Optional Google Calendar", status.GoogleConnected, true));
            status.Steps.Add(Step("sync", "Optional device sync", status.SyncConfigured, true));
            status.Steps.Add(Step("distraction", "Optional distraction monitoring", status.DistractionConfigured, true));
            return status;
        }

        private static OnboardingStep Step(string id, string title, bool ready, bool optional)
        {
            return new OnboardingStep { Id = id, Title = title, Ready = ready, Optional = optional };
        }
    }
}
