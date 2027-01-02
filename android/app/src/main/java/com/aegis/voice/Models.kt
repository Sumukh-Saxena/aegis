package com.aegis.voice

import java.util.UUID

/**
 * Shared, synchronisable entity base. Timestamps are Unix epoch milliseconds (0 = unset).
 * The JSON field names (see StateJson.kt) are PascalCase so that state written by the Windows
 * and Android apps is byte-for-byte interchangeable.
 */
fun newId(): String = UUID.randomUUID().toString().replace("-", "")

/** Platform-specific defaults that the pure-JVM core cannot read itself. */
object PlatformDefaults {
    @Volatile
    var deviceName: String = "Android device"
}

abstract class EntityBase {
    var id: String = newId()
    var createdAt: Long = 0L
    var updatedAt: Long = 0L
    var deleted: Boolean = false
}

class TaskItem : EntityBase() {
    var title: String = ""
    var notes: String = ""
    /** open, done or cancelled. */
    var status: String = "open"
    var projectId: String = ""
    var goalId: String = ""
    /** 1 (low) .. 5 (critical). */
    var importance: Int = 3
    /** 0 means not estimated; the scheduler uses the default task length. */
    var estimateMinutes: Int = 0
    var actualMinutes: Int = 0
    var confirmedProgressMinutes: Int = 0
    var remainingMinutes: Int = 0
    var dueAt: Long = 0L
    var earliestStartAt: Long = 0L
    var lockedStartAt: Long = 0L
    var dependsOn: MutableList<String> = mutableListOf()
    var minSessionMinutes: Int = 0
    var maxSessionMinutes: Int = 0
    var prepBufferMinutes: Int = 0
    var fixed: Boolean = false
    /** When the reminder was delivered (0 = not yet delivered). Reset when a task is rescheduled. */
    var reminderSentAt: Long = 0L
    /** Empty, daily, weekdays, weekly, monthly or weekly:MON,WED. */
    var recurrence: String = ""
    var seriesId: String = ""
    var occurrenceKey: String = ""
    var energy: String = "any"
    var tags: MutableList<String> = mutableListOf()
    var source: String = "manual"
    var completedAt: Long = 0L
    var rescheduleCount: Int = 0
    var lastWorkedAt: Long = 0L

    val isOpen: Boolean
        get() = !deleted && !status.equals("done", true) && !status.equals("cancelled", true)
    val isCompleted: Boolean
        get() = status.equals("done", true)

    fun copyFrom(other: TaskItem) {
        id = other.id
        createdAt = other.createdAt
        updatedAt = other.updatedAt
        deleted = other.deleted
        title = other.title
        notes = other.notes
        status = other.status
        projectId = other.projectId
        goalId = other.goalId
        importance = other.importance
        estimateMinutes = other.estimateMinutes
        actualMinutes = other.actualMinutes
        confirmedProgressMinutes = other.confirmedProgressMinutes
        remainingMinutes = other.remainingMinutes
        dueAt = other.dueAt
        earliestStartAt = other.earliestStartAt
        lockedStartAt = other.lockedStartAt
        dependsOn = other.dependsOn.toMutableList()
        minSessionMinutes = other.minSessionMinutes
        maxSessionMinutes = other.maxSessionMinutes
        prepBufferMinutes = other.prepBufferMinutes
        fixed = other.fixed
        reminderSentAt = other.reminderSentAt
        recurrence = other.recurrence
        seriesId = other.seriesId
        occurrenceKey = other.occurrenceKey
        energy = other.energy
        tags = other.tags.toMutableList()
        source = other.source
        completedAt = other.completedAt
        rescheduleCount = other.rescheduleCount
        lastWorkedAt = other.lastWorkedAt
    }
}

