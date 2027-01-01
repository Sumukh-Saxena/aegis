package com.aegis.voice

import org.json.JSONArray
import org.json.JSONObject

/**
 * JSON mapping for the shared state model. Field names are PascalCase to match the C#
 * JavaScriptSerializer output used by the Windows app, so a state.json written on either
 * platform can be read, synced and backed up on the other.
 */
internal fun JSONObject.str(name: String, fallback: String = ""): String {
    if (!has(name) || isNull(name)) return fallback
    val value = get(name)
    return if (value is String) value else value.toString()
}

internal fun JSONObject.lng(name: String, fallback: Long = 0L): Long {
    if (!has(name) || isNull(name)) return fallback
    return when (val value = get(name)) {
        is Number -> value.toLong()
        is String -> value.toLongOrNull() ?: fallback
        else -> fallback
    }
}

internal fun JSONObject.intg(name: String, fallback: Int = 0): Int = lng(name, fallback.toLong()).toInt()

internal fun JSONObject.dbl(name: String, fallback: Double = 0.0): Double {
    if (!has(name) || isNull(name)) return fallback
    return when (val value = get(name)) {
        is Number -> value.toDouble()
        is String -> value.toDoubleOrNull() ?: fallback
        else -> fallback
    }
}

internal fun JSONObject.bool(name: String, fallback: Boolean = false): Boolean {
    if (!has(name) || isNull(name)) return fallback
    return when (val value = get(name)) {
        is Boolean -> value
        is String -> value.equals("true", true)
        else -> fallback
    }
}

private fun JSONObject.sub(name: String): JSONObject? {
    if (!has(name) || isNull(name)) return null
    return get(name) as? JSONObject
}

private fun JSONObject.arr(name: String): JSONArray? {
    if (!has(name) || isNull(name)) return null
    return get(name) as? JSONArray
}

object StateJson {

    // ------------------------------------------------------------------ serialize

    fun taskToJson(t: TaskItem): JSONObject = JSONObject()
        .put("Id", t.id).put("CreatedAt", t.createdAt).put("UpdatedAt", t.updatedAt).put("Deleted", t.deleted)
        .put("Title", t.title).put("Notes", t.notes).put("Status", t.status).put("ProjectId", t.projectId)
        .put("GoalId", t.goalId).put("Importance", t.importance).put("EstimateMinutes", t.estimateMinutes)
        .put("ActualMinutes", t.actualMinutes).put("ConfirmedProgressMinutes", t.confirmedProgressMinutes)
        .put("RemainingMinutes", t.remainingMinutes)
        .put("DueAt", t.dueAt).put("EarliestStartAt", t.earliestStartAt).put("LockedStartAt", t.lockedStartAt)
        .put("DependsOn", JSONArray(t.dependsOn))
        .put("MinSessionMinutes", t.minSessionMinutes).put("MaxSessionMinutes", t.maxSessionMinutes)
        .put("PrepBufferMinutes", t.prepBufferMinutes).put("Fixed", t.fixed)
        .put("ReminderSentAt", t.reminderSentAt).put("Recurrence", t.recurrence)
        .put("SeriesId", t.seriesId).put("OccurrenceKey", t.occurrenceKey)
        .put("Energy", t.energy).put("Tags", JSONArray(t.tags)).put("Source", t.source)
        .put("CompletedAt", t.completedAt).put("RescheduleCount", t.rescheduleCount).put("LastWorkedAt", t.lastWorkedAt)

    fun projectToJson(p: ProjectItem): JSONObject = JSONObject()
        .put("Id", p.id).put("CreatedAt", p.createdAt).put("UpdatedAt", p.updatedAt).put("Deleted", p.deleted)
        .put("Title", p.title).put("Description", p.description).put("GoalId", p.goalId)
        .put("LifeArea", p.lifeArea).put("ContextId", p.contextId)
        .put("Importance", p.importance).put("StartDate", p.startDate).put("Deadline", p.deadline).put("Status", p.status)
        .put("PausedUntil", p.pausedUntil)
        .put("BudgetMinutesPerWeek", p.budgetMinutesPerWeek)
        .put("MinWeeklyMinutes", p.minWeeklyMinutes).put("PreferredWeeklyMinutes", p.preferredWeeklyMinutes)
        .put("MaxWeeklyMinutes", p.maxWeeklyMinutes).put("NeglectToleranceDays", p.neglectToleranceDays)
        .put("TemporaryUrgency", p.temporaryUrgency)

    fun goalToJson(g: GoalItem): JSONObject = JSONObject()
        .put("Id", g.id).put("CreatedAt", g.createdAt).put("UpdatedAt", g.updatedAt).put("Deleted", g.deleted)
        .put("Title", g.title).put("Description", g.description).put("Importance", g.importance)
        .put("Horizon", g.horizon).put("TargetDate", g.targetDate).put("Status", g.status)

    fun eventToJson(e: CalendarEvent): JSONObject = JSONObject()
        .put("Id", e.id).put("CreatedAt", e.createdAt).put("UpdatedAt", e.updatedAt).put("Deleted", e.deleted)
        .put("Title", e.title).put("Notes", e.notes).put("StartAt", e.startAt).put("EndAt", e.endAt)
        .put("AllDay", e.allDay).put("Busy", e.busy).put("Source", e.source)
        .put("CalendarId", e.calendarId).put("ExternalId", e.externalId)

