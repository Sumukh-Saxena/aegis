package com.aegis.voice

class ImportedTask {
    var title: String = ""
    var notes: String = ""
    var estimateMinutes: Int = 0
    var dueAt: Long = 0L
    var importance: Int = 3
    var completed: Boolean = false
    var lineNumber: Int = 0
}

class ImportResult {
    var projectTitle: String = "Imported plan"
    var projectDeadline: Long = 0L
    val tasks: MutableList<ImportedTask> = mutableListOf()
    val warnings: MutableList<String> = mutableListOf()
}

class ImportApplicationResult {
    var projectId: String = ""
    var projectTitle: String = ""
    var createdProject: Boolean = false
    var tasksAdded: Int = 0
    var completedTasks: Int = 0
    var skippedDuplicates: Int = 0
}

/**
 * Parses Markdown checklists, bullet/numbered lists and roadmap-style headings into a project with tasks.
 * Recognised hints inside a line: [ ] / [x], (90 min), [2h], - 45 minutes, due 2027-01-10, by Friday,
 * (high priority), !urgent. Headings starting with Week/Phase/Module/Milestone/Sprint become sections
 * recorded in task notes.
 */
object ImportParser {
    private val HEADING_REGEX = Regex("""^(?<hashes>#{1,6})\s+(?<text>.+?)\s*#*$""")
    private val CHECKBOX_REGEX = Regex("""^(?:[-*+]|\d+[.)])\s+\[(?<mark>[ xX])\]\s+(?<body>.+)$""")
    private val LIST_REGEX = Regex("""^(?:[-*+]|\d+[.)])\s+(?<body>.+)$""")
    private val SECTION_LIKE_REGEX = Regex("""^(?:week|phase|module|milestone|sprint|stage|part|unit)\s+\d+\b.{0,80}$""", RegexOption.IGNORE_CASE)
    private const val DURATION = """(?:an?|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?"""
    private val DURATION_IN_BRACKETS = Regex("""[\(\[]\s*(?:~|about\s+|approx\.?\s+)?(?<d>$DURATION)\s*[\)\]]""", RegexOption.IGNORE_CASE)
    private val DURATION_AFTER_DASH = Regex("""\s+[-–—|]\s+(?<d>$DURATION)\s*$""", RegexOption.IGNORE_CASE)
    private val PRIORITY_PAREN = Regex("""\s*\(\s*(?<p>high|medium|low|urgent|critical)\s+priority\s*\)""", RegexOption.IGNORE_CASE)
    private val PRIORITY_BANG = Regex("""\s*!(?<p>high|medium|low|urgent|critical)\b""", RegexOption.IGNORE_CASE)
    private val DUE_IN_PARENS = Regex("""[\(\[]\s*(?<d>(?:due|by)\s+[^\)\]]+?)\s*[\)\]]""", RegexOption.IGNORE_CASE)

    fun parse(text: String?, now: Long): ImportResult {
        val result = ImportResult()
        val lines = (text ?: "").replace("\r\n", "\n").replace('\r', '\n').split("\n")
        var projectTitle = ""
        var currentSection = ""
        var lineNumber = 0

        for (rawLine in lines) {
            lineNumber++
            val line = rawLine.trim()
            if (line.isEmpty()) continue
            if (line.startsWith("```")) continue

            val heading = HEADING_REGEX.matchEntire(line)
            if (heading != null) {
                val headingText = cleanInline(heading.groups["text"]!!.value)
                if (projectTitle.isEmpty()) {
                    val parsed = DateParser.extractTrailingDate(headingText, now, 18 * 60)
                    if (parsed != null && parsed.remaining.trim().isNotEmpty()) {
                        projectTitle = parsed.remaining.trim()
                        result.projectDeadline = parsed.millis
                    } else {
                        projectTitle = headingText
                    }
                } else {
                    currentSection = headingText
                }
                continue
            }

            val checkbox = CHECKBOX_REGEX.matchEntire(line)
            val list = if (checkbox != null) null else LIST_REGEX.matchEntire(line)
            if (checkbox != null || list != null) {
                val completed = checkbox != null && checkbox.groups["mark"]!!.value.trim().lowercase() == "x"
                val body = if (checkbox != null) checkbox.groups["body"]!!.value else list!!.groups["body"]!!.value
                val task = parseTaskLine(body, currentSection, now, lineNumber)
                if (task == null) {
                    result.warnings.add("Line " + lineNumber + ": could not read a task title; skipped.")
                    continue
                }
                task.completed = completed
                result.tasks.add(task)
                continue
            }

            if (SECTION_LIKE_REGEX.matches(line)) {
                currentSection = cleanInline(line)
                continue
            }
            // Plain paragraph lines are treated as description text, not tasks.
        }

        result.projectTitle = if (projectTitle.isNotEmpty()) projectTitle else "Imported plan"
        if (result.tasks.isEmpty())
            result.warnings.add("No checklist, bullet or numbered items were found. Use lines like: - [ ] Read chapter 1 (45 min) due 2027-01-10")
        return result
    }

