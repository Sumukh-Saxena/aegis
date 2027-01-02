using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Aegis.Windows
{
    public sealed class SyncAuthException : Exception
    {
        public SyncAuthException(string message) : base(message) { }
    }

    public sealed class SyncEnvelope
    {
        public int v { get; set; }
        public string alg { get; set; }
        public string salt { get; set; }
        public string iv { get; set; }
        public string data { get; set; }
        public string mac { get; set; }
    }

    /// <summary>
    /// End-to-end encryption for sync and backups. The same format is implemented on Android:
    /// PBKDF2-HMAC-SHA1 (120000 iterations, 64 bytes -> AES key + MAC key),
    /// AES-256-CBC/PKCS7 + HMAC-SHA256 over "AEGIS1" || salt || iv || ciphertext (encrypt-then-MAC).
    /// </summary>
    public static class SyncCodec
    {
        public const int Iterations = 120000;
        private const string AlgorithmLabel = "PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256";
        private static readonly byte[] AssociatedPrefix = Encoding.ASCII.GetBytes("AEGIS1");

        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();

        public static string Encrypt(string plaintext, string passphrase)
        {
            byte[] salt = RandomBytes(16);
            byte[] iv = RandomBytes(16);
            return EncryptWith(plaintext, passphrase, salt, iv);
        }

        public static string EncryptWith(string plaintext, string passphrase, byte[] salt, byte[] iv)
        {
            if (String.IsNullOrEmpty(passphrase))
                throw new ArgumentException("A sync passphrase is required.");
            if (salt == null || salt.Length != 16) throw new ArgumentException("Salt must be 16 bytes.");
            if (iv == null || iv.Length != 16) throw new ArgumentException("IV must be 16 bytes.");

            byte[] keyMaterial = DeriveKeys(passphrase, salt);
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            Array.Copy(keyMaterial, 0, encKey, 0, 32);
            Array.Copy(keyMaterial, 32, macKey, 0, 32);

            byte[] ciphertext;
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (MemoryStream output = new MemoryStream())
                using (CryptoStream crypto = new CryptoStream(output, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext ?? "");
                    crypto.Write(plainBytes, 0, plainBytes.Length);
                    crypto.FlushFinalBlock();
                    ciphertext = output.ToArray();
                }
            }

            byte[] mac;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
            {
                byte[] macInput = BuildMacInput(salt, iv, ciphertext);
                mac = hmac.ComputeHash(macInput);
            }

            SyncEnvelope envelope = new SyncEnvelope
            {
                v = 1,
                alg = AlgorithmLabel,
                salt = Convert.ToBase64String(salt),
                iv = Convert.ToBase64String(iv),
                data = Convert.ToBase64String(ciphertext),
                mac = Convert.ToBase64String(mac)
            };
            return Serializer.Serialize(envelope);
        }

        public static string Decrypt(string envelopeJson, string passphrase)
        {
            if (String.IsNullOrEmpty(passphrase))
                throw new SyncAuthException("A sync passphrase is required.");
            SyncEnvelope envelope;
            try
            {
                envelope = Serializer.Deserialize<SyncEnvelope>(envelopeJson ?? "");
            }
            catch (Exception)
            {
                throw new SyncAuthException("The encrypted bundle is malformed.");
            }
            if (envelope == null || envelope.v != 1 || envelope.salt == null || envelope.iv == null || envelope.data == null || envelope.mac == null)
                throw new SyncAuthException("The encrypted bundle is missing required fields.");

            byte[] salt, iv, ciphertext, suppliedMac;
            try
            {
                salt = Convert.FromBase64String(envelope.salt);
                iv = Convert.FromBase64String(envelope.iv);
                ciphertext = Convert.FromBase64String(envelope.data);
                suppliedMac = Convert.FromBase64String(envelope.mac);
            }
            catch (FormatException)
            {
                throw new SyncAuthException("The encrypted bundle is malformed.");
            }
            if (salt.Length != 16 || iv.Length != 16 || suppliedMac.Length != 32 || ciphertext.Length == 0 || ciphertext.Length % 16 != 0)
                throw new SyncAuthException("The encrypted bundle has invalid parameters.");

            byte[] keyMaterial = DeriveKeys(passphrase, salt);
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            Array.Copy(keyMaterial, 0, encKey, 0, 32);
            Array.Copy(keyMaterial, 32, macKey, 0, 32);

            byte[] expectedMac;
            using (HMACSHA256 hmac = new HMACSHA256(macKey))
                expectedMac = hmac.ComputeHash(BuildMacInput(salt, iv, ciphertext));
            if (!FixedTimeEquals(expectedMac, suppliedMac))
                throw new SyncAuthException("Wrong passphrase or the encrypted bundle was modified.");

            try
            {
                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;
                    using (MemoryStream input = new MemoryStream(ciphertext))
                    using (CryptoStream crypto = new CryptoStream(input, aes.CreateDecryptor(), CryptoStreamMode.Read))
                    using (StreamReader reader = new StreamReader(crypto, Encoding.UTF8))
                        return reader.ReadToEnd();
                }
            }
            catch (CryptographicException)
            {
                throw new SyncAuthException("The encrypted bundle could not be decrypted.");
            }
        }

        private static byte[] DeriveKeys(string passphrase, byte[] salt)
        {
            using (Rfc2898DeriveBytes pbkdf2 = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(passphrase), salt, Iterations))
                return pbkdf2.GetBytes(64);
        }

        private static byte[] BuildMacInput(byte[] salt, byte[] iv, byte[] ciphertext)
        {
            byte[] input = new byte[AssociatedPrefix.Length + salt.Length + iv.Length + ciphertext.Length];
            int offset = 0;
            Array.Copy(AssociatedPrefix, 0, input, offset, AssociatedPrefix.Length); offset += AssociatedPrefix.Length;
            Array.Copy(salt, 0, input, offset, salt.Length); offset += salt.Length;
            Array.Copy(iv, 0, input, offset, iv.Length); offset += iv.Length;
            Array.Copy(ciphertext, 0, input, offset, ciphertext.Length);
            return input;
        }

        private static byte[] RandomBytes(int count)
        {
            byte[] bytes = new byte[count];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
                rng.GetBytes(bytes);
            return bytes;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int difference = 0;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }
    }

    /// <summary>Last-write-wins merge by entity Id and UpdatedAt, with tombstones (Deleted = true).</summary>
    public static class StateMerger
    {
        public static int Merge(AegisState local, AegisState incoming)
        {
            if (local == null || incoming == null) return 0;
            incoming.Normalize();
            int changed = 0;
            changed += MergeList(local.Tasks, incoming.Tasks, local.SyncConflicts, "task");
            changed += MergeList(local.Projects, incoming.Projects, local.SyncConflicts, "project");
            changed += MergeList(local.Goals, incoming.Goals, local.SyncConflicts, "goal");
            changed += MergeList(local.Events, incoming.Events, local.SyncConflicts, "event", CalendarEventKey);
            changed += MergeList(local.Memories, incoming.Memories, local.SyncConflicts, "memory");
            changed += MergeList(local.Activities, incoming.Activities, null, "activity");
            changed += MergeList(local.WorkLogs, incoming.WorkLogs, null, "worklog");
            changed += MergeList(local.Decisions, incoming.Decisions, null, "decision");
            changed += MergeList(local.RecurringSeries, incoming.RecurringSeries, local.SyncConflicts, "series");
            changed += MergeList(local.Contexts, incoming.Contexts, null, "context");
            changed += MergeList(local.RecommendationOutcomes, incoming.RecommendationOutcomes, null, "outcome");
            changed += MergeList(local.SyncConflicts, incoming.SyncConflicts, null, "conflict");
            if (incoming.Settings != null && incoming.Settings.UpdatedAt > local.Settings.UpdatedAt)
            {
                local.Settings = incoming.Settings;
                changed++;
            }
            local.Normalize();
            return changed;
        }

        private static string CalendarEventKey(CalendarEvent item)
        {
            if (item.Source != "google" || String.IsNullOrEmpty(item.ExternalId)) return "id:" + item.Id;
            string calendar = item.CalendarId ?? "";
            return "google:" + calendar.Length + ":" + calendar + item.ExternalId;
        }

        private static int MergeList<T>(List<T> local, List<T> incoming, List<SyncConflict> conflicts, string entityType,
            Func<T, string> identity = null) where T : EntityBase
        {
            int changed = 0;
            Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < local.Count; i++)
                if (!String.IsNullOrEmpty(local[i].Id)) index[identity == null ? local[i].Id : identity(local[i])] = i;

            foreach (T item in incoming)
            {
                if (item == null || String.IsNullOrEmpty(item.Id)) continue;
                int existingIndex;
                string key = identity == null ? item.Id : identity(item);
                if (!index.TryGetValue(key, out existingIndex))
                {
                    index[key] = local.Count;
                    local.Add(item);
                    changed++;
                }
                else if (item.UpdatedAt > local[existingIndex].UpdatedAt)
                {
                    // Record a visible conflict when one side deleted and the other edited within 10 minutes.
                    T existing = local[existingIndex];
                    if (conflicts != null && existing.Deleted != item.Deleted && Math.Abs(item.UpdatedAt - existing.UpdatedAt) <= 600000L)
                    {
                        conflicts.Add(new SyncConflict
                        {
                            EntityType = entityType,
                            EntityId = existing.Id,
                            Title = "Concurrent delete/edit on " + entityType,
                            Summary = "Newer change (" + (item.Deleted ? "deleted" : "updated") + ") won by timestamp over simultaneous " + (existing.Deleted ? "delete" : "edit") + ".",
                            CreatedAt = TimeUtil.Now(),
                            UpdatedAt = TimeUtil.Now()
                        });
                    }
                    if (existing.Id == item.Id) local[existingIndex] = item;
                    else
                    {
                        // The same remote calendar event may have been imported on both devices.
                        T updated = LocalStore.Deserialize<T>(LocalStore.Serialize(item));
                        updated.Id = existing.Id;
                        local[existingIndex] = updated;
                    }
                    changed++;
                }
            }
            return changed;
        }
    }

    public static class SyncProtocol
    {
        /// <summary>
        /// Processes an encrypted sync request against the server's local state, saves the merged state and
        /// returns an encrypted copy of the merged state. Throws SyncAuthException for a wrong passphrase.
        /// </summary>
        public static string ProcessEnvelope(LocalStore store, string envelopeJson, string passphrase)
        {
            return ProcessEnvelope(store, envelopeJson, passphrase, null);
        }

        /// <summary>
        /// Same as the three-argument overload, but takes a shared monitor object around the merge/save/serialize
        /// section so a background sync server never mutates state while the UI thread is reading or changing it.
        /// Decryption and encryption (the expensive PBKDF2 work) happen outside the lock.
        /// </summary>
        public static string ProcessEnvelope(LocalStore store, string envelopeJson, string passphrase, object stateGate)
        {
            string plain = SyncCodec.Decrypt(envelopeJson, passphrase);
            AegisState incoming;
            try
            {
                incoming = LocalStore.Deserialize<AegisState>(plain);
            }
            catch (Exception)
            {
                throw new SyncAuthException("The decrypted sync payload is not valid Aegis state.");
            }
            if (incoming == null)
                throw new SyncAuthException("The decrypted sync payload is empty.");
            incoming.Normalize();
            string mergedJson;
            if (stateGate != null) Monitor.Enter(stateGate);
            try
            {
                StateMerger.Merge(store.State, incoming);
                store.SaveState();
                mergedJson = LocalStore.Serialize(store.State);
            }
            finally
            {
                if (stateGate != null) Monitor.Exit(stateGate);
            }
            return SyncCodec.Encrypt(mergedJson, passphrase);
        }
    }

    /// <summary>
    /// Minimal LAN HTTP server (raw TcpListener so it works without administrator URL reservations).
    /// Only /status (unauthenticated metadata) and /sync (passphrase-authenticated, end-to-end encrypted) exist.
    /// </summary>
    public sealed class SyncServer : IDisposable
    {
        private const int MaxBodyBytes = 16 * 1024 * 1024;
        private int _activeRequests;
        private const int MaxConcurrentRequests = 4;
        private readonly Func<string, string> _processEnvelope;
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        public int Port { get; private set; }
        public bool Running { get { return _running; } }
        public string DeviceName { get; private set; }
        public string LastError { get; private set; }
        public event Action<string> Activity;

        public SyncServer(string deviceName, Func<string, string> processEnvelope)
        {
            DeviceName = deviceName ?? "Windows PC";
            _processEnvelope = processEnvelope;
        }

        public bool Start(int port)
        {
            if (_running) return true;
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException("port");
            try
            {
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                Port = port;
                _running = true;
                LastError = "";
                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "AegisSyncServer";
                _acceptThread.Start();
                Raise("Sync server listening on port " + port + ".");
                return true;
            }
            catch (Exception exception)
            {
                LastError = exception.Message;
                _listener = null;
                _running = false;
                Raise("Sync server could not start on port " + port + ": " + exception.Message);
                return false;
            }
        }

        public void Stop()
        {
            _running = false;
            try
            {
                if (_listener != null) _listener.Stop();
            }
            catch (SocketException) { }
            _listener = null;
            Raise("Sync server stopped.");
        }

        public void Dispose()
        {
            Stop();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception exception)
                {
                    LastError = exception.Message;
                    continue;
                }
                if (Interlocked.Increment(ref _activeRequests) > MaxConcurrentRequests)
                {
                    Interlocked.Decrement(ref _activeRequests);
                    try { client.Close(); } catch { }
                    continue;
                }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { HandleClient(client); }
                    finally { Interlocked.Decrement(ref _activeRequests); }
                });
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 15000;
                    client.SendTimeout = 15000;
                    NetworkStream stream = client.GetStream();
                    string headerText;
                    if (!TryReadHeaders(stream, out headerText))
                        return;
                    string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;
                    string[] requestLine = lines[0].Split(' ');
                    if (requestLine.Length < 2)
                    {
                        WriteResponse(stream, 400, "{\"error\":\"Bad request\"}");
                        return;
                    }
                    string method = requestLine[0];
                    string path = requestLine[1].Split('?')[0];
                    int contentLength = 0;
                    bool expectContinue = false;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon <= 0) continue;
                        string name = lines[i].Substring(0, colon).Trim();
                        string value = lines[i].Substring(colon + 1).Trim();
                        if (String.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                            Int32.TryParse(value, out contentLength);
                        if (String.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase) && value.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                            expectContinue = true;
                    }

                    if (method == "GET" && path == "/status")
                    {
                        WriteResponse(stream, 200, "{\"name\":\"Aegis\",\"protocol\":1,\"device\":" + LocalStore.Serialize(DeviceName) + "}");
                        return;
                    }
                    if (method == "POST" && path == "/sync")
                    {
                        if (contentLength <= 0 || contentLength > MaxBodyBytes)
                        {
                            WriteResponse(stream, 413, "{\"error\":\"Payload missing or too large\"}");
                            return;
                        }
                        if (expectContinue)
                        {
                            byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                            stream.Write(cont, 0, cont.Length);
                        }
                        byte[] bodyBytes = ReadExact(stream, contentLength);
                        if (bodyBytes == null)
                        {
                            WriteResponse(stream, 400, "{\"error\":\"Incomplete request body\"}");
                            return;
                        }
                        string body = Encoding.UTF8.GetString(bodyBytes);
                        try
                        {
                            string response = _processEnvelope(body);
                            WriteResponse(stream, 200, response);
                            Raise("Sync completed with " + client.Client.RemoteEndPoint + ".");
                        }
                        catch (SyncAuthException exception)
                        {
                            WriteResponse(stream, 401, "{\"error\":" + LocalStore.Serialize(exception.Message) + "}");
                            Raise("Rejected sync request: authentication failed.");
                        }
                        catch (Exception exception)
                        {
                            LastError = exception.Message;
                            WriteResponse(stream, 500, "{\"error\":\"Sync failed on the host\"}");
                            Raise("Sync request failed: " + exception.Message);
                        }
                        return;
                    }
                    WriteResponse(stream, 404, "{\"error\":\"Not found\"}");
                }
            }
            catch (Exception exception)
            {
                LastError = exception.Message;
            }
        }

        private static bool TryReadHeaders(NetworkStream stream, out string headerText)
        {
            headerText = "";
            MemoryStream buffer = new MemoryStream();
            byte[] one = new byte[1];
            while (buffer.Length < 16384)
            {
                int read = stream.Read(one, 0, 1);
                if (read <= 0) return false;
                buffer.WriteByte(one[0]);
                if (buffer.Length >= 4)
                {
                    byte[] data = buffer.GetBuffer();
                    int length = (int)buffer.Length;
                    if (data[length - 4] == 13 && data[length - 3] == 10 && data[length - 2] == 13 && data[length - 1] == 10)
                    {
                        headerText = Encoding.ASCII.GetString(data, 0, length - 4);
                        return true;
                    }
                }
            }
            return false;
        }

        private static byte[] ReadExact(NetworkStream stream, int length)
        {
            byte[] data = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(data, offset, length - offset);
                if (read <= 0) return null;
                offset += read;
            }
            return data;
        }

        private static void WriteResponse(NetworkStream stream, int statusCode, string json)
        {
            string reason = statusCode == 200 ? "OK" : (statusCode == 400 ? "Bad Request" : (statusCode == 401 ? "Unauthorized" : (statusCode == 404 ? "Not Found" : (statusCode == 413 ? "Payload Too Large" : "Internal Server Error"))));
            byte[] body = Encoding.UTF8.GetBytes(json ?? "");
            string headers = "HTTP/1.1 " + statusCode + " " + reason + "\r\n"
                + "Content-Type: application/json; charset=utf-8\r\n"
                + "Content-Length: " + body.Length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private void Raise(string message)
        {
            Action<string> handler = Activity;
            if (handler != null)
            {
                try { handler(message); }
                catch { }
            }
        }
    }

    public static class SyncClient
    {
        /// <summary>Pushes local state to a peer and returns the peer's merged state (also merged locally).</summary>
        public static AegisState SyncWithPeer(string peerUrl, AegisState local, string passphrase, int timeoutMs)
        {
            if (String.IsNullOrWhiteSpace(peerUrl))
                throw new InvalidOperationException("Enter the peer's sync URL, for example http://192.168.1.10:8765");
            string url = peerUrl.Trim().TrimEnd('/') + "/sync";
            string envelope = SyncCodec.Encrypt(LocalStore.Serialize(local), passphrase);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.KeepAlive = false;
            request.Proxy = null; // LAN peers are reached directly; never route encrypted sync through a system proxy.
            byte[] body = Encoding.UTF8.GetBytes(envelope);
            request.ContentLength = body.Length;
            using (Stream requestStream = request.GetRequestStream())
                requestStream.Write(body, 0, body.Length);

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
                HttpWebResponse errorResponse = exception.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    if (errorResponse.StatusCode == HttpStatusCode.Unauthorized)
                        throw new SyncAuthException("The peer rejected the passphrase (or the network reply was altered).");
                    throw new InvalidOperationException("Peer returned HTTP " + (int)errorResponse.StatusCode + ".");
                }
                throw new InvalidOperationException("Could not reach the peer: " + exception.Message);
            }

            string mergedPlain = SyncCodec.Decrypt(responseText, passphrase);
            AegisState remoteMerged;
            try
            {
                remoteMerged = LocalStore.Deserialize<AegisState>(mergedPlain);
            }
            catch (Exception)
            {
                throw new InvalidOperationException("The peer returned invalid state.");
            }
            if (remoteMerged == null)
                throw new InvalidOperationException("The peer returned empty state.");
            remoteMerged.Normalize();
            StateMerger.Merge(local, remoteMerged);
            return local;
        }
    }
}
