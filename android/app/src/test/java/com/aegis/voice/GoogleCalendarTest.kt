package com.aegis.voice

import org.json.JSONObject
import org.junit.Test
import com.aegis.voice.TestSupport.DAY
import com.aegis.voice.TestSupport.assertEqual
import com.aegis.voice.TestSupport.assertThrows
import com.aegis.voice.TestSupport.assertTrue
import com.aegis.voice.TestSupport.local
import com.aegis.voice.TestSupport.newState
import com.aegis.voice.TestSupport.testNow
import java.net.Socket
import java.time.Instant
import java.time.LocalDate

/** Tests for Google Calendar parsing, OAuth URL building, loopback redirect receiver and idempotent event merge. */
class GoogleCalendarTest {

    @Test
    fun conversationalWeekAndFollowUpUseLocalRecordsAndSyncStatus() {
        val state = AegisState()
        val ask = ConversationSession()
        val now = Instant.parse("2027-01-12T12:00:00Z").toEpochMilli()
        val range = ask.parse("What's on my calendar next week?", now)
        assertEqual("schedule-range", range.range, "next week parsed")
        state.events.add(CalendarEvent().apply {
            title = "Range fixture event"; startAt = range.startAt + 3600000; endAt = range.startAt + 7200000
        })
        state.tasks.add(TaskItem().apply { title = "Range fixture deadline"; dueAt = range.startAt + 10800000 })
        val device = DeviceSettings().apply { lastGoogleSyncError = "fixture failure" }
        val reply = ask.execute(state, range, now, "test", device).message
        assertTrue(reply.contains("Range fixture event") && reply.contains("Range fixture deadline") && reply.contains("sync failed"), "grounded reply")
        assertEqual("schedule-range", ask.parse("What about next month?", now).range, "follow-up parsed")
    }

    @Test
    fun independentCalendarImportsMergeOnce() {
        val local = AegisState()
        val peer = AegisState()
        val localEvent = CalendarEvent().apply {
            source = "google"; calendarId = "primary"; externalId = "fixture"
            title = "Earlier meeting"; startAt = 1000; endAt = 2000; updatedAt = 100
        }
        val peerEvent = CalendarEvent().apply {
            source = "google"; calendarId = "primary"; externalId = "fixture"
            title = "Updated meeting"; startAt = 2000; endAt = 3000; updatedAt = 200
        }
        local.events.add(localEvent)
        peer.events.add(peerEvent)
        StateMerger.merge(local, peer)
        assertEqual(localEvent.id, local.events.single().id, "local event ID survives")
        assertEqual("Updated meeting", local.events.single().title, "newest event wins")
        assertTrue(peerEvent.id != local.events.single().id, "peer event ID remains unchanged")
    }


