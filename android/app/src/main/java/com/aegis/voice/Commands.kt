package com.aegis.voice

import java.time.LocalDate

/**
 * Natural-language command parsing, execution and confirmation. Mirrors the Windows CommandProcessor:
 * ambiguous targets produce candidates (NeedsChoice), destructive or target-changing intents ask for
 * confirmation (NeedsConfirmation), and nothing is changed until Confirm(true) is called.
 */
object CommandProcessor {
    internal const val unknownHint = "I didn't understand that. Try: add task prepare lab report tomorrow; worked on lab report for 45 minutes; move lab report to Friday; or ask for help."
    private val CREATE_TASK_REGEX = Regex("""^(?<verb>add|create|remember|remind me to)\s+(?:a\s+)?(?:task\s+)?(?<body>.+)$""", RegexOption.IGNORE_CASE)
    private val PRIORITY_SUFFIX_REGEX = Regex("""\s+(?<p>critical|urgent|high|medium|normal|low)\s+priority$""", RegexOption.IGNORE_CASE)
    private val BANG_PRIORITY_REGEX = Regex("""\s+(?<p>!critical|!urgent|!high|!low)$""", RegexOption.IGNORE_CASE)
    private val IMPORTANT_SUFFIX_REGEX = Regex("""\s+(?<p>important)$""", RegexOption.IGNORE_CASE)
    private val RECURRENCE_SUFFIX_REGEX = Regex("""\s+(?<rec>daily|weekly|monthly|weekdays|every\s+(?:day|weekday|week|month|sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat)(?:\s*(?:,|and)\s*(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat))*)$""", RegexOption.IGNORE_CASE)
    // "every Friday 4pm", "every weekday at 9am": recurrence rule plus an optional trailing time of day.
    private val RECURRENCE_WITH_TIME_SUFFIX_REGEX = Regex("""\s+(?<rec>every\s+(?:day|weekday|week|month|sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat)(?:\s*(?:,|and)\s*(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat))*)(?:\s+(?:at\s+)?(?<time>(?:1[0-2]|0?[1-9])(?::[0-5]\d)?\s*(?:am|pm|a\.m\.|p\.m\.)|(?:[01]?\d|2[0-3]):[0-5]\d|noon|midnight))$""", RegexOption.IGNORE_CASE)
    private val PROJECT_SUFFIX_REGEX = Regex("""\s+(?:in|under)\s+project\s+(?<p>.+)$""", RegexOption.IGNORE_CASE)
    private val GOAL_SUFFIX_REGEX = Regex("""\s+(?:for|in|under)\s+goal\s+(?<g>.+)$""", RegexOption.IGNORE_CASE)
    private val FOR_DURATION_SUFFIX_REGEX = Regex("""\s+for\s+(?<d>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)$""", RegexOption.IGNORE_CASE)
    private val BRACKET_DURATION_SUFFIX_REGEX = Regex("""\s*[\(\[]\s*(?<d>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)\s*[\)\]]$""", RegexOption.IGNORE_CASE)

    private val PAUSE_PHRASES = setOf("stop talking", "be quiet", "silence", "stop speaking", "quiet", "stop")
    private val HELP_PHRASES = setOf("help", "what can you do", "commands", "what commands can i use", "how do i use this")
    private val FOCUS_PHRASES = setOf("what should i work on", "what should i work on now", "what should i do", "what should i do now", "what's next", "what is next", "focus", "what now", "what should i focus on", "what should i start with")
    private val LIST_PHRASES = setOf("list tasks", "read my tasks", "show my tasks", "what are my tasks", "open tasks", "list my tasks")
    private val BRIEFING_ANY_PHRASES = setOf("briefing", "give me a briefing", "daily briefing", "my briefing", "brief me", "status")

    // ------------------------------------------------------------------ parsing

