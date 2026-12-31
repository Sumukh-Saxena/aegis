using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Threading;

namespace Aegis.Windows
{
    public sealed class SpeechCandidate
    {
        public SpeechCandidate(string text, float confidence)
        {
            Text = text ?? "";
            Confidence = confidence;
        }

        public string Text { get; set; }
        public float Confidence { get; set; }

        public override string ToString()
        {
            return Text + " (" + ((int)Math.Round(Math.Max(0f, Math.Min(1f, Confidence)) * 100f)) + "%)";
        }
    }

    public sealed class SpeechRecognitionResult
    {
        public SpeechRecognitionResult()
        {
            Transcript = "";
            Engine = "";
            Language = "";
            Microphone = "";
            ErrorKind = "none";
            ErrorMessage = "";
            Alternatives = new List<SpeechCandidate>();
        }

        public string Transcript { get; set; }
        public float Confidence { get; set; }
        /// <summary>True when the backend does not expose calibrated confidence scores (e.g. Whisper CLI).</summary>
        public bool ConfidenceUnknown { get; set; }
        public List<SpeechCandidate> Alternatives { get; set; }
        public string Engine { get; set; }
        public string Language { get; set; }
        public string Microphone { get; set; }
        /// <summary>none | microphone | language | recognition | timeout | cancelled | provider_missing</summary>
        public string ErrorKind { get; set; }
        public string ErrorMessage { get; set; }

        public bool HasError { get { return !String.Equals(ErrorKind, "none", StringComparison.OrdinalIgnoreCase); } }

        public long TranscriptionMilliseconds { get; set; }

        public string FormatSummary(bool includeTranscript = true)
        {
            if (HasError)
                return "[" + Engine + " | " + Language + " | " + Microphone + "] ERROR (" + ErrorKind + "): " + ErrorMessage;
            string conf = ConfidenceUnknown ? "n/a" : ((int)Math.Round(Math.Max(0f, Math.Min(1f, Confidence)) * 100f)) + "%";
            return "[" + Engine + " | " + Language + " | " + Microphone + "]"
                + (includeTranscript ? " \"" + Transcript + "\"" : "")
                + " (confidence: " + conf + ")";
        }
    }

    public sealed class MicrophoneInfo
    {
        public MicrophoneInfo(int deviceIndex, string name)
        {
            DeviceIndex = deviceIndex;
            Name = name ?? "";
        }

        public int DeviceIndex { get; set; }
        public string Name { get; set; }

        public override string ToString() { return Name; }
    }

    public interface ISpeechRecognitionProvider : IDisposable
    {
        string Name { get; }
        void StartSingleShot(
            DeviceSettings settings,
            Action<int> onLevel,
            Action<string> onStatus,
            Action<SpeechRecognitionResult> onResult);
        void Stop();
    }

    /// <summary>
    /// Built-in Windows multimedia microphone enumeration, level testing, and 16kHz mono WAV recording
    /// via winmm.dll. Requires no external packages.
    /// </summary>
    public static class SpeechHardware
    {
        private const int WAVE_MAPPER = -1;
        private const int CALLBACK_NULL = 0;
        private const ushort WAVE_FORMAT_PCM = 1;
        private const int SAMPLE_RATE = 16000;
        private const ushort CHANNELS = 1;
        private const ushort BITS_PER_SAMPLE = 16;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEINCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetDevCapsW(IntPtr uDeviceID, out WAVEINCAPS pwci, uint cbwci);

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(out IntPtr phwi, int uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr hwi);

