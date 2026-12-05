using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace R5M
{
    internal sealed class P2pTelemetry
    {
        public string State;
        public int DownBps;
        public int UpBps;
        public int Peers;
        public int Seeds;
        public int UtpPeers;
        public int DhtNodes;
    }

    internal static class P2pEngine
    {
        private const string EngineResourceName = "R5M.P2pEngine";
        private const string EngineShaResourceName = "R5M.P2pEngineSha256";
        private static readonly object ExtractLock = new object();
        private static readonly object SeedLock = new object();

        private static Process seederProc;
        private static string seederKey;
        private static int seederPeers;
        private static int seederUpBps;
        private static long seederUploadedBytes;

        internal static bool IsAvailable
        {
            get
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                return asm.GetManifestResourceInfo(EngineResourceName) != null &&
                       asm.GetManifestResourceInfo(EngineShaResourceName) != null;
            }
        }

        internal static bool IsSeeding
        {
            get
            {
                lock (SeedLock)
                {
                    return seederProc != null && !seederProc.HasExited;
                }
            }
        }

        internal static void GetSeederStats(out bool active, out int peers, out int upBps, out long uploadedBytes)
        {
            lock (SeedLock)
            {
                active = seederProc != null && !seederProc.HasExited;
                peers = active ? seederPeers : 0;
                upBps = active ? seederUpBps : 0;
                uploadedBytes = active ? seederUploadedBytes : 0;
            }
        }

        private static string ResolveRuntimeBaseDirectory()
        {
            string overrideDir = Environment.GetEnvironmentVariable("R5M_LAUNCHER_SETTINGS_DIR");
            if (!String.IsNullOrWhiteSpace(overrideDir))
            {
                string trimmed = overrideDir.Trim();
                if (trimmed.Length >= 4 && ((trimmed[0] >= 'A' && trimmed[0] <= 'Z') || (trimmed[0] >= 'a' && trimmed[0] <= 'z')) &&
                    trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
                    return Path.GetFullPath(trimmed);
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "R5M", "Launcher");
        }

        internal static string EnsureExtracted()
        {
            if (!IsAvailable)
                throw new InvalidOperationException("当前启动器构建未内置 libtorrent P2P 引擎。");

            Assembly asm = Assembly.GetExecutingAssembly();
            string expectedSha;
            using (Stream shaStream = asm.GetManifestResourceStream(EngineShaResourceName))
            {
                if (shaStream == null)
                    throw new InvalidDataException("缺少内置 P2P 引擎校验摘要。");
                using (var reader = new StreamReader(shaStream, Encoding.ASCII))
                    expectedSha = reader.ReadToEnd().Trim().ToLowerInvariant();
            }
            if (expectedSha.Length != 64)
                throw new InvalidDataException("内置 P2P 引擎 SHA-256 格式无效。");

            lock (ExtractLock)
            {
                string runtimeDir = Path.Combine(ResolveRuntimeBaseDirectory(), "runtime", expectedSha.Substring(0, 16));
                Directory.CreateDirectory(runtimeDir);
                string exePath = Path.Combine(runtimeDir, "r5m_p2p.exe");
                if (File.Exists(exePath) && VerifyFileSha256(exePath, expectedSha))
                    return exePath;

                string tmp = Path.Combine(runtimeDir, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (Stream compressed = asm.GetManifestResourceStream(EngineResourceName))
                    {
                        if (compressed == null)
                            throw new InvalidDataException("缺少内置 P2P 引擎资源。");
                        using (var deflate = new DeflateStream(compressed, CompressionMode.Decompress))
                        using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            deflate.CopyTo(output);
                            output.Flush(true);
                        }
                    }
                    if (!VerifyFileSha256(tmp, expectedSha))
                        throw new InvalidDataException("解压后的 P2P 引擎 SHA-256 校验失败。");
                    if (File.Exists(exePath))
                    {
                        try { File.Replace(tmp, exePath, null); }
                        catch (IOException)
                        {
                            if (File.Exists(exePath) && VerifyFileSha256(exePath, expectedSha))
                                return exePath;
                            throw;
                        }
                    }
                    else
                    {
                        File.Move(tmp, exePath);
                    }
                }
                finally
                {
                    if (File.Exists(tmp))
                    {
                        try { File.Delete(tmp); }
                        catch (IOException) { }
                    }
                }
                if (!VerifyFileSha256(exePath, expectedSha))
                    throw new InvalidDataException("P2P 引擎最终 SHA-256 校验失败。");
                return exePath;
            }
        }

        internal static void Download(
            string torrentPath,
            string saveDir,
            string resumePath,
            string progressStatePath,
            P2pSpec spec,
            int uploadLimitKBps,
            CancellationToken token,
            Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            if (spec == null)
                throw new ArgumentNullException("spec");
            string engineExe = EnsureExtracted();
            Directory.CreateDirectory(saveDir);

            var args = new List<string>
            {
                "download",
                "--torrent", torrentPath,
                "--save-dir", saveDir,
                "--resume-file", resumePath,
                "--expected-infohash", spec.InfoHash
            };
            if (uploadLimitKBps > 0)
            {
                args.Add("--up-limit-kbs");
                args.Add(uploadLimitKBps.ToString(CultureInfo.InvariantCulture));
            }
            if (spec.Trackers != null)
            {
                foreach (string tr in spec.Trackers)
                {
                    args.Add("--tracker");
                    args.Add(tr);
                }
            }
            if (spec.WebSeeds != null)
            {
                foreach (string ws in spec.WebSeeds)
                {
                    args.Add("--webseed");
                    args.Add(ws);
                }
            }
            if (spec.Peers != null)
            {
                foreach (string peer in spec.Peers)
                {
                    args.Add("--peer");
                    args.Add(peer);
                }
            }
            string noDhtEnv = Environment.GetEnvironmentVariable("R5M_P2P_NO_DHT");
            if (noDhtEnv == "1")
                args.Add("--no-dht");
            string downCapEnv = Environment.GetEnvironmentVariable("R5M_P2P_TEST_DOWN_LIMIT_KBS");
            int downCap;
            if (!String.IsNullOrWhiteSpace(downCapEnv) &&
                Int32.TryParse(downCapEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out downCap) &&
                downCap > 0)
            {
                args.Add("--down-limit-kbs");
                args.Add(downCap.ToString(CultureInfo.InvariantCulture));
            }

            var psi = new ProcessStartInfo
            {
                FileName = engineExe,
                Arguments = JoinArguments(args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            string stderrText = String.Empty;
            string lastError = null;
            bool completed = false;
            long lastSavedDone = -1;
            long lastDone = 0;
            long lastTotal = 0;
            var saveClock = Stopwatch.StartNew();
            var serializer = new JavaScriptSerializer { MaxJsonLength = 65536 };

            using (var proc = new Process { StartInfo = psi })
            {
                var stderrBuf = new StringBuilder();
                proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (!String.IsNullOrEmpty(e.Data))
                    {
                        lock (stderrBuf)
                        {
                            if (stderrBuf.Length < 4096)
                                stderrBuf.AppendLine(e.Data);
                        }
                    }
                };
                if (!proc.Start())
                    throw new IOException("无法启动内置 libtorrent P2P 引擎。");
                proc.BeginErrorReadLine();

                using (token.Register(delegate
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.StandardInput.WriteLine("pause");
                            proc.StandardInput.Flush();
                        }
                    }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }
                }))
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
                        if (String.IsNullOrWhiteSpace(line) || line[0] != '{')
                            continue;
                        IDictionary<string, object> obj = null;
                        try { obj = serializer.DeserializeObject(line) as IDictionary<string, object>; }
                        catch (ArgumentException) { continue; }
                        catch (InvalidOperationException) { continue; }
                        if (obj == null) continue;

                        string type = ReadStringProp(obj, "type");
                        if (type == "progress")
                        {
                            long done = ReadLongProp(obj, "done_bytes");
                            long total = ReadLongProp(obj, "total_bytes");
                            int downBps = (int)ReadLongProp(obj, "down_bps");
                            int upBps = (int)ReadLongProp(obj, "up_bps");
                            int peers = (int)ReadLongProp(obj, "peers");
                            int seeds = (int)ReadLongProp(obj, "seeds");
                            int utp = (int)ReadLongProp(obj, "utp_peers");
                            int dht = (int)ReadLongProp(obj, "dht_nodes");
                            string state = ReadStringProp(obj, "state");
                            lastDone = done;
                            lastTotal = total;

                            if (progress != null)
                            {
                                string msg = String.Format(CultureInfo.InvariantCulture,
                                    "P2P|down={0}|up={1}|peers={2}|seeds={3}|utp={4}|dht={5}|state={6}",
                                    downBps, upBps, peers, seeds, utp, dht, state);
                                progress(msg, done, total);
                            }

                            if (!String.IsNullOrEmpty(progressStatePath) && done > 0 &&
                                (done != lastSavedDone && saveClock.ElapsedMilliseconds >= 1000))
                            {
                                WriteSavedProgress(progressStatePath, spec.InfoHash, done, total);
                                lastSavedDone = done;
                                saveClock.Restart();
                            }
                        }
                        else if (type == "paused")
                        {
                            long done = ReadLongProp(obj, "done_bytes");
                            long total = ReadLongProp(obj, "total_bytes");
                            lastDone = done;
                            lastTotal = total;
                            if (!String.IsNullOrEmpty(progressStatePath) && done > 0)
                                WriteSavedProgress(progressStatePath, spec.InfoHash, done, total);
                        }
                        else if (type == "completed")
                        {
                            completed = true;
                            long done = ReadLongProp(obj, "done_bytes");
                            long total = ReadLongProp(obj, "total_bytes");
                            lastDone = done;
                            lastTotal = total;
                            if (progress != null)
                                progress("P2P|down=0|up=0|peers=0|seeds=0|utp=0|dht=0|state=verifying", done, total);
                        }
                        else if (type == "error")
                        {
                            lastError = ReadStringProp(obj, "message");
                        }
                    }

                    if (!proc.WaitForExit(6000))
                    {
                        try { proc.Kill(); }
                        catch (InvalidOperationException) { }
                        proc.WaitForExit(2000);
                    }
                    lock (stderrBuf) stderrText = stderrBuf.ToString().Trim();
                }

                if (token.IsCancellationRequested)
                {
                    if (!String.IsNullOrEmpty(progressStatePath) && lastDone > 0)
                        WriteSavedProgress(progressStatePath, spec.InfoHash, lastDone, lastTotal);
                    token.ThrowIfCancellationRequested();
                }

                if (!completed || proc.ExitCode != 0)
                {
                    string reason = !String.IsNullOrEmpty(lastError) ? lastError :
                                    (!String.IsNullOrEmpty(stderrText) ? stderrText :
                                     ("P2P 引擎非正常退出（exit " + proc.ExitCode.ToString(CultureInfo.InvariantCulture) + "）"));
                    throw new IOException("P2P 下载失败：" + reason);
                }
            }
        }

        internal static void StartBackgroundSeeding(string torrentPath, string saveDir, int uploadLimitKBps, IEnumerable<string> trackers)
        {
            if (!IsAvailable || String.IsNullOrWhiteSpace(torrentPath) || String.IsNullOrWhiteSpace(saveDir) ||
                !File.Exists(torrentPath) || !Directory.Exists(saveDir))
                return;

            string key = torrentPath + "|" + saveDir + "|" + uploadLimitKBps.ToString(CultureInfo.InvariantCulture);
            lock (SeedLock)
            {
                if (seederProc != null && !seederProc.HasExited && seederKey == key)
                    return;
            }
            StopBackgroundSeeding();

            string engineExe;
            try { engineExe = EnsureExtracted(); }
            catch (Exception) { return; }

            var args = new List<string>
            {
                "seed",
                "--torrent", torrentPath,
                "--save-dir", saveDir,
                "--listen-port", "0"
            };
            if (uploadLimitKBps > 0)
            {
                args.Add("--up-limit-kbs");
                args.Add(uploadLimitKBps.ToString(CultureInfo.InvariantCulture));
            }
            if (trackers != null)
            {
                foreach (string tr in trackers)
                {
                    if (!String.IsNullOrWhiteSpace(tr))
                    {
                        args.Add("--tracker");
                        args.Add(tr.Trim());
                    }
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = engineExe,
                Arguments = JoinArguments(args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            lock (SeedLock)
            {
                try
                {
                    var proc = new Process { StartInfo = psi };
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 32768 };
                    proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (String.IsNullOrWhiteSpace(e.Data) || e.Data[0] != '{') return;
                        try
                        {
                            var obj = serializer.DeserializeObject(e.Data) as IDictionary<string, object>;
                            if (obj != null && ReadStringProp(obj, "type") == "seeding")
                            {
                                lock (SeedLock)
                                {
                                    seederPeers = (int)ReadLongProp(obj, "peers");
                                    seederUpBps = (int)ReadLongProp(obj, "up_bps");
                                    seederUploadedBytes = ReadLongProp(obj, "total_uploaded");
                                }
                            }
                        }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                    };
                    proc.ErrorDataReceived += delegate { };
                    if (proc.Start())
                    {
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                        seederProc = proc;
                        seederKey = key;
                        seederPeers = 0;
                        seederUpBps = 0;
                        seederUploadedBytes = 0;
                    }
                    else
                    {
                        proc.Dispose();
                    }
                }
                catch (Exception)
                {
                    seederProc = null;
                    seederKey = null;
                }
            }
        }

        internal static void StopBackgroundSeeding()
        {
            Process proc;
            lock (SeedLock)
            {
                proc = seederProc;
                seederProc = null;
                seederKey = null;
                seederPeers = 0;
                seederUpBps = 0;
                seederUploadedBytes = 0;
            }
            if (proc == null) return;
            try
            {
                if (!proc.HasExited)
                {
                    try
                    {
                        proc.StandardInput.WriteLine("stop");
                        proc.StandardInput.Flush();
                        proc.StandardInput.Close();
                    }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }
                    if (!proc.WaitForExit(2000))
                    {
                        try { proc.Kill(); }
                        catch (InvalidOperationException) { }
                        proc.WaitForExit(1000);
                    }
                }
            }
            catch (InvalidOperationException) { }
            finally
            {
                proc.Dispose();
            }
        }

        internal static long ReadSavedProgress(string progressStatePath, string fastResumePath, string expectedInfoHash, long maxTotal)
        {
            if (String.IsNullOrEmpty(progressStatePath) || !File.Exists(progressStatePath))
                return 0;
            string stageDir = Path.GetDirectoryName(progressStatePath);
            string p2pDir = !String.IsNullOrEmpty(stageDir) ? Path.Combine(stageDir, "p2p") : null;
            bool hasP2pData = (!String.IsNullOrEmpty(fastResumePath) && File.Exists(fastResumePath)) ||
                (!String.IsNullOrEmpty(p2pDir) && Directory.Exists(p2pDir));
            if (!hasP2pData)
                return 0;
            try
            {
                string raw = File.ReadAllText(progressStatePath, Encoding.UTF8);
                var obj = new JavaScriptSerializer { MaxJsonLength = 8192 }.DeserializeObject(raw) as IDictionary<string, object>;
                if (obj == null) return 0;
                string ih = ReadStringProp(obj, "infohash");
                if (!String.Equals(ih, expectedInfoHash, StringComparison.OrdinalIgnoreCase))
                    return 0;
                long done = ReadLongProp(obj, "done");
                return Math.Max(0L, Math.Min(maxTotal, done));
            }
            catch (IOException) { return 0; }
            catch (ArgumentException) { return 0; }
            catch (InvalidOperationException) { return 0; }
        }

        internal static void WriteSavedProgress(string path, string infoHash, long done, long total)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string payload = String.Format(CultureInfo.InvariantCulture,
                    "{{\"infohash\":\"{0}\",\"done\":{1},\"total\":{2}}}",
                    infoHash ?? String.Empty, done, total);
                string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(tmp, payload, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static bool TryParseTelemetryMessage(string raw, out P2pTelemetry telemetry)
        {
            telemetry = null;
            if (String.IsNullOrEmpty(raw) || !raw.StartsWith("P2P|", StringComparison.Ordinal))
                return false;
            var t = new P2pTelemetry { State = "downloading" };
            string[] parts = raw.Split('|');
            for (int i = 1; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq);
                string v = parts[i].Substring(eq + 1);
                int iv;
                if (k == "down" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.DownBps = iv;
                else if (k == "up" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.UpBps = iv;
                else if (k == "peers" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.Peers = iv;
                else if (k == "seeds" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.Seeds = iv;
                else if (k == "utp" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.UtpPeers = iv;
                else if (k == "dht" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.DhtNodes = iv;
                else if (k == "state") t.State = v;
            }
            telemetry = t;
            return true;
        }

        private static bool VerifyFileSha256(string path, string expectedLowerHex)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sha = SHA256.Create())
                {
                    string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    return String.Equals(actual, expectedLowerHex, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string ReadStringProp(IDictionary<string, object> obj, string key)
        {
            object val;
            return obj.TryGetValue(key, out val) ? (val as string ?? String.Empty) : String.Empty;
        }

        private static long ReadLongProp(IDictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val) || val == null) return 0;
            if (val is int) return (int)val;
            if (val is long) return (long)val;
            if (val is double) return (long)(double)val;
            if (val is decimal) return (long)(decimal)val;
            return 0;
        }

        private static string JoinArguments(List<string> args)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(QuoteArgument(args[i]));
            }
            return sb.ToString();
        }

        private static string QuoteArgument(string arg)
        {
            if (String.IsNullOrEmpty(arg)) return "\"\"";
            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '"') { needsQuotes = true; break; }
            }
            if (!needsQuotes) return arg;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\') { backslashes++; }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
