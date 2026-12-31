using System;
using System.Collections.Generic;
using System.Linq;

namespace Aegis.Windows
{
    /// <summary>
    /// Shared, synchronisable entity base. Timestamps are Unix epoch milliseconds (0 = unset).
    /// </summary>
    public abstract class EntityBase
    {
        protected EntityBase()
        {
            Id = Guid.NewGuid().ToString("N");
        }

        public string Id { get; set; }
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
        public bool Deleted { get; set; }
    }

    public sealed class TaskItem : EntityBase
    {
        public TaskItem()
        {
            Status = "open";
            Importance = 3;
            Energy = "any";
            Tags = new List<string>();
            Source = "manual";
            Recurrence = "";
            ProjectId = "";
            GoalId = "";
            Notes = "";
        }

        public string Title { get; set; }
        public string Notes { get; set; }
        /// <summary>open, done or cancelled.</summary>
        public string Status { get; set; }
        public string ProjectId { get; set; }
        public string GoalId { get; set; }
        /// <summary>1 (low) .. 5 (critical).</summary>
        public int Importance { get; set; }
        /// <summary>0 means not estimated; the scheduler uses the default task length.</summary>
        public int EstimateMinutes { get; set; }
        public long DueAt { get; set; }
        /// <summary>When the reminder was delivered (0 = not yet delivered). Reset when a task is rescheduled.</summary>
        public long ReminderSentAt { get; set; }
        /// <summary>Empty, daily, weekdays, weekly, monthly or weekly:MON,WED.</summary>
        public string Recurrence { get; set; }
        public string Energy { get; set; }
        public List<string> Tags { get; set; }
        public string Source { get; set; }
        public long CompletedAt { get; set; }
        public int RescheduleCount { get; set; }
        public long LastWorkedAt { get; set; }

        public bool IsOpen { get { return !Deleted && !String.Equals(Status, "done", StringComparison.OrdinalIgnoreCase) && !String.Equals(Status, "cancelled", StringComparison.OrdinalIgnoreCase); } }
        public bool IsCompleted { get { return String.Equals(Status, "done", StringComparison.OrdinalIgnoreCase); } }
    }

    public sealed class ProjectItem : EntityBase
    {
        public ProjectItem()
        {
            Status = "active";
            Importance = 3;
            Description = "";
            GoalId = "";
        }

        public string Title { get; set; }
        public string Description { get; set; }
        public string GoalId { get; set; }
        public int Importance { get; set; }
        public long Deadline { get; set; }
        public string Status { get; set; }
        public int BudgetMinutesPerWeek { get; set; }
        public bool IsActive { get { return !Deleted && String.Equals(Status, "active", StringComparison.OrdinalIgnoreCase); } }
    }

    public sealed class GoalItem : EntityBase
    {
        public GoalItem()
        {
            Status = "active";
            Importance = 3;
            Description = "";
            Horizon = "";
        }

        public string Title { get; set; }
        public string Description { get; set; }
        public int Importance { get; set; }
        public string Horizon { get; set; }
        public long TargetDate { get; set; }
        public string Status { get; set; }
        public bool IsActive { get { return !Deleted && String.Equals(Status, "active", StringComparison.OrdinalIgnoreCase); } }
    }

    public sealed class CalendarEvent : EntityBase
    {
        public CalendarEvent()
        {
            Source = "manual";
            CalendarId = "";
            ExternalId = "";
            Title = "";
            Notes = "";
            Busy = true;
        }

        public string Title { get; set; }
        public string Notes { get; set; }
        public long StartAt { get; set; }
        public long EndAt { get; set; }
        public bool AllDay { get; set; }
        public bool Busy { get; set; }
        public string Source { get; set; }
        public string CalendarId { get; set; }
        public string ExternalId { get; set; }
    }

    public sealed class MemoryItem : EntityBase
    {
        public MemoryItem()
        {
            Category = "fact";
            Importance = 3;
            Source = "user";
            Content = "";
        }

        public string Title { get; set; }
        public string Content { get; set; }
        public string Category { get; set; }
        public int Importance { get; set; }
        public bool Pinned { get; set; }
        public string Source { get; set; }
    }

    public sealed class ActivityRecord : EntityBase
    {
        public ActivityRecord()
        {
            DeviceId = "";
            DeviceName = "";
            AppName = "";
            Category = "neutral";
        }

        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string AppName { get; set; }
        /// <summary>focus, neutral or distraction.</summary>
        public string Category { get; set; }
        public long StartedAt { get; set; }
        public int Minutes { get; set; }
    }

