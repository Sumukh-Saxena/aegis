package com.aegis.voice

import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URL
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.concurrent.ConcurrentHashMap

class LlmClient(baseUrl: String?, model: String?, apiKey: String?) {
    private val baseUrl = baseUrl.orEmpty().trim().trimEnd('/')
    private val model = model.orEmpty().trim()
    private val apiKey = apiKey.orEmpty().trim()
    var timeoutMs = 15000

    val modelName: String get() = model
    val isConfigured: Boolean get() = baseUrl.isNotEmpty() && model.isNotEmpty()

    fun complete(systemPrompt: String, userPrompt: String, maxTokens: Int): String {
        check(isConfigured) { "Set an AI endpoint and model in Settings." }
        val messages = JSONArray()
            .put(JSONObject().put("role", "system").put("content", systemPrompt))
            .put(JSONObject().put("role", "user").put("content", userPrompt))
        val payload = JSONObject().put("model", model).put("messages", messages)
            .put("stream", false).also { setCompletionBudget(it, maxTokens) }
        val first = request("/chat/completions", payload.toString()).optJSONArray("choices")?.optJSONObject(0)
        val content = first?.optJSONObject("message")?.opt("content")
        val reply = when (content) {
            is String -> content
            is JSONArray -> (0 until content.length()).joinToString("") { content.optJSONObject(it)?.optString("text").orEmpty() }
            else -> first?.optString("text").orEmpty()
        }
        check(reply.isNotBlank()) { "The AI provider returned no reply." }
        return reply.trim()
    }

    internal fun converse(snapshot: AegisState, settings: DeviceSettings, question: String,
        history: List<DialogueMessage>, reserve: () -> Boolean, active: () -> Boolean, onStreaming: () -> Unit): DialogueReply {
        var nativeTools = settings.llmNativeTools
        val now = TimeUtil.now()
        val messages = JSONArray()
        fun message(role: String, content: String) = JSONObject().put("role", role).put("content", content)
        messages.put(message("system", DialogueTools.prompt(settings, now, nativeTools) + "\nLocal time: " + TimeUtil.formatDateTime(now)))
        if (!settings.llmMinimalContext && settings.llmShareHistory)
            history.forEach { messages.put(message(it.role, it.text.take(700))) }
        messages.put(message("user", question))
        val executed = mutableListOf<String>()
        var proposal: ParsedCommand? = null
        repeat(5) { round ->
            check(active()) { "Cancelled." }
            check(reserve()) { "The daily AI request limit has been reached." }
            check(active()) { "Cancelled." }
            val stream = settings.llmStreaming && !nativeTools
            val payload = JSONObject().put("model", model).put("messages", messages).put("stream", stream).also { setCompletionBudget(it, 500) }
            if (nativeTools) payload.put("tools", DialogueTools.definitions())
            val result = try {
                request("/chat/completions", payload.toString(), if (stream) onStreaming else null, active)
            } catch (failure: IllegalStateException) {
                val detail = failure.message.orEmpty()
                if (round != 0 || !nativeTools || !(detail.startsWith("HTTP 400:") || detail.startsWith("HTTP 422:"))) throw failure
                nativeTools = false
                messages.put(0, message("system", DialogueTools.prompt(settings, now, false)))
                return@repeat
            }
            val response = result
                .optJSONArray("choices")?.optJSONObject(0)?.optJSONObject("message")
            val reply = (response?.opt("content") as? String).orEmpty().trim()
            val calls = if (nativeTools) response?.optJSONArray("tool_calls") else {
                val json = unwrap(reply)
                if (!json.startsWith("{")) null else JSONObject(json).optJSONArray("tool_calls")
                    ?.takeIf { it.length() > 0 } ?: error("The model returned an invalid tool request.")
            }
            if (calls == null || calls.length() == 0) {
                check(reply.isNotEmpty()) { "The AI provider returned no reply." }
                return DialogueReply(reply, executed.joinToString(), proposal)
            }
            check(calls.length() <= 5 && round < 4) { "The conversation exceeded its local tool limit." }
            val parsed = (0 until calls.length()).map { index ->
                val item = calls.optJSONObject(index)
                val data = if (nativeTools) item?.optJSONObject("function") else item
                val args = data?.opt("arguments")
                val objectArgs = if (nativeTools && args is String) runCatching { JSONObject(args) }.getOrNull()
                    else args as? JSONObject
                val call = DialogueCall(data?.optString("name").orEmpty(), objectArgs, item?.optString("id").orEmpty())
                check(DialogueTools.valid(call) && (!nativeTools || call.id.isNotBlank())) {
                    "The model requested an invalid or unsupported Aegis tool."
                }
                call
            }
            val assistant = message("assistant", reply)
            if (nativeTools) assistant.put("tool_calls", calls)
            messages.put(assistant)
            for (call in parsed) {
                check(active()) { "Cancelled." }
                val data = if (DialogueTools.isWrite(call.name)) {
                    if (proposal != null) "Another change is already awaiting confirmation. This change was not applied."
                    else {
                        proposal = DialogueTools.proposal(call, now)
                        if (proposal == null) "Invalid change details. Nothing was applied."
                        else "Proposed for local confirmation. Nothing has been applied."
                    }
                } else DialogueTools.read(snapshot, settings, call, now)
                executed += call.name
                if (nativeTools) messages.put(message("tool", data).put("tool_call_id", call.id))
                else messages.put(message("user", JSONObject().put("local_tool_result", call.name).put("data", data).toString()))
            }
        }
        error("The conversation exceeded its local tool limit.")
    }

