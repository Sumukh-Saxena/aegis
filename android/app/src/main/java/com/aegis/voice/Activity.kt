package com.aegis.voice

/**
 * First-match activity classification. Matching is a case-insensitive substring test against the
 * app name; on Android only the application label is stored, never window titles or message content.
 */
object ActivityClassifier {
    fun normalizeCategory(category: String?): String {
        val c = (category ?: "").trim().lowercase()
        return if (c == "focus" || c == "distraction" || c == "neutral") c else "neutral"
    }

    /** First matching rule wins. */
    fun classify(appOrTitle: String?, rules: List<ActivityRule>?): String {
        val text = (appOrTitle ?: "").lowercase()
        if (text.isEmpty() || rules == null) return "neutral"
        for (rule in rules) {
            val pattern = rule.pattern.trim()
            if (pattern.isEmpty()) continue
            if (text.contains(pattern.lowercase())) return normalizeCategory(rule.category)
        }
        return "neutral"
    }

    fun parseRules(text: String?): MutableList<ActivityRule> {
        val rules = mutableListOf<ActivityRule>()
        for (raw in (text ?: "").replace("\r\n", "\n").split("\n")) {
            val line = raw.trim()
            if (line.isEmpty() || line.startsWith("#")) continue
            var separator = line.indexOf('=')
            if (separator <= 0) separator = line.indexOf(':')
            if (separator <= 0) continue
            val pattern = line.substring(0, separator).trim().lowercase()
            val category = normalizeCategory(line.substring(separator + 1))
            if (pattern.isEmpty()) continue
            rules.add(ActivityRule(pattern, category))
        }
        return rules
    }

    fun formatRules(rules: List<ActivityRule>?): String {
        if (rules == null) return ""
        val builder = StringBuilder()
        for (rule in rules) {
            val pattern = rule.pattern.trim()
            if (pattern.isEmpty()) continue
            if (builder.isNotEmpty()) builder.append("\n")
            builder.append(pattern.lowercase()).append(" = ").append(normalizeCategory(rule.category))
        }
        return builder.toString()
    }
}

class AppUsage {
    var appName: String = ""
    var category: String = "neutral"
    var minutes: Int = 0
}

class ActivitySummary {
    val apps: MutableList<AppUsage> = mutableListOf()
    val deviceMinutes: MutableMap<String, Int> = linkedMapOf()
    var totalMinutes: Int = 0
    var focusMinutes: Int = 0
    var neutralMinutes: Int = 0
    var distractionMinutes: Int = 0
    val distractionRatio: Double
        get() = if (totalMinutes > 0) distractionMinutes.toDouble() / totalMinutes else 0.0
}

object ActivityAnalytics {
    fun summarize(state: AegisState, fromMillis: Long, toMillis: Long): ActivitySummary {
        val summary = ActivitySummary()
        val records = state.activities.filter { !it.deleted && it.startedAt >= fromMillis && it.startedAt <= toMillis && it.minutes > 0 }
        summary.totalMinutes = records.sumOf { it.minutes }
        summary.focusMinutes = records.filter { it.category == "focus" }.sumOf { it.minutes }
        summary.distractionMinutes = records.filter { it.category == "distraction" }.sumOf { it.minutes }
        summary.neutralMinutes = records.filter { it.category != "focus" && it.category != "distraction" }.sumOf { it.minutes }

        val byApp = LinkedHashMap<Pair<String, String>, Int>()
        for (record in records) {
            val app = if (record.appName.isEmpty()) "(unknown)" else record.appName
            val category = if (record.category.isEmpty()) "neutral" else record.category
            val key = app to category
            byApp[key] = (byApp[key] ?: 0) + record.minutes
        }
        summary.apps.addAll(byApp.entries
            .map { entry -> AppUsage().also { it.appName = entry.key.first; it.category = entry.key.second; it.minutes = entry.value } }
            .sortedWith(compareByDescending<AppUsage> { it.minutes }.thenBy { it.appName.lowercase() }))

        for (record in records) {
            val device = if (record.deviceName.isEmpty()) "Unknown device" else record.deviceName
            summary.deviceMinutes[device] = (summary.deviceMinutes[device] ?: 0) + record.minutes
        }
        return summary
    }
}
