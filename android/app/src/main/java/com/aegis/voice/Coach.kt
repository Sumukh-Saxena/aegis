package com.aegis.voice

import java.time.LocalDate
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.roundToInt

class FocusStatus {
    var state: String = "idle"
    var taskId: String = ""
    var taskTitle: String = ""
    var plannedMinutes: Int = 25
    var elapsedMs: Long = 0L
    var remainingMs: Long = 0L
    var breakRemainingMs: Long = 0L
    var isOverrun: Boolean = false
    val elapsedMinutes: Int get() = floor(max(0L, elapsedMs) / 60000.0).toInt()
}

class FocusOverrunAlert {
    var title: String = ""
    var detail: String = ""
    var taskTitle: String = ""
    var overrunMinutes: Int = 0
    var nextTitle: String = ""
    var nextKind: String = ""
    var recommendedStopAt: Long = 0L
    var plannedStopAt: Long = 0L
}

class WeeklyProgressInfo {
    var focusMinutes: Int = 0
    var goalMinutes: Int = 600
    var percent: Int = 0
    var weekStartAt: Long = 0L
    var weekEndAt: Long = 0L
    var message: String = ""
}

/**
 * Reliable local focus sessions. Session state lives only in DeviceSettings so the shared
 * AegisState schema and sync format remain unchanged. Breaks are excluded from elapsed time.
 */
object FocusCoach {
    const val DEFAULT_FOCUS_MINUTES = 25
    const val DEFAULT_BREAK_MINUTES = 5

    fun clampFocusMinutes(minutes: Int): Int = if (minutes <= 0) DEFAULT_FOCUS_MINUTES else minutes.coerceIn(5, 240)
    fun clampBreakMinutes(minutes: Int): Int = if (minutes <= 0) DEFAULT_BREAK_MINUTES else minutes.coerceIn(1, 60)

    fun elapsedMs(device: DeviceSettings?, now: Long): Long {
        if (device == null) return 0L
        var elapsed = max(0L, device.focusElapsedMs)
        if (device.focusState == "active" && device.focusSegmentStartedAt > 0 && now > device.focusSegmentStartedAt)
            elapsed += now - device.focusSegmentStartedAt
        return elapsed
    }

    private fun accrue(device: DeviceSettings, now: Long) {
        if (device.focusState == "active" && device.focusSegmentStartedAt > 0 && now > device.focusSegmentStartedAt)
            device.focusElapsedMs = max(0L, device.focusElapsedMs) + (now - device.focusSegmentStartedAt)
        device.focusSegmentStartedAt = 0L
    }

    fun start(device: DeviceSettings, title: String, taskId: String, minutes: Int, now: Long): String {
        val planned = clampFocusMinutes(minutes)
        device.focusState = "active"
        device.focusTaskId = taskId
        device.focusTaskTitle = title.trim()
        device.focusPlannedMinutes = planned
        device.focusStartedAt = now
        device.focusElapsedMs = 0L
        device.focusSegmentStartedAt = now
        device.breakStartedAt = 0L
        device.breakUntil = 0L
        device.focusOverrunAlertMinutes = 0
        val label = if (device.focusTaskTitle.isNotEmpty()) " on '${device.focusTaskTitle}'" else ""
        return "Focus session started for $planned minutes$label."
    }

    fun pause(device: DeviceSettings, now: Long): String {
        if (device.focusState == "active") {
            accrue(device, now)
            device.focusState = "paused"
            return "Focus paused at ${TimeUtil.formatTime(now)}."
        }
        if (device.focusState == "paused") return "Focus is already paused."
        if (device.focusState == "break") return "You are on a break. Resume when you are ready."
        return "No focus session is running."
    }

    fun resume(device: DeviceSettings, now: Long): String {
        if (device.focusState == "paused" || device.focusState == "break") {
            val wasBreak = device.focusState == "break"
            device.breakStartedAt = 0L
            device.breakUntil = 0L
            device.focusOverrunAlertMinutes = 0
            if (wasBreak && device.focusStartedAt <= 0L) {
                device.focusState = "idle"
                device.focusSegmentStartedAt = 0L
                return "Break ended."
            }
            if (device.focusStartedAt == 0L) device.focusStartedAt = now
            device.focusState = "active"
            device.focusSegmentStartedAt = now
            val label = if (device.focusTaskTitle.isNotEmpty()) " on '${device.focusTaskTitle}'" else ""
            return "Focus resumed$label."
        }
        if (device.focusState == "active") return "Focus is already running."
        return "No focus session to resume."
    }