        public static List<MicrophoneInfo> ListMicrophones()
        {
            List<MicrophoneInfo> list = new List<MicrophoneInfo>();
            try
            {
                uint count = waveInGetNumDevs();
                for (int i = 0; i < count; i++)
                {
                    WAVEINCAPS caps;
                    if (waveInGetDevCapsW(new IntPtr(i), out caps, (uint)Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                        list.Add(new MicrophoneInfo(i, (caps.szPname ?? ("Microphone " + i)).Trim()));
                }
            }
            catch (Exception) { }
            return list;
        }

        public static int ResolveDeviceIndex(string preferredName)
        {
            if (String.IsNullOrWhiteSpace(preferredName)) return WAVE_MAPPER;
            foreach (MicrophoneInfo mic in ListMicrophones())
            {
                if (String.Equals(mic.Name, preferredName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return mic.DeviceIndex;
            }
            return WAVE_MAPPER;
        }

        public static bool MeasureLevel(int deviceIndex, int durationMs, out int peakPercent, out int rmsPercent, out string error)
        {
            peakPercent = 0;
            rmsPercent = 0;
            error = "";
            byte[] pcm;
            if (!CapturePcm(deviceIndex, Math.Max(300, Math.Min(3000, durationMs)), null, null, out pcm, out error))
                return false;
            ComputeLevels(pcm, out peakPercent, out rmsPercent);
            return true;
        }

        public static bool RecordWav(string outputPath, int deviceIndex, int maxDurationMs, Func<bool> stopRequested, Action<int> onLevel, out string error)
        {
            byte[] pcm;
            if (!CapturePcm(deviceIndex, Math.Max(1000, Math.Min(20000, maxDurationMs)), stopRequested, onLevel, out pcm, out error))
                return false;
            try
            {
                WriteWavFile(outputPath, pcm);
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not save recorded audio: " + ex.Message;
                return false;
            }
        }

        public static byte[] CaptureVoice(int deviceIndex, int seconds, Func<bool> stopped, Action<int> onLevel)
        {
            byte[] pcm;
            string error;
            bool speech;
            if (!CapturePcm(deviceIndex, Math.Max(4, Math.Min(45, seconds)) * 1000, stopped, onLevel, out pcm, out error, true))
                throw new InvalidOperationException(error);
            int peak, rms;
            ComputeLevels(pcm, out peak, out rms);
            speech = peak >= 3;
            if (!speech) throw new InvalidOperationException("No speech detected. Check the selected microphone.");
            using (var stream = new MemoryStream())
            {
                WriteWav(stream, pcm);
                Array.Clear(pcm, 0, pcm.Length);
                return stream.ToArray();
            }
        }

        public static byte[] TranscriptionProbe()
        {
            using (var stream = new MemoryStream())
            {
                WriteWav(stream, new byte[32000]);
                return stream.ToArray();
            }
        }

        private static bool CapturePcm(int deviceIndex, int maxDurationMs, Func<bool> stopRequested, Action<int> onLevel, out byte[] pcm, out string error, bool endOnSilence = false)
        {
            pcm = new byte[0];
            error = "";
            WAVEFORMATEX fmt = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = CHANNELS,
                nSamplesPerSec = SAMPLE_RATE,
                wBitsPerSample = BITS_PER_SAMPLE,
                nBlockAlign = (ushort)(CHANNELS * BITS_PER_SAMPLE / 8),
                nAvgBytesPerSec = SAMPLE_RATE * (uint)(CHANNELS * BITS_PER_SAMPLE / 8),
                cbSize = 0
            };

            IntPtr handle = IntPtr.Zero;
            uint openRes = waveInOpen(out handle, deviceIndex, ref fmt, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL);
            if (openRes != 0 || handle == IntPtr.Zero)
            {
                error = "Could not open microphone (winmm code " + openRes + "). Check Windows Microphone Privacy settings and make sure the device is connected.";
                return false;
            }

            const int chunkBytes = SAMPLE_RATE * 2 / 10; // 100ms chunks
            List<byte> all = new List<byte>();
            IntPtr dataPtr = Marshal.AllocHGlobal(chunkBytes);
            IntPtr hdrPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
            try
            {
                uint startRes = waveInStart(handle);
                if (startRes != 0)
                {
                    error = "Could not start microphone capture (winmm code " + startRes + ").";
                    return false;
                }

                int elapsed = 0, lastSpeech = 0;
                bool heard = false;
                while (elapsed < maxDurationMs)
                {
                    if (stopRequested != null && stopRequested()) break;
                    WAVEHDR hdr = new WAVEHDR { lpData = dataPtr, dwBufferLength = chunkBytes };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    uint prep = waveInPrepareHeader(handle, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                    if (prep != 0)
                    {
                        error = "Audio buffer prepare failed (code " + prep + ").";
                        return false;
                    }
                    uint queued = waveInAddBuffer(handle, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                    if (queued != 0)
                    {
                        waveInUnprepareHeader(handle, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                        error = "Could not queue microphone buffer (code " + queued + ").";
                        return false;
                    }
                    int waited = 0;
                    while (waited < 160)
                    {
                        Thread.Sleep(20);
                        waited += 20;
                        WAVEHDR check = (WAVEHDR)Marshal.PtrToStructure(hdrPtr, typeof(WAVEHDR));
                        if ((check.dwFlags & 1) != 0) break; // WHDR_DONE
                    }
                    WAVEHDR done = (WAVEHDR)Marshal.PtrToStructure(hdrPtr, typeof(WAVEHDR));
                    if ((done.dwFlags & 1) == 0)
                    {
                        waveInReset(handle);
                        waveInUnprepareHeader(handle, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                        error = "The microphone stopped delivering audio.";
                        return false;
                    }
                    waveInUnprepareHeader(handle, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                    int recorded = (int)Math.Min(done.dwBytesRecorded, (uint)chunkBytes);
                    if (recorded > 0)
                    {
                        byte[] chunk = new byte[recorded];
                        Marshal.Copy(dataPtr, chunk, 0, recorded);
                        all.AddRange(chunk);
                        int peak, rms;
                        ComputeLevels(chunk, out peak, out rms);
                        if (onLevel != null) onLevel(peak);
                        if (rms >= 2) { heard = true; lastSpeech = elapsed; }
                    }
                    elapsed += 100;
                    if (endOnSilence && heard && elapsed - lastSpeech >= 1500) break;
                }
                waveInStop(handle);
                waveInReset(handle);
                pcm = all.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                error = "Microphone capture failed: " + ex.Message;
                return false;
            }
            finally
            {
                try { waveInClose(handle); } catch { }
                Marshal.FreeHGlobal(hdrPtr);
                Marshal.FreeHGlobal(dataPtr);
            }
        }

        private static void ComputeLevels(byte[] pcm, out int peakPercent, out int rmsPercent)
        {
            peakPercent = 0;
            rmsPercent = 0;
            if (pcm == null || pcm.Length < 2) return;
            int samples = pcm.Length / 2;
            int maxAbs = 0;
            double sumSq = 0.0;
            for (int i = 0; i < samples; i++)
            {
                short sample = BitConverter.ToInt16(pcm, i * 2);
                int abs = sample == short.MinValue ? 32768 : Math.Abs((int)sample);
                if (abs > maxAbs) maxAbs = abs;
                sumSq += (double)abs * abs;
            }
            double rms = Math.Sqrt(sumSq / samples);
            peakPercent = Math.Min(100, (int)Math.Round(maxAbs / 327.67));
            rmsPercent = Math.Min(100, (int)Math.Round(rms / 327.67));
        }

        private static void WriteWavFile(string path, byte[] pcm)
        {
            using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) WriteWav(fs, pcm);
        }

        private static void WriteWav(Stream stream, byte[] pcm)
        {
            {
                BinaryWriter bw = new BinaryWriter(stream);
                int byteRate = SAMPLE_RATE * CHANNELS * BITS_PER_SAMPLE / 8;
                short blockAlign = (short)(CHANNELS * BITS_PER_SAMPLE / 8);
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + pcm.Length);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write(WAVE_FORMAT_PCM);
                bw.Write(CHANNELS);
                bw.Write(SAMPLE_RATE);
                bw.Write(byteRate);
                bw.Write(blockAlign);
                bw.Write(BITS_PER_SAMPLE);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcm.Length);
                bw.Write(pcm);
                bw.Flush();
            }
        }
    }

    /// <summary>
    /// Native Windows SAPI recognition provider with culture preference (prefers en-IN),
    /// combined command + dictation grammars, tuned silence timeouts, live audio level events,
    /// full transcript/confidence/candidate reporting, and clear error classification.
    /// </summary>
    public sealed class SapiRecognitionProvider : ISpeechRecognitionProvider
    {
        private SpeechRecognitionEngine _engine;
        private Action<SpeechRecognitionResult> _onResult;
        private Action<int> _onLevel;
        private string _activeLang = "";
        private string _activeMic = "System default";
        private volatile bool _completed;

        public string Name { get { return "sapi"; } }

        public static List<RecognizerInfo> InstalledRecognizers()
        {
            try { return SpeechRecognitionEngine.InstalledRecognizers().ToList(); }
            catch { return new List<RecognizerInfo>(); }
        }

        /// <summary>
        /// Selects the recognizer matching preferredCulture, or auto-prefers en-IN -> en-GB -> en-US -> en-* -> first.
        /// </summary>
        public static RecognizerInfo SelectRecognizer(IList<RecognizerInfo> installed, string preferredCulture)
        {
            if (installed == null || installed.Count == 0) return null;
            if (!String.IsNullOrWhiteSpace(preferredCulture))
            {
                string want = preferredCulture.Trim();
                RecognizerInfo exact = installed.FirstOrDefault(r => String.Equals(r.Culture.Name, want, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
                return null;
            }
            string[] priority = { "en-IN", "en-GB", "en-US", "en-AU", "en-CA" };
            foreach (string code in priority)
            {
                RecognizerInfo match = installed.FirstOrDefault(r => String.Equals(r.Culture.Name, code, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            RecognizerInfo anyEn = installed.FirstOrDefault(r => r.Culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase));
            return anyEn ?? installed[0];
        }

        public static Grammar BuildCommandGrammar(System.Globalization.CultureInfo culture)
        {
            Choices exactPhrases = new Choices(
                "morning briefing", "evening briefing", "evening review", "weekly briefing", "weekly review",
                "briefing", "give me a briefing", "status",
                "hello", "good morning", "how are you", "what do i have today", "am i free this afternoon",
                "what have i been neglecting", "how much work do i have left", "how productive have i been",
                "what should i work on", "what should i work on now", "what should i focus on", "what is next",
                "list tasks", "show my tasks", "open tasks",
                "agenda", "schedule", "what is on my calendar today", "what is due today", "what is due this week",
                "stop talking", "be quiet", "quiet", "help", "commands"
            );
            GrammarBuilder builder = new GrammarBuilder(exactPhrases);
            builder.Culture = culture;
            Grammar grammar = new Grammar(builder);
            grammar.Name = "AegisCommands";
            grammar.Weight = 1.0f;
            return grammar;
        }

        public void StartSingleShot(
            DeviceSettings settings,
            Action<int> onLevel,
            Action<string> onStatus,
            Action<SpeechRecognitionResult> onResult)
        {
            Stop();
            _completed = false;
            _onResult = onResult;
            _onLevel = onLevel;
            _activeMic = String.IsNullOrWhiteSpace(settings.SpeechMicrophoneName) ? "System default" : settings.SpeechMicrophoneName;

            IList<RecognizerInfo> installed = InstalledRecognizers();
            if (installed.Count == 0)
            {
                Emit(new SpeechRecognitionResult
                {
                    Engine = Name,
                    Language = settings.SpeechCulture,
                    Microphone = _activeMic,
                    ErrorKind = "language",
                    ErrorMessage = "No Windows SAPI speech recognizer is installed. Install the English (India) or English speech pack in Windows Settings > Time & language > Speech."
                });
                return;
            }

            RecognizerInfo chosen = SelectRecognizer(installed, settings.SpeechCulture);
            if (chosen == null)
            {
                string available = String.Join(", ", installed.Select(r => r.Culture.Name).ToArray());
                Emit(new SpeechRecognitionResult
                {
                    Engine = Name,
                    Language = settings.SpeechCulture,
                    Microphone = _activeMic,
                    ErrorKind = "language",
                    ErrorMessage = "Requested speech language '" + settings.SpeechCulture + "' is not installed. Available: " + available + "."
                });
                return;
            }
            _activeLang = chosen.Culture.Name;

            try
            {
                SpeechRecognitionEngine engine = new SpeechRecognitionEngine(chosen);
                _engine = engine;
                engine.InitialSilenceTimeout = TimeSpan.FromSeconds(Math.Min(8, Math.Max(4, settings.RecordingSeconds)));
                engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(1200);
                engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(1800);
                engine.BabbleTimeout = TimeSpan.FromSeconds(Math.Max(4, Math.Min(45, settings.RecordingSeconds)));
                engine.MaxAlternates = 5;

                // Load both exact command grammar and general dictation grammar.
                try { engine.LoadGrammar(BuildCommandGrammar(chosen.Culture)); } catch { }
                DictationGrammar dictation = new DictationGrammar();
                dictation.Name = "AegisDictation";
                dictation.Weight = 1.0f;
                engine.LoadGrammar(dictation);

                try
                {
                    engine.SetInputToDefaultAudioDevice();
                }
                catch (Exception ex)
                {
                    Emit(new SpeechRecognitionResult
                    {
                        Engine = Name,
                        Language = _activeLang,
                        Microphone = _activeMic,
                        ErrorKind = "microphone",
                        ErrorMessage = "Could not open the Windows default microphone: " + ex.Message + ". Check Windows Settings > Privacy & security > Microphone."
                    });
                    Stop();
                    return;
                }

                engine.AudioLevelUpdated += delegate(object s, AudioLevelUpdatedEventArgs args)
                {
                    if (_onLevel != null) _onLevel(args.AudioLevel);
                };
                engine.SpeechRecognized += delegate(object s, SpeechRecognizedEventArgs args)
                {
                    if (args.Result == null) return;
                    SpeechRecognitionResult res = new SpeechRecognitionResult
                    {
                        Engine = Name,
                        Language = _activeLang,
                        Microphone = _activeMic,
                        Transcript = (args.Result.Text ?? "").Trim(),
                        Confidence = args.Result.Confidence
                    };
                    if (args.Result.Alternates != null)
                    {
                        foreach (RecognizedPhrase alt in args.Result.Alternates.Take(5))
                        {
                            if (alt == null || String.IsNullOrWhiteSpace(alt.Text)) continue;
                            if (!res.Alternatives.Any(a => String.Equals(a.Text, alt.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                                res.Alternatives.Add(new SpeechCandidate(alt.Text.Trim(), alt.Confidence));
                        }
                    }
                    Emit(res);
                };
                engine.SpeechRecognitionRejected += delegate(object s, SpeechRecognitionRejectedEventArgs args)
                {
                    // Even rejected utterances often carry useful alternates — never discard silently!
                    if (args.Result != null && args.Result.Alternates != null && args.Result.Alternates.Count > 0)
                    {
                        RecognizedPhrase best = args.Result.Alternates[0];
                        SpeechRecognitionResult res = new SpeechRecognitionResult
                        {
                            Engine = Name,
                            Language = _activeLang,
                            Microphone = _activeMic,
                            Transcript = (best.Text ?? "").Trim(),
                            Confidence = best.Confidence
                        };
                        foreach (RecognizedPhrase alt in args.Result.Alternates.Take(5))
                        {
                            if (alt == null || String.IsNullOrWhiteSpace(alt.Text)) continue;
                            if (!res.Alternatives.Any(a => String.Equals(a.Text, alt.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                                res.Alternatives.Add(new SpeechCandidate(alt.Text.Trim(), alt.Confidence));
                        }
                        if (!String.IsNullOrWhiteSpace(res.Transcript))
                        {
                            Emit(res);
                            return;
                        }
                    }
                };
                engine.RecognizeCompleted += delegate(object s, RecognizeCompletedEventArgs args)
                {
                    if (_completed) return;
                    if (args.Cancelled)
                    {
                        Emit(new SpeechRecognitionResult
                        {
                            Engine = Name,
                            Language = _activeLang,
                            Microphone = _activeMic,
                            ErrorKind = "cancelled",
                            ErrorMessage = "Listening cancelled."
                        });
                    }
                    else if (args.Error != null)
                    {
                        Emit(new SpeechRecognitionResult
                        {
                            Engine = Name,
                            Language = _activeLang,
                            Microphone = _activeMic,
                            ErrorKind = "recognition",
                            ErrorMessage = args.Error.Message
                        });
                    }
                    else if (args.InitialSilenceTimeout || args.BabbleTimeout || args.Result == null)
                    {
                        Emit(new SpeechRecognitionResult
                        {
                            Engine = Name,
                            Language = _activeLang,
                            Microphone = _activeMic,
                            ErrorKind = "timeout",
                            ErrorMessage = args.InitialSilenceTimeout
                                ? "No speech detected (initial silence timeout). Check your microphone level in Settings > Voice."
                                : "No clear phrase recognized before timeout."
                        });
                    }
                };

                if (onStatus != null)
                    onStatus("Listening once (" + _activeLang + ", SAPI) — speak naturally. Microphone closes after one phrase.");
                engine.RecognizeAsync(RecognizeMode.Single);
            }
            catch (Exception ex)
            {
                Emit(new SpeechRecognitionResult
                {
                    Engine = Name,
                    Language = _activeLang,
                    Microphone = _activeMic,
                    ErrorKind = "recognition",
                    ErrorMessage = "SAPI initialization failed: " + ex.Message
                });
                Stop();
            }
        }

        public void FinishCapture()
        {
            try { if (_engine != null) _engine.RecognizeAsyncStop(); }
            catch (InvalidOperationException) { }
        }

        private void Emit(SpeechRecognitionResult result)
        {
            if (_completed) return;
            _completed = true;
            Action<SpeechRecognitionResult> cb = _onResult;
            if (cb != null) cb(result);
        }

        public void Stop()
        {
            _completed = true;
            SpeechRecognitionEngine engine = _engine;
            _engine = null;
            if (engine != null)
            {
                try { engine.RecognizeAsyncCancel(); } catch { }
                try { engine.Dispose(); } catch { }
            }
        }

        public void Dispose() { Stop(); }
    }

    /// <summary>
    /// Optional local Whisper CLI backend (e.g. whisper.cpp whisper-cli.exe / main.exe).
    /// No model is bundled into Aegis.exe; users install their own binary and ggml model file.
    /// </summary>
    public sealed class WhisperCliRecognitionProvider : ISpeechRecognitionProvider
    {
        private volatile bool _stopRequested;
        public string Name { get { return "whisper"; } }

        public static string ParseWhisperOutput(string stdout)
        {
            if (String.IsNullOrWhiteSpace(stdout)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                // Strip optional whisper.cpp timestamp prefix: [00:00:00.000 --> 00:00:03.000]
                if (line.StartsWith("[") && line.Contains("]"))
                {
                    int close = line.IndexOf(']');
                    if (close > 0 && close + 1 < line.Length && line.Contains("-->"))
                        line = line.Substring(close + 1).Trim();
                }
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append(" ");
                sb.Append(line);
            }
            return sb.ToString().Trim();
        }

        public static string BuildArguments(string modelPath, string wavPath, string language)
        {
            string lang = String.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
            return "-m \"" + modelPath + "\" -f \"" + wavPath + "\" -l " + lang + " -nt --no-prints";
        }

        public void StartSingleShot(
            DeviceSettings settings,
            Action<int> onLevel,
            Action<string> onStatus,
            Action<SpeechRecognitionResult> onResult)
        {
            _stopRequested = false;
            string exe = (settings.WhisperExecutablePath ?? "").Trim();
            string model = (settings.WhisperModelPath ?? "").Trim();
            string lang = String.IsNullOrWhiteSpace(settings.WhisperLanguage) ? "auto" : settings.WhisperLanguage.Trim();
            string micName = String.IsNullOrWhiteSpace(settings.SpeechMicrophoneName) ? "System default" : settings.SpeechMicrophoneName;

            if (exe.Length == 0 || !File.Exists(exe))
            {
                onResult(new SpeechRecognitionResult
                {
                    Engine = Name, Language = lang, Microphone = micName,
                    ErrorKind = "provider_missing",
                    ErrorMessage = "Local Whisper executable not found. Configure the path to whisper-cli.exe in Settings > Voice, or switch back to Windows SAPI."
                });
                return;
            }
            if (model.Length == 0 || !File.Exists(model))
            {
                onResult(new SpeechRecognitionResult
                {
                    Engine = Name, Language = lang, Microphone = micName,
                    ErrorKind = "provider_missing",
                    ErrorMessage = "Local Whisper model file (.bin) not found. Download a model (e.g. ggml-base.en.bin) and set its path in Settings > Voice."
                });
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                string wavPath = Path.Combine(Path.GetTempPath(), "aegis-ptt-" + Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    int deviceIndex = SpeechHardware.ResolveDeviceIndex(settings.SpeechMicrophoneName);
                    if (onStatus != null) onStatus("Recording locally with Whisper (" + lang + "). Press Push to talk to cancel.");
                    string recErr;
                    if (!SpeechHardware.RecordWav(wavPath, deviceIndex, Math.Max(4, Math.Min(20, settings.RecordingSeconds)) * 1000, () => _stopRequested, onLevel, out recErr))
                    {
                        onResult(new SpeechRecognitionResult
                        {
                            Engine = Name, Language = lang, Microphone = micName,
                            ErrorKind = "microphone", ErrorMessage = recErr
                        });
                        return;
                    }
                    if (_stopRequested) return;
                    if (onStatus != null) onStatus("Transcribing locally with Whisper…");
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = BuildArguments(model, wavPath, lang),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };
                    string stdout;
                    string stderr;
                    int exitCode;
                    using (Process proc = Process.Start(psi))
                    {
                        proc.BeginErrorReadLine();
                        var read = System.Threading.Tasks.Task.Factory.StartNew(() => proc.StandardOutput.ReadToEnd());
                        var timer = Stopwatch.StartNew();
                        while (!_stopRequested && timer.ElapsedMilliseconds < 30000 && !proc.WaitForExit(100)) { }
                        if (_stopRequested) { try { proc.Kill(); } catch { } return; }
                        if (!proc.HasExited || !read.Wait(1000))
                        {
                            try { proc.Kill(); } catch { }
                            onResult(new SpeechRecognitionResult
                            {
                                Engine = Name, Language = lang, Microphone = micName,
                                ErrorKind = "timeout", ErrorMessage = "Local Whisper timed out after 30 seconds."
                            });
                            return;
                        }
                        stdout = read.Result;
                        stderr = "";
                        exitCode = proc.ExitCode;
                    }
                    if (exitCode != 0)
                    {
                        onResult(new SpeechRecognitionResult
                        {
                            Engine = Name, Language = lang, Microphone = micName,
                            ErrorKind = "recognition", ErrorMessage = "Whisper exited with code " + exitCode + ": " + (stderr ?? "").Trim()
                        });
                        return;
                    }
                    string text = ParseWhisperOutput(stdout);
                    if (String.IsNullOrWhiteSpace(text))
                    {
                        onResult(new SpeechRecognitionResult
                        {
                            Engine = Name, Language = lang, Microphone = micName,
                            ErrorKind = "timeout", ErrorMessage = "Whisper returned no speech transcript. Check microphone level and speak closer to the mic."
                        });
                        return;
                    }
                    onResult(new SpeechRecognitionResult
                    {
                        Engine = Name,
                        Language = lang,
                        Microphone = micName,
                        Transcript = text,
                        Confidence = 0.0f,
                        ConfidenceUnknown = true
                    });
                }
                catch (Exception ex)
                {
                    onResult(new SpeechRecognitionResult
                    {
                        Engine = Name, Language = lang, Microphone = micName,
                        ErrorKind = "recognition", ErrorMessage = "Local Whisper failed: " + ex.Message
                    });
                }
                finally
                {
                    try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
                }
            });
        }

        public void Stop() { _stopRequested = true; }
        public void Dispose() { Stop(); }
    }
}
