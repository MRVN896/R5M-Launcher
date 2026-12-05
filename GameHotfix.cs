using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace R5M
{
    internal sealed class HotfixFileEntry
    {
        public string Path;
        public long Size;
        public string Sha256;
        public string Url;
        public string MirrorUrl;
        public string GzUrl;
        public string GzMirrorUrl;
        public long GzSize;
        public string GzSha256;
        public List<string> Targets;
        public string TrustModId;

        internal long TransferBytes
        {
            get { return (!String.IsNullOrEmpty(GzUrl) && GzSize > 0) ? GzSize : Size; }
        }
    }

    internal sealed class GameHotfixManifest
    {
        public string Id;
        public string Version;
        public string Notes;
        public List<string> Targets;
        public bool HasLocalSpire;
        public List<HotfixFileEntry> Files;
        public List<string> Delete;
        internal byte[] RawManifestBytes;
        internal byte[] RawSignatureBytes;
    }

    internal sealed class HotfixRollbackFileRecord
    {
        public string Path;
        public string Backup;
        public string Sha256;
        public long Size;
    }

    internal sealed class HotfixRollbackSnapshot
    {
        public string Schema;
        public string CreatedUtc;
        public string EditionTag;
        public string FromId;
        public string FromVersion;
        public string ToId;
        public string ToVersion;
        public bool HadPrevManifest;
        public bool HadPrevSig;
        public bool HadPrevTrust;
        public string PrevManifestSha256;
        public long PrevManifestSize;
        public string PrevSigSha256;
        public long PrevSigSize;
        public string PrevTrustSha256;
        public long PrevTrustSize;
        public List<HotfixRollbackFileRecord> OverwrittenFiles;
        public List<HotfixRollbackFileRecord> DeletedFiles;
        public List<string> CreatedFiles;

        internal int TotalAffectedCount
        {
            get
            {
                return (OverwrittenFiles != null ? OverwrittenFiles.Count : 0) +
                       (DeletedFiles != null ? DeletedFiles.Count : 0) +
                       (CreatedFiles != null ? CreatedFiles.Count : 0);
            }
        }
    }

    internal sealed class HotfixSkipRecord
    {
        public string Schema;
        public string SkippedId;
        public string SkippedVersion;
        public string RolledBackToId;
        public string RolledBackToVersion;
        public string RolledBackUtc;
    }

    internal sealed class HotfixRollbackResult
    {
        public string FromId;
        public string FromVersion;
        public string ToId;
        public string ToVersion;
        public int RestoredCount;
        public int DeletedCreatedCount;
        public int TotalTouchedCount { get { return RestoredCount + DeletedCreatedCount; } }
    }

    internal sealed class GameHotfixPlan
    {
        public GameHotfixManifest Manifest;
        public string EditionTag;
        public List<HotfixFileEntry> PendingFiles;
        public List<string> PendingDeletes;
        public long DownloadBytes;
        public HotfixSkipRecord ActiveSkip;
        public bool IsNeeded { get { return PendingFiles.Count > 0 || PendingDeletes.Count > 0; } }
        public bool IsSkipped
        {
            get
            {
                return IsNeeded && Manifest != null && ActiveSkip != null &&
                    String.Equals(Manifest.Id, ActiveSkip.SkippedId, StringComparison.Ordinal);
            }
        }
        public bool IsEffectiveNeeded { get { return IsNeeded && !IsSkipped; } }
    }

    internal sealed class SignedHotfixOverrideEntry
    {
        public string Path;
        public long Size;
        public string Sha256;
    }

    internal sealed class SignedHotfixOverrides
    {
        public string Id;
        public string Version;
        public bool HasLocalSpire;
        public Dictionary<string, SignedHotfixOverrideEntry> Files;
    }

    internal static class GameHotfix
    {
        private const string ReceiptDirName = ".r5m-hotfix";
        private const string ManifestFileName = "manifest.json";
        private const string SignatureFileName = "manifest.json.sig";
        private const string RollbackDirName = "rollback";
        private const string RollbackLastName = "last";
        private const string RollbackSkipFileName = "skip.json";
        private const string RollbackSnapshotFileName = "snapshot.json";
        private const string RollbackFilesSubdir = "files";
        private const string RollbackMetaSubdir = "meta";
        private const string RollbackStagingPrefix = "rollback-staging-";
        private const string RollbackUndoPrefix = "rollback-undo-";
        private const string RollbackSchemaV1 = "r5m-hotfix-rollback/v1";
        private const string RollbackSkipSchemaV1 = "r5m-hotfix-skip/v1";
        private const int MaxRollbackSnapshotBytes = 8 * 1024 * 1024;
        private const string DiskOptMarkerName = ".mrvn-disk-opt-v1";
        private const int MaxFiles = 65536;
        private const long MaxSingleFileBytes = 512L * 1024 * 1024;
        private const long MultiThreadThresholdBytes = 8L * 1024 * 1024;
        private const int HotfixRangeThreads = 6;
        private const int HotfixRangeChunkMb = 4;
        private const int SmallFileWorkers = 4;
        private const long SlowRouteThresholdBps = 150L * 1024;  // 150 KB/s (only fail over on true stall, never kick working Direct onto slow CF)
        private const int SlowRouteDurationMs = 12000;           // 12 seconds
        private static readonly Regex HashRx = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex IdRx = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex ModIdRx = new Regex(@"\A[a-z0-9][a-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex VersionRx = new Regex(
            @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?(?:\+[A-Za-z0-9.-]+)?\z",
            RegexOptions.CultureInvariant);
        private static readonly string[] ForbiddenExact =
        {
            ".mrvn-offline-v8", ".mrvn-map-host", ".r5m-owner-v1-7e2042a7"
        };
        private static readonly string[] ForbiddenPrefixes =
        {
            ".r5m-hotfix/", ".r5m-managed/", ".mrvn-offline-v8-staging/"
        };

        internal static string DetectEditionTag(string gameRoot)
        {
            return File.Exists(Path.Combine(gameRoot, ".mrvn-offline-v8")) ? "neon-r3" : "full-s30";
        }

        internal static GameHotfixManifest FetchManifest(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] rawManifest, rawSig;
            IDictionary<string, object> parsed;
            if (!Feed.TryReadSignedSidecar(source, "hotfix.json", publicKeyXml, token, out rawManifest, out rawSig, out parsed))
                return null;
            return ParseManifest(parsed, rawManifest, rawSig);
        }

        internal static GameHotfixPlan Plan(string gameRoot, GameHotfixManifest manifest, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var plan = new GameHotfixPlan
            {
                Manifest = manifest,
                EditionTag = DetectEditionTag(gameRoot),
                PendingFiles = new List<HotfixFileEntry>(),
                PendingDeletes = new List<string>(),
                DownloadBytes = 0,
                ActiveSkip = TryReadSkipRecord(gameRoot)
            };
            if (manifest == null || String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                return plan;
            if (!AppliesToTarget(manifest.Targets, plan.EditionTag))
                return plan;

            var countedBlobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HotfixFileEntry entry in manifest.Files)
            {
                token.ThrowIfCancellationRequested();
                List<string> effTargets = (entry.Targets != null && entry.Targets.Count > 0) ? entry.Targets : manifest.Targets;
                if (!AppliesToTarget(effTargets, plan.EditionTag)) continue;

                string full = Path.Combine(gameRoot, entry.Path.Replace('/', '\\'));
                if (!FileMatches(full, entry.Size, entry.Sha256, token))
                {
                    plan.PendingFiles.Add(entry);
                    if (countedBlobs.Add(entry.Sha256))
                        plan.DownloadBytes = checked(plan.DownloadBytes + entry.TransferBytes);
                }
            }

            foreach (string delRel in manifest.Delete)
            {
                token.ThrowIfCancellationRequested();
                string full = Path.Combine(gameRoot, delRel.Replace('/', '\\'));
                if (File.Exists(full))
                    plan.PendingDeletes.Add(delRel);
            }
            return plan;
        }

        internal static int Apply(string gameRoot, string source, GameHotfixManifest manifest, CancellationToken token,
            Action<string, long, long> progress)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                throw new DirectoryNotFoundException("游戏目录不存在：" + gameRoot);

            GameHotfixPlan plan = Plan(gameRoot, manifest, token);
            if (!plan.IsNeeded)
            {
                PersistSignedReceipt(gameRoot, manifest);
                CleanupStaleStagingDirs(Path.Combine(gameRoot, ReceiptDirName), null);
                PruneDiskBloatBestEffort(gameRoot);
                LocalGame.EnsureMaterializedMaps(gameRoot);
                EnsureRetroLzxBestEffort(gameRoot, token);
                return 0;
            }

            EnsureGameNotRunningInRoot(gameRoot, "执行热更新");

            string receiptRoot = Path.Combine(gameRoot, ReceiptDirName);
            Directory.CreateDirectory(receiptRoot);
            CleanupStaleStagingDirs(receiptRoot, manifest.Id);

            string sessionId = Guid.NewGuid().ToString("N").Substring(0, 12);
            string stagingDir = Path.Combine(receiptRoot, "staging-" + manifest.Id);
            string backupDir = Path.Combine(receiptRoot, "backup-" + sessionId);
            string rbStagingDir = Path.Combine(receiptRoot, RollbackStagingPrefix + sessionId);
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(backupDir);

            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 32);
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;

            // Deduplicate downloads by SHA-256 while preserving refcounts for commit
            var uniqueBySha = new Dictionary<string, HotfixFileEntry>(StringComparer.OrdinalIgnoreCase);
            var refCountBySha = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var uniqueOrder = new List<HotfixFileEntry>();
            foreach (HotfixFileEntry entry in plan.PendingFiles)
            {
                int prev;
                if (!refCountBySha.TryGetValue(entry.Sha256, out prev))
                {
                    uniqueBySha[entry.Sha256] = entry;
                    uniqueOrder.Add(entry);
                    refCountBySha[entry.Sha256] = 1;
                }
                else
                {
                    refCountBySha[entry.Sha256] = prev + 1;
                }
            }

            long totalBytes = 0;
            foreach (HotfixFileEntry u in uniqueOrder)
                totalBytes = checked(totalBytes + u.TransferBytes);
            totalBytes = Math.Max(1L, totalBytes);

            var smallQueue = new ConcurrentQueue<HotfixFileEntry>();
            var bigBlobs = new List<HotfixFileEntry>();
            long completedBytes = 0;

            foreach (HotfixFileEntry u in uniqueOrder)
            {
                string stagedBin = Path.Combine(stagingDir, u.Sha256 + ".bin");
                if (FileMatches(stagedBin, u.Size, u.Sha256, token))
                {
                    completedBytes += u.TransferBytes;
                }
                else if (u.TransferBytes >= MultiThreadThresholdBytes)
                {
                    bigBlobs.Add(u);
                }
                else
                {
                    smallQueue.Enqueue(u);
                }
            }

            var appliedOps = new List<Tuple<string, string, bool>>(); // (destPath, backupPathOrNull, wasNewFile)
            bool committed = false;
            bool rbCommitted = false;

            try
            {
                if (progress != null && completedBytes > 0)
                    progress("继续已下载进度…", Math.Min(completedBytes, totalBytes), totalBytes);

                // 1a. Download all small/medium blobs (< 8 MB) in parallel (4 workers)
                if (!smallQueue.IsEmpty)
                {
                    int workerCount = Math.Min(SmallFileWorkers, smallQueue.Count);
                    var inFlightByWorker = new long[workerCount];
                    Exception workerErr = null;
                    object progressLock = new object();

                    using (var smallCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        Task[] workers = new Task[workerCount];
                        for (int w = 0; w < workerCount; w++)
                        {
                            int wid = w;
                            workers[w] = Task.Run(delegate
                            {
                                HotfixFileEntry item;
                                while (!smallCts.IsCancellationRequested && smallQueue.TryDequeue(out item))
                                {
                                    try
                                    {
                                        string stagedBin = Path.Combine(stagingDir, item.Sha256 + ".bin");
                                        Interlocked.Exchange(ref inFlightByWorker[wid], 0);
                                        DownloadUniqueBlob(source, item, stagingDir, stagedBin, false, smallCts.Token,
                                            delegate(long fileDone, int downBps, int activeThreads, string routeLabel)
                                            {
                                                Interlocked.Exchange(ref inFlightByWorker[wid], Math.Min(item.TransferBytes, Math.Max(0L, fileDone)));
                                                if (progress != null)
                                                {
                                                    long agg = Interlocked.Read(ref completedBytes);
                                                    for (int k = 0; k < workerCount; k++)
                                                        agg += Interlocked.Read(ref inFlightByWorker[k]);
                                                    lock (progressLock)
                                                        progress("热更新下载 " + item.Path, Math.Min(agg, totalBytes), totalBytes);
                                                }
                                            });
                                        Interlocked.Exchange(ref inFlightByWorker[wid], 0);
                                        long nowDone = Interlocked.Add(ref completedBytes, item.TransferBytes);
                                        if (progress != null)
                                        {
                                            long agg = nowDone;
                                            for (int k = 0; k < workerCount; k++)
                                                agg += Interlocked.Read(ref inFlightByWorker[k]);
                                            lock (progressLock)
                                                progress("热更新下载 " + item.Path, Math.Min(agg, totalBytes), totalBytes);
                                        }
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        break;
                                    }
                                    catch (Exception ex)
                                    {
                                        Interlocked.CompareExchange(ref workerErr, ex, null);
                                        smallCts.Cancel();
                                        break;
                                    }
                                }
                            });
                        }
                        try { Task.WaitAll(workers); }
                        catch (AggregateException) { }
                    }
                    token.ThrowIfCancellationRequested();
                    if (workerErr != null)
                        throw new IOException("热更新小文件并发下载失败：" + workerErr.Message, workerErr);
                }

                // 1b. Download big blobs (>= 8 MB) with MultiThreadHttpDownloader (6 Range threads x 4 MB + resume + failover)
                for (int i = 0; i < bigBlobs.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    HotfixFileEntry item = bigBlobs[i];
                    string stagedBin = Path.Combine(stagingDir, item.Sha256 + ".bin");
                    long baseDone = Interlocked.Read(ref completedBytes);
                    DownloadUniqueBlob(source, item, stagingDir, stagedBin, true, token,
                        delegate(long fileDone, int downBps, int activeThreads, string routeLabel)
                        {
                            if (progress == null) return;
                            long cur = Math.Min(totalBytes, baseDone + Math.Min(item.TransferBytes, Math.Max(0L, fileDone)));
                            if (activeThreads > 1 && !String.IsNullOrEmpty(routeLabel))
                            {
                                string msg = String.Format(CultureInfo.InvariantCulture,
                                    "MTHTTP|down={0}|threads={1}|mirror={2} · {3}",
                                    downBps, activeThreads, routeLabel, Path.GetFileName(item.Path));
                                progress(msg, cur, totalBytes);
                            }
                            else
                            {
                                progress("热更新下载 " + item.Path, cur, totalBytes);
                            }
                        });
                    Interlocked.Add(ref completedBytes, item.TransferBytes);
                }

                // Verify every staged unique blob is cryptographically intact before touching gameRoot
                foreach (HotfixFileEntry u in uniqueOrder)
                {
                    token.ThrowIfCancellationRequested();
                    string stagedBin = Path.Combine(stagingDir, u.Sha256 + ".bin");
                    if (!FileMatches(stagedBin, u.Size, u.Sha256, token))
                        throw new InvalidDataException("热更新文件校验未通过：" + u.Path);
                }

                token.ThrowIfCancellationRequested();
                if (progress != null)
                    progress("正在备份并应用热更新补丁…", totalBytes, totalBytes);

                // 2. Pre-check write locks on existing target files & metadata before creating rollback snapshot
                foreach (HotfixFileEntry entry in plan.PendingFiles)
                {
                    string dest = Path.Combine(gameRoot, entry.Path.Replace('/', '\\'));
                    EnsureFileWritableIfExists(dest);
                }
                foreach (string delRel in plan.PendingDeletes)
                {
                    string dest = Path.Combine(gameRoot, delRel.Replace('/', '\\'));
                    EnsureFileWritableIfExists(dest);
                }

                // 2b. Stage physical (nlink=1) rollback snapshot of old files & receipts before mutating gameRoot
                HotfixRollbackSnapshot stagedSnapshot = StageRollbackSnapshotBeforeCommit(
                    gameRoot, receiptRoot, rbStagingDir, plan, manifest, token);

                // 3. Commit with automatic rollback on failure
                int opIndex = 0;
                foreach (HotfixFileEntry entry in plan.PendingFiles)
                {
                    string stagedBin = Path.Combine(stagingDir, entry.Sha256 + ".bin");
                    string dest = Path.Combine(gameRoot, entry.Path.Replace('/', '\\'));
                    string parent = Path.GetDirectoryName(dest);
                    if (!String.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                        Directory.CreateDirectory(parent);

                    string bak = null;
                    bool isNew = true;
                    if (File.Exists(dest))
                    {
                        bak = Path.Combine(backupDir, (opIndex++).ToString(CultureInfo.InvariantCulture) + ".bak");
                        File.Move(dest, bak);
                        isNew = false;
                    }

                    int remaining = refCountBySha[entry.Sha256];
                    refCountBySha[entry.Sha256] = remaining - 1;
                    if (remaining > 1)
                        CopyPhysicalStream(stagedBin, dest);
                    else
                        File.Move(stagedBin, dest);

                    appliedOps.Add(Tuple.Create(dest, bak, isNew));
                }

                foreach (string delRel in plan.PendingDeletes)
                {
                    string dest = Path.Combine(gameRoot, delRel.Replace('/', '\\'));
                    if (File.Exists(dest))
                    {
                        string bak = Path.Combine(backupDir, "del_" + (opIndex++).ToString(CultureInfo.InvariantCulture) + ".bak");
                        File.Move(dest, bak);
                        appliedOps.Add(Tuple.Create(dest, bak, false));
                    }
                }

                // 4. Persist RSA-signed hotfix manifest + sig so LocalGame.Inspect verifies hotfixed files
                PersistSignedReceipt(gameRoot, manifest);
                committed = true;

                // 4b. Atomically activate rollback\last (single most-recent snapshot) and clear previous skip.json
                CommitRollbackSnapshot(receiptRoot, rbStagingDir, sessionId, stagedSnapshot);
                rbCommitted = true;

                // 5. Auto-trust any newly patched first-party native Reaper mod DLLs
                TrustPatchedMods(gameRoot, plan.EditionTag, plan.PendingFiles);
                LocalGame.EnsureV1NativeTrust(gameRoot);
                ReapplyReaperIfManifestOnly(gameRoot, plan.EditionTag, plan.PendingFiles);
                if (progress != null)
                    progress("正在优化磁盘空间（NTFS LZX 压缩与旧缓存清理）…", totalBytes, totalBytes);
                CompressHotfixOutputsLzxBestEffort(gameRoot, plan.PendingFiles);
                PruneDiskBloatBestEffort(gameRoot);
                if (progress != null)
                    progress("正在将地图占位文件转换为普通文件（支持压缩/打包）…", totalBytes, totalBytes);
                LocalGame.EnsureMaterializedMaps(gameRoot);
                EnsureRetroLzxBestEffort(gameRoot, token);

                return plan.PendingFiles.Count + plan.PendingDeletes.Count;
            }
            catch
            {
                // Roll back in reverse order so the game folder is never left half-patched
                for (int i = appliedOps.Count - 1; i >= 0; i--)
                {
                    var op = appliedOps[i];
                    try
                    {
                        if (File.Exists(op.Item1)) File.Delete(op.Item1);
                        if (!op.Item3 && op.Item2 != null && File.Exists(op.Item2))
                            File.Move(op.Item2, op.Item1);
                    }
                    catch (Exception) { }
                }
                throw;
            }
            finally
            {
                TryDeleteDirectory(backupDir);
                if (!rbCommitted)
                    TryDeleteDirectory(rbStagingDir);
                // Keep staging-<manifest.Id> on pause/failure so interrupted downloads resume cleanly;
                // remove it once committed!
                if (committed)
                    TryDeleteDirectory(stagingDir);
            }
        }

        private static void DownloadUniqueBlob(
            string catalogSource,
            HotfixFileEntry entry,
            string stagingDir,
            string stagedBinPath,
            bool useMultiThread,
            CancellationToken token,
            Action<long, int, int, string> onProgress)
        {
            if (FileMatches(stagedBinPath, entry.Size, entry.Sha256, token))
            {
                if (onProgress != null) onProgress(entry.TransferBytes, 0, 1, "已缓存");
                return;
            }

            // Optional compressed transfer (.gz): stream-gunzip + verify exact uncompressed Size & Sha256,
            // with automatic fallback to raw entry.Url if .gz fetch or decompression fails.
            if (!String.IsNullOrEmpty(entry.GzUrl) && entry.GzSize > 0)
            {
                string gzPart = Path.Combine(stagingDir, entry.Sha256 + ".gz.part");
                string gzBmp = MultiThreadHttpDownloader.BitmapPathFor(gzPart);
                try
                {
                    DownloadTransferPayload(catalogSource, entry.GzUrl, entry.GzMirrorUrl, entry.Path + ".gz",
                        entry.GzSize, entry.GzSha256, entry.Sha256 + "_gz", gzPart,
                        useMultiThread && entry.GzSize >= MultiThreadThresholdBytes,
                        token, onProgress);

                    DecompressGzipVerified(gzPart, stagedBinPath, entry.Size, entry.Sha256, token);
                    TryDeleteFile(gzPart);
                    TryDeleteFile(gzBmp);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Clean up bad .gz artifacts and fall back to raw entry.Url
                    TryDeleteFile(gzPart);
                    TryDeleteFile(gzBmp);
                }
            }

            string rawPart = Path.Combine(stagingDir, entry.Sha256 + ".part");
            string rawBmp = MultiThreadHttpDownloader.BitmapPathFor(rawPart);
            DownloadTransferPayload(catalogSource, entry.Url, entry.MirrorUrl, entry.Path,
                entry.Size, entry.Sha256, entry.Sha256, rawPart,
                entry.Size >= MultiThreadThresholdBytes,
                token, onProgress);

            if (!FileMatches(rawPart, entry.Size, entry.Sha256, token))
            {
                TryDeleteFile(rawPart);
                TryDeleteFile(rawBmp);
                throw new InvalidDataException("热更新文件校验未通过：" + entry.Path);
            }
            MoveAtomically(rawPart, stagedBinPath);
            TryDeleteFile(rawBmp);
        }

        private static void DownloadTransferPayload(
            string catalogSource,
            string urlOrRelative,
            string mirrorUrlOrNull,
            string displayName,
            long expectedSize,
            string verifySha256OrNull,
            string bitmapKey,
            string partPath,
            bool useMultiThread,
            CancellationToken token,
            Action<long, int, int, string> onProgress)
        {
            Uri absoluteUri;
            string localSrcPath;
            Feed.ResolveSignedUrl(catalogSource, urlOrRelative, out absoluteUri, out localSrcPath);

            Uri mirrorUri = null;
            if (localSrcPath == null && !String.IsNullOrEmpty(mirrorUrlOrNull))
            {
                string mirrorLocal;
                Feed.ResolveSignedUrl(catalogSource, mirrorUrlOrNull, out mirrorUri, out mirrorLocal);
            }

            if (localSrcPath != null || !useMultiThread)
            {
                if (mirrorUri != null)
                {
                    try
                    {
                        Feed.DownloadVerifiedUrlDirectFirst(catalogSource, mirrorUrlOrNull, expectedSize, verifySha256OrNull,
                            partPath, SlowRouteThresholdBps, SlowRouteDurationMs, token,
                            delegate(long done) { if (onProgress != null) onProgress(done, 0, 1, "高速镜像"); });
                        return;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { }
                }
                Feed.DownloadVerifiedUrlDirectFirst(catalogSource, urlOrRelative, expectedSize, verifySha256OrNull,
                    partPath, SlowRouteThresholdBps, SlowRouteDurationMs, token,
                    delegate(long done) { if (onProgress != null) onProgress(done, 0, 1, "广州直连"); });
                return;
            }

            // Use 2 MiB chunks for 8..24 MiB files (e.g. frontend.bik 10.4 MiB -> 6 threads) and 4 MiB for >= 24 MiB.
            int adaptiveChunkMb = expectedSize < 24L * 1024L * 1024L ? 2 : HotfixRangeChunkMb;
            List<Feed.HotfixRoute> routes = Feed.BuildDirectFirstRoutes(absoluteUri, mirrorUri);
            MultiThreadHttpDownloader.DownloadHotfixChunked(
                routes, displayName, expectedSize, bitmapKey, verifySha256OrNull, partPath,
                HotfixRangeThreads, adaptiveChunkMb, SlowRouteThresholdBps, SlowRouteDurationMs,
                token, onProgress);
        }

        private static void DecompressGzipVerified(string gzPath, string destBinPath, long expectedSize,
            string expectedSha256, CancellationToken token)
        {
            string tmpOut = destBinPath + ".gunzip.tmp";
            TryDeleteFile(tmpOut);
            try
            {
                long written = 0;
                byte[] buf = new byte[256 * 1024];
                string actualSha;
                using (var src = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024))
                using (var gz = new GZipStream(src, CompressionMode.Decompress, false))
                using (var dst = new FileStream(tmpOut, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024))
                using (var sha = SHA256.Create())
                {
                    int n;
                    while ((n = gz.Read(buf, 0, buf.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        written += n;
                        if (written > expectedSize)
                            throw new InvalidDataException("压缩热更新解压体积超出签名声明上限。");
                        dst.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    dst.Flush(true);
                    actualSha = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }

                if (written != expectedSize || !String.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("压缩热更新解压后大小或 SHA-256 校验未通过。");

                MoveAtomically(tmpOut, destBinPath);
            }
            catch
            {
                TryDeleteFile(tmpOut);
                throw;
            }
        }

        private static void CleanupStaleStagingDirs(string receiptRoot, string keepHotfixId)
        {
            if (String.IsNullOrEmpty(receiptRoot) || !Directory.Exists(receiptRoot)) return;
            string keepName = !String.IsNullOrEmpty(keepHotfixId) ? ("staging-" + keepHotfixId) : null;
            try
            {
                foreach (string dir in Directory.GetDirectories(receiptRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (String.IsNullOrEmpty(name)) continue;
                    // Never delete .r5m-hotfix\rollback (contains rollback\last and rollback\skip.json)
                    if (String.Equals(name, RollbackDirName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.StartsWith("staging-", StringComparison.OrdinalIgnoreCase))
                    {
                        if (keepName == null || !String.Equals(name, keepName, StringComparison.OrdinalIgnoreCase))
                            TryDeleteDirectory(dir);
                    }
                    else if (name.StartsWith("backup-", StringComparison.OrdinalIgnoreCase) ||
                             name.StartsWith(RollbackStagingPrefix, StringComparison.OrdinalIgnoreCase) ||
                             name.StartsWith(RollbackUndoPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteDirectory(dir);
                    }
                }
                string rbRoot = Path.Combine(receiptRoot, RollbackDirName);
                if (Directory.Exists(rbRoot))
                {
                    foreach (string sub in Directory.GetDirectories(rbRoot))
                    {
                        string name = Path.GetFileName(sub);
                        if (String.IsNullOrEmpty(name) || String.Equals(name, RollbackLastName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (name.StartsWith("last-old-", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("last-consumed-", StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteDirectory(sub);
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        private static void MoveAtomically(string srcPath, string dstPath)
        {
            if (File.Exists(dstPath)) File.Replace(srcPath, dstPath, null);
            else File.Move(srcPath, dstPath);
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }

        internal static void PruneDiskBloatBestEffort(string gameRoot)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return;
            try
            {
                // 1. Prune large crash minidumps in platform\logs\client_s30\*.dmp (keep at most 1 newest .dmp)
                string logDir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
                if (Directory.Exists(logDir))
                {
                    var dmps = new List<FileInfo>();
                    foreach (string f in Directory.GetFiles(logDir, "*.dmp"))
                    {
                        try { dmps.Add(new FileInfo(f)); }
                        catch (Exception) { }
                    }
                    if (dmps.Count > 1)
                    {
                        dmps.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                        for (int i = 1; i < dmps.Count; i++)
                            TryDeleteFile(dmps[i].FullName);
                    }
                    if (dmps.Count >= 1)
                    {
                        string newestDmp = dmps[0].FullName;
                        long len = dmps[0].Length;
                        long phys = GetPhysicalSizeOnDisk(newestDmp);
                        if (len >= 1024L * 1024L && (phys <= 0 || phys >= (len * 92L) / 100L))
                        {
                            string compactExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "compact.exe");
                            if (File.Exists(compactExe)) RunCompactLzx(compactExe, newestDmp);
                        }
                    }
                }
            }
            catch (Exception) { }

            try
            {
                // 2. If gameRoot is a managed native install (<root>\.r5m-managed\native\installs\<guid>),
                //    prune orphaned sibling installs and obsolete version generations safely.
                string full = Path.GetFullPath(gameRoot).TrimEnd('\\');
                string installsDir = Path.GetDirectoryName(full);
                if (String.IsNullOrEmpty(installsDir) || !String.Equals(Path.GetFileName(installsDir), "installs", StringComparison.OrdinalIgnoreCase))
                    return;
                string nativeDir = Path.GetDirectoryName(installsDir);
                if (String.IsNullOrEmpty(nativeDir) || !String.Equals(Path.GetFileName(nativeDir), "native", StringComparison.OrdinalIgnoreCase))
                    return;
                string managedDir = Path.GetDirectoryName(nativeDir);
                if (String.IsNullOrEmpty(managedDir) || !String.Equals(Path.GetFileName(managedDir), ".r5m-managed", StringComparison.OrdinalIgnoreCase))
                    return;

                string activeAttemptPath = Path.Combine(nativeDir, "active");
                string activeAttempt = File.Exists(activeAttemptPath) ? File.ReadAllText(activeAttemptPath, Encoding.UTF8).Trim() : null;
                if (!String.IsNullOrEmpty(activeAttempt))
                {
                    foreach (string sibling in Directory.GetDirectories(installsDir))
                    {
                        string name = Path.GetFileName(sibling);
                        if (String.IsNullOrEmpty(name) || String.Equals(name, activeAttempt, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (IsGameRunningInRootSafe(sibling)) continue;
                        TryDeleteDirectory(sibling);
                    }
                }

                string versionsDir = Path.Combine(managedDir, "versions");
                string activeGenPath = Path.Combine(managedDir, "active");
                string activeGen = File.Exists(activeGenPath) ? File.ReadAllText(activeGenPath, Encoding.UTF8).Trim() : null;
                if (Directory.Exists(versionsDir) && !String.IsNullOrEmpty(activeGen))
                {
                    DateTime cutoff = DateTime.UtcNow.AddMinutes(-10);
                    foreach (string verDir in Directory.GetDirectories(versionsDir))
                    {
                        string name = Path.GetFileName(verDir);
                        if (String.IsNullOrEmpty(name) || String.Equals(name, activeGen, StringComparison.OrdinalIgnoreCase))
                            continue;
                        try
                        {
                            if (Directory.GetLastWriteTimeUtc(verDir) > cutoff) continue;
                        }
                        catch (Exception) { continue; }
                        TryDeleteDirectory(verDir);
                    }
                }
            }
            catch (Exception) { }
        }

        internal static void CleanupStaleStagingBestEffort(string gameRoot, bool includeStaging)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return;
            string receiptRoot = Path.Combine(gameRoot, ReceiptDirName);
            if (!Directory.Exists(receiptRoot)) return;
            if (includeStaging)
            {
                CleanupStaleStagingDirs(receiptRoot, null);
                return;
            }
            try
            {
                foreach (string dir in Directory.GetDirectories(receiptRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (String.IsNullOrEmpty(name) || String.Equals(name, RollbackDirName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (name.StartsWith("backup-", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(RollbackStagingPrefix, StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(RollbackUndoPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteDirectory(dir);
                    }
                }
            }
            catch (Exception) { }
        }

        internal static bool IsGameRunningInRootSafe(string root)
        {
            try
            {
                EnsureGameNotRunningInRoot(root);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch (Exception)
            {
                return true;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

        private static long GetPhysicalSizeOnDisk(string path)
        {
            uint high;
            uint low = GetCompressedFileSizeW(path, out high);
            if (low == 0xFFFFFFFFU && Marshal.GetLastWin32Error() != 0)
                return -1;
            return ((long)high << 32) | low;
        }

        private static readonly string[] LzxBaseMapPrefixes = {
            "paks/Win64/mp_rr_olympus_mu3",
            "paks/Win64/mp_rr_district_mu1_night",
            "paks/Win64/mp_rr_divided_moon_mu1",
            "paks/Win64/mp_rr_desertlands_mu5",
            "paks/Win64/mp_rr_canyonlands_hu_avt",
            "paks/Win64/mp_rr_canyonlands_staging_mu1"
        };

        private static bool IsLzxCandidateRelPath(string relSlash, long size)
        {
            if (size < 1024L * 1024L || String.IsNullOrEmpty(relSlash)) return false;
            if (relSlash.EndsWith(".nm", StringComparison.OrdinalIgnoreCase)) return true;
            if (relSlash.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) &&
                relSlash.StartsWith("platform/logs/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (relSlash.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
            {
                return relSlash.StartsWith("vpk/server_mp_rr_tropic_island_", StringComparison.OrdinalIgnoreCase) ||
                    relSlash.StartsWith("vpk/server_mp_rr_district_mu1", StringComparison.OrdinalIgnoreCase);
            }
            if (relSlash.StartsWith("paks/Win64_server/", StringComparison.OrdinalIgnoreCase) &&
                relSlash.EndsWith(".rpak", StringComparison.OrdinalIgnoreCase) &&
                relSlash.IndexOf("tropic_island", StringComparison.OrdinalIgnoreCase) < 0)
                return true;
            if (relSlash.EndsWith(".rpak", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string pref in LzxBaseMapPrefixes)
                    if (relSlash.StartsWith(pref, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if ((relSlash.StartsWith("mods/r5m_mode_dual_br/paks/", StringComparison.OrdinalIgnoreCase) ||
                 relSlash.StartsWith("reaper/mods/r5m.mode.dual_br/paks/", StringComparison.OrdinalIgnoreCase)) &&
                (relSlash.EndsWith(".rpak", StringComparison.OrdinalIgnoreCase) ||
                 relSlash.EndsWith(".starpak", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static void RunCompactLzx(string compactExe, string fullPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = compactExe,
                    Arguments = "/c /exe:lzx \"" + fullPath + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process proc = Process.Start(psi))
                {
                    if (proc != null) proc.WaitForExit(120000);
                }
            }
            catch (Exception) { }
        }

        internal static void EnsureRetroLzxBestEffort(string gameRoot, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return;
            try
            {
                string marker = Path.Combine(gameRoot, DiskOptMarkerName);
                if (File.Exists(marker)) return;

                string vol = Path.GetPathRoot(Path.GetFullPath(gameRoot));
                if (String.IsNullOrEmpty(vol)) return;
                var drive = new DriveInfo(vol);
                if (!drive.IsReady || !String.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                    return;

                string compactExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "compact.exe");
                if (!File.Exists(compactExe)) return;

                string normRoot = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
                string[] scanDirs = {
                    Path.Combine(gameRoot, "maps", "navmesh"),
                    Path.Combine(gameRoot, "vpk"),
                    Path.Combine(gameRoot, "paks", "Win64_server"),
                    Path.Combine(gameRoot, "paks", "Win64"),
                    Path.Combine(gameRoot, "platform", "logs", "client_s30"),
                    Path.Combine(gameRoot, "mods", "r5m_mode_dual_br", "paks"),
                    Path.Combine(gameRoot, "reaper", "mods", "r5m.mode.dual_br", "paks")
                };

                bool interrupted = false;
                foreach (string dir in scanDirs)
                {
                    if (!Directory.Exists(dir)) continue;
                    string[] files;
                    try { files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories); }
                    catch (Exception) { continue; }
                    foreach (string full in files)
                    {
                        if (token.IsCancellationRequested || IsGameRunningInRootSafe(gameRoot))
                        {
                            interrupted = true;
                            break;
                        }
                        if (!full.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase)) continue;
                        string rel = full.Substring(normRoot.Length).Replace('\\', '/');
                        FileInfo fi;
                        try { fi = new FileInfo(full); }
                        catch (Exception) { continue; }
                        if (!IsLzxCandidateRelPath(rel, fi.Length)) continue;

                        long phys = GetPhysicalSizeOnDisk(full);
                        if (phys > 0 && phys < (fi.Length * 92L) / 100L)
                            continue; // Already sparse or WOF LZX compressed

                        RunCompactLzx(compactExe, full);
                    }
                    if (interrupted) break;
                }

                if (!interrupted && !token.IsCancellationRequested)
                {
                    try { File.WriteAllText(marker, "v1\n", Encoding.ASCII); }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private static void CompressHotfixOutputsLzxBestEffort(string gameRoot, List<HotfixFileEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            try
            {
                string compactExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "compact.exe");
                if (!File.Exists(compactExe)) return;

                foreach (HotfixFileEntry entry in entries)
                {
                    if (!IsLzxCandidateRelPath(entry.Path, entry.Size)) continue;
                    string full = Path.Combine(gameRoot, entry.Path.Replace('/', '\\'));
                    if (!File.Exists(full)) continue;
                    RunCompactLzx(compactExe, full);
                }
            }
            catch (Exception) { }
        }

        internal static SignedHotfixOverrides TryLoadVerifiedLocalOverrides(string gameRoot, string publicKeyXml)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || String.IsNullOrWhiteSpace(publicKeyXml))
                return null;
            try
            {
                string dir = Path.Combine(gameRoot, ReceiptDirName);
                string mfPath = Path.Combine(dir, ManifestFileName);
                string sigPath = Path.Combine(dir, SignatureFileName);
                if (!File.Exists(mfPath) || !File.Exists(sigPath)) return null;
                if (new FileInfo(mfPath).Length > 2 * 1024 * 1024 || new FileInfo(sigPath).Length > 16384)
                    return null;
                byte[] rawManifest = File.ReadAllBytes(mfPath);
                byte[] rawSig = File.ReadAllBytes(sigPath);
                Feed.VerifyDetachedSignature(rawManifest, rawSig, publicKeyXml);

                var ser = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 16 };
                var parsed = ser.DeserializeObject(DecodeUtf8(rawManifest)) as IDictionary<string, object>;
                if (parsed == null) return null;
                GameHotfixManifest mf = ParseManifest(parsed, rawManifest, rawSig);
                string editionTag = DetectEditionTag(gameRoot);
                if (!AppliesToTarget(mf.Targets, editionTag)) return null;

                var map = new Dictionary<string, SignedHotfixOverrideEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (HotfixFileEntry f in mf.Files)
                {
                    List<string> eff = (f.Targets != null && f.Targets.Count > 0) ? f.Targets : mf.Targets;
                    if (!AppliesToTarget(eff, editionTag)) continue;
                    map[f.Path] = new SignedHotfixOverrideEntry { Path = f.Path, Size = f.Size, Sha256 = f.Sha256 };
                }
                return new SignedHotfixOverrides
                {
                    Id = mf.Id,
                    Version = mf.Version,
                    HasLocalSpire = mf.HasLocalSpire,
                    Files = map
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static GameHotfixManifest ParseManifest(IDictionary<string, object> parsed, byte[] rawManifest, byte[] rawSig)
        {
            long schema = ReadLong(parsed, "schema");
            if (schema != 1)
                throw new InvalidDataException("不支持的游戏热更新清单 schema。");

            string id = ReadStr(parsed, "id").Trim();
            if (!IdRx.IsMatch(id))
                throw new InvalidDataException("游戏热更新清单 id 无效：" + id);

            string version = ReadStr(parsed, "version").Trim();
            if (!VersionRx.IsMatch(version))
                throw new InvalidDataException("游戏热更新清单版本号无效：" + version);

            string notes = parsed.ContainsKey("notes") && parsed["notes"] is string
                ? ((string)parsed["notes"]).Trim()
                : String.Empty;
            if (notes.Length > 512) notes = notes.Substring(0, 512);

            List<string> targets = ReadTargets(parsed, "targets", required: true);
            bool hasLocalSpire = parsed.ContainsKey("has_local_spire") && parsed["has_local_spire"] is bool && (bool)parsed["has_local_spire"];

            var files = new List<HotfixFileEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object rawFilesObj;
            if (!parsed.TryGetValue("files", out rawFilesObj) || !(rawFilesObj is object[]))
                throw new InvalidDataException("游戏热更新清单缺少 files 数组。");
            var rawFiles = (object[])rawFilesObj;
            if (rawFiles.Length > MaxFiles)
                throw new InvalidDataException("游戏热更新文件数量超出限制。");

            foreach (object item in rawFiles)
            {
                var rec = item as IDictionary<string, object>;
                if (rec == null) throw new InvalidDataException("游戏热更新文件项格式无效。");
                string relPath = Feed.SafeRelative(ReadStr(rec, "path"));
                if (IsForbiddenHotfixPath(relPath) || !seen.Add(relPath))
                    throw new InvalidDataException("游戏热更新包含禁止或重复路径：" + relPath);
                long size = ReadLong(rec, "size");
                if (size < 0 || size > MaxSingleFileBytes)
                    throw new InvalidDataException("游戏热更新单文件大小超限：" + relPath);
                string sha = ReadStr(rec, "sha256").Trim().ToLowerInvariant();
                if (!HashRx.IsMatch(sha))
                    throw new InvalidDataException("游戏热更新文件 SHA-256 无效：" + relPath);
                string url = ReadStr(rec, "url").Trim();
                if (String.IsNullOrWhiteSpace(url) || url.Length > 512)
                    throw new InvalidDataException("游戏热更新文件下载地址无效：" + relPath);
                string mirrorUrl = null;
                if (rec.ContainsKey("mirror_url") && rec["mirror_url"] is string)
                {
                    string mu = ((string)rec["mirror_url"]).Trim();
                    if (mu.Length > 0)
                    {
                        if (mu.Length > 512)
                            throw new InvalidDataException("游戏热更新镜像下载地址无效：" + relPath);
                        mirrorUrl = mu;
                    }
                }
                string gzUrl = null;
                string gzMirrorUrl = null;
                long gzSize = 0;
                string gzSha = null;
                if (rec.ContainsKey("gz_url") && rec["gz_url"] is string)
                {
                    string gu = ((string)rec["gz_url"]).Trim();
                    if (gu.Length > 0)
                    {
                        if (gu.Length > 512)
                            throw new InvalidDataException("游戏热更新压缩下载地址无效：" + relPath);
                        long gs = ReadLong(rec, "gz_size");
                        if (gs <= 0 || gs > MaxSingleFileBytes)
                            throw new InvalidDataException("游戏热更新压缩大小无效：" + relPath);
                        gzUrl = gu;
                        gzSize = gs;
                        if (rec.ContainsKey("gz_mirror_url") && rec["gz_mirror_url"] is string)
                        {
                            string gmu = ((string)rec["gz_mirror_url"]).Trim();
                            if (gmu.Length > 0)
                            {
                                if (gmu.Length > 512)
                                    throw new InvalidDataException("游戏热更新压缩镜像地址无效：" + relPath);
                                gzMirrorUrl = gmu;
                            }
                        }
                        if (rec.ContainsKey("gz_sha256") && rec["gz_sha256"] is string)
                        {
                            string gsh = ((string)rec["gz_sha256"]).Trim().ToLowerInvariant();
                            if (gsh.Length > 0)
                            {
                                if (!HashRx.IsMatch(gsh))
                                    throw new InvalidDataException("游戏热更新压缩 SHA-256 无效：" + relPath);
                                gzSha = gsh;
                            }
                        }
                    }
                }
                List<string> fileTargets = ReadTargets(rec, "targets", required: false);
                string trustModId = null;
                if (rec.ContainsKey("trust_mod_id") && rec["trust_mod_id"] is string)
                {
                    string tm = ((string)rec["trust_mod_id"]).Trim();
                    if (tm.Length > 0)
                    {
                        if (!ModIdRx.IsMatch(tm))
                            throw new InvalidDataException("游戏热更新 trust_mod_id 格式无效：" + tm);
                        trustModId = tm;
                    }
                }
                files.Add(new HotfixFileEntry
                {
                    Path = relPath,
                    Size = size,
                    Sha256 = sha,
                    Url = url,
                    MirrorUrl = mirrorUrl,
                    GzUrl = gzUrl,
                    GzMirrorUrl = gzMirrorUrl,
                    GzSize = gzSize,
                    GzSha256 = gzSha,
                    Targets = fileTargets,
                    TrustModId = trustModId
                });
            }

            var deletes = new List<string>();
            if (parsed.ContainsKey("delete"))
            {
                var rawDel = parsed["delete"] as object[];
                if (rawDel == null || rawDel.Length > MaxFiles)
                    throw new InvalidDataException("游戏热更新 delete 列表无效。");
                foreach (object d in rawDel)
                {
                    string rel = Feed.SafeRelative(d as string);
                    if (IsForbiddenHotfixPath(rel) || seen.Contains(rel))
                        throw new InvalidDataException("游戏热更新包含非法或冲突删除路径：" + rel);
                    deletes.Add(rel);
                }
            }

            return new GameHotfixManifest
            {
                Id = id,
                Version = version,
                Notes = notes,
                Targets = targets,
                HasLocalSpire = hasLocalSpire,
                Files = files,
                Delete = deletes,
                RawManifestBytes = rawManifest,
                RawSignatureBytes = rawSig
            };
        }

        private static bool IsForbiddenHotfixPath(string normalizedPath)
        {
            foreach (string exact in ForbiddenExact)
                if (String.Equals(normalizedPath, exact, StringComparison.OrdinalIgnoreCase))
                    return true;
            foreach (string prefix in ForbiddenPrefixes)
                if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static bool AppliesToTarget(List<string> targets, string editionTag)
        {
            if (targets == null || targets.Count == 0) return true;
            foreach (string t in targets)
            {
                if (String.Equals(t, "all", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(t, editionTag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool FileMatches(string path, long expectedSize, string expectedSha256, CancellationToken token)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length != expectedSize) return false;
                    using (var sha = SHA256.Create())
                    {
                        byte[] buf = new byte[128 * 1024];
                        int n;
                        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buf, 0, n, null, 0);
                        }
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        string actual = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                        return String.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void EnsureGameNotRunningInRoot(string gameRoot, string actionLabel = "执行热更新")
        {
            string normRoot = Path.GetFullPath(gameRoot).TrimEnd('\\') + "\\";
            string[] names = { "r5apex_dx12", "Tournament Map Host" };
            foreach (string procName in names)
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(procName))
                    {
                        try
                        {
                            string exe = p.MainModule != null ? p.MainModule.FileName : null;
                            if (!String.IsNullOrEmpty(exe) &&
                                Path.GetFullPath(exe).StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidOperationException("检测到游戏正在运行，请先关闭游戏窗口后再" + actionLabel + "。");
                            }
                        }
                        catch (InvalidOperationException) { throw; }
                        catch (Exception) { }
                        finally { p.Dispose(); }
                    }
                }
                catch (InvalidOperationException) { throw; }
                catch (Exception) { }
            }
        }

        private static void EnsureFileWritableIfExists(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
            }
            catch (IOException ex)
            {
                throw new IOException("目标文件正在被占用（请先关闭游戏再重试热更新）：" + Path.GetFileName(path), ex);
            }
        }

        private static void PersistSignedReceipt(string gameRoot, GameHotfixManifest manifest)
        {
            if (manifest.RawManifestBytes == null || manifest.RawSignatureBytes == null) return;
            string dir = Path.Combine(gameRoot, ReceiptDirName);
            Directory.CreateDirectory(dir);
            WriteAtomic(Path.Combine(dir, ManifestFileName), manifest.RawManifestBytes);
            WriteAtomic(Path.Combine(dir, SignatureFileName), manifest.RawSignatureBytes);
        }

        private static void WriteAtomic(string path, byte[] data)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception) { }
            }
        }

        private static void TrustPatchedMods(string gameRoot, string editionTag, List<HotfixFileEntry> patched)
        {
            string ctl = Path.Combine(gameRoot, "reaper", "reaper_ctl.exe");
            if (!File.Exists(ctl)) return;
            var modIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HotfixFileEntry f in patched)
                if (!String.IsNullOrEmpty(f.TrustModId)) modIds.Add(f.TrustModId);
            foreach (string modId in modIds)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = ctl,
                        Arguments = "trust-add " + modId + " --root \"" + gameRoot + "\" --role client --edition " + editionTag +
                            " --safe --first-party --source r5m-v1-hotfix",
                        WorkingDirectory = gameRoot,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (Process p = Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(15000);
                    }
                }
                catch (Exception) { }
            }
        }

        private static void ReapplyReaperIfManifestOnly(string gameRoot, string editionTag, List<HotfixFileEntry> patched)
        {
            string ctl = Path.Combine(gameRoot, "reaper", "reaper_ctl.exe");
            if (!File.Exists(ctl)) return;
            bool touchedReaperMods = false;
            bool touchedAppliedOutputs = false;
            foreach (HotfixFileEntry f in patched)
            {
                if (f.Path.StartsWith("reaper/mods/", StringComparison.OrdinalIgnoreCase))
                    touchedReaperMods = true;
                else if (f.Path.StartsWith("platform/", StringComparison.OrdinalIgnoreCase) ||
                         f.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                    touchedAppliedOutputs = true;
            }
            if (!touchedReaperMods || touchedAppliedOutputs) return;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ctl,
                    Arguments = "apply --root \"" + gameRoot + "\" --role client --edition " + editionTag,
                    WorkingDirectory = gameRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(30000);
                }
            }
            catch (Exception) { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception) { }
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            int offset = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }

        private static List<string> ReadTargets(IDictionary<string, object> map, string key, bool required)
        {
            object raw;
            if (!map.TryGetValue(key, out raw))
            {
                if (required) throw new InvalidDataException("游戏热更新清单缺少字段：" + key);
                return null;
            }
            var arr = raw as object[];
            if (arr == null || arr.Length == 0 || arr.Length > 8)
                throw new InvalidDataException("游戏热更新清单 targets 格式无效。");
            var list = new List<string>(arr.Length);
            foreach (object item in arr)
            {
                string s = (item as string ?? String.Empty).Trim().ToLowerInvariant();
                if (s != "neon-r3" && s != "full-s30" && s != "all")
                    throw new InvalidDataException("不支持的热更新目标类型：" + s);
                list.Add(s);
            }
            return list;
        }

        private static string ReadStr(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v) || !(v is string))
                throw new InvalidDataException("游戏热更新清单缺少字符串字段：" + key);
            return (string)v;
        }

        private static long ReadLong(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v))
                throw new InvalidDataException("游戏热更新清单缺少整数字段：" + key);
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            throw new InvalidDataException("游戏热更新清单字段类型错误：" + key);
        }

        // ====================================================================
        // PERSISTENT ROLLBACK SNAPSHOT, ATOMIC ROLLBACK & SKIP MARKER
        // ====================================================================
        private static HotfixRollbackSnapshot StageRollbackSnapshotBeforeCommit(
            string gameRoot,
            string receiptRoot,
            string rbStagingDir,
            GameHotfixPlan plan,
            GameHotfixManifest newManifest,
            CancellationToken token)
        {
            string rbFilesDir = Path.Combine(rbStagingDir, RollbackFilesSubdir);
            string rbMetaDir = Path.Combine(rbStagingDir, RollbackMetaSubdir);
            Directory.CreateDirectory(rbStagingDir);
            Directory.CreateDirectory(rbFilesDir);
            Directory.CreateDirectory(rbMetaDir);

            string prevManifestPath = Path.Combine(receiptRoot, ManifestFileName);
            string prevSigPath = Path.Combine(receiptRoot, SignatureFileName);
            string prevTrustPath = Path.Combine(gameRoot, "reaper", "trust.json");
            EnsureFileWritableIfExists(prevManifestPath);
            EnsureFileWritableIfExists(prevSigPath);
            EnsureFileWritableIfExists(prevTrustPath);

            string fromId = String.Empty;
            string fromVersion = String.Empty;
            bool hadPrevManifest = File.Exists(prevManifestPath);
            string prevManifestSha = String.Empty;
            long prevManifestSize = 0;
            if (hadPrevManifest)
            {
                TryReadManifestIdVersion(prevManifestPath, out fromId, out fromVersion);
                CopyPhysicalAndHash(prevManifestPath, Path.Combine(rbMetaDir, ManifestFileName),
                    token, out prevManifestSize, out prevManifestSha);
            }

            bool hadPrevSig = File.Exists(prevSigPath);
            string prevSigSha = String.Empty;
            long prevSigSize = 0;
            if (hadPrevSig)
            {
                CopyPhysicalAndHash(prevSigPath, Path.Combine(rbMetaDir, SignatureFileName),
                    token, out prevSigSize, out prevSigSha);
            }

            bool hadPrevTrust = File.Exists(prevTrustPath);
            string prevTrustSha = String.Empty;
            long prevTrustSize = 0;
            if (hadPrevTrust)
            {
                CopyPhysicalAndHash(prevTrustPath, Path.Combine(rbMetaDir, "trust.json"),
                    token, out prevTrustSize, out prevTrustSha);
            }

            var overwritten = new List<HotfixRollbackFileRecord>();
            var deleted = new List<HotfixRollbackFileRecord>();
            var created = new List<string>();
            int bakIdx = 0;

            foreach (HotfixFileEntry entry in plan.PendingFiles)
            {
                token.ThrowIfCancellationRequested();
                string dest = Path.Combine(gameRoot, entry.Path.Replace('/', '\\'));
                if (File.Exists(dest))
                {
                    string bakName = (bakIdx++).ToString("D4", CultureInfo.InvariantCulture) + ".bak";
                    string bakFull = Path.Combine(rbFilesDir, bakName);
                    long oldSize;
                    string oldSha;
                    CopyPhysicalAndHash(dest, bakFull, token, out oldSize, out oldSha);
                    overwritten.Add(new HotfixRollbackFileRecord
                    {
                        Path = entry.Path,
                        Backup = RollbackFilesSubdir + "/" + bakName,
                        Sha256 = oldSha,
                        Size = oldSize
                    });
                }
                else
                {
                    created.Add(entry.Path);
                }
            }

            foreach (string delRel in plan.PendingDeletes)
            {
                token.ThrowIfCancellationRequested();
                string dest = Path.Combine(gameRoot, delRel.Replace('/', '\\'));
                if (File.Exists(dest))
                {
                    string bakName = (bakIdx++).ToString("D4", CultureInfo.InvariantCulture) + ".bak";
                    string bakFull = Path.Combine(rbFilesDir, bakName);
                    long oldSize;
                    string oldSha;
                    CopyPhysicalAndHash(dest, bakFull, token, out oldSize, out oldSha);
                    deleted.Add(new HotfixRollbackFileRecord
                    {
                        Path = delRel,
                        Backup = RollbackFilesSubdir + "/" + bakName,
                        Sha256 = oldSha,
                        Size = oldSize
                    });
                }
            }

            var snapshot = new HotfixRollbackSnapshot
            {
                Schema = RollbackSchemaV1,
                CreatedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                EditionTag = plan.EditionTag ?? DetectEditionTag(gameRoot),
                FromId = fromId ?? String.Empty,
                FromVersion = fromVersion ?? String.Empty,
                ToId = newManifest.Id,
                ToVersion = newManifest.Version,
                HadPrevManifest = hadPrevManifest,
                HadPrevSig = hadPrevSig,
                HadPrevTrust = hadPrevTrust,
                PrevManifestSha256 = prevManifestSha,
                PrevManifestSize = prevManifestSize,
                PrevSigSha256 = prevSigSha,
                PrevSigSize = prevSigSize,
                PrevTrustSha256 = prevTrustSha,
                PrevTrustSize = prevTrustSize,
                OverwrittenFiles = overwritten,
                DeletedFiles = deleted,
                CreatedFiles = created
            };

            byte[] snapshotBytes = new UTF8Encoding(false).GetBytes(SerializeSnapshot(snapshot) + "\n");
            WriteAtomic(Path.Combine(rbStagingDir, RollbackSnapshotFileName), snapshotBytes);
            return snapshot;
        }

        private static void CommitRollbackSnapshot(string receiptRoot, string rbStagingDir, string sessionId,
            HotfixRollbackSnapshot snapshot)
        {
            string rbRoot = Path.Combine(receiptRoot, RollbackDirName);
            Directory.CreateDirectory(rbRoot);
            string lastDir = Path.Combine(rbRoot, RollbackLastName);
            string oldLastDir = Path.Combine(rbRoot, "last-old-" + sessionId);
            bool movedOld = false;
            try
            {
                if (Directory.Exists(lastDir))
                {
                    Directory.Move(lastDir, oldLastDir);
                    movedOld = true;
                }
                Directory.Move(rbStagingDir, lastDir);
            }
            catch
            {
                if (movedOld && !Directory.Exists(lastDir) && Directory.Exists(oldLastDir))
                {
                    try { Directory.Move(oldLastDir, lastDir); }
                    catch (Exception) { }
                }
                throw;
            }
            if (movedOld)
                TryDeleteDirectory(oldLastDir);

            // Applying any hotfix clears any prior skip marker
            TryDeleteFile(Path.Combine(rbRoot, RollbackSkipFileName));
        }

        internal static HotfixSkipRecord TryReadSkipRecord(string gameRoot)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return null;
            try
            {
                string skipPath = Path.Combine(gameRoot, ReceiptDirName, RollbackDirName, RollbackSkipFileName);
                if (!File.Exists(skipPath) || IsReparsePoint(skipPath)) return null;
                if (new FileInfo(skipPath).Length > 64 * 1024) return null;
                string raw = DecodeUtf8(File.ReadAllBytes(skipPath));
                var ser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024, RecursionLimit = 8 };
                var map = ser.DeserializeObject(raw) as IDictionary<string, object>;
                if (map == null) return null;
                string skippedId = ReadOptionalStr(map, "skipped_id").Trim();
                string skippedVer = ReadOptionalStr(map, "skipped_version").Trim();
                if (!IdRx.IsMatch(skippedId) || !VersionRx.IsMatch(skippedVer)) return null;
                return new HotfixSkipRecord
                {
                    Schema = ReadOptionalStr(map, "schema").Trim(),
                    SkippedId = skippedId,
                    SkippedVersion = skippedVer,
                    RolledBackToId = ReadOptionalStr(map, "rolled_back_to_id").Trim(),
                    RolledBackToVersion = ReadOptionalStr(map, "rolled_back_to_version").Trim(),
                    RolledBackUtc = ReadOptionalStr(map, "rolled_back_utc").Trim()
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static void ClearSkipMarker(string gameRoot)
        {
            if (String.IsNullOrWhiteSpace(gameRoot)) return;
            string skipPath = Path.Combine(gameRoot, ReceiptDirName, RollbackDirName, RollbackSkipFileName);
            TryDeleteFile(skipPath);
        }

        internal static HotfixRollbackSnapshot TryInspectRollbackSnapshot(string gameRoot)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return null;
            try
            {
                string normRoot = NormalizeRootWithSlash(gameRoot);
                string receiptRoot = Path.Combine(gameRoot, ReceiptDirName);
                string rbRoot = Path.Combine(receiptRoot, RollbackDirName);
                string lastDir = Path.Combine(rbRoot, RollbackLastName);
                string snapshotPath = Path.Combine(lastDir, RollbackSnapshotFileName);
                if (!Directory.Exists(lastDir) || !File.Exists(snapshotPath)) return null;
                if (IsReparsePoint(receiptRoot) || IsReparsePoint(rbRoot) || IsReparsePoint(lastDir) || IsReparsePoint(snapshotPath))
                    return null;
                if (new FileInfo(snapshotPath).Length > MaxRollbackSnapshotBytes) return null;

                string raw = DecodeUtf8(File.ReadAllBytes(snapshotPath));
                HotfixRollbackSnapshot snap = ParseAndValidateSnapshot(normRoot, lastDir, raw);
                if (!QuickVerifySnapshotArtifacts(lastDir, snap))
                    return null;
                return snap;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static HotfixRollbackResult RollbackLast(string gameRoot, CancellationToken token,
            Action<string, long, long> progress)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                throw new DirectoryNotFoundException("游戏目录不存在：" + gameRoot);

            token.ThrowIfCancellationRequested();
            EnsureGameNotRunningInRoot(gameRoot, "执行更新回退");

            string normRoot = NormalizeRootWithSlash(gameRoot);
            string receiptRoot = Path.Combine(gameRoot, ReceiptDirName);
            string rbRoot = Path.Combine(receiptRoot, RollbackDirName);
            string lastDir = Path.Combine(rbRoot, RollbackLastName);
            string snapshotPath = Path.Combine(lastDir, RollbackSnapshotFileName);
            if (!Directory.Exists(lastDir) || !File.Exists(snapshotPath))
                throw new InvalidOperationException("没有可回退的最近热更新快照。");

            AssertNotReparsePoint(receiptRoot);
            AssertNotReparsePoint(rbRoot);
            AssertNotReparsePoint(lastDir);
            AssertNotReparsePoint(snapshotPath);
            if (new FileInfo(snapshotPath).Length > MaxRollbackSnapshotBytes)
                throw new InvalidDataException("回退快照文件体积异常。");

            string raw = DecodeUtf8(File.ReadAllBytes(snapshotPath));
            HotfixRollbackSnapshot snap = ParseAndValidateSnapshot(normRoot, lastDir, raw);

            int totalChecks = snap.OverwrittenFiles.Count + snap.DeletedFiles.Count +
                              (snap.HadPrevManifest ? 1 : 0) + (snap.HadPrevSig ? 1 : 0) + (snap.HadPrevTrust ? 1 : 0);
            int totalSteps = Math.Max(1, totalChecks + snap.TotalAffectedCount + 1);
            int step = 0;

            // 1. Pre-flight cryptographic & physical-link integrity checks before touching ANY game file
            var restoreItems = new List<Tuple<string, string, HotfixRollbackFileRecord>>(); // (bakFull, destFull, rec)
            var allBackupLists = new List<HotfixRollbackFileRecord>(snap.OverwrittenFiles.Count + snap.DeletedFiles.Count);
            allBackupLists.AddRange(snap.OverwrittenFiles);
            allBackupLists.AddRange(snap.DeletedFiles);

            foreach (HotfixRollbackFileRecord rec in allBackupLists)
            {
                token.ThrowIfCancellationRequested();
                if (progress != null)
                    progress("正在校验回退备份：" + rec.Path, step, totalSteps);
                string bakFull = ResolveSafeChildPath(lastDir, rec.Backup, RollbackFilesSubdir + "/");
                string destFull = ResolveSafeChildPath(gameRoot, rec.Path, null);
                AssertPhysicalSingleLink(bakFull);
                if (!FileMatches(bakFull, rec.Size, rec.Sha256, token))
                    throw new InvalidDataException("回退快照备份校验未通过（SHA-256 或大小不匹配）：" + rec.Path);
                EnsureFileWritableIfExists(destFull);
                restoreItems.Add(Tuple.Create(bakFull, destFull, rec));
                step++;
            }

            var createdDestPaths = new List<string>(snap.CreatedFiles.Count);
            foreach (string createdRel in snap.CreatedFiles)
            {
                token.ThrowIfCancellationRequested();
                string destFull = ResolveSafeChildPath(gameRoot, createdRel, null);
                EnsureFileWritableIfExists(destFull);
                createdDestPaths.Add(destFull);
            }

            string metaDir = Path.Combine(lastDir, RollbackMetaSubdir);
            if (Directory.Exists(metaDir)) AssertNotReparsePoint(metaDir);

            string metaManifest = Path.Combine(metaDir, ManifestFileName);
            string metaSig = Path.Combine(metaDir, SignatureFileName);
            string metaTrust = Path.Combine(metaDir, "trust.json");
            string liveManifest = Path.Combine(receiptRoot, ManifestFileName);
            string liveSig = Path.Combine(receiptRoot, SignatureFileName);
            string liveTrust = Path.Combine(gameRoot, "reaper", "trust.json");

            if (snap.HadPrevManifest)
            {
                AssertPhysicalSingleLink(metaManifest);
                if (!String.IsNullOrEmpty(snap.PrevManifestSha256) &&
                    !FileMatches(metaManifest, snap.PrevManifestSize, snap.PrevManifestSha256, token))
                    throw new InvalidDataException("回退快照中的历史 manifest.json 校验失败。");
                step++;
            }
            if (snap.HadPrevSig)
            {
                AssertPhysicalSingleLink(metaSig);
                if (!String.IsNullOrEmpty(snap.PrevSigSha256) &&
                    !FileMatches(metaSig, snap.PrevSigSize, snap.PrevSigSha256, token))
                    throw new InvalidDataException("回退快照中的历史 manifest.json.sig 校验失败。");
                step++;
            }
            if (snap.HadPrevTrust)
            {
                AssertPhysicalSingleLink(metaTrust);
                if (!String.IsNullOrEmpty(snap.PrevTrustSha256) &&
                    !FileMatches(metaTrust, snap.PrevTrustSize, snap.PrevTrustSha256, token))
                    throw new InvalidDataException("回退快照中的历史 reaper/trust.json 校验失败。");
                step++;
            }
            EnsureFileWritableIfExists(liveManifest);
            EnsureFileWritableIfExists(liveSig);
            EnsureFileWritableIfExists(liveTrust);

            token.ThrowIfCancellationRequested();

            // 2. Atomic restore with full reverse-order undo on any mid-operation I/O failure
            string sid = Guid.NewGuid().ToString("N").Substring(0, 12);
            string undoDir = Path.Combine(receiptRoot, RollbackUndoPrefix + sid);
            Directory.CreateDirectory(undoDir);
            var undoOps = new List<Tuple<string, string, bool>>(); // (livePath, undoBakOrNull, wasCreatedByRollback)
            var candidateEmptyDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var createdTempFiles = new List<string>();
            int restoredCount = 0;
            int deletedCreatedCount = 0;
            int undoIdx = 0;

            try
            {
                foreach (Tuple<string, string, HotfixRollbackFileRecord> item in restoreItems)
                {
                    string bakFull = item.Item1;
                    string destFull = item.Item2;
                    HotfixRollbackFileRecord rec = item.Item3;
                    if (progress != null)
                        progress("正在恢复文件：" + rec.Path, step, totalSteps);

                    string parent = Path.GetDirectoryName(destFull);
                    if (!String.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                        Directory.CreateDirectory(parent);

                    string tmpDest = destFull + ".rb." + sid + ".tmp";
                    createdTempFiles.Add(tmpDest);
                    CopyPhysicalStream(bakFull, tmpDest);
                    AssertPhysicalSingleLink(tmpDest);

                    string undoBak = null;
                    bool wasAbsent = true;
                    if (File.Exists(destFull))
                    {
                        undoBak = Path.Combine(undoDir, "u_" + (undoIdx++).ToString(CultureInfo.InvariantCulture) + ".bak");
                        ClearReadOnly(destFull);
                        File.Move(destFull, undoBak);
                        wasAbsent = false;
                    }
                    File.Move(tmpDest, destFull);
                    createdTempFiles.Remove(tmpDest);
                    undoOps.Add(Tuple.Create(destFull, undoBak, wasAbsent));
                    restoredCount++;
                    step++;
                }

                for (int i = 0; i < createdDestPaths.Count; i++)
                {
                    string destFull = createdDestPaths[i];
                    string rel = snap.CreatedFiles[i];
                    if (progress != null)
                        progress("正在清理新增文件：" + rel, step, totalSteps);

                    if (File.Exists(destFull))
                    {
                        string undoBak = Path.Combine(undoDir, "c_" + (undoIdx++).ToString(CultureInfo.InvariantCulture) + ".bak");
                        ClearReadOnly(destFull);
                        File.Move(destFull, undoBak);
                        undoOps.Add(Tuple.Create(destFull, undoBak, false));
                        deletedCreatedCount++;
                        string parent = Path.GetDirectoryName(destFull);
                        if (!String.IsNullOrEmpty(parent)) candidateEmptyDirs.Add(parent);
                    }
                    step++;
                }

                if (progress != null)
                    progress("正在恢复热更新回执与插件信任配置…", step, totalSteps);

                // Restore manifest.json
                RestoreSingleMetadataFile(metaManifest, liveManifest, snap.HadPrevManifest, undoDir, sid,
                    ref undoIdx, undoOps, createdTempFiles);
                // Restore manifest.json.sig
                RestoreSingleMetadataFile(metaSig, liveSig, snap.HadPrevSig, undoDir, sid,
                    ref undoIdx, undoOps, createdTempFiles);
                // Restore reaper/trust.json
                RestoreSingleMetadataFile(metaTrust, liveTrust, snap.HadPrevTrust, undoDir, sid,
                    ref undoIdx, undoOps, createdTempFiles);
            }
            catch
            {
                foreach (string tmp in createdTempFiles)
                    TryDeleteFile(tmp);
                for (int i = undoOps.Count - 1; i >= 0; i--)
                {
                    var op = undoOps[i];
                    try
                    {
                        if (File.Exists(op.Item1))
                        {
                            ClearReadOnly(op.Item1);
                            File.Delete(op.Item1);
                        }
                        if (op.Item2 != null && File.Exists(op.Item2))
                        {
                            string pdir = Path.GetDirectoryName(op.Item1);
                            if (!String.IsNullOrEmpty(pdir) && !Directory.Exists(pdir))
                                Directory.CreateDirectory(pdir);
                            File.Move(op.Item2, op.Item1);
                        }
                    }
                    catch (Exception) { }
                }
                TryDeleteDirectory(undoDir);
                throw;
            }

            // 3. Post-commit cleanup: empty directories, reaper apply (only if manifest-only), skip.json, consume last
            PruneEmptyDirectoriesToRoot(normRoot, candidateEmptyDirs);

            var syntheticReaperEntries = new List<HotfixFileEntry>();
            foreach (HotfixRollbackFileRecord rec in allBackupLists)
                syntheticReaperEntries.Add(new HotfixFileEntry { Path = rec.Path });
            foreach (string createdRel in snap.CreatedFiles)
                syntheticReaperEntries.Add(new HotfixFileEntry { Path = createdRel });
            ReapplyReaperIfManifestOnly(gameRoot, snap.EditionTag ?? DetectEditionTag(gameRoot), syntheticReaperEntries);

            var skip = new HotfixSkipRecord
            {
                Schema = RollbackSkipSchemaV1,
                SkippedId = snap.ToId,
                SkippedVersion = snap.ToVersion,
                RolledBackToId = snap.FromId ?? String.Empty,
                RolledBackToVersion = snap.FromVersion ?? String.Empty,
                RolledBackUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            };
            byte[] skipBytes = new UTF8Encoding(false).GetBytes(SerializeSkipRecord(skip) + "\n");
            WriteAtomic(Path.Combine(rbRoot, RollbackSkipFileName), skipBytes);

            // Consume rollback\last cleanly (move first so repeat call sees NONE immediately, then delete)
            string consumedDir = Path.Combine(rbRoot, "last-consumed-" + sid);
            try
            {
                Directory.Move(lastDir, consumedDir);
                TryDeleteDirectory(consumedDir);
            }
            catch (Exception)
            {
                TryDeleteDirectory(lastDir);
            }
            TryDeleteDirectory(undoDir);

            if (progress != null)
                progress("热更新回退完成", totalSteps, totalSteps);

            return new HotfixRollbackResult
            {
                FromId = snap.FromId ?? String.Empty,
                FromVersion = snap.FromVersion ?? String.Empty,
                ToId = snap.ToId,
                ToVersion = snap.ToVersion,
                RestoredCount = restoredCount,
                DeletedCreatedCount = deletedCreatedCount
            };
        }

        private static void RestoreSingleMetadataFile(
            string metaSrcPath,
            string liveDestPath,
            bool hadPrev,
            string undoDir,
            string sid,
            ref int undoIdx,
            List<Tuple<string, string, bool>> undoOps,
            List<string> createdTempFiles)
        {
            string undoBak = null;
            bool wasAbsent = true;
            if (File.Exists(liveDestPath))
            {
                undoBak = Path.Combine(undoDir, "m_" + (undoIdx++).ToString(CultureInfo.InvariantCulture) + ".bak");
                ClearReadOnly(liveDestPath);
                File.Move(liveDestPath, undoBak);
                wasAbsent = false;
            }
            if (hadPrev)
            {
                string parent = Path.GetDirectoryName(liveDestPath);
                if (!String.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);
                string tmp = liveDestPath + ".rb." + sid + ".tmp";
                createdTempFiles.Add(tmp);
                CopyPhysicalStream(metaSrcPath, tmp);
                AssertPhysicalSingleLink(tmp);
                File.Move(tmp, liveDestPath);
                createdTempFiles.Remove(tmp);
                undoOps.Add(Tuple.Create(liveDestPath, undoBak, wasAbsent));
            }
            else if (!wasAbsent)
            {
                undoOps.Add(Tuple.Create(liveDestPath, undoBak, false));
            }
        }

        private static HotfixRollbackSnapshot ParseAndValidateSnapshot(string normGameRootWithSlash, string lastDir, string rawJson)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = MaxRollbackSnapshotBytes, RecursionLimit = 16 };
            var map = ser.DeserializeObject(rawJson) as IDictionary<string, object>;
            if (map == null)
                throw new InvalidDataException("回退快照 JSON 格式无效。");

            string schema = ReadStr(map, "schema").Trim();
            if (!String.Equals(schema, RollbackSchemaV1, StringComparison.Ordinal))
                throw new InvalidDataException("不支持的回退快照 schema：" + schema);

            string toId = ReadStr(map, "to_id").Trim();
            string toVersion = ReadStr(map, "to_version").Trim();
            if (!IdRx.IsMatch(toId) || !VersionRx.IsMatch(toVersion))
                throw new InvalidDataException("回退快照目标版本信息无效。");

            bool hadPrevManifest = ReadBool(map, "had_prev_manifest");
            bool hadPrevSig = ReadBool(map, "had_prev_sig");
            bool hadPrevTrust = ReadBool(map, "had_prev_trust");

            string fromId = ReadOptionalStr(map, "from_id").Trim();
            string fromVersion = ReadOptionalStr(map, "from_version").Trim();
            if (!String.IsNullOrEmpty(fromId) && !IdRx.IsMatch(fromId))
                throw new InvalidDataException("回退快照来源 id 无效。");
            if (!String.IsNullOrEmpty(fromVersion) && !VersionRx.IsMatch(fromVersion))
                throw new InvalidDataException("回退快照来源版本号无效。");

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenBackups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<HotfixRollbackFileRecord> overwritten = ReadRollbackRecords(
                map, "overwritten_files", normGameRootWithSlash, lastDir, seenPaths, seenBackups);
            List<HotfixRollbackFileRecord> deleted = ReadRollbackRecords(
                map, "deleted_files", normGameRootWithSlash, lastDir, seenPaths, seenBackups);

            var created = new List<string>();
            object rawCreatedObj;
            if (!map.TryGetValue("created_files", out rawCreatedObj) || !(rawCreatedObj is object[]))
                throw new InvalidDataException("回退快照缺少 created_files 数组。");
            var rawCreated = (object[])rawCreatedObj;
            if (rawCreated.Length > MaxFiles)
                throw new InvalidDataException("回退快照 created_files 数量超出限制。");
            foreach (object c in rawCreated)
            {
                string rawRel = c as string;
                string rel = ValidateSafeTargetPath(normGameRootWithSlash, rawRel);
                if (!seenPaths.Add(rel))
                    throw new InvalidDataException("回退快照包含重复路径：" + rel);
                created.Add(rel);
            }

            return new HotfixRollbackSnapshot
            {
                Schema = schema,
                CreatedUtc = ReadOptionalStr(map, "created_utc").Trim(),
                EditionTag = ReadOptionalStr(map, "edition_tag").Trim(),
                FromId = fromId,
                FromVersion = fromVersion,
                ToId = toId,
                ToVersion = toVersion,
                HadPrevManifest = hadPrevManifest,
                HadPrevSig = hadPrevSig,
                HadPrevTrust = hadPrevTrust,
                PrevManifestSha256 = ReadOptionalStr(map, "prev_manifest_sha256").Trim().ToLowerInvariant(),
                PrevManifestSize = ReadOptionalLong(map, "prev_manifest_size"),
                PrevSigSha256 = ReadOptionalStr(map, "prev_sig_sha256").Trim().ToLowerInvariant(),
                PrevSigSize = ReadOptionalLong(map, "prev_sig_size"),
                PrevTrustSha256 = ReadOptionalStr(map, "prev_trust_sha256").Trim().ToLowerInvariant(),
                PrevTrustSize = ReadOptionalLong(map, "prev_trust_size"),
                OverwrittenFiles = overwritten,
                DeletedFiles = deleted,
                CreatedFiles = created
            };
        }

        private static List<HotfixRollbackFileRecord> ReadRollbackRecords(
            IDictionary<string, object> map,
            string key,
            string normGameRootWithSlash,
            string lastDir,
            HashSet<string> seenPaths,
            HashSet<string> seenBackups)
        {
            object rawObj;
            if (!map.TryGetValue(key, out rawObj) || !(rawObj is object[]))
                throw new InvalidDataException("回退快照缺少数组字段：" + key);
            var arr = (object[])rawObj;
            if (arr.Length > MaxFiles)
                throw new InvalidDataException("回退快照文件数量超出限制：" + key);

            var list = new List<HotfixRollbackFileRecord>(arr.Length);
            foreach (object item in arr)
            {
                var rec = item as IDictionary<string, object>;
                if (rec == null)
                    throw new InvalidDataException("回退快照文件记录格式无效：" + key);

                string rel = ValidateSafeTargetPath(normGameRootWithSlash, ReadStr(rec, "path"));
                if (!seenPaths.Add(rel))
                    throw new InvalidDataException("回退快照包含重复路径：" + rel);

                string bakRel = Feed.SafeRelative(ReadStr(rec, "backup"));
                if (!bakRel.StartsWith(RollbackFilesSubdir + "/", StringComparison.OrdinalIgnoreCase) ||
                    bakRel.IndexOf('/', RollbackFilesSubdir.Length + 1) >= 0)
                    throw new InvalidDataException("回退快照备份相对路径无效：" + bakRel);
                ResolveSafeChildPath(lastDir, bakRel, RollbackFilesSubdir + "/");
                if (!seenBackups.Add(bakRel))
                    throw new InvalidDataException("回退快照包含重复备份引用：" + bakRel);

                long size = ReadLong(rec, "size");
                if (size < 0 || size > MaxSingleFileBytes)
                    throw new InvalidDataException("回退快照文件大小超限：" + rel);

                string sha = ReadStr(rec, "sha256").Trim().ToLowerInvariant();
                if (!HashRx.IsMatch(sha))
                    throw new InvalidDataException("回退快照文件 SHA-256 格式无效：" + rel);

                list.Add(new HotfixRollbackFileRecord
                {
                    Path = rel,
                    Backup = bakRel,
                    Size = size,
                    Sha256 = sha
                });
            }
            return list;
        }

        private static string ValidateSafeTargetPath(string normGameRootWithSlash, string rawRelPath)
        {
            string rel = Feed.SafeRelative(rawRelPath);
            if (IsForbiddenHotfixPath(rel))
                throw new InvalidDataException("回退快照包含禁止修改的路径：" + rel);
            string full = Path.GetFullPath(Path.Combine(normGameRootWithSlash, rel.Replace('/', '\\')));
            if (!full.StartsWith(normGameRootWithSlash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("回退快照包含越权路径：" + rawRelPath);
            return rel;
        }

        private static string ResolveSafeChildPath(string parentDir, string relSlash, string requiredPrefixOrNull)
        {
            string normRel = Feed.SafeRelative(relSlash);
            if (!String.IsNullOrEmpty(requiredPrefixOrNull) &&
                !normRel.StartsWith(requiredPrefixOrNull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("路径超出预期子目录：" + relSlash);
            string normParent = NormalizeRootWithSlash(parentDir);
            string full = Path.GetFullPath(Path.Combine(normParent, normRel.Replace('/', '\\')));
            if (!full.StartsWith(normParent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("路径越出安全根目录：" + relSlash);
            return full;
        }

        private static bool QuickVerifySnapshotArtifacts(string lastDir, HotfixRollbackSnapshot snap)
        {
            var all = new List<HotfixRollbackFileRecord>(snap.OverwrittenFiles.Count + snap.DeletedFiles.Count);
            all.AddRange(snap.OverwrittenFiles);
            all.AddRange(snap.DeletedFiles);
            foreach (HotfixRollbackFileRecord rec in all)
            {
                string bakFull = ResolveSafeChildPath(lastDir, rec.Backup, RollbackFilesSubdir + "/");
                if (!File.Exists(bakFull) || IsReparsePoint(bakFull)) return false;
                if (new FileInfo(bakFull).Length != rec.Size) return false;
            }
            string metaDir = Path.Combine(lastDir, RollbackMetaSubdir);
            if (snap.HadPrevManifest)
            {
                string p = Path.Combine(metaDir, ManifestFileName);
                if (!File.Exists(p) || IsReparsePoint(p)) return false;
            }
            if (snap.HadPrevSig)
            {
                string p = Path.Combine(metaDir, SignatureFileName);
                if (!File.Exists(p) || IsReparsePoint(p)) return false;
            }
            if (snap.HadPrevTrust)
            {
                string p = Path.Combine(metaDir, "trust.json");
                if (!File.Exists(p) || IsReparsePoint(p)) return false;
            }
            return true;
        }

        private static void TryReadManifestIdVersion(string manifestPath, out string id, out string version)
        {
            id = String.Empty;
            version = String.Empty;
            try
            {
                if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > 2 * 1024 * 1024) return;
                string raw = DecodeUtf8(File.ReadAllBytes(manifestPath));
                var ser = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 16 };
                var map = ser.DeserializeObject(raw) as IDictionary<string, object>;
                if (map == null) return;
                string candidateId = ReadOptionalStr(map, "id").Trim();
                string candidateVer = ReadOptionalStr(map, "version").Trim();
                if (IdRx.IsMatch(candidateId)) id = candidateId;
                if (VersionRx.IsMatch(candidateVer)) version = candidateVer;
            }
            catch (Exception) { }
        }

        private static void CopyPhysicalAndHash(string srcPath, string dstPath, CancellationToken token,
            out long size, out string sha256Hex)
        {
            string dir = Path.GetDirectoryName(dstPath);
            if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            TryDeleteFile(dstPath);
            long total = 0;
            byte[] buf = new byte[128 * 1024];
            using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, buf.Length))
            using (var dst = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buf.Length))
            using (var sha = SHA256.Create())
            {
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n);
                    sha.TransformBlock(buf, 0, n, null, 0);
                    total += n;
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                dst.Flush(true);
                AssertSinglePhysicalLinkHandle(dst.SafeFileHandle, dstPath);
                size = total;
                sha256Hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static void CopyPhysicalStream(string srcPath, string dstPath)
        {
            string dir = Path.GetDirectoryName(dstPath);
            if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            TryDeleteFile(dstPath);
            byte[] buf = new byte[128 * 1024];
            using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length))
            using (var dst = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buf.Length))
            {
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    dst.Write(buf, 0, n);
                dst.Flush(true);
                AssertSinglePhysicalLinkHandle(dst.SafeFileHandle, dstPath);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

        private static void AssertSinglePhysicalLinkHandle(SafeFileHandle handle, string path)
        {
            ByHandleFileInformation info;
            if (!GetFileInformationByHandle(handle, out info))
                throw new IOException("无法验证物理文件句柄：" + path,
                    new Win32Exception(Marshal.GetLastWin32Error()));
            if (info.NumberOfLinks != 1 || ((FileAttributes)info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("要求独立物理文件（禁止硬链接或符号链接）：" + path);
        }

        private static void AssertPhysicalSingleLink(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("缺失物理文件：" + path, path);
            AssertNotReparsePoint(path);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                AssertSinglePhysicalLinkHandle(fs.SafeFileHandle, path);
        }

        private static void AssertNotReparsePoint(string path)
        {
            if (IsReparsePoint(path))
                throw new InvalidDataException("拒绝操作重解析点或符号链接路径：" + path);
        }

        private static bool IsReparsePoint(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception) { }
        }

        private static string NormalizeRootWithSlash(string root)
        {
            return Path.GetFullPath(root).TrimEnd('\\') + "\\";
        }

        private static void PruneEmptyDirectoriesToRoot(string normGameRootWithSlash, IEnumerable<string> startDirs)
        {
            if (startDirs == null) return;
            string rootNoSlash = normGameRootWithSlash.TrimEnd('\\');
            foreach (string start in startDirs)
            {
                string cur;
                try { cur = Path.GetFullPath(start).TrimEnd('\\'); }
                catch (Exception) { continue; }
                while (!String.IsNullOrEmpty(cur) &&
                       cur.Length > rootNoSlash.Length &&
                       (cur + "\\").StartsWith(normGameRootWithSlash, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (!Directory.Exists(cur) || IsReparsePoint(cur)) break;
                        using (var en = Directory.EnumerateFileSystemEntries(cur).GetEnumerator())
                        {
                            if (en.MoveNext()) break;
                        }
                        Directory.Delete(cur, false);
                    }
                    catch (Exception)
                    {
                        break;
                    }
                    cur = Path.GetDirectoryName(cur);
                    if (!String.IsNullOrEmpty(cur)) cur = cur.TrimEnd('\\');
                }
            }
        }

        private static string SerializeSnapshot(HotfixRollbackSnapshot s)
        {
            var overArr = new List<Dictionary<string, object>>(s.OverwrittenFiles.Count);
            foreach (HotfixRollbackFileRecord r in s.OverwrittenFiles)
            {
                overArr.Add(new Dictionary<string, object>
                {
                    { "path", r.Path },
                    { "backup", r.Backup },
                    { "sha256", r.Sha256 },
                    { "size", r.Size }
                });
            }
            var delArr = new List<Dictionary<string, object>>(s.DeletedFiles.Count);
            foreach (HotfixRollbackFileRecord r in s.DeletedFiles)
            {
                delArr.Add(new Dictionary<string, object>
                {
                    { "path", r.Path },
                    { "backup", r.Backup },
                    { "sha256", r.Sha256 },
                    { "size", r.Size }
                });
            }
            var doc = new Dictionary<string, object>
            {
                { "schema", s.Schema },
                { "created_utc", s.CreatedUtc },
                { "edition_tag", s.EditionTag },
                { "from_id", s.FromId },
                { "from_version", s.FromVersion },
                { "to_id", s.ToId },
                { "to_version", s.ToVersion },
                { "had_prev_manifest", s.HadPrevManifest },
                { "had_prev_sig", s.HadPrevSig },
                { "had_prev_trust", s.HadPrevTrust },
                { "prev_manifest_sha256", s.PrevManifestSha256 ?? String.Empty },
                { "prev_manifest_size", s.PrevManifestSize },
                { "prev_sig_sha256", s.PrevSigSha256 ?? String.Empty },
                { "prev_sig_size", s.PrevSigSize },
                { "prev_trust_sha256", s.PrevTrustSha256 ?? String.Empty },
                { "prev_trust_size", s.PrevTrustSize },
                { "overwritten_files", overArr.ToArray() },
                { "deleted_files", delArr.ToArray() },
                { "created_files", s.CreatedFiles.ToArray() }
            };
            return new JavaScriptSerializer { MaxJsonLength = MaxRollbackSnapshotBytes }.Serialize(doc);
        }

        private static string SerializeSkipRecord(HotfixSkipRecord s)
        {
            var doc = new Dictionary<string, object>
            {
                { "schema", s.Schema },
                { "skipped_id", s.SkippedId },
                { "skipped_version", s.SkippedVersion },
                { "rolled_back_to_id", s.RolledBackToId },
                { "rolled_back_to_version", s.RolledBackToVersion },
                { "rolled_back_utc", s.RolledBackUtc }
            };
            return new JavaScriptSerializer().Serialize(doc);
        }

        private static bool ReadBool(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v) || !(v is bool))
                throw new InvalidDataException("回退快照缺少布尔字段：" + key);
            return (bool)v;
        }

        private static string ReadOptionalStr(IDictionary<string, object> map, string key)
        {
            object v;
            if (map.TryGetValue(key, out v) && v is string)
                return (string)v;
            return String.Empty;
        }

        private static long ReadOptionalLong(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v)) return 0L;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            return 0L;
        }
    }
}