    fun takeBreak(device: DeviceSettings, minutes: Int, now: Long): String {
        val duration = clampBreakMinutes(minutes)
        if (device.focusState == "active") accrue(device, now)
        device.focusSegmentStartedAt = 0L
        device.focusState = "break"
        device.breakStartedAt = now
        device.breakUntil = now + duration * 60000L
        return "Taking a $duration-minute break until ${TimeUtil.formatTime(device.breakUntil)}."
    }

    fun cancel(device: DeviceSettings): String {
        reset(device)
        return "Focus session cancelled."
    }

    fun reset(device: DeviceSettings) {
        device.focusState = "idle"
        device.focusTaskId = ""
        device.focusTaskTitle = ""
        device.focusStartedAt = 0L
        device.focusElapsedMs = 0L
        device.focusSegmentStartedAt = 0L
        device.breakStartedAt = 0L
        device.breakUntil = 0L
        device.focusOverrunAlertMinutes = 0
    }

    fun complete(state: AegisState, device: DeviceSettings, now: Long): String {
        if (device.focusState == "active") accrue(device, now)
        val minutes = max(0.0, device.focusElapsedMs / 60000.0).roundToInt()
        val title = device.focusTaskTitle.trim()
        val taskId = device.focusTaskId
        if (minutes > 0) {
            state.workLogs.add(WorkLog().apply {
                entityType = if (taskId.isNotEmpty()) "task" else "general"
                entityId = taskId
                this.title = title.ifEmpty { "Focus session" }
                this.minutes = minutes
                at = now
                source = "focus"
                note = "Focus session"
                createdAt = now
                updatedAt = now
            })
            if (taskId.isNotEmpty()) {
                val task = state.tasks.firstOrNull { !it.deleted && it.id == taskId }
                if (task != null) {
                    task.actualMinutes = max(0, task.actualMinutes) + minutes
                    task.lastWorkedAt = now
                    task.updatedAt = now
                }
            }
        }
        reset(device)
        val next = FocusEngine.suggest(state, now)
        val summary = if (minutes > 0)
            "Focus session complete: $minutes minute${if (minutes == 1) "" else "s"} logged" +
                (if (title.isNotEmpty()) " on '$title'." else ".")
        else "Focus session ended."
        if (next.hasSuggestion && next.task != null) {
            val t = next.task!!
            return summary + " Next useful action: ${t.title}" +
                (if (t.estimateMinutes > 0 || t.remainingMinutes > 0) " (${StateQuery.remainingEstimate(state.settings, t)} min)." else ".")
        }
        return summary + " " + next.shortMessage
    }

    fun status(device: DeviceSettings, now: Long): FocusStatus {
        val planned = clampFocusMinutes(device.focusPlannedMinutes)
        val elapsed = elapsedMs(device, now)
        val plannedMs = planned * 60000L
        return FocusStatus().apply {
            state = if (device.focusState.isEmpty()) "idle" else device.focusState
            taskId = device.focusTaskId
            taskTitle = device.focusTaskTitle
            plannedMinutes = planned
            elapsedMs = elapsed
            remainingMs = max(0L, plannedMs - elapsed)
            breakRemainingMs = if (device.focusState == "break" && device.breakUntil > now) device.breakUntil - now else 0L
            isOverrun = device.focusState == "active" && elapsed > plannedMs
        }
    }

    fun autoResumeIfBreakEnded(device: DeviceSettings, now: Long): Boolean {
        if (device.focusState != "break" || device.breakUntil <= 0 || now < device.breakUntil) return false
        device.breakStartedAt = 0L
        device.breakUntil = 0L
        device.focusOverrunAlertMinutes = 0
        if (device.focusStartedAt <= 0L) {
            device.focusState = "idle"
            device.focusSegmentStartedAt = 0L
        } else {
            if (device.focusStartedAt == 0L) device.focusStartedAt = now
            device.focusState = "active"
            device.focusSegmentStartedAt = now
        }
        return true
    }