    public sealed class WorkLog : EntityBase
    {
        public WorkLog()
        {
            EntityType = "general";
            EntityId = "";
            Title = "";
            Note = "";
            Source = "manual";
        }

        public string EntityType { get; set; }
        public string EntityId { get; set; }
        public string Title { get; set; }
        public int Minutes { get; set; }
        public string Note { get; set; }
        public long At { get; set; }
        public string Source { get; set; }
    }

    public sealed class Perspective
    {
        public Perspective()
        {
            Role = "";
            View = "";
            Risk = "";
            Recommendation = "";
            Confidence = 3;
        }

        public string Role { get; set; }
        public string View { get; set; }
        public string Risk { get; set; }
        public string Recommendation { get; set; }
        public int Confidence { get; set; }
    }

    public sealed class DecisionRecord : EntityBase
    {
        public DecisionRecord()
        {
            Question = "";
            Context = "";
            Verdict = "";
            Perspectives = new List<Perspective>();
            Mode = "local";
        }

        public string Question { get; set; }
        public string Context { get; set; }
        public string Verdict { get; set; }
        public int Confidence { get; set; }
        public List<Perspective> Perspectives { get; set; }
        public string Mode { get; set; }
    }

    public sealed class ActivityRule
    {
        public ActivityRule()
        {
            Pattern = "";
            Category = "neutral";
        }

        public ActivityRule(string pattern, string category)
        {
            Pattern = pattern;
            Category = category;
        }

        public string Pattern { get; set; }
        /// <summary>focus, neutral or distraction.</summary>
        public string Category { get; set; }
    }

    /// <summary>
    /// Preferences that are synchronised between devices. Device-specific settings live in DeviceSettings.
    /// </summary>
    public sealed class SharedSettings
    {
        public SharedSettings()
        {
            UserName = "";
            DailyCapacityMinutes = 240;
            WeekendCapacityMinutes = 90;
            WorkdayStartMinute = 8 * 60;
            WorkdayEndMinute = 22 * 60;
            WorkingDays = new List<int> { 1, 2, 3, 4, 5 };
            BufferMinutes = 10;
            DefaultTaskMinutes = 30;
            ReminderLeadMinutes = 15;
            OvercommitThreshold = 1.0;
            NeglectDays = 7;
            ConcentrationThreshold = 0.55;
            DistractionRatioThreshold = 0.25;
            DistractionAlertMinutes = 45;
            MorningBriefingEnabled = false;
            MorningBriefingMinute = 8 * 60;
            EveningBriefingEnabled = false;
            EveningBriefingMinute = 21 * 60;
            WeeklyBriefingEnabled = false;
            WeeklyBriefingDay = 7;
            WeeklyBriefingMinute = 17 * 60;
            ProactiveReminders = true;
            RescheduleAlertCount = 2;
            ActivityRules = DefaultActivityRules();
        }

        public string UserName { get; set; }
        public int DailyCapacityMinutes { get; set; }
        public int WeekendCapacityMinutes { get; set; }
        public int WorkdayStartMinute { get; set; }
        public int WorkdayEndMinute { get; set; }
        /// <summary>ISO weekdays: 1 = Monday .. 7 = Sunday.</summary>
        public List<int> WorkingDays { get; set; }
        public int BufferMinutes { get; set; }
        public int DefaultTaskMinutes { get; set; }
        public int ReminderLeadMinutes { get; set; }
        public double OvercommitThreshold { get; set; }
        public int NeglectDays { get; set; }
        public double ConcentrationThreshold { get; set; }
        public double DistractionRatioThreshold { get; set; }
        public int DistractionAlertMinutes { get; set; }
        public bool MorningBriefingEnabled { get; set; }
        public int MorningBriefingMinute { get; set; }
        public bool EveningBriefingEnabled { get; set; }
        public int EveningBriefingMinute { get; set; }
        public bool WeeklyBriefingEnabled { get; set; }
        /// <summary>ISO weekday for the weekly review (7 = Sunday).</summary>
        public int WeeklyBriefingDay { get; set; }
        public int WeeklyBriefingMinute { get; set; }
        public bool ProactiveReminders { get; set; }
        public int RescheduleAlertCount { get; set; }
        public List<ActivityRule> ActivityRules { get; set; }
        public long UpdatedAt { get; set; }

