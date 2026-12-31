using System;
using System.Linq;
using System.Speech.Synthesis;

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
        private Action _onDone;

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
            if (String.IsNullOrWhiteSpace(message) || settings == null || settings.Volume <= 0)
                return;
            string text = ApplyStyle(message, settings.CommunicationStyle);
            if (String.IsNullOrWhiteSpace(text))
                return;
            lock (_gate)
            {
                try
                {
                    SpeechSynthesizer synthesizer = EnsureSynthesizer();
                    SelectVoiceSafe(synthesizer, settings.VoiceName);
                    synthesizer.Rate = Math.Max(-10, Math.Min(10, settings.SpeakingRate));
                    synthesizer.Volume = Math.Max(0, Math.Min(100, settings.Volume));
                    _prompt = null;
                    _onDone = null;
                    synthesizer.SpeakAsyncCancelAll();
                    _prompt = synthesizer.SpeakAsync(text);
                    _onDone = onDone;
                }
                catch (Exception)
                {
                    // A broken voice or audio device must never crash the app. Reset so the next call can retry.
                    DisposeSynthesizer();
                    throw;
                }
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                _prompt = null;
                _onDone = null;
                if (_synthesizer == null) return;
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (Exception) { DisposeSynthesizer(); }
            }
        }

        public void Dispose()
        {
            lock (_gate) { DisposeSynthesizer(); }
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
                        done = args.Cancelled || args.Error != null ? null : _onDone;
                        _prompt = null;
                        _onDone = null;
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