    fun overrunCheck(state: AegisState, device: DeviceSettings, now: Long): FocusOverrunAlert? {
        autoResumeIfBreakEnded(device, now)
        if (device.focusState != "active") return null
        val elapsed = elapsedMs(device, now)
        val planned = clampFocusMinutes(device.focusPlannedMinutes)
        val plannedMs = planned * 60000L
        if (elapsed <= plannedMs) return null
        if (device.focusOverrunAlertMinutes > 0) return null
        val overrun = max(1, floor((elapsed - plannedMs) / 60000.0).toInt())
        device.focusOverrunAlertMinutes = overrun
        val task = if (device.focusTaskTitle.isBlank()) "your focus session" else "'${device.focusTaskTitle}'"
        val nextEvent = state.events.filter { !it.deleted && it.startAt > now }.sortedBy { it.startAt }.firstOrNull()
        val nextTask = StateQuery.openTasks(state).filter { it.id != device.focusTaskId && it.dueAt > now }.sortedBy { it.dueAt }.firstOrNull()
        var nextTitle = ""
        var nextKind = ""
        val displacement: String
        if (nextEvent != null && (nextTask == null || nextEvent.startAt <= nextTask.dueAt)) {
            nextTitle = nextEvent.title
            nextKind = "event"
            displacement = "It is displacing '${nextEvent.title}' at ${TimeUtil.formatTime(nextEvent.startAt)}."
        } else if (nextTask != null) {
            nextTitle = nextTask.title
            nextKind = "task"
            displacement = "It is pushing into '${nextTask.title}' due ${TimeUtil.formatDateTime(nextTask.dueAt)}."
        } else {
            displacement = "No later commitment is scheduled, but protect your recovery time."
        }
        val recommendedStop = now
        val plannedStop = max(device.focusStartedAt, now - (elapsed - plannedMs))
        return FocusOverrunAlert().apply {
            title = "Focus overrun"
            taskTitle = device.focusTaskTitle
            overrunMinutes = overrun
            this.nextTitle = nextTitle
            this.nextKind = nextKind
            recommendedStopAt = recommendedStop
            plannedStopAt = plannedStop
            detail = "You are $overrun minute${if (overrun == 1) "" else "s"} over on $task. $displacement " +
                "Recommended stop time: ${TimeUtil.formatTime(recommendedStop)}."
        }
    }

    fun weeklyProgress(state: AegisState, device: DeviceSettings, now: Long): WeeklyProgressInfo {
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val monday = today.minusDays((TimeUtil.isoWeekday(today) - 1).toLong())
        val weekStart = TimeUtil.dayStart(monday)
        val weekEnd = TimeUtil.dayStart(monday.plusDays(7))
        val minutes = state.workLogs.filter {
            !it.deleted && it.minutes > 0 && it.at >= weekStart && it.at < weekEnd && it.source.equals("focus", true)
        }.sumOf { it.minutes }
        val goal = if (device.weeklyFocusGoalMinutes > 0) device.weeklyFocusGoalMinutes else 600
        val percent = (minutes * 100.0 / goal).roundToInt()
        val message = "Focus this week: $minutes of $goal minutes ($percent%)." +
            if (minutes >= goal) " Weekly focus goal reached." else ""
        return WeeklyProgressInfo().apply {
            focusMinutes = minutes
            goalMinutes = goal
            this.percent = percent
            weekStartAt = weekStart
            weekEndAt = weekEnd
            this.message = message
        }
    }
}

class NowItem {
    var title: String = ""
    var detail: String = ""
    var kind: String = ""
    var time: String = ""
    var at: Long = 0L
    var minutes: Int = 0
}

class NowSnapshot {
    var doThisNow: NowItem = NowItem()
    var nextCommitment: NowItem = NowItem()
    val pressingIssues: MutableList<NowItem> = mutableListOf()
    val todayItems: MutableList<NowItem> = mutableListOf()
    val thisWeekItems: MutableList<NowItem> = mutableListOf()
    var focus: FocusStatus = FocusStatus()
    var weekly: WeeklyProgressInfo = WeeklyProgressInfo()
}

