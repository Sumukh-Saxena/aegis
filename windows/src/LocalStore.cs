using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml.Serialization;

namespace Aegis.Windows
{
    public sealed class BackupPayload
    {
        public AegisState State { get; set; }
        public DeviceSettings Device { get; set; }
    }

    /// <summary>
    /// Local, offline-first persistence. Keeps shared state (state.json), device settings (local.json)
    /// and DPAPI-protected secrets (secrets.dat) in %APPDATA%\Aegis.
    /// </summary>
    public sealed class LocalStore
    {
        private static readonly byte[] SecretEntropy = Encoding.UTF8.GetBytes("Aegis.Secrets.v1");
        private static readonly JavaScriptSerializer Serializer = CreateSerializer();

        private readonly string _directory;
        public AegisState State { get; private set; }
        public DeviceSettings Device { get; internal set; }
        public LocalSecrets Secrets { get; internal set; }

        public string DirectoryPath { get { return _directory; } }
        public string StatePath { get { return Path.Combine(_directory, "state.json"); } }
        public string StateBackupPath { get { return Path.Combine(_directory, "state.json.bak"); } }
        public string DevicePath { get { return Path.Combine(_directory, "local.json"); } }
        public string SecretsPath { get { return Path.Combine(_directory, "secrets.dat"); } }
        public string LogPath { get { return Path.Combine(_directory, "logs", "aegis.log"); } }

        public LocalStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aegis"))
        {
        }

        public LocalStore(string directory)
        {
            _directory = directory;
            System.IO.Directory.CreateDirectory(_directory);
            State = new AegisState();
            Device = new DeviceSettings();
            Secrets = new LocalSecrets();
        }

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = Int32.MaxValue;
            serializer.RecursionLimit = 100;
            return serializer;
        }

        public static string Serialize(object value)
        {
            return Serializer.Serialize(value);
        }

        public static T Deserialize<T>(string json)
        {
            return Serializer.Deserialize<T>(json);
        }

        public void Load()
        {
            State = LoadState();
            Device = LoadDevice();
            Secrets = LoadSecrets();
        }

        private AegisState LoadState()
        {
            if (File.Exists(StatePath))
            {
                try
                {
                    AegisState state = Deserialize<AegisState>(File.ReadAllText(StatePath, Encoding.UTF8));
                    if (state != null)
                    {
                        state.Normalize();
                        return state;
                    }
                }
                catch (Exception exception)
                {
                    Log("state.json could not be read: " + exception.Message);
                    Quarantine(StatePath);
                }
            }
            if (File.Exists(StateBackupPath))
            {
                try
                {
                    AegisState backup = Deserialize<AegisState>(File.ReadAllText(StateBackupPath, Encoding.UTF8));
                    if (backup != null)
                    {
                        backup.Normalize();
                        Log("Recovered state from state.json.bak.");
                        return backup;
                    }
                }
                catch (Exception exception)
                {
                    Log("state.json.bak could not be read: " + exception.Message);
                }
            }
            AegisState migrated = MigrateLegacy();
            if (migrated != null)
                return migrated;
            AegisState fresh = new AegisState();
            fresh.Normalize();
            return fresh;
        }

        private DeviceSettings LoadDevice()
        {
            if (File.Exists(DevicePath))
            {
                try
                {
                    DeviceSettings device = Deserialize<DeviceSettings>(File.ReadAllText(DevicePath, Encoding.UTF8));
                    if (device != null)
                    {
                        device.Normalize();
                        return device;
                    }
                }
                catch (Exception exception)
                {
                    Log("local.json could not be read: " + exception.Message);
                }
            }
            DeviceSettings fresh = new DeviceSettings();
            fresh.Normalize();
            return fresh;
        }