    fun memoryToJson(m: MemoryItem): JSONObject = JSONObject()
        .put("Id", m.id).put("CreatedAt", m.createdAt).put("UpdatedAt", m.updatedAt).put("Deleted", m.deleted)
        .put("Title", m.title).put("Content", m.content).put("Category", m.category)
        .put("Importance", m.importance).put("Pinned", m.pinned).put("Source", m.source)

    fun activityToJson(a: ActivityRecord): JSONObject = JSONObject()
        .put("Id", a.id).put("CreatedAt", a.createdAt).put("UpdatedAt", a.updatedAt).put("Deleted", a.deleted)
        .put("DeviceId", a.deviceId).put("DeviceName", a.deviceName).put("AppName", a.appName)
        .put("Category", a.category).put("StartedAt", a.startedAt).put("Minutes", a.minutes)

    fun workLogToJson(w: WorkLog): JSONObject = JSONObject()
        .put("Id", w.id).put("CreatedAt", w.createdAt).put("UpdatedAt", w.updatedAt).put("Deleted", w.deleted)
        .put("EntityType", w.entityType).put("EntityId", w.entityId).put("Title", w.title)
        .put("Minutes", w.minutes).put("Note", w.note).put("At", w.at).put("Source", w.source)

    fun perspectiveToJson(p: Perspective): JSONObject = JSONObject()
        .put("Role", p.role).put("View", p.view).put("Risk", p.risk)
        .put("Recommendation", p.recommendation).put("Confidence", p.confidence)

    fun decisionToJson(d: DecisionRecord): JSONObject = JSONObject()
        .put("Id", d.id).put("CreatedAt", d.createdAt).put("UpdatedAt", d.updatedAt).put("Deleted", d.deleted)
        .put("Question", d.question).put("Context", d.context).put("Verdict", d.verdict)
        .put("Confidence", d.confidence)
        .put("Perspectives", JSONArray().also { array -> d.perspectives.forEach { array.put(perspectiveToJson(it)) } })
        .put("Mode", d.mode)

    fun settingsToJson(s: SharedSettings): JSONObject {
        val rules = JSONArray()
        s.activityRules.forEach { rules.put(JSONObject().put("Pattern", it.pattern).put("Category", it.category)) }
        return JSONObject()
            .put("UserName", s.userName)
            .put("DailyCapacityMinutes", s.dailyCapacityMinutes)
            .put("WeekendCapacityMinutes", s.weekendCapacityMinutes)
            .put("WorkdayStartMinute", s.workdayStartMinute)
            .put("WorkdayEndMinute", s.workdayEndMinute)
            .put("WorkingDays", JSONArray(s.workingDays))
            .put("BufferMinutes", s.bufferMinutes)
            .put("DefaultTaskMinutes", s.defaultTaskMinutes)
            .put("ReminderLeadMinutes", s.reminderLeadMinutes)
            .put("OvercommitThreshold", s.overcommitThreshold)
            .put("NeglectDays", s.neglectDays)
            .put("ConcentrationThreshold", s.concentrationThreshold)
            .put("DistractionRatioThreshold", s.distractionRatioThreshold)
            .put("DistractionAlertMinutes", s.distractionAlertMinutes)
            .put("MorningBriefingEnabled", s.morningBriefingEnabled)
            .put("MorningBriefingMinute", s.morningBriefingMinute)
            .put("EveningBriefingEnabled", s.eveningBriefingEnabled)
            .put("EveningBriefingMinute", s.eveningBriefingMinute)
            .put("WeeklyBriefingEnabled", s.weeklyBriefingEnabled)
            .put("WeeklyBriefingDay", s.weeklyBriefingDay)
            .put("WeeklyBriefingMinute", s.weeklyBriefingMinute)
            .put("ProactiveReminders", s.proactiveReminders)
            .put("RescheduleAlertCount", s.rescheduleAlertCount)
            .put("ManualCapacityOverride", s.manualCapacityOverride)
            .put("ActivityRetentionDays", s.activityRetentionDays)
            .put("CalendarPastDays", s.calendarPastDays)
            .put("CalendarFutureDays", s.calendarFutureDays)
            .put("ActivityRules", rules)
            .put("UpdatedAt", s.updatedAt)
    }

    fun stateToJson(state: AegisState): JSONObject = JSONObject()
        .put("Version", 1)
        .put("Tasks", JSONArray().also { a -> state.tasks.forEach { a.put(taskToJson(it)) } })
        .put("Projects", JSONArray().also { a -> state.projects.forEach { a.put(projectToJson(it)) } })
        .put("Goals", JSONArray().also { a -> state.goals.forEach { a.put(goalToJson(it)) } })
        .put("Events", JSONArray().also { a -> state.events.forEach { a.put(eventToJson(it)) } })
        .put("Memories", JSONArray().also { a -> state.memories.forEach { a.put(memoryToJson(it)) } })
        .put("Activities", JSONArray().also { a -> state.activities.forEach { a.put(activityToJson(it)) } })
        .put("WorkLogs", JSONArray().also { a -> state.workLogs.forEach { a.put(workLogToJson(it)) } })
        .put("Decisions", JSONArray().also { a -> state.decisions.forEach { a.put(decisionToJson(it)) } })
        .put("RecurringSeries", JSONArray().also { a -> state.recurringSeries.forEach { a.put(seriesToJson(it)) } })
        .put("Contexts", JSONArray().also { a -> state.contexts.forEach { a.put(contextToJson(it)) } })
        .put("RecommendationOutcomes", JSONArray().also { a -> state.recommendationOutcomes.forEach { a.put(outcomeToJson(it)) } })
        .put("SyncConflicts", JSONArray().also { a -> state.syncConflicts.forEach { a.put(conflictToJson(it)) } })
        .put("Settings", settingsToJson(state.settings))

