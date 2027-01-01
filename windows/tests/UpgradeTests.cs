using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows.Tests
{
    internal static partial class CoreTests
    {
        private static void RunUpgradeTests(long now)
        {
            AegisState focusState = NewState();
            DeviceSettings focusDevice = new DeviceSettings();
            FocusCoach.Start(focusDevice, "", "", 5, now);
            FocusCoach.TakeBreak(focusDevice, 2, now + 60000);
            AssertEqual("break", FocusCoach.Status(focusDevice, now + 180000).State, "focus status is read-only");
            AssertEqual(true, FocusCoach.AutoResumeIfBreakEnded(focusDevice, now + 180000), "untitled focus resumes after a break");
            AssertEqual(60000L, FocusCoach.ElapsedMs(focusDevice, now + 180000), "break does not add focus time");
            AssertEqual(true, FocusCoach.OverrunCheck(focusState, focusDevice, now + 480000) != null, "focus overrun appears after work exceeds the plan");
            AssertEqual(true, FocusCoach.OverrunCheck(focusState, focusDevice, now + 480000) == null, "focus overrun alerts once");
            FocusCoach.Complete(focusState, focusDevice, now + 480000);
            FocusCoach.Complete(focusState, focusDevice, now + 480000);
            AssertEqual(1, focusState.WorkLogs.Count, "focus completion logs only once");
            AssertEqual(6, focusState.WorkLogs[0].Minutes, "focus log counts only work");

            // ---------- 1. RecurrenceEngine: independent materialization & duplicate prevention ----------
            AegisState recState = NewState();
            RecurringSeries series = new RecurringSeries
            {
                Title = "Daily practice",
                Recurrence = "daily",
                Interval = 1,
                EstimateMinutes = 30,
                DueMinuteOfDay = 18 * 60,
                StartDate = TimeUtil.DateKey(now),
                MissedPolicy = "skip"
            };
            recState.RecurringSeries.Add(series);

            int first = RecurrenceEngine.Materialize(recState, now, 7);
            AssertEqual(7, first, "recurrence: materializes 7 daily occurrences");
            AssertEqual(7, recState.Tasks.Count(t => t.SeriesId == series.Id && t.IsOpen), "recurrence: 7 open occurrences");
            int second = RecurrenceEngine.Materialize(recState, now, 7);
            AssertEqual(0, second, "recurrence: idempotent on re-run");
            AssertEqual(7, recState.Tasks.Count, "recurrence: no duplicates");

            PlanResult recPlan = CapacityEngine.BuildPlan(recState, now, 7);
            int plannedOcc = recPlan.Days.Sum(d => d.Items.Count(i => i.Title == "Daily practice"));
            AssertEqual(7, plannedOcc, "recurrence: all 7 occurrences scheduled in 7-day plan");

            // Missed occurrence with skip policy must not block today.
            AegisState missedState = NewState();
            DateTime yesterday = TimeUtil.MillsToLocal(now).Date.AddDays(-1);
            RecurringSeries s2 = new RecurringSeries
            {
                Title = "Stretch",
                Recurrence = "daily",
                StartDate = TimeUtil.DateKey(yesterday),
                MissedPolicy = "skip",
                EstimateMinutes = 15
            };
            missedState.RecurringSeries.Add(s2);
            TaskItem oldOcc = new TaskItem
            {
                Id = RecurrenceEngine.OccurrenceTaskId(s2.Id, TimeUtil.DateKey(yesterday)),
                Title = "Stretch",
                SeriesId = s2.Id,
                OccurrenceKey = TimeUtil.DateKey(yesterday),
                DueAt = TimeUtil.DateTimeToMillis(yesterday.AddHours(18)),
                Status = "open"
            };
            missedState.Tasks.Add(oldOcc);
            RecurrenceEngine.Materialize(missedState, now, 3);
            AssertEqual("cancelled", oldOcc.Status, "recurrence: missed occurrence skipped");
            AssertEqual(3, missedState.Tasks.Count(t => t.SeriesId == s2.Id && t.IsOpen), "recurrence: future occurrences still created");

            // Legacy migration.
            AegisState legacyState = NewState();
            legacyState.Tasks.Add(new TaskItem
            {
                Title = "Weekly review",
                Recurrence = "weekly",
                DueAt = now + Day,
                Status = "open",
                CreatedAt = now,
                UpdatedAt = now
            });
            int migrated = RecurrenceEngine.MigrateLegacyTasks(legacyState, now);
            AssertEqual(1, migrated, "recurrence: legacy task migrated");
            AssertEqual(1, legacyState.RecurringSeries.Count, "recurrence: series created from legacy task");
            Assert(!String.IsNullOrEmpty(legacyState.Tasks[0].SeriesId), "recurrence: task linked to series");

            // ---------- 2. Remaining effort & dependencies ----------
            AegisState depState = NewState();
            TaskItem prereq = MakeTask("Prereq", 3, now + Day, now, 60);
            prereq.ConfirmedProgressMinutes = 20;
            TaskItem blocked = MakeTask("Blocked", 3, now + Day, now, 60);
            blocked.DependsOn.Add(prereq.Id);
            depState.Tasks.Add(prereq);
            depState.Tasks.Add(blocked);

            AssertEqual(40, StateQuery.RemainingEstimate(depState.Settings, prereq), "remaining effort subtracts confirmed progress");
            Assert(StateQuery.IsBlocked(depState, blocked), "dependency marks task blocked");
            PlanResult depPlan = CapacityEngine.BuildPlan(depState, now, 2);
            AssertEqual(40, depPlan.Days[0].Items.First(i => i.TaskId == prereq.Id).Minutes, "plan schedules remaining effort");
            Assert(depPlan.Unscheduled.Any(u => u.TaskId == blocked.Id && u.Reason.Contains("Blocked")), "blocked task held back");

            // ---------- 3. Protected weekly allocations ----------
            AegisState protState = NewState();
            ProjectItem coreProj = new ProjectItem { Title = "Core learning", MinWeeklyMinutes = 200, Status = "active", CreatedAt = now };
            protState.Projects.Add(coreProj);
            TaskItem smallStep = MakeTask("Small step", 3, 0, now, 40);
            smallStep.ProjectId = coreProj.Id;
            protState.Tasks.Add(smallStep);
            PlanResult protPlan = CapacityEngine.BuildPlan(protState, now, 7);
            Assert(protPlan.ProtectedViolations.Any(v => v.Contains("Core learning") && v.Contains("shortfall 160")), "protected shortfall reported");

            // ---------- 4. AdaptiveEngine ----------
            AegisState adState = NewState();
            AdaptiveProfile insufficient = AdaptiveEngine.Compute(adState, now);
            AssertEqual("insufficient", insufficient.Confidence, "adaptive: insufficient samples");
            AssertEqual(1.0, insufficient.EstimateMultiplier, "adaptive: default multiplier 1.0");
            for (int i = 0; i < 6; i++)
            {
                adState.Tasks.Add(new TaskItem
                {
                    Title = "Done " + i,
                    Status = "done",
                    EstimateMinutes = 60,
                    ActualMinutes = 90,
                    CompletedAt = now - (i + 1) * Day
                });
            }
            AdaptiveProfile learned = AdaptiveEngine.Compute(adState, now);
            AssertEqual("low", learned.Confidence, "adaptive: low confidence at 6 samples");
            Assert(learned.EstimationRatio >= 1.49, "adaptive: detects underestimation");
            Assert(learned.EstimateMultiplier > 1.0 && learned.EstimateMultiplier <= 1.6, "adaptive: bounded multiplier");
            Assert(learned.SuggestedDailyCapacityMinutes <= adState.Settings.DailyCapacityMinutes, "adaptive: never increases manual capacity");

            // ---------- 5. SimulationEngine ----------
            AegisState simState = NewState();
            ProjectItem thesis = new ProjectItem { Title = "Thesis", Status = "active", Importance = 5 };
            simState.Projects.Add(thesis);
            TaskItem draft = MakeTask("Draft", 5, now + 2 * Day, now, 600);
            draft.ProjectId = thesis.Id;
            simState.Tasks.Add(draft);
            SimulationResult sim = SimulationEngine.Evaluate(simState, new SimulationScenario
            {
                Kind = "add_project",
                Title = "Extra event",
                AddedMinutes = 500,
                DueAt = now + 3 * Day
            }, now);
            Assert(!sim.Feasible, "simulation: overload detected");
            Assert(sim.RemainingCapacityDelta < 0, "simulation: negative capacity delta");
            AssertEqual(1, simState.Projects.Count, "simulation: does not mutate live state");

            // ---------- 6. SecretaryEngine ----------
            AegisState secState = NewState();
            CalendarEvent ev1 = new CalendarEvent { Title = "Meeting A", StartAt = now + 3600000L, EndAt = now + 7200000L, Busy = true };
            CalendarEvent ev2 = new CalendarEvent { Title = "Meeting B", StartAt = now + 5400000L, EndAt = now + 9000000L, Busy = true };
            CalendarEvent removed = new CalendarEvent { Title = "Cancelled sync", StartAt = now + 10800000L, EndAt = now + 16200000L, Busy = true };
            secState.Events.Add(ev1);
            secState.Events.Add(ev2);
            List<SecretarySignal> signals = SecretaryEngine.Scan(secState, now, new List<CalendarEvent> { ev1, ev2, removed });
            Assert(signals.Any(s => s.Kind == "calendar_conflict"), "secretary: detects overlap");
            Assert(signals.Any(s => s.Kind == "freed_block" && s.Detail.Contains("Cancelled sync")), "secretary: detects freed block");

            // ---------- 7. SyncConflict detection ----------
            AegisState local = NewState();
            AegisState remote = NewState();
            local.Tasks.Add(new TaskItem { Id = "c1", Title = "Draft", UpdatedAt = now, Deleted = false });
            remote.Tasks.Add(new TaskItem { Id = "c1", Title = "Draft", UpdatedAt = now + 60000L, Deleted = true });
            StateMerger.Merge(local, remote);
            Assert(local.Tasks[0].Deleted, "sync: LWW delete wins");
            AssertEqual(1, local.SyncConflicts.Count, "sync: concurrent delete/edit conflict logged");

            // ---------- 8. Activity retention pruning ----------
            AegisState pruneState = NewState();
            pruneState.Settings.ActivityRetentionDays = 30;
            pruneState.Activities.Add(new ActivityRecord { AppName = "Old", StartedAt = now - 45 * Day, Minutes = 10 });
            pruneState.Activities.Add(new ActivityRecord { AppName = "Recent", StartedAt = now - 2 * Day, Minutes = 10 });
            int pruned = StateQuery.PruneOldActivities(pruneState, now);
            AssertEqual(1, pruned, "retention: prunes old activity only");
            AssertEqual(1, pruneState.Activities.Count, "retention: keeps recent activity");
        }
    }
}
