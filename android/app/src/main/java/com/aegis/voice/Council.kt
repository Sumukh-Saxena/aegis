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

        val strategy = Perspective()
        strategy.role = "Long-term alignment"
        if (alignment.isNotEmpty()) {
            strategy.view = "This touches an existing commitment (" + alignment + "). Check whether it strengthens that commitment or competes with it for the same hours."
            strategy.recommendation = if (overloaded) REDUCE else PROCEED
            strategy.risk = "Even aligned opportunities can crowd out existing deadlines."
        } else {
            strategy.view = "This does not clearly match any current project or goal" +
                (if (activeGoalTitles.isNotEmpty()) " (" + activeGoalTitles.take(3).joinToString(", ") + ")" else "") +
                ". Ask which goal it serves and what it would replace."
            strategy.recommendation = REDUCE
            strategy.risk = "Adding unrelated commitments fragments attention."
        }
        strategy.confidence = 3
        voices.add(strategy)

        val capacity = Perspective()
        capacity.role = "Capacity and realism"
        capacity.view = overload.detail
        capacity.recommendation = if (overloaded) REDUCE else PROCEED
        capacity.risk = if (overloaded) "With current commitments, adding this would make overload more likely."
        else "Estimates are uncertain; keep a buffer and review after one week."
        capacity.confidence = if (overloaded) 4 else 3
        voices.add(capacity)

        val hardToReverse = Regex("""\b(quit|resign|leave|drop|sell|sign|accept|join|commit|enroll|enrol|buy|move|relocate|start a business|full time)\b""").containsMatchIn(lower)
        val easyToTry = Regex("""\b(try|pilot|trial|test|small|one session|ask|explore|attend|volunteer once)\b""").containsMatchIn(lower)
        val risk = Perspective()
        risk.role = "Risk and reversibility"
        risk.view = if (hardToReverse)
            "This looks hard to reverse. Identify the exit condition, the worst realistic outcome, and what information you are missing before committing."
        else if (easyToTry) "This looks like a small, reversible experiment. A bounded trial will produce better information than more deliberation."
        else "Reversibility is unclear. Define how you could undo or pause it before committing."
        risk.recommendation = if (hardToReverse) REDUCE else if (easyToTry) PROCEED else REDUCE
        risk.risk = if (hardToReverse) "Lock-in and sunk-cost pressure if it goes badly." else "Low risk if time-boxed and reviewed."
        risk.confidence = 3
        voices.add(risk)

        val wellbeing = Perspective()
        wellbeing.role = "Wellbeing and sustainability"
        val strain = overloaded || insights.any { it.second >= 2 && (it.first.contains("late", true) || it.first.contains("neglect", true)) }
        wellbeing.view = if (strain)
            "Your recent pattern already shows strain (" + (if (insights.isNotEmpty()) insights[0].first else "high load") + "). Anything new needs a corresponding removal or a firm boundary."
        else "Current load looks manageable. Protect sleep and at least one recovery block before adding demands."
        wellbeing.recommendation = if (strain) REDUCE else PROCEED
        wellbeing.risk = if (strain) "Burnout, poor sleep, and neglected commitments." else "Optimism bias about free time."
        wellbeing.confidence = 3
        voices.add(wellbeing)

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
        record.perspectives = voices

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
        if (hardToReverse) verdict.append(" Because it is hard to reverse, get one independent opinion on the exit conditions first.")
        record.verdict = verdict.toString()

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
