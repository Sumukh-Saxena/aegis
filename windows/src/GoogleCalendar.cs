using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Aegis.Windows
{
    /// <summary>Raised when Google Calendar sign-in or event download fails.</summary>
    public sealed class GoogleCalendarException : Exception
    {
        public GoogleCalendarException(string message) : base(message) { }
        public GoogleCalendarException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class GoogleOAuthResult
    {
        public string Code { get; set; }
        public string State { get; set; }
        public string Error { get; set; }
    }

    public sealed class GoogleTokenResult
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        /// <summary>Unix epoch milliseconds when the access token expires (0 = unknown).</summary>
        public long ExpiresAt { get; set; }
    }

    public sealed class GoogleEvent
    {
        public GoogleEvent()
        {
            ExternalId = "";
            Title = "";
            Notes = "";
            Status = "";
        }

        public string ExternalId { get; set; }
        public string Title { get; set; }
        public string Notes { get; set; }
        public long StartAt { get; set; }
        public long EndAt { get; set; }
        public bool AllDay { get; set; }
        public bool Busy { get; set; }
        public string Status { get; set; }
    }

    /// <summary>
    /// Loopback OAuth redirect receiver for desktop apps. Listens only on 127.0.0.1 on a random free port using a
    /// raw TcpListener, so it needs no administrator URL reservation and never exposes anything beyond localhost.
    /// </summary>
    public sealed class LoopbackOAuthListener : IDisposable
    {
        private readonly TcpListener _listener;
        private bool _disposed;

        public int Port { get; private set; }
        public string RedirectUri { get; private set; }

        public LoopbackOAuthListener()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            RedirectUri = "http://127.0.0.1:" + Port + "/";
        }

        /// <summary>Blocks until the browser is redirected back with a code or error, or the timeout elapses.</summary>
        public GoogleOAuthResult WaitForCode(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1000, timeoutMs));
            while (DateTime.UtcNow < deadline && !_disposed)
            {
                if (!_listener.Pending())
                {
                    Thread.Sleep(50);
                    continue;
                }
                using (TcpClient client = _listener.AcceptTcpClient())
                {
                    try
                    {
                        client.ReceiveTimeout = 5000;
                        client.SendTimeout = 5000;
                        NetworkStream stream = client.GetStream();
                        string requestLine = ReadRequestLine(stream);
                        string target = ExtractTarget(requestLine);
                        string path = target;
                        int question = path.IndexOf('?');
                        if (question >= 0) path = path.Substring(0, question);
                        if (path != "/" && path.Length > 0)
                        {
                            WriteHtml(stream, 404, "Not found", "This address only receives the Aegis sign-in redirect.");
                            continue;
                        }
                        Dictionary<string, string> query = ParseQuery(target);
                        string code;
                        string state;
                        string error;
                        query.TryGetValue("code", out code);
                        query.TryGetValue("state", out state);
                        query.TryGetValue("error", out error);
                        if (!String.IsNullOrEmpty(error))
                        {
                            WriteHtml(stream, 200, "Aegis sign-in was not completed", "Google returned: " + Html(error) + ". You can close this tab.");
                            GoogleOAuthResult failed = new GoogleOAuthResult();
                            failed.Error = error;
                            failed.State = state ?? "";
                            return failed;
                        }
                        if (String.IsNullOrEmpty(code))
                        {
                            WriteHtml(stream, 400, "Aegis sign-in", "No authorization code was received. You can close this tab.");
                            continue;
                        }
                        WriteHtml(stream, 200, "Aegis is connected", "Sign-in complete. You can close this tab and return to Aegis.");
                        GoogleOAuthResult result = new GoogleOAuthResult();
                        result.Code = code;
                        result.State = state ?? "";
                        return result;
                    }
                    catch (IOException) { }
                    catch (SocketException) { }
                }
            }
            throw new GoogleCalendarException("Timed out waiting for the browser sign-in to finish. Try again and complete the consent screen in your browser.");
        }

        private static string ReadRequestLine(NetworkStream stream)
        {
            MemoryStream buffer = new MemoryStream();
            byte[] one = new byte[1];
            while (buffer.Length < 8192)
            {
                int read = stream.Read(one, 0, 1);
                if (read <= 0) break;
                buffer.WriteByte(one[0]);
                int length = (int)buffer.Length;
                if (length >= 2)
                {
                    byte[] data = buffer.GetBuffer();
                    if (data[length - 2] == 13 && data[length - 1] == 10) break;
                }
            }
            return Encoding.ASCII.GetString(buffer.ToArray());
        }

        private static string ExtractTarget(string requestLine)
        {
            string[] parts = (requestLine ?? "").Split(' ');
            if (parts.Length >= 2 && parts[0] == "GET") return parts[1];
            return "";
        }

        private static Dictionary<string, string> ParseQuery(string target)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            int question = (target ?? "").IndexOf('?');
            if (question < 0) return values;
            string query = target.Substring(question + 1);
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query.Substring(0, hash);
            foreach (string pair in query.Split('&'))
            {
                if (pair.Length == 0) continue;
                int equals = pair.IndexOf('=');
                string key = equals >= 0 ? pair.Substring(0, equals) : pair;
                string value = equals >= 0 ? pair.Substring(equals + 1) : "";
                try
                {
                    key = Uri.UnescapeDataString(key.Replace("+", " "));
                    value = Uri.UnescapeDataString(value.Replace("+", " "));
                }
                catch (UriFormatException) { }
                if (!values.ContainsKey(key)) values[key] = value;
            }
            return values;
        }

        private static void WriteHtml(NetworkStream stream, int statusCode, string title, string message)
        {
            string html = "<!doctype html><html><head><meta charset=\"utf-8\"><title>" + Html(title) + "</title>"
                + "<style>body{font-family:Segoe UI,Arial,sans-serif;margin:3rem;color:#1c2430}h1{font-size:1.3rem}</style></head>"
                + "<body><h1>" + Html(title) + "</h1><p>" + Html(message) + "</p></body></html>";
            byte[] body = Encoding.UTF8.GetBytes(html);
            string reason = statusCode == 200 ? "OK" : (statusCode == 404 ? "Not Found" : "Bad Request");
            string headers = "HTTP/1.1 " + statusCode + " " + reason + "\r\n"
                + "Content-Type: text/html; charset=utf-8\r\n"
                + "Content-Length: " + body.Length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string Html(string value)
        {
            return (value ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _listener.Stop(); }
            catch (SocketException) { }
        }
    }

    public sealed class GoogleCalendarSummary
    {
        public string Id { get; set; }
        public string Summary { get; set; }
        public bool Primary { get; set; }
        public string AccessRole { get; set; }
    }

    public sealed class GoogleSyncBatch
    {
        public GoogleSyncBatch()
        {
            Events = new List<GoogleEvent>();
            CancelledExternalIds = new List<string>();
            NextSyncToken = "";
        }

        public List<GoogleEvent> Events { get; set; }
        public List<string> CancelledExternalIds { get; set; }
        public string NextSyncToken { get; set; }
        public bool FullResyncRequired { get; set; }
    }

    /// <summary>
    /// Read-only Google Calendar client using OAuth 2.0 installed-app flow + PKCE (S256) and Calendar API v3.
    /// Scope: https://www.googleapis.com/auth/calendar.readonly. No write access is requested.
    /// </summary>
    public static class GoogleCalendarClient
    {
        public const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
        public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        public const string Scope = "https://www.googleapis.com/auth/calendar.readonly";
        private const string EventsEndpoint = "https://www.googleapis.com/calendar/v3/calendars/";
        private const string CalendarListEndpoint = "https://www.googleapis.com/calendar/v3/users/me/calendarList";
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static string GenerateCodeVerifier()
        {
            byte[] bytes = new byte[32];
            using (var rng = new System.Security.Cryptography.RNGCryptoServiceProvider())
                rng.GetBytes(bytes);
            return Base64UrlEncode(bytes);
        }

        public static string ComputeCodeChallengeS256(string verifier)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Base64UrlEncode(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier ?? "")));
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static string BuildAuthUrl(string clientId, string redirectUri, string state)
        {
            return BuildAuthUrl(clientId, redirectUri, state, null);
        }

        public static string BuildAuthUrl(string clientId, string redirectUri, string state, string codeChallengeS256)
        {
            if (String.IsNullOrWhiteSpace(clientId)) throw new GoogleCalendarException("Enter your Google OAuth client ID first.");
            string url = AuthEndpoint
                + "?client_id=" + Uri.EscapeDataString(clientId.Trim())
                + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
                + "&response_type=code"
                + "&scope=" + Uri.EscapeDataString(Scope)
                + "&access_type=offline"
                + "&prompt=consent"
                + "&include_granted_scopes=true"
                + "&state=" + Uri.EscapeDataString(state ?? "");
            if (!String.IsNullOrEmpty(codeChallengeS256))
                url += "&code_challenge=" + Uri.EscapeDataString(codeChallengeS256) + "&code_challenge_method=S256";
            return url;
        }

        public static List<GoogleCalendarSummary> FetchCalendars(string accessToken)
        {
            if (String.IsNullOrWhiteSpace(accessToken)) throw new GoogleCalendarException("No Google access token is available.");
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(CalendarListEndpoint + "?minAccessRole=reader");
            request.Method = "GET";
            request.Accept = "application/json";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.KeepAlive = false;
            request.Headers["Authorization"] = "Bearer " + accessToken;
            string json = ReadResponse(request, "Google calendar list request");
            Dictionary<string, object> root = null;
            try { root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; }
            catch (Exception) { }
            List<GoogleCalendarSummary> list = new List<GoogleCalendarSummary>();
            object itemsObject;
            if (root != null && root.TryGetValue("items", out itemsObject) && itemsObject is object[])
            {
                foreach (object item in (object[])itemsObject)
                {
                    Dictionary<string, object> dict = item as Dictionary<string, object>;
                    if (dict == null) continue;
                    string id = GetString(dict, "id");
                    if (String.IsNullOrEmpty(id)) continue;
                    object primaryObj;
                    bool primary = dict.TryGetValue("primary", out primaryObj) && primaryObj is bool && (bool)primaryObj;
                    list.Add(new GoogleCalendarSummary
                    {
                        Id = id,
                        Summary = GetString(dict, "summary") ?? id,
                        Primary = primary,
                        AccessRole = GetString(dict, "accessRole") ?? "reader"
                    });
                }
            }
            return list;
        }

        public static bool NeedsRefresh(LocalSecrets secrets, long now)
        {
            if (secrets == null) return true;
            if (String.IsNullOrEmpty(secrets.GoogleAccessToken)) return true;
            if (secrets.GoogleTokenExpiresAt <= 0) return false;
            return secrets.GoogleTokenExpiresAt - now <= 60000;
        }

        public static GoogleTokenResult ExchangeCode(string clientId, string clientSecret, string code, string redirectUri, long now)
        {
            return ExchangeCode(clientId, clientSecret, code, redirectUri, now, null);
        }

        public static GoogleTokenResult ExchangeCode(string clientId, string clientSecret, string code, string redirectUri, long now, string codeVerifier)
        {
            Dictionary<string, string> form = new Dictionary<string, string>();
            form["code"] = code ?? "";
            form["client_id"] = (clientId ?? "").Trim();
            if (!String.IsNullOrEmpty(clientSecret)) form["client_secret"] = clientSecret;
            form["redirect_uri"] = redirectUri ?? "";
            form["grant_type"] = "authorization_code";
            if (!String.IsNullOrEmpty(codeVerifier)) form["code_verifier"] = codeVerifier;
            return ParseTokenResponse(PostForm(TokenEndpoint, form), now, "");
        }

        public static GoogleTokenResult RefreshAccessToken(string clientId, string clientSecret, string refreshToken, long now)
        {
            if (String.IsNullOrWhiteSpace(refreshToken))
                throw new GoogleCalendarException("Google is not connected. Use Connect Google first.");
            Dictionary<string, string> form = new Dictionary<string, string>();
            form["client_id"] = (clientId ?? "").Trim();
            form["client_secret"] = clientSecret ?? "";
            form["refresh_token"] = refreshToken;
            form["grant_type"] = "refresh_token";
            return ParseTokenResponse(PostForm(TokenEndpoint, form), now, refreshToken);
        }

        private static GoogleTokenResult ParseTokenResponse(string json, long now, string fallbackRefreshToken)
        {
            Dictionary<string, object> root = null;
            try { root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json ?? "") as Dictionary<string, object>; }
            catch (Exception) { }
            if (root == null) throw new GoogleCalendarException("Google returned an unexpected token response.");
            object error;
            if (root.TryGetValue("error", out error) && error != null)
            {
                string description = error.ToString();
                object descriptionObject;
                if (root.TryGetValue("error_description", out descriptionObject) && descriptionObject != null)
                    description = error + ": " + descriptionObject;
                throw new GoogleCalendarException("Google sign-in failed (" + description + ").");
            }
            string access = GetString(root, "access_token");
            if (String.IsNullOrEmpty(access)) throw new GoogleCalendarException("Google did not return an access token.");
            string refresh = GetString(root, "refresh_token");
            if (String.IsNullOrEmpty(refresh)) refresh = fallbackRefreshToken ?? "";
            long expiresIn = 3600;
            object expiresObject;
            if (root.TryGetValue("expires_in", out expiresObject) && expiresObject != null)
            {
                long parsed;
                if (long.TryParse(Convert.ToString(expiresObject, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                    expiresIn = parsed;
            }
            GoogleTokenResult result = new GoogleTokenResult();
            result.AccessToken = access;
            result.RefreshToken = refresh;
            result.ExpiresAt = now + expiresIn * 1000L;
            return result;
        }

        private static string PostForm(string url, Dictionary<string, string> form)
        {
            List<string> pairs = new List<string>();
            foreach (KeyValuePair<string, string> pair in form)
                pairs.Add(Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value ?? ""));
            byte[] body = Encoding.UTF8.GetBytes(String.Join("&", pairs.ToArray()));
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/x-www-form-urlencoded";
            request.Accept = "application/json";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.KeepAlive = false;
            request.ContentLength = body.Length;
            using (Stream stream = request.GetRequestStream())
                stream.Write(body, 0, body.Length);
            return ReadResponse(request, "Google token request");
        }

        /// <summary>Downloads events in the given window. Recurring events are expanded by Google (singleEvents=true).</summary>
        public static List<GoogleEvent> FetchEvents(string accessToken, string calendarId, long timeMin, long timeMax)
        {
            if (String.IsNullOrWhiteSpace(accessToken)) throw new GoogleCalendarException("No Google access token is available.");
            string calendar = String.IsNullOrWhiteSpace(calendarId) ? "primary" : calendarId.Trim();
            List<GoogleEvent> events = new List<GoogleEvent>();
            string pageToken = "";
            int pages = 0;
            do
            {
                StringBuilder url = new StringBuilder();
                url.Append(EventsEndpoint).Append(Uri.EscapeDataString(calendar)).Append("/events?");
                url.Append("singleEvents=true&orderBy=startTime&maxResults=250");
                url.Append("&timeMin=").Append(Uri.EscapeDataString(FormatUtc(timeMin)));
                url.Append("&timeMax=").Append(Uri.EscapeDataString(FormatUtc(timeMax)));
                if (!String.IsNullOrEmpty(pageToken)) url.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url.ToString());
                request.Method = "GET";
                request.Accept = "application/json";
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                request.KeepAlive = false;
                request.Headers["Authorization"] = "Bearer " + accessToken;
                string json = ReadResponse(request, "Google Calendar request");
                Dictionary<string, object> root = null;
                try { root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; }
                catch (Exception) { }
                if (root == null) throw new GoogleCalendarException("Google Calendar returned an unexpected response.");
                object itemsObject;
                if (root.TryGetValue("items", out itemsObject) && itemsObject != null)
                {
                    object[] items = itemsObject as object[];
                    if (items != null)
                    {
                        foreach (object item in items)
                        {
                            GoogleEvent parsed = ParseEvent(item as Dictionary<string, object>);
                            if (parsed != null) events.Add(parsed);
                        }
                    }
                }
                pageToken = GetString(root, "nextPageToken");
                pages++;
            } while (!String.IsNullOrEmpty(pageToken) && pages < 40);
            if (!String.IsNullOrEmpty(pageToken))
                throw new GoogleCalendarException("Google Calendar returned an incomplete event list. Reduce the sync window and retry.");
            return events;
        }

        private static GoogleEvent ParseEvent(Dictionary<string, object> item)
        {
            if (item == null) return null;
            string status = GetString(item, "status");
            if (String.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase)) return null;
            string id = GetString(item, "id");
            if (String.IsNullOrEmpty(id)) return null;
            Dictionary<string, object> start = GetObject(item, "start");
            Dictionary<string, object> end = GetObject(item, "end");
            if (start == null) return null;

            GoogleEvent result = new GoogleEvent();
            result.ExternalId = id;
            result.Status = status ?? "confirmed";
            result.Title = GetString(item, "summary");
            if (String.IsNullOrWhiteSpace(result.Title)) result.Title = "(untitled event)";
            string description = GetString(item, "description");
            if (description != null && description.Length > 1000) description = description.Substring(0, 1000);
            result.Notes = description ?? "";

            string startDateTime = GetString(start, "dateTime");
            string startDate = GetString(start, "date");
            if (!String.IsNullOrEmpty(startDateTime))
            {
                result.StartAt = ParseRfc3339(startDateTime);
                string endDateTime = end != null ? GetString(end, "dateTime") : null;
                result.EndAt = !String.IsNullOrEmpty(endDateTime) ? ParseRfc3339(endDateTime) : result.StartAt + 30 * 60000L;
                result.AllDay = false;
            }
            else if (!String.IsNullOrEmpty(startDate))
            {
                DateTime startLocal = ParseDateOnly(startDate);
                result.StartAt = TimeUtil.DateTimeToMillis(startLocal);
                string endDate = end != null ? GetString(end, "date") : null;
                DateTime endLocal = !String.IsNullOrEmpty(endDate) ? ParseDateOnly(endDate) : startLocal.AddDays(1);
                if (endLocal <= startLocal) endLocal = startLocal.AddDays(1);
                result.EndAt = TimeUtil.DateTimeToMillis(endLocal);
                result.AllDay = true;
            }
            else
            {
                return null;
            }
            if (result.EndAt <= result.StartAt) result.EndAt = result.StartAt + 30 * 60000L;
            // All-day reminders and transparent ("free") entries do not consume busy capacity.
            string transparency = GetString(item, "transparency");
            result.Busy = !result.AllDay && !String.Equals(transparency, "transparent", StringComparison.OrdinalIgnoreCase);
            return result;
        }

        private static string ReadResponse(HttpWebRequest request, string label)
        {
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException exception)
            {
                string detail = exception.Message;
                HttpStatusCode? status = null;
                try
                {
                    HttpWebResponse errorResponse = exception.Response as HttpWebResponse;
                    if (errorResponse != null)
                    {
                        status = errorResponse.StatusCode;
                        using (StreamReader reader = new StreamReader(errorResponse.GetResponseStream(), Encoding.UTF8))
                        {
                            string body = reader.ReadToEnd();
                            string apiMessage = ExtractGoogleError(body);
                            if (!String.IsNullOrWhiteSpace(apiMessage)) detail = apiMessage;
                        }
                    }
                }
                catch (Exception) { }
                if (status == HttpStatusCode.Unauthorized)
                    throw new GoogleCalendarException(label + " was not authorised (HTTP 401). Reconnect Google in Settings if the token was revoked or expired. " + detail, exception);
                throw new GoogleCalendarException(label + " failed: " + detail, exception);
            }
        }

        private static string ExtractGoogleError(string body)
        {
            try
            {
                Dictionary<string, object> root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(body ?? "") as Dictionary<string, object>;
                if (root == null) return "";
                object errorObject;
                if (!root.TryGetValue("error", out errorObject) || errorObject == null) return "";
                Dictionary<string, object> error = errorObject as Dictionary<string, object>;
                if (error != null) return GetString(error, "message") ?? "";
                return Convert.ToString(errorObject, CultureInfo.InvariantCulture) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string FormatUtc(long millis)
        {
            return Epoch.AddMilliseconds(millis).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        public static long ParseRfc3339(string value)
        {
            DateTimeOffset offset;
            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out offset))
                throw new GoogleCalendarException("Unrecognised event time from Google: " + value);
            return (long)(offset.UtcDateTime - Epoch).TotalMilliseconds;
        }

        private static DateTime ParseDateOnly(string value)
        {
            try
            {
                DateTime parsed = DateTime.ParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);
                return parsed.Date;
            }
            catch (FormatException)
            {
                throw new GoogleCalendarException("Unrecognised all-day date from Google: " + value);
            }
        }

        private static string GetString(Dictionary<string, object> source, string key)
        {
            if (source == null) return null;
            object value;
            if (!source.TryGetValue(key, out value) || value == null) return null;
            return value as string;
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> source, string key)
        {
            if (source == null) return null;
            object value;
            if (!source.TryGetValue(key, out value) || value == null) return null;
            return value as Dictionary<string, object>;
        }
    }

    /// <summary>
    /// Merges downloaded Google events into the shared state. Events are matched by calendar + external id, so
    /// repeated syncs are idempotent; Google events that disappeared from the fetched window are tombstoned.
    /// Manual events and events from other sources are never touched.
    /// </summary>
    public static class GoogleCalendarSync
    {
        public const string SourceName = "google";

        public static int Apply(AegisState state, List<GoogleEvent> fetched, string calendarId, long now, long windowStart, long windowEnd)
        {
            if (state == null) return 0;
            string calendar = String.IsNullOrWhiteSpace(calendarId) ? "primary" : calendarId.Trim();
            List<GoogleEvent> list = fetched ?? new List<GoogleEvent>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            int changed = 0;

            foreach (GoogleEvent remote in list)
            {
                if (remote == null || String.IsNullOrEmpty(remote.ExternalId)) continue;
                seen.Add(remote.ExternalId);
                CalendarEvent existing = state.Events.FirstOrDefault(e => e.Source == SourceName && e.CalendarId == calendar && e.ExternalId == remote.ExternalId);
                if (existing == null)
                {
                    CalendarEvent created = new CalendarEvent();
                    created.Source = SourceName;
                    created.CalendarId = calendar;
                    created.ExternalId = remote.ExternalId;
                    created.Title = remote.Title ?? "";
                    created.Notes = remote.Notes ?? "";
                    created.StartAt = remote.StartAt;
                    created.EndAt = remote.EndAt;
                    created.AllDay = remote.AllDay;
                    created.Busy = remote.Busy;
                    created.CreatedAt = now;
                    created.UpdatedAt = now;
                    state.Events.Add(created);
                    changed++;
                    continue;
                }
                bool modified = existing.Deleted
                    || existing.Title != (remote.Title ?? "")
                    || existing.Notes != (remote.Notes ?? "")
                    || existing.StartAt != remote.StartAt
                    || existing.EndAt != remote.EndAt
                    || existing.AllDay != remote.AllDay
                    || existing.Busy != remote.Busy;
                if (!modified) continue;
                existing.Deleted = false;
                existing.Title = remote.Title ?? "";
                existing.Notes = remote.Notes ?? "";
                existing.StartAt = remote.StartAt;
                existing.EndAt = remote.EndAt;
                existing.AllDay = remote.AllDay;
                existing.Busy = remote.Busy;
                existing.UpdatedAt = now;
                changed++;
            }

            // Tombstone Google events in this calendar/window that Google no longer reports (deleted or moved out).
            foreach (CalendarEvent existing in state.Events)
            {
                if (existing.Deleted || existing.Source != SourceName || existing.CalendarId != calendar) continue;
                if (seen.Contains(existing.ExternalId)) continue;
                if (existing.StartAt < windowStart || existing.StartAt > windowEnd) continue;
                existing.Deleted = true;
                existing.UpdatedAt = now;
                changed++;
            }
            return changed;
        }
    }
}
