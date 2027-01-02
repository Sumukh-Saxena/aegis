package com.aegis.voice

import java.util.Locale

class ConversationSession {
    private var taskId = ""
    private var moveTitle: String? = null
    private var dayIntent: String? = null
    private var lastPeriod = ""
    private var lastDay = 0L

    fun parse(input: String, now: Long): ParsedCommand {
        val text = input.replace('’', '\'').trim().replace(Regex("\\s+"), " ")
            .trimEnd('.', '!', '?', ',', ' ')
            .replace(Regex("^(?:(?:hey|hi|hello|okay|ok|um|uh|well|aegis|please|good morning|good afternoon|good evening)[\\s,]+(?=.)|(?:can|could|would) you\\s+)+", RegexOption.IGNORE_CASE), "")
            .replace(Regex("[,\\s]+please$", RegexOption.IGNORE_CASE), "")
            .replace(Regex("^(?:(?:actually|sorry)[,\\s]+(?:forget that[.!?,\\s]+)?|(?:no|wait)[,\\s]+(?=move|reschedule))", RegexOption.IGNORE_CASE), "")
        val key = text.lowercase(Locale.ROOT).replace(Regex("\\bwhat'?s\\b"), "what is")
            .replace(Regex("\\bi'?m\\b"), "i am").replace(Regex("\\bhow're\\b"), "how are")
            .replace(Regex("\\bwhat've\\b"), "what have").replace(Regex("[,;]+"), " ")
            .replace(Regex("\\s+"), " ").trim()

        val words = key.split(' ').toSet()
        val asking = words.hasAny("what", "how", "when", "any", "show", "tell", "give", "read") ||
            Regex("^(?:am i|will i|do i|have i|is there)\\b").containsMatchIn(key)
        if (key.matches(Regex("hi|hey|hello|hello there|hi there|good (?:morning|afternoon|evening)|hey aegis|hi aegis|hello aegis")))
            return reply("greeting", key)
        if (key.matches(Regex("how are you(?: doing)?|how is it going|how'?s it going|what is up")))
            return reply("check-in")
        if (key.matches(Regex("(?:(?:i am|i feel|feeling) (?:really |very |a bit |pretty |so )?)?(?:tired|exhausted|worn out|low on energy)(?: today)?")))
            return reply("tired")
        if (asking && (words.hasAny("neglect", "neglecting", "neglected", "slipping", "overdue") ||
                key.contains("falling behind") || key.contains("putting off"))) return reply("neglect")
        if (words.hasAny("left", "remaining", "outstanding") && words.hasAny("work", "tasks", "workload") &&
            (asking || words.size <= 3)) return reply("workload")
        if ((asking || words.size <= 2) && words.hasAny("productive", "productivity"))
            return reply("productivity", if ("today" in words) "today" else "")

        if (key.matches(Regex("(?:add|create)(?: (?:a )?task)?")))
            return reply("clarify", "What should the task be called?")
        if (key == "remind me" || key == "remind me to")
            return reply("clarify", "What would you like me to remind you about?")
        if (key == "never mind" || key == "forget it") return reply("clarify", "All right.")
        var commandText = text.replace(Regex("\\s*,?\\s+but\\s+(?:(?:i\\s+)?(?:still\\s+)?haven['’]?t|i did not|i didn['’]?t)\\s+finish(?:ed)?\\s*[.!?]*$", RegexOption.IGNORE_CASE), "")
        val progress = Regex("^((?:i\\s+)?(?:worked on|spent)\\s+.+?\\s+(?:for\\s+)?)(two|three|four|five|six|seven|eight|nine|ten)(\\s+(?:hours?|minutes?))$", RegexOption.IGNORE_CASE).matchEntire(commandText)
        if (progress != null) {
            val words = listOf("two", "three", "four", "five", "six", "seven", "eight", "nine", "ten")
            commandText = progress.groupValues[1] + (words.indexOf(progress.groupValues[2].lowercase(Locale.ROOT)) + 2) + progress.groupValues[3]
        }
        val direct = CommandProcessor.parse(commandText, now)
        if (direct.intent == CommandIntent.RESCHEDULE_TASK) return direct
        val move = Regex("^(?:(?:can|could|should) (?:we|i)\\s+|let'?s\\s+)?(?:move|reschedule|push back|postpone)(?:\\s+(?<body>.+))?$",
            RegexOption.IGNORE_CASE).matchEntire(text)
        if (move != null) {
            val body = move.groups[1]?.value.orEmpty().trim()
            val destination = Regex("^(.+?)\\s+(?:to|until|for)\\s+(.+)$", RegexOption.IGNORE_CASE).matchEntire(body)
            var title = destination?.groups?.get(1)?.value ?: body
            if (title.matches(Regex("some (?:things|tasks|work)|a few (?:things|tasks)|something|things|tasks", RegexOption.IGNORE_CASE))) title = ""
            if (destination != null && title.isNotEmpty()) return move(title, destination.groupValues[2], now)
            return reply("move", title)
        }

        val dateText = key.replace(Regex("^(?:and |what about |how about |on )+"), "")
        val dateOnly = DateParser.tryParseDateTime(dateText, now, 0)?.hasExplicitTime == false
        val pending = moveTitle
        if (pending != null) {
            if (pending.isNotEmpty() && DateParser.tryParseDateTime(dateText, now, 18 * 60) != null)
                return move(pending, dateText, now)
            if (pending.isEmpty() && (direct.intent == CommandIntent.UNKNOWN || direct.intent == CommandIntent.COMPLETE_TASK) && !asking) {
                val details = Regex("^(.+?)\\s+(?:to|until|for)\\s+(.+)$", RegexOption.IGNORE_CASE).matchEntire(text)
                if (details != null) return move(details.groupValues[1], details.groupValues[2], now)
                if (!dateOnly && text.matches(Regex("[\\p{L}\\p{N}][\\p{L}\\p{N} '&_-]{0,79}")))
                    return reply("move-target", text)
            }
        }

        val date = Regex("\\b(today|tomorrow|(?:(?:this|next) )?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)|\\d{4}-\\d{2}-\\d{2})\\b").find(key)?.value.orEmpty()
        val period = Regex("\\b(morning|afternoon|evening|tonight)\\b").find(key)?.value.orEmpty()
        val calendarQuestion = words.hasAny("schedule", "agenda", "calendar", "deadlines", "commitments") ||
            key.startsWith("what do i have") || key.startsWith("what have i got") || key.startsWith("what is on")
        if (calendarQuestion || dayIntent in setOf("agenda", "schedule-range")) {
            parseRange(key, now)?.let { return it }
        }
        val followUp = dayIntent != null && (dateOnly || (period.isNotEmpty() && Regex("^(?:and |what about |how about )").containsMatchIn(key)))
        val followUpPeriod = period.ifEmpty { if (followUp) lastPeriod else "" }
        val selectedDate = date.ifEmpty { if (dateOnly) dateText else "" }
        if ((words.hasAny("free", "available", "availability", "openings") &&
                (Regex("^(?:am i|will i be|when (?:am i|will i be)|do i have|have i got|is there|any|how much|free|availability)\\b").containsMatchIn(key)
                    || (period.isNotEmpty() && words.hasAny("i", "my")))) || (followUp && dayIntent == "free"))
            return day("free", selectedDate, followUpPeriod, now, if (followUp) lastDay else now)
        if (direct.intent != CommandIntent.UNKNOWN) return direct
        val schedule = words.hasAny("schedule", "agenda", "calendar") || key.contains("my day") || key.startsWith("what do i have") ||
            key.startsWith("what have i got") || key.startsWith("what is on") || key.startsWith("what is happening")
        if (schedule && (asking || date.isNotEmpty() || period.isNotEmpty())) return day("agenda", date, period, now, now)
        if (followUp) return day("agenda", selectedDate, followUpPeriod, now, lastDay)
        if (key.matches(Regex("what is (?:up |coming )?next(?: for me)?|next up|what (?:should|can) i (?:work on|do|start)(?: now| next)?")))
            return ParsedCommand().apply { intent = CommandIntent.FOCUS }
        if (direct.hint.isNotEmpty() && direct.hint != CommandProcessor.unknownHint) return reply("clarify", direct.hint)
        return direct
    }