    fun seriesToJson(s: RecurringSeries): JSONObject = JSONObject()
        .put("Id", s.id).put("CreatedAt", s.createdAt).put("UpdatedAt", s.updatedAt).put("Deleted", s.deleted)
        .put("Title", s.title).put("Notes", s.notes).put("ProjectId", s.projectId).put("GoalId", s.goalId)
        .put("Importance", s.importance).put("EstimateMinutes", s.estimateMinutes).put("Recurrence", s.recurrence)
        .put("Interval", s.interval).put("DueMinuteOfDay", s.dueMinuteOfDay).put("StartDate", s.startDate)
        .put("EndDate", s.endDate).put("Paused", s.paused).put("PausedUntil", s.pausedUntil)
        .put("Exceptions", JSONArray(s.exceptions)).put("MissedPolicy", s.missedPolicy)
        .put("Energy", s.energy).put("Fixed", s.fixed).put("Tags", JSONArray(s.tags))

    fun contextToJson(c: CommitmentContext): JSONObject = JSONObject()
        .put("Id", c.id).put("CreatedAt", c.createdAt).put("UpdatedAt", c.updatedAt).put("Deleted", c.deleted)
        .put("Title", c.title).put("Kind", c.kind).put("StartDate", c.startDate).put("EndDate", c.endDate)
        .put("Status", c.status).put("PriorityMode", c.priorityMode)

    fun outcomeToJson(r: RecommendationOutcome): JSONObject = JSONObject()
        .put("Id", r.id).put("CreatedAt", r.createdAt).put("UpdatedAt", r.updatedAt).put("Deleted", r.deleted)
        .put("InsightId", r.insightId).put("Action", r.action).put("Outcome", r.outcome).put("Note", r.note)

    fun conflictToJson(c: SyncConflict): JSONObject = JSONObject()
        .put("Id", c.id).put("CreatedAt", c.createdAt).put("UpdatedAt", c.updatedAt).put("Deleted", c.deleted)
        .put("EntityType", c.entityType).put("EntityId", c.entityId).put("Title", c.title)
        .put("Summary", c.summary).put("Resolved", c.resolved)

    fun serializeState(state: AegisState): String = stateToJson(state).toString()

    fun deviceToJson(d: DeviceSettings): JSONObject = JSONObject()
        .put("DeviceId", d.deviceId).put("DeviceName", d.deviceName).put("VoiceName", d.voiceName)
        .put("SpeakingRate", d.speakingRate).put("Volume", d.volume).put("SpeechMuted", d.speechMuted)
        .put("CommunicationStyle", d.communicationStyle).put("QuietStartMinute", d.quietStartMinute)
        .put("QuietEndMinute", d.quietEndMinute).put("SpeakReminders", d.speakReminders)
        .put("ActivityEnabled", d.activityEnabled).put("ActivitySampleSeconds", d.activitySampleSeconds)
        .put("TranscriptionEnabled", d.transcriptionEnabled)
        .put("TranscriptionUrl", d.transcriptionUrl)
        .put("TranscriptionModel", d.transcriptionModel)
        .put("TranscriptionLanguage", d.transcriptionLanguage)
        .put("TranscriptionVocabulary", d.transcriptionVocabulary)
        .put("TranscriptionReuseGroqKey", d.transcriptionReuseGroqKey)
        .put("TranscriptionDailyBudget", d.transcriptionDailyBudget)
        .put("TranscriptionRequestsToday", d.transcriptionRequestsToday)
        .put("TranscriptionBudgetDate", d.transcriptionBudgetDate)
        .put("RecordingSeconds", d.recordingSeconds)
        .put("FollowUpSeconds", d.followUpSeconds)
        .put("LlmShareVoiceTranscript", d.llmShareVoiceTranscript)
        .put("LlmShareHistory", d.llmShareHistory)
        .put("LlmShareProjects", d.llmShareProjects)
        .put("LlmNativeTools", d.llmNativeTools)
        .put("LlmStreaming", d.llmStreaming)
        .put("NativeConfidencePercent", d.nativeConfidencePercent)
        .put("LlmEnabled", d.llmEnabled).put("LlmBaseUrl", d.llmBaseUrl).put("LlmModel", d.llmModel)
        .put("LlmMinimalContext", d.llmMinimalContext)
        .put("LlmShareTasks", d.llmShareTasks)
        .put("LlmShareCalendar", d.llmShareCalendar)
        .put("LlmShareMemories", d.llmShareMemories)
        .put("LlmShareBehavior", d.llmShareBehavior)
        .put("LlmDailyBudget", d.llmDailyBudget)
        .put("LlmRequestsToday", d.llmRequestsToday)
        .put("LlmBudgetDate", d.llmBudgetDate)
        .put("CouncilUseLlm", d.councilUseLlm).put("GoogleClientId", d.googleClientId)
        .put("GoogleCalendarId", d.googleCalendarId).put("GoogleConnected", d.googleConnected)
        .put("AutoGoogleSyncEnabled", d.autoGoogleSyncEnabled)
        .put("GoogleSyncIntervalMinutes", d.googleSyncIntervalMinutes)
        .put("LastGoogleSyncError", d.lastGoogleSyncError)
        .put("SyncPort", d.syncPort).put("SyncServerEnabled", d.syncServerEnabled)
        .put("AutoSyncEnabled", d.autoSyncEnabled).put("SyncIntervalMinutes", d.syncIntervalMinutes)
        .put("SyncPeerUrl", d.syncPeerUrl).put("LastSyncError", d.lastSyncError)
        .put("LastBackupAt", d.lastBackupAt)
        .put("LastMorningBriefingDate", d.lastMorningBriefingDate)
        .put("LastEveningBriefingDate", d.lastEveningBriefingDate)
        .put("LastWeeklyBriefingDate", d.lastWeeklyBriefingDate)
        .put("LastActivitySampleAt", d.lastActivitySampleAt).put("LastSyncAt", d.lastSyncAt)
        .put("LastGoogleSyncAt", d.lastGoogleSyncAt)
        .put("UseCloudTts", d.useCloudTts).put("TtsBaseUrl", d.ttsBaseUrl)
        .put("TtsModel", d.ttsModel).put("TtsVoice", d.ttsVoice)
        .put("LlmFallbackEnabled", d.llmFallbackEnabled).put("LlmFallbackBaseUrl", d.llmFallbackBaseUrl)
        .put("LlmFallbackModel", d.llmFallbackModel)
        .put("FocusState", d.focusState).put("FocusTaskId", d.focusTaskId).put("FocusTaskTitle", d.focusTaskTitle)
        .put("FocusPlannedMinutes", d.focusPlannedMinutes).put("FocusStartedAt", d.focusStartedAt)
        .put("FocusElapsedMs", d.focusElapsedMs).put("FocusSegmentStartedAt", d.focusSegmentStartedAt)
        .put("BreakStartedAt", d.breakStartedAt).put("BreakUntil", d.breakUntil)
        .put("FocusOverrunAlertMinutes", d.focusOverrunAlertMinutes)
        .put("WeeklyFocusGoalMinutes", d.weeklyFocusGoalMinutes)
        .put("DistractionInterventionsEnabled", d.distractionInterventionsEnabled)
        .put("DistractionStage1Minutes", d.distractionStage1Minutes)
        .put("DistractionStage2Minutes", d.distractionStage2Minutes)
        .put("DistractionStage3Minutes", d.distractionStage3Minutes)
        .put("DistractionStage4Minutes", d.distractionStage4Minutes)
        .put("DistractionRestrictionEnabled", d.distractionRestrictionEnabled)
        .put("AllowEducationalContent", d.allowEducationalContent)
        .put("AllowEssentialCommunication", d.allowEssentialCommunication)
        .put("RecreationUntil", d.recreationUntil)
        .put("LastDistractionAlertAt", d.lastDistractionAlertAt)
        .put("DistractionStage", d.distractionStage)
        .put("LastDistractionApp", d.lastDistractionApp)
        .put("OnboardingCompleted", d.onboardingCompleted)
        .put("OnboardingVersion", d.onboardingVersion)

