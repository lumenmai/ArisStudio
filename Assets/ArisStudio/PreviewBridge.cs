using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEngine;

namespace ArisStudio
{
    [Serializable]
    public class PreviewRequest
    {
        public string scriptName;
        public string content;
        public int targetLine;
    }

    public class PreviewBridge : MonoBehaviour
    {
        private const string BridgeVersion = "0.5.3";

        private readonly ConcurrentQueue<PreviewRequest> pendingRequests = new ConcurrentQueue<PreviewRequest>();

        private MainControl mainControl;
        private HttpListener listener;
        private Thread listenerThread;
        private volatile bool isStopping;
        private int listenPort;

        public void StartListening(MainControl control, int port)
        {
            if (control == null || port < 1024 || port > 65535)
            {
                return;
            }

            StopListening();

            mainControl = control;
            listenPort = port;
            isStopping = false;

            try
            {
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
                return;
            }

            PreviewRequest latest = null;
            while (pendingRequests.TryDequeue(out var req))
            {
                latest = req;
            }

            if (latest != null)
            {
                mainControl.ApplyHotPreview(latest.scriptName, latest.content, latest.targetLine);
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
                    HandleContext(context);
                }
            }
        }

        private void HandleContext(HttpListenerContext context)
        {
            var req = context.Request;
            var resp = context.Response;

            try
            {
                var path = req.Url != null ? req.Url.AbsolutePath : "/";
                var method = (req.HttpMethod ?? string.Empty).ToUpperInvariant();

                if (method == "GET" && string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
                {
                    var script = mainControl != null ? (mainControl.CurrentScriptName ?? string.Empty) : string.Empty;
                    var line = mainControl != null ? mainControl.CurrentSourceLineNumber : 0;
                    var json = $"{{\"status\":\"ok\",\"version\":\"{BridgeVersion}\",\"script\":\"{EscapeJsonString(script)}\",\"line\":{line}}}";
                    WriteJsonResponse(resp, 200, json);
                    return;
                }

                if (method == "POST" && string.Equals(path, "/preview", StringComparison.OrdinalIgnoreCase))
                {
                    string body;
                    using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    {
                        body = reader.ReadToEnd();
                    }

                    if (string.IsNullOrWhiteSpace(body))
                    {
                        WriteJsonResponse(resp, 400, "{\"ok\":false,\"error\":\"Empty request body\"}");
                        return;
                    }

                    PreviewRequest parsed;
                    try
                    {
                        parsed = JsonUtility.FromJson<PreviewRequest>(body);
                    }
                    catch (Exception)
                    {
                        WriteJsonResponse(resp, 400, "{\"ok\":false,\"error\":\"Invalid JSON\"}");
                        return;
                    }

                    if (parsed == null)
                    {
                        WriteJsonResponse(resp, 400, "{\"ok\":false,\"error\":\"Invalid JSON\"}");
                        return;
                    }

                    parsed.scriptName = parsed.scriptName ?? string.Empty;
                    parsed.content = parsed.content ?? string.Empty;

                    pendingRequests.Enqueue(parsed);

                    var okJson = $"{{\"ok\":true,\"script\":\"{EscapeJsonString(parsed.scriptName)}\",\"targetLine\":{parsed.targetLine}}}";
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