class ProjectItem : EntityBase() {
    var title: String = ""
    var description: String = ""
    var goalId: String = ""
    var lifeArea: String = ""
    var contextId: String = ""
    var importance: Int = 3
    var startDate: Long = 0L
    var deadline: Long = 0L
    var status: String = "active"
    var pausedUntil: Long = 0L
    var budgetMinutesPerWeek: Int = 0
    var minWeeklyMinutes: Int = 0
    var preferredWeeklyMinutes: Int = 0
    var maxWeeklyMinutes: Int = 0
    var neglectToleranceDays: Int = 0
    var temporaryUrgency: Boolean = false
    val isActive: Boolean
        get() = !deleted && status.equals("active", true)
}

class RecurringSeries : EntityBase() {
    var title: String = ""
    var notes: String = ""
    var projectId: String = ""
    var goalId: String = ""
    var importance: Int = 3
    var estimateMinutes: Int = 30
    var recurrence: String = "daily"
    var interval: Int = 1
    var dueMinuteOfDay: Int = 18 * 60
    var startDate: String = ""
    var endDate: String = ""
    var paused: Boolean = false
    var pausedUntil: Long = 0L
    var exceptions: MutableList<String> = mutableListOf()
    var missedPolicy: String = "skip"
    var energy: String = "any"
    var fixed: Boolean = false
    var tags: MutableList<String> = mutableListOf()
}

class CommitmentContext : EntityBase() {
    var title: String = ""
    var kind: String = "period"
    var startDate: String = ""
    var endDate: String = ""
    var status: String = "active"
    var priorityMode: String = "balanced"
}

class RecommendationOutcome : EntityBase() {
    var insightId: String = ""
    var action: String = ""
    var outcome: String = "ignored"
    var note: String = ""
}

class SyncConflict : EntityBase() {
    var entityType: String = ""
    var entityId: String = ""
    var title: String = ""
    var summary: String = ""
    var resolved: Boolean = false
}

class GoalItem : EntityBase() {
    var title: String = ""
    var description: String = ""
    var importance: Int = 3
    var horizon: String = ""
    var targetDate: Long = 0L
    var status: String = "active"
    val isActive: Boolean
        get() = !deleted && status.equals("active", true)
}

class CalendarEvent : EntityBase() {
    var title: String = ""
    var notes: String = ""
    var startAt: Long = 0L
    var endAt: Long = 0L
    var allDay: Boolean = false
    var busy: Boolean = true
    var source: String = "manual"
    var calendarId: String = ""
    var externalId: String = ""
}

class MemoryItem : EntityBase() {
    var title: String = ""
    var content: String = ""
    var category: String = "fact"
    var importance: Int = 3
    var pinned: Boolean = false
    var source: String = "user"
}

class ActivityRecord : EntityBase() {
    var deviceId: String = ""
    var deviceName: String = ""
    var appName: String = ""
    /** focus, neutral or distraction. */
    var category: String = "neutral"
    var startedAt: Long = 0L
    var minutes: Int = 0
}

class WorkLog : EntityBase() {
    var entityType: String = "general"
    var entityId: String = ""
    var title: String = ""
    var minutes: Int = 0
    var note: String = ""
    var at: Long = 0L
    var source: String = "manual"
}

class Perspective {
    var role: String = ""
    var view: String = ""
    var risk: String = ""
    var recommendation: String = ""
    var confidence: Int = 3
}

class DecisionRecord : EntityBase() {
    var question: String = ""
    var context: String = ""
    var verdict: String = ""
    var confidence: Int = 0
    var perspectives: MutableList<Perspective> = mutableListOf()
    var mode: String = "local"
}

class ActivityRule(var pattern: String = "", var category: String = "neutral")