        public static List<ActivityRule> DefaultActivityRules()
        {
            return new List<ActivityRule>
            {
                new ActivityRule("youtube", "distraction"),
                new ActivityRule("reddit", "distraction"),
                new ActivityRule("instagram", "distraction"),
                new ActivityRule("tiktok", "distraction"),
                new ActivityRule("facebook", "distraction"),
                new ActivityRule("x.com", "distraction"),
                new ActivityRule("twitter", "distraction"),
                new ActivityRule("netflix", "distraction"),
                new ActivityRule("twitch", "distraction"),
                new ActivityRule("android studio", "focus"),
                new ActivityRule("visual studio", "focus"),
                new ActivityRule("intellij", "focus"),
                new ActivityRule("pycharm", "focus"),
                new ActivityRule("code", "focus"),
                new ActivityRule("word", "focus"),
                new ActivityRule("excel", "focus"),
                new ActivityRule("powerpoint", "focus"),
                new ActivityRule("notion", "focus"),
                new ActivityRule("obsidian", "focus"),
                new ActivityRule("terminal", "focus"),
                new ActivityRule("docs", "focus"),
                new ActivityRule("pdf", "focus"),
                new ActivityRule("zoom", "neutral"),
                new ActivityRule("teams", "neutral"),
                new ActivityRule("meet", "neutral")
            };
        }

        public void Normalize()
        {
            if (WorkingDays == null || WorkingDays.Count == 0)
                WorkingDays = new List<int> { 1, 2, 3, 4, 5 };
            if (ActivityRules == null)
                ActivityRules = DefaultActivityRules();
            if (String.IsNullOrEmpty(UserName))
                UserName = "";
            if (DailyCapacityMinutes < 0) DailyCapacityMinutes = 0;
            if (WeekendCapacityMinutes < 0) WeekendCapacityMinutes = 0;
            if (DefaultTaskMinutes <= 0) DefaultTaskMinutes = 30;
            if (NeglectDays <= 0) NeglectDays = 7;
            if (OvercommitThreshold <= 0) OvercommitThreshold = 1.0;
            if (ConcentrationThreshold <= 0 || ConcentrationThreshold > 1) ConcentrationThreshold = 0.55;
            if (DistractionRatioThreshold <= 0 || DistractionRatioThreshold > 1) DistractionRatioThreshold = 0.25;
            if (DistractionAlertMinutes <= 0) DistractionAlertMinutes = 45;
            if (WorkdayStartMinute < 0) WorkdayStartMinute = 0;
            if (WorkdayEndMinute > 1440) WorkdayEndMinute = 1440;
            if (WorkdayEndMinute <= WorkdayStartMinute) WorkdayEndMinute = Math.Min(1440, WorkdayStartMinute + 60);
        }
    }

    /// <summary>
    /// Settings that stay on this device (voice, activity tracking, integrations, scheduling of local delivery).
    /// </summary>
    public sealed class DeviceSettings
    {
        public DeviceSettings()
        {
            DeviceId = Guid.NewGuid().ToString("N");
            DeviceName = Environment.MachineName;
            VoiceName = "";
            SpeakingRate = 0;
            Volume = 85;
            CommunicationStyle = "Direct";
            QuietStartMinute = 22 * 60;
            QuietEndMinute = 7 * 60;
            SpeakReminders = true;
            ActivityEnabled = false;
            ActivitySampleSeconds = 60;
            LlmEnabled = false;
            LlmBaseUrl = "http://localhost:11434/v1";
            LlmModel = "llama3.1";
            CouncilUseLlm = false;
            GoogleClientId = "";
            GoogleCalendarId = "primary";
            GoogleConnected = false;
            SyncPort = 8765;
            SyncServerEnabled = false;
            SyncPeerUrl = "";
            LastMorningBriefingDate = "";
            LastEveningBriefingDate = "";
            LastWeeklyBriefingDate = "";
            LastActivitySampleAt = 0;
            LastSyncAt = 0;
            LastGoogleSyncAt = 0;
        }

        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string VoiceName { get; set; }
        public int SpeakingRate { get; set; }
        public int Volume { get; set; }
        public string CommunicationStyle { get; set; }
        public int QuietStartMinute { get; set; }
        public int QuietEndMinute { get; set; }
        public bool SpeakReminders { get; set; }
        public bool ActivityEnabled { get; set; }
        public int ActivitySampleSeconds { get; set; }
        public bool LlmEnabled { get; set; }
        public string LlmBaseUrl { get; set; }
        public string LlmModel { get; set; }
        public bool CouncilUseLlm { get; set; }
        public string GoogleClientId { get; set; }
        public string GoogleCalendarId { get; set; }
        public bool GoogleConnected { get; set; }
        public int SyncPort { get; set; }
        public bool SyncServerEnabled { get; set; }
        public string SyncPeerUrl { get; set; }
        public string LastMorningBriefingDate { get; set; }
        public string LastEveningBriefingDate { get; set; }
        public string LastWeeklyBriefingDate { get; set; }
        public long LastActivitySampleAt { get; set; }
        public long LastSyncAt { get; set; }
        public long LastGoogleSyncAt { get; set; }

