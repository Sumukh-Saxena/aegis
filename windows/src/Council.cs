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

            Perspective strategy = new Perspective();
            strategy.Role = "Long-term alignment";
            if (alignment.Length > 0)
            {
                strategy.View = "This touches an existing commitment (" + alignment + "). Check whether it strengthens that commitment or competes with it for the same hours.";
                strategy.Recommendation = overloaded ? Reduce : Proceed;
                strategy.Risk = "Even aligned opportunities can crowd out existing deadlines.";
            }
            else
            {
                strategy.View = "This does not clearly match any current project or goal" + (activeGoalTitles.Count > 0 ? " (" + String.Join(", ", activeGoalTitles.Take(3).ToArray()) + ")" : "") + ". Ask which goal it serves and what it would replace.";
                strategy.Recommendation = Reduce;
                strategy.Risk = "Adding unrelated commitments fragments attention.";
            }
            strategy.Confidence = 3;
            voices.Add(strategy);

            Perspective capacity = new Perspective();
            capacity.Role = "Capacity and realism";
            capacity.View = capacityDetail;
            capacity.Recommendation = overloaded ? Reduce : Proceed;
            capacity.Risk = overloaded
                ? "With current commitments, adding this would make overload more likely."
                : "Estimates are uncertain; keep a buffer and review after one week.";
            capacity.Confidence = overloaded ? 4 : 3;
            voices.Add(capacity);

            bool hardToReverse = Regex.IsMatch(lower, @"\b(quit|resign|leave|drop|sell|sign|accept|join|commit|enroll|enrol|buy|move|relocate|start a business|full time)\b");
            bool easyToTry = Regex.IsMatch(lower, @"\b(try|pilot|trial|test|small|one session|ask|explore|attend|volunteer once)\b");
            Perspective risk = new Perspective();
            risk.Role = "Risk and reversibility";
            risk.View = hardToReverse
                ? "This looks hard to reverse. Identify the exit condition, the worst realistic outcome, and what information you are missing before committing."
                : (easyToTry ? "This looks like a small, reversible experiment. A bounded trial will produce better information than more deliberation." : "Reversibility is unclear. Define how you could undo or pause it before committing.");
            risk.Recommendation = hardToReverse ? Reduce : (easyToTry ? Proceed : Reduce);
            risk.Risk = hardToReverse ? "Lock-in and sunk-cost pressure if it goes badly." : "Low risk if time-boxed and reviewed.";
            risk.Confidence = 3;
            voices.Add(risk);

            Perspective wellbeing = new Perspective();
            wellbeing.Role = "Wellbeing and sustainability";
            bool strain = overloaded || insights.Any(i => i.Severity >= 2 && (i.Title.IndexOf("late", StringComparison.OrdinalIgnoreCase) >= 0 || i.Title.IndexOf("neglect", StringComparison.OrdinalIgnoreCase) >= 0));
            wellbeing.View = strain
                ? "Your recent pattern already shows strain (" + (insights.Count > 0 ? insights[0].Title : "high load") + "). Anything new needs a corresponding removal or a firm boundary."
                : "Current load looks manageable. Protect sleep and at least one recovery block before adding demands.";
            wellbeing.Recommendation = strain ? Reduce : Proceed;
            wellbeing.Risk = strain ? "Burnout, poor sleep, and neglected commitments." : "Optimism bias about free time.";
            wellbeing.Confidence = 3;
            voices.Add(wellbeing);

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
            record.Perspectives = voices;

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
            if (hardToReverse) verdict.Append(" Because it is hard to reverse, get one independent opinion on the exit conditions first.");
            record.Verdict = verdict.ToString();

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