    private fun unwrap(text: String): String {
        val fence = "```"
        val line = text.indexOf('\n')
        return if (line >= 0 && text.startsWith(fence) && text.endsWith(fence) && text.length > line + 4)
            text.substring(line + 1, text.length - 3).trim() else text
    }

    fun discoverModels(): List<String> {
        val models = request("/models", null).optJSONArray("data")
            ?: error("This endpoint did not return an OpenAI-compatible model list.")
        return (0 until models.length()).mapNotNull { models.optJSONObject(it)?.opt("id") as? String }
            .filter { it.isNotBlank() }.distinct().sorted()
    }

    private val isGroq get() = baseUrl.equals(AiProviders.GROQ_BASE_URL, true)

    private fun setCompletionBudget(payload: JSONObject, maxTokens: Int) {
        val reasoning = isGroq && model.startsWith("openai/gpt-oss-")
        payload.put(if (isGroq) "max_completion_tokens" else "max_tokens", if (reasoning) maxOf(256, maxTokens) else maxTokens)
        if (reasoning) payload.put("reasoning_effort", "low")
    }

    fun testConnection() {
        check(!isGroq || model in discoverModels()) {
            "Groq authentication succeeded. Choose a model from Discover models."
        }
        complete("This is a connection test.", "Reply with OK.", 32)
    }