        public void Normalize()
        {
            if (String.IsNullOrEmpty(DeviceId)) DeviceId = Guid.NewGuid().ToString("N");
            if (String.IsNullOrEmpty(DeviceName)) DeviceName = Environment.MachineName;
            if (String.IsNullOrEmpty(CommunicationStyle)) CommunicationStyle = "Direct";
            if (Volume < 0) Volume = 0;
            if (Volume > 100) Volume = 100;
            if (SpeakingRate < -10) SpeakingRate = -10;
            if (SpeakingRate > 10) SpeakingRate = 10;
            if (QuietStartMinute < 0 || QuietStartMinute >= 1440) QuietStartMinute = 22 * 60;
            if (QuietEndMinute < 0 || QuietEndMinute >= 1440) QuietEndMinute = 7 * 60;
            if (ActivitySampleSeconds < 15) ActivitySampleSeconds = 60;
            if (String.IsNullOrEmpty(LlmBaseUrl)) LlmBaseUrl = "http://localhost:11434/v1";
            if (String.IsNullOrEmpty(LlmModel)) LlmModel = "llama3.1";
            if (String.IsNullOrEmpty(GoogleCalendarId)) GoogleCalendarId = "primary";
            if (SyncPort <= 0 || SyncPort > 65535) SyncPort = 8765;
            if (VoiceName == null) VoiceName = "";
            if (LlmBaseUrl == null) LlmBaseUrl = "";
            if (LlmModel == null) LlmModel = "";
            if (GoogleClientId == null) GoogleClientId = "";
            if (SyncPeerUrl == null) SyncPeerUrl = "";
            if (LastMorningBriefingDate == null) LastMorningBriefingDate = "";
            if (LastEveningBriefingDate == null) LastEveningBriefingDate = "";
            if (LastWeeklyBriefingDate == null) LastWeeklyBriefingDate = "";
        }
    }

    /// <summary>
    /// Secrets stored encrypted with Windows DPAPI; never synchronised or exported in plain text.
    /// </summary>
    public sealed class LocalSecrets
    {
        public LocalSecrets()
        {
            LlmApiKey = "";
            GoogleClientSecret = "";
            GoogleRefreshToken = "";
            GoogleAccessToken = "";
            SyncPassphrase = "";
        }

        public string LlmApiKey { get; set; }
        public string GoogleClientSecret { get; set; }
        public string GoogleRefreshToken { get; set; }
        public string GoogleAccessToken { get; set; }
        public long GoogleTokenExpiresAt { get; set; }
        public string SyncPassphrase { get; set; }

        public void Normalize()
        {
            if (LlmApiKey == null) LlmApiKey = "";
            if (GoogleClientSecret == null) GoogleClientSecret = "";
            if (GoogleRefreshToken == null) GoogleRefreshToken = "";
            if (GoogleAccessToken == null) GoogleAccessToken = "";
            if (SyncPassphrase == null) SyncPassphrase = "";
        }
    }

    public sealed class AegisState
    {
        public AegisState()
        {
            Version = 1;
            Tasks = new List<TaskItem>();
            Projects = new List<ProjectItem>();
            Goals = new List<GoalItem>();
            Events = new List<CalendarEvent>();
            Memories = new List<MemoryItem>();
            Activities = new List<ActivityRecord>();
            WorkLogs = new List<WorkLog>();
            Decisions = new List<DecisionRecord>();
            Settings = new SharedSettings();
        }

        public int Version { get; set; }
        public List<TaskItem> Tasks { get; set; }
        public List<ProjectItem> Projects { get; set; }
        public List<GoalItem> Goals { get; set; }
        public List<CalendarEvent> Events { get; set; }
        public List<MemoryItem> Memories { get; set; }
        public List<ActivityRecord> Activities { get; set; }
        public List<WorkLog> WorkLogs { get; set; }
        public List<DecisionRecord> Decisions { get; set; }
        public SharedSettings Settings { get; set; }