/** Preferences synchronised between devices. Device-specific settings live in DeviceSettings. */
class SharedSettings {
    var userName: String = ""
    var dailyCapacityMinutes: Int = 240
    var weekendCapacityMinutes: Int = 90
    var workdayStartMinute: Int = 8 * 60
    var workdayEndMinute: Int = 22 * 60
    /** ISO weekdays: 1 = Monday .. 7 = Sunday. */
    var workingDays: MutableList<Int> = mutableListOf(1, 2, 3, 4, 5)
    var bufferMinutes: Int = 10
    var defaultTaskMinutes: Int = 30
    var reminderLeadMinutes: Int = 15
    var overcommitThreshold: Double = 1.0
    var neglectDays: Int = 7
    var concentrationThreshold: Double = 0.55
    var distractionRatioThreshold: Double = 0.25
    var distractionAlertMinutes: Int = 45
    var morningBriefingEnabled: Boolean = false
    var morningBriefingMinute: Int = 8 * 60
    var eveningBriefingEnabled: Boolean = false
    var eveningBriefingMinute: Int = 21 * 60
    var weeklyBriefingEnabled: Boolean = false
    /** ISO weekday for the weekly review (7 = Sunday). */
    var weeklyBriefingDay: Int = 7
    var weeklyBriefingMinute: Int = 17 * 60
    var proactiveReminders: Boolean = true
    var rescheduleAlertCount: Int = 2
    var manualCapacityOverride: Boolean = false
    var activityRetentionDays: Int = 60
    var calendarPastDays: Int = 7
    var calendarFutureDays: Int = 30
    var activityRules: MutableList<ActivityRule> = defaultActivityRules()
    var updatedAt: Long = 0L

    fun normalize() {
        if (workingDays.isEmpty()) workingDays = mutableListOf(1, 2, 3, 4, 5)
        if (activityRules == null) activityRules = defaultActivityRules()
        if (dailyCapacityMinutes < 0) dailyCapacityMinutes = 0
        if (weekendCapacityMinutes < 0) weekendCapacityMinutes = 0
        if (defaultTaskMinutes <= 0) defaultTaskMinutes = 30
        if (neglectDays <= 0) neglectDays = 7
        if (overcommitThreshold <= 0) overcommitThreshold = 1.0
        if (concentrationThreshold <= 0 || concentrationThreshold > 1) concentrationThreshold = 0.55
        if (distractionRatioThreshold <= 0 || distractionRatioThreshold > 1) distractionRatioThreshold = 0.25
        if (distractionAlertMinutes <= 0) distractionAlertMinutes = 45
        if (workdayStartMinute < 0) workdayStartMinute = 0
        if (workdayEndMinute > 1440) workdayEndMinute = 1440
        if (workdayEndMinute <= workdayStartMinute) workdayEndMinute = Math.min(1440, workdayStartMinute + 60)
    }

    companion object {
        fun defaultActivityRules(): MutableList<ActivityRule> = mutableListOf(
            ActivityRule("youtube", "distraction"),
            ActivityRule("reddit", "distraction"),
            ActivityRule("instagram", "distraction"),
            ActivityRule("tiktok", "distraction"),
            ActivityRule("facebook", "distraction"),
            ActivityRule("x.com", "distraction"),
            ActivityRule("twitter", "distraction"),
            ActivityRule("netflix", "distraction"),
            ActivityRule("twitch", "distraction"),
            ActivityRule("android studio", "focus"),
            ActivityRule("visual studio", "focus"),
            ActivityRule("intellij", "focus"),
            ActivityRule("pycharm", "focus"),
            ActivityRule("code", "focus"),
            ActivityRule("word", "focus"),
            ActivityRule("excel", "focus"),
            ActivityRule("powerpoint", "focus"),
            ActivityRule("notion", "focus"),
            ActivityRule("obsidian", "focus"),
            ActivityRule("terminal", "focus"),
            ActivityRule("docs", "focus"),
            ActivityRule("pdf", "focus"),
            ActivityRule("zoom", "neutral"),
            ActivityRule("teams", "neutral"),
            ActivityRule("meet", "neutral"),
        )
    }
}