    private fun request(path: String, payload: String?, onStreaming: (() -> Unit)? = null,
        active: () -> Boolean = { true }): JSONObject {
        check(isValidEndpoint(baseUrl)) { "Enter a valid HTTP or HTTPS AI base URL." }
        val blockedUntil = quotaUntil[baseUrl] ?: 0L
        check(blockedUntil <= System.currentTimeMillis()) {
            "The AI provider is rate limited. Try again after " + TimeUtil.formatDateTime(blockedUntil) + "."
        }
        val connection = URL(baseUrl + path).openConnection(Proxy.NO_PROXY) as HttpURLConnection
        connection.requestMethod = if (payload == null) "GET" else "POST"
        connection.useCaches = false
        connection.instanceFollowRedirects = false
        connection.connectTimeout = timeoutMs
        connection.readTimeout = timeoutMs
        connection.setRequestProperty("Accept", "application/json")
        connection.setRequestProperty("Connection", "close")
        if (apiKey.isNotEmpty()) connection.setRequestProperty("Authorization", "Bearer $apiKey")
        val started = System.nanoTime()
        try {
            check(active()) { "Cancelled." }
            if (payload != null) {
                val body = payload.toByteArray(Charsets.UTF_8)
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                connection.setFixedLengthStreamingMode(body.size)
                connection.outputStream.use { it.write(body) }
            }
            val status = connection.responseCode
            if (status != 200) throw httpError(status, connection.getHeaderField("Retry-After"))
            if (onStreaming != null && connection.contentType.orEmpty().contains("text/event-stream")) {
                val result = StringBuilder()
                connection.inputStream.bufferedReader(Charsets.UTF_8).use { reader ->
                    while (true) {
                        check(active()) { "Cancelled." }
                        check((System.nanoTime() - started) / 1000000 <= timeoutMs) { "The AI request timed out." }
                        val line = reader.readLine() ?: break
                        if (!line.startsWith("data:")) continue
                        val data = line.substring(5).trim()
                        if (data == "[DONE]") break
                        val chunk = JSONObject(data).optJSONArray("choices")?.optJSONObject(0)?.optJSONObject("delta")
                        val piece = (chunk?.opt("content") as? String).orEmpty()
                        if (piece.isEmpty()) continue
                        if (result.isEmpty()) onStreaming()
                        check(result.length + piece.length <= 32768) { "The AI response was too large." }
                        result.append(piece)
                    }
                }
                return JSONObject().put("choices", JSONArray().put(JSONObject().put("message",
                    JSONObject().put("content", result.toString()))))
            }
            val text = connection.inputStream.bufferedReader(Charsets.UTF_8).use { reader ->
                val buffer = CharArray(4096)
                val result = StringBuilder()
                while (true) {
                    check(active()) { "Cancelled." }
                    val count = reader.read(buffer)
                    if (count < 0) break
                    check((System.nanoTime() - started) / 1000000 <= timeoutMs) { "The AI request timed out." }
                    check(result.length + count <= 4 * 1024 * 1024) { "The AI response was too large." }
                    result.append(buffer, 0, count)
                }
                result.toString()
            }
            val root = runCatching { JSONObject(text) }.getOrNull()
            check(root != null && root.isNull("error")) { "The AI provider returned an unexpected response." }
            return root
        } catch (_: SocketTimeoutException) {
            error("The AI request timed out.")
        } catch (failure: IOException) {
            val detail = when (failure) {
                is java.net.UnknownHostException -> "DNS could not resolve the provider hostname."
                is javax.net.ssl.SSLHandshakeException -> "TLS handshake failed. Check certificates and the system clock."
                is javax.net.ssl.SSLException -> "The secure connection failed."
                is java.net.ConnectException -> "Connection refused or unreachable."
                else -> "The connection closed before the reply arrived."
            }
            error("${URI(baseUrl).host}: $detail")
        } finally {
            connection.disconnect()
        }
    }

    private fun httpError(status: Int, retryAfter: String?): IllegalStateException {
        val message = when (status) {
            429, 402 -> {
                val seconds = retryAfter?.toLongOrNull() ?: runCatching {
                    (ZonedDateTime.parse(retryAfter, DateTimeFormatter.RFC_1123_DATE_TIME)
                        .toInstant().toEpochMilli() - System.currentTimeMillis()) / 1000
                }.getOrDefault(60)
                quotaUntil[baseUrl] = System.currentTimeMillis() + seconds.coerceIn(30, 86400) * 1000
                "The AI provider reported a quota, rate limit, or credit limit (HTTP $status)."
            }
            401 -> "HTTP 401: API key missing or rejected."
            403 -> "HTTP 403: API key or organization lacks access."
            404 -> "HTTP 404: Endpoint or model not found. Verify the base URL and discover available models."
            400, 422 -> "HTTP $status: Provider rejected the request. Check model compatibility and disable native tools if unsupported."
            408, 504 -> "The AI request timed out at the provider."
            else -> "The AI provider returned HTTP $status. Check the base URL and model."
        }
        return IllegalStateException(message)
    }

    companion object {
        private val quotaUntil = ConcurrentHashMap<String, Long>()

        fun isValidEndpoint(baseUrl: String): Boolean {
            val url = runCatching { URI(baseUrl) }.getOrNull() ?: return false
            return (url.scheme.equals("http", true) || url.scheme.equals("https", true)) &&
                !url.host.isNullOrEmpty() && url.userInfo == null && url.query == null && url.fragment == null
        }
    }
}

internal data class DialogueMessage(val role: String, val text: String)
internal data class DialogueReply(val text: String, val tools: String, val proposal: ParsedCommand? = null,
    val usedFallback: Boolean = false, val provider: String = "", val fallbackNotice: String = "")
