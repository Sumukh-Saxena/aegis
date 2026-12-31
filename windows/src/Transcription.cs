using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Aegis.Windows
{
    public static class Transcription
    {
        public const string GroqUrl = "https://api.groq.com/openai/v1/audio/transcriptions";
        public const string GroqModel = "whisper-large-v3-turbo";
        private static readonly ConcurrentDictionary<string, DateTime> RetryAt = new ConcurrentDictionary<string, DateTime>();

        public static bool IsEndpoint(string value)
        {
            return LlmClient.IsValidEndpoint(value) && new Uri(value).Scheme == Uri.UriSchemeHttps;
        }

        public static string ResolveKey(DeviceSettings settings, LocalSecrets secrets)
        {
            if (!settings.TranscriptionReuseGroqKey) return secrets.TranscriptionApiKey ?? "";
            if (String.Equals((settings.TranscriptionUrl ?? "").TrimEnd('/'), GroqUrl, StringComparison.OrdinalIgnoreCase)
                && String.Equals((settings.LlmBaseUrl ?? "").TrimEnd('/'), "https://api.groq.com/openai/v1", StringComparison.OrdinalIgnoreCase))
                return secrets.LlmApiKey ?? "";
            throw new InvalidOperationException("Groq key reuse requires both endpoints to use Groq.");
        }

        public static bool Reserve(DeviceSettings settings, long now)
        {
            DateTime retry;
            if (RetryAt.TryGetValue(settings.TranscriptionUrl ?? "", out retry) && retry > DateTime.UtcNow)
                throw new InvalidOperationException("Transcription is temporarily rate limited.");
            string today = TimeUtil.MillsToLocal(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (settings.TranscriptionBudgetDate != today)
            {
                settings.TranscriptionBudgetDate = today;
                settings.TranscriptionRequestsToday = 0;
            }
            if (settings.TranscriptionRequestsToday >= settings.TranscriptionDailyBudget) return false;
            settings.TranscriptionRequestsToday++;
            return true;
        }

        private static void Field(Stream stream, string boundary, string name, string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            Write(stream, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + name + "\"\r\n\r\n" + value.Trim() + "\r\n");
        }

        private static void Write(Stream stream, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        internal static byte[] Multipart(string boundary, DeviceSettings settings, byte[] wav)
        {
            using (var stream = new MemoryStream())
            {
                Field(stream, boundary, "model", settings.TranscriptionModel);
                Field(stream, boundary, "response_format", "json");
                Field(stream, boundary, "language", settings.TranscriptionLanguage);
                Field(stream, boundary, "prompt", settings.TranscriptionVocabulary);
                Write(stream, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"speech.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
                stream.Write(wav, 0, wav.Length);
                Write(stream, "\r\n--" + boundary + "--\r\n");
                return stream.ToArray();
            }
        }

        public static string Send(DeviceSettings settings, string key, byte[] wav, CancellationToken token)
        {
            string url = (settings.TranscriptionUrl ?? "").Trim();
            if (!IsEndpoint(url) || String.IsNullOrWhiteSpace(settings.TranscriptionModel))
                throw new InvalidOperationException("Set an HTTPS transcription endpoint and model.");
            DateTime retry;
            if (RetryAt.TryGetValue(url, out retry) && retry > DateTime.UtcNow)
                throw new InvalidOperationException("Transcription is temporarily rate limited.");
            token.ThrowIfCancellationRequested();
            string boundary = "Aegis" + Guid.NewGuid().ToString("N");
            byte[] body = Multipart(boundary, settings, wav);
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 20000;
            request.ContentType = "multipart/form-data; boundary=" + boundary;
            request.ContentLength = body.Length;
            if (!String.IsNullOrWhiteSpace(key)) request.Headers["Authorization"] = "Bearer " + key.Trim();
            using (token.Register(request.Abort))
            using (var deadline = new Timer(_ => request.Abort(), null, 20000, Timeout.Infinite))
            {
                try
                {
                    using (Stream output = request.GetRequestStream()) output.Write(body, 0, body.Length);
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if ((int)response.StatusCode != 200) throw new InvalidOperationException("Unexpected transcription response.");
                        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                        {
                            var buffer = new char[65537];
                            int count = reader.ReadBlock(buffer, 0, buffer.Length);
                            if (count == buffer.Length) throw new InvalidOperationException("Transcription response is too large.");
                            var root = LlmClient.At(new JavaScriptSerializer().DeserializeObject(new String(buffer, 0, count)));
                            return (LlmClient.Value(root, "text") as string ?? "").Trim();
                        }
                    }
                }
                catch (WebException ex)
                {
                    token.ThrowIfCancellationRequested();
                    using (var response = ex.Response as HttpWebResponse)
                    {
                        int status = response == null ? 0 : (int)response.StatusCode;
                        if (status == 429 || status == 402)
                        {
                            int seconds;
                            if (!Int32.TryParse(response.Headers["Retry-After"], out seconds)) seconds = 60;
                            RetryAt[url] = DateTime.UtcNow.AddSeconds(Math.Max(30, Math.Min(86400, seconds)));
                            throw new InvalidOperationException("Transcription quota or credit limit reached.");
                        }
                        if (status != 0) throw new InvalidOperationException("Transcription returned HTTP " + status + ".");
                    }
                    throw new InvalidOperationException("The transcription endpoint was unreachable or timed out.");
                }
                finally { Array.Clear(body, 0, body.Length); }
            }
        }
    }
}
