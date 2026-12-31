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
        .put("DueAt", t.dueAt).put("ReminderSentAt", t.reminderSentAt).put("Recurrence", t.recurrence)
        .put("Energy", t.energy).put("Tags", JSONArray(t.tags)).put("Source", t.source)
        .put("CompletedAt", t.completedAt).put("RescheduleCount", t.rescheduleCount).put("LastWorkedAt", t.lastWorkedAt)

    fun projectToJson(p: ProjectItem): JSONObject = JSONObject()
        .put("Id", p.id).put("CreatedAt", p.createdAt).put("UpdatedAt", p.updatedAt).put("Deleted", p.deleted)
        .put("Title", p.title).put("Description", p.description).put("GoalId", p.goalId)
        .put("Importance", p.importance).put("Deadline", p.deadline).put("Status", p.status)
        .put("BudgetMinutesPerWeek", p.budgetMinutesPerWeek)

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
        .put("Settings", settingsToJson(state.settings))

    fun serializeState(state: AegisState): String = stateToJson(state).toString()

    fun deviceToJson(d: DeviceSettings): JSONObject = JSONObject()
        .put("DeviceId", d.deviceId).put("DeviceName", d.deviceName).put("VoiceName", d.voiceName)
        .put("SpeakingRate", d.speakingRate).put("Volume", d.volume)
        .put("CommunicationStyle", d.communicationStyle).put("QuietStartMinute", d.quietStartMinute)
        .put("QuietEndMinute", d.quietEndMinute).put("SpeakReminders", d.speakReminders)
        .put("ActivityEnabled", d.activityEnabled).put("ActivitySampleSeconds", d.activitySampleSeconds)
        .put("LlmEnabled", d.llmEnabled).put("LlmBaseUrl", d.llmBaseUrl).put("LlmModel", d.llmModel)
        .put("CouncilUseLlm", d.councilUseLlm).put("GoogleClientId", d.googleClientId)
        .put("GoogleCalendarId", d.googleCalendarId).put("GoogleConnected", d.googleConnected)
        .put("SyncPort", d.syncPort).put("SyncServerEnabled", d.syncServerEnabled)
        .put("SyncPeerUrl", d.syncPeerUrl)
        .put("LastMorningBriefingDate", d.lastMorningBriefingDate)
        .put("LastEveningBriefingDate", d.lastEveningBriefingDate)
        .put("LastWeeklyBriefingDate", d.lastWeeklyBriefingDate)
        .put("LastActivitySampleAt", d.lastActivitySampleAt).put("LastSyncAt", d.lastSyncAt)
        .put("LastGoogleSyncAt", d.lastGoogleSyncAt)

    fun serializeDevice(device: DeviceSettings): String = deviceToJson(device).toString()

    fun secretsToJson(s: LocalSecrets): JSONObject = JSONObject()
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
        t.dueAt = o.lng("DueAt")
        t.reminderSentAt = o.lng("ReminderSentAt")
        t.recurrence = o.str("Recurrence")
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
        p.importance = o.intg("Importance", 3)
        p.deadline = o.lng("Deadline")
        p.status = o.str("Status", "active")
        p.budgetMinutesPerWeek = o.intg("BudgetMinutesPerWeek")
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
        d.volume = o.intg("Volume", 85)
        d.communicationStyle = o.str("CommunicationStyle", "Direct")
        d.quietStartMinute = o.intg("QuietStartMinute", 22 * 60)
        d.quietEndMinute = o.intg("QuietEndMinute", 7 * 60)
        d.speakReminders = o.bool("SpeakReminders", true)
        d.activityEnabled = o.bool("ActivityEnabled")
        d.activitySampleSeconds = o.intg("ActivitySampleSeconds", 60)
        d.llmEnabled = o.bool("LlmEnabled")
        d.llmBaseUrl = o.str("LlmBaseUrl", "http://localhost:11434/v1")
        d.llmModel = o.str("LlmModel", "llama3.1")
        d.councilUseLlm = o.bool("CouncilUseLlm")
        d.googleClientId = o.str("GoogleClientId")
        d.googleCalendarId = o.str("GoogleCalendarId", "primary")
        d.googleConnected = o.bool("GoogleConnected")
        d.syncPort = o.intg("SyncPort", 8765)
        d.syncServerEnabled = o.bool("SyncServerEnabled")
        d.syncPeerUrl = o.str("SyncPeerUrl")
        d.lastMorningBriefingDate = o.str("LastMorningBriefingDate")
        d.lastEveningBriefingDate = o.str("LastEveningBriefingDate")
        d.lastWeeklyBriefingDate = o.str("LastWeeklyBriefingDate")
        d.lastActivitySampleAt = o.lng("LastActivitySampleAt")
        d.lastSyncAt = o.lng("LastSyncAt")
        d.lastGoogleSyncAt = o.lng("LastGoogleSyncAt")
        d.normalize()
        return d
    }

    fun secretsFromJson(json: String): LocalSecrets {
        val o = JSONObject(json)
        val s = LocalSecrets()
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
