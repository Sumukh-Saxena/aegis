using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    public sealed class ImportedTask
    {
        public ImportedTask()
        {
            Title = "";
            Notes = "";
        }

        public string Title { get; set; }
        public string Notes { get; set; }
        public int EstimateMinutes { get; set; }
        public long DueAt { get; set; }
        public int Importance { get; set; }
        public bool Completed { get; set; }
        public int LineNumber { get; set; }
    }

    public sealed class ImportResult
    {
        public ImportResult()
        {
            ProjectTitle = "Imported plan";
            Tasks = new List<ImportedTask>();
            Warnings = new List<string>();
        }

        public string ProjectTitle { get; set; }
        public long ProjectDeadline { get; set; }
        public List<ImportedTask> Tasks { get; set; }
        public List<string> Warnings { get; set; }
    }

    public sealed class ImportApplicationResult
    {
        public string ProjectId { get; set; }
        public string ProjectTitle { get; set; }
        public bool CreatedProject { get; set; }
        public int TasksAdded { get; set; }
        public int CompletedTasks { get; set; }
        public int SkippedDuplicates { get; set; }
    }

    /// <summary>
    /// Parses Markdown checklists, bullet/numbered lists and roadmap-style headings into a project with tasks.
    /// Recognised hints inside a line: [ ] / [x], (90 min), [2h], - 45 minutes, due 2027-01-10, by Friday,
    /// (high priority), !urgent. Headings starting with Week/Phase/Module/Milestone/Sprint become sections
    /// recorded in task notes.
    /// </summary>
    public static class ImportParser
    {
        private static readonly Regex HeadingRegex = new Regex(@"^(?<hashes>#{1,6})\s+(?<text>.+?)\s*#*$", RegexOptions.Compiled);
        private static readonly Regex CheckboxRegex = new Regex(@"^(?:[-*+]|\d+[.)])\s+\[(?<mark>[ xX])\]\s+(?<body>.+)$", RegexOptions.Compiled);
        private static readonly Regex ListRegex = new Regex(@"^(?:[-*+]|\d+[.)])\s+(?<body>.+)$", RegexOptions.Compiled);
        private static readonly Regex SectionLikeRegex = new Regex(@"^(?:week|phase|module|milestone|sprint|stage|part|unit)\s+\d+\b.{0,80}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DurationInBrackets = new Regex(@"[\(\[]\s*(?:~|about\s+|approx\.?\s+)?(?<d>(?:an?|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)\s*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DurationAfterDash = new Regex(@"\s+[-–—|]\s+(?<d>(?:an?|half an?)\s+hour|\d+(?:\.\d+)?\s*(?:hours?|hrs?|hr|h|minutes?|mins?|min|m)(?:\s+(?:and\s+)?\d+\s*(?:minutes?|mins?|min|m))?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PriorityParen = new Regex(@"\s*\(\s*(?<p>high|medium|low|urgent|critical)\s+priority\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PriorityBang = new Regex(@"\s*!(?<p>high|medium|low|urgent|critical)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DueInParens = new Regex(@"[\(\[]\s*(?<d>(?:due|by)\s+[^\)\]]+?)\s*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static ImportResult Parse(string text, long now)
        {
            ImportResult result = new ImportResult();
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string projectTitle = "";
            string currentSection = "";
            int lineNumber = 0;

            foreach (string rawLine in lines)
            {
                lineNumber++;
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("```", StringComparison.Ordinal)) continue;

                Match heading = HeadingRegex.Match(line);
                if (heading.Success)
                {
                    string headingText = CleanInline(heading.Groups["text"].Value);
                    if (projectTitle.Length == 0)
                    {
                        long projectDue; string remainingTitle; bool hasTime;
                        if (DateParser.ExtractTrailingDate(headingText, now, 18 * 60, out projectDue, out remainingTitle, out hasTime) && remainingTitle.Trim().Length > 0)
                        {
                            projectTitle = remainingTitle.Trim();
                            result.ProjectDeadline = projectDue;
                        }
                        else
                        {
                            projectTitle = headingText;
                        }
                    }
                    else
                    {
                        currentSection = headingText;
                    }
                    continue;
                }

                Match checkbox = CheckboxRegex.Match(line);
                Match list = checkbox.Success ? Match.Empty : ListRegex.Match(line);
                if (checkbox.Success || list.Success)
                {
                    bool completed = checkbox.Success && checkbox.Groups["mark"].Value.Trim().ToLowerInvariant() == "x";
                    string body = checkbox.Success ? checkbox.Groups["body"].Value : list.Groups["body"].Value;
                    ImportedTask task = ParseTaskLine(body, currentSection, now, lineNumber);
                    if (task == null)
                    {
                        result.Warnings.Add("Line " + lineNumber + ": could not read a task title; skipped.");
                        continue;
                    }
                    task.Completed = completed;
                    result.Tasks.Add(task);
                    continue;
                }

                if (SectionLikeRegex.IsMatch(line))
                {
                    currentSection = CleanInline(line);
                    continue;
                }
                // Plain paragraph lines are treated as description text, not tasks.
            }

            result.ProjectTitle = projectTitle.Length > 0 ? projectTitle : "Imported plan";
            if (result.Tasks.Count == 0)
                result.Warnings.Add("No checklist, bullet or numbered items were found. Use lines like: - [ ] Read chapter 1 (45 min) due 2027-01-10");
            return result;
        }

        private static string CleanInline(string value)
        {
            string text = (value ?? "").Replace("**", "").Replace("__", "").Replace("`", "");
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        private static ImportedTask ParseTaskLine(string body, string section, long now, int lineNumber)
        {
            string text = CleanInline(body);
            if (text.Length == 0) return null;
            int estimate = 0;
            int importance = 3;
            long dueAt = 0;

            Match priority = PriorityParen.Match(text);
            if (!priority.Success) priority = PriorityBang.Match(text);
            if (priority.Success)
            {
                string word = priority.Groups["p"].Value.ToLowerInvariant();
                importance = (word == "urgent" || word == "critical") ? 5 : (word == "high" ? 4 : (word == "low" ? 2 : 3));
                text = (text.Substring(0, priority.Index) + " " + text.Substring(priority.Index + priority.Length)).Trim();
            }

            Match duration = DurationInBrackets.Match(text);
            if (duration.Success)
            {
                int minutes;
                if (DateParser.TryParseDuration(duration.Groups["d"].Value, out minutes))
                {
                    estimate = minutes;
                    text = (text.Substring(0, duration.Index) + " " + text.Substring(duration.Index + duration.Length)).Trim();
                }
            }
            // The due date is extracted before the trailing "- 45 minutes" duration so that both styles work:
            // "Watch lecture 1 - 45 minutes due Friday" and "Read chapter 1 - 45 minutes".
            text = DueInParens.Replace(text, " ${d} ");
            text = Regex.Replace(text, @"\s+", " ").Trim();
            long parsedDue; string remaining; bool hasTime;
            if (DateParser.ExtractTrailingDate(text, now, 18 * 60, out parsedDue, out remaining, out hasTime))
            {
                dueAt = parsedDue;
                text = remaining;
            }

            duration = DurationAfterDash.Match(text);
            if (duration.Success && estimate == 0)
            {
                int minutes;
                if (DateParser.TryParseDuration(duration.Groups["d"].Value, out minutes))
                {
                    estimate = minutes;
                    text = text.Substring(0, duration.Index).Trim();
                }
            }

            text = text.Trim().TrimEnd('-', '–', '—', ':', '|', ',').Trim();
            if (text.Length == 0) return null;
            if (text.Length > 1 && (text[0] == '(' || text[0] == '[') && (text[text.Length - 1] == ')' || text[text.Length - 1] == ']'))
                text = text.Substring(1, text.Length - 2).Trim();
            if (text.Length == 0) return null;

            ImportedTask task = new ImportedTask();
            task.Title = text;
            task.EstimateMinutes = estimate;
            task.DueAt = dueAt;
            task.Importance = importance;
            task.Notes = section.Length > 0 ? "Section: " + section : "";
            task.LineNumber = lineNumber;
            return task;
        }

        public static ImportApplicationResult Apply(AegisState state, ImportResult result, long now, string source)
        {
            ImportApplicationResult applied = new ImportApplicationResult();
            string projectTitle = String.IsNullOrWhiteSpace(result.ProjectTitle) ? "Imported plan" : result.ProjectTitle.Trim();
            ProjectItem project = state.FindProjectByTitle(projectTitle);
            if (project == null)
            {
                project = new ProjectItem();
                project.Title = projectTitle;
                project.Deadline = result.ProjectDeadline;
                project.Status = "active";
                project.Importance = 3;
                project.CreatedAt = now;
                project.UpdatedAt = now;
                state.Projects.Add(project);
                applied.CreatedProject = true;
            }
            else if (result.ProjectDeadline > 0 && project.Deadline == 0)
            {
                project.Deadline = result.ProjectDeadline;
                project.UpdatedAt = now;
            }
            applied.ProjectId = project.Id;
            applied.ProjectTitle = project.Title;

            foreach (ImportedTask imported in result.Tasks)
            {
                bool duplicate = state.Tasks.Any(t => !t.Deleted && t.ProjectId == project.Id && String.Equals(t.Title, imported.Title, StringComparison.OrdinalIgnoreCase));
                if (duplicate)
                {
                    applied.SkippedDuplicates++;
                    continue;
                }
                TaskItem task = new TaskItem();
                task.Title = imported.Title;
                task.Notes = imported.Notes ?? "";
                task.ProjectId = project.Id;
                task.Importance = StateQuery.ClampImportance(imported.Importance);
                task.EstimateMinutes = Math.Max(0, imported.EstimateMinutes);
                task.DueAt = imported.DueAt;
                task.Status = imported.Completed ? "done" : "open";
                task.CompletedAt = imported.Completed ? now : 0;
                task.Source = String.IsNullOrEmpty(source) ? "import" : source;
                task.CreatedAt = now;
                task.UpdatedAt = now;
                state.Tasks.Add(task);
                applied.TasksAdded++;
                if (imported.Completed) applied.CompletedTasks++;
            }
            return applied;
        }
    }
}