/** Settings that stay on this device (voice, activity tracking, integrations, local delivery). */
class DeviceSettings {
    var deviceId: String = newId()
    var deviceName: String = PlatformDefaults.deviceName
    var voiceName: String = ""
    var speakingRate: Int = 0
    var speechMuted: Boolean = false
    var volume: Int = 85
    var communicationStyle: String = "Direct"
    var quietStartMinute: Int = 22 * 60
    var quietEndMinute: Int = 7 * 60
    var speakReminders: Boolean = true
    var activityEnabled: Boolean = false
    var activitySampleSeconds: Int = 60
    var transcriptionEnabled: Boolean = false
    var transcriptionUrl: String = ""
    var transcriptionModel: String = ""
    var transcriptionLanguage: String = ""
    var transcriptionVocabulary: String = ""
    var transcriptionReuseGroqKey: Boolean = false
    var transcriptionDailyBudget: Int = 20
    var transcriptionRequestsToday: Int = 0
    var transcriptionBudgetDate: String = ""
    var recordingSeconds: Int = 18
    var followUpSeconds: Int = 0
    var llmShareVoiceTranscript: Boolean = false
    var llmShareHistory: Boolean = false
    var llmShareProjects: Boolean = false
    var llmNativeTools: Boolean = false
    var llmStreaming: Boolean = false
    var nativeConfidencePercent: Int = 65
    var llmEnabled: Boolean = false
    var llmBaseUrl: String = ""
    var llmModel: String = ""
    var llmMinimalContext: Boolean = true
    var llmShareTasks: Boolean = false
    var llmShareCalendar: Boolean = false
    var llmShareMemories: Boolean = false
    var llmShareBehavior: Boolean = false
    var llmDailyBudget: Int = 20
    var llmRequestsToday: Int = 0
    var llmBudgetDate: String = ""
    var councilUseLlm: Boolean = false
    var googleClientId: String = ""
    var googleCalendarId: String = "primary"
    var googleConnected: Boolean = false
    var autoGoogleSyncEnabled: Boolean = false
    var googleSyncIntervalMinutes: Int = 30
    var lastGoogleSyncError: String = ""
    var syncPort: Int = 8765
    var syncServerEnabled: Boolean = false
    var autoSyncEnabled: Boolean = false
    var syncIntervalMinutes: Int = 5
    var syncPeerUrl: String = ""
    var lastSyncError: String = ""
    var lastBackupAt: Long = 0L
    var lastMorningBriefingDate: String = ""
    var lastEveningBriefingDate: String = ""
    var lastWeeklyBriefingDate: String = ""
    var lastActivitySampleAt: Long = 0L
    var lastSyncAt: Long = 0L
    var lastGoogleSyncAt: Long = 0L
    var useCloudTts: Boolean = false
    var ttsBaseUrl: String = "https://api.groq.com/openai/v1/audio/speech"
    var ttsModel: String = "canopylabs/orpheus-v1-english"
    var ttsVoice: String = "autumn"
    var llmFallbackEnabled: Boolean = true
    var llmFallbackBaseUrl: String = "http://localhost:11434/v1"
    var llmFallbackModel: String = "qwen3:4b"
    var focusState: String = "idle"
    var focusTaskId: String = ""
    var focusTaskTitle: String = ""
    var focusPlannedMinutes: Int = 25
    var focusStartedAt: Long = 0L
    var focusElapsedMs: Long = 0L
    var focusSegmentStartedAt: Long = 0L
    var breakStartedAt: Long = 0L
    var breakUntil: Long = 0L
    var focusOverrunAlertMinutes: Int = 0
    var weeklyFocusGoalMinutes: Int = 600
    var distractionInterventionsEnabled: Boolean = true
    var distractionStage1Minutes: Int = 3
    var distractionStage2Minutes: Int = 8
    var distractionStage3Minutes: Int = 15
    var distractionStage4Minutes: Int = 25
    var distractionRestrictionEnabled: Boolean = false
    var allowEducationalContent: Boolean = true
    var allowEssentialCommunication: Boolean = true
    var recreationUntil: Long = 0L
    var lastDistractionAlertAt: Long = 0L
    var distractionStage: Int = 0
    var lastDistractionApp: String = ""
    var onboardingCompleted: Boolean = false
    var onboardingVersion: Int = 0