        private LocalSecrets LoadSecrets()
        {
            if (!File.Exists(SecretsPath))
                return new LocalSecrets();
            try
            {
                byte[] protectedBytes = File.ReadAllBytes(SecretsPath);
                byte[] plain = ProtectedData.Unprotect(protectedBytes, SecretEntropy, DataProtectionScope.CurrentUser);
                LocalSecrets secrets = Deserialize<LocalSecrets>(Encoding.UTF8.GetString(plain));
                if (secrets != null)
                {
                    secrets.Normalize();
                    return secrets;
                }
            }
            catch (Exception exception)
            {
                Log("secrets.dat could not be decrypted (a different Windows user may own it): " + exception.Message);
            }
            return new LocalSecrets();
        }

        private AegisState MigrateLegacy()
        {
            string legacyTasks = Path.Combine(_directory, "tasks.xml");
            string legacySettings = Path.Combine(_directory, "settings.xml");
            if (!File.Exists(legacyTasks) && !File.Exists(legacySettings))
                return null;

            AegisState state = new AegisState();
            try
            {
                if (File.Exists(legacyTasks))
                {
                    LegacyTaskCollection tasks;
                    using (FileStream stream = File.OpenRead(legacyTasks))
                        tasks = (LegacyTaskCollection)new XmlSerializer(typeof(LegacyTaskCollection)).Deserialize(stream);
                    foreach (LegacyTaskItem old in tasks.Items ?? new System.Collections.Generic.List<LegacyTaskItem>())
                    {
                        TaskItem task = new TaskItem();
                        task.Id = String.IsNullOrEmpty(old.Id) ? task.Id : old.Id;
                        task.Title = old.Title ?? "";
                        task.CreatedAt = TimeUtil.DateTimeToMillis(old.CreatedAt);
                        task.UpdatedAt = task.CreatedAt;
                        task.DueAt = old.DueAt.HasValue ? TimeUtil.DateTimeToMillis(old.DueAt.Value) : 0;
                        task.ReminderSentAt = old.ReminderSentAt.HasValue ? TimeUtil.DateTimeToMillis(old.ReminderSentAt.Value) : 0;
                        task.Status = old.IsCompleted ? "done" : "open";
                        task.Source = "legacy";
                        state.Tasks.Add(task);
                    }
                }
            }
            catch (Exception exception)
            {
                Log("Legacy tasks.xml could not be migrated: " + exception.Message);
            }

            try
            {
                if (File.Exists(legacySettings))
                {
                    LegacyUserSettings old;
                    using (FileStream stream = File.OpenRead(legacySettings))
                        old = (LegacyUserSettings)new XmlSerializer(typeof(LegacyUserSettings)).Deserialize(stream);
                    DeviceSettings device = LoadDevice();
                    device.VoiceName = old.VoiceName ?? "";
                    device.SpeakingRate = old.SpeakingRate;
                    device.Volume = old.Volume;
                    device.CommunicationStyle = String.IsNullOrEmpty(old.CommunicationStyle) ? "Direct" : old.CommunicationStyle;
                    device.QuietStartMinute = old.QuietStart;
                    device.QuietEndMinute = old.QuietEnd;
                    device.SpeakReminders = old.SpeakReminders;
                    if (old.LastBriefingDate != DateTime.MinValue)
                        device.LastMorningBriefingDate = TimeUtil.DateKey(old.LastBriefingDate);
                    device.Normalize();
                    Device = device;
                    state.Settings.MorningBriefingEnabled = old.MorningBriefingEnabled;
                    state.Settings.MorningBriefingMinute = old.MorningBriefingMinute;
                }
            }
            catch (Exception exception)
            {
                Log("Legacy settings.xml could not be migrated: " + exception.Message);
            }

            state.Normalize();
            state.Settings.UpdatedAt = TimeUtil.Now();
            State = state; // SaveState() serialises the State property, so publish the migrated state before saving.
            try
            {
                SaveState();
                SaveDevice();
                if (File.Exists(legacyTasks)) File.Move(legacyTasks, legacyTasks + ".migrated");
                if (File.Exists(legacySettings)) File.Move(legacySettings, legacySettings + ".migrated");
                Log("Migrated legacy XML data to JSON state.");
            }
            catch (Exception exception)
            {
                Log("Could not save migrated state: " + exception.Message);
            }
            return state;
        }

