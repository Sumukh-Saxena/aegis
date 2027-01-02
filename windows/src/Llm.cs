using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Aegis.Windows
{
    public sealed class LlmClient
    {
        private static readonly ConcurrentDictionary<string, DateTime> QuotaUntil = new ConcurrentDictionary<string, DateTime>();
        private readonly string _baseUrl;
        private readonly string _model;
        private readonly string _apiKey;
        public int TimeoutMs { get; set; }

        public LlmClient(string baseUrl, string model, string apiKey)
        {
            _baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            _model = (model ?? "").Trim();
            _apiKey = (apiKey ?? "").Trim();
            TimeoutMs = 15000;
        }

        public string ModelName { get { return _model; } }
        public bool IsConfigured { get { return _baseUrl.Length > 0 && _model.Length > 0; } }

        public string Complete(string systemPrompt, string userPrompt, int maxTokens)
        {
            if (!IsConfigured) throw new InvalidOperationException("Set an AI endpoint and model in Settings.");
            var serializer = new JavaScriptSerializer();
            var payload = new Dictionary<string, object> {
                { "model", _model }, { "messages", new[] { new { role = "system", content = systemPrompt }, new { role = "user", content = userPrompt } } },
                { "stream", false }
            };
            SetCompletionBudget(payload, maxTokens);
            var root = Request("/chat/completions", serializer.Serialize(payload));
            var first = At(ArrayAt(root, "choices").FirstOrDefault());
            var message = At(Value(first, "message"));
            object content = Value(message, "content");
            string reply = content as string ?? Value(first, "text") as string;
            if (reply == null && content is object[])
                reply = String.Concat(((object[])content).Select(p => Value(At(p), "text") as string));
            if (String.IsNullOrWhiteSpace(reply)) throw new InvalidOperationException("The AI provider returned no reply.");
            return reply.Trim();
        }

        internal DialogueReply Converse(AegisState snapshot, DeviceSettings settings, string question,
            IEnumerable<DialogueMessage> history, Func<bool> reserve, CancellationToken token, Action onStreaming)
        {
            var serializer = new JavaScriptSerializer();
            bool nativeTools = settings.LlmNativeTools;
            long now = TimeUtil.Now();
            var messages = new List<object>
            {
                new { role = "system", content = DialogueTools.Prompt(settings, now, nativeTools) + "\nLocal time: " + TimeUtil.FormatDateTime(now) }
            };
            if (!settings.LlmMinimalContext && settings.LlmShareHistory)
                messages.AddRange(history.Select(turn => (object)new { role = turn.Role, content = turn.Text }));
            messages.Add(new { role = "user", content = question });
            var executed = new List<string>();
            ParsedCommand proposal = null;
            for (int round = 0; round < 5; round++)
            {
                token.ThrowIfCancellationRequested();
                if (!reserve()) throw new InvalidOperationException("The daily AI request limit has been reached.");
                token.ThrowIfCancellationRequested();
                bool stream = settings.LlmStreaming && !nativeTools;
                var payload = new Dictionary<string, object> { { "model", _model }, { "messages", messages },
                    { "stream", stream } };
                SetCompletionBudget(payload, 500);
                if (nativeTools) payload["tools"] = DialogueTools.Definitions();
                Dictionary<string, object> response;
                try
                {
                    response = Request("/chat/completions", serializer.Serialize(payload), token, stream ? onStreaming : null);
                }
                catch (InvalidOperationException error)
                {
                    if (round != 0 || !nativeTools || !IsToolCompatibilityError(error)) throw;
                    nativeTools = false;
                    messages[0] = new { role = "system", content = DialogueTools.Prompt(settings, now, false) };
                    continue;
                }
                var message = At(Value(At(ArrayAt(response, "choices").FirstOrDefault()), "message"));
                string reply = (Value(message, "content") as string ?? "").Trim();
                object[] calls;
                if (nativeTools) calls = ArrayAt(message, "tool_calls");
                else
                {
                    string json = Unwrap(reply);
                    var envelope = json.StartsWith("{", StringComparison.Ordinal) ? At(ParseToolJson(serializer, json)) : null;
                    calls = ArrayAt(envelope, "tool_calls");
                    if (envelope != null && calls.Length == 0) throw new InvalidOperationException("The model returned an invalid tool request.");
                }
                if (calls.Length == 0)
                {
                    if (reply.Length == 0) throw new InvalidOperationException("The AI provider returned no reply.");
                    return new DialogueReply { Text = reply, Proposal = proposal, Tools = String.Join(", ", executed.ToArray()) };
                }
                if (calls.Length > 5 || round == 4) throw new InvalidOperationException("The conversation exceeded its local tool limit.");
                var parsed = new List<DialogueCall>();
                foreach (object raw in calls)
                {
                    var obj = At(raw);
                    var data = nativeTools ? At(Value(obj, "function")) : obj;
                    object args = Value(data, "arguments");
                    if (nativeTools && args is string) args = ParseToolJson(serializer, (string)args);
                    var call = new DialogueCall { Name = Value(data, "name") as string, Arguments = At(args),
                        Id = Value(obj, "id") as string };
                    if (!DialogueTools.Valid(call) || (nativeTools && String.IsNullOrWhiteSpace(call.Id)))
                        throw new InvalidOperationException("The model requested an invalid or unsupported Aegis tool.");
                    parsed.Add(call);
                }
                if (nativeTools)
                    messages.Add(new { role = "assistant", content = reply, tool_calls = calls });
                else messages.Add(new { role = "assistant", content = reply });
                foreach (var call in parsed)
                {
                    token.ThrowIfCancellationRequested();
                    string data;
                    if (DialogueTools.IsWrite(call.Name))
                    {
                        if (proposal != null)
                            data = "Another change is already awaiting confirmation. This change was not applied.";
                        else
                        {
                            proposal = DialogueTools.Proposal(call, now);
                            data = proposal == null ? "Invalid change details. Nothing was applied."
                                : "Proposed for local confirmation. Nothing has been applied.";
                        }
                    }
                    else data = DialogueTools.Read(snapshot, settings, call, now);
                    executed.Add(call.Name);
                    if (nativeTools) messages.Add(new { role = "tool", tool_call_id = call.Id, content = data });
                    else messages.Add(new { role = "user", content = serializer.Serialize(new { local_tool_result = call.Name, data }) });
                }
            }
            throw new InvalidOperationException("The conversation exceeded its local tool limit.");
        }

        private static bool IsToolCompatibilityError(InvalidOperationException error)
        {
            return error.Message.StartsWith("HTTP 400:", StringComparison.Ordinal) ||
                error.Message.StartsWith("HTTP 422:", StringComparison.Ordinal);
        }

        private static object ParseToolJson(JavaScriptSerializer serializer, string json)
        {
            try { return serializer.DeserializeObject(json); }
            catch (ArgumentException) { throw new InvalidOperationException("The model returned malformed tool JSON."); }
        }

        private bool IsGroq { get { return String.Equals(_baseUrl, AiProviders.GroqBaseUrl, StringComparison.OrdinalIgnoreCase); } }

        private void SetCompletionBudget(Dictionary<string, object> payload, int maxTokens)
        {
            bool reasoning = IsGroq && _model.StartsWith("openai/gpt-oss-", StringComparison.Ordinal);
            payload[IsGroq ? "max_completion_tokens" : "max_tokens"] = reasoning ? Math.Max(256, maxTokens) : maxTokens;
            if (reasoning) payload["reasoning_effort"] = "low";
        }

        private static string Unwrap(string text)
        {
            const string fence = "```";
            int line = text.IndexOf('\n');
            if (line >= 0 && text.StartsWith(fence, StringComparison.Ordinal) && text.EndsWith(fence, StringComparison.Ordinal) && text.Length > line + 4)
                return text.Substring(line + 1, text.Length - line - 4).Trim();
            return text;
        }

        public string[] DiscoverModels()
        {
            var root = Request("/models", null);
            if (!(Value(root, "data") is object[]))
                throw new InvalidOperationException("This endpoint did not return an OpenAI-compatible model list.");
            return ArrayAt(root, "data").Select(m => Value(At(m), "id") as string)
                .Where(m => !String.IsNullOrWhiteSpace(m)).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();
        }

        public void TestConnection()
        {
            if (IsGroq && !DiscoverModels().Contains(_model))
                throw new InvalidOperationException("Groq authentication succeeded. Choose a model from Discover models.");
            Complete("This is a connection test.", "Reply with OK.", 32);
        }

        public static bool IsValidEndpoint(string baseUrl)
        {
            Uri url;
            return Uri.TryCreate(baseUrl, UriKind.Absolute, out url)
                && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
                && url.Host.Length > 0 && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;
        }

        private Dictionary<string, object> Request(string path, string payload, CancellationToken token = default(CancellationToken), Action onStreaming = null)
        {
            if (!IsValidEndpoint(_baseUrl)) throw new InvalidOperationException("Enter a valid HTTP or HTTPS AI base URL.");
            DateTime blockedUntil;
            if (QuotaUntil.TryGetValue(_baseUrl, out blockedUntil) && blockedUntil > DateTime.UtcNow)
                throw new InvalidOperationException("The AI provider is rate limited. Try again after " + blockedUntil.ToLocalTime().ToString("g") + ".");
            var request = (HttpWebRequest)WebRequest.Create(_baseUrl + path);
            request.Method = payload == null ? "GET" : "POST";
            request.AllowAutoRedirect = false;
            if (AiProviders.IsLoopbackUrl(_baseUrl)) request.Proxy = null;
            request.Accept = "application/json";
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            request.KeepAlive = false;
            if (_apiKey.Length > 0) request.Headers["Authorization"] = "Bearer " + _apiKey;

            var deadline = System.Diagnostics.Stopwatch.StartNew();
            using (token.Register(request.Abort))
            using (var timeout = new Timer(_ => request.Abort(), null, TimeoutMs, Timeout.Infinite))
            try
            {
                token.ThrowIfCancellationRequested();
                if (payload != null)
                {
                    byte[] body = Encoding.UTF8.GetBytes(payload);
                    request.ContentType = "application/json; charset=utf-8";
                    request.ContentLength = body.Length;
                    using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode != 200) throw HttpError((int)response.StatusCode, response.Headers["Retry-After"]);
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        if (onStreaming != null && response.ContentType.Contains("text/event-stream"))
                        {
                            var streamText = new StringBuilder();
                            var parser = new JavaScriptSerializer();
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                token.ThrowIfCancellationRequested();
                                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                                string data = line.Substring(5).Trim();
                                if (data == "[DONE]") break;
                                var chunk = At(parser.DeserializeObject(data));
                                var delta = At(Value(At(ArrayAt(chunk, "choices").FirstOrDefault()), "delta"));
                                var piece = Value(delta, "content") as string;
                                if (String.IsNullOrEmpty(piece)) continue;
                                if (streamText.Length == 0) onStreaming();
                                if (streamText.Length + piece.Length > 32768) throw new InvalidOperationException("The AI response was too large.");
                                streamText.Append(piece);
                            }
                            return new Dictionary<string, object> { { "choices", new object[] {
                                new Dictionary<string, object> { { "message", new Dictionary<string, object> { { "content", streamText.ToString() } } } }
                            } } };
                        }
                        var buffer = new char[4096];
                        var result = new StringBuilder();
                        int count;
                        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (deadline.ElapsedMilliseconds > TimeoutMs) throw new InvalidOperationException("The AI request timed out.");
                            if (result.Length + count > 4 * 1024 * 1024) throw new InvalidOperationException("The AI response was too large.");
                            result.Append(buffer, 0, count);
                        }
                        try
                        {
                            var root = At(new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.DeserializeObject(result.ToString()));
                            if (root != null && Value(root, "error") == null) return root;
                        }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                        throw new InvalidOperationException("The AI provider returned an unexpected response.");
                    }
                }
            }
            catch (WebException error)
            {
                token.ThrowIfCancellationRequested();
                using (var response = error.Response as HttpWebResponse)
                    if (response != null) throw HttpError((int)response.StatusCode, response.Headers["Retry-After"]);
                if ((error.Status == WebExceptionStatus.Timeout || deadline.ElapsedMilliseconds >= TimeoutMs)) throw new InvalidOperationException("The AI request timed out.");
                string reason;
                switch (error.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure: reason = "DNS could not resolve the provider hostname."; break;
                    case WebExceptionStatus.ProxyNameResolutionFailure: reason = "DNS could not resolve the configured proxy."; break;
                    case WebExceptionStatus.TrustFailure: reason = "The provider certificate could not be trusted. Check the system clock and certificate store."; break;
                    case WebExceptionStatus.SecureChannelFailure: reason = "TLS handshake failed. The provider requires a compatible TLS connection."; break;
                    case WebExceptionStatus.ConnectFailure: reason = "Connection refused or unreachable."; break;
                    default: reason = "Connection failed (" + error.Status + ")."; break;
                }
                throw new InvalidOperationException(new Uri(_baseUrl).Host + ": " + reason);
            }
            catch (IOException)
            {
                throw new InvalidOperationException("The AI connection timed out or closed before the reply arrived.");
            }
        }

        private InvalidOperationException HttpError(int status, string retryAfter)
        {
            if (status == 429 || status == 402)
            {
                int seconds;
                DateTimeOffset retryDate;
                if (!Int32.TryParse(retryAfter, out seconds))
                    seconds = DateTimeOffset.TryParse(retryAfter, out retryDate)
                        ? (int)Math.Max(0, Math.Min(86400, (retryDate - DateTimeOffset.UtcNow).TotalSeconds)) : 60;
                QuotaUntil[_baseUrl] = DateTime.UtcNow.AddSeconds(Math.Max(30, Math.Min(86400, seconds)));
                return new InvalidOperationException("The AI provider reported a quota, rate limit, or credit limit (HTTP " + status + ").");
            }
            if (status == 401) return new InvalidOperationException("HTTP 401: API key missing or rejected.");
            if (status == 403) return new InvalidOperationException("HTTP 403: API key or organization lacks access.");
            if (status == 404) return new InvalidOperationException("HTTP 404: Endpoint or model not found. Verify the base URL and discover available models.");
            if (status == 400 || status == 422) return new InvalidOperationException("HTTP " + status + ": Provider rejected the request. Check model compatibility and disable native tools if unsupported.");
            if (status == 408 || status == 504) return new InvalidOperationException("The AI request timed out at the provider.");
            return new InvalidOperationException("The AI provider returned HTTP " + status + ". Check the base URL and model.");
        }

        internal static Dictionary<string, object> At(object value) { return value as Dictionary<string, object>; }
        internal static object Value(Dictionary<string, object> obj, string key)
        {
            object value;
            return obj != null && obj.TryGetValue(key, out value) ? value : null;
        }
        private static object[] ArrayAt(Dictionary<string, object> obj, string key)
        {
            return Value(obj, key) as object[] ?? new object[0];
        }
    }
    internal sealed class DialogueMessage
    {
        public string Role, Text;
        public DialogueMessage(string role, string text) { Role = role; Text = text.Length > 700 ? text.Substring(0, 700) : text; }
    }

    internal sealed class DialogueReply
    {
        public string Text, Tools;
        public ParsedCommand Proposal;
        public bool UsedFallback;
        public string Provider = "";
        public string FallbackNotice = "";
    }
}
