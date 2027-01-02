using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Aegis.Windows
{
    /// <summary>Shared provider defaults. No paid service is ever enabled automatically.</summary>
    public static class AiProviders
    {
        public const string GroqBaseUrl = "https://api.groq.com/openai/v1";
        public const string GroqReasoningModel = "openai/gpt-oss-120b";
        public const string GroqLightModel = "openai/gpt-oss-20b";
        public const string GroqSttUrl = "https://api.groq.com/openai/v1/audio/transcriptions";
        public const string GroqSttModel = "whisper-large-v3-turbo";
        public const string GroqTtsUrl = "https://api.groq.com/openai/v1/audio/speech";
        public const string GroqTtsModel = "canopylabs/orpheus-v1-english";
        public const string OllamaBaseUrl = "http://localhost:11434/v1";
        public const string OllamaRecommendedModel = "qwen3:4b";

        public static bool IsLoopbackHost(string host)
        {
            string value = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
            return value == "localhost" || value == "127.0.0.1" || value == "::1";
        }

        public static bool IsLoopbackUrl(string url)
        {
            Uri parsed;
            return Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out parsed)
                && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
                && IsLoopbackHost(parsed.Host);
        }
    }

    /// <summary>
    /// Routes conversational AI through the configured primary provider (for example Groq) and falls back
    /// to an explicitly configured local loopback endpoint (for example Ollama) when the primary fails.
    /// The fallback never receives an API key and never consumes the cloud daily quota.
    /// </summary>
    public static class AiRouter
    {
        public static LlmClient PrimaryClient(DeviceSettings settings, LocalSecrets secrets)
        {
            if (settings == null) throw new InvalidOperationException("Set an AI endpoint and model in Settings.");
            string key = secrets == null ? "" : (secrets.LlmApiKey ?? "");
            return new LlmClient(settings.LlmBaseUrl, settings.LlmModel, key);
        }

        public static bool HasFallback(DeviceSettings settings)
        {
            return settings != null && settings.LlmFallbackEnabled
                && !String.IsNullOrWhiteSpace(settings.LlmFallbackBaseUrl)
                && !String.IsNullOrWhiteSpace(settings.LlmFallbackModel);
        }

        internal static DialogueReply Converse(AegisState snapshot, DeviceSettings settings, string question,
            IEnumerable<DialogueMessage> history, Func<bool> reservePrimary, CancellationToken token, Action onStreaming)
        {
            if (settings == null) throw new InvalidOperationException("Set an AI endpoint and model in Settings.");
            token.ThrowIfCancellationRequested();
            LlmClient primary = PrimaryClient(settings, null);
            // The router does not own secrets; the caller builds the primary client when a key is required.
            // This overload is used by callers that pass no key through settings and therefore only works for local primary.
            return Route(snapshot, settings, primary, question, history, reservePrimary, token, onStreaming);
        }

        internal static DialogueReply Converse(AegisState snapshot, DeviceSettings settings, LocalSecrets secrets, string question,
            IEnumerable<DialogueMessage> history, Func<bool> reservePrimary, CancellationToken token, Action onStreaming)
        {
            if (settings == null) throw new InvalidOperationException("Set an AI endpoint and model in Settings.");
            token.ThrowIfCancellationRequested();
            LlmClient primary = PrimaryClient(settings, secrets);
            return Route(snapshot, settings, primary, question, history, reservePrimary, token, onStreaming);
        }

        private static DialogueReply Route(AegisState snapshot, DeviceSettings settings, LlmClient primary, string question,
            IEnumerable<DialogueMessage> history, Func<bool> reservePrimary, CancellationToken token, Action onStreaming)
        {
            string primaryError = null;
            if (primary.IsConfigured)
            {
                try
                {
                    DialogueReply reply = primary.Converse(snapshot, settings, question, history, reservePrimary, token, onStreaming);
                    reply.UsedFallback = false;
                    reply.Provider = primary.ModelName;
                    return reply;
                }
                catch (InvalidOperationException exception)
                {
                    token.ThrowIfCancellationRequested();
                    primaryError = exception.Message;
                }
            }
            else
            {
                primaryError = "No primary AI endpoint and model are configured.";
            }

            if (!HasFallback(settings))
                throw new InvalidOperationException(primaryError);

            if (!AiProviders.IsLoopbackUrl(settings.LlmFallbackBaseUrl))
                throw new InvalidOperationException(primaryError + " Local fallback is only allowed on localhost or 127.0.0.1.");

            if (!OllamaDiscovery.HasInstalledModel(settings.LlmFallbackBaseUrl, settings.LlmFallbackModel))
                throw new InvalidOperationException(primaryError + " Local fallback skipped: the selected Ollama model is unavailable.");

            DeviceSettings local = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(settings));
            local.LlmBaseUrl = settings.LlmFallbackBaseUrl.Trim();
            local.LlmModel = settings.LlmFallbackModel.Trim();
            local.LlmNativeTools = false;
            local.LlmStreaming = false;
            local.LlmEnabled = true;
            local.LlmFallbackEnabled = false;
            var fallback = new LlmClient(local.LlmBaseUrl, local.LlmModel, "");
            try
            {
                DialogueReply reply = fallback.Converse(snapshot, local, question, history, delegate { return true; }, token, onStreaming);
                reply.UsedFallback = true;
                reply.Provider = fallback.ModelName;
                reply.FallbackNotice = primaryError + " Using local model " + fallback.ModelName + ".";
                return reply;
            }
            catch (InvalidOperationException fallbackError)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException(primaryError + " Local fallback failed: " + fallbackError.Message);
            }
        }

        public static string Complete(DeviceSettings settings, LocalSecrets secrets, string systemPrompt, string userPrompt, int maxTokens)
        {
            if (settings == null) throw new InvalidOperationException("Set an AI endpoint and model in Settings.");
            LlmClient primary = PrimaryClient(settings, secrets);
            string primaryError = null;
            if (primary.IsConfigured)
            {
                try { return primary.Complete(systemPrompt, userPrompt, maxTokens); }
                catch (InvalidOperationException exception) { primaryError = exception.Message; }
            }
            else primaryError = "No primary AI endpoint and model are configured.";

            if (HasFallback(settings))
            {
                if (!AiProviders.IsLoopbackUrl(settings.LlmFallbackBaseUrl))
                    throw new InvalidOperationException(primaryError + " Local fallback is only allowed on localhost or 127.0.0.1.");
                try
                {
                    return new LlmClient(settings.LlmFallbackBaseUrl, settings.LlmFallbackModel, "")
                        .Complete(systemPrompt, userPrompt, maxTokens);
                }
                catch (InvalidOperationException fallbackError)
                {
                    throw new InvalidOperationException(primaryError + " Local fallback failed: " + fallbackError.Message);
                }
            }
            throw new InvalidOperationException(primaryError);
        }
    }

    /// <summary>Discovers already-installed local Ollama models. It never downloads or pulls models.</summary>
    public static class OllamaDiscovery
    {
        public static bool HasInstalledModel(string baseUrl, string model)
        {
            try { return DiscoverModels(baseUrl).Contains(model.Trim(), StringComparer.OrdinalIgnoreCase); }
            catch (InvalidOperationException) { return false; }
        }

        public static string[] DiscoverModels(string baseUrl)
        {
            string url = (baseUrl ?? "").Trim();
            if (!AiProviders.IsLoopbackUrl(url))
                throw new InvalidOperationException("Ollama discovery is only allowed on localhost or 127.0.0.1.");
            Uri parsed = new Uri(url);
            UriBuilder builder = new UriBuilder(parsed);
            builder.Path = "/api/tags";
            builder.Query = "";
            builder.Fragment = "";
            Uri endpoint = builder.Uri;
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Method = "GET";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 5000;
            request.ReadWriteTimeout = 5000;
            request.Accept = "application/json";
            request.KeepAlive = false;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode != 200)
                        throw new InvalidOperationException("Ollama returned HTTP " + (int)response.StatusCode + ".");
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        var buffer = new char[65537];
                        int count = reader.ReadBlock(buffer, 0, buffer.Length);
                        if (count == buffer.Length)
                            throw new InvalidOperationException("Ollama model list is too large.");
                        var root = LlmClient.At(new JavaScriptSerializer().DeserializeObject(new String(buffer, 0, count)));
                        object modelsValue = LlmClient.Value(root, "models");
                        var models = modelsValue as object[];
                        if (models == null) return new string[0];
                        var names = new List<string>();
                        foreach (object raw in models)
                        {
                            var item = LlmClient.At(raw);
                            var capabilities = LlmClient.Value(item, "capabilities") as object[];
                            if (capabilities != null && !capabilities.Contains("completion")) continue;
                            string name = LlmClient.Value(item, "name") as string;
                            if (String.IsNullOrWhiteSpace(name)) name = LlmClient.Value(item, "model") as string;
                            if (!String.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
                        }
                        return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
                    }
                }
            }
            catch (WebException)
            {
                throw new InvalidOperationException("Could not reach Ollama on this device. Is it running?");
            }
            catch (IOException)
            {
                throw new InvalidOperationException("Could not reach Ollama on this device. Is it running?");
            }
        }
    }

    /// <summary>Optional cloud text-to-speech (Groq Orpheus). Callers fall back to the native local voice on failure.</summary>
    public static class GroqSpeech
    {
        public const int MaxTextLength = 200;
        public const int MaxAudioBytes = 8 * 1024 * 1024;
        private static readonly ConcurrentDictionary<string, DateTime> RetryAt = new ConcurrentDictionary<string, DateTime>();

        public static string ResolveKey(LocalSecrets secrets)
        {
            if (secrets == null) return "";
            if (!String.IsNullOrWhiteSpace(secrets.LlmApiKey)) return secrets.LlmApiKey.Trim();
            return (secrets.TranscriptionApiKey ?? "").Trim();
        }

        public static bool IsEndpoint(string value)
        {
            return LlmClient.IsValidEndpoint(value);
        }

        internal static byte[] FinalizeWave(byte[] wav)
        {
            for (int offset = 12; offset <= wav.Length - 8;)
            {
                int remaining = wav.Length - offset - 8;
                int length = BitConverter.ToInt32(wav, offset + 4);
                bool data = wav[offset] == 'd' && wav[offset + 1] == 'a' && wav[offset + 2] == 't' && wav[offset + 3] == 'a';
                // Orpheus can stream PCM with unknown RIFF and data sizes. They are known after download.
                if (data && length == -1)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes(remaining), 0, wav, offset + 4, 4);
                    length = remaining;
                }
                if (length < 0 || length > remaining) throw new InvalidDataException("Invalid cloud voice WAV chunk length.");
                if (data)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes(wav.Length - 8), 0, wav, 4, 4);
                    return wav;
                }
                offset += 8 + length + (length & 1);
            }
            throw new InvalidDataException("Cloud voice WAV did not contain audio data.");
        }

        private static bool RequiresTerms(HttpWebResponse response)
        {
            try
            {
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    char[] buffer = new char[4096];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    var root = LlmClient.At(new JavaScriptSerializer().DeserializeObject(new String(buffer, 0, count)));
                    string code = LlmClient.Value(LlmClient.At(LlmClient.Value(root, "error")), "code") as string;
                    return code != null && code.IndexOf("terms", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch (IOException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        public static byte[] Synthesize(DeviceSettings settings, LocalSecrets secrets, string text)
        {
            return Synthesize(settings, secrets, text, CancellationToken.None);
        }

        public static byte[] Synthesize(DeviceSettings settings, LocalSecrets secrets, string text, CancellationToken token)
        {
            if (settings == null) throw new InvalidOperationException("Cloud voice is not configured.");
            string input = (text ?? "").Trim();
            if (input.Length == 0) throw new InvalidOperationException("There is nothing to speak.");
            if (input.Length > MaxTextLength) throw new InvalidOperationException("This reply is too long for Groq voice.");
            string url = (settings.TtsBaseUrl ?? "").Trim();
            if (!IsEndpoint(url)) throw new InvalidOperationException("Enter a valid HTTP or HTTPS cloud voice endpoint.");
            string model = (settings.TtsModel ?? "").Trim();
            if (model.Length == 0) throw new InvalidOperationException("Set a cloud voice model in Settings.");
            string voice = String.IsNullOrWhiteSpace(settings.TtsVoice) ? "autumn" : settings.TtsVoice.Trim();
            string key = ResolveKey(secrets);
            if (key.Length == 0) throw new InvalidOperationException("Set a Groq API key in Settings to use cloud voices.");
            DateTime retry;
            if (RetryAt.TryGetValue(url, out retry) && retry > DateTime.UtcNow)
                throw new InvalidOperationException("The cloud voice provider is temporarily rate limited.");
            token.ThrowIfCancellationRequested();
            var serializer = new JavaScriptSerializer();
            byte[] body = Encoding.UTF8.GetBytes(serializer.Serialize(new
            {
                model = model,
                input = input,
                voice = voice,
                response_format = "wav"
            }));
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Accept = "audio/wav";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 20000;
            request.KeepAlive = false;
            request.ContentType = "application/json; charset=utf-8";
            request.ContentLength = body.Length;
            request.Headers["Authorization"] = "Bearer " + key;
            using (token.Register(request.Abort))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if ((int)response.StatusCode != 200)
                            throw new InvalidOperationException("Cloud voice returned HTTP " + (int)response.StatusCode + ".");
                        using (Stream inputStream = response.GetResponseStream())
                        using (var output = new MemoryStream())
                        {
                            byte[] buffer = new byte[8192];
                            int read;
                            while ((read = inputStream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                if (output.Length + read > MaxAudioBytes)
                                    throw new InvalidOperationException("Cloud voice audio was too large.");
                                output.Write(buffer, 0, read);
                            }
                            byte[] wav = output.ToArray();
                            if (wav.Length < 44 || wav[0] != (byte)'R' || wav[1] != (byte)'I' || wav[2] != (byte)'F' || wav[3] != (byte)'F'
                                || wav[8] != (byte)'W' || wav[9] != (byte)'A' || wav[10] != (byte)'V' || wav[11] != (byte)'E')
                                throw new InvalidOperationException("Cloud voice returned an unexpected audio format.");
                            return FinalizeWave(wav);
                        }
                    }
                }
                catch (WebException error)
                {
                    token.ThrowIfCancellationRequested();
                    using (var response = error.Response as HttpWebResponse)
                    {
                        int status = response == null ? 0 : (int)response.StatusCode;
                        if (status == 429 || status == 402)
                        {
                            int seconds;
                            string retryAfter = response.Headers["Retry-After"];
                            if (!Int32.TryParse(retryAfter, out seconds))
                            {
                                DateTimeOffset retryDate;
                                seconds = DateTimeOffset.TryParse(retryAfter, out retryDate)
                                    ? (int)Math.Max(0, Math.Min(86400, (retryDate - DateTimeOffset.UtcNow).TotalSeconds)) : 60;
                            }
                            RetryAt[url] = DateTime.UtcNow.AddSeconds(Math.Max(30, Math.Min(86400, seconds)));
                            throw new InvalidOperationException("Cloud voice quota or rate limit reached.");
                        }
                        if ((status == 400 || status == 403) && RequiresTerms(response))
                            throw new InvalidOperationException("Groq Orpheus requires model terms acceptance (HTTP " + status + "). Open Groq Console > Models, accept the Orpheus terms, then test again.");
                        if (status == 401 || status == 403)
                            throw new InvalidOperationException("Cloud voice access denied (HTTP " + status + "). Check the API key and model permissions.");
                        if (status == 408 || status == 504 || error.Status == WebExceptionStatus.Timeout)
                            throw new InvalidOperationException("Cloud voice request timed out.");
                        if (status != 0)
                            throw new InvalidOperationException("Cloud voice returned HTTP " + status + ".");
                    }
                    if (error.Status == WebExceptionStatus.Timeout)
                        throw new InvalidOperationException("Cloud voice request timed out.");
                    throw new InvalidOperationException("Could not reach the cloud voice endpoint.");
                }
                catch (IOException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("The cloud voice connection closed before audio arrived.");
                }
            }
        }
    }
}