    private fun cleanInline(value: String?): String {
        val text = (value ?: "").replace("**", "").replace("__", "").replace("`", "")
        return Regex("\\s+").replace(text, " ").trim()
    }

    private fun parseTaskLine(body: String, section: String, now: Long, lineNumber: Int): ImportedTask? {
        var text = cleanInline(body)
        if (text.isEmpty()) return null
        var estimate = 0
        var importance = 3
        var dueAt = 0L

        var priority = PRIORITY_PAREN.find(text)
        if (priority == null) priority = PRIORITY_BANG.find(text)
        if (priority != null) {
            val word = priority.groups["p"]!!.value.lowercase()
            importance = if (word == "urgent" || word == "critical") 5 else if (word == "high") 4 else if (word == "low") 2 else 3
            text = (text.substring(0, priority.range.first) + " " + text.substring(priority.range.last + 1)).trim()
        }

        val duration = DURATION_IN_BRACKETS.find(text)
        if (duration != null) {
            val minutes = DateParser.tryParseDuration(duration.groups["d"]!!.value)
            if (minutes != null) {
                estimate = minutes
                text = (text.substring(0, duration.range.first) + " " + text.substring(duration.range.last + 1)).trim()
            }
        }
        // The due date is extracted before the trailing "- 45 minutes" duration so that both styles work:
        // "Watch lecture 1 - 45 minutes due Friday" and "Read chapter 1 - 45 minutes".
        text = DUE_IN_PARENS.replace(text) { " " + it.groups["d"]!!.value + " " }
        text = Regex("\\s+").replace(text, " ").trim()
        val parsedDue = DateParser.extractTrailingDate(text, now, 18 * 60)
        if (parsedDue != null) {
            dueAt = parsedDue.millis
            text = parsedDue.remaining
        }

        val dashDuration = DURATION_AFTER_DASH.find(text)
        if (dashDuration != null && estimate == 0) {
            val minutes = DateParser.tryParseDuration(dashDuration.groups["d"]!!.value)
            if (minutes != null) {
                estimate = minutes
                text = text.substring(0, dashDuration.range.first).trim()
            }
        }

        text = text.trim().trimEnd('-', '–', '—', ':', '|', ',').trim()
        if (text.isEmpty()) return null
        if (text.length > 1 && (text[0] == '(' || text[0] == '[') && (text[text.length - 1] == ')' || text[text.length - 1] == ']'))
            text = text.substring(1, text.length - 1).trim()
        if (text.isEmpty()) return null

        val task = ImportedTask()
        task.title = text
        task.estimateMinutes = estimate
        task.dueAt = dueAt
        task.importance = importance
        task.notes = if (section.isNotEmpty()) "Section: $section" else ""
        task.lineNumber = lineNumber
        return task
    }

    fun apply(state: AegisState, result: ImportResult, now: Long, source: String): ImportApplicationResult {
        val applied = ImportApplicationResult()
        val projectTitle = if (result.projectTitle.isBlank()) "Imported plan" else result.projectTitle.trim()
        var project = state.findProjectByTitle(projectTitle)
        if (project == null) {
            project = ProjectItem()
            project.title = projectTitle
            project.deadline = result.projectDeadline
            project.status = "active"
            project.importance = 3
            project.createdAt = now
            project.updatedAt = now
            state.projects.add(project)
            applied.createdProject = true
        } else if (result.projectDeadline > 0 && project.deadline == 0L) {
            project.deadline = result.projectDeadline
            project.updatedAt = now
        }
        applied.projectId = project.id
        applied.projectTitle = project.title

        for (imported in result.tasks) {
            val duplicate = state.tasks.any { !it.deleted && it.projectId == project.id && it.title.equals(imported.title, true) }
            if (duplicate) {
                applied.skippedDuplicates++
                continue
            }
            val task = TaskItem()
            task.title = imported.title
            task.notes = imported.notes
            task.projectId = project.id
            task.importance = StateQuery.clampImportance(imported.importance)
            task.estimateMinutes = Math.max(0, imported.estimateMinutes)
            task.dueAt = imported.dueAt
            task.status = if (imported.completed) "done" else "open"
            task.completedAt = if (imported.completed) now else 0L
            task.source = if (source.isEmpty()) "import" else source
            task.createdAt = now
            task.updatedAt = now
            state.tasks.add(task)
            applied.tasksAdded++
            if (imported.completed) applied.completedTasks++
        }
        return applied
    }
}
