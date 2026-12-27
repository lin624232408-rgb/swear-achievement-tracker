using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using SwearTracker.Core;

namespace SwearTracker.Helper
{
    public sealed class LocalHttpServer : IDisposable
    {
        private const int MaxRequestBodyBytes = 2 * 1024 * 1024;
        private const int MaxHeaderBytes = 32 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class SseClient
        {
            public TcpClient Client;
            public NetworkStream Stream;
            public readonly object WriteLock = new object();
        }

        private sealed class HttpRequest
        {
            public string Method;
            public string RawTarget;
            public string Path;
            public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
        }

        private readonly int _port;
        private readonly string _webRoot;
        private readonly StateStore _store;
        private readonly string _authToken;
        private readonly TcpListener _listener;
        private readonly object _sseLock = new object();
        private readonly List<SseClient> _sseClients = new List<SseClient>();
        private readonly Timer _keepaliveTimer;
        private readonly Thread _acceptThread;
        private volatile bool _running;

        public Func<Dictionary<string, object>> GetStatusProvider;
        public Action<TrackerSettings> OnSettingsUpdated;
        public Action<bool> OnMonitoringChanged;
        public Action OnTestToastRequested;
        public Action<List<AchievementRecord>> OnAchievementsUnlocked;

        public int Port { get { return _port; } }
        public string AuthToken { get { return _authToken; } }

        public int SseClientCount
        {
            get
            {
                lock (_sseLock) { return _sseClients.Count; }
            }
        }

        public LocalHttpServer(int port, string webRoot, StateStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            _port = port;
            _webRoot = Path.GetFullPath(string.IsNullOrEmpty(webRoot) ? AppDomain.CurrentDomain.BaseDirectory : webRoot);
            _store = store;
            _authToken = GenerateTokenHex(32);
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _keepaliveTimer = new Timer(OnKeepaliveTick, null, Timeout.Infinite, Timeout.Infinite);
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _listener.Start(32);
            _acceptThread.Start();
            _keepaliveTimer.Change(20000, 20000);
        }

