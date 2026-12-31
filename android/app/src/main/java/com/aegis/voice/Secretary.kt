package com.aegis.voice

class SecretarySignal(
    val kind: String,
    val severity: Int,
    val title: String,
    val detail: String,
    val suggestedAction: String,
    val targetId: String = "",
    val detectedAt: Long = 0L,
)

object SecretaryEngine {
    fun scan(state: AegisState, now: Long, previousEvents: List<CalendarEvent>? = null): List<SecretarySignal> {
        val signals = mutableListOf<SecretarySignal>()
        val weekEnd = now + 7L * 86400000L
        val events = state.events
            .filter { !it.deleted && it.busy && !it.allDay && it.endAt > now && it.startAt < weekEnd }
            .sortedBy { it.startAt }
        for (i in 0 until events.size - 1) {
            val a = events[i]; val b = events[i + 1]
            if (b.startAt < a.endAt) {
                signals.add(SecretarySignal(
                    "calendar_conflict", 3, "Overlapping calendar events",
                    "'${a.title}' overlaps '${b.title}' (${TimeUtil.formatTime(b.startAt)}).",
                    "Decide which event to attend and check affected tasks.", a.id, now,
                ))
            }
        }
        if (!previousEvents.isNullOrEmpty()) {
            val activeIds = state.events.filter { !it.deleted }.map { it.id }.toSet()
            for (old in previousEvents.filter { !it.deleted && it.busy && !it.allDay && it.startAt > now && it.startAt < now + 2L * 86400000L }) {
                if (activeIds.contains(old.id)) continue
                val freed = Math.max(0, ((old.endAt - old.startAt) / 60000L).toInt())
                if (freed < 20) continue
                val focus = FocusEngine.suggest(state, now)
                val hint = focus.task?.let { "Best match: '${it.title}'." } ?: "Use this window for recovery or a neglected project."
                signals.add(SecretarySignal("freed_block", 2, "Freed block (${freed}m)", "'${old.title}' was removed, freeing $freed min. $hint", "Re-plan today.", old.id, now))
            }
        }
        val overdue = StateQuery.openTasks(state).count { it.dueAt > 0 && it.dueAt < now }
        if (overdue >= 3) {
            signals.add(SecretarySignal("recovery_plan", 3, "Recovery plan recommended ($overdue overdue)", "You have $overdue overdue tasks.", "Pick top 1–2 essentials and reschedule the rest.", "", now))
        }
        return signals.sortedByDescending { it.severity }
    }
}
