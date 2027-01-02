package com.aegis.voice

import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URL
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap

/** Shared provider defaults. No paid service is ever enabled automatically. */
object AiProviders {
    const val GROQ_BASE_URL = "https://api.groq.com/openai/v1"
    const val GROQ_REASONING_MODEL = "openai/gpt-oss-120b"
    const val GROQ_LIGHT_MODEL = "openai/gpt-oss-20b"
    const val GROQ_STT_URL = "https://api.groq.com/openai/v1/audio/transcriptions"
    const val GROQ_STT_MODEL = "whisper-large-v3-turbo"
    const val GROQ_TTS_URL = "https://api.groq.com/openai/v1/audio/speech"
    const val GROQ_TTS_MODEL = "canopylabs/orpheus-v1-english"
    const val OLLAMA_BASE_URL = "http://localhost:11434/v1"
    const val OLLAMA_RECOMMENDED_MODEL = "qwen3:4b"

    fun isLoopbackHost(host: String?): Boolean {
        val value = (host ?: "").trim().trim('[', ']').lowercase(Locale.ROOT)
        return value == "localhost" || value == "127.0.0.1" || value == "::1"
    }

    fun isLoopbackUrl(url: String?): Boolean {
        val parsed = runCatching { URI((url ?: "").trim()) }.getOrNull() ?: return false
        if (!parsed.scheme.equals("http", true) && !parsed.scheme.equals("https", true)) return false
        return isLoopbackHost(parsed.host)
    }
}

/**
 * Routes conversational AI through the configured primary provider (for example Groq) and falls
 * back to an explicitly configured local loopback endpoint (for example Ollama) when primary fails.
 * The fallback never receives an API key and never consumes the cloud daily quota.
 */
object AiRouter {
    fun primaryClient(settings: DeviceSettings, secrets: LocalSecrets): LlmClient =
        LlmClient(settings.llmBaseUrl, settings.llmModel, secrets.llmApiKey)

    fun hasFallback(settings: DeviceSettings): Boolean =
        settings.llmFallbackEnabled && settings.llmFallbackBaseUrl.isNotBlank() && settings.llmFallbackModel.isNotBlank()

    internal fun converse(snapshot: AegisState, settings: DeviceSettings, secrets: LocalSecrets, question: String,
        history: List<DialogueMessage>, reserve: () -> Boolean, active: () -> Boolean = { true },
        onStreaming: () -> Unit): DialogueReply {
        val primary = primaryClient(settings, secrets)
        var primaryError: String
        if (primary.isConfigured) {
            try {
                return primary.converse(snapshot, settings, question, history, reserve, active, onStreaming).copy(
                    usedFallback = false, provider = primary.modelName)
            } catch (error: IllegalStateException) {
                check(active()) { "Cancelled." }
                primaryError = error.message ?: "The primary AI provider failed."
            }
        } else {
            primaryError = "No primary AI endpoint and model are configured."
        }

        if (!hasFallback(settings)) error(primaryError)
        check(AiProviders.isLoopbackUrl(settings.llmFallbackBaseUrl)) {
            "$primaryError Local fallback is only allowed on localhost or 127.0.0.1."
        }
        check(OllamaDiscovery.hasInstalledModel(settings.llmFallbackBaseUrl, settings.llmFallbackModel)) {
            "$primaryError Local fallback skipped: the selected Ollama model is unavailable."
        }
        val local = settings.copy()
        local.llmBaseUrl = settings.llmFallbackBaseUrl.trim()
        local.llmModel = settings.llmFallbackModel.trim()
        local.llmNativeTools = false
        local.llmStreaming = false
        local.llmEnabled = true
        local.llmFallbackEnabled = false
        val fallback = LlmClient(local.llmBaseUrl, local.llmModel, "")
        try {
            return fallback.converse(snapshot, local, question, history, { true }, active, onStreaming).copy(
                usedFallback = true,
                provider = fallback.modelName,
                fallbackNotice = "$primaryError Using local model ${fallback.modelName}.")
        } catch (error: IllegalStateException) {
            check(active()) { "Cancelled." }
            error("$primaryError Local fallback failed: ${error.message}")
        }
    }

