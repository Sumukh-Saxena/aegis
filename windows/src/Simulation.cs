using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Aegis.Windows
{
    public sealed class SimulationScenario
    {
        public SimulationScenario()
        {
            Kind = "add_project";
            Title = "New commitment";
            AddedMinutes = 0;
            WeeklyMinutes = 0;
            DueAt = 0;
            HoursReductionPerDay = 0;
            TargetProjectId = "";
            Recurrence = "";
        }

        /// <summary>add_project | add_recurring | reduce_hours | move_deadline | pause_project | prioritize_urgent</summary>
        public string Kind { get; set; }
        public string Title { get; set; }
        public int AddedMinutes { get; set; }
        public int WeeklyMinutes { get; set; }
        public long DueAt { get; set; }
        public int HoursReductionPerDay { get; set; }
        public string TargetProjectId { get; set; }
        public string Recurrence { get; set; }
    }

    public sealed class SimulationResult
    {
        public SimulationResult()
        {
            ProtectedViolations = new List<string>();
            DisplacedTasks = new List<string>();
            NewDeadlineRisks = new List<string>();
            Summary = "";
            OpportunityCost = "";
        }

        public string ScenarioTitle { get; set; }
        public int BaselineAvailableMinutes { get; set; }
        public int ScenarioAvailableMinutes { get; set; }
        public int BaselinePlannedMinutes { get; set; }
        public int ScenarioPlannedMinutes { get; set; }
        public int BaselineAtRiskCount { get; set; }
        public int ScenarioAtRiskCount { get; set; }
        public int RemainingCapacityDelta { get; set; }
        public bool Feasible { get; set; }
        public List<string> ProtectedViolations { get; set; }
        public List<string> DisplacedTasks { get; set; }
        public List<string> NewDeadlineRisks { get; set; }
        public string OpportunityCost { get; set; }
        public string Summary { get; set; }
    }

    /// <summary>
    /// Offline deterministic what-if simulator. Clones the current state in memory, applies a hypothetical
    /// change, rebuilds the 7-day plan, and reports capacity impact, displaced work, deadline risks,
    /// and protected commitment violations. Never mutates the caller's state.
    /// </summary>
    public static class SimulationEngine
    {
        public static SimulationResult Evaluate(AegisState state, SimulationScenario scenario, long now)
        {
            SimulationResult result = new SimulationResult();
            if (state == null || scenario == null) return result;
            result.ScenarioTitle = scenario.Title ?? scenario.Kind;

            AegisState baseline = Clone(state);
            PlanResult basePlan = CapacityEngine.BuildPlan(baseline, now, 7);

            AegisState hypothetical = Clone(state);
            ApplyScenario(hypothetical, scenario, now);
            PlanResult nextPlan = CapacityEngine.BuildPlan(hypothetical, now, 7);

            result.BaselineAvailableMinutes = basePlan.TotalAvailableMinutes;
            result.ScenarioAvailableMinutes = nextPlan.TotalAvailableMinutes;
            result.BaselinePlannedMinutes = basePlan.TotalPlannedMinutes;
            result.ScenarioPlannedMinutes = nextPlan.TotalPlannedMinutes;
            result.BaselineAtRiskCount = basePlan.Unscheduled.Count(u => u.DeadlineAtRisk);
            result.ScenarioAtRiskCount = nextPlan.Unscheduled.Count(u => u.DeadlineAtRisk);
            int baseFree = basePlan.TotalAvailableMinutes - basePlan.TotalDueMinutes;
            int nextFree = nextPlan.TotalAvailableMinutes - nextPlan.TotalDueMinutes;
            result.RemainingCapacityDelta = nextFree - baseFree;

            HashSet<string> baseRiskIds = new HashSet<string>(basePlan.Unscheduled.Where(u => u.DeadlineAtRisk).Select(u => u.TaskId));
            foreach (UnscheduledTask u in nextPlan.Unscheduled.Where(u => u.DeadlineAtRisk && !baseRiskIds.Contains(u.TaskId)))
                result.NewDeadlineRisks.Add(u.Title + " (" + u.RemainingMinutes + " min unscheduled before deadline)");

            Dictionary<string, int> baseMinutes = MinutesByTask(basePlan);
            Dictionary<string, int> nextMinutes = MinutesByTask(nextPlan);
            foreach (KeyValuePair<string, int> kv in baseMinutes)
            {
                int after;
                nextMinutes.TryGetValue(kv.Key, out after);
                if (after + 15 <= kv.Value)
                {
                    TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == kv.Key);
                    string title = task != null ? task.Title : kv.Key;
                    result.DisplacedTasks.Add(title + " (-" + (kv.Value - after) + " min)");
                }
            }

            result.ProtectedViolations = new List<string>(nextPlan.ProtectedViolations);
            result.Feasible = result.NewDeadlineRisks.Count == 0 && nextFree >= 0 && result.ProtectedViolations.Count == 0;

            StringBuilder opp = new StringBuilder();
            if (result.DisplacedTasks.Count > 0)
                opp.Append("Displaces: ").Append(String.Join(", ", result.DisplacedTasks.Take(4).ToArray())).Append(". ");
            if (result.NewDeadlineRisks.Count > 0)
                opp.Append("New deadline risks: ").Append(String.Join(", ", result.NewDeadlineRisks.Take(3).ToArray())).Append(". ");
            if (result.ProtectedViolations.Count > 0)
                opp.Append("Protected commitment shortfall: ").Append(result.ProtectedViolations[0]).Append(" ");
            if (opp.Length == 0)
                opp.Append("No existing deadlines or protected commitments are displaced in the next 7 days.");
            result.OpportunityCost = opp.ToString().Trim();

            StringBuilder summary = new StringBuilder();
            summary.Append(result.Feasible ? "FEASIBLE: " : "OVERLOAD / TRADE-OFF: ");
            summary.Append(result.ScenarioTitle).Append(". ");
            summary.Append("7-day capacity: ").Append(nextPlan.TotalDueMinutes).Append(" min due vs ").Append(nextPlan.TotalAvailableMinutes).Append(" min free ");
            summary.Append("(delta ").Append(result.RemainingCapacityDelta >= 0 ? "+" : "").Append(result.RemainingCapacityDelta).Append(" min). ");
            summary.Append(result.OpportunityCost);
            result.Summary = summary.ToString();
            return result;
        }

        private static void ApplyScenario(AegisState state, SimulationScenario scenario, long now)
        {
            string kind = (scenario.Kind ?? "").Trim().ToLowerInvariant();
            if (kind == "add_project" || kind == "prioritize_urgent")
            {
                ProjectItem project = new ProjectItem();
                project.Title = scenario.Title;
                project.Importance = kind == "prioritize_urgent" ? 5 : 4;
                project.Deadline = scenario.DueAt > 0 ? scenario.DueAt : now + 7L * 86400000L;
                project.TemporaryUrgency = kind == "prioritize_urgent";
                project.CreatedAt = now;
                project.UpdatedAt = now;
                state.Projects.Add(project);

                int minutes = scenario.AddedMinutes > 0 ? scenario.AddedMinutes : Math.Max(60, scenario.WeeklyMinutes);
                TaskItem task = new TaskItem();
                task.Title = "[What-if] " + scenario.Title;
                task.ProjectId = project.Id;
                task.Importance = project.Importance;
                task.EstimateMinutes = minutes;
                task.DueAt = project.Deadline;
                task.CreatedAt = now;
                task.UpdatedAt = now;
                state.Tasks.Add(task);
            }
            else if (kind == "add_recurring")
            {
                RecurringSeries series = new RecurringSeries();
                series.Title = "[What-if] " + scenario.Title;
                series.Recurrence = String.IsNullOrEmpty(scenario.Recurrence) ? "daily" : scenario.Recurrence;
                series.EstimateMinutes = scenario.AddedMinutes > 0 ? scenario.AddedMinutes : 30;
                series.StartDate = TimeUtil.DateKey(now);
                series.DueMinuteOfDay = 18 * 60;
                series.CreatedAt = now;
                series.UpdatedAt = now;
                state.RecurringSeries.Add(series);
                RecurrenceEngine.Materialize(state, now, 7);
            }
            else if (kind == "reduce_hours")
            {
                int cut = Math.Max(0, scenario.HoursReductionPerDay * 60);
                state.Settings.DailyCapacityMinutes = Math.Max(0, state.Settings.DailyCapacityMinutes - cut);
                state.Settings.WeekendCapacityMinutes = Math.Max(0, state.Settings.WeekendCapacityMinutes - cut);
            }
            else if (kind == "move_deadline" && !String.IsNullOrEmpty(scenario.TargetProjectId) && scenario.DueAt > 0)
            {
                foreach (TaskItem t in state.Tasks.Where(t => t.IsOpen && t.ProjectId == scenario.TargetProjectId))
                    t.DueAt = scenario.DueAt;
            }
            else if (kind == "pause_project" && !String.IsNullOrEmpty(scenario.TargetProjectId))
            {
                ProjectItem p = state.Projects.FirstOrDefault(x => x.Id == scenario.TargetProjectId);
                if (p != null) p.Status = "paused";
                foreach (TaskItem t in state.Tasks.Where(t => t.IsOpen && t.ProjectId == scenario.TargetProjectId))
                    t.Status = "cancelled";
            }
        }

        private static Dictionary<string, int> MinutesByTask(PlanResult plan)
        {
            Dictionary<string, int> map = new Dictionary<string, int>();
            foreach (DayPlan day in plan.Days)
            {
                foreach (PlanItem item in day.Items)
                {
                    if (!map.ContainsKey(item.TaskId)) map[item.TaskId] = 0;
                    map[item.TaskId] += item.Minutes;
                }
            }
            return map;
        }

        private static AegisState Clone(AegisState state)
        {
            AegisState copy = LocalStore.Deserialize<AegisState>(LocalStore.Serialize(state));
            copy.Normalize();
            return copy;
        }
    }
}