    fun normalize() {
        if (deviceId.isEmpty()) deviceId = newId()
        if (deviceName.isEmpty()) deviceName = PlatformDefaults.deviceName
        if (communicationStyle.isEmpty()) communicationStyle = "Direct"
        if (volume < 0) volume = 0
        if (volume > 100) volume = 100
        if (speakingRate < -10) speakingRate = -10
        if (speakingRate > 10) speakingRate = 10
        if (quietStartMinute < 0 || quietStartMinute >= 1440) quietStartMinute = 22 * 60
        if (quietEndMinute < 0 || quietEndMinute >= 1440) quietEndMinute = 7 * 60
        if (activitySampleSeconds < 15) activitySampleSeconds = 60
        if (googleCalendarId.isEmpty()) googleCalendarId = "primary"
        if (googleSyncIntervalMinutes < 5) googleSyncIntervalMinutes = 30
        if (syncIntervalMinutes < 1) syncIntervalMinutes = 5
        if (syncPort <= 0 || syncPort > 65535) syncPort = 8765
        if (ttsBaseUrl.isEmpty()) ttsBaseUrl = "https://api.groq.com/openai/v1/audio/speech"
        if (ttsModel.isEmpty()) ttsModel = "canopylabs/orpheus-v1-english"
        if (ttsVoice.isEmpty()) ttsVoice = "autumn"
        if (llmFallbackBaseUrl.isEmpty()) llmFallbackBaseUrl = "http://localhost:11434/v1"
        if (llmFallbackModel.isEmpty()) llmFallbackModel = "qwen3:4b"
        if (focusState !in setOf("idle", "active", "paused", "break")) focusState = "idle"
        if (focusPlannedMinutes !in 5..240) focusPlannedMinutes = 25
        if (focusStartedAt < 0) focusStartedAt = 0L
        if (focusElapsedMs < 0) focusElapsedMs = 0L
        if (focusSegmentStartedAt < 0) focusSegmentStartedAt = 0L
        if (breakStartedAt < 0) breakStartedAt = 0L
        if (breakUntil < 0) breakUntil = 0L
        if (focusOverrunAlertMinutes < 0) focusOverrunAlertMinutes = 0
        if (weeklyFocusGoalMinutes <= 0) weeklyFocusGoalMinutes = 600
        if (distractionStage1Minutes < 1) distractionStage1Minutes = 3
        if (distractionStage2Minutes <= distractionStage1Minutes) distractionStage2Minutes = distractionStage1Minutes + 1
        if (distractionStage3Minutes <= distractionStage2Minutes) distractionStage3Minutes = distractionStage2Minutes + 1
        if (distractionStage4Minutes <= distractionStage3Minutes) distractionStage4Minutes = distractionStage3Minutes + 1
        if (distractionStage !in 0..4) distractionStage = 0
        if (recreationUntil < 0) recreationUntil = 0L
        if (lastDistractionAlertAt < 0) lastDistractionAlertAt = 0L
    }

    fun copy(): DeviceSettings = StateJson.deviceFromJson(StateJson.deviceToJson(this).toString())
}

/** Secrets stored encrypted on this device; never synchronised or exported in plain text. */
class LocalSecrets {
    var transcriptionApiKey: String = ""
    var llmApiKey: String = ""
    var googleClientSecret: String = ""
    var googleRefreshToken: String = ""
    var googleAccessToken: String = ""
    var googleTokenExpiresAt: Long = 0L
    var syncPassphrase: String = ""
}