    fun serializeDevice(device: DeviceSettings): String = deviceToJson(device).toString()

    fun secretsToJson(s: LocalSecrets): JSONObject = JSONObject()
        .put("TranscriptionApiKey", s.transcriptionApiKey)
        .put("LlmApiKey", s.llmApiKey).put("GoogleClientSecret", s.googleClientSecret)
        .put("GoogleRefreshToken", s.googleRefreshToken).put("GoogleAccessToken", s.googleAccessToken)
        .put("GoogleTokenExpiresAt", s.googleTokenExpiresAt).put("SyncPassphrase", s.syncPassphrase)

    fun serializeSecrets(secrets: LocalSecrets): String = secretsToJson(secrets).toString()

    fun serializeBackup(state: AegisState, device: DeviceSettings): String =
        JSONObject().put("State", stateToJson(state)).put("Device", deviceToJson(device)).toString()

    // ------------------------------------------------------------------ parse

    fun taskFromJson(o: JSONObject): TaskItem {
        val t = TaskItem()
        t.id = o.str("Id", t.id)
        t.createdAt = o.lng("CreatedAt")
        t.updatedAt = o.lng("UpdatedAt")
        t.deleted = o.bool("Deleted")
        t.title = o.str("Title")
        t.notes = o.str("Notes")
        t.status = o.str("Status", "open")
        t.projectId = o.str("ProjectId")
        t.goalId = o.str("GoalId")
        t.importance = o.intg("Importance", 3)
        t.estimateMinutes = o.intg("EstimateMinutes")
        t.actualMinutes = o.intg("ActualMinutes")
        t.confirmedProgressMinutes = o.intg("ConfirmedProgressMinutes")
        t.remainingMinutes = o.intg("RemainingMinutes")
        t.dueAt = o.lng("DueAt")
        t.earliestStartAt = o.lng("EarliestStartAt")
        t.lockedStartAt = o.lng("LockedStartAt")
        t.dependsOn = mutableListOf()
        o.arr("DependsOn")?.let { arr -> for (i in 0 until arr.length()) if (!arr.isNull(i)) t.dependsOn.add(arr.optString(i)) }
        t.minSessionMinutes = o.intg("MinSessionMinutes")
        t.maxSessionMinutes = o.intg("MaxSessionMinutes")
        t.prepBufferMinutes = o.intg("PrepBufferMinutes")
        t.fixed = o.bool("Fixed")
        t.reminderSentAt = o.lng("ReminderSentAt")
        t.recurrence = o.str("Recurrence")
        t.seriesId = o.str("SeriesId")
        t.occurrenceKey = o.str("OccurrenceKey")
        t.energy = o.str("Energy", "any")
        t.tags = mutableListOf()
        o.arr("Tags")?.let { array ->
            for (i in 0 until array.length()) {
                if (!array.isNull(i)) t.tags.add(array.opt(i)?.toString() ?: "")
            }
        }
        t.source = o.str("Source", "manual")
        t.completedAt = o.lng("CompletedAt")
        t.rescheduleCount = o.intg("RescheduleCount")
        t.lastWorkedAt = o.lng("LastWorkedAt")
        return t
    }

