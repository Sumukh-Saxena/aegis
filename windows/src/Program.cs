using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Aegis.Windows
{
    internal static class Program
    {
        private const int HotkeyId = 41;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const int WmHotkey = 0x0312;

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm form = new MainForm();
            HotkeyWindow hotkey = new HotkeyWindow(form);
            Application.ApplicationExit += delegate { hotkey.Dispose(); };
            Application.Run(form);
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
