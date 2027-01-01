using System;
using System.IO;
using System.Linq;
using System.Media;
using System.Speech.Synthesis;
using System.Threading;

namespace Aegis.Windows
{
    /// <summary>
    /// On-demand Windows SAPI text-to-speech using the installed system voices. Speech is only produced when
    /// Aegis replies, delivers an enabled reminder/briefing, or the user presses "Test voice"; it can be stopped
    /// at any moment and never blocks the caller (asynchronous synthesis).
    /// </summary>
    public sealed class SpeechService : IDisposable
    {
        private readonly object _gate = new object();
        private SpeechSynthesizer _synthesizer;
        private Prompt _prompt;
        private Action _onDone, _onFailed;
        private int _generation;
        private CancellationTokenSource _cloudCancellation;
        private SoundPlayer _player;
        private MemoryStream _playerStream;

        public static string[] InstalledVoices()
        {
            try
            {
                using (SpeechSynthesizer synthesizer = new SpeechSynthesizer())
                    return synthesizer.GetInstalledVoices().Select(delegate(InstalledVoice voice) { return voice.VoiceInfo.Name; }).ToArray();
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        public void Speak(string message, DeviceSettings settings, Action onDone = null)
        {
            Speak(message, settings, null, onDone);
        }

        public void Speak(string message, DeviceSettings settings, LocalSecrets secrets, Action onDone = null, Action onFailed = null)
        {
            if (String.IsNullOrWhiteSpace(message) || settings == null || settings.SpeechMuted || settings.Volume <= 0)
                return;
            string text = ApplyStyle(message, settings.CommunicationStyle);
            if (String.IsNullOrWhiteSpace(text))
                return;
            bool cloud = settings.UseCloudTts && GroqSpeech.IsEndpoint(settings.TtsBaseUrl)
                && !String.IsNullOrWhiteSpace(settings.TtsModel)
                && GroqSpeech.ResolveKey(secrets).Length > 0;
            if (!cloud)
            {
                SpeakNative(text, settings, onDone, onFailed);
                return;
            }
            DeviceSettings settingsCopy = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(settings));
            LocalSecrets secretsCopy = new LocalSecrets
            {
                LlmApiKey = secrets == null ? "" : (secrets.LlmApiKey ?? ""),
                TranscriptionApiKey = secrets == null ? "" : (secrets.TranscriptionApiKey ?? "")
            };
            CancellationTokenSource cancellation = new CancellationTokenSource();
            int generation;
            lock (_gate)
            {
                generation = ++_generation;
                CancelCloudLocked();
                CancelSapiLocked();
                _cloudCancellation = cancellation;
            }
            CancellationToken token = cancellation.Token;
            SynchronizationContext playbackContext = SynchronizationContext.Current;
            ThreadPool.QueueUserWorkItem(delegate
            {
                SoundPlayer player = null;
                MemoryStream stream = null;
                try
                {
                    byte[] wav = GroqSpeech.Synthesize(settingsCopy, secretsCopy, text, token);
                    int duration = PreparePlayback(wav, settingsCopy.Volume, settingsCopy.SpeakingRate);
                    lock (_gate)
                    {
                        if (generation != _generation || token.IsCancellationRequested) return;
                        stream = new MemoryStream(wav);
                        player = new SoundPlayer(stream);
                        _player = player;
                        _playerStream = stream;
                        player.Play();
                    }
                    if (token.WaitHandle.WaitOne(duration)) return;
                    lock (_gate)
                    {
                        if (generation != _generation) return;
                    }
                    if (onDone != null) onDone();
                }
                catch (Exception)
                {
                    if (token.IsCancellationRequested) return;
                    Action fallback = delegate
                    {
                        lock (_gate)
                        {
                            if (generation != _generation) return;
                            try { SpeakNative(text, settingsCopy, onDone, onFailed); }
                            catch (Exception) { if (onFailed != null) onFailed(); }
                        }
                    };
                    if (playbackContext == null) fallback();
                    else playbackContext.Post(delegate { fallback(); }, null);
                }
                finally
                {
                    lock (_gate)
                    {
                        if (_cloudCancellation == cancellation) _cloudCancellation = null;
                        if (_player == player) _player = null;
                        if (_playerStream == stream) _playerStream = null;
                        if (player != null) player.Dispose();
                        if (stream != null) stream.Dispose();
                        cancellation.Dispose();
                    }
                }
            });
        }

        internal static int PreparePlayback(byte[] wav, int volume, int rate)
        {
            const int pcmFormat = 1;
            int formatOffset = -1, dataOffset = -1, dataLength = 0;
            for (int offset = 12; offset <= wav.Length - 8;)
            {
                int length = BitConverter.ToInt32(wav, offset + 4);
                if (length < 0 || length > wav.Length - offset - 8)
                    throw new InvalidDataException("Invalid WAV chunk length.");
                string tag = System.Text.Encoding.ASCII.GetString(wav, offset, 4);
                if (tag == "fmt " && length >= 16) formatOffset = offset + 8;
                if (tag == "data") { dataOffset = offset + 8; dataLength = length; break; }
                offset += 8 + length + (length & 1);
            }
            if (dataOffset < 0 || formatOffset < 0 || BitConverter.ToInt16(wav, formatOffset) != pcmFormat
                || BitConverter.ToInt16(wav, formatOffset + 14) != 16)
                throw new InvalidDataException("Cloud speech requires 16-bit PCM WAV.");
            int sampleRate = BitConverter.ToInt32(wav, formatOffset + 4);
            int blockAlign = BitConverter.ToInt16(wav, formatOffset + 12);
            if (sampleRate <= 0 || sampleRate > 192000 || blockAlign < 2 || blockAlign > 16)
                throw new InvalidDataException("Invalid WAV format.");
            int adjustedRate = (int)Math.Round(sampleRate * Math.Pow(2, Math.Max(-10, Math.Min(10, rate)) / 20.0));
            int bytesPerSecond = adjustedRate * blockAlign;
            Buffer.BlockCopy(BitConverter.GetBytes(adjustedRate), 0, wav, formatOffset + 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(bytesPerSecond), 0, wav, formatOffset + 8, 4);
            if (volume < 100)
            {
                for (int index = dataOffset; index + 1 < dataOffset + dataLength; index += 2)
                {
                    int sample = BitConverter.ToInt16(wav, index) * Math.Max(0, volume) / 100;
                    wav[index] = (byte)sample;
                    wav[index + 1] = (byte)(sample >> 8);
                }
            }
            return (int)Math.Ceiling(dataLength * 1000.0 / bytesPerSecond);
        }

        private void SpeakNative(string text, DeviceSettings settings, Action onDone, Action onFailed)
        {
            lock (_gate)
            {
                try
                {
                    _generation++;
                    CancelCloudLocked();
                    SpeechSynthesizer synthesizer = EnsureSynthesizer();
                    SelectVoiceSafe(synthesizer, settings.VoiceName);
                    synthesizer.Rate = Math.Max(-10, Math.Min(10, settings.SpeakingRate));
                    synthesizer.Volume = Math.Max(0, Math.Min(100, settings.Volume));
                    CancelSapiLocked();
                    _prompt = synthesizer.SpeakAsync(text);
                    _onDone = onDone;
                    _onFailed = onFailed;
                }
                catch (Exception)
                {
                    DisposeSynthesizer();
                    throw;
                }
            }
        }

        private void CancelSapiLocked()
        {
            _prompt = null;
            _onDone = null;
            _onFailed = null;
            if (_synthesizer == null) return;
            try { _synthesizer.SpeakAsyncCancelAll(); }
            catch (Exception) { DisposeSynthesizer(); }
        }

        private void CancelCloudLocked()
        {
            if (_cloudCancellation != null)
            {
                try { _cloudCancellation.Cancel(); } catch (Exception) { }
                _cloudCancellation = null;
            }
            if (_player != null)
            {
                try { _player.Stop(); } catch (Exception) { }
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                _generation++;
                CancelCloudLocked();
                CancelSapiLocked();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _generation++;
                CancelCloudLocked();
                DisposeSynthesizer();
            }
        }

        private SpeechSynthesizer EnsureSynthesizer()
        {
            if (_synthesizer == null)
            {
                _synthesizer = new SpeechSynthesizer();
                _synthesizer.SetOutputToDefaultAudioDevice();
                _synthesizer.SpeakCompleted += delegate(object sender, SpeakCompletedEventArgs args)
                {
                    Action done;
                    lock (_gate)
                    {
                        if (_prompt != args.Prompt) return;
                        done = args.Cancelled ? null : (args.Error == null ? _onDone : _onFailed);
                        _prompt = null;
                        _onDone = null;
                        _onFailed = null;
                    }
                    if (done != null) done();
                };
            }
            return _synthesizer;
        }

        private void DisposeSynthesizer()
        {
            if (_synthesizer != null)
            {
                try { _synthesizer.SpeakAsyncCancelAll(); } catch (Exception) { }
                try { _synthesizer.Dispose(); } catch (Exception) { }
                _synthesizer = null;
            }
        }

        private static void SelectVoiceSafe(SpeechSynthesizer synthesizer, string voiceName)
        {
            if (String.IsNullOrWhiteSpace(voiceName)) return;
            try
            {
                bool installed = synthesizer.GetInstalledVoices().Any(delegate(InstalledVoice v) { return v.Enabled && String.Equals(v.VoiceInfo.Name, voiceName, StringComparison.OrdinalIgnoreCase); });
                if (installed)
                    synthesizer.SelectVoice(voiceName);
            }
            catch (Exception)
            {
                // Keep the default voice if the configured voice disappeared.
            }
        }

        /// <summary>Applies the user's chosen communication style to the spoken wording (text output is never altered).</summary>
        public static string ApplyStyle(string message, string style)
        {
            string text = (message ?? "").Trim();
            if (text.Length == 0) return text;
            if (String.Equals(style, "Calm", StringComparison.OrdinalIgnoreCase))
                return "One step at a time. " + text;
            if (String.Equals(style, "Strict", StringComparison.OrdinalIgnoreCase))
                return "Direct reminder: " + text;
            if (String.Equals(style, "Minimal", StringComparison.OrdinalIgnoreCase))
                return text.Length > 120 ? text.Substring(0, 117).TrimEnd() + "..." : text;
            return text;
        }
    }
}
