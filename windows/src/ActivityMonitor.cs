using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Aegis.Windows
{
    /// <summary>
    /// Opt-in Windows activity sampling. While enabled, the foreground process name and window title are read
    /// at most once per sample interval. The title is used only for the moment of classification (for example to
    /// tell YouTube apart from other browser tabs) and is NEVER stored; only the process name, the resulting
    /// focus/neutral/distraction label and the accumulated whole minutes are saved. Idle time (no keyboard or
    /// mouse input for 5 minutes) is not counted.
    /// </summary>
    public sealed class ActivitySampler
    {
        private const uint IdleThresholdMs = 5u * 60u * 1000u;
        private readonly Dictionary<string, int> _creditSeconds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private string _lastClassified = "";

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        /// <summary>Optional gentle focus restriction: minimizes the foreground window only if it is the expected distracting app.</summary>
        public bool MinimizeForegroundApp(string expectedProcessName)
        {
            if (String.IsNullOrWhiteSpace(expectedProcessName)) return false;
            try
            {
                IntPtr handle = GetForegroundWindow();
                if (handle == IntPtr.Zero) return false;
                uint processId;
                GetWindowThreadProcessId(handle, out processId);
                if (processId == 0) return false;
                using (Process process = Process.GetProcessById((int)processId))
                {
                    if (!String.Equals(process.ProcessName, expectedProcessName, StringComparison.OrdinalIgnoreCase)) return false;
                }
                return ShowWindow(handle, 6); // SW_MINIMIZE
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Short description of the last sample, for the status bar / Activity tab. Contains no window titles.</summary>
        public string LastSampleSummary { get; private set; }

        /// <summary>Transient foreground app label from the most recent sample; never persisted or shown in history.</summary>
        public string CurrentApp { get; private set; }

        /// <summary>Transient foreground category (focus, neutral or distraction) from the most recent sample.</summary>
        public string CurrentCategory { get; private set; }

        /// <summary>Transient classification text from the most recent sample; never stored anywhere.</summary>
        public string CurrentContext { get; private set; }

        public ActivitySampler()
        {
            LastSampleSummary = "No sample yet.";
            CurrentApp = "";
            CurrentCategory = "neutral";
            CurrentContext = "";
        }

        public void ResetCredit()
        {
            _creditSeconds.Clear();
        }

        /// <summary>
        /// Takes one sample if tracking is enabled and the sample interval has elapsed. Returns true when shared state
        /// or device settings changed and should be saved.
        /// </summary>
        public bool Sample(AegisState state, DeviceSettings device, long now)
        {
            if (state == null || device == null || !device.ActivityEnabled) return false;
            int interval = Math.Max(15, Math.Min(300, device.ActivitySampleSeconds));
            if (device.LastActivitySampleAt > 0 && now - device.LastActivitySampleAt < interval * 1000L) return false;
            device.LastActivitySampleAt = now;
            CurrentApp = "";
            CurrentCategory = "neutral";
            CurrentContext = "";

            string processName;
            string windowTitle;
            if (!TryDescribeForeground(out processName, out windowTitle))
                return true; // timestamp updated only

            if (processName.IndexOf("aegis", StringComparison.OrdinalIgnoreCase) >= 0
                || processName.Equals("LockApp", StringComparison.OrdinalIgnoreCase))
                return true;

            uint idle = IdleMilliseconds();
            if (idle >= IdleThresholdMs)
            {
                LastSampleSummary = "Idle for " + (int)(idle / 60000) + " min; nothing counted.";
                return true;
            }

            string category = ActivityClassifier.Classify(processName + " " + windowTitle, state.Settings.ActivityRules);
            CurrentApp = processName;
            CurrentCategory = category;
            CurrentContext = processName + " " + windowTitle;
            string key = processName.ToLowerInvariant() + "|" + category;
            int credit;
            _creditSeconds.TryGetValue(key, out credit);
            credit += interval;
            bool changed = false;
            while (credit >= 60)
            {
                AddMinute(state, device, processName, category, now);
                credit -= 60;
                changed = true;
            }
            _creditSeconds[key] = credit;

            string summary = processName + " (" + category + ")";
            if (summary != _lastClassified)
            {
                _lastClassified = summary;
                LastSampleSummary = "Tracking " + summary + (category == "distraction" ? " — distraction-classified." : ".");
            }
            return changed || true; // LastActivitySampleAt changed
        }

        private static void AddMinute(AegisState state, DeviceSettings device, string appName, string category, long now)
        {
            long hourStart = now - (now % 3600000L);
            ActivityRecord existing = state.Activities.LastOrDefault(a => !a.Deleted
                && a.DeviceId == device.DeviceId
                && a.StartedAt == hourStart
                && String.Equals(a.AppName, appName, StringComparison.OrdinalIgnoreCase)
                && String.Equals(a.Category, category, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Minutes += 1;
                existing.UpdatedAt = now;
                existing.DeviceName = device.DeviceName;
                return;
            }
            ActivityRecord record = new ActivityRecord();
            record.AppName = appName;
            record.Category = category;
            record.Minutes = 1;
            record.StartedAt = hourStart;
            record.DeviceId = device.DeviceId;
            record.DeviceName = device.DeviceName;
            record.CreatedAt = now;
            record.UpdatedAt = now;
            state.Activities.Add(record);
        }

        private static bool TryDescribeForeground(out string processName, out string windowTitle)
        {
            processName = "";
            windowTitle = "";
            try
            {
                IntPtr handle = GetForegroundWindow();
                if (handle == IntPtr.Zero) return false;
                uint processId;
                GetWindowThreadProcessId(handle, out processId);
                if (processId == 0) return false;
                StringBuilder builder = new StringBuilder(512);
                GetWindowText(handle, builder, builder.Capacity);
                windowTitle = builder.ToString();
                using (Process process = Process.GetProcessById((int)processId))
                    processName = process.ProcessName;
                return processName.Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static uint IdleMilliseconds()
        {
            try
            {
                LASTINPUTINFO info = new LASTINPUTINFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
                if (!GetLastInputInfo(ref info)) return 0;
                return unchecked((uint)Environment.TickCount - info.dwTime);
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }
}