    fun projectFromJson(o: JSONObject): ProjectItem {
        val p = ProjectItem()
        p.id = o.str("Id", p.id)
        p.createdAt = o.lng("CreatedAt")
        p.updatedAt = o.lng("UpdatedAt")
        p.deleted = o.bool("Deleted")
        p.title = o.str("Title")
        p.description = o.str("Description")
        p.goalId = o.str("GoalId")
        p.lifeArea = o.str("LifeArea")
        p.contextId = o.str("ContextId")
        p.importance = o.intg("Importance", 3)
        p.startDate = o.lng("StartDate")
        p.deadline = o.lng("Deadline")
        p.status = o.str("Status", "active")
        p.pausedUntil = o.lng("PausedUntil")
        p.budgetMinutesPerWeek = o.intg("BudgetMinutesPerWeek")
        p.minWeeklyMinutes = o.intg("MinWeeklyMinutes")
        p.preferredWeeklyMinutes = o.intg("PreferredWeeklyMinutes")
        p.maxWeeklyMinutes = o.intg("MaxWeeklyMinutes")
        p.neglectToleranceDays = o.intg("NeglectToleranceDays")
        p.temporaryUrgency = o.bool("TemporaryUrgency")
        return p
    }

    fun goalFromJson(o: JSONObject): GoalItem {
        val g = GoalItem()
        g.id = o.str("Id", g.id)
        g.createdAt = o.lng("CreatedAt")
        g.updatedAt = o.lng("UpdatedAt")
        g.deleted = o.bool("Deleted")
        g.title = o.str("Title")
        g.description = o.str("Description")
        g.importance = o.intg("Importance", 3)
        g.horizon = o.str("Horizon")
        g.targetDate = o.lng("TargetDate")
        g.status = o.str("Status", "active")
        return g
    }

    fun eventFromJson(o: JSONObject): CalendarEvent {
        val e = CalendarEvent()
        e.id = o.str("Id", e.id)
        e.createdAt = o.lng("CreatedAt")
        e.updatedAt = o.lng("UpdatedAt")
        e.deleted = o.bool("Deleted")
        e.title = o.str("Title")
        e.notes = o.str("Notes")
        e.startAt = o.lng("StartAt")
        e.endAt = o.lng("EndAt")
        e.allDay = o.bool("AllDay")
        e.busy = o.bool("Busy", true)
        e.source = o.str("Source", "manual")
        e.calendarId = o.str("CalendarId")
        e.externalId = o.str("ExternalId")
        return e
    }

    fun memoryFromJson(o: JSONObject): MemoryItem {
        val m = MemoryItem()
        m.id = o.str("Id", m.id)
        m.createdAt = o.lng("CreatedAt")
        m.updatedAt = o.lng("UpdatedAt")
        m.deleted = o.bool("Deleted")
        m.title = o.str("Title")
        m.content = o.str("Content")
        m.category = o.str("Category", "fact")
        m.importance = o.intg("Importance", 3)
        m.pinned = o.bool("Pinned")
        m.source = o.str("Source", "user")
        return m
    }

    fun activityFromJson(o: JSONObject): ActivityRecord {
        val a = ActivityRecord()
        a.id = o.str("Id", a.id)
        a.createdAt = o.lng("CreatedAt")
        a.updatedAt = o.lng("UpdatedAt")
        a.deleted = o.bool("Deleted")
        a.deviceId = o.str("DeviceId")
        a.deviceName = o.str("DeviceName")
        a.appName = o.str("AppName")
        a.category = o.str("Category", "neutral")
        a.startedAt = o.lng("StartedAt")
        a.minutes = o.intg("Minutes")
        return a
    }

    fun workLogFromJson(o: JSONObject): WorkLog {
        val w = WorkLog()
        w.id = o.str("Id", w.id)
        w.createdAt = o.lng("CreatedAt")
        w.updatedAt = o.lng("UpdatedAt")
        w.deleted = o.bool("Deleted")
        w.entityType = o.str("EntityType", "general")
        w.entityId = o.str("EntityId")
        w.title = o.str("Title")
        w.minutes = o.intg("Minutes")
        w.note = o.str("Note")
        w.at = o.lng("At")
        w.source = o.str("Source", "manual")
        return w
    }

    fun perspectiveFromJson(o: JSONObject): Perspective {
        val p = Perspective()
        p.role = o.str("Role")
        p.view = o.str("View")
        p.risk = o.str("Risk")
        p.recommendation = o.str("Recommendation")
        p.confidence = o.intg("Confidence", 3)
        return p
    }

    fun decisionFromJson(o: JSONObject): DecisionRecord {
        val d = DecisionRecord()
        d.id = o.str("Id", d.id)
        d.createdAt = o.lng("CreatedAt")
        d.updatedAt = o.lng("UpdatedAt")
        d.deleted = o.bool("Deleted")
        d.question = o.str("Question")
        d.context = o.str("Context")
        d.verdict = o.str("Verdict")
        d.confidence = o.intg("Confidence")
        d.perspectives = mutableListOf()
        o.arr("Perspectives")?.let { array ->
            for (i in 0 until array.length()) {
                val item = array.optJSONObject(i)
                if (item != null) d.perspectives.add(perspectiveFromJson(item))
            }
        }
        d.mode = o.str("Mode", "local")
        return d
    }