class AegisState {
    var version: Int = 1
    var tasks: MutableList<TaskItem> = mutableListOf()
    var projects: MutableList<ProjectItem> = mutableListOf()
    var goals: MutableList<GoalItem> = mutableListOf()
    var events: MutableList<CalendarEvent> = mutableListOf()
    var memories: MutableList<MemoryItem> = mutableListOf()
    var activities: MutableList<ActivityRecord> = mutableListOf()
    var workLogs: MutableList<WorkLog> = mutableListOf()
    var decisions: MutableList<DecisionRecord> = mutableListOf()
    var recurringSeries: MutableList<RecurringSeries> = mutableListOf()
    var contexts: MutableList<CommitmentContext> = mutableListOf()
    var recommendationOutcomes: MutableList<RecommendationOutcome> = mutableListOf()
    var syncConflicts: MutableList<SyncConflict> = mutableListOf()
    var settings: SharedSettings = SharedSettings()

    fun normalize() {
        version = 1
        if (settings == null) settings = SharedSettings()
        settings.normalize()
        for (task in tasks) {
            if (task.title == null) task.title = ""
            if (task.notes == null) task.notes = ""
            if (task.status == null) task.status = "open"
            if (task.projectId == null) task.projectId = ""
            if (task.goalId == null) task.goalId = ""
            if (task.recurrence == null) task.recurrence = ""
            if (task.energy == null) task.energy = "any"
            if (task.source == null) task.source = "manual"
            if (task.tags == null) task.tags = mutableListOf()
            if (task.importance < 1) task.importance = 3
            if (task.importance > 5) task.importance = 5
        }
        for (project in projects) {
            if (project.title == null) project.title = ""
            if (project.description == null) project.description = ""
            if (project.goalId == null) project.goalId = ""
            if (project.status == null) project.status = "active"
            if (project.importance < 1) project.importance = 3
            if (project.importance > 5) project.importance = 5
        }
        for (goal in goals) {
            if (goal.title == null) goal.title = ""
            if (goal.description == null) goal.description = ""
            if (goal.horizon == null) goal.horizon = ""
            if (goal.status == null) goal.status = "active"
            if (goal.importance < 1) goal.importance = 3
            if (goal.importance > 5) goal.importance = 5
        }
        for (event in events) {
            if (event.title == null) event.title = ""
            if (event.notes == null) event.notes = ""
            if (event.source == null) event.source = "manual"
            if (event.calendarId == null) event.calendarId = ""
            if (event.externalId == null) event.externalId = ""
        }
        for (memory in memories) {
            if (memory.title == null) memory.title = ""
            if (memory.content == null) memory.content = ""
            if (memory.category == null) memory.category = "fact"
            if (memory.source == null) memory.source = "user"
            if (memory.importance < 1) memory.importance = 3
        }
        for (activity in activities) {
            if (activity.appName == null) activity.appName = ""
            if (activity.category == null) activity.category = "neutral"
            if (activity.deviceId == null) activity.deviceId = ""
            if (activity.deviceName == null) activity.deviceName = ""
        }
        for (log in workLogs) {
            if (log.entityType == null) log.entityType = "general"
            if (log.entityId == null) log.entityId = ""
            if (log.title == null) log.title = ""
            if (log.note == null) log.note = ""
            if (log.source == null) log.source = "manual"
        }
        for (decision in decisions) {
            if (decision.question == null) decision.question = ""
            if (decision.context == null) decision.context = ""
            if (decision.verdict == null) decision.verdict = ""
            if (decision.mode == null) decision.mode = "local"
            if (decision.perspectives == null) decision.perspectives = mutableListOf()
        }
    }

    fun findProject(id: String?): ProjectItem? {
        if (id.isNullOrEmpty()) return null
        return projects.firstOrNull { !it.deleted && it.id == id }
    }

    fun findGoal(id: String?): GoalItem? {
        if (id.isNullOrEmpty()) return null
        return goals.firstOrNull { !it.deleted && it.id == id }
    }

    fun findProjectByTitle(title: String?): ProjectItem? {
        if (title.isNullOrBlank()) return null
        val q = title.trim()
        return projects.firstOrNull { !it.deleted && it.title.equals(q, true) }
    }
}
