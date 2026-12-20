using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ArisStudio
{
    [Serializable]
    public class PreviewRequest
    {
        public string scriptName;
        public string content;
        public int targetLine;
        public string userName;
        public string userCallName;
        public string workspaceRoot;
        public string sessionId;
    }

    public class PreviewBridge : MonoBehaviour
    {
        private const string BridgeVersion = "0.5.3";
        private const int MaxRequestBytes = 4 * 1024 * 1024;
        private const int MaxJsonDepth = 64;
        private const int MaxConcurrentRequests = 8;
        private const int BodyReadTimeoutMs = 4000;
        private const string PreviewTokenEnvVar = "ARIS_PREVIEW_TOKEN";

        private enum BodyReadStatus
        {
            Ok,
            TooLarge,
            TimedOut
        }

        private readonly ConcurrentQueue<string> pendingRequests = new ConcurrentQueue<string>();
        private readonly SemaphoreSlim requestSlots = new SemaphoreSlim(MaxConcurrentRequests, MaxConcurrentRequests);

        private MainControl mainControl;
        private HttpListener listener;
        private Thread listenerThread;
        private volatile bool isStopping;
        private volatile string cachedScriptName = string.Empty;
        private volatile int cachedSourceLine;
        private volatile string authToken;
        private string workspaceRoot;
        private string sessionId;
        private int listenPort;

        public void StartListening(MainControl control, int port)
        {
            if (control == null || port < 1024 || port > 65535)
            {
                return;
            }

            StopListening();

            mainControl = control;
            cachedScriptName = control.CurrentScriptName ?? string.Empty;
            cachedSourceLine = control.CurrentSourceLineNumber;
            authToken = ResolveConfiguredAuthToken();
            listenPort = port;
            isStopping = false;

            try
            {
                // Match MainControl.InitializeLocalDataPath. Unity APIs are main-thread only.
#if UNITY_ANDROID
                workspaceRoot = NormalizeRoot(Application.persistentDataPath);
#else
                workspaceRoot = NormalizeRoot(Directory.GetParent(Application.dataPath).FullName);
#endif
                sessionId = Guid.NewGuid().ToString("N");
                listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{listenPort}/");
                listener.Start();

                listenerThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = $"ArisStudioPreviewBridge_{listenPort}"
                };
                listenerThread.Start();

                Debug.Log($"[PreviewBridge] Listening on http://127.0.0.1:{listenPort}/");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PreviewBridge] Failed to start listener on port {listenPort}: {ex.Message}");
                StopListening();
            }
        }

        private void Update()
        {
            if (mainControl == null)
            {
                cachedScriptName = string.Empty;
                cachedSourceLine = 0;
                return;
            }

            cachedScriptName = mainControl.CurrentScriptName ?? string.Empty;
            cachedSourceLine = mainControl.CurrentSourceLineNumber;

            string latestRawBody = null;
            while (pendingRequests.TryDequeue(out var rawBody))
            {
                latestRawBody = rawBody;
            }

            if (string.IsNullOrEmpty(latestRawBody))
            {
                return;
            }

            try
            {
                var parsed = JsonUtility.FromJson<PreviewRequest>(latestRawBody);
                if (parsed != null)
                {
                    mainControl.ApplyHotPreview(
                        parsed.scriptName ?? string.Empty,
                        parsed.content ?? string.Empty,
                        parsed.targetLine,
                        parsed.userName,
                        parsed.userCallName);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PreviewBridge] Failed to parse preview payload on main thread: {ex.Message}");
            }
        }

        private void OnDestroy()
        {
            StopListening();
        }

        private void OnApplicationQuit()
        {
            StopListening();
        }

        public void StopListening()
        {
            isStopping = true;

            while (pendingRequests.TryDequeue(out _))
            {
            }

            var activeListener = listener;
            listener = null;
            if (activeListener != null)
            {
                try
                {
                    if (activeListener.IsListening)
                    {
                        activeListener.Stop();
                    }
                }
                catch (ObjectDisposedException)
                {
                }
                catch (HttpListenerException)
                {
                }

                try
                {
                    activeListener.Close();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (HttpListenerException)
                {
                }
            }

            var thread = listenerThread;
            listenerThread = null;
            if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                try
                {
                    thread.Join(200);
                }
                catch (ThreadStateException)
                {
                }
            }
        }

        private void ListenLoop()
        {
            while (!isStopping)
            {
                var currentListener = listener;
                if (currentListener == null || !currentListener.IsListening)
                {
                    break;
                }

                HttpListenerContext context = null;
                try
                {
                    context = currentListener.GetContext();
                }
                catch (HttpListenerException)
                {
                    if (isStopping || listener == null || !currentListener.IsListening)
                    {
                        break;
                    }
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (ThreadAbortException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!isStopping)
                    {
                        Debug.LogWarning($"[PreviewBridge] Listener error: {ex.Message}");
                    }
                    continue;
                }

                if (context != null)
                {
                    if (!requestSlots.Wait(50))
                    {
                        try
                        {
                            WriteJsonResponse(context.Response, 503, "{\"ok\":false,\"error\":\"Server busy\"}");
                            context.Response.Close();
                        }
                        catch { }
                        continue;
                    }

                    var captured = context;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            HandleContext(captured);
                        }
                        catch (Exception ex)
                        {
                            if (!isStopping)
                            {
                                Debug.LogWarning($"[PreviewBridge] Request worker error: {ex.Message}");
                            }
                        }
                        finally
                        {
                            requestSlots.Release();
                        }
                    });
                }
            }
        }

        private void HandleContext(HttpListenerContext context)
        {
            var req = context.Request;
            var resp = context.Response;

            try
            {
                if (!IsAllowedHostHeader(req.Headers["Host"]))
                {
                    WriteJsonResponse(resp, 403, "{\"ok\":false,\"error\":\"Forbidden host\"}");
                    return;
                }

                if (!IsAllowedOriginHeader(req.Headers["Origin"]))
                {
                    WriteJsonResponse(resp, 403, "{\"ok\":false,\"error\":\"Forbidden origin\"}");
                    return;
                }

                var expectedToken = authToken;
                if (!string.IsNullOrEmpty(expectedToken) && !IsRequestAuthorized(req, expectedToken))
                {
                    WriteJsonResponse(resp, 401, "{\"ok\":false,\"error\":\"Unauthorized\"}");
                    return;
                }

                var path = req.Url != null ? req.Url.AbsolutePath : "/";
                var method = (req.HttpMethod ?? string.Empty).ToUpperInvariant();

                if (method == "GET" && string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
                {
                    var script = cachedScriptName ?? string.Empty;
                    var line = cachedSourceLine;
                    var json = $"{{\"status\":\"ok\",\"version\":\"{BridgeVersion}\",\"script\":\"{EscapeJsonString(script)}\",\"line\":{line}," +
                               $"\"workspaceRoot\":\"{EscapeJsonString(workspaceRoot)}\",\"sessionId\":\"{sessionId}\"}}";
                    WriteJsonResponse(resp, 200, json);
                    return;
                }

                if (method == "POST" && string.Equals(path, "/preview", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsJsonContentType(req.ContentType))
                    {
                        WriteJsonResponse(resp, 415, "{\"ok\":false,\"error\":\"Content-Type must be application/json\"}");
                        return;
                    }

                    if (req.ContentLength64 > MaxRequestBytes)
                    {
                        WriteJsonResponse(resp, 413, "{\"ok\":false,\"error\":\"Payload too large\"}");
                        return;
                    }

                    var readStatus = TryReadBoundedBodyUtf8(req.InputStream, MaxRequestBytes, BodyReadTimeoutMs, out var body);
                    if (readStatus == BodyReadStatus.TooLarge)
                    {
                        WriteJsonResponse(resp, 413, "{\"ok\":false,\"error\":\"Payload too large\"}");
                        return;
                    }
                    if (readStatus == BodyReadStatus.TimedOut)
                    {
                        WriteJsonResponse(resp, 408, "{\"ok\":false,\"error\":\"Request body timeout\"}");
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(body))
                    {
                        WriteJsonResponse(resp, 400, "{\"ok\":false,\"error\":\"Empty request body\"}");
                        return;
                    }

                    if (!TryValidateAndExtractPreviewMeta(body, out var meta))
                    {
                        WriteJsonResponse(resp, 400, "{\"ok\":false,\"error\":\"Invalid JSON\"}");
                        return;
                    }

                    if (meta.workspaceRoot != null && !MatchesWorkspace(meta.workspaceRoot))
                    {
                        WriteJsonResponse(resp, 409, $"{{\"ok\":false,\"code\":\"WORKSPACE_MISMATCH\",\"workspaceRoot\":\"{EscapeJsonString(workspaceRoot)}\"}}");
                        return;
                    }
                    if (meta.sessionId != null && !string.Equals(meta.sessionId, sessionId, StringComparison.Ordinal))
                    {
                        WriteJsonResponse(resp, 409, "{\"ok\":false,\"code\":\"SESSION_MISMATCH\"}");
                        return;
                    }

                    pendingRequests.Enqueue(body);

                    var okJson = $"{{\"ok\":true,\"script\":\"{EscapeJsonString(meta.scriptName)}\",\"targetLine\":{meta.targetLine}}}";
                    WriteJsonResponse(resp, 200, okJson);
                    return;
                }

                WriteJsonResponse(resp, 404, "{\"ok\":false,\"error\":\"Not found\"}");
            }
            catch (ObjectDisposedException)
            {
            }
            catch (HttpListenerException)
            {
            }
            catch (IOException)
            {
            }
            catch (AggregateException)
            {
            }
            finally
            {
                try
                {
                    resp.Close();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (HttpListenerException)
                {
                }
            }
        }

        private static string NormalizeRoot(string path)
        {
            // Rust's canonicalize can return verbatim Windows drive and UNC paths.
            if (Path.DirectorySeparatorChar == '\\')
            {
                if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    path = @"\\" + path.Substring(8);
                else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                    path = path.Substring(4);
            }
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            return full.Length == root.Length ? root : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private bool MatchesWorkspace(string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path)) return false;
                return string.Equals(workspaceRoot, NormalizeRoot(path),
                    Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException)
            {
                return false;
            }
        }

        private static string ResolveConfiguredAuthToken()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                if (args != null)
                {
                    for (var i = 1; i < args.Length; i++)
                    {
                        var arg = args[i];
                        if (string.IsNullOrEmpty(arg))
                        {
                            continue;
                        }

                        if ((arg.Equals("--preview-token", StringComparison.OrdinalIgnoreCase) ||
                             arg.Equals("-preview-token", StringComparison.OrdinalIgnoreCase)) &&
                            i + 1 < args.Length)
                        {
                            var value = (args[++i] ?? string.Empty).Trim();
                            if (!string.IsNullOrEmpty(value))
                            {
                                return value;
                            }
                        }
                        else if (arg.StartsWith("--preview-token=", StringComparison.OrdinalIgnoreCase))
                        {
                            var value = arg.Substring("--preview-token=".Length).Trim();
                            if (!string.IsNullOrEmpty(value))
                            {
                                return value;
                            }
                        }
                        else if (arg.StartsWith("-preview-token=", StringComparison.OrdinalIgnoreCase))
                        {
                            var value = arg.Substring("-preview-token=".Length).Trim();
                            if (!string.IsNullOrEmpty(value))
                            {
                                return value;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            try
            {
                var envToken = Environment.GetEnvironmentVariable(PreviewTokenEnvVar);
                if (!string.IsNullOrWhiteSpace(envToken))
                {
                    return envToken.Trim();
                }
            }
            catch (Exception)
            {
            }

            return null;
        }

        private static bool IsAllowedHostHeader(string hostHeader)
        {
            if (string.IsNullOrWhiteSpace(hostHeader))
            {
                return false;
            }

            var trimmed = hostHeader.Trim();
            string hostPart;

            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                var closeBracket = trimmed.IndexOf(']');
                if (closeBracket <= 0)
                {
                    return false;
                }

                hostPart = trimmed.Substring(0, closeBracket + 1);
                if (closeBracket + 1 < trimmed.Length)
                {
                    if (trimmed[closeBracket + 1] != ':')
                    {
                        return false;
                    }

                    var portPart = trimmed.Substring(closeBracket + 2);
                    if (!IsValidPortNumber(portPart))
                    {
                        return false;
                    }
                }
            }
            else
            {
                var firstColon = trimmed.IndexOf(':');
                if (firstColon >= 0)
                {
                    // Reject multiple colons without IPv6 brackets.
                    if (trimmed.IndexOf(':', firstColon + 1) >= 0)
                    {
                        return false;
                    }

                    hostPart = trimmed.Substring(0, firstColon);
                    var portPart = trimmed.Substring(firstColon + 1);
                    if (!IsValidPortNumber(portPart))
                    {
                        return false;
                    }
                }
                else
                {
                    hostPart = trimmed;
                }
            }

            return string.Equals(hostPart, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(hostPart, "localhost", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(hostPart, "[::1]", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidPortNumber(string portPart)
        {
            if (string.IsNullOrEmpty(portPart))
            {
                return false;
            }

            for (var i = 0; i < portPart.Length; i++)
            {
                if (portPart[i] < '0' || portPart[i] > '9')
                {
                    return false;
                }
            }

            return int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
                   port >= 1 && port <= 65535;
        }

        private static bool IsJsonContentType(string contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType))
            {
                return false;
            }

            var semicolon = contentType.IndexOf(';');
            var mediaType = (semicolon >= 0 ? contentType.Substring(0, semicolon) : contentType).Trim();
            return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAllowedOriginHeader(string originHeader)
        {
            if (string.IsNullOrWhiteSpace(originHeader))
            {
                return true;
            }

            var trimmed = originHeader.Trim();
            if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(trimmed, "tauri://localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (string.Equals(uri.Scheme, "tauri", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if ((string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(uri.Host, "tauri.localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }

        private static bool IsRequestAuthorized(HttpListenerRequest req, string expectedToken)
        {
            var headerToken = req.Headers["X-Preview-Token"];
            if (!string.IsNullOrEmpty(headerToken))
            {
                return ConstantTimeEquals(headerToken.Trim(), expectedToken);
            }

            var authHeader = req.Headers["Authorization"];
            if (!string.IsNullOrWhiteSpace(authHeader))
            {
                var trimmed = authHeader.Trim();
                const string bearerPrefix = "Bearer ";
                if (trimmed.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var bearerToken = trimmed.Substring(bearerPrefix.Length).Trim();
                    return ConstantTimeEquals(bearerToken, expectedToken);
                }
            }

            return false;
        }

        private static bool ConstantTimeEquals(string provided, string expected)
        {
            if (provided == null || expected == null)
            {
                return false;
            }

            var a = Encoding.UTF8.GetBytes(provided);
            var b = Encoding.UTF8.GetBytes(expected);

            var diff = a.Length ^ b.Length;
            var maxLen = Math.Max(a.Length, b.Length);
            for (var i = 0; i < maxLen; i++)
            {
                var ba = i < a.Length ? a[i] : (byte)0;
                var bb = i < b.Length ? b[i] : (byte)0;
                diff |= ba ^ bb;
            }

            return diff == 0;
        }

        private static BodyReadStatus TryReadBoundedBodyUtf8(Stream inputStream, int maxBytes, int timeoutMs, out string body)
        {
            body = string.Empty;
            if (inputStream == null)
            {
                return BodyReadStatus.Ok;
            }

            using (var ms = new MemoryStream())
            {
                var buffer = new byte[16384];
                var totalRead = 0;
                var deadlineTicks = Environment.TickCount + timeoutMs;
                while (true)
                {
                    var remaining = deadlineTicks - Environment.TickCount;
                    if (remaining <= 0)
                    {
                        body = null;
                        try { inputStream.Close(); } catch { }
                        return BodyReadStatus.TimedOut;
                    }

                    var readTask = inputStream.ReadAsync(buffer, 0, buffer.Length);
                    if (!readTask.Wait(remaining))
                    {
                        body = null;
                        try { inputStream.Close(); } catch { }
                        _ = readTask.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        return BodyReadStatus.TimedOut;
                    }

                    var read = readTask.Result;
                    if (read <= 0)
                    {
                        break;
                    }

                    totalRead += read;
                    if (totalRead > maxBytes)
                    {
                        body = null;
                        return BodyReadStatus.TooLarge;
                    }

                    ms.Write(buffer, 0, read);
                }

                var rawBytes = ms.ToArray();
                var offset = 0;
                if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
                {
                    offset = 3;
                }

                body = Encoding.UTF8.GetString(rawBytes, offset, rawBytes.Length - offset);
                return BodyReadStatus.Ok;
            }
        }

        /// <summary>
        /// Pure-managed JSON object validator and top-level metadata extractor for PreviewRequest
        /// so background listener threads never invoke UnityEngine.JsonUtility.
        /// </summary>
        private static bool TryValidateAndExtractPreviewMeta(string json, out PreviewRequest meta)
        {
            meta = new PreviewRequest();

            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            var index = 0;
            SkipJsonWhitespace(json, ref index);
            if (index >= json.Length || json[index] != '{')
            {
                return false;
            }

            index++; // consume '{'
            SkipJsonWhitespace(json, ref index);

            if (index < json.Length && json[index] == '}')
            {
                index++;
                SkipJsonWhitespace(json, ref index);
                return index == json.Length;
            }

            while (index < json.Length)
            {
                if (!TryParseJsonString(json, ref index, out var key))
                {
                    return false;
                }

                SkipJsonWhitespace(json, ref index);
                if (index >= json.Length || json[index] != ':')
                {
                    return false;
                }

                index++; // consume ':'
                SkipJsonWhitespace(json, ref index);

                if (string.Equals(key, "scriptName", StringComparison.Ordinal))
                {
                    if (index < json.Length && json[index] == '"')
                    {
                        if (!TryParseJsonString(json, ref index, out var parsedName))
                        {
                            return false;
                        }
                        meta.scriptName = parsedName;
                    }
                    else if (TryConsumeLiteral(json, ref index, "null"))
                    {
                        meta.scriptName = string.Empty;
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (key == "workspaceRoot" || key == "sessionId")
                {
                    string identity = null;
                    if (!TryConsumeLiteral(json, ref index, "null") &&
                        !TryParseJsonString(json, ref index, out identity)) return false;
                    if (key == "workspaceRoot")
                    {
                        if (meta.workspaceRoot != null) return false;
                        meta.workspaceRoot = identity;
                    }
                    else
                    {
                        if (meta.sessionId != null) return false;
                        meta.sessionId = identity;
                    }
                }
                else if (string.Equals(key, "targetLine", StringComparison.Ordinal))
                {
                    if (!TryParseJsonNumberToken(json, ref index, out var numberToken))
                    {
                        return false;
                    }

                    if (int.TryParse(numberToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                    {
                        meta.targetLine = intVal;
                    }
                    else if (double.TryParse(numberToken, NumberStyles.Float, CultureInfo.InvariantCulture, out var dblVal) &&
                             !double.IsNaN(dblVal) &&
                             !double.IsInfinity(dblVal) &&
                             dblVal >= int.MinValue &&
                             dblVal <= int.MaxValue)
                    {
                        meta.targetLine = (int)dblVal;
                    }
                }
                else
                {
                    if (!TrySkipJsonValue(json, ref index, 1))
                    {
                        return false;
                    }
                }

                SkipJsonWhitespace(json, ref index);
                if (index >= json.Length)
                {
                    return false;
                }

                if (json[index] == ',')
                {
                    index++;
                    SkipJsonWhitespace(json, ref index);
                    continue;
                }

                if (json[index] == '}')
                {
                    index++;
                    SkipJsonWhitespace(json, ref index);
                    return index == json.Length;
                }

                return false;
            }

            return false;
        }

        private static bool TrySkipJsonValue(string json, ref int index, int depth)
        {
            if (depth > MaxJsonDepth || index >= json.Length)
            {
                return false;
            }

            SkipJsonWhitespace(json, ref index);
            if (index >= json.Length)
            {
                return false;
            }

            var c = json[index];
            switch (c)
            {
                case '"':
                    return TrySkipJsonString(json, ref index);
                case '{':
                    index++;
                    SkipJsonWhitespace(json, ref index);
                    if (index < json.Length && json[index] == '}')
                    {
                        index++;
                        return true;
                    }
                    while (index < json.Length)
                    {
                        if (!TrySkipJsonString(json, ref index))
                        {
                            return false;
                        }
                        SkipJsonWhitespace(json, ref index);
                        if (index >= json.Length || json[index] != ':')
                        {
                            return false;
                        }
                        index++;
                        if (!TrySkipJsonValue(json, ref index, depth + 1))
                        {
                            return false;
                        }
                        SkipJsonWhitespace(json, ref index);
                        if (index >= json.Length)
                        {
                            return false;
                        }
                        if (json[index] == ',')
                        {
                            index++;
                            SkipJsonWhitespace(json, ref index);
                            continue;
                        }
                        if (json[index] == '}')
                        {
                            index++;
                            return true;
                        }
                        return false;
                    }
                    return false;
                case '[':
                    index++;
                    SkipJsonWhitespace(json, ref index);
                    if (index < json.Length && json[index] == ']')
                    {
                        index++;
                        return true;
                    }
                    while (index < json.Length)
                    {
                        if (!TrySkipJsonValue(json, ref index, depth + 1))
                        {
                            return false;
                        }
                        SkipJsonWhitespace(json, ref index);
                        if (index >= json.Length)
                        {
                            return false;
                        }
                        if (json[index] == ',')
                        {
                            index++;
                            SkipJsonWhitespace(json, ref index);
                            continue;
                        }
                        if (json[index] == ']')
                        {
                            index++;
                            return true;
                        }
                        return false;
                    }
                    return false;
                case 't':
                    return TryConsumeLiteral(json, ref index, "true");
                case 'f':
                    return TryConsumeLiteral(json, ref index, "false");
                case 'n':
                    return TryConsumeLiteral(json, ref index, "null");
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                    {
                        return TryParseJsonNumberToken(json, ref index, out _);
                    }
                    return false;
            }
        }

        private static bool TrySkipJsonString(string json, ref int index)
        {
            if (index >= json.Length || json[index] != '"')
            {
                return false;
            }

            index++;
            while (index < json.Length)
            {
                var c = json[index++];
                if (c == '"')
                {
                    return true;
                }

                if (c < 0x20)
                {
                    return false;
                }

                if (c == '\\')
                {
                    if (index >= json.Length)
                    {
                        return false;
                    }

                    var esc = json[index++];
                    if (esc == 'u')
                    {
                        if (index + 4 > json.Length)
                        {
                            return false;
                        }
                        for (var h = 0; h < 4; h++)
                        {
                            if (!IsHexDigit(json[index++]))
                            {
                                return false;
                            }
                        }
                    }
                    else if (esc != '"' && esc != '\\' && esc != '/' &&
                             esc != 'b' && esc != 'f' && esc != 'n' && esc != 'r' && esc != 't')
                    {
                        return false;
                    }
                }
            }

            return false;
        }

        private static bool TryParseJsonString(string json, ref int index, out string result)
        {
            result = null;
            if (index >= json.Length || json[index] != '"')
            {
                return false;
            }

            index++;
            var sb = new StringBuilder();
            while (index < json.Length)
            {
                var c = json[index++];
                if (c == '"')
                {
                    result = sb.ToString();
                    return true;
                }

                if (c < 0x20)
                {
                    return false;
                }

                if (c == '\\')
                {
                    if (index >= json.Length)
                    {
                        return false;
                    }

                    var esc = json[index++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (index + 4 > json.Length)
                            {
                                return false;
                            }
                            var hex = json.Substring(index, 4);
                            if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codeUnit))
                            {
                                return false;
                            }
                            sb.Append((char)codeUnit);
                            index += 4;
                            break;
                        default:
                            return false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return false;
        }

        private static bool TryParseJsonNumberToken(string json, ref int index, out string token)
        {
            token = null;
            var start = index;
            if (index < json.Length && json[index] == '-')
            {
                index++;
            }

            if (index >= json.Length)
            {
                return false;
            }

            if (json[index] == '0')
            {
                index++;
            }
            else if (json[index] >= '1' && json[index] <= '9')
            {
                index++;
                while (index < json.Length && json[index] >= '0' && json[index] <= '9')
                {
                    index++;
                }
            }
            else
            {
                return false;
            }

            if (index < json.Length && json[index] == '.')
            {
                index++;
                if (index >= json.Length || json[index] < '0' || json[index] > '9')
                {
                    return false;
                }
                while (index < json.Length && json[index] >= '0' && json[index] <= '9')
                {
                    index++;
                }
            }

            if (index < json.Length && (json[index] == 'e' || json[index] == 'E'))
            {
                index++;
                if (index < json.Length && (json[index] == '+' || json[index] == '-'))
                {
                    index++;
                }
                if (index >= json.Length || json[index] < '0' || json[index] > '9')
                {
                    return false;
                }
                while (index < json.Length && json[index] >= '0' && json[index] <= '9')
                {
                    index++;
                }
            }

            token = json.Substring(start, index - start);
            return true;
        }

        private static bool TryConsumeLiteral(string json, ref int index, string literal)
        {
            if (index + literal.Length > json.Length)
            {
                return false;
            }

            for (var i = 0; i < literal.Length; i++)
            {
                if (json[index + i] != literal[i])
                {
                    return false;
                }
            }

            index += literal.Length;
            return true;
        }

        private static void SkipJsonWhitespace(string json, ref int index)
        {
            while (index < json.Length)
            {
                var c = json[index];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    index++;
                }
                else
                {
                    break;
                }
            }
        }

        private static bool IsHexDigit(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'f') ||
                   (c >= 'A' && c <= 'F');
        }

        private static void WriteJsonResponse(HttpListenerResponse resp, int statusCode, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json ?? "{}");
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.ContentEncoding = Encoding.UTF8;
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length + 8);
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                switch (c)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\b':
                        sb.Append("\\b");
                        break;
                    case '\f':
                        sb.Append("\\f");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            sb.AppendFormat("\\u{0:X4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }

            return sb.ToString();
        }
    }
}
