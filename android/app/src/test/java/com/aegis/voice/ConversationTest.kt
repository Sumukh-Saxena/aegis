package com.aegis.voice

import com.aegis.voice.TestSupport.DAY
import com.aegis.voice.TestSupport.local
import com.aegis.voice.TestSupport.newState
import com.aegis.voice.TestSupport.testNow
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.json.JSONArray
import org.json.JSONObject
import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.util.concurrent.CountDownLatch
import java.util.concurrent.atomic.AtomicInteger

class ConversationTest {
    @Test
    fun streamedCloudVoiceHeaderUsesTheBufferedLength() {
        val stream = java.util.Base64.getDecoder().decode("UklGRv////9XQVZFZm10IBAAAAABAAEAgD4AAAB9AAACABAAZGF0Yf////8AAA==")
        val wave = java.nio.ByteBuffer.wrap(GroqSpeech.finalizeWave(stream)).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        assertEquals("cloud voice RIFF size", stream.size - 8, wave.getInt(4))
        assertEquals("cloud voice data size", 2, wave.getInt(40))
    }

    @Test
    fun offlineConversationAndFollowUps() {
        val now = testNow()
        val state = newState()
        val session = ConversationSession()
        fun say(text: String) = session.execute(state, session.parse(text, now), now, "voice")

        assertTrue(say("Hello.").message.startsWith("Hello"))
        assertTrue(say("Good morning").message.startsWith("Good morning"))
        assertTrue(say("uh, hi Aegis, how are you doing").message.contains("ready"))
        assertTrue(say("what’s my day looking like").success)
        assertTrue(say("what do I have today").success)
        assertTrue(say("am i free this afternoon").message.contains("clear"))
        state.events.add(CalendarEvent().apply {
            title = "Friday appointment"
            startAt = local(2027, 1, 1, 14, 0)
            endAt = local(2027, 1, 1, 15, 0)
        })
        assertTrue(say("and what about Friday").message.contains("Friday appointment"))
        assertTrue(say("what have I been neglecting").success)
        assertTrue(say("how much work do I have left").message.contains("no open tasks"))
        assertTrue(say("how productive have i been").message.contains("logged"))
        assertTrue(say("im tired today").message.contains("pace yourself"))
        assertTrue(say("add task").message.contains("called"))
        assertTrue(state.tasks.isEmpty())
        assertTrue(say("i worked on the report").message.contains("How long"))
        assertTrue(say("add task finish the report today").success)
        assertTrue(say("whats next").message.contains("finish the report"))
        val contextualMove = say("move that to tomorrow")
        assertTrue(contextualMove.needsConfirmation)
        assertEquals(state.tasks.single().id, contextualMove.pending?.targetId)
        assertTrue(say("can we reschedule some things").message.contains("Which task"))
        assertTrue(say("finish the report").message.contains("When"))
        val move = say("Friday at 3pm")
        assertTrue(move.needsConfirmation)
        assertEquals(local(2027, 1, 1, 15, 0), move.pending!!.dueAt)
        assertEquals(CommandIntent.UNKNOWN, session.parse("help me write a short thank you note", now).intent)
    }

    @Test
    fun privacyAndBudgetSurviveSettingsRoundTrip() {
        val now = testNow()
        val state = newState().apply {
            tasks.add(TaskItem().apply { title = "confidential draft" })
            memories.add(MemoryItem().apply { title = "private memory" })
        }
        val device = DeviceSettings().apply { llmDailyBudget = 1; llmShareTasks = true }
        assertFalse(AiAssistance.context(state, device, now).contains("confidential"))
        device.llmMinimalContext = false
        val context = AiAssistance.context(state, device, now)
        assertTrue(context.contains("confidential draft"))
        assertFalse(context.contains("private memory"))
        assertTrue(AiAssistance.reserveRequest(device, now))
        val reloaded = device.copy()
        assertFalse(AiAssistance.reserveRequest(reloaded, now))
        assertTrue(AiAssistance.reserveRequest(reloaded, now + DAY))
    }

