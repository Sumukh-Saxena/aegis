using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    /// <summary>
    /// Structured decision support. The local council is deterministic and uses only the user's data
    /// (capacity, due work, active commitments, behavioural patterns). An optional configured LLM can add
    /// one extra advisor voice; it is never required.
    /// </summary>
    public static class CouncilEngine
    {
        public const string Proceed = "Proceed, with boundaries";
        public const string Reduce = "Reduce scope or delay";
        public const string Decline = "Decline for now";

        public static DecisionRecord Decide(AegisState state, string question, long now, LlmClient llm, bool useLlm)
        {
            DecisionRecord record = DecideLocal(state, question, now);
            if (useLlm && llm != null && llm.IsConfigured)
            {
                try
                {
                    string prompt = "Question: " + question + Environment.NewLine + LocalContextSummary(state, now)
                        + Environment.NewLine + "Give a concise independent view: the main opportunity, the main risk, and what you would recommend. Do not invent facts about the user.";
                    string reply = llm.Complete("You are one advisor on a personal decision council. Be concise, direct and honest about uncertainty.", prompt, 300);
                    if (!String.IsNullOrWhiteSpace(reply))
                    {
                        Perspective advisor = new Perspective();
                        advisor.Role = "AI advisor (" + llm.ModelName + ")";
                        advisor.View = reply.Trim();
                        advisor.Risk = "Model-generated perspective; verify assumptions against your own facts.";
                        advisor.Recommendation = "Weigh alongside the other voices";
                        advisor.Confidence = 3;
                        record.Perspectives.Add(advisor);
                        record.Mode = "local+llm";
                    }
                }
                catch (Exception exception)
                {
                    record.Context += " (The optional AI advisor was unavailable: " + exception.Message + ")";
                    record.Mode = "local";
                }
            }
            state.Decisions.Add(record);
            return record;
        }

        public static DecisionRecord DecideLocal(AegisState state, string question, long now)
        {
            string q = (question ?? "").Trim();
            DecisionRecord record = new DecisionRecord();
            record.Question = q;
            record.CreatedAt = now;
            record.UpdatedAt = now;
            record.Mode = "local";
            string lower = q.ToLowerInvariant();

            string capacityDetail;
            int gapMinutes;
            int availableWeek;
            int dueWeek;
            bool overloaded = IsOverloaded(state, now, out capacityDetail, out gapMinutes, out availableWeek, out dueWeek);
            List<InsightShort> insights = BehaviorEngine.Analyze(state, now).Take(3).Select(i => new InsightShort { Title = i.Title, Severity = i.Severity }).ToList();
            List<string> activeProjectTitles = state.Projects.Where(p => p.IsActive).Select(p => p.Title).ToList();
            List<string> activeGoalTitles = state.Goals.Where(g => g.IsActive).Select(g => g.Title).ToList();
            string alignment = FindAlignment(lower, activeProjectTitles.Concat(activeGoalTitles).ToList());

            List<Perspective> voices = new List<Perspective>();

            // 1. Contrarian
            Perspective contrarian = new Perspective();
            contrarian.Role = "Contrarian";
            bool hardToReverse = Regex.IsMatch(lower, @"\b(quit|resign|leave|drop|sell|sign|accept|join|commit|enroll|enrol|buy|move|relocate|start a business|full time)\b");
            bool easyToTry = Regex.IsMatch(lower, @"\b(try|pilot|trial|test|small|one session|ask|explore|attend|volunteer once)\b");
            contrarian.View = overloaded
                ? "Challenge the optimism: " + capacityDetail + " Saying yes assumes nothing slips, which contradicts current load."
                : (hardToReverse
                    ? "What is the strongest case against doing this? It looks hard to reverse, creating lock-in and sunk-cost pressure."
                    : "Challenge the premise: is this actually worth switching attention away from your active commitments?");
            contrarian.Recommendation = (overloaded || hardToReverse) ? Reduce : Proceed;
            contrarian.Risk = overloaded ? "Overload and broken deadlines across existing projects." : "Opportunity cost and attention fragmentation.";
            contrarian.Confidence = overloaded ? 4 : 3;
            voices.Add(contrarian);

            // 2. First Principles Thinker
            Perspective firstPrinciples = new Perspective();
            firstPrinciples.Role = "First Principles Thinker";
            firstPrinciples.View = alignment.Length > 0
                ? "This connects directly to '" + alignment + "'. Strip away urgency and ask what single outcome matters most here."
                : "This does not clearly match any active project or goal" + (activeGoalTitles.Count > 0 ? " (" + String.Join(", ", activeGoalTitles.Take(3).ToArray()) + ")" : "") + ". Define the core problem before committing time.";
            firstPrinciples.Recommendation = alignment.Length > 0 && !overloaded ? Proceed : Reduce;
            firstPrinciples.Risk = "Solving a secondary symptom while neglecting the root objective.";
            firstPrinciples.Confidence = 3;
            voices.Add(firstPrinciples);

            // 3. Expansionist
            Perspective expansionist = new Perspective();
            expansionist.Role = "Expansionist";
            expansionist.View = easyToTry
                ? "This is a small, reversible bet. A bounded experiment can unlock upside and real information quickly."
                : "If this succeeds, what new capability or leverage does it create? Explore whether a smaller high-leverage version exists.";
            expansionist.Recommendation = overloaded ? Reduce : Proceed;
            expansionist.Risk = "Upside bias if you ignore current capacity constraints.";
            expansionist.Confidence = 3;
            voices.Add(expansionist);

            // 4. Outsider
            Perspective outsider = new Perspective();
            outsider.Role = "Outsider";
            bool strain = overloaded || insights.Any(i => i.Severity >= 2 && (i.Title.IndexOf("late", StringComparison.OrdinalIgnoreCase) >= 0 || i.Title.IndexOf("neglect", StringComparison.OrdinalIgnoreCase) >= 0));
            outsider.View = strain
                ? "Looking only at the data, your schedule already shows strain (" + (insights.Count > 0 ? insights[0].Title : "high load") + "). An outside observer would ask what you are stopping first."
                : "Looking only at the data (" + dueWeek + " min due vs " + availableWeek + " min free over 7 days), the load looks manageable if protected with a buffer.";
            outsider.Recommendation = strain ? Reduce : Proceed;
            outsider.Risk = strain ? "Burnout, late nights, and quiet neglect of long-term goals." : "Unseen hidden tasks consuming slack.";
            outsider.Confidence = strain ? 4 : 3;
            voices.Add(outsider);

            // 5. Executor
            Perspective executor = new Perspective();
            executor.Role = "Executor";
            executor.View = overloaded && gapMinutes > 0
                ? "Next step must be concrete: you are short by ~" + gapMinutes + " minutes this week. Either cut/defer existing work first or time-box a 30-minute pilot."
                : "Keep execution concrete: define a 30–60 minute first deliverable, attach a review date, and protect sleep and recovery blocks.";
            executor.Recommendation = overloaded ? Reduce : Proceed;
            executor.Risk = "Vague commitments linger open and erode trust in your plan.";
            executor.Confidence = 4;
            voices.Add(executor);

            Dictionary<string, int> votes = new Dictionary<string, int>();
            foreach (Perspective voice in voices)
            {
                if (!votes.ContainsKey(voice.Recommendation)) votes[voice.Recommendation] = 0;
                votes[voice.Recommendation]++;
            }
            string verdictChoice = Reduce;
            int best = -1;
            foreach (string key in new string[] { Proceed, Reduce, Decline })
            {
                int count;
                if (votes.TryGetValue(key, out count) && count > best)
                {
                    best = count;
                    verdictChoice = key;
                }
            }
            if (overloaded && verdictChoice == Proceed) verdictChoice = Reduce;
            double avgConfidence = voices.Average(v => v.Confidence);
            record.Confidence = Math.Max(1, Math.Min(5, (int)Math.Round(avgConfidence)));

            StringBuilder verdict = new StringBuilder();
            verdict.Append(verdictChoice).Append(" (").Append(best).Append(" of ").Append(voices.Count).Append(" voices)");
            if (verdictChoice == Reduce || verdictChoice == Decline)
            {
                if (overloaded && gapMinutes > 0)
                    verdict.Append(". Before saying yes, remove or postpone at least ").Append(gapMinutes).Append(" minutes of existing due work, or commit only to a smaller version with a review date.");
                else
                    verdict.Append(". Define the smallest reversible version, set a review date, and name what you will not do instead.");
            }
            else
            {
                verdict.Append(". Set a time limit and a review date, and protect existing commitments first.");
            }
            if (hardToReverse) verdict.Append(" Because it is hard to reverse, verify your exit condition before committing.");
            record.Verdict = verdict.ToString();

            // 6. Chairman (synthesis)
            Perspective chairman = new Perspective();
            chairman.Role = "Chairman";
            chairman.View = record.Verdict;
            chairman.Recommendation = verdictChoice;
            chairman.Risk = overloaded ? "Proceeding without clearing " + gapMinutes + " min will displace existing priorities." : "Revisit if new urgent deadlines appear.";
            chairman.Confidence = record.Confidence;
            voices.Add(chairman);
            record.Perspectives = voices;

            StringBuilder context = new StringBuilder();
            context.Append("Options: ");
            List<string> options = ExtractOptions(q);
            context.Append(options.Count > 0 ? String.Join(" | ", options.ToArray()) : "proceed / reduce scope or delay / decline");
            context.Append(". Capacity next 7 days: ").Append(dueWeek).Append(" min due vs ").Append(availableWeek).Append(" min free.");
            context.Append(" Open tasks: ").Append(StateQuery.OpenTasks(state).Count).Append("; active projects: ").Append(activeProjectTitles.Count).Append("; active goals: ").Append(activeGoalTitles.Count).Append(".");
            if (insights.Count > 0) context.Append(" Recent patterns: ").Append(String.Join("; ", insights.Select(i => i.Title).ToArray())).Append(".");
            record.Context = context.ToString();
            return record;
        }

        private sealed class InsightShort
        {
            public string Title;
            public int Severity;
        }

        private static bool IsOverloaded(AegisState state, long now, out string detail, out int gapMinutes, out int availableWeek, out int dueWeek)
        {
            PlanResult plan = CapacityEngine.BuildPlan(state, now, 7);
            availableWeek = plan.TotalAvailableMinutes;
            dueWeek = plan.TotalDueMinutes;
            gapMinutes = Math.Max(0, dueWeek - availableWeek);
            List<RiskWarning> overcommit = CapacityEngine.DetectOvercommitment(state, now, 7);
            int open = StateQuery.OpenTasks(state).Count;
            detail = "Next 7 days: " + dueWeek + " min of work is due against " + availableWeek + " min of free capacity, with " + open + " open task(s). "
                + (overcommit.Count > 0 ? overcommit[0].Detail : "Current deadlines fit inside capacity, though estimates can slip.");
            return overcommit.Count > 0;
        }

        private static string FindAlignment(string lowerQuestion, List<string> titles)
        {
            string[] ignored = { "the", "and", "for", "with", "this", "that", "project", "goal" };
            List<string> matches = new List<string>();
            foreach (string title in titles)
            {
                foreach (string word in Regex.Split(title.ToLowerInvariant(), @"[^a-z0-9]+"))
                {
                    if (word.Length < 4 || ignored.Contains(word)) continue;
                    if (lowerQuestion.Contains(word) && !matches.Contains(title))
                    {
                        matches.Add(title);
                        break;
                    }
                }
            }
            return String.Join(", ", matches.Take(2).ToArray());
        }

        private static List<string> ExtractOptions(string question)
        {
            List<string> options = new List<string>();
            string q = Regex.Replace(question ?? "", @"^should\s+i\s+", "", RegexOptions.IgnoreCase).TrimEnd('?', '.', '!');
            string[] parts = Regex.Split(q, @"\s+or\s+", RegexOptions.IgnoreCase);
            if (parts.Length >= 2)
            {
                foreach (string part in parts)
                {
                    if (part.Trim().Length > 0) options.Add(part.Trim());
                }
            }
            return options;
        }

        private static string LocalContextSummary(AegisState state, long now)
        {
            FocusSuggestion focus = FocusEngine.Suggest(state, now);
            List<RiskWarning> risks = RiskEngine.DetectAll(state, now, 7);
            StringBuilder builder = new StringBuilder();
            builder.Append("Local context: ").Append(StateQuery.OpenTasks(state).Count).Append(" open tasks; ")
                .Append(state.Projects.Count(p => p.IsActive)).Append(" active projects; ")
                .Append(state.Goals.Count(g => g.IsActive)).Append(" active goals.");
            if (focus.HasSuggestion && focus.Task != null) builder.Append(" Top priority: ").Append(focus.Task.Title).Append(".");
            if (risks.Count > 0) builder.Append(" Warnings: ").Append(String.Join(" ", risks.Take(2).Select(r => r.Detail).ToArray()));
            return builder.ToString();
        }

        public static string FormatDecision(DecisionRecord record)
        {
            if (record == null) return "";
            StringBuilder builder = new StringBuilder();
            builder.Append("Council verdict: ").Append(record.Verdict).Append(" Confidence ").Append(record.Confidence).Append(" of 5.");
            builder.Append(Environment.NewLine).Append("Question: ").Append(record.Question);
            builder.Append(Environment.NewLine).Append("Voices:");
            foreach (Perspective voice in record.Perspectives)
            {
                builder.Append(Environment.NewLine).Append("• ").Append(voice.Role).Append(": ").Append(voice.View)
                    .Append(" [").Append(voice.Recommendation).Append("; risk: ").Append(voice.Risk).Append("]");
            }
            if (!String.IsNullOrWhiteSpace(record.Context))
                builder.Append(Environment.NewLine).Append("Context: ").Append(record.Context);
            if (String.Equals(record.Mode, "local+llm", StringComparison.OrdinalIgnoreCase))
                builder.Append(Environment.NewLine).Append("Mode: local structured council plus one optional AI advisor.");
            return builder.ToString();
        }
    }
}
