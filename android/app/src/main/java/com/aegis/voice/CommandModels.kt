package com.aegis.voice

import java.time.LocalDate

enum class CommandIntent {
    UNKNOWN,
    HELP,
    PAUSE,
    CREATE_TASK,
    COMPLETE_TASK,
    RESCHEDULE_TASK,
    DELETE_TASK,
    FORGET,
    SET_PRIORITY,
    SET_ESTIMATE,
    LOG_PROGRESS,
    CREATE_PROJECT,
    COMPLETE_PROJECT,
    CREATE_GOAL,
    COMPLETE_GOAL,
    CREATE_EVENT,
    REMEMBER,
    RECALL,
    BRIEFING,
    LIST_TASKS,
    AGENDA,
    FOCUS,
    COUNCIL,
    CONVERSATION,
    PAUSE_SERIES,
    START_FOCUS,
    TAKE_BREAK
}

class ParsedCommand {
    internal var reviewProposal = false
    var intent: CommandIntent = CommandIntent.UNKNOWN
    var rawText: String = ""
    var title: String = ""
    var text: String = ""
    var minutes: Int = 0
    var dueAt: Long = 0L
    var startAt: Long = 0L
    var endAt: Long = 0L
    var importance: Int = 3
    var estimateMinutes: Int = 0
    var projectTitle: String = ""
    var goalTitle: String = ""
    var recurrence: String = ""
    var briefingKind: String = ""
    var range: String = ""
    var query: String = ""
    var memoryCategory: String = ""
    var hint: String = ""
    var targetId: String = ""
    var targetType: String = ""
    var targetTitle: String = ""
    var allDay: Boolean = false
}

class CandidateRef {
    var entityType: String = ""
    var id: String = ""
    var title: String = ""
    var detail: String = ""

    constructor()
    constructor(entityType: String, id: String, title: String, detail: String) {
        this.entityType = entityType
        this.id = id
        this.title = title
        this.detail = detail
    }
}

class CommandOutcome {
    internal var taskId: String = ""
    var success: Boolean = false
    var needsChoice: Boolean = false
    var needsConfirmation: Boolean = false
    var stopSpeech: Boolean = false
    var message: String = ""
    var pending: ParsedCommand? = null
    val candidates: MutableList<CandidateRef> = mutableListOf()
    var briefing: Briefing? = null
}

/** Canonical recurrence rules: "", daily, weekdays, weekly, monthly or weekly:MON,WED (Sunday-based tokens). */
object RecurrenceRules {
    private val DAY_TOKENS = arrayOf("SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT")
    private val DAY_NAMES = arrayOf("Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday")

    fun normalize(raw: String?): String {
        var text = (raw ?: "").trim().lowercase()
        text = Regex("\\s+").replace(text, " ")
        if (text.isEmpty()) return ""
        if (text == "every day" || text == "daily") return "daily"
        if (text == "every weekday" || text == "weekdays" || text == "every weekdays") return "weekdays"
        if (text == "every week" || text == "weekly") return "weekly"
        if (text == "every month" || text == "monthly") return "monthly"
        // Accept both natural input ("every monday and wednesday") and the canonical stored form ("weekly:MON,WED").
        val tail: String = when {
            text.startsWith("every ") -> text.substring(6).trim()
            text.startsWith("weekly:") -> text.substring(7).trim()
            else -> return ""
        }
        val parts = Regex("\\s*(?:,|and)\\s*").split(tail)
        val days = mutableListOf<Int>()
        for (part in parts) {
            val token = part.trim()
            var index = -1
            for (i in DAY_TOKENS.indices) {
                if (token == DAY_NAMES[i].lowercase() || token == DAY_TOKENS[i].lowercase()) {
                    index = i
                    break
                }
            }
            if (index < 0) return ""
            if (!days.contains(index)) days.add(index)
        }
        if (days.isEmpty()) return ""
        days.sort()
        return "weekly:" + days.joinToString(",") { DAY_TOKENS[it] }
    }

    private fun sundayBasedFromToken(token: String): Int {
        for (i in DAY_TOKENS.indices) if (DAY_TOKENS[i] == token) return i
        return -1
    }

    fun isValid(rule: String?): Boolean = normalize(rule).isNotEmpty()

