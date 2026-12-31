package com.aegis.voice

/**
 * Structured decision support. The local council is deterministic and uses only the user's data
 * (capacity, due work, active commitments, behavioural patterns). An optional configured LLM can add
 * one extra advisor voice; it is never required.
 */
object CouncilEngine {
    const val PROCEED = "Proceed, with boundaries"
    const val REDUCE = "Reduce scope or delay"
    const val DECLINE = "Decline for now"

    fun decide(state: AegisState, question: String?, now: Long, llm: LlmClient?, useLlm: Boolean): DecisionRecord {
        val record = decideLocal(state, question, now)
        if (useLlm && llm != null && llm.isConfigured) {
            try {
                val prompt = "Question: " + question + "\n" + localContextSummary(state, now) +
                    "\nGive a concise independent view: the main opportunity, the main risk, and what you would recommend. Do not invent facts about the user."
                val reply = llm.complete("You are one advisor on a personal decision council. Be concise, direct and honest about uncertainty.", prompt, 300)
                if (reply.isNotBlank()) {
                    val advisor = Perspective()
                    advisor.role = "AI advisor (" + llm.modelName + ")"
                    advisor.view = reply.trim()
                    advisor.risk = "Model-generated perspective; verify assumptions against your own facts."
                    advisor.recommendation = "Weigh alongside the other voices"
                    advisor.confidence = 3
                    record.perspectives.add(advisor)
                    record.mode = "local+llm"
                }
            } catch (exception: Exception) {
                record.context += " (The optional AI advisor was unavailable: " + (exception.message ?: exception.javaClass.simpleName) + ")"
                record.mode = "local"
            }
        }
        state.decisions.add(record)
        return record
    }

    fun decideLocal(state: AegisState, question: String?, now: Long): DecisionRecord {
        val q = (question ?: "").trim()
        val record = DecisionRecord()
        record.question = q
        record.createdAt = now
        record.updatedAt = now
        record.mode = "local"
        val lower = q.lowercase()

        val overload = isOverloaded(state, now)
        val overloaded = overload.overloaded
        val insights = BehaviorEngine.analyze(state, now).take(3).map { it.title to it.severity }
        val activeProjectTitles = state.projects.filter { it.isActive }.map { it.title }
        val activeGoalTitles = state.goals.filter { it.isActive }.map { it.title }
        val alignment = findAlignment(lower, activeProjectTitles + activeGoalTitles)

        val voices = mutableListOf<Perspective>()
        val hardToReverse = Regex("""\b(quit|resign|leave|drop|sell|sign|accept|join|commit|enroll|enrol|buy|move|relocate|start a business|full time)\b""").containsMatchIn(lower)
        val easyToTry = Regex("""\b(try|pilot|trial|test|small|one session|ask|explore|attend|volunteer once)\b""").containsMatchIn(lower)
        val strain = overloaded || insights.any { it.second >= 2 && (it.first.contains("late", true) || it.first.contains("neglect", true)) }

        voices.add(Perspective().apply {
            role = "Contrarian"
            view = if (overloaded) "Challenge the optimism: ${overload.detail} Saying yes assumes nothing slips."
            else if (hardToReverse) "What is the strongest case against doing this? It looks hard to reverse."
            else "Challenge the premise: is this worth pulling attention from active commitments?"
            recommendation = if (overloaded || hardToReverse) REDUCE else PROCEED
            risk = if (overloaded) "Overload and broken deadlines." else "Opportunity cost and attention fragmentation."
            confidence = if (overloaded) 4 else 3
        })
        voices.add(Perspective().apply {
            role = "First Principles Thinker"
            view = if (alignment.isNotEmpty()) "Connects to '$alignment'. Ask what single outcome matters most."
            else "No clear match to active goals. Define the core problem before committing time."
            recommendation = if (alignment.isNotEmpty() && !overloaded) PROCEED else REDUCE
            risk = "Solving a secondary symptom while neglecting the root objective."
            confidence = 3
        })
        voices.add(Perspective().apply {
            role = "Expansionist"
            view = if (easyToTry) "Small, reversible bet. A bounded experiment yields real information quickly."
            else "What capability or leverage does this create? Look for a smaller high-leverage version."
            recommendation = if (overloaded) REDUCE else PROCEED
            risk = "Upside bias if current capacity is ignored."
            confidence = 3
        })
        voices.add(Perspective().apply {
            role = "Outsider"
            view = if (strain) "Your schedule already shows strain (${insights.firstOrNull()?.first ?: "high load"}). What are you stopping first?"
            else "Data (${overload.dueWeek}m due vs ${overload.availableWeek}m free over 7d) looks manageable with a buffer."
            recommendation = if (strain) REDUCE else PROCEED
            risk = if (strain) "Burnout and quiet neglect of long-term goals." else "Unseen tasks consuming slack."
            confidence = if (strain) 4 else 3
        })
        voices.add(Perspective().apply {
            role = "Executor"
            view = if (overloaded && overload.gapMinutes > 0) "Short by ~${overload.gapMinutes}m this week. Cut/defer existing work first or time-box a 30m pilot."
            else "Define a 30–60m first deliverable, set a review date, and protect sleep."
            recommendation = if (overloaded) REDUCE else PROCEED
            risk = "Vague commitments linger open and erode trust in your plan."
            confidence = 4
        })

        val votes = HashMap<String, Int>()
        for (voice in voices) votes[voice.recommendation] = (votes[voice.recommendation] ?: 0) + 1
        var verdictChoice = REDUCE
        var best = -1
        for (key in listOf(PROCEED, REDUCE, DECLINE)) {
            val count = votes[key] ?: 0
            if (count > best) {
                best = count
                verdictChoice = key
            }
        }
        if (overloaded && verdictChoice == PROCEED) verdictChoice = REDUCE
        val avgConfidence = voices.map { it.confidence }.average()
        record.confidence = Math.max(1, Math.min(5, Math.round(avgConfidence).toInt()))

        val verdict = StringBuilder()
        verdict.append(verdictChoice).append(" (").append(best).append(" of ").append(voices.size).append(" voices)")
        if (verdictChoice == REDUCE || verdictChoice == DECLINE) {
            if (overloaded && overload.gapMinutes > 0)
                verdict.append(". Before saying yes, remove or postpone at least ").append(overload.gapMinutes).append(" minutes of existing due work, or commit only to a smaller version with a review date.")
            else
                verdict.append(". Define the smallest reversible version, set a review date, and name what you will not do instead.")
        } else {
            verdict.append(". Set a time limit and a review date, and protect existing commitments first.")
        }
        if (hardToReverse) verdict.append(" Because it is hard to reverse, verify your exit condition before committing.")
        record.verdict = verdict.toString()

        voices.add(Perspective().apply {
            role = "Chairman"
            view = record.verdict
            recommendation = verdictChoice
            risk = if (overloaded) "Proceeding without clearing ${overload.gapMinutes}m displaces existing priorities." else "Revisit if new urgent deadlines appear."
            confidence = record.confidence
        })
        record.perspectives = voices

        val context = StringBuilder()
        context.append("Options: ")
        val options = extractOptions(q)
        context.append(if (options.isNotEmpty()) options.joinToString(" | ") else "proceed / reduce scope or delay / decline")
        context.append(". Capacity next 7 days: ").append(overload.dueWeek).append(" min due vs ").append(overload.availableWeek).append(" min free.")
        context.append(" Open tasks: ").append(StateQuery.openTasks(state).size).append("; active projects: ").append(activeProjectTitles.size)
            .append("; active goals: ").append(activeGoalTitles.size).append(".")
        if (insights.isNotEmpty()) context.append(" Recent patterns: ").append(insights.joinToString("; ") { it.first }).append(".")
        record.context = context.toString()
        return record
    }

