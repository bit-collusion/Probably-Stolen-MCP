using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace AIBridge
{
    /// <summary>
    /// Local HTTP server (127.0.0.1 only) polled non-blockingly from a
    /// MonoBehaviour Update() on the Unity main thread. No threads, no tasks:
    /// fully within the mod rules without ModHelper.RunInBackground, and every
    /// request is handled directly on the main thread, so no dispatching.
    /// Latency is at most one frame per request.
    /// </summary>
    public class BridgeServer
    {
        private const int MAX_REQUEST_BYTES = 1 << 20; // 1 MB

        private readonly int port;
        private readonly ModLog log;
        private TcpListener listener;
        private readonly List<ClientState> clients = new List<ClientState>();
        private BridgeBehaviour behaviour;

        private class ClientState
        {
            public TcpClient Client;
            public MemoryStream Buf = new MemoryStream();
        }

        public BridgeServer(int port, ModLog log)
        {
            this.port = port;
            this.log = log;
        }

        public void Start()
        {
            if (behaviour == null)
            {
                var go = new GameObject("AIBridge.MainThread");
                UnityEngine.Object.DontDestroyOnLoad(go);
                behaviour = go.AddComponent<BridgeBehaviour>();
                behaviour.Server = this;
            }

            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            log.Log($"AI Bridge listening on http://127.0.0.1:{port}/ (main-thread poll)");
        }

        public void Stop()
        {
            foreach (var c in clients) { try { c.Client.Close(); } catch { } }
            clients.Clear();
            try { listener?.Stop(); } catch { }
            listener = null;
            log.Log("AI Bridge server stopped.");
        }

        /// <summary>Called every frame from BridgeBehaviour.Update (main thread).</summary>
        internal void Poll()
        {
            if (listener == null) return;

            try
            {
                while (listener.Pending())
                {
                    var client = listener.AcceptTcpClient();
                    client.NoDelay = true;
                    clients.Add(new ClientState { Client = client });
                }
            }
            catch (Exception e)
            {
                log.Warning("Accept failed: " + e.Message);
            }

            var readBuf = new byte[16384];
            for (int i = clients.Count - 1; i >= 0; i--)
            {
                var state = clients[i];
                bool drop = false;
                try
                {
                    var stream = state.Client.GetStream();
                    while (state.Client.Available > 0)
                    {
                        int n = stream.Read(readBuf, 0, readBuf.Length);
                        if (n <= 0) { drop = true; break; }
                        state.Buf.Write(readBuf, 0, n);
                        if (state.Buf.Length > MAX_REQUEST_BYTES) { drop = true; break; }
                    }
                    if (!drop && state.Buf.Length > 0)
                    {
                        var request = TryParseRequest(state.Buf);
                        if (request != null)
                        {
                            Respond(state.Client, request);
                            drop = true; // Connection: close
                        }
                    }
                    if (!state.Client.Connected) drop = true;
                }
                catch (Exception)
                {
                    drop = true; // client went away mid-request
                }
                if (drop)
                {
                    try { state.Client.Close(); } catch { }
                    clients.RemoveAt(i);
                }
            }
        }

        // ---------- minimal HTTP parsing ----------

        private class HttpRequest
        {
            public string Method;
            public string Path;
            public string Query;
            public string Body;
        }

        private static HttpRequest TryParseRequest(MemoryStream buf)
        {
            var data = buf.GetBuffer();
            int len = (int)buf.Length;

            int headerEnd = -1;
            for (int i = 0; i + 3 < len; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                { headerEnd = i; break; }
            }
            if (headerEnd < 0) return null;

            var headerText = Encoding.ASCII.GetString(data, 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return null;

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(lines[i].Substring(15).Trim(), out contentLength);
            }

            int bodyStart = headerEnd + 4;
            if (len < bodyStart + contentLength) return null; // body not fully here yet

            string body = contentLength > 0
                ? Encoding.UTF8.GetString(data, bodyStart, contentLength)
                : null;

            string rawUrl = parts[1];
            string path = rawUrl, query = "";
            int q = rawUrl.IndexOf('?');
            if (q >= 0) { path = rawUrl.Substring(0, q); query = rawUrl.Substring(q); }

            return new HttpRequest
            {
                Method = parts[0].ToUpperInvariant(),
                Path = path.Trim('/').ToLowerInvariant(),
                Query = query,
                Body = body
            };
        }

        private void Respond(TcpClient client, HttpRequest req)
        {
            int status;
            string json;
            if (req.Path == "api/ping")
            {
                status = 200;
                json = "{\"ok\":true,\"mod\":\"ai_bridge\"}";
            }
            else
            {
                try
                {
                    (status, json) = ApiHandlers.Dispatch(new BridgeRequest
                    {
                        Path = req.Path,
                        Method = req.Method,
                        Body = req.Body,
                        Query = req.Query
                    });
                }
                catch (Exception e)
                {
                    (status, json) = (500, "{\"error\":\"handler: " + Escape(e.ToString()) + "\"}");
                }
            }

            byte[] bodyBytes = Encoding.UTF8.GetBytes(json);
            string head = "HTTP/1.1 " + status + " " + StatusText(status) + "\r\n"
                        + "Content-Type: application/json; charset=utf-8\r\n"
                        + "Content-Length: " + bodyBytes.Length + "\r\n"
                        + "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            var stream = client.GetStream();
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private static string StatusText(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "OK";
            }
        }

        internal static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
        }
    }

    public class BridgeRequest
    {
        public string Path;
        public string Method;
        public string Body;
        public string Query;
    }

    /// <summary>
    /// Our own MonoBehaviour living on a DontDestroyOnLoad object; its Update()
    /// polls the HTTP server on the Unity main thread. Destroyed automatically
    /// when the mod is stopped.
    /// </summary>
    public class BridgeBehaviour : MonoBehaviour
    {
        internal BridgeServer Server;

        private void Update()
        {
            try { Server?.Poll(); }
            catch (Exception) { /* never let the pump kill the frame */ }
        }
    }
}