    /** First future occurrence at the given default minute of day. */
    fun firstDue(rule: String?, now: Long, defaultMinuteOfDay: Int): Long {
        val r = normalize(rule)
        if (r.isEmpty()) return 0L
        val nowLocal = TimeUtil.millsToLocal(now)
        val minute = Math.max(0, Math.min(1439, defaultMinuteOfDay))
        val today = nowLocal.toLocalDate()
        when {
            r == "daily" -> {
                for (offset in 0..2) {
                    val candidate = today.plusDays(offset.toLong()).atStartOfDay().plusMinutes(minute.toLong())
                    if (candidate.isAfter(nowLocal)) return TimeUtil.dateTimeToMillis(candidate)
                }
            }
            r == "weekdays" -> {
                for (offset in 0..10) {
                    val date = today.plusDays(offset.toLong())
                    if (TimeUtil.isoWeekday(date) > 5) continue
                    val candidate = date.atStartOfDay().plusMinutes(minute.toLong())
                    if (candidate.isAfter(nowLocal)) return TimeUtil.dateTimeToMillis(candidate)
                }
            }
            r == "weekly" -> {
                var candidate = today.atStartOfDay().plusMinutes(minute.toLong())
                if (!candidate.isAfter(nowLocal)) candidate = candidate.plusDays(7)
                return TimeUtil.dateTimeToMillis(candidate)
            }
            r == "monthly" -> {
                var candidate = today.atStartOfDay().plusMinutes(minute.toLong())
                if (!candidate.isAfter(nowLocal)) candidate = today.plusMonths(1).atStartOfDay().plusMinutes(minute.toLong())
                return TimeUtil.dateTimeToMillis(candidate)
            }
            r.startsWith("weekly:") -> {
                val isoDays = parseIsoDays(r)
                for (offset in 0..14) {
                    val date = today.plusDays(offset.toLong())
                    if (!isoDays.contains(TimeUtil.isoWeekday(date))) continue
                    val candidate = date.atStartOfDay().plusMinutes(minute.toLong())
                    if (candidate.isAfter(nowLocal)) return TimeUtil.dateTimeToMillis(candidate)
                }
            }
        }
        return 0L
    }

    private fun parseIsoDays(rule: String): List<Int> {
        val isoDays = mutableListOf<Int>()
        for (token in rule.substring("weekly:".length).split(",")) {
            val sundayBased = sundayBasedFromToken(token.trim())
            if (sundayBased < 0) continue
            val iso = ((sundayBased + 6) % 7) + 1
            if (!isoDays.contains(iso)) isoDays.add(iso)
        }
        return isoDays
    }

    fun nextDue(dueAt: Long, rule: String?): Long {
        val r = normalize(rule)
        if (r.isEmpty()) return 0L
        val baseMillis = if (dueAt > 0) dueAt else TimeUtil.now()
        val local = TimeUtil.millsToLocal(baseMillis)
        val minute = local.hour * 60 + local.minute
        val date: LocalDate = local.toLocalDate()
        val next = when {
            r == "daily" -> date.plusDays(1).atStartOfDay().plusMinutes(minute.toLong())
            r == "weekdays" -> {
                var candidate = date.plusDays(1).atStartOfDay().plusMinutes(minute.toLong())
                while (TimeUtil.isoWeekday(candidate.toLocalDate()) > 5) candidate = candidate.plusDays(1)
                candidate
            }
            r == "weekly" -> date.plusDays(7).atStartOfDay().plusMinutes(minute.toLong())
            r == "monthly" -> date.plusMonths(1).atStartOfDay().plusMinutes(minute.toLong())
            r.startsWith("weekly:") -> {
                val isoDays = parseIsoDays(r)
                var candidate = date.plusDays(1).atStartOfDay().plusMinutes(minute.toLong())
                var guard = 0
                while (!isoDays.contains(TimeUtil.isoWeekday(candidate.toLocalDate())) && guard++ < 8) candidate = candidate.plusDays(1)
                candidate
            }
            else -> date.plusDays(7).atStartOfDay().plusMinutes(minute.toLong())
        }
        return TimeUtil.dateTimeToMillis(next)
    }

    fun describe(rule: String?): String {
        val r = normalize(rule)
        if (r == "daily") return "every day"
        if (r == "weekdays") return "every weekday"
        if (r == "weekly") return "every week"
        if (r == "monthly") return "every month"
        if (r.startsWith("weekly:")) {
            val names = mutableListOf<String>()
            for (token in r.substring("weekly:".length).split(",")) {
                val index = sundayBasedFromToken(token.trim())
                if (index >= 0) names.add(DAY_NAMES[index])
            }
            if (names.isNotEmpty()) return "every " + names.joinToString(" and ")
        }
        return ""
    }
}
