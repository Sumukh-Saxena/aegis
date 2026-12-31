package com.aegis.voice

import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.URL

class ConversationMessage {
    var role: String = "user"
    var content: String = ""

    constructor(role: String, content: String) {
        this.role = role
        this.content = content
    }
}

/**
 * Optional OpenAI-compatible chat completions client. Works with a local Ollama / LM Studio server
 * (no API key, no paid dependency) or any compatible hosted endpoint if the user configures one.
 * Disabled by default; nothing is sent anywhere until the user enables it in Settings.
 */
class LlmClient(baseUrl: String?, model: String?, apiKey: String?) {
    private val baseUrl: String = (baseUrl ?: "").trim().trimEnd('/')
    private val model: String = (model ?: "").trim()
    private val apiKey: String = apiKey ?: ""
    var timeoutMs: Int = 45000

    val modelName: String get() = model
    val isConfigured: Boolean get() = baseUrl.isNotEmpty() && model.isNotEmpty()

    fun complete(systemPrompt: String?, userPrompt: String, maxTokens: Int): String {
        val messages = mutableListOf<ConversationMessage>()
        if (!systemPrompt.isNullOrBlank()) messages.add(ConversationMessage("system", systemPrompt))
        messages.add(ConversationMessage("user", userPrompt))
        return chat(messages, maxTokens)
    }

    fun chat(messages: List<ConversationMessage>, maxTokens: Int): String {
        if (!isConfigured) throw IllegalStateException("No LLM endpoint and model are configured.")
        if (!baseUrl.startsWith("http://", true) && !baseUrl.startsWith("https://", true))
            throw IllegalStateException("The LLM base URL must start with http:// or https://.")
        val url = URL(baseUrl + "/chat/completions")
        val messageArray = JSONArray()
        for (message in messages) messageArray.put(JSONObject().put("role", message.role).put("content", message.content))
        val payload = JSONObject()
            .put("model", model)
            .put("messages", messageArray)
            .put("temperature", 0.3)
            .put("max_tokens", Math.max(32, maxTokens))
            .put("stream", false)
        val body = payload.toString().toByteArray(Charsets.UTF_8)
        val connection = url.openConnection(Proxy.NO_PROXY) as HttpURLConnection
        connection.requestMethod = "POST"
        connection.doOutput = true
        connection.useCaches = false
        connection.instanceFollowRedirects = false
        connection.connectTimeout = timeoutMs
        connection.readTimeout = timeoutMs
        connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
        connection.setRequestProperty("Accept", "application/json")
        connection.setRequestProperty("Connection", "close")
        if (apiKey.isNotEmpty()) connection.setRequestProperty("Authorization", "Bearer $apiKey")
        connection.setFixedLengthStreamingMode(body.size)

        val responseText: String
        try {
            connection.outputStream.use { it.write(body) }
            val status = connection.responseCode
            if (status != 200) {
                var detail = "HTTP $status"
                try {
                    val errorBody = connection.errorStream?.use { it.readBytes().toString(Charsets.UTF_8) }
                    if (!errorBody.isNullOrBlank()) detail = trim(errorBody, 240)
                } catch (exception: Exception) { }
                throw IllegalStateException("The LLM request failed: $detail")
            }
            responseText = connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
        } catch (exception: IllegalStateException) {
            throw exception
        } catch (exception: IOException) {
            throw IllegalStateException("The LLM request failed: " + (exception.message ?: exception.javaClass.simpleName))
        } finally {
            connection.disconnect()
        }

        val content = extractContent(responseText)
        if (content.isNullOrBlank()) throw IllegalStateException("The LLM returned an empty or unexpected response.")
        return content.trim()
    }

    private fun extractContent(responseJson: String): String? {
        val root = try { JSONObject(responseJson) } catch (exception: Exception) { return null }
        if (root.has("error") && !root.isNull("error")) {
            val error = root.get("error")
            if (error is JSONObject && error.has("message") && !error.isNull("message")) throw IllegalStateException("The LLM returned an error: " + error.str("message"))
            throw IllegalStateException("The LLM returned an error: $error")
        }
        val choices = root.optJSONArray("choices") ?: return null
        if (choices.length() == 0) return null
        val first = choices.optJSONObject(0) ?: return null
        val message = first.optJSONObject("message")
        if (message != null && message.has("content") && !message.isNull("content")) {
            val content = message.get("content")
            if (content is String) return content
            if (content is JSONArray) {
                val builder = StringBuilder()
                for (i in 0 until content.length()) {
                    val part = content.optJSONObject(i) ?: continue
                    if (part.has("text") && !part.isNull("text")) builder.append(part.str("text"))
                }
                return builder.toString()
            }
        }
        if (first.has("text") && !first.isNull("text")) return first.str("text")
        return null
    }