    @Test
    fun parseRfc3339AndEventFields() {
        assertEqual(Instant.parse("2027-01-15T09:30:00Z").toEpochMilli(), GoogleCalendarClient.parseRfc3339("2027-01-15T09:30:00Z"), "rfc3339 UTC")
        assertEqual(Instant.parse("2027-01-15T04:00:00Z").toEpochMilli(), GoogleCalendarClient.parseRfc3339("2027-01-15T09:30:00+05:30"), "rfc3339 offset")
        assertThrows<GoogleCalendarException>("rfc3339 invalid rejected") { GoogleCalendarClient.parseRfc3339("not a time") }

        val timedJson = JSONObject(
            "{\"id\":\"evt1\",\"status\":\"confirmed\",\"summary\":\"Dentist\",\"description\":\"Bring form\"," +
                "\"start\":{\"dateTime\":\"2027-01-15T09:30:00+05:30\"},\"end\":{\"dateTime\":\"2027-01-15T10:30:00+05:30\"}}"
        )
        val timed = GoogleCalendarClient.parseEvent(timedJson)
        assertTrue(timed != null, "timed event parsed")
        assertEqual("evt1", timed!!.externalId, "timed id")
        assertEqual("Dentist", timed.title, "timed title")
        assertEqual("Bring form", timed.notes, "timed notes")
        assertEqual(GoogleCalendarClient.parseRfc3339("2027-01-15T09:30:00+05:30"), timed.startAt, "timed start")
        assertEqual(GoogleCalendarClient.parseRfc3339("2027-01-15T10:30:00+05:30"), timed.endAt, "timed end")
        assertTrue(!timed.allDay && timed.busy, "timed event is busy")
        assertEqual("confirmed", timed.status, "timed status")

        val longNotes = "x".repeat(1500)
        val longJson = JSONObject(
            "{\"id\":\"evt-long\",\"summary\":\"\",\"description\":\"$longNotes\",\"transparency\":\"transparent\"," +
                "\"start\":{\"dateTime\":\"2027-01-15T09:30:00Z\"}}"
        )
        val longEvent = GoogleCalendarClient.parseEvent(longJson)!!
        assertEqual("(untitled event)", longEvent.title, "missing summary gets placeholder")
        assertEqual(1000, longEvent.notes.length, "long description truncated")
        assertTrue(!longEvent.busy, "transparent event is not busy")
        assertEqual(longEvent.startAt + 30 * 60000L, longEvent.endAt, "missing end defaults to 30 minutes")

        val allDayJson = JSONObject("{\"id\":\"evt-all\",\"summary\":\"Conference\",\"start\":{\"date\":\"2027-02-01\"},\"end\":{\"date\":\"2027-02-02\"}}")
        val allDay = GoogleCalendarClient.parseEvent(allDayJson)!!
        assertTrue(allDay.allDay && !allDay.busy, "all-day event is not busy")
        assertEqual(TimeUtil.dayStart(LocalDate.of(2027, 2, 1)), allDay.startAt, "all-day start")
        assertEqual(TimeUtil.dayStart(LocalDate.of(2027, 2, 2)), allDay.endAt, "all-day end")

        val sameDayJson = JSONObject("{\"id\":\"evt-same\",\"summary\":\"One day\",\"start\":{\"date\":\"2027-02-01\"},\"end\":{\"date\":\"2027-02-01\"}}")
        val sameDay = GoogleCalendarClient.parseEvent(sameDayJson)!!
        assertEqual(TimeUtil.dayStart(LocalDate.of(2027, 2, 2)), sameDay.endAt, "all-day end never precedes start")

        assertTrue(GoogleCalendarClient.parseEvent(JSONObject("{\"id\":\"c1\",\"status\":\"cancelled\",\"start\":{\"date\":\"2027-02-01\"}}")) == null, "cancelled event ignored")
        assertTrue(GoogleCalendarClient.parseEvent(JSONObject("{\"status\":\"confirmed\",\"start\":{\"date\":\"2027-02-01\"}}")) == null, "event without id ignored")
        assertTrue(GoogleCalendarClient.parseEvent(JSONObject("{\"id\":\"nostart\",\"summary\":\"x\"}")) == null, "event without start ignored")
        assertTrue(GoogleCalendarClient.parseEvent(null) == null, "null event ignored")
    }