    fun settingsFromJson(o: JSONObject): SharedSettings {
        val s = SharedSettings()
        s.userName = o.str("UserName")
        s.dailyCapacityMinutes = o.intg("DailyCapacityMinutes", s.dailyCapacityMinutes)
        s.weekendCapacityMinutes = o.intg("WeekendCapacityMinutes", s.weekendCapacityMinutes)
        s.workdayStartMinute = o.intg("WorkdayStartMinute", s.workdayStartMinute)
        s.workdayEndMinute = o.intg("WorkdayEndMinute", s.workdayEndMinute)
        o.arr("WorkingDays")?.let { array ->
            if (array.length() > 0) {
                s.workingDays = mutableListOf()
                for (i in 0 until array.length()) s.workingDays.add(array.optInt(i))
            }
        }
        s.bufferMinutes = o.intg("BufferMinutes", s.bufferMinutes)
        s.defaultTaskMinutes = o.intg("DefaultTaskMinutes", s.defaultTaskMinutes)
        s.reminderLeadMinutes = o.intg("ReminderLeadMinutes", s.reminderLeadMinutes)
        s.overcommitThreshold = o.dbl("OvercommitThreshold", s.overcommitThreshold)
        s.neglectDays = o.intg("NeglectDays", s.neglectDays)
        s.concentrationThreshold = o.dbl("ConcentrationThreshold", s.concentrationThreshold)
        s.distractionRatioThreshold = o.dbl("DistractionRatioThreshold", s.distractionRatioThreshold)
        s.distractionAlertMinutes = o.intg("DistractionAlertMinutes", s.distractionAlertMinutes)
        s.morningBriefingEnabled = o.bool("MorningBriefingEnabled", s.morningBriefingEnabled)
        s.morningBriefingMinute = o.intg("MorningBriefingMinute", s.morningBriefingMinute)
        s.eveningBriefingEnabled = o.bool("EveningBriefingEnabled", s.eveningBriefingEnabled)
        s.eveningBriefingMinute = o.intg("EveningBriefingMinute", s.eveningBriefingMinute)
        s.weeklyBriefingEnabled = o.bool("WeeklyBriefingEnabled", s.weeklyBriefingEnabled)
        s.weeklyBriefingDay = o.intg("WeeklyBriefingDay", s.weeklyBriefingDay)
        s.weeklyBriefingMinute = o.intg("WeeklyBriefingMinute", s.weeklyBriefingMinute)
        s.proactiveReminders = o.bool("ProactiveReminders", s.proactiveReminders)
        s.rescheduleAlertCount = o.intg("RescheduleAlertCount", s.rescheduleAlertCount)
        s.manualCapacityOverride = o.bool("ManualCapacityOverride", s.manualCapacityOverride)
        s.activityRetentionDays = o.intg("ActivityRetentionDays", s.activityRetentionDays).coerceAtLeast(7)
        s.calendarPastDays = o.intg("CalendarPastDays", s.calendarPastDays).coerceAtLeast(1)
        s.calendarFutureDays = o.intg("CalendarFutureDays", s.calendarFutureDays).coerceAtLeast(1)
        o.arr("ActivityRules")?.let { array ->
            s.activityRules = mutableListOf()
            for (i in 0 until array.length()) {
                val item = array.optJSONObject(i) ?: continue
                s.activityRules.add(ActivityRule(item.str("Pattern"), ActivityClassifier.normalizeCategory(item.str("Category", "neutral"))))
            }
        }
        s.updatedAt = o.lng("UpdatedAt")
        return s
    }

