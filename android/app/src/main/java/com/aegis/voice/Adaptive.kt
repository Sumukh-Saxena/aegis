package com.aegis.voice

class AdaptiveProfile {
    var estimateMultiplier: Double = 1.0
    var suggestedDailyCapacityMinutes: Int = 240
    var suggestedBufferMinutes: Int = 10
    var completionRate: Double = 1.0
    var estimationRatio: Double = 1.0
    var sampleCount: Int = 0
    var confidence: String = "insufficient"
    val dayOfWeekProductivity: MutableMap<Int, Double> = linkedMapOf()
    val notes: MutableList<String> = mutableListOf()
    var manualOverrideActive: Boolean = false
}

object AdaptiveEngine {
    private const val DAY_MS = 86400000L
    private const val MIN_LOW = 5
    private const val MIN_MEDIUM = 12
    private const val MIN_HIGH = 25

    fun compute(state: AegisState, now: Long): AdaptiveProfile {
        val profile = AdaptiveProfile()
        profile.suggestedDailyCapacityMinutes = state.settings.dailyCapacityMinutes
        profile.suggestedBufferMinutes = state.settings.bufferMinutes
        profile.manualOverrideActive = state.settings.manualCapacityOverride

        val from = now - 28L * DAY_MS
        val completed = state.tasks.filter { !it.deleted && it.isCompleted && it.completedAt in from..now }
        val ratios = mutableListOf<Double>()
        for (task in completed) {
            val est = if (task.estimateMinutes > 0) task.estimateMinutes else 0
            var actual = task.actualMinutes
            if (actual <= 0) {
                actual = state.workLogs
                    .filter { !it.deleted && it.entityType.equals("task", true) && it.entityId == task.id }
                    .sumOf { Math.max(0, it.minutes) }
            }
            if (est > 0 && actual > 0) ratios.add((actual.toDouble() / est).coerceIn(0.4, 3.0))
        }

        profile.sampleCount = ratios.size
        profile.confidence = when {
            ratios.size >= MIN_HIGH -> "high"
            ratios.size >= MIN_MEDIUM -> "medium"
            ratios.size >= MIN_LOW -> "low"
            else -> "insufficient"
        }

        if (ratios.size >= MIN_LOW) {
            val sorted = ratios.sorted()
            val median = if (sorted.size % 2 == 1) sorted[sorted.size / 2]
            else (sorted[sorted.size / 2 - 1] + sorted[sorted.size / 2]) / 2.0
            profile.estimationRatio = Math.round(median * 100.0) / 100.0
            val weight = when (profile.confidence) { "high" -> 0.75; "medium" -> 0.5; else -> 0.3 }
            val blended = (1.0 + (median - 1.0) * weight).coerceIn(0.85, 1.6)
            profile.estimateMultiplier = Math.round(blended * 100.0) / 100.0
            if (median > 1.15) profile.notes.add("Tasks take ~${Math.round(median * 100)}% of estimate (n=${ratios.size}). Conservative ×${profile.estimateMultiplier} suggested.")
            else if (median < 0.85) profile.notes.add("Tasks finish faster than estimated (~${Math.round(median * 100)}%, n=${ratios.size}).")
        } else {
            profile.notes.add("Not enough completed tasks with logged time yet (${ratios.size}/$MIN_LOW needed).")
        }

        val overdueOpen = StateQuery.openTasks(state).count { it.dueAt > 0 && it.dueAt < now }
        val denom = completed.size + overdueOpen
        profile.completionRate = if (denom > 0) Math.round(completed.size.toDouble() / denom * 100.0) / 100.0 else 1.0

        val minutesByDay = (1..7).associateWith { 0 }.toMutableMap()
        val datesByDay = (1..7).associateWith { mutableSetOf<String>() }
        for (log in state.workLogs.filter { !it.deleted && it.minutes > 0 }) {
            val at = if (log.at > 0) log.at else log.createdAt
            if (at !in from..now) continue
            val local = TimeUtil.millsToLocal(at)
            val iso = TimeUtil.isoWeekday(local.toLocalDate())
            minutesByDay[iso] = (minutesByDay[iso] ?: 0) + log.minutes
            datesByDay[iso]?.add(TimeUtil.dateKey(local.toLocalDate()))
        }
        for (d in 1..7) {
            val count = datesByDay[d]?.size ?: 0
            profile.dayOfWeekProductivity[d] = if (count > 0) Math.round((minutesByDay[d] ?: 0).toDouble() / count * 10.0) / 10.0 else 0.0
        }

        val totalDays = datesByDay.values.sumOf { it.size }
        if (!profile.manualOverrideActive && totalDays >= 7) {
            val samples = datesByDay.filterKeys { state.settings.workingDays.contains(it) }
                .flatMap { (day, dates) -> List(dates.size) { profile.dayOfWeekProductivity[day] ?: 0.0 } }
            val avgWorkday = if (samples.isNotEmpty()) samples.average() else 0.0
            if (avgWorkday > 0 && avgWorkday < state.settings.dailyCapacityMinutes * 0.8) {
                val blended = Math.round(state.settings.dailyCapacityMinutes * 0.5 + avgWorkday * 0.5).toInt()
                profile.suggestedDailyCapacityMinutes = blended.coerceIn(60, state.settings.dailyCapacityMinutes)
                profile.notes.add("Average workday output is ${Math.round(avgWorkday)}m vs ${state.settings.dailyCapacityMinutes}m cap.")
            }
        }

        val reschedules = state.tasks.filter { !it.deleted && it.updatedAt >= from }.sumOf { it.rescheduleCount }
        if (reschedules >= 5) {
            profile.suggestedBufferMinutes = (state.settings.bufferMinutes + Math.min(30, reschedules * 2)).coerceAtMost(60)
            profile.notes.add("Frequent rescheduling ($reschedules moves) suggests ~${profile.suggestedBufferMinutes}m buffer.")
        }
        return profile
    }
}
