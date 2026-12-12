using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using BepInEx.Logging;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Minimal HTTP/1.1 server bound to 127.0.0.1. Each connection gets a thread that parses one request,
    /// queues it for the Unity main thread, waits for the reply and writes it back.
    ///   POST /rpc   body {"cmd": "...", "args": {...}, "timeoutSec": n}
    ///   GET  /ping  quick liveness check that does not touch the main thread
    /// </summary>
    internal sealed class ControlServer
    {
        internal sealed class PendingRequest
        {
            public string Cmd;
            public Dictionary<string, object> Args;
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public string ResponseJson;
            public volatile bool Abandoned;

            public void Complete(string json)
            {
                ResponseJson = json;
                Done.Set();
            }
        }

        private const int MaxBodyBytes = 4 * 1024 * 1024;
        private readonly int _port;
        private readonly ManualLogSource _log;
        private readonly Queue<PendingRequest> _queue = new Queue<PendingRequest>();
        private readonly object _queueLock = new object();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        public ControlServer(int port, ManualLogSource log)
        {
            _port = port;
            _log = log;
        }

        public void Start()
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "VCHarness.Accept" };
            _acceptThread.Start();
            _log.LogInfo("Control server listening on http://127.0.0.1:" + _port + "/rpc");
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
        }

        /// <summary>Main thread: take the next queued request, if any.</summary>
        public PendingRequest Dequeue()
        {
            lock (_queueLock)
                return _queue.Count > 0 ? _queue.Dequeue() : null;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (!_running) return; continue; }
                var t = new Thread(() => HandleClient(client)) { IsBackground = true, Name = "VCHarness.Conn" };
                t.Start();
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    NetworkStream stream = client.GetStream();
                    string method, path, body;
                    if (!ReadRequest(stream, out method, out path, out body))
                    {
                        WriteResponse(stream, 400, Error("bad request"));
                        return;
                    }

                    if (method == "GET" && path.StartsWith("/ping"))
                    {
                        WriteResponse(stream, 200, "{\"ok\":true,\"result\":\"pong\"}");
                        return;
                    }
                    if (method != "POST" || !path.StartsWith("/rpc"))
                    {
                        WriteResponse(stream, 404, Error("use POST /rpc"));
                        return;
                    }

                    Dictionary<string, object> req;
                    try { req = MiniJson.Parse(body) as Dictionary<string, object>; }
                    catch (Exception e) { WriteResponse(stream, 400, Error("invalid JSON: " + e.Message)); return; }
                    if (req == null || !req.ContainsKey("cmd")) { WriteResponse(stream, 400, Error("missing 'cmd'")); return; }

                    var pending = new PendingRequest
                    {
                        Cmd = Convert.ToString(req["cmd"]),
                        Args = req.ContainsKey("args") ? req["args"] as Dictionary<string, object> : null,
                    };
                    double timeoutSec = 60;
                    if (req.ContainsKey("timeoutSec") && req["timeoutSec"] != null) timeoutSec = Convert.ToDouble(req["timeoutSec"]);

                    lock (_queueLock) _queue.Enqueue(pending);
                    if (!pending.Done.WaitOne(TimeSpan.FromSeconds(timeoutSec)))
                    {
                        pending.Abandoned = true;
                        WriteResponse(stream, 504, Error("timed out after " + timeoutSec + "s waiting for the main thread (game frozen, loading, or command still running)"));
                        return;
                    }
                    WriteResponse(stream, 200, pending.ResponseJson);
                }
                catch (Exception e)
                {
                    _log.LogWarning("Control connection failed: " + e.Message);
                }
            }
        }

        private static string Error(string message) =>
            MiniJson.Write(new Dictionary<string, object> { { "ok", false }, { "error", message } });

        private static bool ReadRequest(Stream s, out string method, out string path, out string body)
        {
            method = path = body = null;
            var header = new StringBuilder();
            int b, last4 = 0;
            while ((b = s.ReadByte()) >= 0)
            {
                header.Append((char)b);
                last4 = (last4 << 8) | b;
                if (last4 == 0x0D0A0D0A) break;
                if (header.Length > 16384) return false;
            }
            if (b < 0) return false;

            string[] lines = header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return false;
            method = first[0].ToUpperInvariant();
            path = first[1];

            int length = 0;
            foreach (string line in lines)
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.Substring(colon + 1).Trim(), out length);
            }
            if (length < 0 || length > MaxBodyBytes) return false;

            var buf = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = s.Read(buf, read, length - read);
                if (n <= 0) return false;
                read += n;
            }
            body = Encoding.UTF8.GetString(buf);
            return true;
        }

        private static void WriteResponse(Stream s, int status, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json ?? "null");
            string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : status == 504 ? "Gateway Timeout" : "Bad Request";
            string head = "HTTP/1.1 " + status + " " + reason + "\r\n"
                + "Content-Type: application/json; charset=utf-8\r\n"
                + "Content-Length: " + payload.Length + "\r\n"
                + "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(payload, 0, payload.Length);
            s.Flush();
        }
    }
}
