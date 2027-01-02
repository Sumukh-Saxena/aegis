package com.aegis.voice

import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLDecoder
import java.net.URLEncoder
import java.time.Instant
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.Locale

/** Raised when Google Calendar sign-in or event download fails. */
class GoogleCalendarException(message: String, cause: Throwable? = null) : Exception(message, cause)

class GoogleOAuthResult {
    var code: String = ""
    var state: String = ""
    var error: String = ""
}

class GoogleTokenResult {
    var accessToken: String = ""
    var refreshToken: String = ""
    /** Unix epoch milliseconds when the access token expires (0 = unknown). */
    var expiresAt: Long = 0L
}

class GoogleEvent {
    var externalId: String = ""
    var title: String = ""
    var notes: String = ""
    var startAt: Long = 0L
    var endAt: Long = 0L
    var allDay: Boolean = false
    var busy: Boolean = true
    var status: String = ""
}

/**
 * Loopback OAuth redirect receiver. Listens only on 127.0.0.1 on a random free port using a plain
 * ServerSocket, so nothing is exposed beyond localhost. On Android the browser (Custom Tab or the default
 * browser) is redirected to this address after consent; the app can register a custom scheme or use this
 * loopback URI as the OAuth client's redirect URI (Google allows loopback IP redirects for desktop clients).
 */
class LoopbackOAuthListener : AutoCloseable {
    private val listener: ServerSocket
    @Volatile private var closed = false
    val port: Int
    val redirectUri: String

    init {
        listener = ServerSocket()
        listener.reuseAddress = true
        listener.bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0))
        port = listener.localPort
        redirectUri = "http://127.0.0.1:$port/"
    }

    /**
     * Blocks until the browser is redirected back with a code or error, or the timeout elapses.
     * Call this on a background thread. If [expectedState] is non-empty and the returned state differs,
     * the caller must reject the result (CSRF protection).
     */
    fun waitForCode(timeoutMs: Int): GoogleOAuthResult {
        val deadline = System.currentTimeMillis() + Math.max(1000, timeoutMs)
        while (System.currentTimeMillis() < deadline && !closed) {
            val client: Socket = try {
                listener.soTimeout = 250
                listener.accept()
            } catch (exception: SocketTimeoutException) {
                continue
            } catch (exception: IOException) {
                if (closed) break
                continue
            }
            client.use { socket ->
                try {
                    socket.soTimeout = 5000
                    val input = socket.getInputStream()
                    val output = socket.getOutputStream()
                    val requestLine = readRequestLine(input)
                    val target = extractTarget(requestLine)
                    var path = target
                    val question = path.indexOf('?')
                    if (question >= 0) path = path.substring(0, question)
                    if (path.isNotEmpty() && path != "/") {
                        writeHtml(output, 404, "Not found", "This address only receives the Aegis sign-in redirect.")
                        return@use
                    }
                    val query = parseQuery(target)
                    val error = query["error"]
                    if (!error.isNullOrEmpty()) {
                        writeHtml(output, 200, "Aegis sign-in was not completed", "Google returned: " + html(error) + ". You can close this tab.")
                        val failed = GoogleOAuthResult()
                        failed.error = error
                        failed.state = query["state"] ?: ""
                        return failed
                    }
                    val code = query["code"]
                    if (code.isNullOrEmpty()) {
                        writeHtml(output, 400, "Aegis sign-in", "No authorization code was received. You can close this tab.")
                        return@use
                    }
                    writeHtml(output, 200, "Aegis is connected", "Sign-in complete. You can close this tab and return to Aegis.")
                    val result = GoogleOAuthResult()
                    result.code = code
                    result.state = query["state"] ?: ""
                    return result
                } catch (exception: IOException) {
                    // Try the next connection.
                }
            }
        }
        throw GoogleCalendarException("Timed out waiting for the browser sign-in to finish. Try again and complete the consent screen in your browser.")
    }

    private fun readRequestLine(input: java.io.InputStream): String {
        val buffer = java.io.ByteArrayOutputStream()
        while (buffer.size() < 8192) {
            val value = input.read()
            if (value < 0) break
            buffer.write(value)
            if (value == '\n'.code) break
        }
        return String(buffer.toByteArray(), Charsets.US_ASCII)
    }

    private fun extractTarget(requestLine: String): String {
        val parts = requestLine.split(" ")
        return if (parts.size >= 2 && parts[0] == "GET") parts[1] else ""
    }

    private fun parseQuery(target: String): Map<String, String> {
        val values = LinkedHashMap<String, String>()
        val question = target.indexOf('?')
        if (question < 0) return values
        var query = target.substring(question + 1)
        val hash = query.indexOf('#')
        if (hash >= 0) query = query.substring(0, hash)
        for (pair in query.split("&")) {
            if (pair.isEmpty()) continue
            val equals = pair.indexOf('=')
            var key = if (equals >= 0) pair.substring(0, equals) else pair
            var value = if (equals >= 0) pair.substring(equals + 1) else ""
            try {
                key = URLDecoder.decode(key, "UTF-8")
                value = URLDecoder.decode(value, "UTF-8")
            } catch (exception: Exception) { }
            if (!values.containsKey(key)) values[key] = value
        }
        return values
    }

    private fun writeHtml(output: java.io.OutputStream, statusCode: Int, title: String, message: String) {
        val body = ("<!doctype html><html><head><meta charset=\"utf-8\"><title>" + html(title) + "</title>" +
            "<style>body{font-family:Arial,sans-serif;margin:3rem;color:#1c2430}h1{font-size:1.3rem}</style></head>" +
            "<body><h1>" + html(title) + "</h1><p>" + html(message) + "</p></body></html>").toByteArray(Charsets.UTF_8)
        val reason = if (statusCode == 200) "OK" else if (statusCode == 404) "Not Found" else "Bad Request"
        val headers = "HTTP/1.1 $statusCode $reason\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            "Content-Length: ${body.size}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n"
        output.write(headers.toByteArray(Charsets.US_ASCII))
        output.write(body)
        output.flush()
    }

    private fun html(value: String?): String =
        (value ?: "").replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

    override fun close() {
        closed = true
        try { listener.close() } catch (exception: IOException) { }
    }
}