    internal fun complete(settings: DeviceSettings, secrets: LocalSecrets, systemPrompt: String, userPrompt: String, maxTokens: Int): String {
        val primary = primaryClient(settings, secrets)
        var primaryError: String
        if (primary.isConfigured) {
            try {
                return primary.complete(systemPrompt, userPrompt, maxTokens)
            } catch (error: IllegalStateException) {
                primaryError = error.message ?: "The primary AI provider failed."
            }
        } else primaryError = "No primary AI endpoint and model are configured."

        if (hasFallback(settings)) {
            check(AiProviders.isLoopbackUrl(settings.llmFallbackBaseUrl)) {
                "$primaryError Local fallback is only allowed on localhost or 127.0.0.1."
            }
            try {
                return LlmClient(settings.llmFallbackBaseUrl, settings.llmFallbackModel, "").complete(systemPrompt, userPrompt, maxTokens)
            } catch (error: IllegalStateException) {
                error("$primaryError Local fallback failed: ${error.message}")
            }
        }
        error(primaryError)
    }
}

/** Discovers already-installed local Ollama models. It never downloads or pulls models. */
object OllamaDiscovery {
    fun hasInstalledModel(baseUrl: String, model: String): Boolean =
        runCatching { discoverModels(baseUrl).any { it.equals(model.trim(), true) } }.getOrDefault(false)

    fun discoverModels(baseUrl: String): List<String> {
        val url = baseUrl.trim()
        check(AiProviders.isLoopbackUrl(url)) { "Ollama discovery is only allowed on localhost or 127.0.0.1." }
        val parsed = URI(url)
        val port = if (parsed.port > 0) parsed.port else if (parsed.scheme.equals("https", true)) 443 else 80
        val endpoint = "${parsed.scheme}://${parsed.host}:$port/api/tags"
        val connection = URL(endpoint).openConnection(Proxy.NO_PROXY) as HttpURLConnection
        try {
            connection.requestMethod = "GET"
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 5000
            connection.readTimeout = 5000
            connection.useCaches = false
            connection.setRequestProperty("Accept", "application/json")
            val status = connection.responseCode
            check(status == 200) { "Ollama returned HTTP $status." }
            val text = connection.inputStream.bufferedReader(Charsets.UTF_8).use { reader ->
                val buffer = CharArray(65537)
                val used = StringBuilder()
                while (true) {
                    val count = reader.read(buffer)
                    if (count < 0) break
                    used.append(buffer, 0, count)
                    check(used.length <= 65536) { "Ollama model list is too large." }
                }
                used.toString()
            }
            val root = JSONObject(text)
            val models = root.optJSONArray("models") ?: return emptyList()
            val names = mutableListOf<String>()
            for (i in 0 until models.length()) {
                val item = models.optJSONObject(i) ?: continue
                val capabilities = item.optJSONArray("capabilities")
                if (capabilities != null && (0 until capabilities.length()).none { capabilities.optString(it) == "completion" }) continue
                val name = item.optString("name").ifBlank { item.optString("model") }.trim()
                if (name.isNotEmpty()) names.add(name)
            }
            return names.distinctBy { it.lowercase(Locale.ROOT) }.sortedWith(String.CASE_INSENSITIVE_ORDER)
        } catch (timeout: SocketTimeoutException) {
            error("Could not reach Ollama on this device. Is it running?")
        } catch (io: IOException) {
            error("Could not reach Ollama on this device. Is it running?")
        } finally {
            connection.disconnect()
        }
    }
}

/** Optional cloud text-to-speech (Groq Orpheus). Callers fall back to the native local voice on failure. */
object GroqSpeech {
    const val maxTextLength = 200
    const val maxAudioBytes = 8 * 1024 * 1024
    private val retryAt = ConcurrentHashMap<String, Long>()

    fun resolveKey(secrets: LocalSecrets): String {
        val llm = secrets.llmApiKey.trim()
        return if (llm.isNotEmpty()) llm else secrets.transcriptionApiKey.trim()
    }

    fun isEndpoint(value: String): Boolean = LlmClient.isValidEndpoint(value)

    internal fun finalizeWave(wav: ByteArray): ByteArray {
        val header = ByteBuffer.wrap(wav).order(ByteOrder.LITTLE_ENDIAN)
        var offset = 12
        while (offset <= wav.size - 8) {
            val remaining = wav.size - offset - 8
            var length = header.getInt(offset + 4)
            val data = String(wav, offset, 4, Charsets.US_ASCII) == "data"
            // The streamed PCM size is known once the full response is buffered.
            if (data && length == -1) {
                length = remaining
                header.putInt(offset + 4, length)
            }
            check(length in 0..remaining) { "Invalid cloud voice WAV chunk length." }
            if (data) {
                header.putInt(4, wav.size - 8)
                return wav
            }
            offset += 8 + length + (length and 1)
        }
        error("Cloud voice WAV did not contain audio data.")
    }