    @Test
    fun oauthUrlAndTokenFreshness() {
        val url = GoogleCalendarClient.buildAuthUrl("123-abc.apps.googleusercontent.com", "http://127.0.0.1:54321/", "state-xyz")
        assertTrue(url.startsWith(GoogleCalendarClient.AUTH_ENDPOINT + "?"), "auth url endpoint")
        assertTrue(url.contains("client_id=123-abc.apps.googleusercontent.com"), "auth url client id")
        assertTrue(url.contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A54321%2F"), "auth url redirect")
        assertTrue(url.contains("scope=https%3A%2F%2Fwww.googleapis.com%2Fauth%2Fcalendar.readonly"), "auth url read-only scope")
        assertTrue(url.contains("response_type=code") && url.contains("access_type=offline") && url.contains("prompt=consent"), "auth url offline code flow")
        assertTrue(url.contains("state=state-xyz"), "auth url state")
        assertThrows<GoogleCalendarException>("auth url needs client id") { GoogleCalendarClient.buildAuthUrl("  ", "http://127.0.0.1:1/", "s") }

        val now = testNow()
        assertTrue(GoogleCalendarClient.needsRefresh(null, now), "no secrets needs refresh")
        assertTrue(GoogleCalendarClient.needsRefresh(LocalSecrets(), now), "no access token needs refresh")
        val valid = LocalSecrets().also { it.googleAccessToken = "token"; it.googleTokenExpiresAt = now + 3600000L }
        assertTrue(!GoogleCalendarClient.needsRefresh(valid, now), "fresh token usable")
        val expiring = LocalSecrets().also { it.googleAccessToken = "token"; it.googleTokenExpiresAt = now + 30000L }
        assertTrue(GoogleCalendarClient.needsRefresh(expiring, now), "token expiring within a minute refreshes")
        val unknownExpiry = LocalSecrets().also { it.googleAccessToken = "token"; it.googleTokenExpiresAt = 0L }
        assertTrue(!GoogleCalendarClient.needsRefresh(unknownExpiry, now), "unknown expiry with token does not force refresh")
    }

    @Test
    fun loopbackOAuthReceiver() {
        val listener = LoopbackOAuthListener()
        try {
            assertTrue(listener.port > 0, "loopback port assigned")
            assertEqual("http://127.0.0.1:${listener.port}/", listener.redirectUri, "loopback redirect uri")
            val response = StringBuilder()
            val client = Thread {
                Socket("127.0.0.1", listener.port).use { socket ->
                    socket.soTimeout = 5000
                    val out = socket.getOutputStream()
                    out.write("GET /?code=test-code-123&state=state-xyz HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                    out.flush()
                    response.append(socket.getInputStream().readBytes().toString(Charsets.UTF_8))
                }
            }
            client.start()
            val result = listener.waitForCode(5000)
            client.join(5000)
            assertEqual("test-code-123", result.code, "oauth code received")
            assertEqual("state-xyz", result.state, "oauth state received")
            assertEqual("", result.error, "oauth no error")
            assertTrue(response.toString().contains("200 OK"), "oauth browser page 200")
            assertTrue(response.toString().contains("Aegis is connected"), "oauth browser confirmation")
        } finally {
            listener.close()
        }

        val errorListener = LoopbackOAuthListener()
        try {
            val response = StringBuilder()
            val client = Thread {
                Socket("127.0.0.1", errorListener.port).use { socket ->
                    socket.soTimeout = 5000
                    val out = socket.getOutputStream()
                    out.write("GET /?error=access_denied&state=state-2 HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                    out.flush()
                    response.append(socket.getInputStream().readBytes().toString(Charsets.UTF_8))
                }
            }
            client.start()
            val result = errorListener.waitForCode(5000)
            client.join(5000)
            assertEqual("access_denied", result.error, "oauth error surfaced")
            assertEqual("state-2", result.state, "oauth error keeps state")
            assertEqual("", result.code, "oauth error has no code")
        } finally {
            errorListener.close()
        }

        // A stray request (e.g. /favicon.ico) gets 404 and the listener keeps waiting for the real redirect.
        val retryListener = LoopbackOAuthListener()
        try {
            val responses = ArrayList<String>()
            val client = Thread {
                Socket("127.0.0.1", retryListener.port).use { socket ->
                    socket.soTimeout = 5000
                    val out = socket.getOutputStream()
                    out.write("GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                    out.flush()
                    responses.add(socket.getInputStream().readBytes().toString(Charsets.UTF_8))
                }
                Socket("127.0.0.1", retryListener.port).use { socket ->
                    socket.soTimeout = 5000
                    val out = socket.getOutputStream()
                    out.write("GET /?code=after-404&state=s3 HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                    out.flush()
                    responses.add(socket.getInputStream().readBytes().toString(Charsets.UTF_8))
                }
            }
            client.start()
            val result = retryListener.waitForCode(5000)
            client.join(5000)
            assertEqual("after-404", result.code, "listener keeps waiting after stray request")
            assertTrue(responses.size == 2 && responses[0].contains("404"), "stray request answered with 404")
        } finally {
            retryListener.close()
        }
    }

    @Test
    fun googleEventMergeIsIdempotentAndTombstonesVanishedEvents() {
        val now = testNow()
        val windowStart = now - 7 * DAY
        val windowEnd = now + 30 * DAY
        val state = newState()
        val manual = CalendarEvent().also {
            it.title = "Manual event"; it.startAt = now + 3600000L; it.endAt = now + 7200000L; it.busy = true; it.source = "manual"
        }
        state.events.add(manual)

        val lecture = GoogleEvent().also {
            it.externalId = "g1"; it.title = "Lecture"; it.notes = "Room 5"
            it.startAt = local(2027, 1, 1, 10, 0); it.endAt = local(2027, 1, 1, 11, 0); it.allDay = false; it.busy = true
        }
        val conference = GoogleEvent().also {
            it.externalId = "g2"; it.title = "Conference"; it.startAt = local(2027, 1, 10, 0, 0); it.endAt = local(2027, 1, 11, 0, 0); it.allDay = true; it.busy = false
        }

        assertEqual(2, GoogleCalendarSync.apply(state, listOf(lecture, conference), "primary", now, windowStart, windowEnd), "google: first sync inserts events")
        val g1 = state.events.first { it.source == "google" && it.externalId == "g1" }
        assertEqual("Lecture", g1.title, "google: title stored")
        assertEqual("primary", g1.calendarId, "google: calendar id stored")
        assertEqual(now, g1.createdAt, "google: createdAt set")
        assertTrue(state.events.any { it.source == "google" && it.externalId == "g2" && it.allDay && !it.busy }, "google: all-day event stored non-busy")

        assertEqual(0, GoogleCalendarSync.apply(state, listOf(lecture, conference), "primary", now + 1000, windowStart, windowEnd), "google: repeated sync is idempotent")

        val moved = GoogleEvent().also {
            it.externalId = "g1"; it.title = "Lecture moved"; it.notes = "Room 5"
            it.startAt = local(2027, 1, 1, 12, 0); it.endAt = local(2027, 1, 1, 13, 0); it.allDay = false; it.busy = true
        }
        assertEqual(1, GoogleCalendarSync.apply(state, listOf(moved, conference), "primary", now + 2000, windowStart, windowEnd), "google: changed event updates")
        val g1Updated = state.events.first { it.source == "google" && it.externalId == "g1" }
        assertEqual("Lecture moved", g1Updated.title, "google: changed title applied")
        assertEqual(local(2027, 1, 1, 12, 0), g1Updated.startAt, "google: changed start applied")
        assertEqual(now + 2000, g1Updated.updatedAt, "google: updatedAt advanced")

        assertEqual(1, GoogleCalendarSync.apply(state, listOf(moved), "primary", now + 3000, windowStart, windowEnd), "google: vanished event tombstoned")
        assertTrue(state.events.first { it.source == "google" && it.externalId == "g2" }.deleted, "google: vanished event marked deleted")

        assertEqual(1, GoogleCalendarSync.apply(state, listOf(moved, conference), "primary", now + 4000, windowStart, windowEnd), "google: returning event revived")
        val revived = state.events.first { it.source == "google" && it.externalId == "g2" }
        assertTrue(!revived.deleted && revived.title == "Conference", "google: returning event restored")

        assertEqual(0, GoogleCalendarSync.apply(state, emptyList(), "work", now + 5000, windowStart, windowEnd), "google: other calendar does not affect primary events")
        assertEqual(2, state.events.count { it.source == "google" && !it.deleted }, "google: primary events untouched by other calendar sync")

        // Google event outside the fetched window is not tombstoned when absent from the response.
        val outside = CalendarEvent().also {
            it.source = "google"; it.calendarId = "primary"; it.externalId = "g-old"; it.title = "Old"
            it.startAt = windowStart - 10 * DAY; it.endAt = windowStart - 10 * DAY + 3600000L
        }
        state.events.add(outside)
        GoogleCalendarSync.apply(state, listOf(moved), "primary", now + 6000, windowStart, windowEnd)
        assertTrue(!outside.deleted, "google: event outside window not tombstoned")
        assertEqual(1, state.events.count { it.source == "google" && it.externalId == "g1" && !it.deleted }, "google: in-window event kept")
        assertTrue(state.events.first { it.source == "google" && it.externalId == "g2" }.deleted, "google: in-window missing event tombstoned")

        assertTrue(!manual.deleted && manual.title == "Manual event", "google: manual event never touched")
        assertEqual(0, GoogleCalendarSync.apply(null, listOf(lecture), "primary", now, windowStart, windowEnd), "google: null state is a no-op")
    }
}