        public void SaveState()
        {
            State.Normalize();
            WriteFileWithBackup(StatePath, Serialize(State));
        }

        public void SaveDevice()
        {
            Device.Normalize();
            WriteFileWithBackup(DevicePath, Serialize(Device));
        }

        public void SaveSecrets()
        {
            Secrets.Normalize();
            byte[] plain = Encoding.UTF8.GetBytes(Serialize(Secrets));
            byte[] protectedBytes = ProtectedData.Protect(plain, SecretEntropy, DataProtectionScope.CurrentUser);
            WriteFileAtomic(SecretsPath, protectedBytes);
        }

        public void SaveAll()
        {
            SaveState();
            SaveDevice();
            SaveSecrets();
        }

        public string ExportBackup(string passphrase)
        {
            BackupPayload payload = new BackupPayload { State = State, Device = Device };
            return SyncCodec.Encrypt(Serialize(payload), passphrase);
        }

        /// <summary>Imports a backup. Throws InvalidOperationException for a wrong passphrase or invalid payload.</summary>
        public void ImportBackup(string envelopeJson, string passphrase)
        {
            string plain = SyncCodec.Decrypt(envelopeJson, passphrase);
            BackupPayload payload;
            try
            {
                payload = Deserialize<BackupPayload>(plain);
            }
            catch (Exception)
            {
                throw new InvalidOperationException("The backup file is not valid Aegis backup data.");
            }
            if (payload == null || payload.State == null)
                throw new InvalidOperationException("The backup did not contain Aegis state.");
            ApplyBackupPayload(payload);
        }

        /// <summary>Applies an already-decrypted backup payload, preserving this device's identity and sync server settings.</summary>
        internal void ApplyBackupPayload(BackupPayload payload)
        {
            if (payload == null || payload.State == null)
                throw new InvalidOperationException("The backup did not contain Aegis state.");
            payload.State.Normalize();
            State = payload.State;
            if (payload.Device != null)
            {
                payload.Device.Normalize();
                payload.Device.DeviceId = Device.DeviceId;
                payload.Device.DeviceName = Device.DeviceName;
                payload.Device.GoogleConnected = false;
                payload.Device.SyncServerEnabled = Device.SyncServerEnabled;
                payload.Device.SyncPort = Device.SyncPort;
                Device = payload.Device;
            }
            SaveState();
            SaveDevice();
        }

        private static void WriteFileWithBackup(string path, string text)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(text ?? "");
            string temporary = path + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(path))
            {
                string backup = path + ".bak";
                try
                {
                    File.Replace(temporary, path, backup);
                    return;
                }
                catch (IOException)
                {
                    File.Copy(path, backup, true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Copy(path, backup, true);
                }
            }
            File.Copy(temporary, path, true);
            File.Delete(temporary);
        }

        private static void WriteFileAtomic(string path, byte[] bytes)
        {
            string temporary = path + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temporary, path, null);
                    return;
                }
                catch (IOException) { }
                catch (PlatformNotSupportedException) { }
            }
            File.Copy(temporary, path, true);
            File.Delete(temporary);
        }

        private void Quarantine(string path)
        {
            try
            {
                string target = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Move(path, target);
                Log("Moved unreadable file to " + target);
            }
            catch (Exception exception)
            {
                Log("Could not quarantine " + path + ": " + exception.Message);
            }
        }

        public void Log(string message)
        {
            try
            {
                string logDirectory = Path.Combine(_directory, "logs");
                System.IO.Directory.CreateDirectory(logDirectory);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine;
                string logFile = LogPath;
                if (File.Exists(logFile) && new FileInfo(logFile).Length > 1024 * 1024)
                {
                    string old = logFile + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(logFile, old);
                }
                File.AppendAllText(logFile, line, Encoding.UTF8);
            }
            catch
            {
                // Logging must never take down the app.
            }
        }
    }
}