    fun stateFromJson(json: String): AegisState {
        val root = JSONObject(json)
        val state = AegisState()
        state.version = 1
        state.tasks = parseList(root, "Tasks") { taskFromJson(it) }
        state.projects = parseList(root, "Projects") { projectFromJson(it) }
        state.goals = parseList(root, "Goals") { goalFromJson(it) }
        state.events = parseList(root, "Events") { eventFromJson(it) }
        state.memories = parseList(root, "Memories") { memoryFromJson(it) }
        state.activities = parseList(root, "Activities") { activityFromJson(it) }
        state.workLogs = parseList(root, "WorkLogs") { workLogFromJson(it) }
        state.decisions = parseList(root, "Decisions") { decisionFromJson(it) }
        state.recurringSeries = parseList(root, "RecurringSeries") { o ->
            RecurringSeries().also { s ->
                s.id = o.str("Id", s.id); s.createdAt = o.lng("CreatedAt"); s.updatedAt = o.lng("UpdatedAt"); s.deleted = o.bool("Deleted")
                s.title = o.str("Title"); s.notes = o.str("Notes"); s.projectId = o.str("ProjectId"); s.goalId = o.str("GoalId")
                s.importance = o.intg("Importance", 3); s.estimateMinutes = o.intg("EstimateMinutes", 30)
                s.recurrence = o.str("Recurrence", "daily"); s.interval = o.intg("Interval", 1).coerceAtLeast(1)
                s.dueMinuteOfDay = o.intg("DueMinuteOfDay", 18 * 60); s.startDate = o.str("StartDate"); s.endDate = o.str("EndDate")
                s.paused = o.bool("Paused"); s.pausedUntil = o.lng("PausedUntil")
                s.exceptions = mutableListOf()
                o.arr("Exceptions")?.let { a -> for (i in 0 until a.length()) if (!a.isNull(i)) s.exceptions.add(a.optString(i)) }
                s.missedPolicy = o.str("MissedPolicy", "skip"); s.energy = o.str("Energy", "any"); s.fixed = o.bool("Fixed")
                s.tags = mutableListOf()
                o.arr("Tags")?.let { a -> for (i in 0 until a.length()) if (!a.isNull(i)) s.tags.add(a.optString(i)) }
            }
        }
        state.contexts = parseList(root, "Contexts") { o ->
            CommitmentContext().also { c ->
                c.id = o.str("Id", c.id); c.createdAt = o.lng("CreatedAt"); c.updatedAt = o.lng("UpdatedAt"); c.deleted = o.bool("Deleted")
                c.title = o.str("Title"); c.kind = o.str("Kind", "period"); c.startDate = o.str("StartDate")
                c.endDate = o.str("EndDate"); c.status = o.str("Status", "active"); c.priorityMode = o.str("PriorityMode", "balanced")
            }
        }
        state.recommendationOutcomes = parseList(root, "RecommendationOutcomes") { o ->
            RecommendationOutcome().also { r ->
                r.id = o.str("Id", r.id); r.createdAt = o.lng("CreatedAt"); r.updatedAt = o.lng("UpdatedAt"); r.deleted = o.bool("Deleted")
                r.insightId = o.str("InsightId"); r.action = o.str("Action"); r.outcome = o.str("Outcome", "ignored"); r.note = o.str("Note")
            }
        }
        state.syncConflicts = parseList(root, "SyncConflicts") { o ->
            SyncConflict().also { c ->
                c.id = o.str("Id", c.id); c.createdAt = o.lng("CreatedAt"); c.updatedAt = o.lng("UpdatedAt"); c.deleted = o.bool("Deleted")
                c.entityType = o.str("EntityType"); c.entityId = o.str("EntityId"); c.title = o.str("Title")
                c.summary = o.str("Summary"); c.resolved = o.bool("Resolved")
            }
        }
        root.sub("Settings")?.let { state.settings = settingsFromJson(it) }
        state.normalize()
        return state
    }

    private fun <T> parseList(root: JSONObject, name: String, parse: (JSONObject) -> T): MutableList<T> {
        val result = mutableListOf<T>()
        val array = root.arr(name) ?: return result
        for (i in 0 until array.length()) {
            val item = array.optJSONObject(i) ?: continue
            result.add(parse(item))
        }
        return result
    }

    fun deviceFromJson(json: String): DeviceSettings = deviceFromJson(JSONObject(json))