/** Builds the calm, minimal "Now" snapshot: one action, next commitment, pressing issues, today and this week. */
object NowBriefing {
    fun build(state: AegisState, device: DeviceSettings, now: Long): NowSnapshot {
        val snapshot = NowSnapshot()
        val focus = FocusCoach.status(device, now)
        snapshot.focus = focus
        snapshot.weekly = FocusCoach.weeklyProgress(state, device, now)

        if (focus.state == "active" || focus.state == "paused" || focus.state == "break") {
            val title = if (focus.taskTitle.isBlank()) "Focus session" else focus.taskTitle
            val detail = when (focus.state) {
                "break" -> "Break — ${max(1, ceil(focus.breakRemainingMs / 60000.0).toInt())} min left"
                "paused" -> "Paused — ${focus.remainingMs / 60000} min left"
                else -> "Focus in progress — " + if (focus.isOverrun)
                    "${max(1, ceil((focus.elapsedMs - focus.plannedMinutes * 60000L) / 60000.0).toInt())} min over"
                else "${max(1, ceil(focus.remainingMs / 60000.0).toInt())} min left"
            }
            snapshot.doThisNow = NowItem().apply {
                this.title = title
                this.detail = detail
                kind = "focus"
                minutes = max(1, ceil(focus.remainingMs / 60000.0).toInt())
            }
        } else {
            val suggestion = FocusEngine.suggest(state, now)
            if (suggestion.hasSuggestion && suggestion.task != null) {
                snapshot.doThisNow = NowItem().apply {
                    title = suggestion.task!!.title
                    detail = suggestion.message
                    kind = "task"
                    minutes = StateQuery.remainingEstimate(state.settings, suggestion.task)
                }
            } else {
                snapshot.doThisNow = NowItem().apply {
                    title = "Nothing urgent is waiting"
                    detail = suggestion.message
                    kind = "empty"
                }
            }
        }

        val nextEvent = state.events.filter { !it.deleted && it.startAt > now }.sortedBy { it.startAt }.firstOrNull()
        if (nextEvent != null) {
            val prep = if (nextEvent.notes.isNotBlank()) "Notes: " + shorten(nextEvent.notes, 140) else "Review what you need before it starts."
            snapshot.nextCommitment = NowItem().apply {
                title = nextEvent.title
                detail = prep
                kind = "event"
                at = nextEvent.startAt
                time = TimeUtil.formatDateTime(nextEvent.startAt)
            }
        } else {
            val nextTask = StateQuery.openTasks(state).filter { it.dueAt > now }.sortedBy { it.dueAt }.firstOrNull()
            if (nextTask != null) {
                snapshot.nextCommitment = NowItem().apply {
                    title = nextTask.title
                    detail = "~${StateQuery.remainingEstimate(state.settings, nextTask)} min remaining. Do a small first step."
                    kind = "task"
                    at = nextTask.dueAt
                    time = TimeUtil.formatDateTime(nextTask.dueAt)
                }
            } else {
                snapshot.nextCommitment = NowItem().apply {
                    title = "No upcoming commitments"
                    detail = "Your calendar and deadlines are clear."
                    kind = "empty"
                }
            }
        }

        for (warning in RiskEngine.detectAll(state, now, 7)
            .sortedWith(compareByDescending<RiskWarning> { it.severity }.thenBy { it.title.lowercase() }).take(3)) {
            snapshot.pressingIssues.add(NowItem().apply {
                title = warning.title
                detail = warning.detail
                kind = warning.kind
            })
        }

        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val dayStart = TimeUtil.dayStart(today)
        val dayEnd = TimeUtil.dayStart(today.plusDays(1))
        val todayItems = mutableListOf<NowItem>()
        for (event in state.events.filter { !it.deleted && it.endAt >= now && it.startAt < dayEnd }.sortedBy { it.startAt }) {
            todayItems.add(NowItem().apply {
                title = event.title
                detail = if (event.allDay) "All day" else TimeUtil.formatTime(event.startAt) + " – " + TimeUtil.formatTime(event.endAt)
                kind = "event"
                at = event.startAt
            })
        }
        for (task in StateQuery.openTasks(state).filter { it.dueAt >= dayStart && it.dueAt < dayEnd }.sortedBy { it.dueAt }) {
            todayItems.add(NowItem().apply {
                title = task.title
                detail = "Due ${TimeUtil.formatTime(task.dueAt)} · ~${StateQuery.remainingEstimate(state.settings, task)} min"
                kind = "task"
                at = task.dueAt
            })
        }
        snapshot.todayItems.addAll(todayItems.sortedBy { it.at })

        val weekEndAt = TimeUtil.dayStart(today.plusDays(7))
        val plan = CapacityEngine.buildPlan(state, now, 7)
        snapshot.thisWeekItems.add(NowItem().apply {
            title = "Workload"
            detail = "${plan.totalDueMinutes} min due / ${plan.totalAvailableMinutes} min available over 7 days"
            kind = "workload"
        })
        for (task in StateQuery.openTasks(state).filter { it.dueAt > now && it.dueAt < weekEndAt }.sortedBy { it.dueAt }.take(5)) {
            snapshot.thisWeekItems.add(NowItem().apply {
                title = task.title
                detail = "Task due ${TimeUtil.formatDateTime(task.dueAt)}"
                kind = "task"
                at = task.dueAt
            })
        }
        for (project in state.projects.filter { it.isActive && it.deadline > now && it.deadline < weekEndAt }.sortedBy { it.deadline }.take(5)) {
            snapshot.thisWeekItems.add(NowItem().apply {
                title = project.title
                detail = "Project deadline ${TimeUtil.formatDateTime(project.deadline)}"
                kind = "project"
                at = project.deadline
            })
        }
        return snapshot
    }