    fun parse(text: String?, now: Long): ParsedCommand {
        val cmd = ParsedCommand()
        cmd.rawText = (text ?: "").trim()
        var clean = Regex("[.!?]+$").replace(cmd.rawText, "").trim()
        clean = Regex("\\s+").replace(clean, " ")
        val normalized = clean.lowercase()
        if (normalized.isEmpty()) {
            cmd.hint = "Say or type a command. For example: add task prepare lab report tomorrow."
            return cmd
        }

        if (PAUSE_PHRASES.contains(normalized)) { cmd.intent = CommandIntent.PAUSE; return cmd }
        if (HELP_PHRASES.contains(normalized)) { cmd.intent = CommandIntent.HELP; return cmd }

        // Persistent memory recall
        var match = Regex("""^(?:what do you remember|what do you know)(?:\s+about\s+(?<q>.+))?$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^recall\s+(?<q>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            cmd.intent = CommandIntent.RECALL
            cmd.query = match.groups["q"]?.value?.trim() ?: ""
            return cmd
        }
        if (Regex("""^what are my (?:preferences|memories|facts|notes|saved memories)$""").matches(normalized)) {
            cmd.intent = CommandIntent.RECALL
            cmd.query = ""
            return cmd
        }

        // Briefings
        match = Regex("""^(?:give me (?:a |my )?|show me (?:a |my )?|start (?:the )?)?(?<k>morning|evening|weekly)\s+(?:briefing|review|summary)$""", RegexOption.IGNORE_CASE).matchEntire(normalized)
        if (match != null) {
            cmd.intent = CommandIntent.BRIEFING
            val k = match.groups["k"]!!.value.lowercase()
            cmd.briefingKind = if (k == "morning") "Morning" else if (k == "evening") "Evening" else "Weekly"
            return cmd
        }
        if (BRIEFING_ANY_PHRASES.contains(normalized) || normalized == "evening review" || normalized == "weekly review") {
            cmd.intent = CommandIntent.BRIEFING
            cmd.briefingKind = if (normalized == "evening review") "Evening" else if (normalized == "weekly review") "Weekly" else ""
            return cmd
        }

        // Local focus sessions and intentional breaks
        match = Regex("""^(?:start|begin)\s+(?:a\s+)?focus(?:\s+(?:session|timer))?(?:\s+(?<rest>.+))?$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val rest = match.groups["rest"]?.value?.trim() ?: ""
            var title = ""
            var minutes = 0
            if (rest.isNotEmpty()) {
                if (rest.startsWith("on ", ignoreCase = true)) {
                    val body = rest.substring(3).trim()
                    val trailing = Regex("""^(?<title>.+?)\s+for\s+(?<dur>.+)$""", RegexOption.IGNORE_CASE).matchEntire(body)
                    val parsedMinutes = trailing?.groups?.get("dur")?.value?.let { DateParser.tryParseDuration(it) }
                    if (trailing != null && parsedMinutes != null) {
                        minutes = parsedMinutes
                        title = trailing.groups["title"]!!.value.trim()
                    } else title = body
                } else if (Regex("""^for\s+""", RegexOption.IGNORE_CASE).containsMatchIn(rest)) {
                    val parsedMinutes = DateParser.tryParseDuration(Regex("""^for\s+""", RegexOption.IGNORE_CASE).replace(rest, ""))
                    if (parsedMinutes == null) {
                        cmd.hint = "Say how long to focus, for example: start focus for 25 minutes."
                        return cmd
                    }
                    minutes = parsedMinutes
                } else {
                    val parsedMinutes = DateParser.tryParseDuration(rest)
                    if (parsedMinutes != null) minutes = parsedMinutes else title = rest
                }
            }
            cmd.intent = CommandIntent.START_FOCUS
            cmd.title = title
            cmd.minutes = FocusCoach.clampFocusMinutes(minutes)
            return cmd
        }
        match = Regex("""^(?:take|start|have|need|let'?s\s+take)\s+(?:a\s+)?(?:(?<dur>short|quick|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m))\s+)?break$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            var minutes = FocusCoach.DEFAULT_BREAK_MINUTES
            val dur = match.groups["dur"]?.value?.trim()
            if (!dur.isNullOrEmpty()) {
                if (!dur.equals("short", true) && !dur.equals("quick", true)) {
                    val parsedMinutes = DateParser.tryParseDuration(dur)
                    if (parsedMinutes == null) {
                        cmd.hint = "Say how long a break you want, for example: take a 10 minute break."
                        return cmd
                    }
                    minutes = parsedMinutes
                }
            }
            cmd.intent = CommandIntent.TAKE_BREAK
            cmd.minutes = FocusCoach.clampBreakMinutes(minutes)
            return cmd
        }
        if (FOCUS_PHRASES.contains(normalized)) { cmd.intent = CommandIntent.FOCUS; return cmd }
        if (LIST_PHRASES.contains(normalized)) { cmd.intent = CommandIntent.LIST_TASKS; return cmd }

        // Agenda / schedule questions
        match = Regex("""^(?:what(?:'s| is)\s+(?:on\s+)?(?:my\s+)?(?:calendar|schedule|agenda|plan)(?:\s+for)?|what(?:'s| is)\s+due|what do i have|agenda|schedule)(?:\s+(?<range>today|tomorrow|this week|next week|the next week|this coming week|week))?$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            cmd.intent = CommandIntent.AGENDA
            val range = match.groups["range"]?.value?.lowercase() ?: "today"
            cmd.range = if (range.contains("tomorrow")) "tomorrow" else if (range.contains("week")) "week" else "today"
            return cmd
        }

        // Council mode
        match = Regex("""^(?:council(?:\s+mode)?|ask the council)[:,]?\s+(?<q>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            cmd.intent = CommandIntent.COUNCIL
            cmd.query = match.groups["q"]!!.value.trim()
            return cmd
        }

        // Persistent memory: remember that / remember: / remember I ... / note that
        match = Regex("""^(?:remember|note)\s+(?:that\s+|about\s+|:\s*|this\s*:\s*)(?<body>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^(?:remember|note)\s+(?<body>(?:i|i'm|i am|my|we|our|there)\b.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val body = match.groups["body"]!!.value.trim()
            cmd.intent = CommandIntent.REMEMBER
            cmd.text = body
            cmd.title = deriveMemoryTitle(body)
            cmd.memoryCategory = deriveMemoryCategory(body)
            cmd.importance = if (Regex("""\b(always|never|important|must|prefer|hate|allergic|cannot|can't)\b""", RegexOption.IGNORE_CASE).containsMatchIn(body)) 4 else 3
            return cmd
        }

        // Projects, goals and events
        match = Regex("""^(?:add|create|new)\s+project\s+(?<body>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) return parseProjectBody(match.groups["body"]!!.value.trim(), now, cmd, false)

        match = Regex("""^(?:(?:i\s+)?(?:complete|completed|finish|finished|close|closed))\s+project\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) { cmd.intent = CommandIntent.COMPLETE_PROJECT; cmd.title = match.groups["title"]!!.value.trim(); return cmd }

        match = Regex("""^(?:add|create|new)\s+goal\s+(?<body>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) return parseProjectBody(match.groups["body"]!!.value.trim(), now, cmd, true)

        match = Regex("""^(?:(?:i\s+)?(?:complete|completed|finish|finished|achieve|achieved|close|closed))\s+goal\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) { cmd.intent = CommandIntent.COMPLETE_GOAL; cmd.title = match.groups["title"]!!.value.trim(); return cmd }

        match = Regex("""^(?:add|create|schedule)\s+(?:an?\s+)?(?:event|appointment|meeting)\s+(?<body>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) return parseEventBody(match.groups["body"]!!.value.trim(), now, cmd)

        // Progress logging (before completion/rescheduling so "worked on X for 45 minutes" wins)
        match = Regex("""^(?:log|track|record)\s+(?<dur>.+?)\s+(?:on|for)\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val minutes = DateParser.tryParseDuration(match.groups["dur"]!!.value)
            val title = match.groups["title"]!!.value.trim()
            if (minutes != null && title.isNotEmpty()) {
                cmd.intent = CommandIntent.LOG_PROGRESS
                cmd.title = title
                cmd.minutes = minutes
                return cmd
            }
        }
        match = Regex("""^(?:i\s+)?spent\s+(?<dur>.+?)\s+(?:on|doing)\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val minutes = DateParser.tryParseDuration(match.groups["dur"]!!.value)
            val title = match.groups["title"]!!.value.trim()
            if (minutes != null && title.isNotEmpty()) {
                cmd.intent = CommandIntent.LOG_PROGRESS
                cmd.title = title
                cmd.minutes = minutes
                return cmd
            }
        }
        match = Regex("""^(?:i\s+)?(?:worked(?:\s+on)?|studied|practi[cs]ed|revised|reviewed|coded|wrote|read)\s+(?<title>.+?)\s+(?:for\s+)?(?<dur>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)(?:\s+(?:today|just now|so far|tonight))?$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val minutes = DateParser.tryParseDuration(match.groups["dur"]!!.value)
            val title = match.groups["title"]!!.value.trim()
            if (minutes != null && title.isNotEmpty()) {
                cmd.intent = CommandIntent.LOG_PROGRESS
                cmd.title = title
                cmd.minutes = minutes
                return cmd
            }
        }
        match = Regex("""^(?:i\s+)?(?:worked(?:\s+on)?|studied|practi[cs]ed|revised|reviewed)\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val title = match.groups["title"]!!.value.trim().replace(" for", "").trim()
            cmd.hint = "How long did you work on '$title'? Say: worked on $title for 45 minutes."
            return cmd
        }

        // Completion
        match = Regex("""^(?:complete|finish|mark done|done with|i finished|i completed|finished|completed)\s+(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^mark\s+(?<title>.+?)\s+(?:done|complete|completed|as done)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) { cmd.intent = CommandIntent.COMPLETE_TASK; cmd.title = match.groups["title"]!!.value.trim(); return cmd }

        // Rescheduling
        match = Regex("""^(?:move|reschedule|postpone|push|delay)\s+(?<title>.+?)\s+(?:to|until|for)\s+(?<date>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val title = match.groups["title"]!!.value.trim()
            val parsed = DateParser.tryParseDateTime(match.groups["date"]!!.value, now, 18 * 60)
            if (parsed != null) {
                cmd.intent = CommandIntent.RESCHEDULE_TASK
                cmd.title = title
                cmd.dueAt = parsed.millis
                return cmd
            }
            cmd.hint = "I couldn't understand the new date. Try: move $title to Friday, or to 2027-01-15 at 3pm."
            return cmd
        }

        // Priority changes
        match = Regex("""^(?:make|set|mark)\s+(?<title>.+?)\s+(?:as\s+)?(?<p>critical|urgent|high|medium|normal|low)(?:\s+priority)?$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^(?:set|change)\s+priority\s+(?:of|for)\s+(?<title>.+?)\s+to\s+(?<p>critical|urgent|high|medium|normal|low)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            cmd.intent = CommandIntent.SET_PRIORITY
            cmd.title = match.groups["title"]!!.value.trim()
            cmd.importance = importanceFromWord(match.groups["p"]!!.value)
            return cmd
        }

        // Estimate changes
        match = Regex("""^(?:set|change)\s+(?:the\s+)?estimate\s+(?:for|of)\s+(?<title>.+?)\s+to\s+(?<dur>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^(?<title>.+?)\s+will\s+take\s+(?<dur>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match == null) match = Regex("""^estimate\s+(?<title>.+?)\s+at\s+(?<dur>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) {
            val minutes = DateParser.tryParseDuration(match.groups["dur"]!!.value)
            if (minutes != null) {
                cmd.intent = CommandIntent.SET_ESTIMATE
                cmd.title = match.groups["title"]!!.value.trim()
                cmd.estimateMinutes = minutes
                return cmd
            }
        }

        // Deletion / forgetting
        match = Regex("""^(?:delete|remove|cancel|drop)\s+(?:the\s+)?(?:task\s+)?(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) { cmd.intent = CommandIntent.DELETE_TASK; cmd.title = match.groups["title"]!!.value.trim(); return cmd }
        match = Regex("""^forget\s+(?:task\s+)?(?<title>.+)$""", RegexOption.IGNORE_CASE).matchEntire(clean)
        if (match != null) { cmd.intent = CommandIntent.FORGET; cmd.title = match.groups["title"]!!.value.trim(); return cmd }

        // Task creation
        match = CREATE_TASK_REGEX.matchEntire(clean)
        if (match != null) {
            var body = match.groups["body"]!!.value.trim()
            val verb = match.groups["verb"]!!.value.lowercase()
            if (verb == "remember" && body.startsWith("to ", true)) body = body.substring(3).trim()
            return parseTaskBody(body, now, cmd)
        }

        cmd.hint = unknownHint
        return cmd
    }

    private fun importanceFromWord(word: String?): Int {
        return when ((word ?: "").trim().lowercase().trimStart('!')) {
            "critical", "urgent" -> 5
            "high", "important" -> 4
            "low" -> 2
            "medium", "normal" -> 3
            else -> 3
        }
    }

    private fun deriveMemoryTitle(body: String?): String {
        var text = Regex("\\s+").replace(body ?: "", " ").trim()
        text = Regex("""^(?:i am|i'm|i)\s+""", RegexOption.IGNORE_CASE).replace(text, "")
        text = text.trimEnd('.', '!', '?')
        val words = text.split(" ").filter { it.isNotEmpty() }
        if (words.size > 8) text = words.take(8).joinToString(" ") + "…"
        if (text.isEmpty()) return "Note"
        return text[0].uppercaseChar() + (if (text.length > 1) text.substring(1) else "")
    }

    private fun deriveMemoryCategory(body: String?): String {
        val text = (body ?: "").lowercase()
        if (Regex("""\b(prefer|prefers|like|likes|love|loves|hate|hates|dislike|favorite|favourite|rather|avoid|avoiding|comfortable)\b""").containsMatchIn(text)) return "preference"
        if (Regex("""\b(every day|every morning|every night|every week|usually|routine|habit|daily|weekly)\b""").containsMatchIn(text)) return "routine"
        if (Regex("""\b(can't|cannot|unable|allergic|allergy|never|must not|deadline|constraint|only available|not available)\b""").containsMatchIn(text)) return "constraint"
        return "fact"
    }

    private fun parseProjectBody(body: String?, now: Long, cmd: ParsedCommand, isGoal: Boolean): ParsedCommand {
        var text = Regex("\\s+").replace(body ?: "", " ").trim()
        var importance = 3
        var due = 0L
        var goalTitle = ""
        var changed = true
        var guard = 0
        while (changed && guard++ < 8) {
            changed = false
            var match = PRIORITY_SUFFIX_REGEX.find(text)
            if (match == null) match = IMPORTANT_SUFFIX_REGEX.find(text)
            if (match == null) match = BANG_PRIORITY_REGEX.find(text)
            if (match != null && match.range.first > 0) {
                importance = importanceFromWord(match.groups["p"]!!.value)
                text = text.substring(0, match.range.first).trim()
                changed = true
                continue
            }
            if (!isGoal) {
                match = GOAL_SUFFIX_REGEX.find(text)
                if (match != null && match.range.first > 0) {
                    goalTitle = match.groups["g"]!!.value.trim()
                    text = text.substring(0, match.range.first).trim()
                    changed = true
                    continue
                }
            }
            val parsed = DateParser.extractTrailingDate(text, now, 18 * 60)
            if (parsed != null) {
                due = parsed.millis
                text = parsed.remaining
                changed = true
                continue
            }
        }
        if (text.isEmpty()) {
            cmd.intent = CommandIntent.UNKNOWN
            cmd.hint = if (isGoal) "What should the goal be called? Example: add goal finish thesis by 2027-06-30."
            else "What should the project be called? Example: add project Thesis due 2027-03-30 important."
            return cmd
        }
        cmd.intent = if (isGoal) CommandIntent.CREATE_GOAL else CommandIntent.CREATE_PROJECT
        cmd.title = text
        cmd.importance = importance
        cmd.dueAt = due
        cmd.goalTitle = goalTitle
        return cmd
    }

    private fun parseEventBody(body: String?, now: Long, cmd: ParsedCommand): ParsedCommand {
        var text = Regex("\\s+").replace(body ?: "", " ").trim()
        var duration = 0
        val durationMatch = FOR_DURATION_SUFFIX_REGEX.find(text)
        if (durationMatch != null && durationMatch.range.first > 0) {
            val minutes = DateParser.tryParseDuration(durationMatch.groups["d"]!!.value)
            if (minutes != null) {
                duration = minutes
                text = text.substring(0, durationMatch.range.first).trim()
            }
        }

        val split = Regex("""^(?<left>.+?)\s+(?:to|until|-)\s+(?<right>.+)$""", RegexOption.IGNORE_CASE).matchEntire(text)
        if (split != null) {
            val left = split.groups["left"]!!.value.trim()
            val right = split.groups["right"]!!.value.trim()
            val leftDate = DateParser.extractTrailingDate(left, now, 9 * 60)
            if (leftDate != null && leftDate.remaining.trim().isNotEmpty()) {
                val start = leftDate.millis
                var end = 0L
                val endMinute = DateParser.tryParseTime(right)
                if (endMinute != null) {
                    val startLocal = TimeUtil.millsToLocal(start)
                    var endLocal = startLocal.toLocalDate().atStartOfDay().plusMinutes(endMinute.toLong())
                    if (!endLocal.isAfter(startLocal)) endLocal = endLocal.plusDays(1)
                    end = TimeUtil.dateTimeToMillis(endLocal)
                } else {
                    val parsedEnd = DateParser.tryParseDateTime(right, now, 10 * 60)
                    if (parsedEnd != null && parsedEnd.millis > start) end = parsedEnd.millis
                }
                if (end > start) {
                    if (duration > 0) end = start + duration * 60000L
                    cmd.intent = CommandIntent.CREATE_EVENT
                    cmd.title = leftDate.remaining.trim()
                    cmd.startAt = start
                    cmd.endAt = end
                    cmd.allDay = false
                    return cmd
                }
            }
        }

        val parsed = DateParser.extractTrailingDate(text, now, 9 * 60)
        if (parsed != null && parsed.remaining.trim().isNotEmpty()) {
            cmd.intent = CommandIntent.CREATE_EVENT
            cmd.title = parsed.remaining.trim()
            if (parsed.hasExplicitTime) {
                cmd.startAt = parsed.millis
                cmd.endAt = parsed.millis + (if (duration > 0) duration else 60) * 60000L
                cmd.allDay = false
                return cmd
            }
            if (duration > 0) {
                val morning = TimeUtil.dateTimeToMillis(TimeUtil.dateOnly(parsed.millis).atTime(9, 0))
                cmd.startAt = morning
                cmd.endAt = morning + duration * 60000L
                cmd.allDay = false
                return cmd
            }
            val day = TimeUtil.dateOnly(parsed.millis)
            cmd.startAt = TimeUtil.dayStart(day)
            cmd.endAt = TimeUtil.dayStart(day.plusDays(1))
            cmd.allDay = true
            return cmd
        }
        cmd.intent = CommandIntent.UNKNOWN
        cmd.hint = "When is the event? Try: add event Dentist tomorrow 3pm to 4pm."
        return cmd
    }

    private fun parseTaskBody(body: String?, now: Long, cmd: ParsedCommand): ParsedCommand {
        var text = Regex("\\s+").replace(body ?: "", " ").trim()
        var importance = 3
        var estimate = 0
        var dueAt = 0L
        var projectTitle = ""
        var recurrence = ""
        var changed = true
        var guard = 0
        while (changed && guard++ < 10) {
            changed = false

            var match = PRIORITY_SUFFIX_REGEX.find(text)
            if (match == null) match = BANG_PRIORITY_REGEX.find(text)
            if (match == null) match = IMPORTANT_SUFFIX_REGEX.find(text)
            if (match != null && match.range.first > 0) {
                importance = importanceFromWord(match.groups["p"]!!.value)
                text = text.substring(0, match.range.first).trim()
                changed = true
                continue
            }

            match = RECURRENCE_WITH_TIME_SUFFIX_REGEX.find(text)
            if (match != null && match.range.first > 0 && recurrence.isEmpty()) {
                val normalizedWithTime = RecurrenceRules.normalize(match.groups["rec"]!!.value)
                if (normalizedWithTime.isNotEmpty()) {
                    recurrence = normalizedWithTime
                    val timeGroup = match.groups["time"]
                    if (dueAt == 0L && timeGroup != null) {
                        val ruleMinute = DateParser.tryParseTime(timeGroup.value)
                        if (ruleMinute != null) dueAt = RecurrenceRules.firstDue(normalizedWithTime, now, ruleMinute)
                    }
                    text = text.substring(0, match.range.first).trim()
                    changed = true
                    continue
                }
            }

            match = RECURRENCE_SUFFIX_REGEX.find(text)
            if (match != null && match.range.first > 0) {
                val normalizedRule = RecurrenceRules.normalize(match.groups["rec"]!!.value)
                if (normalizedRule.isNotEmpty() && recurrence.isEmpty()) {
                    recurrence = normalizedRule
                    text = text.substring(0, match.range.first).trim()
                    changed = true
                    continue
                }
            }

            match = PROJECT_SUFFIX_REGEX.find(text)
            if (match != null && match.range.first > 0 && match.groups["p"]!!.value.trim().isNotEmpty() && projectTitle.isEmpty()) {
                // The project suffix is greedy, so trailing modifiers written after the project name
                // (for example "in project Thesis tomorrow for 30 minutes") are peeled off here.
                var projectValue = match.groups["p"]!!.value.trim()
                val beforeProject = text.substring(0, match.range.first).trim()
                var peeled = true
                var peelGuard = 0
                while (peeled && peelGuard++ < 6) {
                    peeled = false
                    if (estimate == 0) {
                        var innerDuration = FOR_DURATION_SUFFIX_REGEX.find(projectValue)
                        if (innerDuration == null) innerDuration = BRACKET_DURATION_SUFFIX_REGEX.find(projectValue)
                        if (innerDuration != null && innerDuration.range.first > 0) {
                            val minutes = DateParser.tryParseDuration(innerDuration.groups["d"]!!.value)
                            if (minutes != null) {
                                estimate = minutes
                                projectValue = projectValue.substring(0, innerDuration.range.first).trim()
                                peeled = true
                                continue
                            }
                        }
                    }
                    if (dueAt == 0L) {
                        val peeledDate = DateParser.extractTrailingDate(projectValue, now, 18 * 60)
                        if (peeledDate != null && peeledDate.remaining.trim().isNotEmpty()) {
                            dueAt = peeledDate.millis
                            projectValue = peeledDate.remaining.trim()
                            peeled = true
                            continue
                        }
                    }
                }
                if (projectValue.isNotEmpty()) {
                    projectTitle = projectValue
                    text = beforeProject
                    changed = true
                    continue
                }
            }

            if (estimate == 0) {
                match = FOR_DURATION_SUFFIX_REGEX.find(text)
                if (match == null) match = BRACKET_DURATION_SUFFIX_REGEX.find(text)
                if (match != null && match.range.first > 0) {
                    val minutes = DateParser.tryParseDuration(match.groups["d"]!!.value)
                    if (minutes != null) {
                        estimate = minutes
                        text = text.substring(0, match.range.first).trim()
                        changed = true
                        continue
                    }
                }
            }

            if (dueAt == 0L) {
                val parsedDue = DateParser.extractTrailingDate(text, now, 18 * 60)
                if (parsedDue != null) {
                    dueAt = parsedDue.millis
                    text = parsedDue.remaining
                    changed = true
                    continue
                }
            }
        }

        if (text.isEmpty()) {
            cmd.intent = CommandIntent.UNKNOWN
            cmd.hint = "What should the task be called? Example: add task prepare lab report tomorrow."
            return cmd
        }
        if (recurrence.isNotEmpty() && dueAt == 0L) dueAt = RecurrenceRules.firstDue(recurrence, now, 18 * 60)

        cmd.intent = CommandIntent.CREATE_TASK
        cmd.title = text.trim()
        cmd.dueAt = dueAt
        cmd.importance = importance
        cmd.estimateMinutes = estimate
        cmd.projectTitle = projectTitle
        cmd.recurrence = recurrence
        return cmd
    }

    // ------------------------------------------------------------------ execution

    private fun review(cmd: ParsedCommand, prompt: String) = CommandOutcome().apply {
        needsConfirmation = true
        pending = cmd
        message = prompt
    }

    internal fun success(message: String): CommandOutcome {
        val outcome = CommandOutcome()
        outcome.success = true
        outcome.message = message
        return outcome
    }

    internal fun failure(message: String): CommandOutcome {
        val outcome = CommandOutcome()
        outcome.success = false
        outcome.message = message
        return outcome
    }

    fun execute(state: AegisState, cmd: ParsedCommand?, now: Long, source: String): CommandOutcome {
        if (cmd == null) return failure("I didn't understand that.")
        return when (cmd.intent) {
            CommandIntent.CREATE_TASK -> if (cmd.reviewProposal) review(cmd, "Create task '" + cmd.title + "'" +
                (if (cmd.dueAt > 0) ", due " + TimeUtil.formatDateTime(cmd.dueAt) else "") + "?")
                else applyCreateTask(state, cmd, now, source)
            CommandIntent.CREATE_PROJECT -> applyCreateProject(state, cmd, now, source)
            CommandIntent.CREATE_GOAL -> applyCreateGoal(state, cmd, now, source)
            CommandIntent.CREATE_EVENT -> if (cmd.reviewProposal) review(cmd, "Schedule '" + cmd.title + "' from " +
                TimeUtil.formatDateTime(cmd.startAt) + " to " + TimeUtil.formatDateTime(cmd.endAt) + "?") else applyCreateEvent(state, cmd, now, source)
            CommandIntent.REMEMBER -> if (cmd.reviewProposal) review(cmd, "Save this memory? " + cmd.text)
                else applyRemember(state, cmd, now, source)
            CommandIntent.RECALL -> applyRecall(state, cmd)
            CommandIntent.BRIEFING -> applyBriefing(state, cmd, now)
            CommandIntent.FOCUS -> applyFocus(state, now)
            CommandIntent.START_FOCUS -> if (!cmd.reviewProposal) failure("Focus sessions are started by the local app.")
                else review(cmd, "Start a " + FocusCoach.clampFocusMinutes(cmd.minutes) + "-minute focus session" +
                    (if (cmd.title.isBlank()) "" else " on '" + cmd.title + "'") + "?")
            CommandIntent.TAKE_BREAK -> if (!cmd.reviewProposal) failure("Breaks are started by the local app.")
                else review(cmd, "Take a " + FocusCoach.clampBreakMinutes(cmd.minutes) + "-minute break?")
            CommandIntent.LIST_TASKS -> applyListTasks(state, now)
            CommandIntent.AGENDA -> buildAgenda(state, cmd.range, now)
            CommandIntent.HELP -> success(helpText())
            CommandIntent.PAUSE -> success("Speech stopped.").also { it.stopSpeech = true }
            CommandIntent.COUNCIL -> {
                if (cmd.query.isBlank()) failure("Tell me the decision after 'council:'. For example: council: should I take on another project this month?")
                else {
                    val decision = CouncilEngine.decide(state, cmd.query, now, null, false)
                    success(CouncilEngine.formatDecision(decision))
                }
            }
            CommandIntent.COMPLETE_TASK, CommandIntent.RESCHEDULE_TASK, CommandIntent.DELETE_TASK,
            CommandIntent.SET_PRIORITY, CommandIntent.SET_ESTIMATE, CommandIntent.COMPLETE_PROJECT,
            CommandIntent.COMPLETE_GOAL -> resolveTaskOrEntity(state, cmd, now, source)
            CommandIntent.LOG_PROGRESS -> resolveLogProgress(state, cmd, now, source)
            CommandIntent.PAUSE_SERIES -> {
                val series = state.recurringSeries.filter { !it.deleted && !it.paused && normalizeQuery(it.title) == normalizeQuery(cmd.title) }.singleOrNull()
                    ?: return failure("Specify one active recurring commitment by its exact title.")
                cmd.targetId = series.id
                review(cmd, "Pause recurrence for '" + series.title + "' until " + TimeUtil.formatDate(cmd.dueAt) + "?")
            }
            CommandIntent.FORGET -> resolveForget(state, cmd, now, source)
            else -> failure(if (cmd.hint.isBlank()) "I didn't understand that. Try: add task prepare lab report tomorrow, or ask for help." else cmd.hint)
        }
    }

    fun normalizeQuery(value: String?): String = Regex("\\s+").replace((value ?: "").trim(), " ").lowercase()

    private fun <T : EntityBase> matchRanked(items: List<T>, titleSelector: (T) -> String, query: String): List<T> {
        val q = normalizeQuery(query)
        if (q.isEmpty()) return emptyList()
        val exact = mutableListOf<T>()
        val prefix = mutableListOf<T>()
        val contains = mutableListOf<T>()
        for (item in items) {
            val candidate = normalizeQuery(titleSelector(item))
            if (candidate.isEmpty()) continue
            if (candidate == q) exact.add(item)
            else if (candidate.startsWith(q)) prefix.add(item)
            else if (candidate.contains(q) || q.contains(candidate)) contains.add(item)
        }
        return exact + prefix + contains
    }

    fun findOpenTaskMatches(state: AegisState, query: String): List<TaskItem> =
        matchRanked(state.tasks.filter { it.isOpen }, { it.title }, query)

    fun findActiveProjectMatches(state: AegisState, query: String): List<ProjectItem> =
        matchRanked(state.projects.filter { it.isActive }, { it.title }, query)

    fun findActiveGoalMatches(state: AegisState, query: String): List<GoalItem> =
        matchRanked(state.goals.filter { it.isActive }, { it.title }, query)

    fun findMemoryMatches(state: AegisState, query: String): List<MemoryItem> {
        val q = normalizeQuery(query)
        if (q.isEmpty()) return emptyList()
        val exact = state.memories.filter { !it.deleted && (normalizeQuery(it.title) == q || normalizeQuery(it.content) == q) }
        val partial = state.memories.filter {
            !it.deleted && !exact.contains(it) &&
                (normalizeQuery(it.title).contains(q) || normalizeQuery(it.content).contains(q) || normalizeQuery(it.category) == q)
        }
        return exact + partial
    }

    private fun buildCandidate(state: AegisState, entityType: String, id: String): CandidateRef? {
        if (entityType == "task") {
            val task = state.tasks.firstOrNull { it.id == id && it.isOpen } ?: return null
            return CandidateRef("task", task.id, task.title, describeTask(state, task, TimeUtil.now()))
        }
        if (entityType == "project") {
            val project = state.projects.firstOrNull { it.id == id && it.isActive } ?: return null
            return CandidateRef("project", project.id, project.title, describeProject(project))
        }
        if (entityType == "goal") {
            val goal = state.goals.firstOrNull { it.id == id && it.isActive } ?: return null
            return CandidateRef("goal", goal.id, goal.title, describeGoal(goal))
        }
        if (entityType == "memory") {
            val memory = state.memories.firstOrNull { it.id == id && !it.deleted } ?: return null
            return CandidateRef("memory", memory.id, memory.title, memory.content + " (" + memory.category + ")")
        }
        return null
    }

    private fun describeTask(state: AegisState, task: TaskItem, now: Long): String {
        val priority = PriorityEngine.explain(state, task, now)
        val parts = mutableListOf<String>()
        parts.add(priority.label + " priority")
        parts.add(if (task.dueAt > 0) "due " + TimeUtil.formatDateTime(task.dueAt) else "no deadline")
        val projectTitle = StateQuery.projectTitle(state, task.projectId)
        if (projectTitle.isNotEmpty()) parts.add("project $projectTitle")
        parts.add(StateQuery.effectiveEstimate(state.settings, task).toString() + " min")
        return parts.joinToString(" · ")
    }

    private fun describeProject(project: ProjectItem): String {
        val parts = mutableListOf<String>()
        parts.add("importance " + project.importance + "/5")
        parts.add(if (project.deadline > 0) "deadline " + TimeUtil.formatDate(project.deadline) else "no deadline")
        return parts.joinToString(" · ")
    }

    private fun describeGoal(goal: GoalItem): String {
        val parts = mutableListOf<String>()
        parts.add("importance " + goal.importance + "/5")
        parts.add(if (goal.targetDate > 0) "target " + TimeUtil.formatDate(goal.targetDate) else "no target date")
        return parts.joinToString(" · ")
    }

    private fun resolveTaskOrEntity(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        val candidates: List<CandidateRef>
        if (cmd.intent == CommandIntent.COMPLETE_PROJECT) {
            candidates = findActiveProjectMatches(state, cmd.title).map { CandidateRef("project", it.id, it.title, describeProject(it)) }
            if (candidates.isEmpty()) return failure("I couldn't find an active project matching '" + cmd.title + "'.")
        } else if (cmd.intent == CommandIntent.COMPLETE_GOAL) {
            candidates = findActiveGoalMatches(state, cmd.title).map { CandidateRef("goal", it.id, it.title, describeGoal(it)) }
            if (candidates.isEmpty()) return failure("I couldn't find an active goal matching '" + cmd.title + "'.")
        } else {
            candidates = findOpenTaskMatches(state, cmd.title)
                .filter { !cmd.reviewProposal || normalizeQuery(it.title) == normalizeQuery(cmd.title) }
                .map { CandidateRef("task", it.id, it.title, describeTask(state, it, now)) }
            if (candidates.isEmpty()) return failure("I couldn't find an open task matching '" + cmd.title + "'.")
        }
        if (candidates.size > 1) {
            val choice = CommandOutcome()
            choice.needsChoice = true
            choice.pending = cmd
            choice.candidates.addAll(candidates)
            choice.message = "I found " + candidates.size + " matches for '" + cmd.title + "'. Which one did you mean?"
            return choice
        }
        return resolveSingle(state, cmd, candidates[0], now, source)
    }

    private fun resolveLogProgress(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        if (cmd.minutes <= 0) return failure("How many minutes should I log?")
        val candidates = mutableListOf<CandidateRef>()
        for (task in findOpenTaskMatches(state, cmd.title))
            candidates.add(CandidateRef("task", task.id, task.title, describeTask(state, task, now)))
        for (project in findActiveProjectMatches(state, cmd.title))
            candidates.add(CandidateRef("project", project.id, project.title, describeProject(project)))
        if (cmd.reviewProposal) candidates.removeAll { normalizeQuery(it.title) != normalizeQuery(cmd.title) }
        if (candidates.isEmpty()) return failure("I couldn't find an open task or active project matching '" + cmd.title + "'.")
        if (candidates.size > 1) {
            val choice = CommandOutcome()
            choice.needsChoice = true
            choice.pending = cmd
            choice.candidates.addAll(candidates)
            choice.message = "I found " + candidates.size + " matches for '" + cmd.title + "'. Where should I log the " + cmd.minutes + " minutes?"
            return choice
        }
        return resolveSingle(state, cmd, candidates[0], now, source)
    }

    private fun resolveForget(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        val taskCandidates = findOpenTaskMatches(state, cmd.title).map { CandidateRef("task", it.id, it.title, describeTask(state, it, now)) }
        if (taskCandidates.isEmpty()) {
            val memoryCandidates = findMemoryMatches(state, cmd.title).map { CandidateRef("memory", it.id, it.title, it.content + " (" + it.category + ")") }
            if (memoryCandidates.isEmpty()) return failure("I couldn't find an open task or memory matching '" + cmd.title + "'.")
            if (memoryCandidates.size > 1) {
                val choice = CommandOutcome()
                choice.needsChoice = true
                choice.pending = cmd
                choice.candidates.addAll(memoryCandidates)
                choice.message = "I found " + memoryCandidates.size + " memories matching '" + cmd.title + "'. Which one should I forget?"
                return choice
            }
            cmd.targetType = "memory"
            return resolveSingle(state, cmd, memoryCandidates[0], now, source)
        }
        if (taskCandidates.size > 1) {
            val choice = CommandOutcome()
            choice.needsChoice = true
            choice.pending = cmd
            choice.candidates.addAll(taskCandidates)
            choice.message = "I found " + taskCandidates.size + " tasks matching '" + cmd.title + "'. Which one should I delete?"
            return choice
        }
        cmd.targetType = "task"
        return resolveSingle(state, cmd, taskCandidates[0], now, source)
    }

    /** After the user picked a candidate, either applies the change or asks for confirmation. */
    fun choose(state: AegisState, pending: ParsedCommand?, entityType: String, entityId: String, now: Long, source: String): CommandOutcome {
        if (pending == null) return failure("No pending command.")
        val candidate = buildCandidate(state, entityType, entityId) ?: return failure("That item is no longer available.")
        return resolveSingle(state, pending, candidate, now, source)
    }

    private fun resolveSingle(state: AegisState, cmd: ParsedCommand, candidate: CandidateRef, now: Long, source: String): CommandOutcome {
        if (cmd.intent == CommandIntent.LOG_PROGRESS) {
            if (!cmd.reviewProposal) return applyLogProgress(state, candidate, cmd.minutes, "", now, source)
            cmd.targetId = candidate.id
            cmd.targetType = candidate.entityType
            return review(cmd, "Log " + cmd.minutes + " minutes on " + candidate.entityType + " '" + candidate.title + "'?")
        }

        if (cmd.intent == CommandIntent.SET_PRIORITY) {
            val task = state.tasks.firstOrNull { it.id == candidate.id && it.isOpen } ?: return failure("That task is no longer open.")
            task.importance = StateQuery.clampImportance(cmd.importance)
            task.updatedAt = now
            return success("Set '" + task.title + "' to " + importanceLabel(task.importance) + " priority (importance " + task.importance + " of 5).")
        }
        if (cmd.intent == CommandIntent.SET_ESTIMATE) {
            val task = state.tasks.firstOrNull { it.id == candidate.id && it.isOpen } ?: return failure("That task is no longer open.")
            task.estimateMinutes = Math.max(1, cmd.estimateMinutes)
            task.updatedAt = now
            return success("Set the estimate for '" + task.title + "' to " + task.estimateMinutes + " minutes.")
        }

        cmd.targetId = candidate.id
        cmd.targetType = candidate.entityType
        cmd.targetTitle = candidate.title
        val confirm = CommandOutcome()
        confirm.needsConfirmation = true
        confirm.pending = cmd
        confirm.message = when (cmd.intent) {
            CommandIntent.COMPLETE_TASK -> {
                val task = state.tasks.firstOrNull { it.id == candidate.id }
                "Mark '" + candidate.title + "' complete?" + (if (task != null && task.recurrence.isNotEmpty()) " It repeats " + RecurrenceRules.describe(task.recurrence) + "." else "")
            }
            CommandIntent.RESCHEDULE_TASK -> "Move '" + candidate.title + "' to " + TimeUtil.formatDateTime(cmd.dueAt) + "?"
            CommandIntent.DELETE_TASK -> "Delete task '" + candidate.title + "'?"
            CommandIntent.FORGET -> if (candidate.entityType == "memory") "Forget the memory '" + candidate.title + "'?" else "Forget (delete) the task '" + candidate.title + "'?"
            CommandIntent.COMPLETE_PROJECT -> "Mark project '" + candidate.title + "' complete? Open tasks inside it are left unchanged."
            CommandIntent.COMPLETE_GOAL -> "Mark goal '" + candidate.title + "' complete?"
            else -> "Apply this change to '" + candidate.title + "'?"
        }
        return confirm
    }

    private fun importanceLabel(importance: Int): String = when {
        importance >= 5 -> "Critical"
        importance == 4 -> "High"
        importance == 3 -> "Medium"
        else -> "Low"
    }

    private fun applyLogProgress(state: AegisState, candidate: CandidateRef, minutes: Int, note: String, now: Long, source: String): CommandOutcome {
        val log = WorkLog()
        log.entityType = candidate.entityType
        log.entityId = candidate.id
        log.title = candidate.title
        log.minutes = Math.max(1, minutes)
        log.note = note
        log.at = now
        log.source = source
        log.createdAt = now
        log.updatedAt = now
        state.workLogs.add(log)
        if (candidate.entityType == "task") {
            val task = state.tasks.firstOrNull { it.id == candidate.id }
            if (task != null) {
                task.lastWorkedAt = now
                task.updatedAt = now
            }
        }
        return success("Logged " + log.minutes + " minutes on '" + candidate.title + "' (" + candidate.entityType + ").")
    }

    /** Applies a pending change after explicit confirmation. */
    fun confirm(state: AegisState, pending: ParsedCommand?, confirmed: Boolean, now: Long, source: String): CommandOutcome {
        if (pending == null) return failure("No pending command.")
        if (!confirmed) {
            val cancelled = CommandOutcome()
            cancelled.success = false
            cancelled.message = "Cancelled. No changes were made."
            return cancelled
        }
        if (pending.reviewProposal) {
            if (pending.dueAt > 0 && pending.dueAt <= now) return failure("That time has already passed.")
            if (pending.intent == CommandIntent.CREATE_TASK) return applyCreateTask(state, pending, now, source)
            if (pending.intent == CommandIntent.REMEMBER) return applyRemember(state, pending, now, source)
            if (pending.intent == CommandIntent.CREATE_EVENT) {
                if (pending.startAt <= now) return failure("That work block is in the past.")
                if (state.events.any { !it.deleted && it.busy && it.startAt < pending.endAt && it.endAt > pending.startAt })
                    return failure("That work block overlaps a busy calendar commitment.")
                return applyCreateEvent(state, pending, now, source)
            }
            if (pending.intent == CommandIntent.PAUSE_SERIES) {
                val series = state.recurringSeries.firstOrNull { it.id == pending.targetId && !it.deleted && !it.paused }
                    ?: return failure("That recurrence is no longer available.")
                if (state.projects.any { it.id == series.projectId && it.isActive && it.minWeeklyMinutes > 0 })
                    return failure("That recurrence has protected time.")
                series.paused = true
                series.pausedUntil = pending.dueAt
                series.updatedAt = now
                return success("Paused new occurrences of '" + series.title + "' until " + TimeUtil.formatDate(pending.dueAt) + ".")
            }
            if (pending.intent == CommandIntent.LOG_PROGRESS)
                return logManualProgress(state, pending.targetType, pending.targetId, pending.minutes, "", now, source)
        }
        if (pending.intent == CommandIntent.COMPLETE_TASK) {
            val task = state.tasks.firstOrNull { it.id == pending.targetId && it.isOpen } ?: return failure("That task is no longer open.")
            task.status = "done"
            task.completedAt = now
            task.updatedAt = now
            var message = "Completed '" + task.title + "'."
            if (task.recurrence.isNotEmpty()) {
                var nextDue = RecurrenceRules.nextDue(task.dueAt, task.recurrence)
                if (nextDue <= 0) nextDue = RecurrenceRules.firstDue(task.recurrence, now, 18 * 60)
                if (nextDue > 0) {
                    val next = cloneForRecurrence(task, now, nextDue)
                    state.tasks.add(next)
                    message += " Next occurrence: " + TimeUtil.formatDateTime(nextDue) + "."
                }
            }
            return success(message)
        }
        if (pending.intent == CommandIntent.RESCHEDULE_TASK) {
            val task = state.tasks.firstOrNull { it.id == pending.targetId && it.isOpen } ?: return failure("That task is no longer open.")
            if (pending.reviewProposal && (task.fixed || task.lockedStartAt > 0)) return failure("That task is locked to its schedule.")
            if (pending.dueAt <= 0) return failure("No new date was understood.")
            task.dueAt = pending.dueAt
            task.rescheduleCount++
            task.reminderSentAt = 0
            task.updatedAt = now
            return success("Moved '" + task.title + "' to " + TimeUtil.formatDateTime(task.dueAt) + ".")
        }
        if (pending.intent == CommandIntent.DELETE_TASK || (pending.intent == CommandIntent.FORGET && pending.targetType == "task")) {
            val task = state.tasks.firstOrNull { it.id == pending.targetId && !it.deleted } ?: return failure("That task no longer exists.")
            task.deleted = true
            task.updatedAt = now
            return success("Deleted task '" + task.title + "'.")
        }
        if (pending.intent == CommandIntent.FORGET && pending.targetType == "memory") {
            val memory = state.memories.firstOrNull { it.id == pending.targetId && !it.deleted } ?: return failure("That memory no longer exists.")
            memory.deleted = true
            memory.updatedAt = now
            return success("Forgot the memory '" + memory.title + "'.")
        }
        if (pending.intent == CommandIntent.COMPLETE_PROJECT) {
            val project = state.projects.firstOrNull { it.id == pending.targetId && it.isActive } ?: return failure("That project is no longer active.")
            project.status = "done"
            project.updatedAt = now
            return success("Marked project '" + project.title + "' complete.")
        }
        if (pending.intent == CommandIntent.COMPLETE_GOAL) {
            val goal = state.goals.firstOrNull { it.id == pending.targetId && it.isActive } ?: return failure("That goal is no longer active.")
            goal.status = "done"
            goal.updatedAt = now
            return success("Marked goal '" + goal.title + "' complete.")
        }
        return failure("That change is not supported.")
    }

    private fun cloneForRecurrence(source: TaskItem, now: Long, nextDue: Long): TaskItem {
        val next = TaskItem()
        next.title = source.title
        next.notes = source.notes
        next.status = "open"
        next.projectId = source.projectId
        next.goalId = source.goalId
        next.importance = source.importance
        next.estimateMinutes = source.estimateMinutes
        next.dueAt = nextDue
        next.recurrence = source.recurrence
        next.energy = source.energy
        next.tags = source.tags.toMutableList()
        next.source = "recurrence"
        next.createdAt = now
        next.updatedAt = now
        return next
    }

    // ------------------------------------------------------------------ applying new entities

    private fun findOrCreateProject(state: AegisState, title: String, now: Long): Pair<ProjectItem, Boolean> {
        val existing = state.findProjectByTitle(title)
        if (existing != null) return existing to false
        val project = ProjectItem()
        project.title = title.trim()
        project.status = "active"
        project.importance = 3
        project.createdAt = now
        project.updatedAt = now
        state.projects.add(project)
        return project to true
    }

    private fun findOrCreateGoal(state: AegisState, title: String, now: Long): Pair<GoalItem, Boolean> {
        val existing = state.goals.firstOrNull { !it.deleted && it.title.equals(title.trim(), true) }
        if (existing != null) return existing to false
        val goal = GoalItem()
        goal.title = title.trim()
        goal.status = "active"
        goal.importance = 3
        goal.createdAt = now
        goal.updatedAt = now
        state.goals.add(goal)
        return goal to true
    }

    private fun applyCreateTask(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        if (cmd.title.isBlank()) return failure("What should the task be called?")
        val task = TaskItem()
        task.title = cmd.title.trim()
        task.dueAt = cmd.dueAt
        task.importance = StateQuery.clampImportance(cmd.importance)
        task.estimateMinutes = Math.max(0, cmd.estimateMinutes)
        task.recurrence = RecurrenceRules.normalize(cmd.recurrence)
        task.source = source
        task.createdAt = now
        task.updatedAt = now
        var projectNote = ""
        if (cmd.projectTitle.isNotBlank()) {
            val (project, created) = findOrCreateProject(state, cmd.projectTitle, now)
            task.projectId = project.id
            projectNote = if (created) " in new project '" + project.title + "'" else " in project '" + project.title + "'"
        }
        state.tasks.add(task)
        val message = StringBuilder()
        message.append("Added task '").append(task.title).append("'").append(projectNote)
        if (task.dueAt > 0) message.append(", due ").append(TimeUtil.formatDateTime(task.dueAt))
        if (task.estimateMinutes > 0) message.append(", estimated ").append(task.estimateMinutes).append(" minutes")
        if (task.recurrence.isNotEmpty()) message.append(", repeats ").append(RecurrenceRules.describe(task.recurrence))
        message.append(".")
        return success(message.toString()).apply { taskId = task.id }
    }

    private fun applyCreateProject(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        if (cmd.title.isBlank()) return failure("What should the project be called?")
        if (state.projects.any { !it.deleted && it.title.equals(cmd.title.trim(), true) })
            return failure("A project named '" + cmd.title.trim() + "' already exists.")
        val project = ProjectItem()
        project.title = cmd.title.trim()
        project.importance = StateQuery.clampImportance(cmd.importance)
        project.deadline = cmd.dueAt
        project.status = "active"
        project.createdAt = now
        project.updatedAt = now
        var goalNote = ""
        if (cmd.goalTitle.isNotBlank()) {
            val (goal, goalCreated) = findOrCreateGoal(state, cmd.goalTitle, now)
            project.goalId = goal.id
            goalNote = if (goalCreated) " under new goal '" + goal.title + "'" else " under goal '" + goal.title + "'"
        }
        state.projects.add(project)
        val message = "Added project '" + project.title + "'" + goalNote +
            (if (project.deadline > 0) ", deadline " + TimeUtil.formatDate(project.deadline) else "") +
            ", importance " + project.importance + " of 5."
        return success(message)
    }

    private fun applyCreateGoal(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        if (cmd.title.isBlank()) return failure("What should the goal be called?")
        if (state.goals.any { !it.deleted && it.title.equals(cmd.title.trim(), true) })
            return failure("A goal named '" + cmd.title.trim() + "' already exists.")
        val goal = GoalItem()
        goal.title = cmd.title.trim()
        goal.importance = StateQuery.clampImportance(cmd.importance)
        goal.targetDate = cmd.dueAt
        goal.status = "active"
        goal.createdAt = now
        goal.updatedAt = now
        state.goals.add(goal)
        return success("Added goal '" + goal.title + "'" + (if (goal.targetDate > 0) ", target " + TimeUtil.formatDate(goal.targetDate) else "") + ", importance " + goal.importance + " of 5.")
    }

    private fun applyCreateEvent(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        if (cmd.title.isBlank()) return failure("What should the event be called?")
        if (cmd.startAt <= 0 || cmd.endAt <= cmd.startAt) return failure("I need a valid start and end time for the event.")
        val item = CalendarEvent()
        item.title = cmd.title.trim()
        item.startAt = cmd.startAt
        item.endAt = cmd.endAt
        item.allDay = cmd.allDay
        item.busy = !cmd.allDay
        item.source = "manual"
        item.createdAt = now
        item.updatedAt = now
        state.events.add(item)
        val whenText = if (item.allDay) "all day " + TimeUtil.formatDate(item.startAt)
        else TimeUtil.formatDateTime(item.startAt) + " to " + TimeUtil.formatTime(item.endAt) +
            (if (TimeUtil.dateKey(item.startAt) != TimeUtil.dateKey(item.endAt - 1)) " (next day)" else "")
        return success("Added event '" + item.title + "' " + whenText + ".")
    }

    private fun applyRemember(state: AegisState, cmd: ParsedCommand, now: Long, source: String): CommandOutcome {
        val content = (cmd.text ?: "").trim()
        if (content.isEmpty()) return failure("What should I remember?")
        val duplicate = state.memories.firstOrNull { !it.deleted && it.content.trim().equals(content, true) }
        if (duplicate != null) {
            duplicate.updatedAt = now
            return success("I already remember that: " + duplicate.content)
        }
        val memory = MemoryItem()
        memory.title = if (cmd.title.isBlank()) "Note" else cmd.title.trim()
        memory.content = content
        memory.category = if (cmd.memoryCategory.isBlank()) "fact" else cmd.memoryCategory
        memory.importance = StateQuery.clampImportance(cmd.importance)
        memory.source = source
        memory.createdAt = now
        memory.updatedAt = now
        state.memories.add(memory)
        return success("Remembered: " + memory.content)
    }

    private fun applyRecall(state: AegisState, cmd: ParsedCommand): CommandOutcome {
        val all = state.memories.filter { !it.deleted }
            .sortedWith(compareByDescending<MemoryItem> { it.pinned }
                .thenByDescending { it.importance }
                .thenBy { it.title.lowercase() })
        val query = (cmd.query ?: "").trim()
        var matches: List<MemoryItem>
        if (query.isEmpty()) {
            if (all.isEmpty()) return success("You haven't saved any memories yet. Say: remember that ...")
            matches = all
        } else {
            matches = findMemoryMatches(state, query)
            if (matches.isEmpty()) {
                val words = query.split(" ").filter { it.isNotEmpty() && it.length >= 3 }
                if (words.isNotEmpty()) {
                    matches = all.filter { m -> words.any { w -> (m.title + " " + m.content + " " + m.category).contains(w, true) } }
                }
            }
            if (matches.isEmpty()) return success("I don't have any saved memories about '$query'.")
        }
        val builder = StringBuilder()
        builder.append("Saved memories (").append(matches.size).append("):")
        for (memory in matches.take(8))
            builder.append("\n").append("• ").append(memory.title).append(": ").append(memory.content).append(" [").append(memory.category).append("]")
        if (matches.size > 8) builder.append("\n").append("And ").append(matches.size - 8).append(" more.")
        return success(builder.toString())
    }

    private fun applyBriefing(state: AegisState, cmd: ParsedCommand, now: Long): CommandOutcome {
        val kind = when (cmd.briefingKind) {
            "Morning" -> BriefingKind.MORNING
            "Evening" -> BriefingKind.EVENING
            "Weekly" -> BriefingKind.WEEKLY
            else -> BriefingEngine.resolveAny(state, now)
        }
        val briefing = BriefingEngine.generate(state, now, kind)
        val outcome = success(briefing.text)
        outcome.briefing = briefing
        return outcome
    }

    private fun applyFocus(state: AegisState, now: Long): CommandOutcome = success(FocusEngine.suggest(state, now).message)

    private fun applyListTasks(state: AegisState, now: Long): CommandOutcome {
        val open = StateQuery.openTasks(state)
            .map { it to PriorityEngine.explain(state, it, now) }
            .sortedWith(compareByDescending<Pair<TaskItem, PriorityBreakdown>> { it.second.score }
                .thenBy { if (it.first.dueAt > 0) it.first.dueAt else Long.MAX_VALUE })
            .map { it.first }
        if (open.isEmpty()) return success("You have no open tasks.")
        val builder = StringBuilder()
        builder.append("Open tasks (").append(open.size).append("):")
        for (task in open.take(10)) {
            val priority = PriorityEngine.explain(state, task, now)
            builder.append("\n").append("• ").append(task.title).append(" — ").append(priority.label)
            if (task.dueAt > 0) builder.append(", due ").append(TimeUtil.formatDateTime(task.dueAt))
            val projectTitle = StateQuery.projectTitle(state, task.projectId)
            if (projectTitle.isNotEmpty()) builder.append(", project ").append(projectTitle)
            builder.append(", ").append(StateQuery.effectiveEstimate(state.settings, task)).append(" min")
        }
        if (open.size > 10) builder.append("\n").append("And ").append(open.size - 10).append(" more.")
        return success(builder.toString())
    }

    fun buildAgenda(state: AegisState, range: String?, now: Long): CommandOutcome {
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val normalizedRange = (range ?: "today").lowercase()
        var fromDate = today
        var toDate = today
        if (normalizedRange == "tomorrow") { fromDate = today.plusDays(1); toDate = fromDate }
        else if (normalizedRange == "week") { fromDate = today; toDate = today.plusDays(6) }
        val fromMs = TimeUtil.dayStart(fromDate)
        val toEndMs = TimeUtil.dayStart(toDate.plusDays(1)) - 1

        val builder = StringBuilder()
        val label = if (normalizedRange == "tomorrow") "Tomorrow" else if (normalizedRange == "week") "Next 7 days" else "Today"
        builder.append(label).append(" (").append(TimeUtil.formatDate(fromDate))
        if (toDate != fromDate) builder.append(" to ").append(TimeUtil.formatDate(toDate))
        builder.append("):")

        val events = state.events.filter { !it.deleted && it.endAt >= fromMs && it.startAt <= toEndMs }.sortedBy { it.startAt }
        builder.append("\n").append("Calendar:")
        if (events.isEmpty()) builder.append("\n").append("• No events.")
        for (item in events.take(10)) {
            val time = if (item.allDay) "all day" else TimeUtil.formatDateTime(item.startAt) + "–" + TimeUtil.formatTime(item.endAt)
            builder.append("\n").append("• ").append(time).append("  ").append(item.title)
        }
        if (events.size > 10) builder.append("\n").append("• And ").append(events.size - 10).append(" more.")

        val due = StateQuery.openTasks(state)
            .filter { it.dueAt > 0 && it.dueAt <= toEndMs && (normalizedRange != "tomorrow" || it.dueAt >= fromMs) }
            .sortedBy { it.dueAt }
        builder.append("\n").append("Due:")
        if (due.isEmpty()) builder.append("\n").append("• Nothing due.")
        for (task in due.take(10)) {
            builder.append("\n").append("• ").append(task.title).append(" — ")
            builder.append(if (task.dueAt < now) "overdue since " else "due ").append(TimeUtil.formatDateTime(task.dueAt))
            builder.append(" (").append(PriorityEngine.explain(state, task, now).label).append(")")
        }
        if (due.size > 10) builder.append("\n").append("• And ").append(due.size - 10).append(" more.")
        return success(builder.toString())
    }

    fun logManualProgress(state: AegisState, entityType: String, entityId: String, minutes: Int, note: String?, now: Long, source: String): CommandOutcome {
        if (minutes <= 0) return failure("Enter a duration in minutes.")
        val candidate = buildCandidate(state, entityType, entityId) ?: return failure("That task or project is no longer active.")
        return applyLogProgress(state, candidate, minutes, note ?: "", now, source)
    }

    fun helpText(): String = listOf(
        "Here is what you can say or type:",
        "• add task prepare lab report tomorrow at 5pm for 45 minutes in project Thesis high priority",
        "• add task weekly review every Friday 4pm",
        "• complete lab report / move lab report to Friday 3pm / delete task lab report",
        "• worked on lab report for 45 minutes / log 30 minutes on project Thesis",
        "• make lab report high priority / lab report will take 90 minutes",
        "• what should I work on now? / briefing / morning briefing / evening review / weekly review",
        "• what's on my calendar today? / what's due this week? / list tasks",
        "• add project Thesis due 2027-03-30 important",
        "• add goal finish degree by 2027-06-30",
        "• add event Dentist tomorrow 3pm to 4pm",
        "• remember that I prefer deep work in the morning / what do you remember about deep work? / forget <memory>",
        "• add task X in project Alpha, then: complete project Alpha / complete goal <goal>",
        "• council: should I take on another project this month?",
        "• stop talking, help"
    ).joinToString("\n")
}
