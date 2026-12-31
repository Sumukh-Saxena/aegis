using System;
using System.Collections.Generic;
using System.Xml.Serialization;

namespace Aegis.Windows
{
    /// <summary>
    /// XML shapes used by the first voice-only Windows build. Only used to migrate existing user data.
    /// </summary>
    [XmlRoot("AegisTasks")]
    public sealed class LegacyTaskCollection
    {
        public LegacyTaskCollection()
        {
            Items = new List<LegacyTaskItem>();
        }

        [XmlElement("Task")]
        public List<LegacyTaskItem> Items { get; set; }
    }

    public sealed class LegacyTaskItem
    {
        public LegacyTaskItem()
        {
            Id = Guid.NewGuid().ToString("N");
            CreatedAt = DateTime.Now;
        }

        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? DueAt { get; set; }
        public DateTime? ReminderSentAt { get; set; }
        public bool IsCompleted { get; set; }
    }

    [XmlRoot("AegisSettings")]
    public sealed class LegacyUserSettings
    {
        public LegacyUserSettings()
        {
            VoiceName = "";
            SpeakingRate = 0;
            Volume = 85;
            CommunicationStyle = "Direct";
            QuietStart = 22 * 60;
            QuietEnd = 7 * 60;
            SpeakReminders = true;
            MorningBriefingEnabled = false;
            MorningBriefingMinute = 8 * 60;
            LastBriefingDate = DateTime.MinValue;
        }

        public string VoiceName { get; set; }
        public int SpeakingRate { get; set; }
        public int Volume { get; set; }
        public string CommunicationStyle { get; set; }
        public int QuietStart { get; set; }
        public int QuietEnd { get; set; }
        public bool SpeakReminders { get; set; }
        public bool MorningBriefingEnabled { get; set; }
        public int MorningBriefingMinute { get; set; }
        public DateTime LastBriefingDate { get; set; }
    }
}
