using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Aegis.Windows.Tests
{
    internal static partial class CoreTests
    {
        private const long Day = 86400000L;

        private static void AssertThrows<T>(Action action, string name) where T : Exception
        {
            _checks++;
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException("Failed: " + name + " (threw " + exception.GetType().Name + " instead of " + typeof(T).Name + ": " + exception.Message + ")");
            }
            throw new InvalidOperationException("Failed: " + name + " (no exception thrown)");
        }

        private static string TempDir(string label)
        {
            string dir = Path.Combine(Path.GetTempPath(), "aegis-tests", label + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static int FreeTcpPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static TaskItem MakeTask(string title, int importance, long dueAt, long createdAt, int estimate)
        {
            TaskItem task = new TaskItem();
            task.Title = title;
            task.Status = "open";
            task.Importance = importance;
            task.DueAt = dueAt;
            task.CreatedAt = createdAt;
            task.UpdatedAt = createdAt;
            task.EstimateMinutes = estimate;
            return task;
        }

        private static void RunEngineTests(long now)
        {
            // ---------- Priority ----------
            AegisState state = NewState();
            TaskItem soon = MakeTask("Report", 3, now + 12 * 3600000L, now, 0);
            state.Tasks.Add(soon);
            PriorityBreakdown breakdown = PriorityEngine.Explain(state, soon, now);
            AssertEqual(71.0, breakdown.Score, "priority: importance 3 due within 24h");
            AssertEqual("High", breakdown.Label, "priority label high");
            Assert(breakdown.Reasons.Any(r => r.Contains("due within 24 hours")), "priority reason: due soon");
            Assert(breakdown.Reasons.Any(r => r.Contains("importance 3/5")), "priority reason: importance");

            TaskItem critical = MakeTask("Critical", 5, now - 2 * Day, now, 0);
            state.Tasks.Add(critical);
            PriorityBreakdown criticalBreakdown = PriorityEngine.Explain(state, critical, now);
            AssertEqual(113.0, criticalBreakdown.Score, "priority: overdue importance 5 score");
            AssertEqual("Critical", criticalBreakdown.Label, "priority label critical");
            Assert(criticalBreakdown.Reasons.Any(r => r.Contains("overdue by 2 day")), "priority reason: overdue days");

            TaskItem done = MakeTask("Finished", 5, 0, now, 0);
            done.Status = "done";
            AssertEqual("Done", PriorityEngine.Explain(state, done, now).Label, "closed task label");

            AegisState linked = NewState();
            GoalItem goal = new GoalItem();
            goal.Title = "Graduate";
            goal.Importance = 4;
            linked.Goals.Add(goal);
            ProjectItem project = new ProjectItem();
            project.Title = "Thesis";
            project.Importance = 5;
            project.Deadline = now + 3 * Day;
            project.GoalId = goal.Id;
            linked.Projects.Add(project);
            TaskItem small = MakeTask("Quick errand", 1, 0, now, 10);
            small.ProjectId = project.Id;
            small.Tags.Add("urgent");
            linked.Tasks.Add(small);
            PriorityBreakdown linkedBreakdown = PriorityEngine.Explain(linked, small, now);
            // 12 (importance 1) + 15 (project 5) + 4 (deadline near) + 8 (goal 4) + 2 (quick win) + 10 (urgent tag)
            AssertEqual(51.0, linkedBreakdown.Score, "priority: project, goal, quick win and urgent modifiers");
            AssertEqual("Medium", linkedBreakdown.Label, "priority label medium");
            Assert(linkedBreakdown.Reasons.Any(r => r.Contains("project 'Thesis'")), "priority reason: project");
            Assert(linkedBreakdown.Reasons.Any(r => r.Contains("goal 'Graduate'")), "priority reason: goal");
            Assert(linkedBreakdown.Reasons.Any(r => r.Contains("quick win")), "priority reason: quick win");
            Assert(linkedBreakdown.Reasons.Any(r => r.Contains("urgent")), "priority reason: urgent tag");
            AssertEqual(51.0, PriorityEngine.Score(linked, small, now), "priority Score shortcut");

            // ---------- Capacity: day availability ----------
            AegisState availabilityState = NewState();
            DayAvailability thursday = CapacityEngine.GetDayAvailability(availabilityState, new DateTime(2026, 12, 31), now);
            Assert(thursday.WorkingDay, "availability: Thursday is a working day");
            AssertEqual(240, thursday.CapacityMinutes, "availability: daily capacity");
            AssertEqual(240, thursday.AvailableMinutes, "availability: capacity caps free time");
            AssertEqual(1, thursday.FreeIntervals.Count, "availability: one free interval");
            AssertEqual(600, thursday.FreeIntervals[0].Start, "availability: today starts at current time rounded up");
            AssertEqual(1020, thursday.FreeIntervals[0].End, "availability: window ends at 17:00");

            availabilityState.Settings.DailyCapacityMinutes = 600;
            CalendarEvent lecture = new CalendarEvent();
            lecture.Title = "Lecture";
            lecture.StartAt = TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 31, 11, 0, 0));
            lecture.EndAt = TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 31, 12, 0, 0));
            lecture.Busy = true;
            availabilityState.Events.Add(lecture);
            CalendarEvent allDay = new CalendarEvent();
            allDay.Title = "Conference";
            allDay.AllDay = true;
            allDay.Busy = false;
            allDay.StartAt = TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 31, 0, 0, 0));
            allDay.EndAt = TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 0, 0, 0));
            availabilityState.Events.Add(allDay);
            DayAvailability withEvent = CapacityEngine.GetDayAvailability(availabilityState, new DateTime(2026, 12, 31), now);
            AssertEqual(360, withEvent.AvailableMinutes, "availability: busy event reduces free time");
            AssertEqual(60, withEvent.EventMinutes, "availability: event minutes");
            AssertEqual(2, withEvent.FreeIntervals.Count, "availability: event splits free time");
            AssertEqual(660, withEvent.FreeIntervals[0].End, "availability: first free interval ends at event start");
            AssertEqual(720, withEvent.FreeIntervals[1].Start, "availability: second free interval starts at event end");
            AssertEqual(2, withEvent.EventSummaries.Count, "availability: all-day event summarized");
            Assert(withEvent.EventSummaries.Any(s => s.Contains("Conference (all day)")), "availability: all-day summary text");

            availabilityState.Settings.BufferMinutes = 10;
            DayAvailability withBuffer = CapacityEngine.GetDayAvailability(availabilityState, new DateTime(2026, 12, 31), now);
            AssertEqual(350, withBuffer.AvailableMinutes, "availability: buffer minutes reserved");

            DayAvailability saturday = CapacityEngine.GetDayAvailability(availabilityState, new DateTime(2027, 1, 2), now);
            Assert(!saturday.WorkingDay, "availability: Saturday is a non-working day");
            AssertEqual(60, saturday.CapacityMinutes, "availability: weekend capacity");
            AssertEqual(50, saturday.AvailableMinutes, "availability: weekend capacity minus buffer");
            AssertEqual(540, saturday.FreeIntervals[0].Start, "availability: future day uses full window start");

            DayAvailability yesterday = CapacityEngine.GetDayAvailability(availabilityState, new DateTime(2026, 12, 30), now);
            AssertEqual(0, yesterday.AvailableMinutes, "availability: past day has no capacity");
            AssertEqual(0, yesterday.FreeIntervals.Count, "availability: past day has no free intervals");

            // ---------- Capacity: planning ----------
            AegisState planState = NewState();
            TaskItem bigTask = MakeTask("A", 5, TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 17, 0, 0)), now, 300);
            TaskItem laterTask = MakeTask("C", 3, TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 2, 12, 0, 0)), now, 200);
            TaskItem noDeadline = MakeTask("B", 3, 0, now, 100);
            planState.Tasks.Add(noDeadline);
            planState.Tasks.Add(laterTask);
            planState.Tasks.Add(bigTask);

            PlanResult twoDays = CapacityEngine.BuildPlan(planState, now, 2);
            AssertEqual(2, twoDays.Days.Count, "plan: two days");
            AssertEqual(480, twoDays.TotalAvailableMinutes, "plan: total available");
            AssertEqual(300, twoDays.TotalDueMinutes, "plan: total work due inside horizon");
            DayPlan firstDay = twoDays.Days[0];
            AssertEqual("2026-12-31", firstDay.DateKey, "plan: first day key");
            AssertEqual(240, firstDay.PlannedMinutes, "plan: first day fully allocated");
            AssertEqual(1.0, firstDay.LoadRatio, "plan: first day load ratio");
            AssertEqual(1, firstDay.Items.Count, "plan: first day single block");
            AssertEqual(bigTask.Id, firstDay.Items[0].TaskId, "plan: earliest deadline first");
            AssertEqual(600, firstDay.Items[0].StartMinute, "plan: first block starts now");
            AssertEqual(840, firstDay.Items[0].EndMinute, "plan: first block ends after 240 minutes");
            AssertEqual(240, firstDay.Items[0].Minutes, "plan: first block minutes");
            AssertEqual("Critical", firstDay.Items[0].PriorityLabel, "plan: block carries priority label");

            DayPlan secondDay = twoDays.Days[1];
            AssertEqual(240, secondDay.PlannedMinutes, "plan: second day fully allocated");
            AssertEqual(2, secondDay.Items.Count, "plan: second day two blocks");
            AssertEqual(bigTask.Id, secondDay.Items[0].TaskId, "plan: task split across days (rest first)");
            AssertEqual(60, secondDay.Items[0].Minutes, "plan: remaining minutes of split task");
            AssertEqual(540, secondDay.Items[0].StartMinute, "plan: second day starts at window start");
            AssertEqual(laterTask.Id, secondDay.Items[1].TaskId, "plan: next deadline after earlier deadline");
            AssertEqual(180, secondDay.Items[1].Minutes, "plan: next task partially scheduled");
            AssertEqual(600, secondDay.Items[1].StartMinute, "plan: next block is contiguous");

            AssertEqual(2, twoDays.Unscheduled.Count, "plan: two unscheduled tasks");
            UnscheduledTask unscheduledLater = twoDays.Unscheduled.First(u => u.TaskId == laterTask.Id);
            AssertEqual(20, unscheduledLater.RemainingMinutes, "plan: unscheduled remaining minutes");
            Assert(!unscheduledLater.DeadlineAtRisk, "plan: beyond horizon is not flagged at risk");
            Assert(unscheduledLater.Reason.Contains("beyond the 2-day planning horizon"), "plan: beyond-horizon reason");
            UnscheduledTask unscheduledNone = twoDays.Unscheduled.First(u => u.TaskId == noDeadline.Id);
            Assert(unscheduledNone.Reason.Contains("More open work than fits"), "plan: no-deadline unscheduled reason");
            Assert(!unscheduledNone.DeadlineAtRisk, "plan: no-deadline task not flagged at risk");

            PlanResult threeDays = CapacityEngine.BuildPlan(planState, now, 3);
            AssertEqual(540, threeDays.TotalAvailableMinutes, "plan: three days includes weekend capacity");
            DayPlan thirdDay = threeDays.Days[2];
            AssertEqual(60, thirdDay.AvailableMinutes, "plan: Saturday capacity");
            AssertEqual(60, thirdDay.PlannedMinutes, "plan: Saturday fully planned");
            AssertEqual(laterTask.Id, thirdDay.Items[0].TaskId, "plan: Saturday schedules remaining deadline work");
            AssertEqual(20, thirdDay.Items[0].Minutes, "plan: Saturday finishes task C");
            AssertEqual(noDeadline.Id, thirdDay.Items[1].TaskId, "plan: Saturday schedules flexible work with leftover");
            AssertEqual(40, thirdDay.Items[1].Minutes, "plan: Saturday gives leftover capacity");
            AssertEqual(560, thirdDay.Items[1].StartMinute, "plan: flexible block follows deadline block");
            AssertEqual(1, threeDays.Unscheduled.Count, "plan: one task remains unscheduled");
            AssertEqual(60, threeDays.Unscheduled[0].RemainingMinutes, "plan: remaining flexible minutes unscheduled");

            AegisState cappedState = NewState();
            TaskItem midday = MakeTask("Midday", 4, TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 31, 11, 0, 0)), now, 120);
            cappedState.Tasks.Add(midday);
            PlanResult capped = CapacityEngine.BuildPlan(cappedState, now, 1);
            AssertEqual(60, capped.Days[0].PlannedMinutes, "plan: deadline time caps same-day scheduling");
            AssertEqual(660, capped.Days[0].Items[0].EndMinute, "plan: block ends at deadline minute");
            AssertEqual(1, capped.Unscheduled.Count, "plan: work beyond deadline time is unscheduled");
            AssertEqual(60, capped.Unscheduled[0].RemainingMinutes, "plan: capped remaining minutes");
            Assert(capped.Unscheduled[0].DeadlineAtRisk, "plan: deadline-at-risk flag");
            Assert(capped.Unscheduled[0].Reason.Contains("Not enough free capacity before its deadline"), "plan: deadline-at-risk reason");

            // Overdue tasks are scheduled today rather than skipped.
            AegisState overduePlanState = NewState();
            TaskItem overduePlanTask = MakeTask("Overdue report", 4, now - 2 * Day, now - 4 * Day, 90);
            overduePlanState.Tasks.Add(overduePlanTask);
            PlanResult overduePlan = CapacityEngine.BuildPlan(overduePlanState, now, 3);
            AssertEqual(90, overduePlan.TotalDueMinutes, "plan: overdue task counts in due minutes");
            AssertEqual(90, overduePlan.Days[0].PlannedMinutes, "plan: overdue task scheduled today");
            AssertEqual(overduePlanTask.Id, overduePlan.Days[0].Items[0].TaskId, "plan: overdue task id scheduled");
            AssertEqual(0, overduePlan.Unscheduled.Count, "plan: overdue task not dropped as unscheduled");

            // ---------- Capacity: overcommitment ----------
            AegisState overState = NewState();
            long fridayFive = TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 17, 0, 0));
            overState.Tasks.Add(MakeTask("X", 5, fridayFive, now, 700));
            overState.Tasks.Add(MakeTask("Y", 3, fridayFive, now, 200));
            List<RiskWarning> overWarnings = CapacityEngine.DetectOvercommitment(overState, now, 7);
            AssertEqual(1, overWarnings.Count, "overcommit: one warning");
            AssertEqual("overcommit", overWarnings[0].Kind, "overcommit: kind");
            AssertEqual(2, overWarnings[0].Severity, "overcommit: severity from worst ratio");
            Assert(overWarnings[0].Detail.Contains("900 minutes"), "overcommit: detail demand");
            Assert(overWarnings[0].Detail.Contains("480 minutes"), "overcommit: detail capacity");
            Assert(overWarnings[0].Detail.Contains("188%"), "overcommit: detail ratio percent");
            Assert(overWarnings[0].Detail.Contains("4 of the next 7 days are over capacity"), "overcommit: overloaded day count");

            AegisState lightState = NewState();
            lightState.Tasks.Add(MakeTask("Small", 3, fridayFive, now, 60));
            AssertEqual(0, CapacityEngine.DetectOvercommitment(lightState, now, 7).Count, "overcommit: light load has no warning");

            // ---------- Risk detection ----------
            AegisState riskState = NewState();
            TaskItem overdueTwo = MakeTask("Overdue two days", 3, now - 2 * Day, now - 4 * Day, 30);
            TaskItem overdueHigh = MakeTask("Urgent overdue", 4, now - 3600000L, now - 4 * Day, 30);
            riskState.Tasks.Add(overdueTwo);
            riskState.Tasks.Add(overdueHigh);
            List<RiskWarning> overdueWarnings = RiskEngine.DetectOverdue(riskState, now);
            AssertEqual(2, overdueWarnings.Count, "risk: two overdue warnings");
            AssertEqual(2, overdueWarnings.First(w => w.TargetId == overdueTwo.Id).Severity, "risk: overdue severity 2");
            AssertEqual(3, overdueWarnings.First(w => w.TargetId == overdueHigh.Id).Severity, "risk: overdue importance 4 severity 3");
            Assert(overdueWarnings.First(w => w.TargetId == overdueTwo.Id).Detail.Contains("2 day(s) ago"), "risk: overdue detail days");
            Assert(overdueWarnings.First(w => w.TargetId == overdueHigh.Id).Detail.Contains("earlier today"), "risk: overdue earlier today");

            AegisState neglectState = NewState();
            ProjectItem neglected = new ProjectItem();
            neglected.Title = "Side project";
            neglected.Importance = 3;
            neglected.CreatedAt = now - 10 * Day;
            neglected.UpdatedAt = now - 10 * Day;
            neglectState.Projects.Add(neglected);
            GoalItem neglectedGoal = new GoalItem();
            neglectedGoal.Title = "Learn piano";
            neglectedGoal.Importance = 3;
            neglectedGoal.CreatedAt = now - 20 * Day;
            neglectedGoal.UpdatedAt = now - 20 * Day;
            neglectState.Goals.Add(neglectedGoal);
            TaskItem stale = MakeTask("Someday task", 3, 0, now - 15 * Day, 0);
            neglectState.Tasks.Add(stale);
            List<RiskWarning> neglectWarnings = RiskEngine.DetectNeglect(neglectState, now);
            AssertEqual(3, neglectWarnings.Count, "risk: neglect warnings for project, goal and stale task");
            RiskWarning projectWarning = neglectWarnings.First(w => w.TargetId == neglected.Id);
            AssertEqual("neglect", projectWarning.Kind, "risk: project neglect kind");
            AssertEqual(2, projectWarning.Severity, "risk: project neglect severity 2");
            Assert(projectWarning.Detail.Contains("Side project") && projectWarning.Detail.Contains("10 days"), "risk: project neglect detail");
            RiskWarning goalWarning = neglectWarnings.First(w => w.TargetId == neglectedGoal.Id);
            AssertEqual("neglect", goalWarning.Kind, "risk: goal neglect kind");
            AssertEqual(2, goalWarning.Severity, "risk: goal neglect severity");
            RiskWarning staleWarning = neglectWarnings.First(w => w.TargetId == stale.Id);
            AssertEqual("stale", staleWarning.Kind, "risk: stale task kind");
            AssertEqual(1, staleWarning.Severity, "risk: stale task severity 1");

            WorkLog fresh = new WorkLog();
            fresh.EntityType = "project";
            fresh.EntityId = neglected.Id;
            fresh.Minutes = 30;
            fresh.At = now - 1 * Day;
            fresh.CreatedAt = now - 1 * Day;
            neglectState.WorkLogs.Add(fresh);
            Assert(!RiskEngine.DetectNeglect(neglectState, now).Any(w => w.TargetId == neglected.Id), "risk: recent work log clears project neglect");

            // A work log on a task linked to the project also clears neglect.
            AegisState taskLogState = NewState();
            ProjectItem linkedProject = new ProjectItem();
            linkedProject.Title = "Linked";
            linkedProject.Importance = 3;
            linkedProject.CreatedAt = now - 12 * Day;
            linkedProject.UpdatedAt = now - 12 * Day;
            taskLogState.Projects.Add(linkedProject);
            TaskItem linkedTask = MakeTask("Linked task", 3, 0, now - 12 * Day, 30);
            linkedTask.ProjectId = linkedProject.Id;
            linkedTask.LastWorkedAt = now - 2 * Day;
            taskLogState.Tasks.Add(linkedTask);
            Assert(!RiskEngine.DetectNeglect(taskLogState, now).Any(w => w.Kind == "neglect"), "risk: task activity clears project neglect");

            AegisState allState = NewState();
            TaskItem a1 = MakeTask("Stale low", 3, 0, now - 15 * Day, 0);
            TaskItem a2 = MakeTask("Overdue low", 3, now - 1 * Day, now - 4 * Day, 30);
            TaskItem a3 = MakeTask("Overdue high", 5, now - 1 * Day, now - 4 * Day, 30);
            allState.Tasks.Add(a1);
            allState.Tasks.Add(a2);
            allState.Tasks.Add(a3);
            List<RiskWarning> all = RiskEngine.DetectAll(allState, now, 7);
            AssertEqual(3, all.Count, "risk: DetectAll combines sources");
            for (int i = 1; i < all.Count; i++)
                Assert(all[i - 1].Severity >= all[i].Severity, "risk: DetectAll sorted by severity");

            // ---------- Focus ----------
            AegisState emptyFocus = NewState();
            FocusSuggestion none = FocusEngine.Suggest(emptyFocus, now);
            Assert(!none.HasSuggestion, "focus: no suggestion on empty state");
            Assert(none.Message.Contains("Nothing urgent"), "focus: empty message");

            AegisState focusState = NewState();
            Run(focusState, "add task Big report yesterday high priority", now);
            Run(focusState, "add task Small admin tomorrow", now);
            FocusSuggestion suggestion = FocusEngine.Suggest(focusState, now);
            Assert(suggestion.HasSuggestion, "focus: suggestion available");
            AssertEqual("Big report", suggestion.Task.Title, "focus: overdue high priority task chosen");
            Assert(suggestion.Message.Contains("Start with 'Big report'"), "focus: message names task");
            Assert(suggestion.Message.Contains("Project") == false, "focus: message omits empty project");
            Assert(suggestion.Alternatives.Count == 1 && suggestion.Alternatives[0].Title == "Small admin", "focus: alternatives listed");
            Assert(suggestion.ShortMessage.Contains("Big report"), "focus: short message");
        }

        private static void RunBehaviorTests(long now)
        {
            AssertEqual(0, BehaviorEngine.Analyze(NewState(), now).Count, "behavior: empty state has no insights");

            // ---------- Concentration ----------
            AegisState concentration = NewState();
            ProjectItem thesis = new ProjectItem { Title = "Thesis", Status = "active", Importance = 3, CreatedAt = now - 20 * Day, UpdatedAt = now - 20 * Day };
            ProjectItem course = new ProjectItem { Title = "Course", Status = "active", Importance = 3, CreatedAt = now - 20 * Day, UpdatedAt = now - 20 * Day };
            concentration.Projects.Add(thesis);
            concentration.Projects.Add(course);
            concentration.Tasks.Add(MakeTask("Course chapter", 3, 0, now - 2 * Day, 30));
            concentration.Tasks[0].ProjectId = course.Id;
            concentration.WorkLogs.Add(new WorkLog { EntityType = "project", EntityId = thesis.Id, Minutes = 200, At = now - Day, CreatedAt = now - Day });
            concentration.WorkLogs.Add(new WorkLog { EntityType = "project", EntityId = course.Id, Minutes = 40, At = now - Day, CreatedAt = now - Day });
            Dictionary<string, int> byProject = BehaviorEngine.WorkMinutesByProject(concentration, now - 14 * Day, now);
            AssertEqual(200, byProject[thesis.Id], "behavior: work minutes by project top");
            AssertEqual(40, byProject[course.Id], "behavior: work minutes by project other");
            List<BehavioralInsight> concentrationInsights = BehaviorEngine.Analyze(concentration, now);
            BehavioralInsight concentrated = concentrationInsights.FirstOrDefault(i => i.Id == "project-concentration");
            Assert(concentrated != null, "behavior: concentration insight present");
            AssertEqual("concentration", concentrated.Category, "behavior: concentration category");
            AssertEqual(3, concentrated.Severity, "behavior: concentration severity");
            Assert(concentrated.Detail.Contains("83%") && concentrated.Detail.Contains("200 of 240 minutes"), "behavior: concentration detail");
            Assert(concentrated.Detail.Contains("Course"), "behavior: concentration names pressured project");
            Assert(!concentrationInsights.Any(i => i.Id == "neglect"), "behavior: recent logs prevent neglect insight");

            // ---------- Repeated rescheduling ----------
            AegisState rescheduling = NewState();
            TaskItem essay = MakeTask("Essay", 3, 0, now - 3 * Day, 60);
            essay.RescheduleCount = 2;
            rescheduling.Tasks.Add(essay);
            BehavioralInsight rescheduleInsight = BehaviorEngine.Analyze(rescheduling, now).FirstOrDefault(i => i.Id == "repeated-rescheduling");
            Assert(rescheduleInsight != null, "behavior: rescheduling insight present");
            AssertEqual(2, rescheduleInsight.Severity, "behavior: rescheduling severity");
            Assert(rescheduleInsight.Detail.Contains("'Essay' (2)"), "behavior: rescheduling detail");
            Assert(rescheduleInsight.Recommendation.Contains("15-minute first step"), "behavior: rescheduling recommendation");

            // ---------- Avoidance ----------
            AegisState avoidance = NewState();
            TaskItem importantTask = MakeTask("Thesis draft", 5, 0, now - 8 * Day, 120);
            TaskItem lowTask = MakeTask("Tidy desk", 1, 0, now - 2 * Day, 30);
            avoidance.Tasks.Add(importantTask);
            avoidance.Tasks.Add(lowTask);
            avoidance.WorkLogs.Add(new WorkLog { EntityType = "task", EntityId = lowTask.Id, Minutes = 90, At = now - Day, CreatedAt = now - Day });
            BehavioralInsight avoidanceInsight = BehaviorEngine.Analyze(avoidance, now).FirstOrDefault(i => i.Id == "important-work-avoidance");
            Assert(avoidanceInsight != null, "behavior: avoidance insight present");
            AssertEqual(2, avoidanceInsight.Severity, "behavior: avoidance severity");
            Assert(avoidanceInsight.Detail.Contains("Thesis draft") && avoidanceInsight.Detail.Contains("8 day(s)") && avoidanceInsight.Detail.Contains("90 minutes"), "behavior: avoidance detail");

            // ---------- Distraction ----------
            AegisState distraction = NewState();
            distraction.Activities.Add(new ActivityRecord { AppName = "YouTube", Category = "distraction", Minutes = 60, StartedAt = now - Day, UpdatedAt = now - Day, DeviceName = "Laptop" });
            distraction.Activities.Add(new ActivityRecord { AppName = "YouTube", Category = "distraction", Minutes = 40, StartedAt = now - 2 * Day, UpdatedAt = now - 2 * Day, DeviceName = "Phone" });
            distraction.Activities.Add(new ActivityRecord { AppName = "VS Code", Category = "focus", Minutes = 100, StartedAt = now - Day, UpdatedAt = now - Day, DeviceName = "Laptop" });
            List<BehavioralInsight> distractionInsights = BehaviorEngine.Analyze(distraction, now);
            BehavioralInsight distractionInsight = distractionInsights.FirstOrDefault(i => i.Id == "distraction-share");
            Assert(distractionInsight != null, "behavior: distraction insight present");
            AssertEqual(3, distractionInsight.Severity, "behavior: distraction severity");
            Assert(distractionInsight.Detail.Contains("50%") && distractionInsight.Detail.Contains("100 of 200 minutes"), "behavior: distraction detail");
            Assert(distractionInsight.Detail.Contains("YouTube 100 min"), "behavior: distraction top app");
            Assert(!distractionInsights.Any(i => i.Id == "focus-strength"), "behavior: no focus strength insight at 50%");

            // ---------- Late-night work ----------
            AegisState lateNight = NewState();
            long late1 = TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 28, 23, 0, 0));
            long late2 = TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 30, 0, 30, 0));
            lateNight.WorkLogs.Add(new WorkLog { EntityType = "general", Minutes = 60, At = late1, CreatedAt = late1 });
            lateNight.WorkLogs.Add(new WorkLog { EntityType = "general", Minutes = 70, At = late2, CreatedAt = late2 });
            BehavioralInsight lateInsight = BehaviorEngine.Analyze(lateNight, now).FirstOrDefault(i => i.Id == "late-night-load");
            Assert(lateInsight != null, "behavior: late-night insight present");
            AssertEqual(2, lateInsight.Severity, "behavior: late-night severity");
            Assert(lateInsight.Detail.Contains("2 nights") && lateInsight.Detail.Contains("130 late minutes"), "behavior: late-night detail");

            // ---------- Focus strength ----------
            AegisState focusStrength = NewState();
            focusStrength.Activities.Add(new ActivityRecord { AppName = "VS Code", Category = "focus", Minutes = 140, StartedAt = now - Day, UpdatedAt = now - Day });
            focusStrength.Activities.Add(new ActivityRecord { AppName = "Zoom", Category = "neutral", Minutes = 40, StartedAt = now - Day, UpdatedAt = now - Day });
            BehavioralInsight focusInsight = BehaviorEngine.Analyze(focusStrength, now).FirstOrDefault(i => i.Id == "focus-strength");
            Assert(focusInsight != null, "behavior: focus strength insight present");
            AssertEqual("positive", focusInsight.Category, "behavior: focus strength category");
            Assert(focusInsight.Detail.Contains("78%"), "behavior: focus strength detail");

            // ---------- Backlog growth ----------
            AegisState backlog = NewState();
            for (int i = 0; i < 6; i++) backlog.Tasks.Add(MakeTask("Backlog " + i, 3, 0, now - Day, 30));
            BehavioralInsight backlogInsight = BehaviorEngine.Analyze(backlog, now).FirstOrDefault(i => i.Id == "backlog-growth");
            Assert(backlogInsight != null, "behavior: backlog insight present");
            AssertEqual(2, backlogInsight.Severity, "behavior: backlog severity");
            Assert(backlogInsight.Detail.Contains("added 6 tasks and completed 0"), "behavior: backlog detail");

            // ---------- Overcommit and neglect insights ----------
            AegisState over = NewState();
            long fridayFive = TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 17, 0, 0));
            over.Tasks.Add(MakeTask("X", 5, fridayFive, now, 700));
            over.Tasks.Add(MakeTask("Y", 3, fridayFive, now, 200));
            BehavioralInsight overInsight = BehaviorEngine.Analyze(over, now).FirstOrDefault(i => i.Id == "overcommitment");
            Assert(overInsight != null, "behavior: overcommit insight present");
            AssertEqual("overcommit", overInsight.Category, "behavior: overcommit category");
            AssertEqual(2, overInsight.Severity, "behavior: overcommit severity");

            AegisState neglectedState = NewState();
            neglectedState.Projects.Add(new ProjectItem { Title = "Side project", Status = "active", Importance = 4, CreatedAt = now - 10 * Day, UpdatedAt = now - 10 * Day });
            BehavioralInsight neglectInsight = BehaviorEngine.Analyze(neglectedState, now).FirstOrDefault(i => i.Id == "neglect");
            Assert(neglectInsight != null, "behavior: neglect insight present");
            Assert(neglectInsight.Detail.Contains("Side project"), "behavior: neglect detail");

            // ---------- Activity classifier and analytics ----------
            List<ActivityRule> defaults = SharedSettings.DefaultActivityRules();
            AssertEqual("distraction", ActivityClassifier.Classify("YouTube - Google Chrome", defaults), "activity: default distraction rule");
            AssertEqual("focus", ActivityClassifier.Classify("Visual Studio Code", defaults), "activity: default focus rule");
            AssertEqual("neutral", ActivityClassifier.Classify("Zoom Meeting", defaults), "activity: explicit neutral rule");
            AssertEqual("neutral", ActivityClassifier.Classify("Some Unknown App", defaults), "activity: unmatched app is neutral");
            AssertEqual("neutral", ActivityClassifier.Classify("", defaults), "activity: empty is neutral");
            List<ActivityRule> ordered = new List<ActivityRule> { new ActivityRule("chrome", "focus"), new ActivityRule("youtube", "distraction") };
            AssertEqual("focus", ActivityClassifier.Classify("YouTube on Chrome", ordered), "activity: first matching rule wins");
            AssertEqual("neutral", ActivityClassifier.NormalizeCategory("whatever"), "activity: unknown category normalized");

            List<ActivityRule> parsedRules = ActivityClassifier.ParseRules("# comment\r\nyoutube = distraction\nslack: focus\ninvalid line\n  code=focus  \nany=weird");
            AssertEqual(4, parsedRules.Count, "activity: parsed rule count (comments and invalid lines skipped)");
            AssertEqual("youtube", parsedRules[0].Pattern, "activity: parsed pattern normalized");
            AssertEqual("focus", parsedRules[1].Category, "activity: colon separator accepted");
            AssertEqual("code", parsedRules[2].Pattern, "activity: trimmed pattern");
            AssertEqual("focus", parsedRules[2].Category, "activity: equals separator accepted");
            AssertEqual("neutral", parsedRules[3].Category, "activity: invalid category normalized to neutral");
            string formattedRules = ActivityClassifier.FormatRules(parsedRules);
            AssertEqual(4, ActivityClassifier.ParseRules(formattedRules).Count, "activity: rules format roundtrip");
            AssertDefaultRulesUnchanged(defaults);

            AegisState activityState = NewState();
            activityState.Activities.Add(new ActivityRecord { AppName = "VS Code", Category = "focus", Minutes = 30, StartedAt = now - Day, UpdatedAt = now - Day, DeviceName = "Laptop" });
            activityState.Activities.Add(new ActivityRecord { AppName = "YouTube", Category = "distraction", Minutes = 45, StartedAt = now - Day, UpdatedAt = now - Day, DeviceName = "Phone" });
            activityState.Activities.Add(new ActivityRecord { AppName = "Zoom", Category = "neutral", Minutes = 15, StartedAt = now - Day, UpdatedAt = now - Day, DeviceName = "Laptop" });
            activityState.Activities.Add(new ActivityRecord { AppName = "Old", Category = "focus", Minutes = 90, StartedAt = now - 10 * Day, UpdatedAt = now - 10 * Day, DeviceName = "Laptop" });
            activityState.Activities.Add(new ActivityRecord { AppName = "Deleted", Category = "focus", Minutes = 90, StartedAt = now - Day, UpdatedAt = now - Day, Deleted = true });
            ActivitySummary summary = ActivityAnalytics.Summarize(activityState, now - 2 * Day, now);
            AssertEqual(90, summary.TotalMinutes, "activity: summary total in range");
            AssertEqual(30, summary.FocusMinutes, "activity: summary focus");
            AssertEqual(45, summary.DistractionMinutes, "activity: summary distraction");
            AssertEqual(15, summary.NeutralMinutes, "activity: summary neutral");
            AssertEqual(0.5, summary.DistractionRatio, "activity: summary distraction ratio");
            AssertEqual(3, summary.Apps.Count, "activity: summary app count");
            AssertEqual("YouTube", summary.Apps[0].AppName, "activity: top app first");
            AssertEqual(45, summary.Apps[0].Minutes, "activity: top app minutes");
            AssertEqual(45, summary.DeviceMinutes["Laptop"], "activity: device minutes laptop");
            AssertEqual(45, summary.DeviceMinutes["Phone"], "activity: device minutes phone");
        }

        private static void AssertDefaultRulesUnchanged(List<ActivityRule> defaults)
        {
            Assert(defaults.Any(r => r.Pattern == "youtube" && r.Category == "distraction"), "activity: default rules include youtube distraction");
            Assert(defaults.Any(r => r.Pattern == "code" && r.Category == "focus"), "activity: default rules include code focus");
        }

        private const string VectorPassphrase = "aegis-test-passphrase";
        private const string VectorPlaintext = "{\"hello\":\"aegis\",\"n\":1}";
        private const string VectorEnvelope = @"{""v"":1,""alg"":""PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256"",""salt"":""AQIDBAUGBwgJCgsMDQ4PEA=="",""iv"":""oKGio6SlpqeoqaqrrK2urw=="",""data"":""m9JCLGqVYDz/uQalf7O/3T6zuGwqoQuCWWW0SpzA6zg="",""mac"":""+wGIuV9HTV55ItZ1c0lz53+X7KJUOTYphLFLwRS2ULA=""}";

        private static void RunSyncTests(long now)
        {
            AegisState calendarLocal = NewState();
            AegisState calendarPeer = NewState();
            CalendarEvent originalEvent = new CalendarEvent {
                Source = "google", CalendarId = "primary", ExternalId = "fixture", Title = "Earlier meeting",
                StartAt = now + 3600000L, EndAt = now + 7200000L, UpdatedAt = now
            };
            CalendarEvent peerEvent = new CalendarEvent {
                Source = "google", CalendarId = "primary", ExternalId = "fixture", Title = "Updated meeting",
                StartAt = now + 7200000L, EndAt = now + 10800000L, UpdatedAt = now + 1000L
            };
            calendarLocal.Events.Add(originalEvent);
            calendarPeer.Events.Add(peerEvent);
            StateMerger.Merge(calendarLocal, calendarPeer);
            AssertEqual(1, calendarLocal.Events.Count, "sync: independently imported calendar event is not duplicated");
            AssertEqual(originalEvent.Id, calendarLocal.Events[0].Id, "sync: preserve the local event ID");
            AssertEqual("Updated meeting", calendarLocal.Events[0].Title, "sync: newest calendar event wins");

            string passphrase = "correct horse battery staple";
            string plain = "Aegis sync \u2713 \u2014 line\n2 \"quoted\"";
            string envelope = SyncCodec.Encrypt(plain, passphrase);
            AssertEqual(plain, SyncCodec.Decrypt(envelope, passphrase), "sync: codec roundtrip");
            Assert(envelope.Contains("\"v\":1") && envelope.Contains("PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256"), "sync: envelope algorithm label");
            Assert(!envelope.Contains("Aegis sync"), "sync: envelope does not leak plaintext");
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt(envelope, "wrong passphrase"), "sync: wrong passphrase rejected");
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt(envelope, ""), "sync: empty passphrase rejected");
            AssertThrows<ArgumentException>(() => SyncCodec.Encrypt("data", ""), "sync: encrypt requires passphrase");

            SyncEnvelope tamperedData = LocalStore.Deserialize<SyncEnvelope>(envelope);
            byte[] dataBytes = Convert.FromBase64String(tamperedData.data);
            dataBytes[0] ^= 0x01;
            tamperedData.data = Convert.ToBase64String(dataBytes);
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt(LocalStore.Serialize(tamperedData), passphrase), "sync: tampered ciphertext rejected");

            SyncEnvelope tamperedMac = LocalStore.Deserialize<SyncEnvelope>(envelope);
            byte[] macBytes = Convert.FromBase64String(tamperedMac.mac);
            macBytes[5] ^= 0x80;
            tamperedMac.mac = Convert.ToBase64String(macBytes);
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt(LocalStore.Serialize(tamperedMac), passphrase), "sync: tampered MAC rejected");

            SyncEnvelope movedIv = LocalStore.Deserialize<SyncEnvelope>(envelope);
            byte[] ivBytes = Convert.FromBase64String(movedIv.iv);
            ivBytes[0] ^= 0x01;
            movedIv.iv = Convert.ToBase64String(ivBytes);
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt(LocalStore.Serialize(movedIv), passphrase), "sync: tampered IV rejected");

            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt("not json at all", passphrase), "sync: malformed envelope rejected");
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt("{\"v\":1}", passphrase), "sync: missing fields rejected");
            AssertThrows<SyncAuthException>(() => SyncCodec.Decrypt("{\"v\":2,\"alg\":\"x\",\"salt\":\"\",\"iv\":\"\",\"data\":\"\",\"mac\":\"\"}", passphrase), "sync: wrong version rejected");

            // Deterministic cross-language vector (also implemented in the Android JUnit tests).
            byte[] salt = new byte[16];
            byte[] iv = new byte[16];
            for (int i = 0; i < 16; i++) { salt[i] = (byte)(i + 1); iv[i] = (byte)(0xA0 + i); }
            string vector = SyncCodec.EncryptWith(VectorPlaintext, VectorPassphrase, salt, iv);
            AssertEqual(VectorPlaintext, SyncCodec.Decrypt(vector, VectorPassphrase), "sync: vector decrypts");
            AssertEqual(VectorEnvelope, vector, "sync: deterministic envelope matches cross-language vector");

            // ---------- Merge ----------
            AegisState local = NewState();
            local.Tasks.Add(new TaskItem { Id = "t1", Title = "Old", Status = "open", Importance = 3, CreatedAt = 50, UpdatedAt = 100 });
            AegisState incoming = NewState();
            incoming.Tasks.Add(new TaskItem { Id = "t1", Title = "New", Status = "open", Importance = 4, CreatedAt = 50, UpdatedAt = 200 });
            incoming.Tasks.Add(new TaskItem { Id = "t2", Title = "Remote only", Status = "open", CreatedAt = 150, UpdatedAt = 150 });
            incoming.Memories.Add(new MemoryItem { Id = "m1", Title = "Remote memory", Content = "Remember", CreatedAt = 150, UpdatedAt = 150 });
            incoming.Settings.UserName = "Remote";
            incoming.Settings.UpdatedAt = 500;
            int changed = StateMerger.Merge(local, incoming);
            AssertEqual(4, changed, "merge: changed count (task updated, task added, memory added, settings)");
            AssertEqual("New", local.Tasks.First(t => t.Id == "t1").Title, "merge: newer task wins");
            AssertEqual(4, local.Tasks.First(t => t.Id == "t1").Importance, "merge: newer task fields win");
            Assert(local.Tasks.Any(t => t.Id == "t2" && t.Title == "Remote only"), "merge: new task added");
            Assert(local.Memories.Any(m => m.Id == "m1"), "merge: new memory added");
            AssertEqual("Remote", local.Settings.UserName, "merge: newer settings win");

            AegisState older = NewState();
            older.Tasks.Add(new TaskItem { Id = "t1", Title = "Stale", Status = "open", UpdatedAt = 150 });
            older.Settings.UserName = "Stale";
            older.Settings.UpdatedAt = 400;
            AssertEqual(0, StateMerger.Merge(local, older), "merge: older incoming changes ignored");
            AssertEqual("New", local.Tasks.First(t => t.Id == "t1").Title, "merge: older task not applied");
            AssertEqual("Remote", local.Settings.UserName, "merge: older settings not applied");

            AegisState tombstone = NewState();
            tombstone.Tasks.Add(new TaskItem { Id = "t1", Title = "New", Status = "open", Deleted = true, UpdatedAt = 300 });
            AssertEqual(1, StateMerger.Merge(local, tombstone), "merge: newer tombstone applied");
            Assert(local.Tasks.First(t => t.Id == "t1").Deleted, "merge: task marked deleted");
            Assert(!local.Tasks.First(t => t.Id == "t1").IsOpen, "merge: tombstoned task is not open");

            AegisState olderTombstone = NewState();
            olderTombstone.Tasks.Add(new TaskItem { Id = "t1", Title = "New", Status = "open", Deleted = false, UpdatedAt = 250 });
            AssertEqual(0, StateMerger.Merge(local, olderTombstone), "merge: older resurrection ignored");
            Assert(local.Tasks.First(t => t.Id == "t1").Deleted, "merge: tombstone survives older update");

            // ---------- Sync protocol between two stores ----------
            string dirA = TempDir("proto-a");
            string dirB = TempDir("proto-b");
            LocalStore storeA = new LocalStore(dirA);
            storeA.Load();
            LocalStore storeB = new LocalStore(dirB);
            storeB.Load();
            storeA.State.Tasks.Add(new TaskItem { Id = "a1", Title = "From A", Status = "open", Importance = 3, CreatedAt = 1000, UpdatedAt = 1000 });
            storeB.State.Tasks.Add(new TaskItem { Id = "b1", Title = "From B", Status = "open", Importance = 3, CreatedAt = 900, UpdatedAt = 900 });
            storeB.SaveState();

            string request = SyncCodec.Encrypt(LocalStore.Serialize(storeA.State), passphrase);
            string response = SyncProtocol.ProcessEnvelope(storeB, request, passphrase);
            AegisState mergedFromHost = LocalStore.Deserialize<AegisState>(SyncCodec.Decrypt(response, passphrase));
            Assert(mergedFromHost.Tasks.Any(t => t.Id == "a1") && mergedFromHost.Tasks.Any(t => t.Id == "b1"), "protocol: response contains merged state");
            Assert(storeB.State.Tasks.Any(t => t.Id == "a1") && storeB.State.Tasks.Any(t => t.Id == "b1"), "protocol: host merged and kept its own task");
            LocalStore storeBReloaded = new LocalStore(dirB);
            storeBReloaded.Load();
            AssertEqual(2, storeBReloaded.State.Tasks.Count, "protocol: host persisted merged state");
            AssertThrows<SyncAuthException>(() => SyncProtocol.ProcessEnvelope(storeB, request, "wrong"), "protocol: wrong passphrase rejected");
            string invalidPayload = SyncCodec.Encrypt("this is not json", passphrase);
            AssertThrows<SyncAuthException>(() => SyncProtocol.ProcessEnvelope(storeB, invalidPayload, passphrase), "protocol: invalid decrypted payload rejected");
            AssertEqual(2, storeB.State.Tasks.Count, "protocol: rejected request leaves state untouched");

            // ---------- Sync server and client over loopback ----------
            string hostDir = TempDir("host");
            string guestDir = TempDir("guest");
            LocalStore host = new LocalStore(hostDir);
            host.Load();
            LocalStore guest = new LocalStore(guestDir);
            guest.Load();
            host.State.Tasks.Add(new TaskItem { Id = "h1", Title = "Host task", Status = "open", Importance = 3, CreatedAt = 500, UpdatedAt = 500 });
            guest.State.Tasks.Add(new TaskItem { Id = "g1", Title = "Guest task", Status = "open", Importance = 3, CreatedAt = 600, UpdatedAt = 600 });
            host.SaveState();
            guest.SaveState();

            int port = FreeTcpPort();
            SyncServer server = new SyncServer("Test PC", delegate(string body) { return SyncProtocol.ProcessEnvelope(host, body, passphrase); });
            try
            {
                Assert(server.Start(port), "server: starts on loopback port (" + server.LastError + ")");
                string status;
                using (WebClient web = new WebClient())
                {
                    web.Encoding = System.Text.Encoding.UTF8;
                    web.Proxy = null;
                    status = web.DownloadString("http://127.0.0.1:" + port + "/status");
                }
                Assert(status.Contains("Test PC") && status.Contains("\"protocol\":1"), "server: status endpoint: " + status);

                string baseUrl = "http://127.0.0.1:" + port;
                // PBKDF2 with 120000 iterations is deliberately slow (a few seconds on slow hardware; the server
                // decrypts the request and encrypts the reply), so allow a generous client timeout.
                AegisState synced = SyncClient.SyncWithPeer(baseUrl, guest.State, passphrase, 45000);
                Assert(synced.Tasks.Any(t => t.Id == "h1") && synced.Tasks.Any(t => t.Id == "g1"), "client: merged state returned");
                Assert(host.State.Tasks.Any(t => t.Id == "h1") && host.State.Tasks.Any(t => t.Id == "g1"), "server: host state has both tasks");
                guest.SaveState();
                host.SaveState();
                AssertThrows<SyncAuthException>(() => SyncClient.SyncWithPeer(baseUrl, guest.State, "wrong passphrase", 45000), "client: wrong passphrase rejected");
            }
            finally
            {
                server.Stop();
            }
        }

        private static void RunStoreTests(long now)
        {
            string dir = TempDir("store");
            LocalStore store = new LocalStore(dir);
            store.Load();
            store.State.Tasks.Add(MakeTask("Persisted task", 4, 0, now, 45));
            store.Device.VoiceName = "Microsoft Zira Desktop";
            store.Device.SpeakReminders = false;
            store.Secrets.LlmApiKey = "sk-test-secret-value";
            store.SaveAll();
            Assert(File.Exists(store.StatePath), "store: state.json written");
            Assert(File.Exists(store.DevicePath), "store: local.json written");
            Assert(File.Exists(store.SecretsPath), "store: secrets.dat written");
            string secretsRaw = File.ReadAllText(store.SecretsPath);
            Assert(!secretsRaw.Contains("sk-test-secret-value"), "store: secrets are encrypted at rest");
            Assert(!File.ReadAllText(store.StatePath).Contains("sk-test-secret-value"), "store: shared state does not contain secrets");

            LocalStore reloaded = new LocalStore(dir);
            reloaded.Load();
            AssertEqual(1, reloaded.State.Tasks.Count, "store: state reloaded");
            AssertEqual("Persisted task", reloaded.State.Tasks[0].Title, "store: task title reloaded");
            AssertEqual(45, reloaded.State.Tasks[0].EstimateMinutes, "store: task estimate reloaded");
            AssertEqual(now, reloaded.State.Tasks[0].CreatedAt, "store: timestamps survive JSON roundtrip");
            AssertEqual("Microsoft Zira Desktop", reloaded.Device.VoiceName, "store: device settings reloaded");
            Assert(!reloaded.Device.SpeakReminders, "store: device booleans reloaded");
            AssertEqual("sk-test-secret-value", reloaded.Secrets.LlmApiKey, "store: secret decrypted via DPAPI");

            // ---------- Encrypted backup ----------
            string backup = store.ExportBackup("backup-passphrase");
            Assert(backup.Contains("\"v\":1") && !backup.Contains("Persisted task") && !backup.Contains("sk-test-secret-value"), "backup: encrypted and excludes secrets");
            string restoreDir = TempDir("restore");
            LocalStore target = new LocalStore(restoreDir);
            target.Load();
            string targetDeviceId = target.Device.DeviceId;
            target.Device.DeviceName = "Restored PC";
            target.ImportBackup(backup, "backup-passphrase");
            AssertEqual(1, target.State.Tasks.Count, "backup: import restores state");
            AssertEqual("Persisted task", target.State.Tasks[0].Title, "backup: import restores task");
            AssertEqual("Microsoft Zira Desktop", target.Device.VoiceName, "backup: import restores device voice");
            AssertEqual("Restored PC", target.Device.DeviceName, "backup: import keeps this device's name");
            AssertEqual(targetDeviceId, target.Device.DeviceId, "backup: import keeps this device's id");
            AssertThrows<SyncAuthException>(() => target.ImportBackup(backup, "wrong"), "backup: wrong passphrase rejected");
            LocalStore targetReloaded = new LocalStore(restoreDir);
            targetReloaded.Load();
            AssertEqual(1, targetReloaded.State.Tasks.Count, "backup: imported state persisted");

            // ---------- Legacy XML migration ----------
            string legacyDir = TempDir("legacy");
            string legacyTasksXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><AegisTasks>"
                + "<Task><Id>legacy1</Id><Title>Legacy task</Title><CreatedAt>2026-12-01T09:00:00</CreatedAt><DueAt>2026-12-05T18:00:00</DueAt><IsCompleted>false</IsCompleted></Task>"
                + "<Task><Id>legacy2</Id><Title>Done legacy</Title><CreatedAt>2026-12-02T09:00:00</CreatedAt><IsCompleted>true</IsCompleted></Task>"
                + "</AegisTasks>";
            string legacySettingsXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><AegisSettings>"
                + "<VoiceName>Microsoft David Desktop</VoiceName><SpeakingRate>2</SpeakingRate><Volume>70</Volume>"
                + "<CommunicationStyle>Warm</CommunicationStyle><QuietStart>1320</QuietStart><QuietEnd>420</QuietEnd>"
                + "<SpeakReminders>true</SpeakReminders><MorningBriefingEnabled>true</MorningBriefingEnabled>"
                + "<MorningBriefingMinute>480</MorningBriefingMinute><LastBriefingDate>2026-12-30T08:05:00</LastBriefingDate>"
                + "</AegisSettings>";
            File.WriteAllText(Path.Combine(legacyDir, "tasks.xml"), legacyTasksXml);
            File.WriteAllText(Path.Combine(legacyDir, "settings.xml"), legacySettingsXml);
            LocalStore legacy = new LocalStore(legacyDir);
            legacy.Load();
            AssertEqual(2, legacy.State.Tasks.Count, "legacy: two tasks migrated");
            TaskItem migrated = legacy.State.Tasks.First(t => t.Id == "legacy1");
            AssertEqual("Legacy task", migrated.Title, "legacy: title migrated");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2026, 12, 5, 18, 0, 0)), migrated.DueAt, "legacy: due date migrated");
            AssertEqual("open", migrated.Status, "legacy: open status migrated");
            AssertEqual("legacy", migrated.Source, "legacy: source tagged");
            Assert(legacy.State.Tasks.First(t => t.Id == "legacy2").IsCompleted, "legacy: completed status migrated");
            AssertEqual("Microsoft David Desktop", legacy.Device.VoiceName, "legacy: voice migrated");
            AssertEqual(2, legacy.Device.SpeakingRate, "legacy: speaking rate migrated");
            AssertEqual(70, legacy.Device.Volume, "legacy: volume migrated");
            AssertEqual("Warm", legacy.Device.CommunicationStyle, "legacy: style migrated");
            AssertEqual(1320, legacy.Device.QuietStartMinute, "legacy: quiet start migrated");
            AssertEqual(420, legacy.Device.QuietEndMinute, "legacy: quiet end migrated");
            AssertEqual("2026-12-30", legacy.Device.LastMorningBriefingDate, "legacy: last briefing date migrated");
            Assert(legacy.State.Settings.MorningBriefingEnabled, "legacy: morning briefing flag migrated");
            AssertEqual(480, legacy.State.Settings.MorningBriefingMinute, "legacy: morning briefing minute migrated");
            Assert(!File.Exists(Path.Combine(legacyDir, "tasks.xml")) && File.Exists(Path.Combine(legacyDir, "tasks.xml.migrated")), "legacy: tasks.xml archived");
            Assert(!File.Exists(Path.Combine(legacyDir, "settings.xml")) && File.Exists(Path.Combine(legacyDir, "settings.xml.migrated")), "legacy: settings.xml archived");
            Assert(File.Exists(Path.Combine(legacyDir, "state.json")), "legacy: state.json written on migration");
            LocalStore legacyReloaded = new LocalStore(legacyDir);
            legacyReloaded.Load();
            AssertEqual(2, legacyReloaded.State.Tasks.Count, "legacy: migrated state persists across reload");

            // ---------- Corrupt state recovery ----------
            string corruptDir = TempDir("corrupt");
            LocalStore healthy = new LocalStore(corruptDir);
            healthy.Load();
            healthy.State.Tasks.Add(MakeTask("Keep me", 3, 0, now, 30));
            healthy.SaveState();
            healthy.State.Tasks[0].Title = "Second version";
            healthy.State.Tasks[0].UpdatedAt = now + 5;
            healthy.SaveState();
            File.WriteAllText(healthy.StatePath, "{ this is not valid json");
            LocalStore recovered = new LocalStore(corruptDir);
            recovered.Load();
            AssertEqual(1, recovered.State.Tasks.Count, "recovery: backup state loaded");
            AssertEqual("Keep me", recovered.State.Tasks[0].Title, "recovery: previous intact version restored from .bak");
            AssertEqual(1, Directory.GetFiles(corruptDir, "state.json.corrupt-*").Length, "recovery: corrupt file quarantined");
            Assert(File.Exists(recovered.LogPath), "recovery: log file written");

            string brokenDir = TempDir("broken");
            File.WriteAllText(Path.Combine(brokenDir, "state.json"), "garbage");
            File.WriteAllText(Path.Combine(brokenDir, "local.json"), "garbage");
            LocalStore broken = new LocalStore(brokenDir);
            broken.Load();
            AssertEqual(0, broken.State.Tasks.Count, "recovery: fresh state when nothing can be recovered");
            Assert(broken.State.Settings.DailyCapacityMinutes > 0, "recovery: normalized settings present");
            Assert(broken.Device.SyncPort == 8765, "recovery: invalid device settings fall back to defaults");
            AssertEqual(1, Directory.GetFiles(brokenDir, "state.json.corrupt-*").Length, "recovery: unreadable state quarantined");
        }
    }
}