        public void Normalize()
        {
            Version = 1;
            if (Tasks == null) Tasks = new List<TaskItem>();
            if (Projects == null) Projects = new List<ProjectItem>();
            if (Goals == null) Goals = new List<GoalItem>();
            if (Events == null) Events = new List<CalendarEvent>();
            if (Memories == null) Memories = new List<MemoryItem>();
            if (Activities == null) Activities = new List<ActivityRecord>();
            if (WorkLogs == null) WorkLogs = new List<WorkLog>();
            if (Decisions == null) Decisions = new List<DecisionRecord>();
            if (Settings == null) Settings = new SharedSettings();
            Settings.Normalize();

            foreach (TaskItem task in Tasks)
            {
                if (task.Id == null) task.Id = Guid.NewGuid().ToString("N");
                if (task.Title == null) task.Title = "";
                if (task.Notes == null) task.Notes = "";
                if (task.Status == null) task.Status = "open";
                if (task.ProjectId == null) task.ProjectId = "";
                if (task.GoalId == null) task.GoalId = "";
                if (task.Recurrence == null) task.Recurrence = "";
                if (task.Energy == null) task.Energy = "any";
                if (task.Source == null) task.Source = "manual";
                if (task.Tags == null) task.Tags = new List<string>();
                if (task.Importance < 1) task.Importance = 3;
                if (task.Importance > 5) task.Importance = 5;
            }
            foreach (ProjectItem project in Projects)
            {
                if (project.Id == null) project.Id = Guid.NewGuid().ToString("N");
                if (project.Title == null) project.Title = "";
                if (project.Description == null) project.Description = "";
                if (project.GoalId == null) project.GoalId = "";
                if (project.Status == null) project.Status = "active";
                if (project.Importance < 1) project.Importance = 3;
                if (project.Importance > 5) project.Importance = 5;
            }
            foreach (GoalItem goal in Goals)
            {
                if (goal.Id == null) goal.Id = Guid.NewGuid().ToString("N");
                if (goal.Title == null) goal.Title = "";
                if (goal.Description == null) goal.Description = "";
                if (goal.Horizon == null) goal.Horizon = "";
                if (goal.Status == null) goal.Status = "active";
                if (goal.Importance < 1) goal.Importance = 3;
                if (goal.Importance > 5) goal.Importance = 5;
            }
            foreach (CalendarEvent calendarEvent in Events)
            {
                if (calendarEvent.Id == null) calendarEvent.Id = Guid.NewGuid().ToString("N");
                if (calendarEvent.Title == null) calendarEvent.Title = "";
                if (calendarEvent.Notes == null) calendarEvent.Notes = "";
                if (calendarEvent.Source == null) calendarEvent.Source = "manual";
                if (calendarEvent.CalendarId == null) calendarEvent.CalendarId = "";
                if (calendarEvent.ExternalId == null) calendarEvent.ExternalId = "";
            }
            foreach (MemoryItem memory in Memories)
            {
                if (memory.Id == null) memory.Id = Guid.NewGuid().ToString("N");
                if (memory.Title == null) memory.Title = "";
                if (memory.Content == null) memory.Content = "";
                if (memory.Category == null) memory.Category = "fact";
                if (memory.Source == null) memory.Source = "user";
                if (memory.Importance < 1) memory.Importance = 3;
            }
            foreach (ActivityRecord activity in Activities)
            {
                if (activity.Id == null) activity.Id = Guid.NewGuid().ToString("N");
                if (activity.AppName == null) activity.AppName = "";
                if (activity.Category == null) activity.Category = "neutral";
                if (activity.DeviceId == null) activity.DeviceId = "";
                if (activity.DeviceName == null) activity.DeviceName = "";
            }
            foreach (WorkLog log in WorkLogs)
            {
                if (log.Id == null) log.Id = Guid.NewGuid().ToString("N");
                if (log.EntityType == null) log.EntityType = "general";
                if (log.EntityId == null) log.EntityId = "";
                if (log.Title == null) log.Title = "";
                if (log.Note == null) log.Note = "";
                if (log.Source == null) log.Source = "manual";
            }
            foreach (DecisionRecord decision in Decisions)
            {
                if (decision.Id == null) decision.Id = Guid.NewGuid().ToString("N");
                if (decision.Question == null) decision.Question = "";
                if (decision.Context == null) decision.Context = "";
                if (decision.Verdict == null) decision.Verdict = "";
                if (decision.Mode == null) decision.Mode = "local";
                if (decision.Perspectives == null) decision.Perspectives = new List<Perspective>();
            }
        }

        public ProjectItem FindProject(string id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            return Projects.FirstOrDefault(p => !p.Deleted && p.Id == id);
        }

        public GoalItem FindGoal(string id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            return Goals.FirstOrDefault(g => !g.Deleted && g.Id == id);
        }

        public ProjectItem FindProjectByTitle(string title)
        {
            if (String.IsNullOrWhiteSpace(title)) return null;
            string q = title.Trim();
            return Projects.FirstOrDefault(p => !p.Deleted && String.Equals(p.Title, q, StringComparison.OrdinalIgnoreCase));
        }
    }
}