    private fun Set<String>.hasAny(vararg options: String) = options.any { it in this }

    private fun reply(kind: String, value: String = "") = ParsedCommand().apply {
        intent = CommandIntent.CONVERSATION
        range = kind
        text = value
    }

    private fun parseRange(text: String, now: Long): ParsedCommand? {
        val explicit = Regex("""\b(\d{4}-\d{2}-\d{2})\s+(?:to|through|until|and)\s+(\d{4}-\d{2}-\d{2})\b""").find(text)
        val relative = Regex("""\b(?:(this|next) (week|month)|(?:next|upcoming) (?:(\d{1,2}) )?months)\b""").find(text)
        val dates = if (explicit != null) {
            val start = runCatching { java.time.LocalDate.parse(explicit.groupValues[1]) }.getOrNull() ?: return null
            val end = runCatching { java.time.LocalDate.parse(explicit.groupValues[2]) }.getOrNull() ?: return null
            if (end < start || start.year < 1900 || end.year > 9998) return null
            start to end
        } else if (relative != null) {
            val day = TimeUtil.millsToLocal(now).toLocalDate()
            val next = relative.groupValues[1] == "next"
            when (relative.groupValues[2]) {
                "week" -> {
                    val start = day.minusDays(day.dayOfWeek.value - 1L).plusWeeks(if (next) 1L else 0L)
                    start to start.plusDays(6)
                }
                "month" -> {
                    val start = day.withDayOfMonth(1).plusMonths(if (next) 1L else 0L)
                    start to start.plusMonths(1).minusDays(1)
                }
                else -> {
                    val months = relative.groupValues[3].toLongOrNull() ?: 3L
                    if (months < 1) return null
                    day to day.plusMonths(months).minusDays(1)
                }
            }
        } else return null
        return reply("schedule-range").apply {
            startAt = TimeUtil.dayStart(dates.first)
            endAt = TimeUtil.dayStart(dates.second)
        }
    }

