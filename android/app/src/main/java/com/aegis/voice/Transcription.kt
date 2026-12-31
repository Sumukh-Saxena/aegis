package com.aegis.voice

import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.URI
import java.net.URL
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

object Transcription {
    const val groqUrl = "https://api.groq.com/openai/v1/audio/transcriptions"
    const val groqModel = "whisper-large-v3-turbo"
    private val retryAt = ConcurrentHashMap<String, Long>()

    fun isEndpoint(value: String) = LlmClient.isValidEndpoint(value) && URI(value).scheme.equals("https", true)

    fun resolveKey(settings: DeviceSettings, secrets: LocalSecrets): String {
        if (!settings.transcriptionReuseGroqKey) return secrets.transcriptionApiKey
        check(settings.transcriptionUrl.trimEnd('/').equals(groqUrl, true) &&
            settings.llmBaseUrl.trimEnd('/').equals("https://api.groq.com/openai/v1", true)) {
            "Groq key reuse requires both endpoints to use Groq."
        }
        return secrets.llmApiKey
    }

    fun reserve(settings: DeviceSettings, now: Long): Boolean {
        check((retryAt[settings.transcriptionUrl] ?: 0L) <= System.currentTimeMillis()) { "Transcription is temporarily rate limited." }
        val today = TimeUtil.millsToLocal(now).toLocalDate().toString()
        if (settings.transcriptionBudgetDate != today) {
            settings.transcriptionBudgetDate = today
            settings.transcriptionRequestsToday = 0
        }
        if (settings.transcriptionRequestsToday >= settings.transcriptionDailyBudget) return false
        settings.transcriptionRequestsToday++
        return true
    }

    fun wav(pcm: ByteArray): ByteArray = ByteBuffer.allocate(44 + pcm.size).order(ByteOrder.LITTLE_ENDIAN)
        .put("RIFF".toByteArray()).putInt(36 + pcm.size).put("WAVEfmt ".toByteArray())
        .putInt(16).putShort(1).putShort(1).putInt(16000).putInt(32000).putShort(2).putShort(16)
        .put("data".toByteArray()).putInt(pcm.size).put(pcm).array()

    internal fun multipart(boundary: String, settings: DeviceSettings, audio: ByteArray): ByteArray {
        val stream = ByteArrayOutputStream()
        fun write(text: String) = stream.write(text.toByteArray(Charsets.UTF_8))
        fun field(name: String, value: String) {
            if (value.isNotBlank()) write("--$boundary\r\nContent-Disposition: form-data; name=\"$name\"\r\n\r\n" + value.trim() + "\r\n")
        }
        field("model", settings.transcriptionModel)
        field("response_format", "json")
        field("language", settings.transcriptionLanguage)
        field("prompt", settings.transcriptionVocabulary)
        write("--$boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"speech.wav\"\r\nContent-Type: audio/wav\r\n\r\n")
        stream.write(audio)
        write("\r\n--$boundary--\r\n")
        return stream.toByteArray()
    }

    fun send(settings: DeviceSettings, key: String, audio: ByteArray, active: (HttpURLConnection?) -> Unit = {}): String {
        val url = settings.transcriptionUrl.trim()
        check(isEndpoint(url) && settings.transcriptionModel.isNotBlank()) { "Set an HTTPS transcription endpoint and model." }
        check((retryAt[url] ?: 0L) <= System.currentTimeMillis()) { "Transcription is temporarily rate limited." }
        val boundary = "Aegis" + UUID.randomUUID().toString().replace("-", "")
        val body = multipart(boundary, settings, audio)
        val connection = URL(url).openConnection(Proxy.NO_PROXY) as HttpURLConnection
        try {
            active(connection)
            connection.requestMethod = "POST"
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 20000
            connection.readTimeout = 20000
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            if (key.isNotBlank()) connection.setRequestProperty("Authorization", "Bearer " + key.trim())
            connection.setFixedLengthStreamingMode(body.size)
            connection.outputStream.use { it.write(body) }
            val status = connection.responseCode
            if (status == 429 || status == 402) {
                val seconds = connection.getHeaderField("Retry-After")?.toLongOrNull() ?: 60
                retryAt[url] = System.currentTimeMillis() + seconds.coerceIn(30, 86400) * 1000
                error("Transcription quota or credit limit reached.")
            }
            check(status == 200) { "Transcription returned HTTP $status." }
            val result = connection.inputStream.bufferedReader().use { reader ->
                val chars = CharArray(65537)
                var used = 0
                while (used < chars.size) {
                    val count = reader.read(chars, used, chars.size - used)
                    if (count < 0) break
                    used += count
                }
                check(used < chars.size) { "Transcription response is too large." }
                String(chars, 0, used)
            }
            return JSONObject(result).optString("text").trim()
        } catch (_: java.io.IOException) {
            error("The transcription endpoint was unreachable or timed out.")
        } finally {
            connection.disconnect()
            body.fill(0)
            active(null)
        }
    }
}