    private fun shorten(text: String, length: Int): String {
        val value = text.replace('\r', ' ').replace('\n', ' ').trim()
        return if (value.length <= length) value else value.take(length - 3) + "..."
    }
}

class DistractionClassification {
    var allowed: Boolean = true
    var category: String = "neutral"
    var reason: String = ""
}

class DistractionIntervention {
    var shouldAlert: Boolean = false
    var stage: Int = 0
    var appName: String = ""
    var message: String = ""
    var suggestRestriction: Boolean = false
    var applyRestriction: Boolean = false
}

/**
 * Progressive, configurable anti-doomscrolling policy. Focus rules always win, intentional breaks
 * and recreation are respected, and essential communication or educational use is not treated as doomscrolling.
 */
object DistractionPolicy {
    private val essentialTerms = arrayOf(
        "whatsapp", "telegram", "signal", "sms", "messages", "messaging", "phone", "dialer", "call",
        "gmail", "outlook", "mail", "email", "slack", "teams", "zoom", "meet", "work chat", "reply to",
    )
    private val educationalTerms = arrayOf(
        "lecture", "tutorial", "course", "study", "studying", "homework", "assignment", "documentation",
        "educational", "class", "lesson", "research", "reference", "wikipedia", "khan academy", "coursera",
        "udemy", "stack overflow", "stackoverflow", "textbook", "exam revision", "learning",
    )

    fun classify(state: AegisState, device: DeviceSettings?, now: Long, appName: String, contextText: String,
        baseCategory: String): DistractionClassification {
        val category = baseCategory.trim().lowercase().ifEmpty { "neutral" }
        val combined = "$appName $contextText".lowercase()
        if (category == "focus") return DistractionClassification().apply {
            allowed = true; this.category = "focus"; reason = "Activity rule marks this as focus."
        }
        if (device != null && (device.focusState.equals("break", true) || device.recreationUntil > now))
            return DistractionClassification().apply {
                allowed = true; this.category = "allowed"; reason = "Intentional break or planned recreation."
            }
        if ((device == null || device.allowEssentialCommunication) && containsAny(combined, essentialTerms))
            return DistractionClassification().apply {
                allowed = true; this.category = "allowed"; reason = "Essential communication."
            }
        if ((device == null || device.allowEducationalContent) && containsAny(combined, educationalTerms))
            return DistractionClassification().apply {
                allowed = true; this.category = "allowed"; reason = "Educational or reference use."
            }
        if (category == "distraction") return DistractionClassification().apply {
            allowed = false; this.category = "distraction"; reason = "Distracting app or site."
        }
        return DistractionClassification().apply {
            allowed = true; this.category = category; reason = "Not classified as distraction."
        }
    }