    @Test
    fun endpointDiscoveryTestAndQuotaFallback() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = AtomicInteger()
        server.createContext("/v1/models") { exchange ->
            val response = """{"data":[{"id":"mock/model"}]}""".toByteArray()
            exchange.sendResponseHeaders(200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.createContext("/v1/chat/completions") { exchange ->
            exchange.requestBody.use { it.readBytes() }
            if (calls.incrementAndGet() == 1) {
                val response = """{"choices":[{"message":{"content":"OK"}}]}""".toByteArray()
                exchange.sendResponseHeaders(200, response.size.toLong())
                exchange.responseBody.use { it.write(response) }
            } else {
                exchange.responseHeaders.add("Retry-After", "60")
                exchange.sendResponseHeaders(429, -1)
                exchange.close()
            }
        }
        server.createContext("/api/tags") { exchange ->
            val response = """{"models":[{"name":"mock/local","capabilities":["completion"]}]}""".toByteArray()
            exchange.sendResponseHeaders(200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.createContext("/local/chat/completions") { exchange ->
            val authorization = exchange.requestHeaders.getFirst("Authorization")
            exchange.requestBody.use { it.readBytes() }
            val reply = if (authorization.isNullOrEmpty()) "Local reply" else "Unexpected API key"
            val response = """{"choices":[{"message":{"content":"$reply"}}]}""".toByteArray()
            exchange.sendResponseHeaders(200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        val waiting = CountDownLatch(1)
        server.createContext("/slow/chat/completions") { exchange ->
            waiting.await()
            exchange.close()
        }
        server.start()
        try {
            val endpoint = "http://127.0.0.1:" + server.address.port
            val client = LlmClient(endpoint + "/v1", "mock/model", "")
            assertEquals(listOf("mock/model"), client.discoverModels())
            client.testConnection()
            assertTrue(runCatching { client.testConnection() }.exceptionOrNull()?.message.orEmpty().contains("quota"))
            assertTrue(runCatching { client.testConnection() }.exceptionOrNull()?.message.orEmpty().contains("rate limited"))
            assertEquals(2, calls.get())
            val settings = DeviceSettings().apply {
                llmBaseUrl = endpoint + "/v1"
                llmModel = "mock/model"
                llmFallbackEnabled = true
                llmFallbackBaseUrl = endpoint + "/local"
                llmFallbackModel = "mock/local"
                llmStreaming = false
            }
            val routed = AiRouter.converse(newState(), settings, LocalSecrets().apply { llmApiKey = "mock-key" },
                "What should I do?", emptyList(), { true }) {}
            assertEquals("Local reply", routed.text)
            assertTrue(routed.usedFallback)
            val localOnly = AiRouter.converse(newState(), settings, LocalSecrets(),
                "What should I do?", emptyList(), { false }) {}
            assertEquals("Local reply", localOnly.text)
            assertTrue(localOnly.usedFallback)
            settings.llmFallbackModel = "missing"
            val missing = runCatching {
                AiRouter.converse(newState(), settings, LocalSecrets(), "What should I do?", emptyList(), { false }) {}
            }.exceptionOrNull()
            assertTrue(missing?.message.orEmpty().contains("Local fallback skipped"))
            assertEquals(2, calls.get())
            val slow = LlmClient(endpoint + "/slow", "mock/model", "").apply { timeoutMs = 150 }
            assertTrue(runCatching { slow.testConnection() }.exceptionOrNull()?.message.orEmpty().contains("timed out"))
        } finally {
            waiting.countDown()
            server.stop(0)
        }
    }

    @Test
    fun multilingualAudioPayloadAndVoiceCorrections() {
        val now = testNow()
        val settings = DeviceSettings().apply {
            transcriptionModel = Transcription.groqModel
            transcriptionVocabulary = "Kubernetes, Pranav, kal wali meeting"
            transcriptionDailyBudget = 1
        }
        val audio = Transcription.wav(byteArrayOf(1, 2, 3, 4))
        val body = Transcription.multipart("boundary", settings, audio).toString(Charsets.UTF_8)
        assertTrue(body.contains("RIFF"))
        assertTrue(body.contains("kal wali meeting"))
        assertFalse(body.contains("name=\"language\""))
        assertTrue(Transcription.reserve(settings, now))
        assertFalse(Transcription.reserve(settings, now))
        assertFalse(Transcription.isEndpoint("http://remote.example/audio/transcriptions"))

        val state = newState()
        CommandProcessor.execute(state, CommandProcessor.parse("add task Kubernetes rollout", now), now, "typed")
        val conversation = ConversationSession()
        conversation.execute(state, conversation.parse("whats next", now), now, "voice")
        val corrected = conversation.parse("Actually, forget that. Move it to Friday", now)
        val move = conversation.execute(state, corrected, now, "voice")
        assertTrue(move.needsConfirmation)
        assertEquals("Kubernetes rollout", move.pending?.targetTitle)
        assertEquals(120, conversation.parse("I worked on it for two hours but still haven't finished", now).minutes)
    }

    @Test
    fun nativeToolsReceiveOnlyPermittedLocalDataAndStructuredModeStreams() {
        val now = System.currentTimeMillis()
        val state = newState().apply {
            events.add(CalendarEvent().apply {
                title = "Kubernetes review"
                startAt = TimeUtil.dayStart(TimeUtil.millsToLocal(now).toLocalDate()) + 60 * 60 * 1000L
                endAt = startAt + 30 * 60 * 1000L
            })
        }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val seen = mutableListOf<JSONObject>()
        server.createContext("/native/chat/completions") { exchange ->
            val request = JSONObject(exchange.requestBody.bufferedReader().use { it.readText() })
            synchronized(seen) { seen += request }
            val messages = request.getJSONArray("messages")
            val last = messages.getJSONObject(messages.length() - 1)
            val assistant = JSONObject()
            if (last.optString("role") == "tool") assistant.put("content", "Your review is on the calendar.")
            else assistant.put("tool_calls", JSONArray().put(JSONObject().put("id", "schedule-1").put("type", "function")
                .put("function", JSONObject().put("name", "schedule").put("arguments", "{}"))))
            val response = JSONObject().put("choices", JSONArray().put(JSONObject().put("message", assistant))).toString().toByteArray()
            exchange.sendResponseHeaders(200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.createContext("/stream/chat/completions") { exchange ->
            exchange.requestBody.use { it.readBytes() }
            val response = ("data: " + """{"choices":[{"delta":{"content":"Hello"}}]}""" + "\n\n" +
                "data: " + """{"choices":[{"delta":{"content":" again."}}]}""" + "\n\ndata: [DONE]\n\n").toByteArray()
            exchange.responseHeaders.set("Content-Type", "text/event-stream")
            exchange.sendResponseHeaders(200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.start()
        try {
            val endpoint = "http://127.0.0.1:" + server.address.port
            val settings = DeviceSettings().apply { llmNativeTools = true }
            val client = LlmClient(endpoint + "/native", "mock", "")
            val text = "Kal wali Kubernetes meeting ka plan batao"
            assertEquals("schedule", client.converse(state, settings, text, emptyList(), { true }, { true }, {}).tools)
            settings.llmShareCalendar = true
            settings.llmMinimalContext = false
            client.converse(state, settings, text, emptyList(), { true }, { true }, {})
            val requests = synchronized(seen) { seen.toList() }
            assertTrue(requests.first().getJSONArray("tools").length() > 1)
            assertFalse(requests[1].toString().contains("Event: Kubernetes review"))
            assertTrue(requests[3].toString().contains("Event: Kubernetes review"))
            val streamSettings = DeviceSettings().apply { llmStreaming = true }
            var streamed = false
            val reply = LlmClient(endpoint + "/stream", "mock", "").converse(state, streamSettings, text,
                emptyList(), { true }, { true }, { streamed = true })
            assertTrue(streamed)
            assertEquals("Hello again.", reply.text)
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun rejectedNativeToolsRetryUsingJsonAndReturnReadsBeforeConfirmation() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val count = AtomicInteger()
        var returnedResults = ""
        server.createContext("/chat/completions") { exchange ->
            val request = JSONObject(exchange.requestBody.bufferedReader().use { it.readText() })
            val round = count.incrementAndGet()
            if (round == 3) returnedResults = request.getJSONArray("messages").toString()
            val content = when (round) {
                2 -> """{"tool_calls":[{"name":"reminders","arguments":{}},{"name":"create_task","arguments":{"title":"Collect review notes"}}]}"""
                else -> "The deadline reminder is pending. Collecting review notes awaits your confirmation."
            }
            val response = JSONObject().put("choices", JSONArray().put(JSONObject().put("message",
                JSONObject().put("content", content)))).toString().toByteArray()
            exchange.sendResponseHeaders(if (request.has("tools")) 422 else 200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.start()
        try {
            val state = newState().apply {
                tasks.add(TaskItem().apply { title = "Review packet"; dueAt = TimeUtil.now() + 3600000 })
            }
            val settings = DeviceSettings().apply {
                llmNativeTools = true
                llmMinimalContext = false
                llmShareTasks = true
            }
            val client = LlmClient("http://127.0.0.1:${server.address.port}", "mock", "")
            val result = client.converse(state, settings, "What will ping me next? Add a note-collection task.",
                emptyList(), { true }, { true }, {})
            assertEquals(3, count.get())
            assertTrue(returnedResults.contains("Review packet"))
            assertTrue(returnedResults.contains("Nothing has been applied"))
            assertTrue(result.text.contains("confirmation"))
            assertEquals("Collect review notes", result.proposal?.title)
            assertTrue(result.proposal?.reviewProposal == true)
            assertEquals(1, state.tasks.size)
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun aiChangesNeedConfirmationAndUseExistingEngines() {
        val now = testNow()
        val state = newState()
        val task = TaskItem().apply { title = "confidential draft" }
        state.tasks.add(task)

        fun propose(json: String) = AiAssistance.parseReply(json, now).proposal
        assertNull(propose("""{"action":{"type":"delete_task","title":"confidential draft"}}"""))
        assertNull(propose("""{"action":{"type":"log_progress","title":"confidential draft","minutes":2000}}"""))
        val log = propose("""{"action":{"type":"log_progress","title":"confidential draft","minutes":25}}""")
        var review = CommandProcessor.execute(state, log, now, "ai")
        assertTrue(review.needsConfirmation)
        assertTrue(state.workLogs.isEmpty())
        assertTrue(CommandProcessor.confirm(state, review.pending, true, now, "ai").success)
        assertEquals(25, state.workLogs.single().minutes)
        assertEquals(25L, BehaviorEngine.loggedWorkMinutes(state, now, now))

        val create = propose("""{"action":{"type":"create_task","title":"prepare notes","due":"2027-01-01T14:30"}}""")
        review = CommandProcessor.execute(state, create, now, "ai")
        assertTrue(review.needsConfirmation)
        assertEquals(1, state.tasks.size)
        assertTrue(CommandProcessor.confirm(state, review.pending, true, now, "ai").success)
        assertEquals(2, state.tasks.size)

        val move = propose("""{"action":{"type":"reschedule_task","title":"confidential draft","due":"Friday"}}""")
        review = CommandProcessor.execute(state, move, now, "ai")
        assertTrue(review.needsConfirmation)
        assertEquals(0L, task.dueAt)
        CommandProcessor.confirm(state, review.pending, false, now, "ai")
        assertEquals(0L, task.dueAt)
    }
}