    private fun day(kind: String, date: String, period: String, now: Long, fallback: Long) = reply(kind, period).apply {
        dueAt = DateParser.tryParseDateTime(date, now, 0)?.millis ?: fallback
    }

    private fun move(task: String, date: String, now: Long): ParsedCommand {
        val due = DateParser.tryParseDateTime(date, now, 18 * 60) ?: return reply("move", task)
        return ParsedCommand().apply {
            intent = CommandIntent.RESCHEDULE_TASK
            title = task
            dueAt = due.millis
        }
    }

    fun execute(state: AegisState, cmd: ParsedCommand, now: Long, source: String, device: DeviceSettings? = null): CommandOutcome {
        if (cmd.intent == CommandIntent.CONVERSATION && cmd.range == "schedule-range") {
            dayIntent = cmd.range
            lastDay = cmd.startAt
            lastPeriod = ""
            taskId = ""
            moveTitle = null
            return CommandProcessor.success(DialogueTools.scheduleRows(state, device,
                TimeUtil.millsToLocal(cmd.startAt).toLocalDate(), TimeUtil.millsToLocal(cmd.endAt).toLocalDate()))
        }
        val previousTask = taskId
        taskId = ""
        moveTitle = null
        dayIntent = null
        if (!cmd.reviewProposal && cmd.intent in setOf(CommandIntent.RESCHEDULE_TASK, CommandIntent.LOG_PROGRESS) && isReference(cmd.title)) {
            val task = StateQuery.openTasks(state).firstOrNull { it.id == previousTask }
            if (task == null) return CommandProcessor.success(
                if (cmd.intent == CommandIntent.LOG_PROGRESS) "Which task did you work on?" else "Which task would you like to move?")
            taskId = task.id
            if (cmd.intent == CommandIntent.RESCHEDULE_TASK) moveTitle = "that"
            return CommandProcessor.choose(state, cmd, "task", task.id, now, source)
        }
        if (cmd.intent == CommandIntent.FOCUS) {
            val focus = FocusEngine.suggest(state, now)
            taskId = focus.task?.id.orEmpty()
            return CommandProcessor.success(focus.message)
        }
        if (cmd.intent == CommandIntent.AGENDA) {
            dayIntent = "agenda"
            lastPeriod = ""
            val date = TimeUtil.millsToLocal(now).toLocalDate().plusDays(if (cmd.range == "tomorrow") 1 else 0)
            lastDay = TimeUtil.dayStart(date)
            if (cmd.range != "week") {
                val end = TimeUtil.dayStart(date.plusDays(1))
                val tasks = StateQuery.openTasks(state).filter { it.dueAt >= lastDay && it.dueAt < end }.take(2)
                if (tasks.size == 1 && state.events.none { !it.deleted && it.startAt < end && it.endAt > lastDay })
                    taskId = tasks[0].id
            }
        }
        if (cmd.intent != CommandIntent.CONVERSATION) {
            val result = CommandProcessor.execute(state, cmd, now, source)
            if (result.success && cmd.intent == CommandIntent.CREATE_TASK) taskId = result.taskId
            if (!cmd.reviewProposal && cmd.intent == CommandIntent.RESCHEDULE_TASK && result.needsConfirmation) {
                taskId = cmd.targetId
                moveTitle = "that"
            }
            return result
        }
        val response = when (cmd.range) {
            "greeting" -> (if (cmd.text.startsWith("good ")) cmd.text.replaceFirstChar { it.uppercase() } else "Hello") + "! How can I help?"
            "clarify" -> cmd.text
            "check-in" -> "I'm ready to help. How's your day going?"
            "move", "move-target" -> {
                if (cmd.range == "move-target" && CommandProcessor.findOpenTaskMatches(state, cmd.text).isEmpty()) {
                    moveTitle = ""
                    return CommandProcessor.success("Which open task would you like to move?")
                }
                taskId = previousTask
                moveTitle = cmd.text
                if (cmd.text.isEmpty()) "Of course. Which task would you like to move, and when?"
                else "When would you like to move " + (if (isReference(cmd.text)) "it" else cmd.text) + "?"
            }
            "tired" -> {
                val task = FocusEngine.suggest(state, now).task
                taskId = task?.id.orEmpty()
                "That sounds like a good day to pace yourself. " +
                    if (task == null) "You could take a break and check in later."
                    else "If you have energy for one thing, I'd start with " + task.title + "."
            }
            "neglect" -> BehaviorEngine.analyze(state, now).firstOrNull { it.category == "neglect" }?.detail
                ?: RiskEngine.detectAll(state, now, 7).firstOrNull { it.kind == "overdue" }?.detail
                ?: "I don't see signs of neglected or overdue work."
            "workload" -> {
                val tasks = StateQuery.openTasks(state)
                if (tasks.isEmpty()) "You have no open tasks."
                else "You have " + tasks.size + (if (tasks.size == 1) " open task" else " open tasks") +
                    " with about " + tasks.sumOf { StateQuery.remainingEstimate(state.settings, it).toLong() } + " minutes of work left."
            }
            "productivity" -> {
                val today = cmd.text == "today"
                val from = TimeUtil.dayStart(TimeUtil.millsToLocal(now).toLocalDate().minusDays(if (today) 0 else 6))
                val activity = ActivityAnalytics.summarize(state, from, now)
                val logged = BehaviorEngine.loggedWorkMinutes(state, from, now)
                (if (today) "Today" else "Over the past seven days") + ", you logged $logged minutes of work. " +
                    if (activity.totalMinutes > 0) "Activity tracking recorded " + activity.focusMinutes + " focused minutes."
                    else "There's no tracked activity for that period."
            }
            else -> {
                dayIntent = cmd.range
                lastPeriod = cmd.text
                lastDay = cmd.dueAt
                val day = describeDay(state, cmd, now)
                if (device != null && cmd.range in setOf("agenda", "free")) {
                    val date = TimeUtil.millsToLocal(cmd.dueAt).toLocalDate()
                    day + " " + DialogueTools.calendarCoverage(device, date, date, state.settings)
                } else day
            }
        }
        return CommandProcessor.success(response)
    }

