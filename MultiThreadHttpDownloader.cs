using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace R5M
{
    internal sealed class MirrorFallbackToP2pException : Exception
    {
        internal MirrorFallbackToP2pException(string reason) : base(reason) { }
    }

    internal sealed class MirrorEntry
    {
        public string Id;
        public string Name;
        public string BaseUrl;
        public bool BypassProxy;
        public int MaxThreads;
        public int Weight;
    }

    internal sealed class MirrorManifest
    {
        public string Tier;
        public string Version;
        public string DefaultMode;
        public int Threads;
        public int ChunkMb;
        public int FallbackP2pBelowKBps;
        public List<MirrorEntry> Mirrors;
    }

    internal sealed class MtHttpTelemetry
    {
        public int DownBps;
        public int Threads;
        public string MirrorName;
    }

    internal static class MultiThreadHttpDownloader
    {
        private const int BufferSize = 256 * 1024;
        private const long MinChunkedFileBytes = 8L * 1024 * 1024;
        private static readonly Regex IdRx = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

        internal static MirrorManifest TryFetchManifest(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] rawManifest, rawSig;
            IDictionary<string, object> parsed;
            if (!Feed.TryReadSignedSidecar(source, "mirrors.json", publicKeyXml, token, out rawManifest, out rawSig, out parsed))
                return null;

            long schema = ReadLong(parsed, "schema");
            if (schema != 1)
                throw new InvalidDataException("不支持的镜像分流清单 schema。");

            string tier = ReadStr(parsed, "tier").Trim();
            string version = ReadStr(parsed, "version").Trim();
            string defaultMode = parsed.ContainsKey("default_mode") && parsed["default_mode"] is string
                ? ((string)parsed["default_mode"]).Trim().ToLowerInvariant()
                : "auto";
            if (defaultMode != "auto" && defaultMode != "http" && defaultMode != "p2p")
                defaultMode = "auto";

            int threads = (int)Clamp(ReadOptionalLong(parsed, "threads", 6), 1, 12);
            int chunkMb = (int)Clamp(ReadOptionalLong(parsed, "chunk_mb", 4), 1, 16);
            int fallbackKbs = (int)Clamp(ReadOptionalLong(parsed, "fallback_p2p_below_kbs", 3072), 0, 51200);

            object rawMirrorsObj;
            if (!parsed.TryGetValue("mirrors", out rawMirrorsObj) || !(rawMirrorsObj is object[]))
                throw new InvalidDataException("镜像分流清单缺少 mirrors 数组。");
            var rawMirrors = (object[])rawMirrorsObj;
            if (rawMirrors.Length == 0 || rawMirrors.Length > 8)
                throw new InvalidDataException("镜像分流节点数量无效。");

            var mirrors = new List<MirrorEntry>(rawMirrors.Length);
            foreach (object item in rawMirrors)
            {
                var rec = item as IDictionary<string, object>;
                if (rec == null) throw new InvalidDataException("镜像节点对象格式无效。");
                string id = ReadStr(rec, "id").Trim();
                if (!IdRx.IsMatch(id)) throw new InvalidDataException("镜像节点 id 无效：" + id);
                string name = ReadStr(rec, "name").Trim();
                if (name.Length == 0 || name.Length > 64) name = id;
                string baseUrl = ReadStr(rec, "base_url").Trim();
                Uri uri;
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                    uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                    throw new InvalidDataException("镜像节点 URL 无效：" + baseUrl);
                if (!baseUrl.EndsWith("/", StringComparison.Ordinal)) baseUrl += "/";
                bool bypassProxy = rec.ContainsKey("bypass_proxy") && rec["bypass_proxy"] is bool && (bool)rec["bypass_proxy"];
                int maxThreads = (int)Clamp(ReadOptionalLong(rec, "max_threads", threads), 1, 12);
                int weight = (int)Clamp(ReadOptionalLong(rec, "weight", 100), 1, 1000);
                mirrors.Add(new MirrorEntry
                {
                    Id = id,
                    Name = name,
                    BaseUrl = baseUrl,
                    BypassProxy = bypassProxy,
                    MaxThreads = maxThreads,
                    Weight = weight
                });
            }

            return new MirrorManifest
            {
                Tier = tier,
                Version = version,
                DefaultMode = defaultMode,
                Threads = threads,
                ChunkMb = chunkMb,
                FallbackP2pBelowKBps = fallbackKbs,
                Mirrors = mirrors
            };
        }

        internal static bool TryParseTelemetryMessage(string raw, out MtHttpTelemetry telemetry)
        {
            telemetry = null;
            if (String.IsNullOrEmpty(raw) || !raw.StartsWith("MTHTTP|", StringComparison.Ordinal))
                return false;
            var t = new MtHttpTelemetry { MirrorName = "下载节点" };
            string[] parts = raw.Split('|');
            for (int i = 1; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq);
                string v = parts[i].Substring(eq + 1);
                int iv;
                if (k == "down" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.DownBps = iv;
                else if (k == "threads" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) t.Threads = iv;
                else if (k == "mirror" && !String.IsNullOrWhiteSpace(v)) t.MirrorName = v;
            }
            telemetry = t;
            return true;
        }

        internal static string BitmapPathFor(string partPath)
        {
            return partPath + ".r5mchunks";
        }

        internal static long ReadResumedBytes(string partPath, long expectedSize, string expectedSha256)
        {
            string bmpPath = BitmapPathFor(partPath);
            if (!File.Exists(partPath) || !File.Exists(bmpPath)) return -1;
            try
            {
                if (new FileInfo(partPath).Length != expectedSize) return -1;
                string[] lines = File.ReadAllLines(bmpPath, Encoding.ASCII);
                if (lines.Length < 2) return -1;
                string[] hdr = lines[0].Trim().Split(' ');
                long hdrSize, chunkSize;
                if (hdr.Length != 3 ||
                    !String.Equals(hdr[0], expectedSha256, StringComparison.OrdinalIgnoreCase) ||
                    !Int64.TryParse(hdr[1], NumberStyles.None, CultureInfo.InvariantCulture, out hdrSize) ||
                    !Int64.TryParse(hdr[2], NumberStyles.None, CultureInfo.InvariantCulture, out chunkSize) ||
                    hdrSize != expectedSize || chunkSize <= 0)
                    return -1;
                string bits = lines[1].Trim();
                int expectedChunks = (int)((expectedSize + chunkSize - 1) / chunkSize);
                if (bits.Length != expectedChunks) return -1;
                long done = 0;
                for (int i = 0; i < bits.Length; i++)
                {
                    if (bits[i] == '1')
                    {
                        long len = Math.Min(chunkSize, expectedSize - (long)i * chunkSize);
                        done += len;
                    }
                }
                return done;
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
        }

        internal static void DownloadFile(
            MirrorManifest manifest,
            Payload file,
            string partPath,
            long globalBaseBytes,
            long globalTotalBytes,
            bool allowP2pFallback,
            CancellationToken token,
            Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            ConfigureServicePoints(manifest);

            long chunkSize = (long)manifest.ChunkMb * 1024L * 1024L;
            if (file.Size < MinChunkedFileBytes)
            {
                DownloadSingleFile(manifest, file, partPath, globalBaseBytes, globalTotalBytes, allowP2pFallback, token, progress);
                return;
            }

            string bmpPath = BitmapPathFor(partPath);
            int chunkCount = (int)((file.Size + chunkSize - 1) / chunkSize);
            char[] bitmap = LoadOrResetBitmap(partPath, bmpPath, file.Size, file.Sha256, chunkSize, chunkCount);

            var pending = new ConcurrentQueue<int>();
            long alreadyDone = 0;
            for (int i = 0; i < chunkCount; i++)
            {
                if (bitmap[i] == '1')
                {
                    alreadyDone += Math.Min(chunkSize, file.Size - (long)i * chunkSize);
                }
                else
                {
                    pending.Enqueue(i);
                }
            }

            if (pending.IsEmpty)
            {
                if (VerifySha256(partPath, file.Size, file.Sha256, token))
                {
                    TryDelete(bmpPath);
                    ReportMt(progress, 0, manifest.Threads, PrimaryMirrorName(manifest), globalBaseBytes + file.Size, globalTotalBytes);
                    return;
                }
                // Bitmap claimed complete but hash mismatch -> wipe & re-download cleanly
                for (int i = 0; i < chunkCount; i++) bitmap[i] = '0';
                pending = new ConcurrentQueue<int>();
                for (int i = 0; i < chunkCount; i++) pending.Enqueue(i);
                alreadyDone = 0;
                SaveBitmapAtomic(bmpPath, file.Sha256, file.Size, chunkSize, bitmap);
            }

            int workerCount = Math.Min(manifest.Threads, Math.Max(1, pending.Count));
            int capThreads = 0;
            foreach (MirrorEntry m in manifest.Mirrors) capThreads += m.MaxThreads;
            workerCount = Math.Min(workerCount, Math.Max(1, capThreads));

            long downloadedInFlight = alreadyDone;
            long sessionBytes = 0;
            int congestionHits = 0;
            int fatalErrors = 0;
            int chunksSinceSave = 0;
            object writeLock = new object();
            object bmpLock = new object();
            string mirrorLabel = PrimaryMirrorName(manifest);

            using (var internalCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var fileStream = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, BufferSize))
            {
                if (fileStream.Length != file.Size)
                    fileStream.SetLength(file.Size);

                var clock = Stopwatch.StartNew();
                long rollingBytes = 0;
                double currentBps = 0;
                int lowSpeedTicks = 0;
                string fallbackReason = null;
                Exception fatalEx = null;

                var mirrorPool = BuildWeightedPool(manifest.Mirrors);
                int mirrorCursor = 0;

                // Telemetry & congestion watchdog thread
                var stopReporter = new ManualResetEventSlim(false);
                Task reporterTask = Task.Run(delegate
                {
                    long prevBytes = 0;
                    long prevMs = 0;
                    while (!stopReporter.Wait(300))
                    {
                        if (internalCts.IsCancellationRequested) break;
                        long curMs = clock.ElapsedMilliseconds;
                        long curSession = Interlocked.Read(ref sessionBytes);
                        long dtMs = curMs - prevMs;
                        if (dtMs >= 500)
                        {
                            double inst = (curSession - prevBytes) * 1000.0 / dtMs;
                            currentBps = currentBps <= 0 ? inst : (currentBps * 0.55 + inst * 0.45);
                            Interlocked.Exchange(ref rollingBytes, (long)currentBps);
                            prevBytes = curSession;
                            prevMs = curMs;

                            long curDone = Math.Min(file.Size, Interlocked.Read(ref downloadedInFlight));
                            ReportMt(progress, (int)Math.Min(Int32.MaxValue, (long)currentBps), workerCount,
                                mirrorLabel, globalBaseBytes + curDone, globalTotalBytes);

                            if (allowP2pFallback && manifest.FallbackP2pBelowKBps > 0 && curMs >= 16000)
                            {
                                if (currentBps < (double)manifest.FallbackP2pBelowKBps * 1024.0)
                                {
                                    lowSpeedTicks++;
                                    if (lowSpeedTicks >= 20) // ~10s sustained congestion
                                    {
                                        fallbackReason = "正在切换至 P2P 下载…";
                                        internalCts.Cancel();
                                        break;
                                    }
                                }
                                else
                                {
                                    lowSpeedTicks = 0;
                                }
                            }
                        }
                    }
                });

                Task[] workers = new Task[workerCount];
                for (int w = 0; w < workerCount; w++)
                {
                    int workerId = w;
                    workers[w] = Task.Run(delegate
                    {
                        int connGen = 0;
                        byte[] buf = new byte[BufferSize];
                        while (!internalCts.IsCancellationRequested)
                        {
                            int chunkIdx;
                            if (!pending.TryDequeue(out chunkIdx)) break;

                            long offset = (long)chunkIdx * chunkSize;
                            long expectedLen = Math.Min(chunkSize, file.Size - offset);
                            long chunkGot = 0;
                            int mIdx = (Interlocked.Increment(ref mirrorCursor) & 0x7fffffff) % mirrorPool.Count;
                            MirrorEntry mirror = mirrorPool[mIdx];
                            Uri reqUri = BuildFileUri(mirror.BaseUrl, file.Path);
                            var chunkClock = Stopwatch.StartNew();

                            try
                            {
                                HttpWebRequest req = CreateMirrorRequest(reqUri, mirror, offset, offset + expectedLen - 1,
                                    "r5m_w" + workerId.ToString(CultureInfo.InvariantCulture) + "_" + connGen.ToString(CultureInfo.InvariantCulture));
                                using (internalCts.Token.Register(req.Abort))
                                using (var resp = (HttpWebResponse)req.GetResponse())
                                {
                                    if (resp.StatusCode != HttpStatusCode.PartialContent &&
                                        !(offset == 0 && expectedLen == file.Size && resp.StatusCode == HttpStatusCode.OK))
                                        throw new IOException("HTTP " + (int)resp.StatusCode);

                                    using (Stream net = resp.GetResponseStream())
                                    {
                                        while (chunkGot < expectedLen)
                                        {
                                            internalCts.Token.ThrowIfCancellationRequested();
                                            int want = (int)Math.Min(buf.Length, expectedLen - chunkGot);
                                            int n = net.Read(buf, 0, want);
                                            if (n == 0)
                                                throw new EndOfStreamException("Chunk EOF at " + chunkGot);

                                            lock (writeLock)
                                            {
                                                fileStream.Position = offset + chunkGot;
                                                fileStream.Write(buf, 0, n);
                                            }
                                            chunkGot += n;
                                            Interlocked.Add(ref downloadedInFlight, n);
                                            Interlocked.Add(ref sessionBytes, n);

                                            // ECMP slow-socket recycling: if THIS TCP flow stalls below 350 KB/s after 4s
                                            // while aggregate speed is healthy (> 2 MB/s), drop this socket & open a fresh TCP 5-tuple!
                                            long cMs = chunkClock.ElapsedMilliseconds;
                                            if (cMs >= 4000)
                                            {
                                                double chunkRate = chunkGot * 1000.0 / cMs;
                                                long aggRate = Interlocked.Read(ref rollingBytes);
                                                if (chunkRate < 350.0 * 1024.0 && aggRate > 2.0 * 1024.0 * 1024.0)
                                                {
                                                    connGen++;
                                                    req.Abort();
                                                    throw new TimeoutException("Recycling slow ECMP flow");
                                                }
                                            }
                                        }
                                    }
                                }

                                bool flushBmp = false;
                                lock (bmpLock)
                                {
                                    bitmap[chunkIdx] = '1';
                                    chunksSinceSave++;
                                    if (chunksSinceSave >= 4)
                                    {
                                        chunksSinceSave = 0;
                                        flushBmp = true;
                                    }
                                }
                                if (flushBmp)
                                {
                                    lock (bmpLock)
                                        SaveBitmapAtomic(bmpPath, file.Sha256, file.Size, chunkSize, bitmap);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                if (chunkGot > 0) Interlocked.Add(ref downloadedInFlight, -chunkGot);
                                pending.Enqueue(chunkIdx);
                                break;
                            }
                            catch (Exception ex)
                            {
                                if (chunkGot > 0) Interlocked.Add(ref downloadedInFlight, -chunkGot);
                                pending.Enqueue(chunkIdx);
                                connGen++;

                                int status = ExtractHttpStatus(ex);
                                if (status == 429 || status == 503)
                                {
                                    int hits = Interlocked.Increment(ref congestionHits);
                                    if (allowP2pFallback && hits >= 6)
                                    {
                                        fallbackReason = "正在切换至 P2P 下载…";
                                        internalCts.Cancel();
                                        break;
                                    }
                                    Thread.Sleep(400);
                                }
                                else if (!(ex is TimeoutException))
                                {
                                    int errs = Interlocked.Increment(ref fatalErrors);
                                    if (errs >= 18)
                                    {
                                        if (allowP2pFallback)
                                        {
                                            fallbackReason = "正在切换至 P2P 下载…";
                                            internalCts.Cancel();
                                            break;
                                        }
                                        fatalEx = ex;
                                        internalCts.Cancel();
                                        break;
                                    }
                                    Thread.Sleep(250);
                                }
                            }
                        }
                    });
                }

                try { Task.WaitAll(workers); }
                catch (AggregateException) { }
                stopReporter.Set();
                try { reporterTask.Wait(1500); }
                catch (Exception) { }

                fileStream.Flush(true);
                lock (bmpLock)
                    SaveBitmapAtomic(bmpPath, file.Sha256, file.Size, chunkSize, bitmap);

                if (token.IsCancellationRequested)
                    token.ThrowIfCancellationRequested();
                if (fallbackReason != null)
                    throw new MirrorFallbackToP2pException(fallbackReason);
                if (fatalEx != null)
                    throw new IOException("多线程下载失败（" + file.Path + "）：" + fatalEx.Message, fatalEx);
            }

            if (!VerifySha256(partPath, file.Size, file.Sha256, token))
            {
                TryDelete(bmpPath);
                TryDelete(partPath);
                throw new InvalidDataException("多线程下载文件 SHA-256 校验未通过：" + file.Path);
            }
            TryDelete(bmpPath);
            ReportMt(progress, 0, workerCount, mirrorLabel, globalBaseBytes + file.Size, globalTotalBytes);
        }

        internal static void DownloadHotfixChunked(
            List<Feed.HotfixRoute> routes,
            string displayName,
            long expectedSize,
            string bitmapKey,
            string verifySha256OrNull,
            string partPath,
            int threads,
            int chunkMb,
            long slowThresholdBps,
            int slowDurationMs,
            CancellationToken token,
            Action<long, int, int, string> onProgress)
        {
            token.ThrowIfCancellationRequested();
            if (routes == null || routes.Count == 0)
                throw new InvalidOperationException("缺少可用的热更新下载线路。");
            if (expectedSize <= 0)
                throw new InvalidDataException("无效的多线程下载大小：" + displayName);

            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 32);
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
            foreach (Feed.HotfixRoute r in routes)
            {
                try
                {
                    ServicePoint sp = ServicePointManager.FindServicePoint(r.Uri);
                    sp.ConnectionLimit = Math.Max(sp.ConnectionLimit, 32);
                    sp.Expect100Continue = false;
                    sp.UseNagleAlgorithm = false;
                }
                catch (Exception) { }
            }

            long chunkSize = (long)Clamp(chunkMb, 1, 16) * 1024L * 1024L;
            string bmpPath = BitmapPathFor(partPath);
            int chunkCount = (int)((expectedSize + chunkSize - 1) / chunkSize);
            char[] bitmap = LoadOrResetBitmap(partPath, bmpPath, expectedSize, bitmapKey, chunkSize, chunkCount);

            var pending = new ConcurrentQueue<int>();
            long alreadyDone = 0;
            for (int i = 0; i < chunkCount; i++)
            {
                if (bitmap[i] == '1')
                    alreadyDone += Math.Min(chunkSize, expectedSize - (long)i * chunkSize);
                else
                    pending.Enqueue(i);
            }

            if (pending.IsEmpty)
            {
                if (verifySha256OrNull == null || VerifySha256(partPath, expectedSize, verifySha256OrNull, token))
                {
                    TryDelete(bmpPath);
                    if (onProgress != null) onProgress(expectedSize, 0, Math.Max(1, threads), routes[0].Label);
                    return;
                }
                for (int i = 0; i < chunkCount; i++) bitmap[i] = '0';
                pending = new ConcurrentQueue<int>();
                for (int i = 0; i < chunkCount; i++) pending.Enqueue(i);
                alreadyDone = 0;
                SaveBitmapAtomic(bmpPath, bitmapKey, expectedSize, chunkSize, bitmap);
            }

            long downloadedInFlight = alreadyDone;
            int chunksSinceSave = 0;
            int[] chunkRecycles = new int[chunkCount];
            object writeLock = new object();
            object bmpLock = new object();
            Exception lastRouteError = null;

            // Build route pass list; if routes[0] switches ONLY for slowness (not hard error) and
            // the fallback route proves even slower (e.g. 77 KB/s Cloudflare tunnel), bounce back once to routes[0].
            var routeSchedule = new List<int>(routes.Count + 1);
            for (int i = 0; i < routes.Count; i++) routeSchedule.Add(i);
            bool primarySwitchedForSlowness = false;
            long primaryObservedBps = 0;
            bool recoveryBounceAdded = false;

            using (var fileStream = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, BufferSize))
            {
                if (fileStream.Length != expectedSize)
                    fileStream.SetLength(expectedSize);

                for (int passIdx = 0; passIdx < routeSchedule.Count && !pending.IsEmpty; passIdx++)
                {
                    token.ThrowIfCancellationRequested();
                    int rIdx = routeSchedule[passIdx];
                    Feed.HotfixRoute route = routes[rIdx];
                    bool canBounceBack = (rIdx > 0 && primarySwitchedForSlowness && !recoveryBounceAdded);
                    bool hasFallback = (passIdx + 1 < routeSchedule.Count) || canBounceBack;
                    int workerCount = (int)Clamp(threads, 1, 6);
                    workerCount = Math.Min(workerCount, Math.Max(1, pending.Count));

                    long routeSessionBytes = 0;
                    long rollingBps = 0;
                    int routeErrors = 0;
                    bool switchRoute = false;
                    bool switchWasSlow = false;
                    Exception fatalEx = null;

                    using (var routeCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        var routeClock = Stopwatch.StartNew();
                        double currentBps = 0;
                        long slowAccumMs = 0;
                        long activeSlowThreshold = slowThresholdBps;
                        int activeSlowDuration = slowDurationMs;
                        int activeWarmupMs = 5000;
                        if (rIdx > 0 && canBounceBack)
                        {
                            // Fallback route recovery: if fallback crawls (< 250 KB/s or slower than primary) for 8s,
                            // bounce back to primary (e.g. Guangzhou Direct) with fresh sockets instead of staying trapped!
                            activeSlowThreshold = Math.Max(250L * 1024L, (long)(primaryObservedBps * 0.85));
                            activeSlowDuration = 8000;
                            activeWarmupMs = 6000;
                        }
                        var stopReporter = new ManualResetEventSlim(false);
                        Task reporterTask = Task.Run(delegate
                        {
                            long prevBytes = 0;
                            long prevMs = 0;
                            while (!stopReporter.Wait(300))
                            {
                                if (routeCts.IsCancellationRequested) break;
                                long curMs = routeClock.ElapsedMilliseconds;
                                long curSession = Interlocked.Read(ref routeSessionBytes);
                                long dtMs = curMs - prevMs;
                                if (dtMs >= 500)
                                {
                                    double inst = (curSession - prevBytes) * 1000.0 / Math.Max(1L, dtMs);
                                    currentBps = currentBps <= 0 ? inst : (currentBps * 0.55 + inst * 0.45);
                                    Interlocked.Exchange(ref rollingBps, (long)currentBps);
                                    prevBytes = curSession;
                                    prevMs = curMs;

                                    long curDone = Math.Min(expectedSize, Math.Max(0L, Interlocked.Read(ref downloadedInFlight)));
                                    if (onProgress != null)
                                        onProgress(curDone, (int)Math.Min(Int32.MaxValue, Math.Max(0L, (long)currentBps)), workerCount, route.Label);

                                    if (hasFallback && activeSlowThreshold > 0 && activeSlowDuration > 0 && curMs >= activeWarmupMs)
                                    {
                                        if (currentBps < activeSlowThreshold)
                                        {
                                            slowAccumMs += dtMs;
                                            if (slowAccumMs >= activeSlowDuration)
                                            {
                                                switchRoute = true;
                                                switchWasSlow = true;
                                                routeCts.Cancel();
                                                break;
                                            }
                                        }
                                        else
                                        {
                                            slowAccumMs = 0;
                                        }
                                    }
                                }
                            }
                        });

                        var mirrorCompat = new MirrorEntry
                        {
                            Id = "hf_p" + passIdx.ToString(CultureInfo.InvariantCulture) + "_r" + rIdx.ToString(CultureInfo.InvariantCulture),
                            Name = route.Label,
                            BaseUrl = route.Uri.AbsoluteUri,
                            BypassProxy = route.BypassProxy,
                            MaxThreads = workerCount,
                            Weight = 100
                        };

                        Task[] workers = new Task[workerCount];
                        for (int w = 0; w < workerCount; w++)
                        {
                            int workerId = w;
                            workers[w] = Task.Run(delegate
                            {
                                int connGen = 0;
                                byte[] buf = new byte[BufferSize];
                                while (!routeCts.IsCancellationRequested)
                                {
                                    int chunkIdx;
                                    if (!pending.TryDequeue(out chunkIdx)) break;

                                    long offset = (long)chunkIdx * chunkSize;
                                    long expectedLen = Math.Min(chunkSize, expectedSize - offset);
                                    long chunkGot = 0;
                                    var chunkClock = Stopwatch.StartNew();

                                    try
                                    {
                                        HttpWebRequest req = CreateMirrorRequest(route.Uri, mirrorCompat, offset, offset + expectedLen - 1,
                                            "r5m_hf" + passIdx.ToString(CultureInfo.InvariantCulture) + "_w" +
                                            workerId.ToString(CultureInfo.InvariantCulture) + "_" + connGen.ToString(CultureInfo.InvariantCulture));
                                        using (routeCts.Token.Register(req.Abort))
                                        using (var resp = (HttpWebResponse)req.GetResponse())
                                        {
                                            if (resp.StatusCode != HttpStatusCode.PartialContent &&
                                                !(offset == 0 && expectedLen == expectedSize && resp.StatusCode == HttpStatusCode.OK))
                                                throw new IOException("HTTP " + (int)resp.StatusCode);

                                            using (Stream net = resp.GetResponseStream())
                                            {
                                                while (chunkGot < expectedLen)
                                                {
                                                    routeCts.Token.ThrowIfCancellationRequested();
                                                    int want = (int)Math.Min(buf.Length, expectedLen - chunkGot);
                                                    int n = net.Read(buf, 0, want);
                                                    if (n == 0)
                                                        throw new EndOfStreamException("Chunk EOF at " + chunkGot);

                                                    lock (writeLock)
                                                    {
                                                        fileStream.Position = offset + chunkGot;
                                                        fileStream.Write(buf, 0, n);
                                                    }
                                                    chunkGot += n;
                                                    Interlocked.Add(ref downloadedInFlight, n);
                                                    Interlocked.Add(ref routeSessionBytes, n);

                                                    long cMs = chunkClock.ElapsedMilliseconds;
                                                    if (cMs >= 4000)
                                                    {
                                                        double chunkRate = chunkGot * 1000.0 / cMs;
                                                        long aggRate = Interlocked.Read(ref rollingBps);
                                                        bool fastTierSlow = (chunkRate < 350.0 * 1024.0 && aggRate > 1.5 * 1024.0 * 1024.0);
                                                        bool lowAggStall = (cMs >= 5000 && chunkRate < 200.0 * 1024.0 && workerCount >= 2 &&
                                                            Interlocked.Increment(ref chunkRecycles[chunkIdx]) <= 2);
                                                        if (fastTierSlow || lowAggStall)
                                                        {
                                                            connGen++;
                                                            req.Abort();
                                                            throw new TimeoutException("Recycling slow ECMP flow");
                                                        }
                                                    }
                                                }
                                            }
                                        }

                                        bool flushBmp = false;
                                        lock (bmpLock)
                                        {
                                            bitmap[chunkIdx] = '1';
                                            chunksSinceSave++;
                                            if (chunksSinceSave >= 4)
                                            {
                                                chunksSinceSave = 0;
                                                flushBmp = true;
                                            }
                                        }
                                        if (flushBmp)
                                        {
                                            lock (bmpLock)
                                                SaveBitmapAtomic(bmpPath, bitmapKey, expectedSize, chunkSize, bitmap);
                                        }
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        if (chunkGot > 0) Interlocked.Add(ref downloadedInFlight, -chunkGot);
                                        pending.Enqueue(chunkIdx);
                                        break;
                                    }
                                    catch (Exception ex)
                                    {
                                        if (chunkGot > 0) Interlocked.Add(ref downloadedInFlight, -chunkGot);
                                        pending.Enqueue(chunkIdx);
                                        connGen++;

                                        int status = ExtractHttpStatus(ex);
                                        if (status == 404 || status == 403 || status == 416)
                                        {
                                            fatalEx = ex;
                                            switchRoute = hasFallback;
                                            routeCts.Cancel();
                                            break;
                                        }
                                        if (!(ex is TimeoutException))
                                        {
                                            int errs = Interlocked.Increment(ref routeErrors);
                                            int limit = hasFallback ? 6 : 16;
                                            if (errs >= limit)
                                            {
                                                fatalEx = ex;
                                                switchRoute = hasFallback;
                                                routeCts.Cancel();
                                                break;
                                            }
                                            Thread.Sleep(250);
                                        }
                                    }
                                }
                            });
                        }

                        try { Task.WaitAll(workers); }
                        catch (AggregateException) { }
                        stopReporter.Set();
                        try { reporterTask.Wait(1500); }
                        catch (Exception) { }

                        fileStream.Flush(true);
                        lock (bmpLock)
                            SaveBitmapAtomic(bmpPath, bitmapKey, expectedSize, chunkSize, bitmap);

                        if (token.IsCancellationRequested)
                            token.ThrowIfCancellationRequested();

                        if (pending.IsEmpty)
                            break;

                        if (fatalEx != null) lastRouteError = fatalEx;
                        if (switchRoute && hasFallback)
                        {
                            if (rIdx == 0 && switchWasSlow && fatalEx == null)
                            {
                                primarySwitchedForSlowness = true;
                                primaryObservedBps = Math.Max(1L, Interlocked.Read(ref rollingBps));
                            }
                            else if (rIdx > 0 && canBounceBack && passIdx + 1 >= routeSchedule.Count)
                            {
                                recoveryBounceAdded = true;
                                routeSchedule.Add(0);
                            }
                            continue;
                        }
                        if (fatalEx != null)
                            throw new IOException("多线程热更新下载失败（" + displayName + "）：" + fatalEx.Message, fatalEx);
                    }
                }
            }

            if (!pending.IsEmpty)
                throw new IOException("多线程热更新下载未完成（" + displayName + "）", lastRouteError);

            if (verifySha256OrNull != null && !VerifySha256(partPath, expectedSize, verifySha256OrNull, token))
            {
                TryDelete(bmpPath);
                TryDelete(partPath);
                throw new InvalidDataException("多线程热更新文件 SHA-256 校验未通过：" + displayName);
            }
            TryDelete(bmpPath);
            if (onProgress != null) onProgress(expectedSize, 0, Math.Max(1, threads), routes[0].Label);
        }

        private static void DownloadSingleFile(
            MirrorManifest manifest,
            Payload file,
            string partPath,
            long globalBaseBytes,
            long globalTotalBytes,
            bool allowP2pFallback,
            CancellationToken token,
            Action<string, long, long> progress)
        {
            MirrorEntry mirror = manifest.Mirrors[0];
            Uri reqUri = BuildFileUri(mirror.BaseUrl, file.Path);
            byte[] buf = new byte[BufferSize];
            int attempts = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                attempts++;
                try
                {
                    using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, BufferSize))
                    using (var sha = SHA256.Create())
                    {
                        HttpWebRequest req = CreateMirrorRequest(reqUri, mirror, -1, -1, "r5m_small_" + attempts.ToString(CultureInfo.InvariantCulture));
                        using (token.Register(req.Abort))
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        {
                            if (resp.StatusCode != HttpStatusCode.OK)
                                throw new IOException("HTTP " + (int)resp.StatusCode);
                            long got = 0;
                            using (Stream net = resp.GetResponseStream())
                            {
                                int n;
                                while ((n = net.Read(buf, 0, buf.Length)) > 0)
                                {
                                    token.ThrowIfCancellationRequested();
                                    fs.Write(buf, 0, n);
                                    sha.TransformBlock(buf, 0, n, null, 0);
                                    got += n;
                                }
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            fs.Flush(true);
                            string actual = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                            if (got != file.Size || !String.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("SHA-256 校验未通过：" + file.Path);
                        }
                    }
                    ReportMt(progress, 0, manifest.Threads, mirror.Name, globalBaseBytes + file.Size, globalTotalBytes);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    int status = ExtractHttpStatus(ex);
                    if (allowP2pFallback && (status == 429 || status == 503 || attempts >= 3))
                        throw new MirrorFallbackToP2pException("正在切换至 P2P 下载…");
                    if (attempts >= 4)
                        throw new IOException("下载文件失败（" + file.Path + "）：" + ex.Message, ex);
                    Thread.Sleep(300);
                }
            }
        }

        private static void ConfigureServicePoints(MirrorManifest manifest)
        {
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 32);
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
            foreach (MirrorEntry m in manifest.Mirrors)
            {
                try
                {
                    ServicePoint sp = ServicePointManager.FindServicePoint(new Uri(m.BaseUrl));
                    sp.ConnectionLimit = Math.Max(sp.ConnectionLimit, 32);
                    sp.Expect100Continue = false;
                    sp.UseNagleAlgorithm = false;
                }
                catch (Exception) { }
            }
        }

        private static HttpWebRequest CreateMirrorRequest(Uri uri, MirrorEntry mirror, long rangeStart, long rangeEnd, string connGroup)
        {
            if (uri.Scheme == Uri.UriSchemeHttps)
                Feed.EnsureTls12Enabled();
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.Method = "GET";
            req.AllowAutoRedirect = false;
            req.AutomaticDecompression = DecompressionMethods.None;
            req.Headers[HttpRequestHeader.AcceptEncoding] = "identity";
            req.UserAgent = "R5M-Launcher/" + LauncherUpdater.CurrentVersion;
            req.KeepAlive = true;
            req.ConnectionGroupName = connGroup;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 12000;
            if (mirror.BypassProxy)
                req.Proxy = null;
            if (rangeStart >= 0 && rangeEnd >= rangeStart)
                req.AddRange(rangeStart, rangeEnd);
            return req;
        }

        private static Uri BuildFileUri(string baseUrl, string relativePath)
        {
            string[] segs = relativePath.Replace('\\', '/').Split('/');
            for (int i = 0; i < segs.Length; i++)
                segs[i] = Uri.EscapeDataString(segs[i]);
            return new Uri(new Uri(baseUrl, UriKind.Absolute), String.Join("/", segs));
        }

        private static char[] LoadOrResetBitmap(string partPath, string bmpPath, long fileSize, string sha256, long chunkSize, int chunkCount)
        {
            if (File.Exists(partPath) && File.Exists(bmpPath))
            {
                try
                {
                    if (new FileInfo(partPath).Length == fileSize)
                    {
                        string[] lines = File.ReadAllLines(bmpPath, Encoding.ASCII);
                        if (lines.Length >= 2)
                        {
                            string[] hdr = lines[0].Trim().Split(' ');
                            long hs, hc;
                            if (hdr.Length == 3 &&
                                String.Equals(hdr[0], sha256, StringComparison.OrdinalIgnoreCase) &&
                                Int64.TryParse(hdr[1], NumberStyles.None, CultureInfo.InvariantCulture, out hs) && hs == fileSize &&
                                Int64.TryParse(hdr[2], NumberStyles.None, CultureInfo.InvariantCulture, out hc) && hc == chunkSize &&
                                lines[1].Trim().Length == chunkCount)
                            {
                                return lines[1].Trim().ToCharArray();
                            }
                        }
                    }
                }
                catch (IOException) { }
            }
            char[] fresh = new char[chunkCount];
            for (int i = 0; i < chunkCount; i++) fresh[i] = '0';
            SaveBitmapAtomic(bmpPath, sha256, fileSize, chunkSize, fresh);
            return fresh;
        }

        private static void SaveBitmapAtomic(string bmpPath, string sha256, long fileSize, long chunkSize, char[] bitmap)
        {
            string tmp = bmpPath + ".tmp";
            string text = sha256 + " " + fileSize.ToString(CultureInfo.InvariantCulture) + " " +
                chunkSize.ToString(CultureInfo.InvariantCulture) + "\n" + new string(bitmap) + "\n";
            try
            {
                File.WriteAllText(tmp, text, Encoding.ASCII);
                if (File.Exists(bmpPath)) File.Replace(tmp, bmpPath, null);
                else File.Move(tmp, bmpPath);
            }
            catch (IOException) { TryDelete(tmp); }
        }

        private static bool VerifySha256(string path, long expectedSize, string expectedSha, CancellationToken token)
        {
            if (!File.Exists(path)) return false;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
            using (var sha = SHA256.Create())
            {
                if (fs.Length != expectedSize) return false;
                byte[] buf = new byte[BufferSize];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buf, 0, n, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                string actual = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                return String.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static List<MirrorEntry> BuildWeightedPool(List<MirrorEntry> mirrors)
        {
            var pool = new List<MirrorEntry>();
            foreach (MirrorEntry m in mirrors)
            {
                int copies = Math.Max(1, Math.Min(10, m.Weight / 10));
                for (int i = 0; i < copies; i++) pool.Add(m);
            }
            return pool;
        }

        private static string PrimaryMirrorName(MirrorManifest manifest)
        {
            if (manifest == null || manifest.Mirrors == null || manifest.Mirrors.Count == 0) return "下载节点";
            return manifest.Mirrors.Count == 1 ? manifest.Mirrors[0].Name : (manifest.Mirrors[0].Name + " 等 " + manifest.Mirrors.Count.ToString(CultureInfo.InvariantCulture) + " 节点");
        }

        private static int ExtractHttpStatus(Exception ex)
        {
            var we = ex as WebException;
            if (we != null && we.Response is HttpWebResponse)
                return (int)((HttpWebResponse)we.Response).StatusCode;
            return 0;
        }

        private static void ReportMt(Action<string, long, long> progress, int downBps, int threads, string mirrorName, long done, long total)
        {
            if (progress == null) return;
            string msg = String.Format(CultureInfo.InvariantCulture,
                "MTHTTP|down={0}|threads={1}|mirror={2}", downBps, threads, mirrorName ?? "下载节点");
            progress(msg, done, total);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static long Clamp(long v, long min, long max) { return v < min ? min : (v > max ? max : v); }

        private static string ReadStr(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v) || !(v is string))
                throw new InvalidDataException("镜像分流清单缺少字符串字段：" + key);
            return (string)v;
        }

        private static long ReadLong(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v))
                throw new InvalidDataException("镜像分流清单缺少整数字段：" + key);
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            throw new InvalidDataException("镜像分流清单字段类型错误：" + key);
        }

        private static long ReadOptionalLong(IDictionary<string, object> map, string key, long fallback)
        {
            object v;
            if (!map.TryGetValue(key, out v)) return fallback;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            return fallback;
        }
    }
}
