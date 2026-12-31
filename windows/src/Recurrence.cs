using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Aegis.Windows
{
    /// <summary>
    /// Materializes independent recurring occurrences from RecurringSeries definitions.
    /// Occurrences have deterministic IDs derived from (SeriesId, OccurrenceKey) so that
    /// sync, restarts, and repeated planning never create duplicates.
    /// Migrates legacy TaskItem.Recurrence fields cleanly without losing history.
    /// </summary>
    public static class RecurrenceEngine
    {
        private const int MaxBacklogCarry = 2;

        /// <summary>Deterministic ID so two devices materializing the same occurrence converge during LWW sync.</summary>
        public static string OccurrenceTaskId(string seriesId, string occurrenceKey)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("aegis-occ:" + (seriesId ?? "") + ":" + (occurrenceKey ?? "")));
                StringBuilder sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Migrates legacy open tasks that carry a TaskItem.Recurrence string without a SeriesId.</summary>
        public static int MigrateLegacyTasks(AegisState state, long now)
        {
            if (state == null) return 0;
            int migrated = 0;
            foreach (TaskItem task in state.Tasks.Where(t => !t.Deleted && !String.IsNullOrEmpty(t.Recurrence) && String.IsNullOrEmpty(t.SeriesId)).ToList())
            {
                string rule = RecurrenceRules.Normalize(task.Recurrence);
                if (rule.Length == 0) continue;
                RecurringSeries series = new RecurringSeries();
                series.Title = task.Title;
                series.Notes = task.Notes;
                series.ProjectId = task.ProjectId;
                series.GoalId = task.GoalId;
                series.Importance = task.Importance;
                series.EstimateMinutes = task.EstimateMinutes;
                series.Recurrence = rule;
                series.Interval = 1;
                series.DueMinuteOfDay = task.DueAt > 0 ? TimeUtil.MinuteOfDay(task.DueAt) : 18 * 60;
                series.StartDate = task.DueAt > 0 ? TimeUtil.DateKey(task.DueAt) : TimeUtil.DateKey(now);
                series.Energy = task.Energy;
                series.Fixed = task.Fixed;
                series.Tags = new List<string>(task.Tags ?? new List<string>());
                series.MissedPolicy = "skip";
                series.CreatedAt = task.CreatedAt > 0 ? task.CreatedAt : now;
                series.UpdatedAt = now;
                state.RecurringSeries.Add(series);

                task.SeriesId = series.Id;
                task.OccurrenceKey = task.DueAt > 0 ? TimeUtil.DateKey(task.DueAt) : TimeUtil.DateKey(now);
                task.UpdatedAt = now;
                migrated++;
            }
            return migrated;
        }

        /// <summary>
        /// Ensures all occurrences for active series exist within [today, today + horizonDays - 1]
        /// and applies MissedPolicy to past open occurrences without creating an overwhelming backlog.
        /// </summary>
        public static int Materialize(AegisState state, long now, int horizonDays)
        {
            if (state == null) return 0;
            if (horizonDays < 1) horizonDays = 7;
            if (horizonDays > 60) horizonDays = 60;

            int changed = MigrateLegacyTasks(state, now);
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            string todayKey = TimeUtil.DateKey(today);

            // Index existing occurrences by (SeriesId, OccurrenceKey) for O(1) duplicate prevention.
            Dictionary<string, TaskItem> existingByKey = new Dictionary<string, TaskItem>(StringComparer.Ordinal);
            foreach (TaskItem t in state.Tasks)
            {
                if (!String.IsNullOrEmpty(t.SeriesId) && !String.IsNullOrEmpty(t.OccurrenceKey))
                {
                    string key = t.SeriesId + "|" + t.OccurrenceKey;
                    if (!existingByKey.ContainsKey(key)) existingByKey[key] = t;
                }
            }

            foreach (RecurringSeries series in state.RecurringSeries.Where(s => !s.Deleted))
            {
                if (series.Paused)
                {
                    if (series.PausedUntil > 0 && series.PausedUntil <= now)
                    {
                        series.Paused = false;
                        series.PausedUntil = 0;
                        series.UpdatedAt = now;
                    }
                    else continue;
                }

                // Apply missed-occurrence policy to past open occurrences of this series.
                changed += ApplyMissedPolicy(state, series, today, now);

                DateTime startDate = ParseDateOr(series.StartDate, today);
                DateTime endDate = String.IsNullOrEmpty(series.EndDate) ? DateTime.MaxValue : ParseDateOr(series.EndDate, DateTime.MaxValue);
                string rule = RecurrenceRules.Normalize(series.Recurrence);
                if (rule.Length == 0) continue;

                for (int offset = 0; offset < horizonDays; offset++)
                {
                    DateTime date = today.AddDays(offset);
                    if (date < startDate || date > endDate) continue;
                    if (!MatchesDate(rule, series.Interval, startDate, date)) continue;

                    string occKey = TimeUtil.DateKey(date);
                    if (series.Exceptions != null && series.Exceptions.Contains(occKey)) continue;
                    if (existingByKey.ContainsKey(series.Id + "|" + occKey)) continue;

                    string detId = OccurrenceTaskId(series.Id, occKey);
                    if (state.Tasks.Any(t => t.Id == detId)) continue;

                    TaskItem occ = new TaskItem();
                    occ.Id = detId;
                    occ.Title = series.Title;
                    occ.Notes = series.Notes;
                    occ.ProjectId = series.ProjectId;
                    occ.GoalId = series.GoalId;
                    occ.Importance = StateQuery.ClampImportance(series.Importance);
                    occ.EstimateMinutes = Math.Max(0, series.EstimateMinutes);
                    occ.DueAt = TimeUtil.DateTimeToMillis(date.AddMinutes(Math.Max(0, Math.Min(1439, series.DueMinuteOfDay))));
                    occ.Recurrence = rule;
                    occ.SeriesId = series.Id;
                    occ.OccurrenceKey = occKey;
                    occ.Energy = String.IsNullOrEmpty(series.Energy) ? "any" : series.Energy;
                    occ.Fixed = series.Fixed;
                    occ.Tags = new List<string>(series.Tags ?? new List<string>());
                    occ.Status = "open";
                    occ.Source = "recurrence";
                    occ.CreatedAt = now;
                    occ.UpdatedAt = now;
                    state.Tasks.Add(occ);
                    existingByKey[series.Id + "|" + occKey] = occ;
                    changed++;
                }
            }
            return changed;
        }

        private static int ApplyMissedPolicy(AegisState state, RecurringSeries series, DateTime today, long now)
        {
            string policy = (series.MissedPolicy ?? "skip").Trim().ToLowerInvariant();
            List<TaskItem> missed = state.Tasks
                .Where(t => t.IsOpen && t.SeriesId == series.Id && t.DueAt > 0 && TimeUtil.DateOnly(t.DueAt) < today)
                .OrderByDescending(t => t.DueAt)
                .ToList();
            if (missed.Count == 0) return 0;

            int changed = 0;
            if (policy == "skip")
            {
                foreach (TaskItem t in missed)
                {
                    t.Status = "cancelled";
                    t.Notes = AppendNote(t.Notes, "Skipped automatically (missed-occurrence policy: skip).");
                    t.UpdatedAt = now;
                    changed++;
                }
            }
            else if (policy == "carry")
            {
                // Keep at most the most recent missed occurrence carried forward to today; cancel older ones.
                TaskItem latest = missed[0];
                DateTime carriedDue = today.AddMinutes(Math.Max(0, Math.Min(1439, series.DueMinuteOfDay)));
                long carriedMs = TimeUtil.DateTimeToMillis(carriedDue);
                if (latest.DueAt != carriedMs)
                {
                    latest.DueAt = carriedMs;
                    latest.ReminderSentAt = 0;
                    latest.RescheduleCount++;
                    latest.UpdatedAt = now;
                    changed++;
                }
                for (int i = 1; i < missed.Count; i++)
                {
                    missed[i].Status = "cancelled";
                    missed[i].Notes = AppendNote(missed[i].Notes, "Dropped older missed occurrence to avoid backlog.");
                    missed[i].UpdatedAt = now;
                    changed++;
                }
            }
            else if (policy == "accumulate")
            {
                // Cap active missed occurrences to MaxBacklogCarry to prevent unrealistic pile-up.
                for (int i = MaxBacklogCarry; i < missed.Count; i++)
                {
                    missed[i].Status = "cancelled";
                    missed[i].Notes = AppendNote(missed[i].Notes, "Capped backlog (older missed occurrence archived).");
                    missed[i].UpdatedAt = now;
                    changed++;
                }
            }
            else if (policy == "review")
            {
                foreach (TaskItem t in missed)
                {
                    if (!t.Tags.Any(tag => String.Equals(tag, "needs-review", StringComparison.OrdinalIgnoreCase)))
                    {
                        t.Tags.Add("needs-review");
                        t.UpdatedAt = now;
                        changed++;
                    }
                }
            }
            return changed;
        }

        private static bool MatchesDate(string rule, int interval, DateTime startDate, DateTime date)
        {
            int step = Math.Max(1, interval);
            int daysSince = (int)(date.Date - startDate.Date).TotalDays;
            if (daysSince < 0) return false;

            if (rule == "daily") return daysSince % step == 0;
            if (rule == "weekdays")
            {
                int iso = TimeUtil.IsoWeekday(date);
                return iso >= 1 && iso <= 5 && (daysSince / 7) % step == 0;
            }
            if (rule == "weekly")
            {
                return date.DayOfWeek == startDate.DayOfWeek && (daysSince / 7) % step == 0;
            }
            if (rule == "monthly")
            {
                int months = (date.Year - startDate.Year) * 12 + (date.Month - startDate.Month);
                if (months < 0 || months % step != 0) return false;
                int targetDay = Math.Min(startDate.Day, DateTime.DaysInMonth(date.Year, date.Month));
                return date.Day == targetDay;
            }
            if (rule.StartsWith("weekly:", StringComparison.Ordinal))
            {
                string[] tokens = rule.Substring("weekly:".Length).Split(',');
                string[] dayTokens = { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
                string todayToken = dayTokens[(int)date.DayOfWeek];
                bool dayMatch = tokens.Any(tok => String.Equals(tok.Trim(), todayToken, StringComparison.OrdinalIgnoreCase));
                return dayMatch && (daysSince / 7) % step == 0;
            }
            return false;
        }

        /// <summary>Skips a single occurrence of a recurring series and cancels its materialized task if present.</summary>
        public static bool SkipOccurrence(AegisState state, string seriesId, string occurrenceKey, long now)
        {
            RecurringSeries series = state.RecurringSeries.FirstOrDefault(s => !s.Deleted && s.Id == seriesId);
            if (series == null || String.IsNullOrEmpty(occurrenceKey)) return false;
            if (series.Exceptions == null) series.Exceptions = new List<string>();
            if (!series.Exceptions.Contains(occurrenceKey))
            {
                series.Exceptions.Add(occurrenceKey);
                series.UpdatedAt = now;
            }
            TaskItem existing = state.Tasks.FirstOrDefault(t => t.SeriesId == seriesId && t.OccurrenceKey == occurrenceKey && !t.Deleted);
            if (existing != null && existing.IsOpen)
            {
                existing.Status = "cancelled";
                existing.UpdatedAt = now;
            }
            return true;
        }

        private static DateTime ParseDateOr(string key, DateTime fallback)
        {
            if (String.IsNullOrWhiteSpace(key)) return fallback;
            DateTime parsed;
            if (DateTime.TryParseExact(key.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsed))
                return parsed.Date;
            return fallback;
        }

        private static string AppendNote(string existing, string line)
        {
            if (String.IsNullOrEmpty(existing)) return line;
            if (existing.IndexOf(line, StringComparison.OrdinalIgnoreCase) >= 0) return existing;
            return existing + Environment.NewLine + line;
        }
    }
}
