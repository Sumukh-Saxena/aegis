using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    public static partial class CommandProcessor
    {
        internal const string UnknownHint = "I didn't understand that. Try: add task prepare lab report tomorrow; worked on lab report for 45 minutes; move lab report to Friday; or ask for help.";
        private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;
        private static readonly Regex CreateTaskRegex = new Regex(@"^(?<verb>add|create|remember|remind me to)\s+(?:a\s+)?(?:task\s+)?(?<body>.+)$", Opts);
        private static readonly Regex PrioritySuffixRegex = new Regex(@"\s+(?<p>critical|urgent|high|medium|normal|low)\s+priority$", Opts);
        private static readonly Regex BangPriorityRegex = new Regex(@"\s+(?<p>!critical|!urgent|!high|!low)$", Opts);
        private static readonly Regex ImportantSuffixRegex = new Regex(@"\s+(?<p>important)$", Opts);
        private static readonly Regex RecurrenceSuffixRegex = new Regex(@"\s+(?<rec>daily|weekly|monthly|weekdays|every\s+(?:day|weekday|week|month|sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat)(?:\s*(?:,|and)\s*(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat))*)$", Opts);
        // "every Friday 4pm", "every weekday at 9am": recurrence rule plus an optional trailing time of day.
        private static readonly Regex RecurrenceWithTimeSuffixRegex = new Regex(@"\s+(?<rec>every\s+(?:day|weekday|week|month|sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat)(?:\s*(?:,|and)\s*(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday|sun|mon|tue|wed|thu|fri|sat))*)(?:\s+(?:at\s+)?(?<time>(?:1[0-2]|0?[1-9])(?::[0-5]\d)?\s*(?:am|pm|a\.m\.|p\.m\.)|(?:[01]?\d|2[0-3]):[0-5]\d|noon|midnight))$", Opts);
        private static readonly Regex ProjectSuffixRegex = new Regex(@"\s+(?:in|under)\s+project\s+(?<p>.+)$", Opts);
        private static readonly Regex GoalSuffixRegex = new Regex(@"\s+(?:for|in|under)\s+goal\s+(?<g>.+)$", Opts);
        private static readonly Regex ForDurationSuffixRegex = new Regex(@"\s+for\s+(?<d>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)$", Opts);
        private static readonly Regex BracketDurationSuffixRegex = new Regex(@"\s*[\(\[]\s*(?<d>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)\s*[\)\]]$", Opts);

        private static readonly HashSet<string> PausePhrases = new HashSet<string>(new string[] { "stop talking", "be quiet", "silence", "stop speaking", "quiet", "stop" });
        private static readonly HashSet<string> HelpPhrases = new HashSet<string>(new string[] { "help", "what can you do", "commands", "what commands can i use", "how do i use this" });
        private static readonly HashSet<string> FocusPhrases = new HashSet<string>(new string[] { "what should i work on", "what should i work on now", "what should i do", "what should i do now", "what's next", "what is next", "focus", "what now", "what should i focus on", "what should i start with" });
        private static readonly HashSet<string> ListPhrases = new HashSet<string>(new string[] { "list tasks", "read my tasks", "show my tasks", "what are my tasks", "open tasks", "list my tasks" });
        private static readonly HashSet<string> BriefingAnyPhrases = new HashSet<string>(new string[] { "briefing", "give me a briefing", "daily briefing", "my briefing", "brief me", "status" });

        public static ParsedCommand Parse(string text, long now)
        {
            ParsedCommand cmd = new ParsedCommand();
            cmd.RawText = (text ?? "").Trim();
            string clean = Regex.Replace(cmd.RawText, @"[.!?]+$", "").Trim();
            clean = Regex.Replace(clean, @"\s+", " ");
            string normalized = clean.ToLowerInvariant();
            if (normalized.Length == 0)
            {
                cmd.Hint = "Say or type a command. For example: add task prepare lab report tomorrow.";
                return cmd;
            }

            if (PausePhrases.Contains(normalized)) { cmd.Intent = CommandIntent.Pause; return cmd; }
            if (HelpPhrases.Contains(normalized)) { cmd.Intent = CommandIntent.Help; return cmd; }

            // Persistent memory recall
            Match match = Regex.Match(clean, @"^(?:what do you remember|what do you know)(?:\s+about\s+(?<q>.+))?$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^recall\s+(?<q>.+)$", Opts);
            if (match.Success)
            {
                cmd.Intent = CommandIntent.Recall;
                cmd.Query = match.Groups["q"].Success ? match.Groups["q"].Value.Trim() : "";
                return cmd;
            }
            if (Regex.IsMatch(normalized, @"^what are my (?:preferences|memories|facts|notes|saved memories)$"))
            {
                cmd.Intent = CommandIntent.Recall;
                cmd.Query = "";
                return cmd;
            }

            // Briefings
            match = Regex.Match(normalized, @"^(?:give me (?:a |my )?|show me (?:a |my )?|start (?:the )?)?(?<k>morning|evening|weekly)\s+(?:briefing|review|summary)$", Opts);
            if (match.Success)
            {
                cmd.Intent = CommandIntent.Briefing;
                string k = match.Groups["k"].Value.ToLowerInvariant();
                cmd.BriefingKind = k == "morning" ? "Morning" : (k == "evening" ? "Evening" : "Weekly");
                return cmd;
            }
            if (BriefingAnyPhrases.Contains(normalized) || normalized == "evening review" || normalized == "weekly review")
            {
                cmd.Intent = CommandIntent.Briefing;
                cmd.BriefingKind = normalized == "evening review" ? "Evening" : (normalized == "weekly review" ? "Weekly" : "");
                return cmd;
            }

            // Local focus sessions and intentional breaks
            match = Regex.Match(clean, @"^(?:start|begin)\s+(?:a\s+)?focus(?:\s+(?:session|timer))?(?:\s+(?<rest>.+))?$", Opts);
            if (match.Success)
            {
                string rest = match.Groups["rest"].Success ? match.Groups["rest"].Value.Trim() : "";
                string title = "";
                int minutes = 0;
                if (rest.Length > 0)
                {
                    if (rest.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
                    {
                        string body = rest.Substring(3).Trim();
                        Match trailing = Regex.Match(body, @"^(?<title>.+?)\s+for\s+(?<dur>.+)$", Opts);
                        if (trailing.Success && DateParser.TryParseDuration(trailing.Groups["dur"].Value, out minutes))
                            title = trailing.Groups["title"].Value.Trim();
                        else
                            title = body;
                    }
                    else if (Regex.IsMatch(rest, @"^for\s+", Opts))
                    {
                        if (!DateParser.TryParseDuration(Regex.Replace(rest, @"^for\s+", "", Opts), out minutes))
                        {
                            cmd.Hint = "Say how long to focus, for example: start focus for 25 minutes.";
                            return cmd;
                        }
                    }
                    else if (!DateParser.TryParseDuration(rest, out minutes))
                        title = rest;
                }
                cmd.Intent = CommandIntent.StartFocus;
                cmd.Title = title;
                cmd.Minutes = FocusCoach.ClampFocusMinutes(minutes);
                return cmd;
            }
            match = Regex.Match(clean, @"^(?:take|start|have|need|let'?s\s+take)\s+(?:a\s+)?(?:(?<dur>short|quick|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m))\s+)?break$", Opts);
            if (match.Success)
            {
                int minutes = FocusCoach.DefaultBreakMinutes;
                if (match.Groups["dur"].Success)
                {
                    string dur = match.Groups["dur"].Value.Trim();
                    if (!dur.Equals("short", StringComparison.OrdinalIgnoreCase) && !dur.Equals("quick", StringComparison.OrdinalIgnoreCase)
                        && !DateParser.TryParseDuration(dur, out minutes))
                    {
                        cmd.Hint = "Say how long a break you want, for example: take a 10 minute break.";
                        return cmd;
                    }
                }
                cmd.Intent = CommandIntent.TakeBreak;
                cmd.Minutes = FocusCoach.ClampBreakMinutes(minutes);
                return cmd;
            }
            if (FocusPhrases.Contains(normalized))
            {
                cmd.Intent = CommandIntent.Focus;
                return cmd;
            }
            if (ListPhrases.Contains(normalized))
            {
                cmd.Intent = CommandIntent.ListTasks;
                return cmd;
            }

            // Agenda / schedule questions
            match = Regex.Match(clean, @"^(?:what(?:'s| is)\s+(?:on\s+)?(?:my\s+)?(?:calendar|schedule|agenda|plan)(?:\s+for)?|what(?:'s| is)\s+due|what do i have|agenda|schedule)(?:\s+(?<range>today|tomorrow|this week|next week|the next week|this coming week|week))?$", Opts);
            if (match.Success)
            {
                cmd.Intent = CommandIntent.Agenda;
                string range = match.Groups["range"].Success ? match.Groups["range"].Value.ToLowerInvariant() : "today";
                if (range.Contains("tomorrow")) cmd.Range = "tomorrow";
                else if (range.Contains("week")) cmd.Range = "week";
                else cmd.Range = "today";
                return cmd;
            }

            // Council mode
            match = Regex.Match(clean, @"^(?:council(?:\s+mode)?|ask the council)[:,]?\s+(?<q>.+)$", Opts);
            if (match.Success)
            {
                cmd.Intent = CommandIntent.Council;
                cmd.Query = match.Groups["q"].Value.Trim();
                return cmd;
            }

            // Persistent memory: remember that / remember: / remember I ... / note that
            match = Regex.Match(clean, @"^(?:remember|note)\s+(?:that\s+|about\s+|:\s*|this\s*:\s*)(?<body>.+)$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^(?:remember|note)\s+(?<body>(?:i|i'm|i am|my|we|our|there)\b.+)$", Opts);
            if (match.Success)
            {
                string body = match.Groups["body"].Value.Trim();
                cmd.Intent = CommandIntent.Remember;
                cmd.Text = body;
                cmd.Title = DeriveMemoryTitle(body);
                cmd.MemoryCategory = DeriveMemoryCategory(body);
                cmd.Importance = Regex.IsMatch(body, @"\b(always|never|important|must|prefer|hate|allergic|cannot|can't)\b", Opts) ? 4 : 3;
                return cmd;
            }

            // Projects, goals and events
            match = Regex.Match(clean, @"^(?:add|create|new)\s+project\s+(?<body>.+)$", Opts);
            if (match.Success) return ParseProjectBody(match.Groups["body"].Value.Trim(), now, cmd, false);

            match = Regex.Match(clean, @"^(?:(?:i\s+)?(?:complete|completed|finish|finished|close|closed))\s+project\s+(?<title>.+)$", Opts);
            if (match.Success) { cmd.Intent = CommandIntent.CompleteProject; cmd.Title = match.Groups["title"].Value.Trim(); return cmd; }

            match = Regex.Match(clean, @"^(?:add|create|new)\s+goal\s+(?<body>.+)$", Opts);
            if (match.Success) return ParseProjectBody(match.Groups["body"].Value.Trim(), now, cmd, true);

            match = Regex.Match(clean, @"^(?:(?:i\s+)?(?:complete|completed|finish|finished|achieve|achieved|close|closed))\s+goal\s+(?<title>.+)$", Opts);
            if (match.Success) { cmd.Intent = CommandIntent.CompleteGoal; cmd.Title = match.Groups["title"].Value.Trim(); return cmd; }

            match = Regex.Match(clean, @"^(?:add|create|schedule)\s+(?:an?\s+)?(?:event|appointment|meeting)\s+(?<body>.+)$", Opts);
            if (match.Success) return ParseEventBody(match.Groups["body"].Value.Trim(), now, cmd);

            // Progress logging (before completion/rescheduling so "worked on X for 45 minutes" wins)
            match = Regex.Match(clean, @"^(?:log|track|record)\s+(?<dur>.+?)\s+(?:on|for)\s+(?<title>.+)$", Opts);
            if (match.Success)
            {
                int minutes;
                if (DateParser.TryParseDuration(match.Groups["dur"].Value, out minutes) && match.Groups["title"].Value.Trim().Length > 0)
                {
                    cmd.Intent = CommandIntent.LogProgress;
                    cmd.Title = match.Groups["title"].Value.Trim();
                    cmd.Minutes = minutes;
                    return cmd;
                }
            }
            match = Regex.Match(clean, @"^(?:i\s+)?spent\s+(?<dur>.+?)\s+(?:on|doing)\s+(?<title>.+)$", Opts);
            if (match.Success)
            {
                int minutes;
                if (DateParser.TryParseDuration(match.Groups["dur"].Value, out minutes) && match.Groups["title"].Value.Trim().Length > 0)
                {
                    cmd.Intent = CommandIntent.LogProgress;
                    cmd.Title = match.Groups["title"].Value.Trim();
                    cmd.Minutes = minutes;
                    return cmd;
                }
            }
            match = Regex.Match(clean, @"^(?:i\s+)?(?:worked(?:\s+on)?|studied|practi[cs]ed|revised|reviewed|coded|wrote|read)\s+(?<title>.+?)\s+(?:for\s+)?(?<dur>(?:an?|one|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)(?:\s+(?:today|just now|so far|tonight))?$", Opts);
            if (match.Success)
            {
                int minutes;
                if (DateParser.TryParseDuration(match.Groups["dur"].Value, out minutes) && match.Groups["title"].Value.Trim().Length > 0)
                {
                    cmd.Intent = CommandIntent.LogProgress;
                    cmd.Title = match.Groups["title"].Value.Trim();
                    cmd.Minutes = minutes;
                    return cmd;
                }
            }
            match = Regex.Match(clean, @"^(?:i\s+)?(?:worked(?:\s+on)?|studied|practi[cs]ed|revised|reviewed)\s+(?<title>.+)$", Opts);
            if (match.Success)
            {
                string title = match.Groups["title"].Value.Trim().Replace(" for", "").Trim();
                cmd.Hint = "How long did you work on '" + title + "'? Say: worked on " + title + " for 45 minutes.";
                return cmd;
            }

            // Completion
            match = Regex.Match(clean, @"^(?:complete|finish|mark done|done with|i finished|i completed|finished|completed)\s+(?<title>.+)$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^mark\s+(?<title>.+?)\s+(?:done|complete|completed|as done)$", Opts);
            if (match.Success) { cmd.Intent = CommandIntent.CompleteTask; cmd.Title = match.Groups["title"].Value.Trim(); return cmd; }

            // Rescheduling
            match = Regex.Match(clean, @"^(?:move|reschedule|postpone|push|delay)\s+(?<title>.+?)\s+(?:to|until|for)\s+(?<date>.+)$", Opts);
            if (match.Success)
            {
                long due; bool hasTime;
                if (DateParser.TryParseDateTime(match.Groups["date"].Value, now, 18 * 60, out due, out hasTime))
                {
                    cmd.Intent = CommandIntent.RescheduleTask;
                    cmd.Title = match.Groups["title"].Value.Trim();
                    cmd.DueAt = due;
                    return cmd;
                }
                cmd.Hint = "I couldn't understand the new date. Try: move " + match.Groups["title"].Value.Trim() + " to Friday, or to 2027-01-15 at 3pm.";
                return cmd;
            }

            // Priority changes
            match = Regex.Match(clean, @"^(?:make|set|mark)\s+(?<title>.+?)\s+(?:as\s+)?(?<p>critical|urgent|high|medium|normal|low)(?:\s+priority)?$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^(?:set|change)\s+priority\s+(?:of|for)\s+(?<title>.+?)\s+to\s+(?<p>critical|urgent|high|medium|normal|low)$", Opts);
            if (match.Success)
            {
                cmd.Intent = CommandIntent.SetPriority;
                cmd.Title = match.Groups["title"].Value.Trim();
                cmd.Importance = ImportanceFromWord(match.Groups["p"].Value);
                return cmd;
            }

            // Estimate changes
            match = Regex.Match(clean, @"^(?:set|change)\s+(?:the\s+)?estimate\s+(?:for|of)\s+(?<title>.+?)\s+to\s+(?<dur>.+)$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^(?<title>.+?)\s+will\s+take\s+(?<dur>.+)$", Opts);
            if (!match.Success) match = Regex.Match(clean, @"^estimate\s+(?<title>.+?)\s+at\s+(?<dur>.+)$", Opts);
            if (match.Success)
            {
                int minutes;
                if (DateParser.TryParseDuration(match.Groups["dur"].Value, out minutes))
                {
                    cmd.Intent = CommandIntent.SetEstimate;
                    cmd.Title = match.Groups["title"].Value.Trim();
                    cmd.EstimateMinutes = minutes;
                    return cmd;
                }
            }

            // Deletion / forgetting
            match = Regex.Match(clean, @"^(?:delete|remove|cancel|drop)\s+(?:the\s+)?(?:task\s+)?(?<title>.+)$", Opts);
            if (match.Success) { cmd.Intent = CommandIntent.DeleteTask; cmd.Title = match.Groups["title"].Value.Trim(); return cmd; }
            match = Regex.Match(clean, @"^forget\s+(?:task\s+)?(?<title>.+)$", Opts);
            if (match.Success) { cmd.Intent = CommandIntent.Forget; cmd.Title = match.Groups["title"].Value.Trim(); return cmd; }

            // Task creation
            match = CreateTaskRegex.Match(clean);
            if (match.Success)
            {
                string body = match.Groups["body"].Value.Trim();
                string verb = match.Groups["verb"].Value.ToLowerInvariant();
                if (verb == "remember" && body.StartsWith("to ", StringComparison.OrdinalIgnoreCase))
                    body = body.Substring(3).Trim();
                return ParseTaskBody(body, now, cmd);
            }

            cmd.Hint = UnknownHint;
            return cmd;
        }

        private static int ImportanceFromWord(string word)
        {
            switch ((word ?? "").Trim().ToLowerInvariant().TrimStart('!'))
            {
                case "critical":
                case "urgent": return 5;
                case "high":
                case "important": return 4;
                case "low": return 2;
                case "medium":
                case "normal": return 3;
                default: return 3;
            }
        }

        private static string DeriveMemoryTitle(string body)
        {
            string text = Regex.Replace(body ?? "", @"\s+", " ").Trim();
            text = Regex.Replace(text, @"^(?:i am|i'm|i)\s+", "", RegexOptions.IgnoreCase);
            text = text.TrimEnd('.', '!', '?');
            string[] words = text.Split(' ');
            if (words.Length > 8) text = String.Join(" ", words.Take(8).ToArray()) + "…";
            if (text.Length == 0) return "Note";
            return Char.ToUpperInvariant(text[0]) + (text.Length > 1 ? text.Substring(1) : "");
        }

        private static string DeriveMemoryCategory(string body)
        {
            string text = (body ?? "").ToLowerInvariant();
            if (Regex.IsMatch(text, @"\b(prefer|prefers|like|likes|love|loves|hate|hates|dislike|favorite|favourite|rather|avoid|avoiding|comfortable)\b")) return "preference";
            if (Regex.IsMatch(text, @"\b(every day|every morning|every night|every week|usually|routine|habit|daily|weekly)\b")) return "routine";
            if (Regex.IsMatch(text, @"\b(can't|cannot|unable|allergic|allergy|never|must not|deadline|constraint|only available|not available)\b")) return "constraint";
            return "fact";
        }

        private static ParsedCommand ParseProjectBody(string body, long now, ParsedCommand cmd, bool isGoal)
        {
            string text = Regex.Replace(body ?? "", @"\s+", " ").Trim();
            int importance = 3;
            long due = 0;
            string goalTitle = "";
            bool changed = true;
            int guard = 0;
            while (changed && guard++ < 8)
            {
                changed = false;
                Match match = PrioritySuffixRegex.Match(text);
                if (!match.Success) match = ImportantSuffixRegex.Match(text);
                if (!match.Success) match = BangPriorityRegex.Match(text);
                if (match.Success && match.Index > 0)
                {
                    importance = ImportanceFromWord(match.Groups["p"].Value);
                    text = text.Substring(0, match.Index).Trim();
                    changed = true;
                    continue;
                }
                if (!isGoal)
                {
                    match = GoalSuffixRegex.Match(text);
                    if (match.Success && match.Index > 0)
                    {
                        goalTitle = match.Groups["g"].Value.Trim();
                        text = text.Substring(0, match.Index).Trim();
                        changed = true;
                        continue;
                    }
                }
                long parsed; string remaining; bool hasTime;
                if (DateParser.ExtractTrailingDate(text, now, 18 * 60, out parsed, out remaining, out hasTime))
                {
                    due = parsed;
                    text = remaining;
                    changed = true;
                    continue;
                }
            }
            if (text.Length == 0)
            {
                cmd.Intent = CommandIntent.Unknown;
                cmd.Hint = isGoal ? "What should the goal be called? Example: add goal finish thesis by 2027-06-30." : "What should the project be called? Example: add project Thesis due 2027-03-30 important.";
                return cmd;
            }
            cmd.Intent = isGoal ? CommandIntent.CreateGoal : CommandIntent.CreateProject;
            cmd.Title = text;
            cmd.Importance = importance;
            cmd.DueAt = due;
            cmd.GoalTitle = goalTitle;
            return cmd;
        }

        private static ParsedCommand ParseEventBody(string body, long now, ParsedCommand cmd)
        {
            string text = Regex.Replace(body ?? "", @"\s+", " ").Trim();
            int duration = 0;
            Match durationMatch = ForDurationSuffixRegex.Match(text);
            if (durationMatch.Success && durationMatch.Index > 0)
            {
                int minutes;
                if (DateParser.TryParseDuration(durationMatch.Groups["d"].Value, out minutes))
                {
                    duration = minutes;
                    text = text.Substring(0, durationMatch.Index).Trim();
                }
            }

            Match split = Regex.Match(text, @"^(?<left>.+?)\s+(?:to|until|-)\s+(?<right>.+)$", Opts);
            if (split.Success)
            {
                string left = split.Groups["left"].Value.Trim();
                string right = split.Groups["right"].Value.Trim();
                long start; string title; bool hasTime;
                if (DateParser.ExtractTrailingDate(left, now, 9 * 60, out start, out title, out hasTime) && title.Trim().Length > 0)
                {
                    int endMinute;
                    long end = 0;
                    if (DateParser.TryParseTime(right, out endMinute))
                    {
                        DateTime startLocal = TimeUtil.MillsToLocal(start);
                        DateTime endLocal = startLocal.Date.AddMinutes(endMinute);
                        if (endLocal <= startLocal) endLocal = endLocal.AddDays(1);
                        end = TimeUtil.DateTimeToMillis(endLocal);
                    }
                    else
                    {
                        long parsedEnd; bool endHasTime;
                        if (DateParser.TryParseDateTime(right, now, 10 * 60, out parsedEnd, out endHasTime) && parsedEnd > start)
                            end = parsedEnd;
                    }
                    if (end > start)
                    {
                        if (duration > 0) end = start + duration * 60000L;
                        cmd.Intent = CommandIntent.CreateEvent;
                        cmd.Title = title.Trim();
                        cmd.StartAt = start;
                        cmd.EndAt = end;
                        cmd.AllDay = false;
                        return cmd;
                    }
                }
            }

            long startAt; string remaining; bool explicitTime;
            if (DateParser.ExtractTrailingDate(text, now, 9 * 60, out startAt, out remaining, out explicitTime) && remaining.Trim().Length > 0)
            {
                cmd.Intent = CommandIntent.CreateEvent;
                cmd.Title = remaining.Trim();
                if (explicitTime)
                {
                    cmd.StartAt = startAt;
                    cmd.EndAt = startAt + (duration > 0 ? duration : 60) * 60000L;
                    cmd.AllDay = false;
                    return cmd;
                }
                if (duration > 0)
                {
                    DateTime morning = TimeUtil.DateOnly(startAt).AddHours(9);
                    cmd.StartAt = TimeUtil.DateTimeToMillis(morning);
                    cmd.EndAt = cmd.StartAt + duration * 60000L;
                    cmd.AllDay = false;
                    return cmd;
                }
                DateTime day = TimeUtil.DateOnly(startAt);
                cmd.StartAt = TimeUtil.DayStart(day);
                cmd.EndAt = TimeUtil.DayStart(day.AddDays(1));
                cmd.AllDay = true;
                return cmd;
            }
            cmd.Intent = CommandIntent.Unknown;
            cmd.Hint = "When is the event? Try: add event Dentist tomorrow 3pm to 4pm.";
            return cmd;
        }

        private static ParsedCommand ParseTaskBody(string body, long now, ParsedCommand cmd)
        {
            string text = Regex.Replace(body ?? "", @"\s+", " ").Trim();
            int importance = 3;
            int estimate = 0;
            long dueAt = 0;
            string projectTitle = "";
            string recurrence = "";
            bool changed = true;
            int guard = 0;
            while (changed && guard++ < 10)
            {
                changed = false;

                Match match = PrioritySuffixRegex.Match(text);
                if (!match.Success) match = BangPriorityRegex.Match(text);
                if (!match.Success) match = ImportantSuffixRegex.Match(text);
                if (match.Success && match.Index > 0)
                {
                    importance = ImportanceFromWord(match.Groups["p"].Value);
                    text = text.Substring(0, match.Index).Trim();
                    changed = true;
                    continue;
                }

                match = RecurrenceWithTimeSuffixRegex.Match(text);
                if (match.Success && match.Index > 0 && recurrence.Length == 0)
                {
                    string normalizedWithTime = RecurrenceRules.Normalize(match.Groups["rec"].Value);
                    if (normalizedWithTime.Length > 0)
                    {
                        recurrence = normalizedWithTime;
                        int ruleMinute;
                        if (dueAt == 0 && match.Groups["time"].Success && DateParser.TryParseTime(match.Groups["time"].Value, out ruleMinute))
                            dueAt = RecurrenceRules.FirstDue(normalizedWithTime, now, ruleMinute);
                        text = text.Substring(0, match.Index).Trim();
                        changed = true;
                        continue;
                    }
                }

                match = RecurrenceSuffixRegex.Match(text);
                if (match.Success && match.Index > 0)
                {
                    string normalizedRule = RecurrenceRules.Normalize(match.Groups["rec"].Value);
                    if (normalizedRule.Length > 0 && recurrence.Length == 0)
                    {
                        recurrence = normalizedRule;
                        text = text.Substring(0, match.Index).Trim();
                        changed = true;
                        continue;
                    }
                }

                match = ProjectSuffixRegex.Match(text);
                if (match.Success && match.Index > 0 && match.Groups["p"].Value.Trim().Length > 0 && projectTitle.Length == 0)
                {
                    // The project suffix is greedy, so trailing modifiers written after the project name
                    // (for example "in project Thesis tomorrow for 30 minutes") are peeled off here.
                    string projectValue = match.Groups["p"].Value.Trim();
                    string beforeProject = text.Substring(0, match.Index).Trim();
                    bool peeled = true;
                    int peelGuard = 0;
                    while (peeled && peelGuard++ < 6)
                    {
                        peeled = false;
                        if (estimate == 0)
                        {
                            Match innerDuration = ForDurationSuffixRegex.Match(projectValue);
                            if (!innerDuration.Success) innerDuration = BracketDurationSuffixRegex.Match(projectValue);
                            if (innerDuration.Success && innerDuration.Index > 0)
                            {
                                int minutes;
                                if (DateParser.TryParseDuration(innerDuration.Groups["d"].Value, out minutes))
                                {
                                    estimate = minutes;
                                    projectValue = projectValue.Substring(0, innerDuration.Index).Trim();
                                    peeled = true;
                                    continue;
                                }
                            }
                        }
                        if (dueAt == 0)
                        {
                            long peeledDue; string projectRemainder; bool peeledHasTime;
                            if (DateParser.ExtractTrailingDate(projectValue, now, 18 * 60, out peeledDue, out projectRemainder, out peeledHasTime)
                                && projectRemainder.Trim().Length > 0)
                            {
                                dueAt = peeledDue;
                                projectValue = projectRemainder.Trim();
                                peeled = true;
                                continue;
                            }
                        }
                    }
                    if (projectValue.Length > 0)
                    {
                        projectTitle = projectValue;
                        text = beforeProject;
                        changed = true;
                        continue;
                    }
                }

                if (estimate == 0)
                {
                    match = ForDurationSuffixRegex.Match(text);
                    if (!match.Success) match = BracketDurationSuffixRegex.Match(text);
                    if (match.Success && match.Index > 0)
                    {
                        int minutes;
                        if (DateParser.TryParseDuration(match.Groups["d"].Value, out minutes))
                        {
                            estimate = minutes;
                            text = text.Substring(0, match.Index).Trim();
                            changed = true;
                            continue;
                        }
                    }
                }

                if (dueAt == 0)
                {
                    long parsedDue; string remaining; bool hasTime;
                    if (DateParser.ExtractTrailingDate(text, now, 18 * 60, out parsedDue, out remaining, out hasTime))
                    {
                        dueAt = parsedDue;
                        text = remaining;
                        changed = true;
                        continue;
                    }
                }
            }

            if (text.Length == 0)
            {
                cmd.Intent = CommandIntent.Unknown;
                cmd.Hint = "What should the task be called? Example: add task prepare lab report tomorrow.";
                return cmd;
            }
            if (recurrence.Length > 0 && dueAt == 0)
                dueAt = RecurrenceRules.FirstDue(recurrence, now, 18 * 60);

            cmd.Intent = CommandIntent.CreateTask;
            cmd.Title = text.Trim();
            cmd.DueAt = dueAt;
            cmd.Importance = importance;
            cmd.EstimateMinutes = estimate;
            cmd.ProjectTitle = projectTitle;
            cmd.Recurrence = recurrence;
            return cmd;
        }
    }
}