    fun synthesize(settings: DeviceSettings, secrets: LocalSecrets, text: String, active: () -> Boolean = { true }): ByteArray {
        val input = text.trim()
        check(input.isNotEmpty()) { "There is nothing to speak." }
        check(input.length <= maxTextLength) { "This reply is too long for Groq voice." }
        val url = settings.ttsBaseUrl.trim()
        check(isEndpoint(url)) { "Enter a valid HTTP or HTTPS cloud voice endpoint." }
        val model = settings.ttsModel.trim()
        check(model.isNotEmpty()) { "Set a cloud voice model in Settings." }
        val voice = settings.ttsVoice.trim().ifEmpty { "autumn" }
        val key = resolveKey(secrets)
        check(key.isNotEmpty()) { "Set a Groq API key in Settings to use cloud voices." }
        check((retryAt[url] ?: 0L) <= System.currentTimeMillis()) { "The cloud voice provider is temporarily rate limited." }
        check(active()) { "Cancelled." }
        val payload = JSONObject().put("model", model).put("input", input)
            .put("voice", voice).put("response_format", "wav").toString()
        val body = payload.toByteArray(Charsets.UTF_8)
        val connection = URL(url).openConnection(Proxy.NO_PROXY) as HttpURLConnection
        try {
            check(active()) { "Cancelled." }
            connection.requestMethod = "POST"
            connection.instanceFollowRedirects = false
            connection.useCaches = false
            connection.connectTimeout = 20000
            connection.readTimeout = 20000
            connection.setRequestProperty("Accept", "audio/wav")
            connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
            connection.setRequestProperty("Authorization", "Bearer $key")
            connection.setRequestProperty("Connection", "close")
            connection.doOutput = true
            connection.setFixedLengthStreamingMode(body.size)
            connection.outputStream.use { it.write(body) }
            val status = connection.responseCode
            if (status == 429 || status == 402) {
                val seconds = connection.getHeaderField("Retry-After")?.toLongOrNull() ?: 60L
                retryAt[url] = System.currentTimeMillis() + seconds.coerceIn(30, 86400) * 1000
                error("Cloud voice quota or rate limit reached.")
            }
            if (status == 400 || status == 403) {
                val requiresTerms = runCatching {
                    connection.errorStream?.bufferedReader()?.use { reader ->
                        val buffer = CharArray(4096)
                        val length = reader.read(buffer)
                        JSONObject(String(buffer, 0, length)).optJSONObject("error")
                            ?.optString("code")?.contains("terms", ignoreCase = true) == true
                    } == true
                }.getOrDefault(false)
                check(!requiresTerms) {
                    "Groq Orpheus requires model terms acceptance (HTTP $status). Open Groq Console > Models, accept the Orpheus terms, then test again."
                }
            }
            if (status == 401 || status == 403) error("Cloud voice access denied (HTTP $status). Check the API key and model permissions.")
            if (status == 408 || status == 504) error("Cloud voice request timed out.")
            check(status == 200) { "Cloud voice returned HTTP $status." }
            val output = ByteArrayOutputStream()
            connection.inputStream.use { stream ->
                val buffer = ByteArray(8192)
                while (true) {
                    check(active()) { "Cancelled." }
                    val read = stream.read(buffer)
                    if (read < 0) break
                    check(output.size() + read <= maxAudioBytes) { "Cloud voice audio was too large." }
                    output.write(buffer, 0, read)
                }
            }
            val wav = output.toByteArray()
            val header = "RIFF"
            check(wav.size >= 44 && String(wav, 0, 4, Charsets.US_ASCII) == header &&
                String(wav, 8, 4, Charsets.US_ASCII) == "WAVE") { "Cloud voice returned an unexpected audio format." }
            return finalizeWave(wav)
        } catch (timeout: SocketTimeoutException) {
            error("Cloud voice request timed out.")
        } catch (io: IOException) {
            check(active()) { "Cancelled." }
            error("Could not reach the cloud voice endpoint.")
        } finally {
            connection.disconnect()
        }
    }
}
