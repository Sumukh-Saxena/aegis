using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>
    /// First-run setup for Groq primary (reasoning, speech recognition, optional cloud voice) and an
    /// optional local Ollama fallback. Every network test is explicit; no model is ever downloaded.
    /// </summary>
    public sealed class OnboardingForm : Form
    {
        private readonly LocalStore _store;
        private readonly object _stateGate;
        private readonly TextBox _apiKey = new TextBox { Width = 420, UseSystemPasswordChar = true };
        private readonly TextBox _baseUrl = new TextBox { Width = 420 };
        private readonly TextBox _reasoningModel = new TextBox { Width = 420 };
        private readonly TextBox _sttModel = new TextBox { Width = 420 };
        private readonly TextBox _ttsModel = new TextBox { Width = 420 };
        private readonly TextBox _ttsVoice = new TextBox { Width = 160 };
        private readonly CheckBox _remoteSpeech = new CheckBox { Text = "Send microphone recordings to Groq Whisper for transcription", AutoSize = true };
        private readonly CheckBox _shareTranscript = new CheckBox { Text = "Send voice transcripts to the reasoning provider", AutoSize = true };
        private readonly CheckBox _cloudTts = new CheckBox { Text = "Use Groq cloud voice when available (falls back to Windows voice)", AutoSize = true };
        private readonly CheckBox _fallbackEnabled = new CheckBox { Text = "Use local Ollama when Groq is unavailable or over quota", AutoSize = true };
        private readonly TextBox _fallbackUrl = new TextBox { Width = 420 };
        private readonly TextBox _fallbackModel = new TextBox { Width = 420 };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = UiTheme.Muted, MaximumSize = new Size(560, 0) };

        public OnboardingForm(LocalStore store, object stateGate)
        {
            _store = store;
            _stateGate = stateGate;
            Text = "Aegis setup";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(640, 640);
            Padding = new Padding(10);

            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Fill;
            table.AutoScroll = true;
            table.ColumnCount = 1;
            table.Padding = new Padding(12);
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            AddLabel(table, "Welcome to Aegis", new Font("Segoe UI", 15f, FontStyle.Bold), UiTheme.Text);
            AddLabel(table, "Your data stays on this PC unless you choose to sync. Groq provides natural conversation, voice input and optional voice output. Ollama is an optional local fallback on this device. Tasks, planning and briefings still work offline with no AI.", Ui.BodyFont, UiTheme.Muted);
            AddLabel(table, "Groq (recommended primary)", new Font("Segoe UI", 11f, FontStyle.Bold), UiTheme.Primary);

            Button defaults = new Button { Text = "Apply Groq defaults", AutoSize = true };
            defaults.Click += delegate
            {
                DeviceSettings preview = new DeviceSettings();
                Onboarding.ApplyGroqDefaults(preview, true);
                _baseUrl.Text = preview.LlmBaseUrl;
                _reasoningModel.Text = preview.LlmModel;
                _sttModel.Text = preview.TranscriptionModel;
                _ttsModel.Text = preview.TtsModel;
                _ttsVoice.Text = preview.TtsVoice;
                _fallbackUrl.Text = preview.LlmFallbackBaseUrl;
                _fallbackModel.Text = preview.LlmFallbackModel;
            };
            AddControl(table, defaults);
            AddRow(table, "Groq API key (stored encrypted with DPAPI on this PC)", _apiKey);
            AddRow(table, "Conversation base URL", _baseUrl);
            AddRow(table, "Reasoning model", _reasoningModel);
            AddRow(table, "Speech recognition model", _sttModel);
            AddRow(table, "Cloud voice model", _ttsModel);
            AddRow(table, "Cloud voice name", _ttsVoice);
            AddControl(table, _remoteSpeech);
            AddControl(table, _shareTranscript);
            AddControl(table, _cloudTts);

            FlowLayoutPanel tests = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            Button testReasoning = new Button { Text = "Test reasoning", AutoSize = true };
            Button testStt = new Button { Text = "Test speech recognition", AutoSize = true };
            Button testTts = new Button { Text = "Test cloud voice", AutoSize = true };
            tests.Controls.AddRange(new Control[] { testReasoning, testStt, testTts });
            AddControl(table, tests);
            testReasoning.Click += delegate { RunTest("Reasoning", testReasoning, delegate(DeviceSettings d, LocalSecrets s)
            {
                new LlmClient(d.LlmBaseUrl, d.LlmModel, s.LlmApiKey).TestConnection();
                return "model replied successfully";
            }); };
            testStt.Click += delegate { RunTest("Speech recognition", testStt, delegate(DeviceSettings d, LocalSecrets s)
            {
                d.TranscriptionUrl = AiProviders.GroqSttUrl;
                d.TranscriptionModel = String.IsNullOrWhiteSpace(d.TranscriptionModel) ? AiProviders.GroqSttModel : d.TranscriptionModel;
                d.TranscriptionReuseGroqKey = true;
                string key = Transcription.ResolveKey(d, s);
                if (String.IsNullOrWhiteSpace(key) && String.IsNullOrWhiteSpace(s.LlmApiKey)) throw new InvalidOperationException("Enter a Groq API key first.");
                Transcription.Send(d, key, SilentWav(), System.Threading.CancellationToken.None);
                return "endpoint accepted the test audio";
            }); };
            testTts.Click += delegate { RunTest("Cloud voice", testTts, delegate(DeviceSettings d, LocalSecrets s)
            {
                byte[] audio = GroqSpeech.Synthesize(d, s, "Hello, this is Aegis.");
                return audio.Length + " bytes synthesized";
            }); };
            AddControl(table, _status);

            AddLabel(table, "Optional local fallback (Ollama)", new Font("Segoe UI", 11f, FontStyle.Bold), UiTheme.Primary);
            AddControl(table, _fallbackEnabled);
            AddRow(table, "Local Ollama URL (localhost/127.0.0.1 only)", _fallbackUrl);
            AddRow(table, "Installed Ollama model", _fallbackModel);
            AddLabel(table, "Recommended on an i5 / 16 GB / RTX 3050 6 GB laptop: qwen3:4b. Aegis only detects models you already installed and never downloads one. Run 'ollama pull qwen3:4b' yourself if you want it.", Ui.BodyFont, UiTheme.Muted);
            Button discoverOllama = new Button { Text = "Check installed Ollama models", AutoSize = true };
            discoverOllama.Click += delegate
            {
                DeviceSettings preview = DraftDevice();
                discoverOllama.Enabled = false;
                _status.Text = "Checking installed Ollama models...";
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string message;
                    string[] models = null;
                    try
                    {
                        models = OllamaDiscovery.DiscoverModels(preview.LlmFallbackBaseUrl).ToArray();
                        message = models.Length == 0
                            ? "Ollama is running but no models are installed. Aegis will not download any."
                            : "Installed models: " + String.Join(", ", models);
                    }
                    catch (Exception exception) { message = exception.Message; }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            discoverOllama.Enabled = true;
                            _status.Text = message;
                            if (models != null && models.Length > 0 && Array.IndexOf(models, _fallbackModel.Text.Trim()) < 0)
                                _fallbackModel.Text = models[0];
                        }));
                    }
                    catch (InvalidOperationException) { }
                });
            };
            AddControl(table, discoverOllama);

            AddLabel(table, "Google Calendar, device sync, background notifications and distraction monitoring are optional and can be configured later in Settings. The microphone always requires an explicit action.", Ui.BodyFont, UiTheme.Muted);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 46;
            Button save = new Button { Text = "Save & finish", AutoSize = true, MinimumSize = new Size(110, 30) };
            Button skip = new Button { Text = "Skip for now", AutoSize = true, MinimumSize = new Size(100, 30) };
            buttons.Controls.Add(save);
            buttons.Controls.Add(skip);
            save.Click += delegate { Save(true); };
            skip.Click += delegate
            {
                lock (_stateGate)
                {
                    Onboarding.Complete(_store.Device);
                    _store.SaveDevice();
                }
                DialogResult = DialogResult.Cancel;
                Close();
            };

            Controls.Add(table);
            Controls.Add(buttons);
            AcceptButton = save;
            CancelButton = skip;
            UiTheme.Apply(this);
            LoadValues();
            Activated += delegate { if (_apiKey.TextLength == 0) _apiKey.Focus(); };
        }

        private void LoadValues()
        {
            DeviceSettings device;
            LocalSecrets secrets;
            lock (_stateGate)
            {
                device = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(_store.Device));
                secrets = LocalStore.Deserialize<LocalSecrets>(LocalStore.Serialize(_store.Secrets));
            }
            device.Normalize();
            secrets.Normalize();
            _apiKey.Text = secrets.LlmApiKey ?? "";
            _baseUrl.Text = String.IsNullOrWhiteSpace(device.LlmBaseUrl) ? AiProviders.GroqBaseUrl : device.LlmBaseUrl;
            _reasoningModel.Text = String.IsNullOrWhiteSpace(device.LlmModel) ? AiProviders.GroqReasoningModel : device.LlmModel;
            _sttModel.Text = String.IsNullOrWhiteSpace(device.TranscriptionModel) ? AiProviders.GroqSttModel : device.TranscriptionModel;
            _ttsModel.Text = String.IsNullOrWhiteSpace(device.TtsModel) ? AiProviders.GroqTtsModel : device.TtsModel;
            _ttsVoice.Text = String.IsNullOrWhiteSpace(device.TtsVoice) ? "autumn" : device.TtsVoice;
            _remoteSpeech.Checked = device.TranscriptionEnabled;
            _shareTranscript.Checked = device.LlmShareVoiceTranscript;
            _cloudTts.Checked = device.UseCloudTts;
            _fallbackEnabled.Checked = device.LlmFallbackEnabled;
            _fallbackUrl.Text = String.IsNullOrWhiteSpace(device.LlmFallbackBaseUrl) ? AiProviders.OllamaBaseUrl : device.LlmFallbackBaseUrl;
            _fallbackModel.Text = String.IsNullOrWhiteSpace(device.LlmFallbackModel) ? AiProviders.OllamaRecommendedModel : device.LlmFallbackModel;
        }

        private DeviceSettings DraftDevice()
        {
            return new DeviceSettings
            {
                LlmEnabled = true,
                LlmBaseUrl = _baseUrl.Text.Trim(),
                LlmModel = _reasoningModel.Text.Trim(),
                TranscriptionEnabled = _remoteSpeech.Checked,
                LlmShareVoiceTranscript = _shareTranscript.Checked,
                TranscriptionUrl = AiProviders.GroqSttUrl,
                TranscriptionModel = _sttModel.Text.Trim(),
                TranscriptionReuseGroqKey = true,
                UseCloudTts = _cloudTts.Checked,
                TtsBaseUrl = AiProviders.GroqTtsUrl,
                TtsModel = _ttsModel.Text.Trim(),
                TtsVoice = String.IsNullOrWhiteSpace(_ttsVoice.Text) ? "autumn" : _ttsVoice.Text.Trim(),
                LlmFallbackEnabled = _fallbackEnabled.Checked,
                LlmFallbackBaseUrl = _fallbackUrl.Text.Trim(),
                LlmFallbackModel = _fallbackModel.Text.Trim()
            };
        }

        private void RunTest(string label, Button button, Func<DeviceSettings, LocalSecrets, string> action)
        {
            DeviceSettings device = DraftDevice();
            LocalSecrets secrets = new LocalSecrets { LlmApiKey = _apiKey.Text.Trim() };
            button.Enabled = false;
            _status.Text = "Testing " + label + "...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string message;
                try { message = "OK: " + label + " — " + action(device, secrets); }
                catch (Exception exception) { message = "Failed: " + label + " — " + exception.Message; }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        button.Enabled = true;
                        _status.Text = message;
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        private void Save(bool complete)
        {
            DeviceSettings draft = DraftDevice();
            if (draft.LlmEnabled && (!LlmClient.IsValidEndpoint(draft.LlmBaseUrl) || draft.LlmModel.Length == 0))
            {
                Ui.Info(this, "Enter a valid conversation base URL and reasoning model.");
                return;
            }
            if (draft.LlmFallbackEnabled && !AiProviders.IsLoopbackUrl(draft.LlmFallbackBaseUrl))
            {
                Ui.Info(this, "The local Ollama fallback URL must use localhost, 127.0.0.1 or ::1.");
                return;
            }
            if (draft.LlmFallbackModel.Length == 0)
            {
                Ui.Info(this, "Enter the installed local fallback model name (for example qwen3:4b), or turn off local fallback.");
                return;
            }
            if (draft.UseCloudTts && (!GroqSpeech.IsEndpoint(draft.TtsBaseUrl) || draft.TtsModel.Length == 0))
            {
                Ui.Info(this, "Enter a valid cloud voice endpoint and model, or turn off cloud voice.");
                return;
            }
            lock (_stateGate)
            {
                DeviceSettings device = _store.Device;
                device.LlmEnabled = draft.LlmEnabled;
                device.LlmShareVoiceTranscript = draft.LlmShareVoiceTranscript;
                device.LlmBaseUrl = draft.LlmBaseUrl;
                device.LlmModel = draft.LlmModel;
                device.TranscriptionEnabled = draft.TranscriptionEnabled;
                device.TranscriptionUrl = draft.TranscriptionUrl;
                device.TranscriptionModel = draft.TranscriptionModel;
                device.TranscriptionReuseGroqKey = draft.TranscriptionReuseGroqKey;
                device.UseCloudTts = draft.UseCloudTts;
                device.TtsBaseUrl = draft.TtsBaseUrl;
                device.TtsModel = draft.TtsModel;
                device.TtsVoice = draft.TtsVoice;
                device.LlmFallbackEnabled = draft.LlmFallbackEnabled;
                device.LlmFallbackBaseUrl = draft.LlmFallbackBaseUrl;
                device.LlmFallbackModel = draft.LlmFallbackModel;
                string key = _apiKey.Text.Trim();
                if (key.Length > 0)
                {
                    _store.Secrets.LlmApiKey = key;
                }
                if (complete) Onboarding.Complete(device);
                device.Normalize();
                _store.SaveAll();
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private static void AddLabel(TableLayoutPanel table, string text, Font font, Color color)
        {
            Label label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(580, 0), Font = font, ForeColor = color, Margin = new Padding(0, 8, 0, 4) };
            AddControl(table, label);
        }

        private static void AddRow(TableLayoutPanel table, string label, Control control)
        {
            int row = table.RowCount;
            table.RowCount = row + 2;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Label caption = new Label { Text = label, AutoSize = true, ForeColor = UiTheme.Muted, Margin = new Padding(0, 6, 0, 0) };
            table.Controls.Add(caption, 0, row);
            control.Margin = new Padding(0, 2, 0, 6);
            table.Controls.Add(control, 0, row + 1);
        }

        private static void AddControl(TableLayoutPanel table, Control control)
        {
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(control, 0, row);
        }

        private static byte[] SilentWav()
        {
            const int dataLength = 9600;
            byte[] wav = new byte[44 + dataLength];
            WriteAscii(wav, 0, "RIFF");
            WriteInt(wav, 4, 36 + dataLength);
            WriteAscii(wav, 8, "WAVE");
            WriteAscii(wav, 12, "fmt ");
            WriteInt(wav, 16, 16);
            wav[20] = 1; wav[21] = 0;
            wav[22] = 1; wav[23] = 0;
            WriteInt(wav, 24, 16000);
            WriteInt(wav, 28, 32000);
            wav[32] = 2; wav[33] = 0;
            wav[34] = 16; wav[35] = 0;
            WriteAscii(wav, 36, "data");
            WriteInt(wav, 40, dataLength);
            return wav;
        }

        private static void WriteAscii(byte[] target, int offset, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            Buffer.BlockCopy(bytes, 0, target, offset, bytes.Length);
        }

        private static void WriteInt(byte[] target, int offset, int value)
        {
            target[offset] = (byte)(value & 0xFF);
            target[offset + 1] = (byte)((value >> 8) & 0xFF);
            target[offset + 2] = (byte)((value >> 16) & 0xFF);
            target[offset + 3] = (byte)((value >> 24) & 0xFF);
        }
    }
}