    private fun isReference(title: String) = title.matches(Regex("(?:it|that|this)(?: (?:one|task))?", RegexOption.IGNORE_CASE))

    private fun describeDay(state: AegisState, cmd: ParsedCommand, now: Long): String {
        val date = TimeUtil.millsToLocal(cmd.dueAt).toLocalDate()
        val from = when (cmd.text) { "afternoon" -> 720L; "evening", "tonight" -> 1080L; else -> 0L }
        val until = when (cmd.text) { "morning" -> 720L; "afternoon" -> 1080L; else -> 1440L }
        val start = TimeUtil.dateTimeToMillis(date.atStartOfDay().plusMinutes(from))
        val end = TimeUtil.dateTimeToMillis(date.atStartOfDay().plusMinutes(until))
        val label = TimeUtil.formatDayLong(date) + if (cmd.text.isNotEmpty()) " " + cmd.text else ""
        val events = state.events.filter { !it.deleted && it.startAt < end && it.endAt > start }.sortedBy { it.startAt }
        if (cmd.range == "free") {
            if (end <= now) return "That time has already passed."
            val busy = events.filter { it.endAt > now }
            if (busy.isEmpty()) return "Your calendar is clear for $label."
            val items = busy.take(3).joinToString(", and ") {
                it.title + if (it.allDay) " all day" else " from " + TimeUtil.formatTime(it.startAt) + " to " + TimeUtil.formatTime(it.endAt)
            }
            return "On $label, you have $items" + if (busy.size > 3) ", plus " + (busy.size - 3) + " more events." else "."
        }
        val due = StateQuery.openTasks(state).filter { it.dueAt >= start && it.dueAt < end }.sortedBy { it.dueAt }
        if (due.size == 1 && events.isEmpty()) taskId = due[0].id
        if (due.isEmpty() && events.isEmpty()) return "You have no events or tasks due on $label."
        val items = events.take(5).map { it.title + if (it.allDay) " all day" else " at " + TimeUtil.formatTime(it.startAt) } +
            due.take(5).map { it.title + " due at " + TimeUtil.formatTime(it.dueAt) }
        val more = (events.size - 5).coerceAtLeast(0) + (due.size - 5).coerceAtLeast(0)
        return "On $label, you have " + items.joinToString() + if (more > 0) ", plus $more more items." else "."
    }
}
