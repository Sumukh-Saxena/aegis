using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace Aegis.Windows
{
    public sealed class ConversationMessage
    {
        public ConversationMessage() { Role = "user"; Content = ""; }
        public ConversationMessage(string role, string content) { Role = role; Content = content; }
        public string Role { get; set; }
        public string Content { get; set; }
    }

    /// <summary>
    /// Optional OpenAI-compatible chat completions client. Works with a local Ollama / LM Studio server
    /// (no API key, no paid dependency) or any compatible hosted endpoint if the user configures one.
    /// </summary>
    public sealed class LlmClient
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();
        private readonly string _baseUrl;
        private readonly string _model;
        private readonly string _apiKey;
        public int TimeoutMs { get; set; }

        public LlmClient(string baseUrl, string model, string apiKey)
        {
            _baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            _model = (model ?? "").Trim();
            _apiKey = apiKey ?? "";
            TimeoutMs = 45000;
        }

        public string ModelName { get { return _model; } }
        public bool IsConfigured { get { return _baseUrl.Length > 0 && _model.Length > 0; } }

        public string Complete(string systemPrompt, string userPrompt, int maxTokens)
        {
            List<ConversationMessage> messages = new List<ConversationMessage>();
            if (!String.IsNullOrWhiteSpace(systemPrompt)) messages.Add(new ConversationMessage("system", systemPrompt));
            messages.Add(new ConversationMessage("user", userPrompt));
            return Chat(messages, maxTokens);
        }

        public string Chat(List<ConversationMessage> messages, int maxTokens)
        {
            if (!IsConfigured) throw new InvalidOperationException("No LLM endpoint and model are configured.");
            if (!_baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !_baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The LLM base URL must start with http:// or https://.");
            string url = _baseUrl + "/chat/completions";
            object payload = new
            {
                model = _model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
                temperature = 0.3,
                max_tokens = Math.Max(32, maxTokens),
                stream = false
            };
            byte[] body = Encoding.UTF8.GetBytes(Serializer.Serialize(payload));
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.Accept = "application/json";
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            request.KeepAlive = false;
            if (_apiKey.Length > 0)
                request.Headers["Authorization"] = "Bearer " + _apiKey;
            request.ContentLength = body.Length;
            using (Stream stream = request.GetRequestStream())
                stream.Write(body, 0, body.Length);

            string responseText;
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream responseStream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(responseStream, Encoding.UTF8))
                    responseText = reader.ReadToEnd();
            }
            catch (WebException exception)
            {
                string detail = exception.Message;
                try
                {
                    if (exception.Response != null)
                    {
                        using (StreamReader reader = new StreamReader(exception.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            string errorBody = reader.ReadToEnd();
                            if (!String.IsNullOrWhiteSpace(errorBody)) detail = Trim(errorBody, 240);
                        }
                    }
                }
                catch { }
                throw new InvalidOperationException("The LLM request failed: " + detail);
            }

            string content = ExtractContent(responseText);
            if (String.IsNullOrWhiteSpace(content))
                throw new InvalidOperationException("The LLM returned an empty or unexpected response.");
            return content.Trim();
        }

        private static string ExtractContent(string responseJson)
        {
            object parsed = Serializer.DeserializeObject(responseJson ?? "");
            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null) return null;
            object error;
            if (root.TryGetValue("error", out error) && error != null)
            {
                Dictionary<string, object> errorObject = error as Dictionary<string, object>;
                if (errorObject != null && errorObject.ContainsKey("message")) throw new InvalidOperationException("The LLM returned an error: " + Convert.ToString(errorObject["message"]));
                throw new InvalidOperationException("The LLM returned an error: " + Convert.ToString(error));
            }
            object choicesObject;
            if (!root.TryGetValue("choices", out choicesObject)) return null;
            object[] choices = choicesObject as object[];
            if (choices == null || choices.Length == 0) return null;
            Dictionary<string, object> first = choices[0] as Dictionary<string, object>;
            if (first == null) return null;
            object messageObject;
            if (first.TryGetValue("message", out messageObject))
            {
                Dictionary<string, object> message = messageObject as Dictionary<string, object>;
                object contentObject;
                if (message != null && message.TryGetValue("content", out contentObject))
                {
                    string content = contentObject as string;
                    if (content != null) return content;
                    object[] parts = contentObject as object[];
                    if (parts != null)
                    {
                        StringBuilder builder = new StringBuilder();
                        foreach (object part in parts)
                        {
                            Dictionary<string, object> partObject = part as Dictionary<string, object>;
                            if (partObject != null && partObject.ContainsKey("text")) builder.Append(Convert.ToString(partObject["text"]));
                        }
                        return builder.ToString();
                    }
                }
            }
            object textObject;
            if (first.TryGetValue("text", out textObject)) return textObject as string;
            return null;
        }

        private static string Trim(string value, int max)
        {
            string clean = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length <= max ? clean : clean.Substring(0, max) + "…";
        }

        public string AskAegis(AegisState state, List<ConversationMessage> history, string question, long now, int maxTokens)
        {
            string system = BuildSystemPrompt(state, now);
            List<ConversationMessage> messages = new List<ConversationMessage>();
            messages.Add(new ConversationMessage("system", system));
            if (history != null)
            {
                foreach (ConversationMessage turn in history.Where(t => t != null && (t.Role == "user" || t.Role == "assistant")).Reverse().Take(8).Reverse())
                    messages.Add(new ConversationMessage(turn.Role, Trim(turn.Content, 800)));
            }
            messages.Add(new ConversationMessage("user", question));
            return Chat(messages, maxTokens);
        }

        public static string BuildSystemPrompt(AegisState state, long now)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("You are Aegis, a concise, practical personal secretary assistant running locally on the user's device. ");
            builder.Append("Today is ").Append(TimeUtil.FormatDayLong(TimeUtil.MillsToLocal(now).Date)).Append(". ");
            string name = (state.Settings.UserName ?? "").Trim();
            if (name.Length > 0) builder.Append("The user's name is ").Append(name).Append(". ");
            builder.Append("Answer in at most 120 words unless the user asks for detail. Be honest about uncertainty. ");
            builder.Append("You cannot change tasks, calendar, projects or memories yourself. If the user asks for a change, tell them the exact command to say or type (for example: add task ...; complete ...; move ... to ...; worked on ... for 30 minutes; remember that ...). ");
            builder.Append("Use only the local context below as facts about the user; do not invent commitments, memories or events.").Append("\n\n");

            FocusSuggestion focus = FocusEngine.Suggest(state, now);
            List<TaskItem> open = StateQuery.OpenTasks(state);
            builder.Append("Local context:\n- Open tasks: ").Append(open.Count).Append("\n");
            foreach (TaskItem task in open.OrderByDescending(t => PriorityEngine.Score(state, t, now)).Take(5))
            {
                PriorityBreakdown priority = PriorityEngine.Explain(state, task, now);
                builder.Append("  • ").Append(task.Title).Append(" (").Append(priority.Label);
                if (task.DueAt > 0) builder.Append(", due ").Append(TimeUtil.FormatDateTime(task.DueAt));
                string projectTitle = StateQuery.ProjectTitle(state, task.ProjectId);
                if (projectTitle.Length > 0) builder.Append(", project ").Append(projectTitle);
                builder.Append(")\n");
            }
            List<RiskWarning> risks = RiskEngine.DetectAll(state, now, 7);
            if (risks.Count > 0)
            {
                builder.Append("- Warnings:\n");
                foreach (RiskWarning warning in risks.Take(3)) builder.Append("  • ").Append(warning.Detail).Append("\n");
            }
            if (focus.Warnings.Count == 0 && risks.Count == 0) builder.Append("- No urgent warnings.\n");
            PlanResult plan = CapacityEngine.BuildPlan(state, now, 7);
            builder.Append("- Capacity next 7 days: ").Append(plan.TotalDueMinutes).Append(" min due vs ").Append(plan.TotalAvailableMinutes).Append(" min free.\n");
            List<MemoryItem> memories = state.Memories.Where(m => !m.Deleted).OrderByDescending(m => m.Pinned).ThenByDescending(m => m.Importance).Take(12).ToList();
            if (memories.Count > 0)
            {
                builder.Append("- Saved long-term memories (user-authored, editable):\n");
                foreach (MemoryItem memory in memories) builder.Append("  • [").Append(memory.Category).Append("] ").Append(memory.Title).Append(": ").Append(Trim(memory.Content, 240)).Append("\n");
            }
            List<BehavioralInsight> insights = BehaviorEngine.Analyze(state, now).Take(3).ToList();
            if (insights.Count > 0)
            {
                builder.Append("- Recent behavioural patterns:\n");
                foreach (BehavioralInsight insight in insights) builder.Append("  • ").Append(insight.Title).Append(": ").Append(insight.Detail).Append("\n");
            }
            return builder.ToString();
        }
    }
}