        private static string GenerateTokenHex(int numBytes)
        {
            byte[] buf = new byte[numBytes];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            StringBuilder sb = new StringBuilder(numBytes * 2);
            for (int i = 0; i < buf.Length; i++)
            {
                sb.Append(buf[i].ToString("x2"));
            }
            return sb.ToString();
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= (a[i] ^ b[i]);
            }
            return diff == 0;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    if (!_running) break;
                    continue;
                }

                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(delegate { HandleClient(captured); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            bool keepOpenForSse = false;
            try
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 5000;
                stream.WriteTimeout = 5000;

                int parseErrCode;
                HttpRequest req = ReadHttpRequest(stream, out parseErrCode);
                if (req == null)
                {
                    if (parseErrCode == 413)
                    {
                        WriteJsonError(stream, 413, "Payload Too Large", "payload_too_large");
                    }
                    else if (parseErrCode == 400)
                    {
                        WriteJsonError(stream, 400, "Bad Request", "bad_request");
                    }
                    return;
                }

                // Security Gate 1: Validate Host header (blocks DNS rebinding)
                string hostHeader;
                if (!req.Headers.TryGetValue("host", out hostHeader) || !IsAllowedHost(hostHeader))
                {
                    WriteJsonError(stream, 403, "Forbidden", "invalid_host");
                    return;
                }

                // Security Gate 2: Validate Origin header if present (blocks cross-origin CSRF/XSSI)
                string originHeader;
                if (req.Headers.TryGetValue("origin", out originHeader) && !string.IsNullOrEmpty(originHeader))
                {
                    if (!IsAllowedOrigin(originHeader))
                    {
                        WriteJsonError(stream, 403, "Forbidden", "invalid_origin");
                        return;
                    }
                }

                // SSE endpoint
                if (string.Equals(req.Path, "/events", StringComparison.Ordinal))
                {
                    if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteJsonError(stream, 405, "Method Not Allowed", "method_not_allowed");
                        return;
                    }
                    if (!IsAuthorized(req, true))
                    {
                        WriteJsonError(stream, 401, "Unauthorized", "unauthorized");
                        return;
                    }
                    keepOpenForSse = HandleSse(client, stream);
                    return;
                }

                // API endpoints
                if (req.Path.StartsWith("/api/", StringComparison.Ordinal))
                {
                    if (!IsAuthorized(req, false))
                    {
                        WriteJsonError(stream, 401, "Unauthorized", "unauthorized");
                        return;
                    }
                    HandleApi(stream, req);
                    return;
                }

                // Static files (GET / HEAD only)
                if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(req.Method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJsonError(stream, 405, "Method Not Allowed", "method_not_allowed");
                    return;
                }

                HandleStatic(stream, req);
            }
            catch
            {
            }
            finally
            {
                if (!keepOpenForSse)
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private bool IsAllowedHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim();
            string h1 = "127.0.0.1:" + _port.ToString();
            string h2 = "localhost:" + _port.ToString();
            return string.Equals(h, h1, StringComparison.OrdinalIgnoreCase)
                || string.Equals(h, h2, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsAllowedOrigin(string origin)
        {
            string o = origin.Trim();
            string o1 = "http://127.0.0.1:" + _port.ToString();
            string o2 = "http://localhost:" + _port.ToString();
            return string.Equals(o, o1, StringComparison.OrdinalIgnoreCase)
                || string.Equals(o, o2, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsAuthorized(HttpRequest req, bool allowQueryToken)
        {
            string tok;
            if (req.Headers.TryGetValue("x-auth-token", out tok) && FixedTimeEquals(tok.Trim(), _authToken))
            {
                return true;
            }
            string auth;
            if (req.Headers.TryGetValue("authorization", out auth) &&
                auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                string bearer = auth.Substring("Bearer ".Length).Trim();
                if (FixedTimeEquals(bearer, _authToken)) return true;
            }
            if (allowQueryToken && req.Query.TryGetValue("token", out tok) && FixedTimeEquals(tok.Trim(), _authToken))
            {
                return true;
            }
            return false;
        }

        private HttpRequest ReadHttpRequest(NetworkStream stream, out int errorCode)
        {
            errorCode = 0;
            byte[] headerBuf = new byte[MaxHeaderBytes];
            int totalRead = 0;
            int headerEndIdx = -1;

            while (totalRead < MaxHeaderBytes)
            {
                int n = stream.Read(headerBuf, totalRead, MaxHeaderBytes - totalRead);
                if (n <= 0)
                {
                    return null;
                }
                totalRead += n;
                headerEndIdx = FindHeaderEnd(headerBuf, totalRead);
                if (headerEndIdx >= 0) break;
            }

            if (headerEndIdx < 0)
            {
                errorCode = 400;
                return null;
            }

            string headerText = Encoding.ASCII.GetString(headerBuf, 0, headerEndIdx);
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0)
            {
                errorCode = 400;
                return null;
            }

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2)
            {
                errorCode = 400;
                return null;
            }

            HttpRequest req = new HttpRequest();
            req.Method = reqLine[0].Trim().ToUpperInvariant();
            req.RawTarget = reqLine[1].Trim();

            int qIdx = req.RawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                req.Path = req.RawTarget.Substring(0, qIdx);
                ParseQueryString(req.RawTarget.Substring(qIdx + 1), req.Query);
            }
            else
            {
                req.Path = req.RawTarget;
            }

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string k = line.Substring(0, colon).Trim().ToLowerInvariant();
                string v = line.Substring(colon + 1).Trim();
                req.Headers[k] = v;
            }

            int contentLen = 0;
            string clStr;
            if (req.Headers.TryGetValue("content-length", out clStr))
            {
                if (!int.TryParse(clStr, out contentLen) || contentLen < 0)
                {
                    errorCode = 400;
                    return null;
                }
                if (contentLen > MaxRequestBodyBytes)
                {
                    errorCode = 413;
                    return null;
                }
            }

            if (contentLen > 0)
            {
                int bodyStart = headerEndIdx + 4;
                int alreadyHave = totalRead - bodyStart;
                byte[] body = new byte[contentLen];
                int copied = 0;
                if (alreadyHave > 0)
                {
                    int toCopy = Math.Min(alreadyHave, contentLen);
                    Buffer.BlockCopy(headerBuf, bodyStart, body, 0, toCopy);
                    copied = toCopy;
                }
                while (copied < contentLen)
                {
                    int n = stream.Read(body, copied, contentLen - copied);
                    if (n <= 0)
                    {
                        errorCode = 400;
                        return null;
                    }
                    copied += n;
                }
                req.Body = body;
            }

            return req;
        }

