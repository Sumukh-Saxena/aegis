using System;
using System.Diagnostics;
using System.Threading;

namespace Aegis.Windows
{
    public sealed class RemoteSpeechRecognition : ISpeechRecognitionProvider
    {
        private readonly string _key;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        public string Name { get { return "Remote transcription"; } }

        public RemoteSpeechRecognition(string key) { _key = key; }

        public void StartSingleShot(DeviceSettings settings, Action<int> onLevel, Action<string> onStatus,
            Action<SpeechRecognitionResult> onResult)
        {
            var token = _cancel.Token;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var result = new SpeechRecognitionResult
                {
                    Engine = Name, ConfidenceUnknown = true,
                    Language = String.IsNullOrWhiteSpace(settings.TranscriptionLanguage) ? "Multilingual auto" : settings.TranscriptionLanguage,
                    Microphone = String.IsNullOrWhiteSpace(settings.SpeechMicrophoneName) ? "System default" : settings.SpeechMicrophoneName
                };
                byte[] wav = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    result.ErrorKind = "microphone";
                    wav = SpeechHardware.CaptureVoice(SpeechHardware.ResolveDeviceIndex(settings.SpeechMicrophoneName),
                        settings.RecordingSeconds, () => token.IsCancellationRequested, onLevel, delegate
                        {
                            if (onStatus != null) onStatus("Listening. Audio from this session goes to " + new Uri(settings.TranscriptionUrl).Host + ".");
                        });
                    token.ThrowIfCancellationRequested();
                    result.ErrorKind = "transcription";
                    if (onStatus != null) onStatus("Thinking. Transcribing recorded audio.");
                    var watch = Stopwatch.StartNew();
                    try { result.Transcript = Transcription.Send(settings, _key, wav, token); }
                    finally { result.TranscriptionMilliseconds = watch.ElapsedMilliseconds; }
                    if (result.Transcript.Length == 0) throw new InvalidOperationException("The provider returned no transcript.");
                    result.ErrorKind = "none";
                }
                catch (Exception error)
                {
                    if (token.IsCancellationRequested) return;
                    result.ErrorMessage = error is InvalidOperationException ? error.Message : "Remote transcription failed.";
                }
                finally { if (wav != null) Array.Clear(wav, 0, wav.Length); }
                if (!token.IsCancellationRequested) onResult(result);
            });
        }

        public void Stop() { _cancel.Cancel(); }
        public void Dispose() { Stop(); }
    }
}