    fun evaluate(state: AegisState, device: DeviceSettings?, now: Long, appName: String, contextText: String,
        baseCategory: String, distractionMinutes: Int): DistractionIntervention {
        val none = DistractionIntervention().apply { this.appName = appName }
        if (device == null) return none
        if (!device.distractionInterventionsEnabled || AegisApp.isQuietHours(now, device)) return none
        val classification = classify(state, device, now, appName, contextText, baseCategory)
        if (classification.allowed) return none
        val app = appName.trim().ifEmpty { "a distracting app" }
        val sinceAlert = now - device.lastDistractionAlertAt
        val hourStart = TimeUtil.dateTimeToMillis(TimeUtil.millsToLocal(now).withMinute(0).withSecond(0).withNano(0))
        val stage = stageFor(device, distractionMinutes)
        if (stage == 0 || sinceAlert in 0 until 60000L) return none
        if (device.lastDistractionAlertAt >= hourStart && device.lastDistractionApp.equals(app, true) &&
            stage <= device.distractionStage) return none
        val target = returnTarget(state, device, now)
        val message = when (stage) {
            1 -> "You've been on $app for $distractionMinutes minutes. Reminder: return to $target."
            2 -> "Direct warning: $distractionMinutes minutes on $app is pulling you away from $target. Close it and return now."
            3 -> "Step away from $app now. $target needs you — start with one small step."
            else -> "$distractionMinutes minutes on $app is pushing $target back. Stop now and return to it."
        }
        device.distractionStage = stage
        device.lastDistractionAlertAt = now
        device.lastDistractionApp = app
        val restrict = stage == 4
        return DistractionIntervention().apply {
            shouldAlert = true
            this.stage = stage
            this.appName = app
            this.message = message
            suggestRestriction = restrict
            applyRestriction = restrict && device.distractionRestrictionEnabled
        }
    }

    fun markRecreation(device: DeviceSettings, minutes: Int, now: Long) {
        val duration = (if (minutes <= 0) 30 else minutes).coerceIn(1, 480)
        device.recreationUntil = now + duration * 60000L
    }

    fun endRecreation(device: DeviceSettings) {
        device.recreationUntil = 0L
    }

    private fun stageFor(device: DeviceSettings, minutes: Int): Int {
        val s1 = max(1, device.distractionStage1Minutes)
        val s2 = max(s1 + 1, device.distractionStage2Minutes)
        val s3 = max(s2 + 1, device.distractionStage3Minutes)
        val s4 = max(s3 + 1, device.distractionStage4Minutes)
        return when {
            minutes >= s4 -> 4
            minutes >= s3 -> 3
            minutes >= s2 -> 2
            minutes >= s1 -> 1
            else -> 0
        }
    }

    private fun returnTarget(state: AegisState?, device: DeviceSettings?, now: Long): String {
        if (device != null && device.focusTaskTitle.isNotBlank()) return "'${device.focusTaskTitle.trim()}'"
        if (state != null) {
            val suggestion = FocusEngine.suggest(state, now)
            if (suggestion.task != null) return "'${suggestion.task!!.title}'"
        }
        return "your priority"
    }

    private fun containsAny(text: String, terms: Array<String>): Boolean = terms.any { text.contains(it, true) }
}

class OnboardingStep {
    var id: String = ""
    var title: String = ""
    var ready: Boolean = false
    var optional: Boolean = false
}

class OnboardingStatus {
    var groqKeyEntered: Boolean = false
    var reasoningReady: Boolean = false
    var transcriptionReady: Boolean = false
    var cloudTtsReady: Boolean = false
    var fallbackReady: Boolean = false
    var googleConnected: Boolean = false
    var syncConfigured: Boolean = false
    var distractionConfigured: Boolean = false
    var completed: Boolean = false
    val steps: MutableList<OnboardingStep> = mutableListOf()
}