/**
 * Read-only Google Calendar client using OAuth 2.0 installed-app flow and the Calendar API v3 events list.
 * Scope: https://www.googleapis.com/auth/calendar.readonly. No write access is requested.
 */
object GoogleCalendarClient {
    const val AUTH_ENDPOINT = "https://accounts.google.com/o/oauth2/v2/auth"
    const val TOKEN_ENDPOINT = "https://oauth2.googleapis.com/token"
    const val SCOPE = "https://www.googleapis.com/auth/calendar.readonly"
    private const val EVENTS_ENDPOINT = "https://www.googleapis.com/calendar/v3/calendars/"
    private val UTC_FORMAT = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US).withZone(ZoneOffset.UTC)

    fun generateCodeVerifier(): String {
        val bytes = ByteArray(32)
        java.security.SecureRandom().nextBytes(bytes)
        return java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    fun computeCodeChallengeS256(verifier: String): String {
        val digest = java.security.MessageDigest.getInstance("SHA-256")
            .digest(verifier.toByteArray(Charsets.US_ASCII))
        return java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(digest)
    }

    fun buildAuthUrl(clientId: String, redirectUri: String, state: String, codeChallengeS256: String? = null): String {
        if (clientId.isBlank()) throw GoogleCalendarException("Enter your Google OAuth client ID first.")
        var url = AUTH_ENDPOINT +
            "?client_id=" + encode(clientId.trim()) +
            "&redirect_uri=" + encode(redirectUri) +
            "&response_type=code" +
            "&scope=" + encode(SCOPE) +
            "&access_type=offline" +
            "&prompt=consent" +
            "&include_granted_scopes=true" +
            "&state=" + encode(state)
        if (!codeChallengeS256.isNullOrEmpty()) {
            url += "&code_challenge=" + encode(codeChallengeS256) + "&code_challenge_method=S256"
        }
        return url
    }

    private fun encode(value: String): String = URLEncoder.encode(value, "UTF-8").replace("+", "%20")

    fun needsRefresh(secrets: LocalSecrets?, now: Long): Boolean {
        if (secrets == null) return true
        if (secrets.googleAccessToken.isEmpty()) return true
        if (secrets.googleTokenExpiresAt <= 0) return false
        return secrets.googleTokenExpiresAt - now <= 60000
    }

    fun exchangeCode(clientId: String, clientSecret: String, code: String, redirectUri: String, now: Long, codeVerifier: String? = null): GoogleTokenResult {
        val form = linkedMapOf(
            "code" to code,
            "client_id" to clientId.trim(),
            "redirect_uri" to redirectUri,
            "grant_type" to "authorization_code"
        )
        if (clientSecret.isNotEmpty()) form["client_secret"] = clientSecret
        if (!codeVerifier.isNullOrEmpty()) form["code_verifier"] = codeVerifier
        return parseTokenResponse(postForm(TOKEN_ENDPOINT, form), now, "")
    }

    fun refreshAccessToken(clientId: String, clientSecret: String, refreshToken: String, now: Long): GoogleTokenResult {
        if (refreshToken.isBlank()) throw GoogleCalendarException("Google is not connected. Use Connect Google first.")
        val form = linkedMapOf(
            "client_id" to clientId.trim(),
            "client_secret" to clientSecret,
            "refresh_token" to refreshToken,
            "grant_type" to "refresh_token"
        )
        return parseTokenResponse(postForm(TOKEN_ENDPOINT, form), now, refreshToken)
    }

    private fun parseTokenResponse(json: String, now: Long, fallbackRefreshToken: String): GoogleTokenResult {
        val root = try { JSONObject(json) } catch (exception: Exception) { null }
            ?: throw GoogleCalendarException("Google returned an unexpected token response.")
        if (root.has("error") && !root.isNull("error")) {
            var description = root.str("error")
            if (root.has("error_description") && !root.isNull("error_description")) description = description + ": " + root.str("error_description")
            throw GoogleCalendarException("Google sign-in failed ($description).")
        }
        val access = if (root.has("access_token") && !root.isNull("access_token")) root.str("access_token") else ""
        if (access.isEmpty()) throw GoogleCalendarException("Google did not return an access token.")
        var refresh = if (root.has("refresh_token") && !root.isNull("refresh_token")) root.str("refresh_token") else ""
        if (refresh.isEmpty()) refresh = fallbackRefreshToken
        var expiresIn = 3600L
        if (root.has("expires_in") && !root.isNull("expires_in")) {
            val parsed = root.str("expires_in").trim().toLongOrNull()
            if (parsed != null && parsed > 0) expiresIn = parsed
        }
        val result = GoogleTokenResult()
        result.accessToken = access
        result.refreshToken = refresh
        result.expiresAt = now + expiresIn * 1000L
        return result
    }

    private fun postForm(url: String, form: Map<String, String>): String {
        val body = form.entries.joinToString("&") { encode(it.key) + "=" + encode(it.value) }.toByteArray(Charsets.UTF_8)
        val connection = URL(url).openConnection(Proxy.NO_PROXY) as HttpURLConnection
        connection.requestMethod = "POST"
        connection.doOutput = true
        connection.useCaches = false
        connection.instanceFollowRedirects = false
        connection.connectTimeout = 30000
        connection.readTimeout = 30000
        connection.setRequestProperty("Content-Type", "application/x-www-form-urlencoded")
        connection.setRequestProperty("Accept", "application/json")
        connection.setRequestProperty("Connection", "close")
        connection.setFixedLengthStreamingMode(body.size)
        return try {
            connection.outputStream.use { it.write(body) }
            readResponse(connection, "Google token request")
        } catch (exception: GoogleCalendarException) {
            throw exception
        } catch (exception: IOException) {
            throw GoogleCalendarException("Google token request failed: " + (exception.message ?: exception.javaClass.simpleName), exception)
        } finally {
            connection.disconnect()
        }
    }

    /** Downloads events in the given window. Recurring events are expanded by Google (singleEvents=true). */
    fun fetchEvents(accessToken: String, calendarId: String, timeMin: Long, timeMax: Long): List<GoogleEvent> {
        if (accessToken.isBlank()) throw GoogleCalendarException("No Google access token is available.")
        val calendar = if (calendarId.isBlank()) "primary" else calendarId.trim()
        val events = mutableListOf<GoogleEvent>()
        var pageToken = ""
        var pages = 0
        do {
            val url = StringBuilder()
            url.append(EVENTS_ENDPOINT).append(encode(calendar)).append("/events?")
            url.append("singleEvents=true&orderBy=startTime&maxResults=250")
            url.append("&timeMin=").append(encode(UTC_FORMAT.format(Instant.ofEpochMilli(timeMin))))
            url.append("&timeMax=").append(encode(UTC_FORMAT.format(Instant.ofEpochMilli(timeMax))))
            if (pageToken.isNotEmpty()) url.append("&pageToken=").append(encode(pageToken))
            val connection = URL(url.toString()).openConnection(Proxy.NO_PROXY) as HttpURLConnection
            connection.requestMethod = "GET"
            connection.useCaches = false
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 30000
            connection.readTimeout = 30000
            connection.setRequestProperty("Accept", "application/json")
            connection.setRequestProperty("Authorization", "Bearer $accessToken")
            connection.setRequestProperty("Connection", "close")
            val json = try {
                readResponse(connection, "Google Calendar request")
            } catch (exception: GoogleCalendarException) {
                throw exception
            } catch (exception: IOException) {
                throw GoogleCalendarException("Google Calendar request failed: " + (exception.message ?: exception.javaClass.simpleName), exception)
            } finally {
                connection.disconnect()
            }
            val root = try { JSONObject(json) } catch (exception: Exception) { null }
                ?: throw GoogleCalendarException("Google Calendar returned an unexpected response.")
            val items = root.optJSONArray("items")
            if (items != null) {
                for (i in 0 until items.length()) {
                    val parsed = parseEvent(items.optJSONObject(i))
                    if (parsed != null) events.add(parsed)
                }
            }
            pageToken = if (root.has("nextPageToken") && !root.isNull("nextPageToken")) root.str("nextPageToken") else ""
            pages++
        } while (pageToken.isNotEmpty() && pages < 40)
        if (pageToken.isNotEmpty())
            throw GoogleCalendarException("Google Calendar returned an incomplete event list. Reduce the sync window and retry.")
        return events
    }

    /** Parses one Google Calendar API event object. Returns null for cancelled or unusable entries. */
    fun parseEvent(item: JSONObject?): GoogleEvent? {
        if (item == null) return null
        val status = item.str("status")
        if (status.equals("cancelled", true)) return null
        val id = item.str("id")
        if (id.isEmpty()) return null
        val start = item.optJSONObject("start") ?: return null
        val end = item.optJSONObject("end")

        val result = GoogleEvent()
        result.externalId = id
        result.status = if (status.isEmpty()) "confirmed" else status
        result.title = item.str("summary")
        if (result.title.isBlank()) result.title = "(untitled event)"
        var description = item.str("description")
        if (description.length > 1000) description = description.substring(0, 1000)
        result.notes = description

        val startDateTime = start.str("dateTime")
        val startDate = start.str("date")
        if (startDateTime.isNotEmpty()) {
            result.startAt = parseRfc3339(startDateTime)
            val endDateTime = if (end != null) end.str("dateTime") else ""
            result.endAt = if (endDateTime.isNotEmpty()) parseRfc3339(endDateTime) else result.startAt + 30 * 60000L
            result.allDay = false
        } else if (startDate.isNotEmpty()) {
            val startLocal = parseDateOnly(startDate)
            result.startAt = TimeUtil.dayStart(startLocal)
            val endDate = if (end != null) end.str("date") else ""
            var endLocal = if (endDate.isNotEmpty()) parseDateOnly(endDate) else startLocal.plusDays(1)
            if (!endLocal.isAfter(startLocal)) endLocal = startLocal.plusDays(1)
            result.endAt = TimeUtil.dayStart(endLocal)
            result.allDay = true
        } else {
            return null
        }
        if (result.endAt <= result.startAt) result.endAt = result.startAt + 30 * 60000L
        // All-day reminders and transparent ("free") entries do not consume busy capacity.
        val transparency = item.str("transparency")
        result.busy = !result.allDay && !transparency.equals("transparent", true)
        return result
    }

    private fun readResponse(connection: HttpURLConnection, label: String): String {
        val status = connection.responseCode
        if (status in 200..299) {
            return connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
        }
        var detail = "HTTP $status"
        try {
            val body = connection.errorStream?.use { it.readBytes().toString(Charsets.UTF_8) }
            if (!body.isNullOrBlank()) {
                val apiMessage = extractGoogleError(body)
                if (apiMessage.isNotBlank()) detail = apiMessage
            }
        } catch (exception: Exception) { }
        if (status == 401)
            throw GoogleCalendarException("$label was not authorised (HTTP 401). Reconnect Google in Settings if the token was revoked or expired. $detail")
        throw GoogleCalendarException("$label failed: $detail")
    }

    private fun extractGoogleError(body: String): String {
        return try {
            val root = JSONObject(body)
            if (!root.has("error") || root.isNull("error")) return ""
            val error = root.get("error")
            if (error is JSONObject) error.str("message") else error.toString()
        } catch (exception: Exception) {
            ""
        }
    }

    fun parseRfc3339(value: String): Long {
        return try {
            OffsetDateTime.parse(value.trim()).toInstant().toEpochMilli()
        } catch (exception: Exception) {
            throw GoogleCalendarException("Unrecognised event time from Google: $value", exception)
        }
    }

    private fun parseDateOnly(value: String): LocalDate {
        return try {
            LocalDate.parse(value.trim())
        } catch (exception: Exception) {
            throw GoogleCalendarException("Unrecognised all-day date from Google: $value", exception)
        }
    }
}

