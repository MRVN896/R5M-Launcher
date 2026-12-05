using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace R5M
{
    /// <summary>
    /// Ephemeral 127.0.0.1 first-party Spire-compatible loopback HTTP responder.
    /// Allows client_s30.dll [JOIN-AUTH] to join first-party R5M match servers
    /// (sv_onlineAuthEnable 0) over plain local HTTP without contacting Flowstate
    /// or persisting/logging any incoming credentials.
    /// </summary>
    internal static class LocalSpireShim
    {
        private const int MaxHeaderBytes = 32 * 1024;
        private const int MaxBodyBytes = 1024 * 1024;
        private const int SocketTimeoutMs = 5000;

        private const string NoticeJson = "{\"success\":true,\"contents\":\"R5M Private Match Notice\"}";
        private const string HostsJson = "{\"success\":true,\"servers\":[]}";
        private const string MintJson = "{\"success\":true,\"token\":\"r5m_local_session_payload.r5m_local_session_signature\"}";
        private const string NotFoundJson = "{\"success\":false,\"error\":\"not found\"}";

        private static readonly object Gate = new object();
        private static readonly byte[] ContinueBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");

        private static TcpListener listener;
        private static Thread acceptThread;
        private static int boundPort;
        private static volatile bool stopping;

        internal static bool IsRunning
        {
            get
            {
                lock (Gate)
                    return listener != null && !stopping && boundPort > 0;
            }
        }

        internal static int EnsureStarted()
        {
            lock (Gate)
            {
                if (listener != null && !stopping && boundPort > 0)
                    return boundPort;

                StopLocked();
                stopping = false;
                var tcp = new TcpListener(IPAddress.Loopback, 0);
                tcp.Start(32);
                int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                listener = tcp;
                boundPort = port;
                var thread = new Thread(delegate() { AcceptLoop(tcp); })
                {
                    IsBackground = true,
                    Name = "R5M.LocalSpireShim"
                };
                acceptThread = thread;
                thread.Start();
                return port;
            }
        }

        internal static void Stop()
        {
            lock (Gate)
            {
                StopLocked();
            }
        }

        private static void StopLocked()
        {
            stopping = true;
            TcpListener active = listener;
            listener = null;
            boundPort = 0;
            acceptThread = null;
            if (active != null)
            {
                try { active.Stop(); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
        }

        private static void AcceptLoop(TcpListener tcp)
        {
            while (!stopping)
            {
                TcpClient client;
                try
                {
                    client = tcp.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (stopping) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }

                ThreadPool.QueueUserWorkItem(HandleClient, client);
            }
        }

        private static void HandleClient(object state)
        {
            var client = (TcpClient)state;
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = SocketTimeoutMs;
                    client.SendTimeout = SocketTimeoutMs;
                    using (NetworkStream stream = client.GetStream())
                    {
                        ServeSingleRequest(stream);
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        }

        private static void ServeSingleRequest(NetworkStream stream)
        {
            byte[] buf = new byte[4096];
            int hdrEnd = -1;
            byte[] initialBytes;
            int totalRead = 0;

            using (var ms = new MemoryStream())
            {
                while (hdrEnd < 0 && totalRead < MaxHeaderBytes)
                {
                    int n = stream.Read(buf, 0, Math.Min(buf.Length, MaxHeaderBytes - totalRead));
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    totalRead += n;
                    byte[] raw = ms.GetBuffer();
                    hdrEnd = FindHeaderEnd(raw, totalRead);
                }
                if (hdrEnd < 0)
                {
                    WriteJson(stream, 400, "Bad Request", NotFoundJson);
                    return;
                }
                initialBytes = ms.ToArray();
            }

            string headerText = Encoding.ASCII.GetString(initialBytes, 0, hdrEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0)
            {
                WriteJson(stream, 400, "Bad Request", NotFoundJson);
                return;
            }

            string[] reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2)
            {
                WriteJson(stream, 400, "Bad Request", NotFoundJson);
                return;
            }

            string method = reqParts[0].Trim().ToUpperInvariant();
            string rawPath = reqParts[1].Trim();
            int queryIdx = rawPath.IndexOf('?');
            string path = queryIdx >= 0 ? rawPath.Substring(0, queryIdx) : rawPath;

            int contentLength = 0;
            bool expectContinue = false;
            bool isChunked = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                if (String.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int parsed;
                    if (Int32.TryParse(value, out parsed) && parsed > 0)
                        contentLength = Math.Min(parsed, MaxBodyBytes);
                }
                else if (String.Equals(name, "Expect", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                        expectContinue = true;
                }
                else if (String.Equals(name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                        isChunked = true;
                }
            }

            int alreadyHaveBody = initialBytes.Length - (hdrEnd + 4);
            if (alreadyHaveBody < 0) alreadyHaveBody = 0;

            if (expectContinue && (contentLength > alreadyHaveBody || isChunked))
            {
                stream.Write(ContinueBytes, 0, ContinueBytes.Length);
                stream.Flush();
            }

            // Drain incoming request body into a scratch buffer without storing or logging credentials.
            if (contentLength > alreadyHaveBody)
            {
                int remaining = contentLength - alreadyHaveBody;
                while (remaining > 0)
                {
                    int n = stream.Read(buf, 0, Math.Min(buf.Length, remaining));
                    if (n <= 0) break;
                    remaining -= n;
                }
            }
            else if (isChunked)
            {
                DrainChunkedBody(stream, initialBytes, hdrEnd + 4, alreadyHaveBody);
            }

            if (method == "GET" && String.Equals(path, "/spire/notice", StringComparison.Ordinal))
            {
                WriteJson(stream, 200, "OK", NoticeJson);
                return;
            }
            if (method == "GET" && String.Equals(path, "/spire/hosts", StringComparison.Ordinal))
            {
                WriteJson(stream, 200, "OK", HostsJson);
                return;
            }
            if (method == "POST" && String.Equals(path, "/spire/session/mint", StringComparison.Ordinal))
            {
                WriteJson(stream, 200, "OK", MintJson);
                return;
            }

            WriteJson(stream, 404, "Not Found", NotFoundJson);
        }

        private static void DrainChunkedBody(NetworkStream stream, byte[] initialBytes, int bodyOffset, int bodyLen)
        {
            byte[] tail = new byte[5];
            int tailLen = 0;
            for (int i = 0; i < bodyLen; i++)
            {
                PushTail(tail, ref tailLen, initialBytes[bodyOffset + i]);
                if (EndsWithZeroChunk(tail, tailLen)) return;
            }

            byte[] scratch = new byte[4096];
            int drained = bodyLen;
            while (drained < MaxBodyBytes)
            {
                int n = stream.Read(scratch, 0, Math.Min(scratch.Length, MaxBodyBytes - drained));
                if (n <= 0) break;
                drained += n;
                for (int i = 0; i < n; i++)
                {
                    PushTail(tail, ref tailLen, scratch[i]);
                    if (EndsWithZeroChunk(tail, tailLen)) return;
                }
            }
        }

        private static void PushTail(byte[] tail, ref int tailLen, byte b)
        {
            if (tailLen < tail.Length)
            {
                tail[tailLen++] = b;
            }
            else
            {
                Buffer.BlockCopy(tail, 1, tail, 0, tail.Length - 1);
                tail[tail.Length - 1] = b;
            }
        }

        private static bool EndsWithZeroChunk(byte[] tail, int tailLen)
        {
            return tailLen == 5 &&
                tail[0] == (byte)'0' &&
                tail[1] == (byte)'\r' &&
                tail[2] == (byte)'\n' &&
                tail[3] == (byte)'\r' &&
                tail[4] == (byte)'\n';
        }

        private static int FindHeaderEnd(byte[] data, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (data[i] == (byte)'\r' &&
                    data[i + 1] == (byte)'\n' &&
                    data[i + 2] == (byte)'\r' &&
                    data[i + 3] == (byte)'\n')
                    return i;
            }
            return -1;
        }

        private static void WriteJson(NetworkStream stream, int code, string reason, string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            string header = "HTTP/1.1 " + code.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + reason + "\r\n" +
                "Content-Type: application/json\r\n" +
                "Content-Length: " + body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }
    }
}
