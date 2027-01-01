using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Aegis.Windows
{
    internal static class Program
    {
        private const int HotkeyId = 41;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const int WmHotkey = 0x0312;
        private const string MutexName = "Local\\AegisPersonalSecretary.SingleInstance";

        [STAThread]
        private static void Main(string[] args)
        {
            // The Framework compiler targets legacy TLS defaults. Use TLS 1.2 for HTTPS providers.
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            bool startInBackground = false;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (String.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase)
                        || String.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase))
                        startInBackground = true;
                }
            }

            bool createdNew;
            using (Mutex singleInstance = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!startInBackground)
                    {
                        MessageBox.Show("Aegis is already running. Check the system tray icon or press Ctrl+Shift+V.", "Aegis", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return;
                }

                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    LogCrash("UI thread exception", e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    LogCrash("Unhandled domain exception", e.ExceptionObject as Exception);
                };

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                MainForm form = new MainForm(startInBackground);
                HotkeyWindow hotkey = new HotkeyWindow(form);
                Application.ApplicationExit += delegate { hotkey.Dispose(); };
                Application.Run(form);
            }
        }

        private static void LogCrash(string label, Exception exception)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aegis", "logs");
                Directory.CreateDirectory(dir);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [CRASH] " + label + ": "
                    + (exception != null ? exception.ToString() : "unknown") + Environment.NewLine;
                File.AppendAllText(Path.Combine(dir, "aegis.log"), line);
            }
            catch { }
        }

        private sealed class HotkeyWindow : NativeWindow, IDisposable
        {
            private readonly MainForm _form;
            private readonly bool _registered;

            public HotkeyWindow(MainForm form)
            {
                _form = form;
                CreateHandle(new CreateParams());
                _registered = RegisterHotKey(Handle, HotkeyId, ModControl | ModShift, (uint)Keys.V);
                if (!_registered)
                    _form.Text = "Aegis (tray voice action available)";
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == WmHotkey && message.WParam.ToInt32() == HotkeyId)
                {
                    _form.Show();
                    _form.WindowState = FormWindowState.Normal;
                    _form.Activate();
                    _form.StartPushToTalk();
                }
                base.WndProc(ref message);
            }

            public void Dispose()
            {
                if (_registered)
                    UnregisterHotKey(Handle, HotkeyId);
                DestroyHandle();
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UnregisterHotKey(IntPtr window, int id);
        }
    }
}