        private static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i <= len - 4; i++)
            {
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void ParseQueryString(string qs, Dictionary<string, string> target)
        {
            if (string.IsNullOrEmpty(qs)) return;
            string[] pairs = qs.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                if (string.IsNullOrEmpty(pairs[i])) continue;
                int eq = pairs[i].IndexOf('=');
                if (eq < 0)
                {
                    target[Uri.UnescapeDataString(pairs[i])] = string.Empty;
                }
                else
                {
                    string k = Uri.UnescapeDataString(pairs[i].Substring(0, eq));
                    string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1));
                    target[k] = v;
                }
            }
        }

        private bool HandleSse(TcpClient client, NetworkStream stream)
        {
            try
            {
                stream.ReadTimeout = Timeout.Infinite;
                stream.WriteTimeout = 3000;

                string hdr =
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: text/event-stream; charset=utf-8\r\n" +
                    "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                    "Connection: keep-alive\r\n" +
                    "X-Content-Type-Options: nosniff\r\n" +
                    "X-Accel-Buffering: no\r\n\r\n";
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                stream.Write(hdrBytes, 0, hdrBytes.Length);

                string hello = "event: connected\ndata: {\"ok\":true,\"port\":" + _port.ToString() + "}\n\n";
                byte[] helloBytes = Utf8NoBom.GetBytes(hello);
                stream.Write(helloBytes, 0, helloBytes.Length);
                stream.Flush();

                SseClient sse = new SseClient();
                sse.Client = client;
                sse.Stream = stream;
                lock (_sseLock)
                {
                    _sseClients.Add(sse);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void BroadcastEvent(string eventName, object payload)
        {
            string json = StateStore.CreateSerializer().Serialize(payload);
            string frame = "event: " + eventName + "\ndata: " + json + "\n\n";
            WriteSseFrameToAll(Utf8NoBom.GetBytes(frame));
        }

        private void OnKeepaliveTick(object state)
        {
            if (!_running) return;
            WriteSseFrameToAll(Encoding.ASCII.GetBytes(": keepalive\n\n"));
        }

        private void WriteSseFrameToAll(byte[] data)
        {
            SseClient[] snapshot;
            lock (_sseLock)
            {
                if (_sseClients.Count == 0) return;
                snapshot = _sseClients.ToArray();
            }

            List<SseClient> dead = null;
            for (int i = 0; i < snapshot.Length; i++)
            {
                SseClient c = snapshot[i];
                try
                {
                    lock (c.WriteLock)
                    {
                        c.Stream.Write(data, 0, data.Length);
                        c.Stream.Flush();
                    }
                }
                catch
                {
                    if (dead == null) dead = new List<SseClient>();
                    dead.Add(c);
                }
            }

            if (dead != null)
            {
                lock (_sseLock)
                {
                    for (int i = 0; i < dead.Count; i++)
                    {
                        _sseClients.Remove(dead[i]);
                        try { dead[i].Client.Close(); } catch { }
                    }
                }
            }
        }

        private void HandleApi(NetworkStream stream, HttpRequest req)
        {
            try
            {
                if (req.Path == "/api/bootstrap" && req.Method == "GET")
                {
                    object statusObj = GetStatusProvider != null ? GetStatusProvider() : new Dictionary<string, object>();
                    WriteJsonOk(stream, _store.GetBootstrapPayload(statusObj));
                    return;
                }

                if (req.Path == "/api/status" && req.Method == "GET")
                {
                    object statusObj = GetStatusProvider != null ? GetStatusProvider() : new Dictionary<string, object>();
                    WriteJsonOk(stream, statusObj);
                    return;
                }

                if (req.Path == "/api/input" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    string text = GetStringField(body, "text");
                    string source = GetStringField(body, "source");
                    if (string.IsNullOrEmpty(source)) source = "web_typing";

                    RecordOutcome outcome = _store.ProcessManualInput(text, source);
                    if (outcome == null)
                    {
                        Dictionary<string, object> emptyRes = new Dictionary<string, object>();
                        emptyRes["matched"] = false;
                        emptyRes["stats"] = _store.GetStatsSnapshot();
                        WriteJsonOk(stream, emptyRes);
                        return;
                    }

                    if (outcome.newlyUnlocked.Count > 0 && OnAchievementsUnlocked != null)
                    {
                        OnAchievementsUnlocked(outcome.newlyUnlocked);
                    }

                    BroadcastEvent("swear_logged", outcome);
                    if (outcome.newlyUnlocked.Count > 0)
                    {
                        BroadcastEvent("achievement_unlocked", outcome.newlyUnlocked);
                    }

                    Dictionary<string, object> okRes = new Dictionary<string, object>();
                    okRes["matched"] = true;
                    okRes["log"] = outcome.log;
                    okRes["newlyUnlocked"] = outcome.newlyUnlocked;
                    okRes["stats"] = outcome.stats;
                    WriteJsonOk(stream, okRes);
                    return;
                }

                if (req.Path == "/api/settings" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    TrackerSettings updated = _store.UpdateSettings(body);
                    if (OnSettingsUpdated != null)
                    {
                        OnSettingsUpdated(updated);
                    }

                    Dictionary<string, object> res = new Dictionary<string, object>();
                    res["settings"] = updated;
                    res["achievements"] = _store.GetAchievementsSnapshot();
                    res["stats"] = _store.GetStatsSnapshot();
                    if (GetStatusProvider != null)
                    {
                        res["status"] = GetStatusProvider();
                    }

                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "settings" } });
                    WriteJsonOk(stream, res);
                    return;
                }

                if (req.Path == "/api/monitor/toggle" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    bool? explicitVal = null;
                    object rawEnabled;
                    if (body != null && body.TryGetValue("enabled", out rawEnabled) && rawEnabled is bool)
                    {
                        explicitVal = (bool)rawEnabled;
                    }
                    bool nowEnabled = _store.ToggleMonitoring(explicitVal);
                    if (OnMonitoringChanged != null)
                    {
                        OnMonitoringChanged(nowEnabled);
                    }

                    Dictionary<string, object> res = new Dictionary<string, object>();
                    res["monitoringEnabled"] = nowEnabled;
                    BroadcastEvent("status_changed", res);
                    WriteJsonOk(stream, res);
                    return;
                }

                if (req.Path == "/api/lexicon/add" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    string word = GetStringField(body, "word");
                    int level = GetIntField(body, "level", 2);
                    string lang = GetStringField(body, "lang");
                    bool anatomy = GetBoolField(body, "anatomy", false);

                    List<LexiconEntry> list = _store.AddCustomWord(word, level, lang, anatomy);
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "lexicon" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "customLexicon", list } });
                    return;
                }

                if (req.Path == "/api/lexicon/delete" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    string word = GetStringField(body, "word");
                    List<LexiconEntry> list = _store.DeleteCustomWord(word);
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "lexicon" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "customLexicon", list } });
                    return;
                }

                if (req.Path == "/api/lexicon/reset" && req.Method == "POST")
                {
                    List<LexiconEntry> list = _store.ResetCustomLexicon();
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "lexicon" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "customLexicon", list } });
                    return;
                }

                if (req.Path == "/api/quotes/update" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    bool resetAll = GetBoolField(body, "resetAll", false);
                    string id = GetStringField(body, "id");
                    string quote = GetStringField(body, "quote");
                    List<AchievementRecord> achs = _store.UpdateQuote(id, quote, resetAll);
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "quotes" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "achievements", achs } });
                    return;
                }

                if (req.Path == "/api/toast/test" && req.Method == "POST")
                {
                    if (OnTestToastRequested != null)
                    {
                        OnTestToastRequested();
                    }
                    WriteJsonOk(stream, new Dictionary<string, object> { { "ok", true } });
                    return;
                }

                if (req.Path == "/api/export" && req.Method == "GET")
                {
                    string json = _store.ExportJson();
                    byte[] bytes = Utf8NoBom.GetBytes(json);
                    WriteResponse(
                        stream,
                        200,
                        "OK",
                        "application/json; charset=utf-8",
                        bytes,
                        "Cache-Control: no-store\r\nContent-Disposition: attachment; filename=\"swear-tracker-backup.json\"\r\n",
                        false);
                    return;
                }

                if (req.Path == "/api/import" && req.Method == "POST")
                {
                    string rawJson = Utf8NoBom.GetString(req.Body);
                    _store.ImportJson(rawJson);
                    if (OnSettingsUpdated != null)
                    {
                        OnSettingsUpdated(_store.GetSettingsSnapshot());
                    }
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "import" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "ok", true }, { "stats", _store.GetStatsSnapshot() } });
                    return;
                }

                if (req.Path == "/api/reset" && req.Method == "POST")
                {
                    Dictionary<string, object> body = ParseJsonBody(req.Body);
                    string scope = GetStringField(body, "scope");
                    _store.ResetData(scope);
                    BroadcastEvent("state_changed", new Dictionary<string, object> { { "reason", "reset" } });
                    WriteJsonOk(stream, new Dictionary<string, object> { { "ok", true }, { "stats", _store.GetStatsSnapshot() } });
                    return;
                }

                WriteJsonError(stream, 404, "Not Found", "not_found");
            }
            catch (ArgumentException ex)
            {
                WriteJsonError(stream, 400, "Bad Request", ex.Message);
            }
            catch (Exception ex)
            {
                WriteJsonError(stream, 500, "Internal Server Error", ex.Message);
            }
        }

        private void HandleStatic(NetworkStream stream, HttpRequest req)
        {
            string rawPath = Uri.UnescapeDataString(req.Path ?? "/");
            if (rawPath.IndexOf("..", StringComparison.Ordinal) >= 0 || rawPath.IndexOf('\\') >= 0)
            {
                WriteJsonError(stream, 403, "Forbidden", "path_traversal");
                return;
            }

            bool isIndex = (rawPath == "/" || string.Equals(rawPath, "/index.html", StringComparison.OrdinalIgnoreCase));
            string rel = isIndex ? "index.html" : rawPath.TrimStart('/');
            string fullPath = Path.GetFullPath(Path.Combine(_webRoot, rel));

            string rootWithSep = _webRoot.EndsWith("\\", StringComparison.Ordinal) ? _webRoot : (_webRoot + "\\");
            if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                WriteJsonError(stream, 403, "Forbidden", "path_outside_root");
                return;
            }

            if (!File.Exists(fullPath))
            {
                WriteJsonError(stream, 404, "Not Found", "file_not_found");
                return;
            }

            bool headOnly = string.Equals(req.Method, "HEAD", StringComparison.OrdinalIgnoreCase);

            if (isIndex)
            {
                string html = File.ReadAllText(fullPath, Encoding.UTF8);
                string metaTag = "<meta name=\"swear-tracker-token\" content=\"" + _authToken + "\">";
                int headClose = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
                if (headClose >= 0)
                {
                    html = html.Substring(0, headClose) + "  " + metaTag + "\n" + html.Substring(headClose);
                }
                else
                {
                    html = metaTag + "\n" + html;
                }

                byte[] body = Utf8NoBom.GetBytes(html);
                string extra =
                    "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                    "Pragma: no-cache\r\n" +
                    "X-Frame-Options: DENY\r\n" +
                    "Referrer-Policy: no-referrer\r\n" +
                    "Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'\r\n";
                WriteResponse(stream, 200, "OK", "text/html; charset=utf-8", body, extra, headOnly);
                return;
            }

            byte[] fileBytes = File.ReadAllBytes(fullPath);
            string mime = GetMimeType(fullPath);
            WriteResponse(stream, 200, "OK", mime, fileBytes, "Cache-Control: no-cache\r\n", headOnly);
        }

        private static string GetMimeType(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".html" || ext == ".htm") return "text/html; charset=utf-8";
            if (ext == ".js") return "application/javascript; charset=utf-8";
            if (ext == ".css") return "text/css; charset=utf-8";
            if (ext == ".json") return "application/json; charset=utf-8";
            if (ext == ".svg") return "image/svg+xml";
            if (ext == ".png") return "image/png";
            if (ext == ".ico") return "image/x-icon";
            return "application/octet-stream";
        }

        private static Dictionary<string, object> ParseJsonBody(byte[] body)
        {
            if (body == null || body.Length == 0)
            {
                return new Dictionary<string, object>(StringComparer.Ordinal);
            }
            string text = Utf8NoBom.GetString(body);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new Dictionary<string, object>(StringComparer.Ordinal);
            }
            object parsed = StateStore.CreateSerializer().DeserializeObject(text);
            Dictionary<string, object> dict = parsed as Dictionary<string, object>;
            return dict ?? new Dictionary<string, object>(StringComparer.Ordinal);
        }

        private static string GetStringField(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                return v.ToString();
            }
            return string.Empty;
        }

        private static int GetIntField(Dictionary<string, object> d, string key, int defVal)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                int parsed;
                if (int.TryParse(v.ToString(), out parsed)) return parsed;
            }
            return defVal;
        }

        private static bool GetBoolField(Dictionary<string, object> d, string key, bool defVal)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is bool)
            {
                return (bool)v;
            }
            return defVal;
        }

        private static void WriteJsonOk(NetworkStream stream, object payload)
        {
            string json = StateStore.CreateSerializer().Serialize(payload);
            byte[] bytes = Utf8NoBom.GetBytes(json);
            WriteResponse(
                stream,
                200,
                "OK",
                "application/json; charset=utf-8",
                bytes,
                "Cache-Control: no-store, no-cache, must-revalidate\r\n",
                false);
        }

        private static void WriteJsonError(NetworkStream stream, int code, string reason, string errKey)
        {
            Dictionary<string, object> obj = new Dictionary<string, object>();
            obj["error"] = errKey;
            string json = StateStore.CreateSerializer().Serialize(obj);
            byte[] bytes = Utf8NoBom.GetBytes(json);
            WriteResponse(
                stream,
                code,
                reason,
                "application/json; charset=utf-8",
                bytes,
                "Cache-Control: no-store\r\n",
                false);
        }

        private static void WriteResponse(
            NetworkStream stream,
            int statusCode,
            string reason,
            string contentType,
            byte[] body,
            string extraHeaders,
            bool headOnly)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, reason);
            sb.AppendFormat("Content-Type: {0}\r\n", contentType);
            sb.AppendFormat("Content-Length: {0}\r\n", body.Length);
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(extraHeaders))
            {
                sb.Append(extraHeaders);
            }
            sb.Append("\r\n");

            byte[] hdrBytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            if (!headOnly && body.Length > 0)
            {
                stream.Write(body, 0, body.Length);
            }
            stream.Flush();
        }

        public void Dispose()
        {
            _running = false;
            try { _keepaliveTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            try { _keepaliveTimer.Dispose(); } catch { }
            try { _listener.Stop(); } catch { }

            lock (_sseLock)
            {
                for (int i = 0; i < _sseClients.Count; i++)
                {
                    try { _sseClients[i].Client.Close(); } catch { }
                }
                _sseClients.Clear();
            }

            try
            {
                if (_acceptThread != null && _acceptThread.IsAlive)
                {
                    _acceptThread.Join(500);
                }
            }
            catch
            {
            }
        }
    }
}