    private fun trim(value: String?, max: Int): String {
        val clean = (value ?: "").replace("\r", " ").replace("\n", " ").trim()
        return if (clean.length <= max) clean else clean.substring(0, max) + "…"
    }

    fun askAegis(state: AegisState, history: List<ConversationMessage>?, question: String, now: Long, maxTokens: Int): String {
        val messages = mutableListOf<ConversationMessage>()
        messages.add(ConversationMessage("system", buildSystemPrompt(state, now)))
        if (history != null) {
            for (turn in history.filter { it.role == "user" || it.role == "assistant" }.takeLast(8))
                messages.add(ConversationMessage(turn.role, trim(turn.content, 800)))
        }
        messages.add(ConversationMessage("user", question))
        return chat(messages, maxTokens)
    }

    companion object {
        fun buildSystemPrompt(state: AegisState, now: Long): String {
            val builder = StringBuilder()
            builder.append("You are Aegis, a concise, practical personal secretary assistant running locally on the user's device. ")
            builder.append("Today is ").append(TimeUtil.formatDayLong(TimeUtil.millsToLocal(now).toLocalDate())).append(". ")
            val name = state.settings.userName.trim()
            if (name.isNotEmpty()) builder.append("The user's name is ").append(name).append(". ")
            builder.append("Answer in at most 120 words unless the user asks for detail. Be honest about uncertainty. ")
            builder.append("You cannot change tasks, calendar, projects or memories yourself. If the user asks for a change, tell them the exact command to say or type (for example: add task ...; complete ...; move ... to ...; worked on ... for 30 minutes; remember that ...). ")
            builder.append("Use only the local context below as facts about the user; do not invent commitments, memories or events.").append("\n\n")

            val focus = FocusEngine.suggest(state, now)
            val open = StateQuery.openTasks(state)
            builder.append("Local context:\n- Open tasks: ").append(open.size).append("\n")
            for (task in open.sortedByDescending { PriorityEngine.score(state, it, now) }.take(5)) {
                val priority = PriorityEngine.explain(state, task, now)
                builder.append("  • ").append(task.title).append(" (").append(priority.label)
                if (task.dueAt > 0) builder.append(", due ").append(TimeUtil.formatDateTime(task.dueAt))
                val projectTitle = StateQuery.projectTitle(state, task.projectId)
                if (projectTitle.isNotEmpty()) builder.append(", project ").append(projectTitle)
                builder.append(")\n")
            }
            val risks = RiskEngine.detectAll(state, now, 7)
            if (risks.isNotEmpty()) {
                builder.append("- Warnings:\n")
                for (warning in risks.take(3)) builder.append("  • ").append(warning.detail).append("\n")
            }
            if (focus.warnings.isEmpty() && risks.isEmpty()) builder.append("- No urgent warnings.\n")
            val plan = CapacityEngine.buildPlan(state, now, 7)
            builder.append("- Capacity next 7 days: ").append(plan.totalDueMinutes).append(" min due vs ").append(plan.totalAvailableMinutes).append(" min free.\n")
            val memories = state.memories.filter { !it.deleted }
                .sortedWith(compareByDescending<MemoryItem> { it.pinned }.thenByDescending { it.importance })
                .take(12)
            if (memories.isNotEmpty()) {
                builder.append("- Saved long-term memories (user-authored, editable):\n")
                for (memory in memories) builder.append("  • [").append(memory.category).append("] ").append(memory.title).append(": ").append(trimStatic(memory.content, 240)).append("\n")
            }
            val insights = BehaviorEngine.analyze(state, now).take(3)
            if (insights.isNotEmpty()) {
                builder.append("- Recent behavioural patterns:\n")
                for (insight in insights) builder.append("  • ").append(insight.title).append(": ").append(insight.detail).append("\n")
            }
            return builder.toString()
        }

        private fun trimStatic(value: String?, max: Int): String {
            val clean = (value ?: "").replace("\r", " ").replace("\n", " ").trim()
            return if (clean.length <= max) clean else clean.substring(0, max) + "…"
        }
    }
}