    private class Overload(val overloaded: Boolean, val detail: String, val gapMinutes: Int, val availableWeek: Int, val dueWeek: Int)

    private fun isOverloaded(state: AegisState, now: Long): Overload {
        val plan = CapacityEngine.buildPlan(state, now, 7)
        val availableWeek = plan.totalAvailableMinutes
        val dueWeek = plan.totalDueMinutes
        val gapMinutes = Math.max(0, dueWeek - availableWeek)
        val overcommit = CapacityEngine.detectOvercommitment(state, now, 7)
        val open = StateQuery.openTasks(state).size
        val detail = "Next 7 days: " + dueWeek + " min of work is due against " + availableWeek + " min of free capacity, with " + open + " open task(s). " +
            (if (overcommit.isNotEmpty()) overcommit[0].detail else "Current deadlines fit inside capacity, though estimates can slip.")
        return Overload(overcommit.isNotEmpty(), detail, gapMinutes, availableWeek, dueWeek)
    }

    private fun findAlignment(lowerQuestion: String, titles: List<String>): String {
        val ignored = setOf("the", "and", "for", "with", "this", "that", "project", "goal")
        val matches = mutableListOf<String>()
        for (title in titles) {
            for (word in title.lowercase().split(Regex("[^a-z0-9]+"))) {
                if (word.length < 4 || ignored.contains(word)) continue
                if (lowerQuestion.contains(word) && !matches.contains(title)) {
                    matches.add(title)
                    break
                }
            }
        }
        return matches.take(2).joinToString(", ")
    }

    private fun extractOptions(question: String?): List<String> {
        val options = mutableListOf<String>()
        val q = Regex("""^should\s+i\s+""", RegexOption.IGNORE_CASE).replace(question ?: "", "").trimEnd('?', '.', '!')
        val parts = Regex("""\s+or\s+""", RegexOption.IGNORE_CASE).split(q)
        if (parts.size >= 2) {
            for (part in parts) if (part.trim().isNotEmpty()) options.add(part.trim())
        }
        return options
    }

    private fun localContextSummary(state: AegisState, now: Long): String {
        val focus = FocusEngine.suggest(state, now)
        val risks = RiskEngine.detectAll(state, now, 7)
        val builder = StringBuilder()
        builder.append("Local context: ").append(StateQuery.openTasks(state).size).append(" open tasks; ")
            .append(state.projects.count { it.isActive }).append(" active projects; ")
            .append(state.goals.count { it.isActive }).append(" active goals.")
        val top = focus.task
        if (focus.hasSuggestion && top != null) builder.append(" Top priority: ").append(top.title).append(".")
        if (risks.isNotEmpty()) builder.append(" Warnings: ").append(risks.take(2).joinToString(" ") { it.detail })
        return builder.toString()
    }

    fun formatDecision(record: DecisionRecord?): String {
        if (record == null) return ""
        val builder = StringBuilder()
        builder.append("Council verdict: ").append(record.verdict).append(" Confidence ").append(record.confidence).append(" of 5.")
        builder.append("\n").append("Question: ").append(record.question)
        builder.append("\n").append("Voices:")
        for (voice in record.perspectives) {
            builder.append("\n").append("• ").append(voice.role).append(": ").append(voice.view)
                .append(" [").append(voice.recommendation).append("; risk: ").append(voice.risk).append("]")
        }
        if (record.context.isNotBlank()) builder.append("\n").append("Context: ").append(record.context)
        if (record.mode.equals("local+llm", true))
            builder.append("\n").append("Mode: local structured council plus one optional AI advisor.")
        return builder.toString()
    }
}
