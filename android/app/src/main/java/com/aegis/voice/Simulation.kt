package com.aegis.voice

class SimulationScenario {
    var kind: String = "add_project"
    var title: String = "New commitment"
    var addedMinutes: Int = 0
    var weeklyMinutes: Int = 0
    var dueAt: Long = 0L
    var hoursReductionPerDay: Int = 0
    var targetProjectId: String = ""
    var recurrence: String = ""
}

class SimulationResult {
    var scenarioTitle: String = ""
    var baselineAvailableMinutes: Int = 0
    var scenarioAvailableMinutes: Int = 0
    var baselinePlannedMinutes: Int = 0
    var scenarioPlannedMinutes: Int = 0
    var baselineAtRiskCount: Int = 0
    var scenarioAtRiskCount: Int = 0
    var remainingCapacityDelta: Int = 0
    var feasible: Boolean = false
    val protectedViolations: MutableList<String> = mutableListOf()
    val displacedTasks: MutableList<String> = mutableListOf()
    val newDeadlineRisks: MutableList<String> = mutableListOf()
    var opportunityCost: String = ""
    var summary: String = ""
}

object SimulationEngine {
    fun evaluate(state: AegisState, scenario: SimulationScenario, now: Long): SimulationResult {
        val result = SimulationResult()
        result.scenarioTitle = scenario.title.ifBlank { scenario.kind }

        val basePlan = CapacityEngine.buildPlan(clone(state), now, 7)
        val hyp = clone(state)
        applyScenario(hyp, scenario, now)
        val nextPlan = CapacityEngine.buildPlan(hyp, now, 7)

        result.baselineAvailableMinutes = basePlan.totalAvailableMinutes
        result.scenarioAvailableMinutes = nextPlan.totalAvailableMinutes
        result.baselinePlannedMinutes = basePlan.totalPlannedMinutes
        result.scenarioPlannedMinutes = nextPlan.totalPlannedMinutes
        result.baselineAtRiskCount = basePlan.unscheduled.count { it.deadlineAtRisk }
        result.scenarioAtRiskCount = nextPlan.unscheduled.count { it.deadlineAtRisk }
        val baseFree = basePlan.totalAvailableMinutes - basePlan.totalDueMinutes
        val nextFree = nextPlan.totalAvailableMinutes - nextPlan.totalDueMinutes
        result.remainingCapacityDelta = nextFree - baseFree

        val baseRiskIds = basePlan.unscheduled.filter { it.deadlineAtRisk }.map { it.taskId }.toSet()
        for (u in nextPlan.unscheduled.filter { it.deadlineAtRisk && !baseRiskIds.contains(it.taskId) }) {
            result.newDeadlineRisks.add("${u.title} (${u.remainingMinutes} min unscheduled before deadline)")
        }

        val baseMin = minutesByTask(basePlan)
        val nextMin = minutesByTask(nextPlan)
        for ((id, before) in baseMin) {
            val after = nextMin[id] ?: 0
            if (after + 15 <= before) {
                val title = state.tasks.firstOrNull { it.id == id }?.title ?: id
                result.displacedTasks.add("$title (-${before - after} min)")
            }
        }

        result.protectedViolations.addAll(nextPlan.protectedViolations)
        result.feasible = result.newDeadlineRisks.isEmpty() && nextFree >= 0 && result.protectedViolations.isEmpty()

        val opp = StringBuilder()
        if (result.displacedTasks.isNotEmpty()) opp.append("Displaces: ${result.displacedTasks.take(4).joinToString(", ")}. ")
        if (result.newDeadlineRisks.isNotEmpty()) opp.append("New deadline risks: ${result.newDeadlineRisks.take(3).joinToString(", ")}. ")
        if (result.protectedViolations.isNotEmpty()) opp.append("Protected shortfall: ${result.protectedViolations.first()} ")
        if (opp.isEmpty()) opp.append("No existing deadlines or protected commitments are displaced in the next 7 days.")
        result.opportunityCost = opp.toString().trim()

        val prefix = if (result.feasible) "FEASIBLE" else "OVERLOAD / TRADE-OFF"
        val sign = if (result.remainingCapacityDelta >= 0) "+" else ""
        result.summary = "$prefix: ${result.scenarioTitle}. 7-day capacity: ${nextPlan.totalDueMinutes}m due vs ${nextPlan.totalAvailableMinutes}m free (delta $sign${result.remainingCapacityDelta}m). ${result.opportunityCost}"
        return result
    }

    private fun applyScenario(state: AegisState, scenario: SimulationScenario, now: Long) {
        when (scenario.kind.trim().lowercase()) {
            "add_project", "prioritize_urgent" -> {
                val p = ProjectItem().apply {
                    title = scenario.title
                    importance = if (scenario.kind == "prioritize_urgent") 5 else 4
                    deadline = if (scenario.dueAt > 0) scenario.dueAt else now + 7L * 86400000L
                    temporaryUrgency = scenario.kind == "prioritize_urgent"
                    createdAt = now; updatedAt = now
                }
                state.projects.add(p)
                state.tasks.add(TaskItem().apply {
                    title = "[What-if] ${scenario.title}"
                    projectId = p.id
                    importance = p.importance
                    estimateMinutes = if (scenario.addedMinutes > 0) scenario.addedMinutes else Math.max(60, scenario.weeklyMinutes)
                    dueAt = p.deadline
                    createdAt = now; updatedAt = now
                })
            }
            "add_recurring" -> {
                val s = RecurringSeries().apply {
                    title = "[What-if] ${scenario.title}"
                    recurrence = scenario.recurrence.ifBlank { "daily" }
                    estimateMinutes = if (scenario.addedMinutes > 0) scenario.addedMinutes else 30
                    startDate = TimeUtil.dateKey(now)
                    dueMinuteOfDay = 18 * 60
                    createdAt = now; updatedAt = now
                }
                state.recurringSeries.add(s)
                RecurrenceEngine.materialize(state, now, 7)
            }
            "reduce_hours" -> {
                val cut = Math.max(0, scenario.hoursReductionPerDay * 60)
                state.settings.dailyCapacityMinutes = Math.max(0, state.settings.dailyCapacityMinutes - cut)
                state.settings.weekendCapacityMinutes = Math.max(0, state.settings.weekendCapacityMinutes - cut)
            }
            "pause_project" -> {
                state.projects.firstOrNull { it.id == scenario.targetProjectId }?.status = "paused"
                state.tasks.filter { it.isOpen && it.projectId == scenario.targetProjectId }.forEach { it.status = "cancelled" }
            }
        }
    }

    private fun minutesByTask(plan: PlanResult): Map<String, Int> {
        val map = HashMap<String, Int>()
        for (day in plan.days) for (item in day.items) map[item.taskId] = (map[item.taskId] ?: 0) + item.minutes
        return map
    }

    private fun clone(state: AegisState): AegisState = StateJson.stateFromJson(StateJson.serializeState(state))
}