object Onboarding {
    fun groqKeyPresent(secrets: LocalSecrets?): Boolean =
        secrets != null && (secrets.llmApiKey.isNotBlank() || secrets.transcriptionApiKey.isNotBlank())

    fun applyGroqDefaults(device: DeviceSettings?, enableTranscription: Boolean) {
        if (device == null) return
        device.llmBaseUrl = AiProviders.GROQ_BASE_URL
        device.llmModel = AiProviders.GROQ_REASONING_MODEL
        device.llmEnabled = true
        device.ttsBaseUrl = AiProviders.GROQ_TTS_URL
        device.ttsModel = AiProviders.GROQ_TTS_MODEL
        if (device.ttsVoice.isBlank()) device.ttsVoice = "autumn"
        device.llmFallbackBaseUrl = AiProviders.OLLAMA_BASE_URL
        device.llmFallbackModel = AiProviders.OLLAMA_RECOMMENDED_MODEL
        device.llmFallbackEnabled = false
        if (enableTranscription) {
            device.transcriptionUrl = AiProviders.GROQ_STT_URL
            device.transcriptionModel = AiProviders.GROQ_STT_MODEL
            device.transcriptionReuseGroqKey = true
            device.transcriptionEnabled = true
        }
    }

    fun complete(device: DeviceSettings?) {
        if (device == null) return
        device.onboardingCompleted = true
        device.onboardingVersion = 1
    }

    fun status(deviceIn: DeviceSettings?, secrets: LocalSecrets?): OnboardingStatus {
        val device = deviceIn ?: DeviceSettings()
        val status = OnboardingStatus()
        val key = groqKeyPresent(secrets)
        status.groqKeyEntered = key
        status.reasoningReady = device.llmBaseUrl.isNotBlank() && device.llmModel.isNotBlank() &&
            (!device.llmBaseUrl.trim().trimEnd('/').equals(AiProviders.GROQ_BASE_URL, true) ||
                secrets?.llmApiKey.orEmpty().isNotBlank())
        val transcriptionKey = secrets != null && (secrets.transcriptionApiKey.isNotBlank() ||
            (device.transcriptionReuseGroqKey && secrets.llmApiKey.isNotBlank()))
        status.transcriptionReady = device.transcriptionEnabled && device.transcriptionUrl.isNotBlank() &&
            device.transcriptionModel.isNotBlank() && transcriptionKey
        status.cloudTtsReady = device.useCloudTts && GroqSpeech.isEndpoint(device.ttsBaseUrl) &&
            device.ttsModel.isNotBlank() && (key || secrets?.llmApiKey.orEmpty().isNotBlank())
        status.fallbackReady = device.llmFallbackEnabled && AiProviders.isLoopbackUrl(device.llmFallbackBaseUrl) &&
            device.llmFallbackModel.isNotBlank()
        status.googleConnected = device.googleConnected
        status.syncConfigured = device.autoSyncEnabled && device.syncPeerUrl.isNotBlank() &&
            secrets?.syncPassphrase.orEmpty().isNotBlank()
        status.distractionConfigured = device.activityEnabled && device.distractionInterventionsEnabled
        status.completed = device.onboardingCompleted && device.onboardingVersion >= 1
        status.steps.add(step("groq_key", "Add Groq API key", key, false))
        status.steps.add(step("reasoning", "Test reasoning model", status.reasoningReady, false))
        status.steps.add(step("transcription", "Test speech recognition", status.transcriptionReady, false))
        status.steps.add(step("cloud_tts", "Optional cloud voice", status.cloudTtsReady, true))
        status.steps.add(step("fallback", "Optional local Ollama fallback", status.fallbackReady, true))
        status.steps.add(step("google", "Optional Google Calendar", status.googleConnected, true))
        status.steps.add(step("sync", "Optional device sync", status.syncConfigured, true))
        status.steps.add(step("distraction", "Optional distraction monitoring", status.distractionConfigured, true))
        return status
    }

    private fun step(id: String, title: String, ready: Boolean, optional: Boolean) = OnboardingStep().apply {
        this.id = id
        this.title = title
        this.ready = ready
        this.optional = optional
    }
}