    fun deviceFromJson(o: JSONObject): DeviceSettings {
        val d = DeviceSettings()
        d.deviceId = o.str("DeviceId", d.deviceId)
        d.deviceName = o.str("DeviceName", d.deviceName)
        d.voiceName = o.str("VoiceName")
        d.speakingRate = o.intg("SpeakingRate")
        d.speechMuted = o.bool("SpeechMuted", false)
        d.volume = o.intg("Volume", 85)
        d.communicationStyle = o.str("CommunicationStyle", "Direct")
        d.quietStartMinute = o.intg("QuietStartMinute", 22 * 60)
        d.quietEndMinute = o.intg("QuietEndMinute", 7 * 60)
        d.speakReminders = o.bool("SpeakReminders", true)
        d.activityEnabled = o.bool("ActivityEnabled")
        d.activitySampleSeconds = o.intg("ActivitySampleSeconds", 60)
        d.transcriptionEnabled = o.bool("TranscriptionEnabled", false)
        d.transcriptionUrl = o.str("TranscriptionUrl", "")
        d.transcriptionModel = o.str("TranscriptionModel", "")
        d.transcriptionLanguage = o.str("TranscriptionLanguage", "")
        d.transcriptionVocabulary = o.str("TranscriptionVocabulary", "")
        d.transcriptionReuseGroqKey = o.bool("TranscriptionReuseGroqKey", false)
        d.transcriptionDailyBudget = o.intg("TranscriptionDailyBudget", 20)
        d.transcriptionRequestsToday = o.intg("TranscriptionRequestsToday", 0)
        d.transcriptionBudgetDate = o.str("TranscriptionBudgetDate", "")
        d.recordingSeconds = o.intg("RecordingSeconds", 18)
        d.followUpSeconds = o.intg("FollowUpSeconds", 0)
        d.llmShareVoiceTranscript = o.bool("LlmShareVoiceTranscript", false)
        d.llmShareHistory = o.bool("LlmShareHistory", false)
        d.llmShareProjects = o.bool("LlmShareProjects", false)
        d.llmNativeTools = o.bool("LlmNativeTools", false)
        d.llmStreaming = o.bool("LlmStreaming", false)
        d.nativeConfidencePercent = o.intg("NativeConfidencePercent", 65)
        d.llmEnabled = o.bool("LlmEnabled")
        d.llmBaseUrl = o.str("LlmBaseUrl")
        d.llmModel = o.str("LlmModel")
        d.llmMinimalContext = o.bool("LlmMinimalContext", true)
        d.llmShareTasks = o.bool("LlmShareTasks", false)
        d.llmShareCalendar = o.bool("LlmShareCalendar", false)
        d.llmShareMemories = o.bool("LlmShareMemories", false)
        d.llmShareBehavior = o.bool("LlmShareBehavior", false)
        d.llmDailyBudget = o.intg("LlmDailyBudget", 20)
        d.llmRequestsToday = o.intg("LlmRequestsToday", 0)
        d.llmBudgetDate = o.str("LlmBudgetDate", "")
        d.councilUseLlm = o.bool("CouncilUseLlm")
        d.googleClientId = o.str("GoogleClientId")
        d.googleCalendarId = o.str("GoogleCalendarId", "primary")
        d.googleConnected = o.bool("GoogleConnected")
        d.autoGoogleSyncEnabled = o.bool("AutoGoogleSyncEnabled")
        d.googleSyncIntervalMinutes = o.intg("GoogleSyncIntervalMinutes", 30)
        d.lastGoogleSyncError = o.str("LastGoogleSyncError")
        d.syncPort = o.intg("SyncPort", 8765)
        d.syncServerEnabled = o.bool("SyncServerEnabled")
        d.autoSyncEnabled = o.bool("AutoSyncEnabled")
        d.syncIntervalMinutes = o.intg("SyncIntervalMinutes", 5)
        d.syncPeerUrl = o.str("SyncPeerUrl")
        d.lastSyncError = o.str("LastSyncError")
        d.lastBackupAt = o.lng("LastBackupAt")
        d.lastMorningBriefingDate = o.str("LastMorningBriefingDate")
        d.lastEveningBriefingDate = o.str("LastEveningBriefingDate")
        d.lastWeeklyBriefingDate = o.str("LastWeeklyBriefingDate")
        d.lastActivitySampleAt = o.lng("LastActivitySampleAt")
        d.lastSyncAt = o.lng("LastSyncAt")
        d.lastGoogleSyncAt = o.lng("LastGoogleSyncAt")
        d.useCloudTts = o.bool("UseCloudTts")
        d.ttsBaseUrl = o.str("TtsBaseUrl", d.ttsBaseUrl)
        d.ttsModel = o.str("TtsModel", d.ttsModel)
        d.ttsVoice = o.str("TtsVoice", d.ttsVoice)
        d.llmFallbackEnabled = o.bool("LlmFallbackEnabled", true)
        d.llmFallbackBaseUrl = o.str("LlmFallbackBaseUrl", d.llmFallbackBaseUrl)
        d.llmFallbackModel = o.str("LlmFallbackModel", d.llmFallbackModel)
        d.focusState = o.str("FocusState", "idle")
        d.focusTaskId = o.str("FocusTaskId", "")
        d.focusTaskTitle = o.str("FocusTaskTitle", "")
        d.focusPlannedMinutes = o.intg("FocusPlannedMinutes", 25)
        d.focusStartedAt = o.lng("FocusStartedAt")
        d.focusElapsedMs = o.lng("FocusElapsedMs")
        d.focusSegmentStartedAt = o.lng("FocusSegmentStartedAt")
        d.breakStartedAt = o.lng("BreakStartedAt")
        d.breakUntil = o.lng("BreakUntil")
        d.focusOverrunAlertMinutes = o.intg("FocusOverrunAlertMinutes")
        d.weeklyFocusGoalMinutes = o.intg("WeeklyFocusGoalMinutes", 600)
        d.distractionInterventionsEnabled = o.bool("DistractionInterventionsEnabled", true)
        d.distractionStage1Minutes = o.intg("DistractionStage1Minutes", 3)
        d.distractionStage2Minutes = o.intg("DistractionStage2Minutes", 8)
        d.distractionStage3Minutes = o.intg("DistractionStage3Minutes", 15)
        d.distractionStage4Minutes = o.intg("DistractionStage4Minutes", 25)
        d.distractionRestrictionEnabled = o.bool("DistractionRestrictionEnabled")
        d.allowEducationalContent = o.bool("AllowEducationalContent", true)
        d.allowEssentialCommunication = o.bool("AllowEssentialCommunication", true)
        d.recreationUntil = o.lng("RecreationUntil")
        d.lastDistractionAlertAt = o.lng("LastDistractionAlertAt")
        d.distractionStage = o.intg("DistractionStage")
        d.lastDistractionApp = o.str("LastDistractionApp", "")
        d.onboardingCompleted = o.bool("OnboardingCompleted")
        d.onboardingVersion = o.intg("OnboardingVersion")
        d.normalize()
        return d
    }

    fun secretsFromJson(json: String): LocalSecrets {
        val o = JSONObject(json)
        val s = LocalSecrets()
        s.transcriptionApiKey = o.str("TranscriptionApiKey")
        s.llmApiKey = o.str("LlmApiKey")
        s.googleClientSecret = o.str("GoogleClientSecret")
        s.googleRefreshToken = o.str("GoogleRefreshToken")
        s.googleAccessToken = o.str("GoogleAccessToken")
        s.googleTokenExpiresAt = o.lng("GoogleTokenExpiresAt")
        s.syncPassphrase = o.str("SyncPassphrase")
        return s
    }

    /** Parses a decrypted backup payload. Returns null when the JSON is not a valid payload. */
    fun parseBackupPayload(plain: String): BackupPayload? {
        val root = try { JSONObject(plain) } catch (exception: Exception) { return null }
        val stateObject = root.sub("State") ?: return null
        val payload = BackupPayload()
        payload.state = stateFromJson(stateObject.toString())
        payload.device = root.sub("Device")?.let { deviceFromJson(it) }
        return payload
    }
}

class BackupPayload {
    var state: AegisState? = null
    var device: DeviceSettings? = null
}