/**
 * Merges downloaded Google events into the shared state. Events are matched by calendar + external id, so
 * repeated syncs are idempotent; Google events that disappeared from the fetched window are tombstoned.
 * Manual events and events from other sources are never touched.
 */
object GoogleCalendarSync {
    const val SOURCE_NAME = "google"

    fun apply(state: AegisState?, fetched: List<GoogleEvent>?, calendarId: String?, now: Long, windowStart: Long, windowEnd: Long): Int {
        if (state == null) return 0
        val calendar = if (calendarId.isNullOrBlank()) "primary" else calendarId.trim()
        val list = fetched ?: emptyList()
        val seen = HashSet<String>()
        var changed = 0

        for (remote in list) {
            if (remote.externalId.isEmpty()) continue
            seen.add(remote.externalId)
            val existing = state.events.firstOrNull { it.source == SOURCE_NAME && it.calendarId == calendar && it.externalId == remote.externalId }
            if (existing == null) {
                val created = CalendarEvent()
                created.source = SOURCE_NAME
                created.calendarId = calendar
                created.externalId = remote.externalId
                created.title = remote.title
                created.notes = remote.notes
                created.startAt = remote.startAt
                created.endAt = remote.endAt
                created.allDay = remote.allDay
                created.busy = remote.busy
                created.createdAt = now
                created.updatedAt = now
                state.events.add(created)
                changed++
                continue
            }
            val modified = existing.deleted ||
                existing.title != remote.title ||
                existing.notes != remote.notes ||
                existing.startAt != remote.startAt ||
                existing.endAt != remote.endAt ||
                existing.allDay != remote.allDay ||
                existing.busy != remote.busy
            if (!modified) continue
            existing.deleted = false
            existing.title = remote.title
            existing.notes = remote.notes
            existing.startAt = remote.startAt
            existing.endAt = remote.endAt
            existing.allDay = remote.allDay
            existing.busy = remote.busy
            existing.updatedAt = now
            changed++
        }

        // Tombstone Google events in this calendar/window that Google no longer reports (deleted or moved out).
        for (existing in state.events) {
            if (existing.deleted || existing.source != SOURCE_NAME || existing.calendarId != calendar) continue
            if (seen.contains(existing.externalId)) continue
            if (existing.startAt < windowStart || existing.startAt > windowEnd) continue
            existing.deleted = true
            existing.updatedAt = now
            changed++
        }
        return changed
    }
}
