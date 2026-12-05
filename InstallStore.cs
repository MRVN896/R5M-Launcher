using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace R5M
{
    internal sealed class InstallProgressSnapshot
    {
        public bool IsActiveCurrent;
        public bool HasAnyActive;
        public bool HasResumablePartial;
        public bool CacheReleased;
        public long StagedBytes;
        public long TotalBytes;
        public int StagedFileCount;
        public int PartialFileCount;
    }

    internal static class InstallStore
    {
        // The empty owner file is also the process lock. CreateNew makes claiming an
        // empty root indivisible, without a marker that could be left half written.
        private const string OwnerName = ".r5m-owner-v1-7e2042a7";
        private const string StateName = ".r5m-managed";
        private const string ActiveName = "active";
        private const string CacheDirectory = "cache-release";
        private const string CacheIntent = "intent";
        private const string CacheCommit = "committed";
        private const string CacheHeader = "R5M cache release v1";
        private const int BufferSize = 1024 * 1024;
        private static readonly Regex Digest = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex Generation = new Regex(@"\A(?:[0-9a-f]{64}-[0-9a-f]{32}|[0-9a-f]{16}-[0-9a-f]{12})\z", RegexOptions.CultureInvariant);
        private static readonly Regex SelectionName = new Regex(@"\A[a-zA-Z0-9][a-zA-Z0-9._+-]{0,95}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DeviceName = new Regex(
            @"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex FileIdentity = new Regex(@"\A[0-9a-f]{24}\z", RegexOptions.CultureInvariant);
        private static readonly string[] ReleasablePayloads =
        {
            "core.bin", "starpak-private-payload.bin", "map-store/range-allmaps.bin", "map-store/range-s31maps.extra"
        };
        private static readonly string[] BuiltInProtectedRoots = new string[0];

        private static string[] GetProtectedRoots()
        {
            string extra = Environment.GetEnvironmentVariable("R5M_PROTECTED_ROOTS");
            if (String.IsNullOrWhiteSpace(extra)) return BuiltInProtectedRoots;
            var list = new List<string>(BuiltInProtectedRoots);
            foreach (string raw in extra.Split(';'))
            {
                if (!String.IsNullOrWhiteSpace(raw)) list.Add(raw.Trim());
            }
            return list.ToArray();
        }

        internal static void Apply(string root, string source, Release release, CancellationToken token,
            Action<string, long, long> progress, bool allowReleasedCache = false, int p2pUploadLimitKBps = 2048,
            string downloadMode = "auto")
        {
            token.ThrowIfCancellationRequested();
            List<Payload> files = ValidateRelease(release);
            string selection = SelectionId(release, files);
            root = ResolveRoot(root);
            EnsureDirectory(root);
            using (FileStream owner = Acquire(root, token))
            {
                string state = EnsureDirectory(Path.Combine(root, StateName));
                string versions = EnsureDirectory(Path.Combine(state, "versions"));
                string activeName = ReadRecord(Path.Combine(state, ActiveName));
                string active = ResolveGeneration(versions, activeName);
                if (active != null && SelectionMatches(active, selection) &&
                    CheckFiles(active, files, token, progress, allowReleasedCache).Count == 0)
                    return;

                foreach (string directory in Directory.EnumerateDirectories(versions, selection.Substring(0, 16) + "-*"))
                {
                    token.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(directory);
                    if (name == activeName) continue;
                    string previous = ResolveGeneration(versions, name);
                    if (previous != null && SelectionMatches(previous, selection) &&
                        CheckFiles(previous, files, token, progress, allowReleasedCache).Count == 0)
                    {
                        Commit(state, name, token);
                        return;
                    }
                }

                BuildGeneration(root, state, versions, active, selection, release, files, source, p2pUploadLimitKBps, downloadMode, token, progress);
            }
        }

        internal static List<string> Verify(string root, Release release, CancellationToken token,
            Action<string, long, long> progress)
        {
            string archive;
            return Verify(root, release, token, progress, out archive);
        }

        internal static List<string> Verify(string root, Release release, CancellationToken token,
            Action<string, long, long> progress, out string archive)
        {
            token.ThrowIfCancellationRequested();
            List<Payload> files = ValidateRelease(release);
            string state = ManagedState(root);
            archive = null;
            if (state == null) return CheckFiles(null, files, token, progress);
            using (LockManagedState(state, token))
            {
                archive = ActiveDirectory(Path.GetDirectoryName(state));
                CheckSelection(archive, SelectionId(release, files));
                return CheckFiles(archive, files, token, progress, allowReleasedCache: true);
            }
        }

        internal static string ActiveDirectory(string root, Release release)
        {
            string archive = ActiveDirectory(root);
            CheckSelection(archive, SelectionId(release, ValidateRelease(release)));
            return archive;
        }

        private static bool SelectionMatches(string archive, string selection)
        {
            if (archive == null) return false;
            return ReadRecord(Path.Combine(Path.GetDirectoryName(archive), "ready")) == selection;
        }

        private static void CheckSelection(string archive, string selection)
        {
            if (archive != null && !SelectionMatches(archive, selection))
                throw new InvalidOperationException("当前载体仍是旧版或另一档位。请先安装所选版本。");
        }

        internal static string ActiveDirectory(string root)
        {
            string state = ManagedState(root);
            if (state == null) return null;
            string versions = Path.Combine(state, "versions");
            if (!DirectoryPresent(versions)) return null;
            return ResolveGeneration(versions, ReadRecord(Path.Combine(state, ActiveName)));
        }

        internal static InstallProgressSnapshot InspectProgress(string root, Release release)
        {
            var snap = new InstallProgressSnapshot();
            if (release == null || release.Files == null || release.Files.Count == 0)
                return snap;
            List<Payload> files;
            try { files = ValidateRelease(release); }
            catch (InvalidDataException) { return snap; }
            snap.TotalBytes = TotalSize(files);
            if (String.IsNullOrWhiteSpace(root))
                return snap;
            try
            {
                string state = ManagedState(root);
                if (state == null) return snap;
                string active = ActiveDirectory(root);
                snap.HasAnyActive = active != null;
                string selection = SelectionId(release, files);
                if (active != null && SelectionMatches(active, selection))
                {
                    snap.IsActiveCurrent = true;
                    snap.StagedBytes = snap.TotalBytes;
                    snap.StagedFileCount = files.Count;
                    snap.CacheReleased = ReleasedTransportRequired(active);
                    return snap;
                }
                string stage = Path.Combine(Path.Combine(state, "staging"), selection.Substring(0, 16));
                if (!DirectoryPresent(stage, false)) return snap;
                string app = Path.Combine(Path.Combine(stage, "bundle"), "app");
                string parts = Path.Combine(stage, "parts");
                bool hasApp = DirectoryPresent(app, false);
                bool hasParts = DirectoryPresent(parts, false);
                for (int i = 0; i < files.Count; i++)
                {
                    Payload file = files[i];
                    long stagedLen = hasApp ? FileSize(PayloadPath(app, file.Path, false)) : -1;
                    if (stagedLen == file.Size)
                    {
                        snap.StagedBytes = checked(snap.StagedBytes + file.Size);
                        snap.StagedFileCount++;
                        continue;
                    }
                    string partFile = hasParts ? PartPath(parts, i) : null;
                    long resumedChunks = partFile != null ? MultiThreadHttpDownloader.ReadResumedBytes(partFile, file.Size, file.Sha256) : -1;
                    long partLen = resumedChunks >= 0 ? resumedChunks : (partFile != null ? FileSize(partFile) : -1);
                    if (partLen > 0)
                    {
                        long clamped = Math.Min(file.Size, partLen);
                        snap.StagedBytes = checked(snap.StagedBytes + clamped);
                        snap.PartialFileCount++;
                    }
                }
                if (release.P2p != null && snap.StagedBytes < snap.TotalBytes)
                {
                    long p2pDone = P2pEngine.ReadSavedProgress(
                        Path.Combine(stage, "p2p.progress.json"),
                        Path.Combine(stage, "p2p.fastresume"),
                        release.P2p.InfoHash,
                        snap.TotalBytes);
                    if (p2pDone > snap.StagedBytes)
                    {
                        snap.StagedBytes = p2pDone;
                        snap.PartialFileCount = Math.Max(1, snap.PartialFileCount);
                    }
                }
                snap.HasResumablePartial = snap.StagedBytes > 0 || snap.PartialFileCount > 0 || snap.StagedFileCount > 0;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (InvalidDataException) { }
            catch (Win32Exception) { }
            return snap;
        }

        internal static string ManagedState(string root)
        {
            root = ResolveRoot(root);
            if (!CheckOwner(root)) return null;
            string state = Path.Combine(root, StateName);
            return DirectoryPresent(state) ? state : null;
        }

        internal static FileStream LockManagedState(string state, CancellationToken token)
        {
            // Called with a directory returned by ManagedState. The native
            // installer must never claim a new root or change the verified kit.
            return Acquire(Path.GetDirectoryName(state), token, allowClaim: false);
        }

        internal static bool IsGenerationName(string name)
        {
            return name != null && Generation.IsMatch(name);
        }

        private sealed class CacheJournal
        {
            internal string Record, Selection;
            internal string[] Identities;
            internal bool Committed;
        }

        private sealed class CacheFile : IDisposable
        {
            internal readonly FileStream Stream;
            internal readonly string Identity, PendingPath;
            internal readonly long Size;
            internal readonly bool Parked;

            internal CacheFile(FileStream stream, string identity, string pendingPath, long size, bool parked)
            {
                Stream = stream;
                Identity = identity;
                PendingPath = pendingPath;
                Size = size;
                Parked = parked;
            }

            public void Dispose() { Stream.Dispose(); }
        }

        internal static long ReleaseTransportCache(string app, Release release, CancellationToken token,
            Action<string, long, long> progress)
        {
            // GameChannel has already checked the active native receipt and owns the store write lock.
            List<Payload> manifest = ValidateRelease(release);
            CheckSelection(app, SelectionId(release, manifest));
            Payload[] selected = CachePayloads(manifest);
            if (selected == null) throw new InvalidOperationException("此发行不支持回收原生载体缓存。");
            string seal = CacheSeal(selected);
            var opened = new List<CacheFile>();
            var pins = new List<SafeFileHandle>();
            try
            {
                PinDirectories(app, pins);
                pins.Add(PinDirectory(Path.Combine(app, "map-store")));
                string directory = EnsureDirectory(CachePath(app));
                pins.Add(PinDirectory(directory));
                CacheJournal journal = ReadJournal(app);
                if (journal == null && (FilePresent(Path.Combine(directory, CacheIntent)) ||
                    FilePresent(Path.Combine(directory, CacheCommit))) ||
                    journal != null && (journal.Selection != seal || journal.Identities.Length != selected.Length))
                    throw new InvalidDataException("载体回收收据无法与当前签名清单匹配。");

                long total = TotalSize(selected), verified = 0;
                var identities = new string[selected.Length];
                for (int i = 0; i < selected.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    Payload file = selected[i];
                    string source = PayloadPath(app, file.Path, false);
                    if (source == null) throw new DirectoryNotFoundException(file.Path);
                    string pending = ParkedCacheFile(directory, i);
                    bool original = FilePresent(source), parked = FilePresent(pending);
                    if (original && parked || parked && journal == null ||
                        !original && !parked && (journal == null || !journal.Committed))
                        throw new InvalidDataException("载体文件缺失或与待回收项目冲突：" + file.Path);
                    if (original || parked)
                    {
                        CacheFile openedFile = OpenCacheFile(original ? source : pending, pending, file.Size, parked);
                        opened.Add(openedFile);
                        identities[i] = openedFile.Identity;
                        if (journal != null && journal.Identities[i] != openedFile.Identity)
                            throw new InvalidDataException("载体文件物理身份已改变：" + file.Path);
                        long offset = verified;
                        VerifyCacheFile(openedFile.Stream, file, token,
                            bytes => Report(progress, "校验待回收载体 " + file.Path, offset + bytes, total));
                    }
                    else
                    {
                        identities[i] = journal.Identities[i];
                    }
                    verified += file.Size;
                    Report(progress, "已验证载体状态 " + file.Path, verified, total);
                }

                token.ThrowIfCancellationRequested();
                if (journal == null)
                {
                    string intent = CacheHeader + "\n" + Path.GetFileName(Path.GetDirectoryName(app)) + "\n" +
                        seal + "\n" + String.Join("\n", identities);
                    WriteRecord(Path.Combine(directory, CacheIntent), intent, false);
                    journal = new CacheJournal { Record = intent };
                }
                foreach (CacheFile file in opened)
                {
                    token.ThrowIfCancellationRequested();
                    if (!file.Parked)
                    {
                        RenameCacheFile(file);
                        Report(progress, "已暂存校验通过的载体缓存", total, total);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (!journal.Committed)
                {
                    WriteRecord(Path.Combine(directory, CacheCommit), RecordDigest(journal.Record), false);
                    Report(progress, "已记录载体释放，正在回收磁盘文件", total, total);
                }

                long released = 0;
                foreach (CacheFile file in opened)
                {
                    token.ThrowIfCancellationRequested();
                    DeleteParkedCacheFile(file);
                    released += file.Size;
                }
                return released;
            }
            finally
            {
                foreach (CacheFile file in opened) file.Dispose();
                foreach (SafeFileHandle directoryPin in pins) directoryPin.Dispose();
            }
        }

        internal static bool ReleasedTransportRequired(string app)
        {
            CacheJournal journal = ReadJournal(app);
            if (journal == null || !journal.Committed) return false;
            string directory = CachePath(app);
            for (int i = 0; i < journal.Identities.Length; i++)
            {
                if (!FilePresent(ParkedCacheFile(directory, i))) return true;
            }
            return false;
        }

        internal static bool IsV2ReleasablePayload(string path, long size)
        {
            if (String.IsNullOrEmpty(path) || size < 4L * 1024 * 1024) return false;
            if (String.Equals(path, "starpak-v2.xz", StringComparison.Ordinal)) return true;
            if (path.StartsWith("core-", StringComparison.Ordinal) &&
                path.EndsWith(".xz", StringComparison.Ordinal) &&
                path.IndexOf('/') < 0)
                return true;
            if (path.StartsWith("map-store/maps-", StringComparison.Ordinal) &&
                path.EndsWith(".xz", StringComparison.Ordinal) &&
                !String.Equals(path, "map-store/maps-order.xz", StringComparison.Ordinal) &&
                path.IndexOf('/', "map-store/".Length) < 0)
                return true;
            return false;
        }

        private static Payload[] CachePayloads(List<Payload> files)
        {
            if (!files.Exists(item => item.Path == "Offline Install.exe")) return null;
            var v1 = new Payload[ReleasablePayloads.Length];
            bool allV1 = true;
            for (int i = 0; i < v1.Length; i++)
            {
                string name = ReleasablePayloads[i];
                v1[i] = files.Find(item => item.Path == name);
                if (v1[i] == null) { allV1 = false; break; }
            }
            if (allV1) return v1;

            var v2 = new List<Payload>();
            foreach (Payload item in files)
            {
                if (item != null && IsV2ReleasablePayload(item.Path, item.Size))
                    v2.Add(item);
            }
            if (v2.Count == 0) return null;
            v2.Sort(delegate(Payload a, Payload b) { return StringComparer.Ordinal.Compare(a.Path, b.Path); });
            return v2.ToArray();
        }

        private static string CachePath(string app)
        {
            return Path.Combine(Path.GetDirectoryName(app), CacheDirectory);
        }

        private static string ParkedCacheFile(string directory, int index)
        {
            return Path.Combine(directory, index.ToString(CultureInfo.InvariantCulture) + ".pending");
        }

        private static string CacheSeal(IEnumerable<Payload> files)
        {
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer, Encoding.ASCII))
            using (var sha = SHA256.Create())
            {
                foreach (Payload file in files)
                {
                    writer.Write(file.Path);
                    writer.Write(file.Size);
                    writer.Write(file.Sha256);
                }
                writer.Flush();
                buffer.Position = 0;
                return Hex(sha.ComputeHash(buffer));
            }
        }

        private static string RecordDigest(string record)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(record)));
        }

        private static CacheJournal ReadJournal(string app)
        {
            string directory = CachePath(app);
            if (!DirectoryPresent(directory)) return null;
            string intent = ReadRecord(Path.Combine(directory, CacheIntent), 4096);
            if (intent == null) return null;
            string[] lines = intent.Split('\n');
            if (lines.Length < 4 || lines.Length > 67 || lines[0] != CacheHeader ||
                lines[1] != Path.GetFileName(Path.GetDirectoryName(app)) || !Digest.IsMatch(lines[2]))
                return null;
            string[] identities = new string[lines.Length - 3];
            Array.Copy(lines, 3, identities, 0, identities.Length);
            if (Array.Exists(identities, identity => !FileIdentity.IsMatch(identity))) return null;
            string commitPath = Path.Combine(directory, CacheCommit);
            bool committed = FilePresent(commitPath);
            if (committed && ReadRecord(commitPath) != RecordDigest(intent)) return null;
            return new CacheJournal { Record = intent, Selection = lines[2], Identities = identities, Committed = committed };
        }

        private static HashSet<string> ReleasedPaths(string app, List<Payload> files)
        {
            Payload[] selected = CachePayloads(files);
            if (selected == null) return null;
            CacheJournal journal = ReadJournal(app);
            if (journal == null || !journal.Committed ||
                journal.Selection != CacheSeal(selected) ||
                journal.Identities.Length != selected.Length) return null;
            var released = new HashSet<string>(StringComparer.Ordinal);
            string directory = CachePath(app);
            for (int i = 0; i < selected.Length; i++)
                if (!FilePresent(ParkedCacheFile(directory, i))) released.Add(selected[i].Path);
            return released;
        }

        private static void VerifyCacheFile(FileStream stream, Payload file, CancellationToken token, Action<long> progress)
        {
            if (stream.Length != file.Size) throw new InvalidDataException("载体长度已改变：" + file.Path);
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[BufferSize];
                long total = 0, last = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.TransformBlock(buffer, 0, read, null, 0);
                    total += read;
                    if (total - last >= 64L * 1024 * 1024)
                    {
                        progress(total);
                        last = total;
                    }
                }
                hash.TransformFinalBlock(buffer, 0, 0);
                if (total != file.Size || Hex(hash.Hash) != file.Sha256)
                    throw new InvalidDataException("载体 SHA-256 已改变：" + file.Path);
            }
        }

        internal static bool TryGetActiveP2pSeedInfo(string root, out string torrentPath, out string saveDir, out List<string> trackers)
        {
            torrentPath = null;
            saveDir = null;
            trackers = new List<string>();
            if (String.IsNullOrWhiteSpace(root)) return false;
            try
            {
                string active = ActiveDirectory(root);
                if (active == null) return false;
                string genDir = Path.GetDirectoryName(active);
                string tPath = Path.Combine(genDir, "p2p.torrent");
                string mPath = Path.Combine(genDir, "p2p.trackers");
                if (!FilePresent(tPath) || !FilePresent(mPath)) return false;
                string[] lines = File.ReadAllLines(mPath, Encoding.UTF8);
                if (lines.Length == 0 || !String.Equals(lines[0].Trim(), "root=app", StringComparison.Ordinal))
                    return false;
                for (int i = 1; i < lines.Length; i++)
                {
                    string tr = lines[i].Trim();
                    if (tr.Length > 0) trackers.Add(tr);
                }
                torrentPath = tPath;
                saveDir = genDir;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private static void BuildGeneration(string root, string state, string versions, string active,
            string selection, Release release, List<Payload> files, string source, int p2pUploadLimitKBps,
            string downloadMode, CancellationToken token, Action<string, long, long> progress)
        {
            string staging = EnsureDirectory(Path.Combine(state, "staging"));
            string stage = EnsureDirectory(Path.Combine(staging, selection.Substring(0, 16)));
            string bundle = EnsureDirectory(Path.Combine(stage, "bundle"));
            string app = EnsureDirectory(Path.Combine(bundle, "app"));
            string parts = EnsureDirectory(Path.Combine(stage, "parts"));
            long total = TotalSize(files);
            long completed = 0;
            var drive = new DriveInfo(Path.GetPathRoot(root));
            long allocation = AllocationUnit(drive.RootDirectory.FullName);

            // A completed stage file costs no additional space. A valid partial can
            // be extended in place, then renamed into the staged game tree.
            long required = 1024 * 1024;
            for (int index = 0; index < files.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                Payload file = files[index];
                long stagedSize = FileSize(PayloadPath(app, file.Path, false));
                if (stagedSize == file.Size) continue;
                long partialSize = FileSize(PartPath(parts, index));
                long remaining = file.Size - Math.Max(0, Math.Min(file.Size, partialSize));
                required = checked(required + remaining + allocation);
            }
            if (release.P2p != null)
            {
                long p2pDone = P2pEngine.ReadSavedProgress(
                    Path.Combine(stage, "p2p.progress.json"),
                    Path.Combine(stage, "p2p.fastresume"),
                    release.P2p.InfoHash,
                    total);
                if (p2pDone > 0)
                    required = Math.Max(1024 * 1024, required - p2pDone);
            }
            CheckSpace(drive, required);

            string normMode = (downloadMode ?? "auto").Trim().ToLowerInvariant();
            if (normMode != "auto" && normMode != "http" && normMode != "p2p") normMode = "auto";
            bool useP2p = release.P2p != null && P2pEngine.IsAvailable;

            string fastResumePre = Path.Combine(stage, "p2p.fastresume");
            string p2pProgressPre = Path.Combine(stage, "p2p.progress.json");
            long existingP2pDone = (release.P2p != null)
                ? P2pEngine.ReadSavedProgress(p2pProgressPre, fastResumePre, release.P2p.InfoHash, total)
                : 0;
            long existingHttpPartialDone = 0;
            for (int i = 0; i < files.Count; i++)
            {
                long rc = MultiThreadHttpDownloader.ReadResumedBytes(PartPath(parts, i), files[i].Size, files[i].Sha256);
                if (rc > 0) existingHttpPartialDone = checked(existingHttpPartialDone + rc);
            }
            bool resumeDirectlyInP2p = (normMode == "auto") && useP2p &&
                existingP2pDone > 0 && existingP2pDone >= existingHttpPartialDone;

            MirrorManifest mirrors = null;
            if (normMode != "p2p" && !resumeDirectlyInP2p)
            {
                try
                {
                    MirrorManifest fetched = MultiThreadHttpDownloader.TryFetchManifest(source, LauncherService.ReadPublicKey(), token);
                    if (fetched != null &&
                        String.Equals(fetched.Tier, release.Tier, StringComparison.OrdinalIgnoreCase) &&
                        String.Equals(fetched.Version, release.Version, StringComparison.Ordinal))
                    {
                        mirrors = fetched;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { mirrors = null; }
            }

            bool tryMultiThreadHttp = mirrors != null && mirrors.Mirrors != null && mirrors.Mirrors.Count > 0 &&
                (normMode == "http" || (normMode == "auto" && !String.Equals(mirrors.DefaultMode, "p2p", StringComparison.OrdinalIgnoreCase)));

            bool mtHttpFinishedAll = false;
            long mtHandoffBytes = 0;
            if (tryMultiThreadHttp)
            {
                long mtDone = 0;
                int activePartIdx = -1;
                try
                {
                    var pendingIndices = new List<int>();
                    for (int index = 0; index < files.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        Payload file = files[index];
                        string target = PayloadPath(app, file.Path, true);
                        if (Matches(target, file, token))
                        {
                            mtDone += file.Size;
                            Report(progress, "Staged " + file.Path, mtDone, total);
                            continue;
                        }
                        string part = PartPath(parts, index);
                        if (active != null && FileSize(part) < 0 && CopyVerified(active, part, file, token))
                        {
                            PreserveUnexpected(target, stage);
                            EnsureSingleLink(part);
                            MoveDurable(part, target, false);
                            mtDone += file.Size;
                            Report(progress, "Reusing " + file.Path, mtDone, total);
                            continue;
                        }
                        pendingIndices.Add(index);
                    }

                    // Download smaller files first (< 8 MB) so metadata lands immediately, then large archives at full 6-thread speed
                    pendingIndices.Sort(delegate(int a, int b)
                    {
                        bool smallA = files[a].Size < 8L * 1024 * 1024;
                        bool smallB = files[b].Size < 8L * 1024 * 1024;
                        if (smallA != smallB) return smallA ? -1 : 1;
                        return files[b].Size.CompareTo(files[a].Size);
                    });

                    bool allowFallback = (normMode == "auto") && useP2p;
                    foreach (int idx in pendingIndices)
                    {
                        token.ThrowIfCancellationRequested();
                        Payload file = files[idx];
                        string target = PayloadPath(app, file.Path, true);
                        string part = PartPath(parts, idx);
                        PreserveUnexpected(target, stage);
                        activePartIdx = idx;
                        MultiThreadHttpDownloader.DownloadFile(
                            mirrors, file, part, mtDone, total, allowFallback, token, progress);
                        activePartIdx = -1;
                        EnsureSingleLink(part);
                        MoveDurable(part, target, false);
                        mtDone += file.Size;
                        Report(progress, "Staged " + file.Path, mtDone, total);
                    }
                    completed = mtDone;
                    mtHttpFinishedAll = true;
                }
                catch (MirrorFallbackToP2pException ex)
                {
                    long partialInFlight = 0;
                    if (activePartIdx >= 0 && activePartIdx < files.Count)
                    {
                        long rc = MultiThreadHttpDownloader.ReadResumedBytes(
                            PartPath(parts, activePartIdx), files[activePartIdx].Size, files[activePartIdx].Sha256);
                        if (rc > 0) partialInFlight = rc;
                    }
                    mtHandoffBytes = Math.Min(total, checked(mtDone + partialInFlight));
                    Report(progress, ex.Message, mtHandoffBytes, total);
                    // Seamlessly fall through to P2P below; both completed files and partial HTTP .part chunks
                    // are O(1)-renamed into p2p/<root_name> so libtorrent preserves downloaded progress!
                }
            }

            if (!mtHttpFinishedAll && useP2p)
            {
                string p2pDir = EnsureDirectory(Path.Combine(stage, "p2p"));
                string p2pRoot = Path.Combine(p2pDir, release.P2p.RootName);
                string fastResume = Path.Combine(stage, "p2p.fastresume");
                string p2pProgress = Path.Combine(stage, "p2p.progress.json");
                bool hasResume = FilePresent(fastResume);

                var missing = new List<Payload>();
                var alreadyInP2p = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < files.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    Payload file = files[index];
                    string target = PayloadPath(app, file.Path, true);
                    if (Matches(target, file, token))
                    {
                        completed += file.Size;
                        Report(progress, "Staged " + file.Path, Math.Max(completed, mtHandoffBytes), total);
                        continue;
                    }
                    if (hasResume && DirectoryPresent(p2pRoot, false))
                    {
                        string resumed = PayloadPath(p2pRoot, file.Path, false);
                        if (Matches(resumed, file, token))
                        {
                            alreadyInP2p.Add(file.Path);
                            completed += file.Size;
                            Report(progress, "Reusing " + file.Path, Math.Max(completed, mtHandoffBytes), total);
                            continue;
                        }
                    }
                    string part = PartPath(parts, index);
                    if (active != null && FileSize(part) < 0 && CopyVerified(active, part, file, token))
                    {
                        PreserveUnexpected(target, stage);
                        EnsureSingleLink(part);
                        MoveDurable(part, target, false);
                        completed += file.Size;
                        Report(progress, "Reusing " + file.Path, Math.Max(completed, mtHandoffBytes), total);
                        continue;
                    }
                    missing.Add(file);
                }

                string verifiedTorrent = Path.Combine(stage, "verified.torrent");
                if (missing.Count > 0)
                {
                    long handoffDisplay = Math.Max(completed, Math.Max(mtHandoffBytes, existingP2pDone));
                    Report(progress, "Fetching signed torrent " + release.P2p.TorrentUrl, handoffDisplay, total);
                    Feed.FetchSignedTorrent(source, release.P2p, verifiedTorrent, token);

                    // Move already-verified completed files AND in-progress HTTP .part files into p2p/<root_name>
                    // via O(1) rename (zero extra disk copy) so libtorrent hashes local 4 MiB chunks and resumes!
                    EnsureDirectory(p2pRoot);
                    bool movedFilesIntoP2p = false;
                    long transferredPartialBytes = 0;
                    var missingSetForHandoff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Payload m in missing) missingSetForHandoff.Add(m.Path);

                    for (int index = 0; index < files.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        Payload file = files[index];
                        if (!missingSetForHandoff.Contains(file.Path))
                        {
                            if (alreadyInP2p.Contains(file.Path)) continue;
                            string srcValid = PayloadPath(app, file.Path, false);
                            string dstSeed = PayloadPath(p2pRoot, file.Path, true);
                            if (srcValid != null && FilePresent(srcValid) && FileSize(dstSeed) != file.Size)
                            {
                                TryDeleteFile(dstSeed);
                                EnsureSingleLink(srcValid);
                                MoveDurable(srcValid, dstSeed, false);
                                alreadyInP2p.Add(file.Path);
                                movedFilesIntoP2p = true;
                            }
                        }
                        else
                        {
                            string part = PartPath(parts, index);
                            long partResumed = MultiThreadHttpDownloader.ReadResumedBytes(part, file.Size, file.Sha256);
                            if (partResumed > 0 && FileSize(part) == file.Size)
                            {
                                string dstSeed = PayloadPath(p2pRoot, file.Path, true);
                                if (!hasResume || !FilePresent(dstSeed) || partResumed > existingP2pDone)
                                {
                                    TryDeleteFile(dstSeed);
                                    EnsureSingleLink(part);
                                    MoveDurable(part, dstSeed, false);
                                    TryDeleteFile(MultiThreadHttpDownloader.BitmapPathFor(part));
                                    movedFilesIntoP2p = true;
                                    transferredPartialBytes = checked(transferredPartialBytes + partResumed);
                                }
                            }
                        }
                    }

                    if (movedFilesIntoP2p)
                    {
                        // Drop any stale fastresume so libtorrent hashes the moved files and keeps all 4 MiB chunks
                        TryDeleteFile(fastResume);
                        long savedHint = Math.Max(handoffDisplay, Math.Min(total, checked(completed + transferredPartialBytes)));
                        if (savedHint > 0)
                        {
                            P2pEngine.WriteSavedProgress(p2pProgress, release.P2p.InfoHash, savedHint, total);
                            Report(progress, "P2P|down=0|up=0|peers=0|seeds=0|utp=0|dht=0|state=checking", savedHint, total);
                        }
                    }

                    P2pEngine.Download(verifiedTorrent, p2pDir, fastResume, p2pProgress, release.P2p,
                        p2pUploadLimitKBps, token, progress);

                    string downloadedRoot = Path.Combine(p2pDir, release.P2p.RootName);
                    long verifiedBytes = completed;
                    var missingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Payload m in missing) missingSet.Add(m.Path);

                    foreach (Payload file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        string target = PayloadPath(app, file.Path, true);
                        if (FilePresent(target)) continue;
                        string downloaded = PayloadPath(downloadedRoot, file.Path, false);
                        if (missingSet.Contains(file.Path) || !alreadyInP2p.Contains(file.Path))
                        {
                            if (!Matches(downloaded, file, token))
                                throw new InvalidDataException("P2P 下载文件 SHA-256 校验未通过：" + file.Path);
                        }
                        else if (FileSize(downloaded) != file.Size)
                        {
                            if (!Matches(downloaded, file, token))
                                throw new InvalidDataException("P2P 复用文件完整性异常：" + file.Path);
                        }
                        PreserveUnexpected(target, stage);
                        EnsureSingleLink(downloaded);
                        MoveDurable(downloaded, target, false);
                        if (missingSet.Contains(file.Path))
                        {
                            verifiedBytes += file.Size;
                            Report(progress, "Staged " + file.Path, verifiedBytes, total);
                        }
                    }

                    // Persist verified torrent metadata outside app/ for optional post-install seeding
                    string bundleTorrent = Path.Combine(bundle, "p2p.torrent");
                    if (FilePresent(verifiedTorrent))
                        File.Copy(verifiedTorrent, bundleTorrent, true);
                    var metaLines = new List<string> { "root=" + release.P2p.RootName };
                    if (release.P2p.Trackers != null)
                        metaLines.AddRange(release.P2p.Trackers);
                    File.WriteAllLines(Path.Combine(bundle, "p2p.trackers"), metaLines.ToArray(), new UTF8Encoding(false));

                    TryDeleteFile(fastResume);
                    TryDeleteFile(p2pProgress);
                    TryDeleteDirectory(p2pDir);
                }
                else if (alreadyInP2p.Count > 0)
                {
                    foreach (Payload file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        string target = PayloadPath(app, file.Path, true);
                        if (FilePresent(target)) continue;
                        string src = PayloadPath(p2pRoot, file.Path, false);
                        PreserveUnexpected(target, stage);
                        EnsureSingleLink(src);
                        MoveDurable(src, target, false);
                    }
                    TryDeleteFile(fastResume);
                    TryDeleteFile(p2pProgress);
                    TryDeleteDirectory(p2pDir);
                }
            }
            else if (!mtHttpFinishedAll)
            {
                for (int index = 0; index < files.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    Payload file = files[index];
                    string target = PayloadPath(app, file.Path, true);
                    string part = PartPath(parts, index);
                    if (!Matches(target, file, token))
                    {
                        PreserveUnexpected(target, stage);
                        long partialSize = FileSize(part);
                        if (partialSize >= 0) EnsureSingleLink(part);
                        CheckSpace(drive, file.Size - Math.Max(0, Math.Min(file.Size, partialSize)));
                        if (Matches(part, file, token))
                        {
                            // A previous process could have stopped just before flushing.
                            using (var stream = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.None))
                            {
                                RequireSingleLink(stream);
                                stream.Flush(true);
                            }
                        }
                        else if (partialSize < 0 && CopyVerified(active, part, file, token))
                        {
                            Report(progress, "Reusing " + file.Path, completed + file.Size, total);
                        }
                        else
                        {
                            long baseBytes = completed;
                            Feed.Fetch(source, file, part, token, count =>
                                Report(progress, "Downloading " + file.Path,
                                    baseBytes + Math.Max(0, Math.Min(file.Size, count)), total));
                        }
                        token.ThrowIfCancellationRequested();
                        EnsureSingleLink(part);
                        MoveDurable(part, target, false);
                    }
                    completed += file.Size;
                    Report(progress, "Staged " + file.Path, completed, total);
                }
            }

            CheckLayout(app, files, token);
            string ready = Path.Combine(bundle, "ready");
            if (ReadRecord(ready) != selection)
            {
                PreserveUnexpected(ready, stage);
                WriteRecord(ready, selection, false);
            }
            token.ThrowIfCancellationRequested();
            string generation = selection.Substring(0, 16) + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            MoveDurable(bundle, Path.Combine(versions, generation), false);
            Commit(state, generation, token);
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static FileStream Acquire(string root, CancellationToken token, bool allowClaim = true)
        {
            string marker = Path.Combine(root, OwnerName);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!FilePresent(marker))
                    {
                        if (!allowClaim) throw new InvalidOperationException("R5M install ownership is missing.");
                        using (var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator())
                        {
                            if (entries.MoveNext())
                            {
                                if (FilePresent(marker)) continue;
                                throw new InvalidOperationException("Choose an empty directory for a new R5M installation: " + root);
                            }
                        }
                        return OpenOwner(marker, FileMode.CreateNew);
                    }
                    return OpenOwner(marker, FileMode.Open);
                }
                catch (IOException error)
                {
                    int code = error.HResult & 0xffff;
                    if (code != 32 && code != 33 && code != 80 && code != 183) throw;
                    if (token.WaitHandle.WaitOne(100)) token.ThrowIfCancellationRequested();
                }
            }
        }

        private static FileStream OpenOwner(string path, FileMode mode)
        {
            var stream = new FileStream(path, mode, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                RequireOwner(stream);
                if (mode == FileMode.CreateNew) stream.Flush(true);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private static bool CheckOwner(string root)
        {
            string marker = Path.Combine(root, OwnerName);
            if (!FilePresent(marker)) return false;
            using (var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                RequireOwner(stream);
            return true;
        }

        private static void RequireOwner(FileStream stream)
        {
            RequireSingleLink(stream);
            if (stream.Length != 0) throw new InvalidDataException("Invalid R5M install ownership marker.");
        }

        private static string ResolveGeneration(string versions, string name)
        {
            if (!IsGenerationName(name)) return null;
            string path = Path.Combine(versions, name);
            if (!DirectoryPresent(path)) return null;
            string ready = ReadRecord(Path.Combine(path, "ready"));
            if (ready == null || !Digest.IsMatch(ready) ||
                (!name.StartsWith(ready + "-", StringComparison.Ordinal) &&
                 !name.StartsWith(ready.Substring(0, 16) + "-", StringComparison.Ordinal)))
                return null;
            string app = Path.Combine(path, "app");
            return DirectoryPresent(app) ? app : null;
        }

        private static void Commit(string state, string generation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            WriteRecord(Path.Combine(state, ActiveName), generation, true);
        }

        internal static string ReadRecord(string path, int limit = 100)
        {
            if (!FilePresent(path)) return null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                // A simultaneous activation can detach the record from the directory
                // while this reader still holds a complete previous record.
                RequireSingleLink(stream, allowUnlinked: true);
                long length = stream.Length;
                if (length == 0 || length > limit) return null;
                byte[] record = new byte[length];
                int offset = 0;
                while (offset < record.Length)
                {
                    int count = stream.Read(record, offset, record.Length - offset);
                    if (count == 0) return null;
                    offset += count;
                }
                return stream.ReadByte() == -1 ? Encoding.ASCII.GetString(record) : null;
            }
        }

        internal static void WriteRecord(string path, string value, bool replace)
        {
            if (FilePresent(path)) EnsureSingleLink(path);
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.ASCII.GetBytes(value);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            MoveDurable(temp, path, replace);
        }

        private static string ResolveRoot(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException("Choose a local R5M install directory.");
            string path = input.Replace('/', '\\').TrimEnd('\\');
            if (path.Length < 4 || path[1] != ':' || path[2] != '\\' ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path.IndexOf(':', 2) >= 0)
                throw new ArgumentException("Use an absolute path on a local drive for the R5M installation.");
            foreach (string part in path.Substring(3).Split('\\'))
            {
                if (part.Length == 0 || part.Length > 255 || part[0] == ' ' ||
                    part[part.Length - 1] == '.' || part[part.Length - 1] == ' ' ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    part.IndexOf('~') >= 0 || DeviceName.IsMatch(part.Split('.')[0].TrimEnd(' ')))
                    throw new ArgumentException("Invalid directory component: " + part);
            }
            path = Path.GetFullPath(path);

            // Walk from the volume outwards so a junction is never traversed to
            // inspect one of its descendants.
            string volume = Path.GetPathRoot(path);
            string current = volume;
            if (!DirectoryPresent(volume))
                throw new DirectoryNotFoundException("The install drive is unavailable: " + volume);
            var drive = new DriveInfo(volume);
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
                throw new InvalidOperationException("R5M installations require a local writable drive.");
            string canonical = CanonicalDirectory(volume);
            // A drive letter can resolve below the root (e.g. SUBST). Use an actual
            // volume root so the checks below always cover every ancestor.
            if (!String.Equals(canonical, Path.GetPathRoot(canonical), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Use the original drive path for the installation.");
            bool exists = true;
            foreach (string part in path.Substring(volume.Length).Split('\\'))
            {
                current = Path.Combine(current, part);
                exists = exists && DirectoryPresent(current);
                canonical = exists ? CanonicalDirectory(current) : Path.Combine(canonical, part);
                foreach (string protectedRoot in GetProtectedRoots())
                {
                    if (String.Equals(canonical, protectedRoot, StringComparison.OrdinalIgnoreCase) ||
                        canonical.StartsWith(protectedRoot + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A protected game or reference installation is outside launcher ownership: " + canonical);
                }
                if (exists && !String.Equals(current, path, StringComparison.OrdinalIgnoreCase) &&
                    (FilePresent(Path.Combine(canonical, OwnerName)) ||
                     FilePresent(Path.Combine(canonical, "r5apex.exe")) ||
                     FilePresent(Path.Combine(canonical, "r5apex_dx12.exe")) ||
                     FilePresent(Path.Combine(canonical, "r5flowstate.exe"))))
                    throw new InvalidOperationException("Choose an independent R5M install directory: " + canonical);
            }
            return canonical;
        }

        private static string CanonicalDirectory(string path)
        {
            const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
            using (SafeFileHandle directory = CreateFile(path, 0, ShareAll, IntPtr.Zero, OpenExisting,
                BackupSemantics | OpenReparsePoint, IntPtr.Zero))
            {
                if (directory.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                var name = new StringBuilder(path.Length + 1024);
                uint length = GetFinalPathNameByHandle(directory, name, (uint)name.Capacity, 0);
                if (length == 0 || length >= name.Capacity) throw new Win32Exception(Marshal.GetLastWin32Error());
                string full = name.ToString();
                if (!full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.Length < 7 || full[5] != ':')
                    throw new InvalidOperationException("The installation must resolve to a local disk directory.");
                return full.Substring(4);
            }
        }

        private static List<Payload> ValidateRelease(Release release)
        {
            if (release == null || release.Version == null || release.Tier == null ||
                !SelectionName.IsMatch(release.Version) || !SelectionName.IsMatch(release.Tier) ||
                release.Files == null || release.Files.Count == 0)
                throw new InvalidDataException("Invalid R5M release selection.");
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<Payload>(release.Files.Count);
            foreach (Payload file in release.Files)
            {
                if (file == null || file.Size < 0 || file.Sha256 == null || !Digest.IsMatch(file.Sha256))
                    throw new InvalidDataException("Invalid signed file identity.");
                string path = Feed.SafeRelative(file.Path);
                if (path != file.Path || paths.ContainsKey(path))
                    throw new InvalidDataException("Noncanonical or duplicate signed path: " + file.Path);
                paths.Add(path, path);
                files.Add(file);
            }
            foreach (Payload file in files)
            {
                string parent = file.Path;
                for (int slash = parent.LastIndexOf('/'); slash >= 0; slash = parent.LastIndexOf('/'))
                {
                    parent = parent.Substring(0, slash);
                    string spelling;
                    if (paths.TryGetValue(parent, out spelling))
                    {
                        if (spelling != parent + "/")
                            throw new InvalidDataException("Conflicting signed path: " + parent);
                    }
                    else
                        paths.Add(parent, parent + "/");
                }
            }
            files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Path, right.Path));
            TotalSize(files);
            return files;
        }

        private static string SelectionId(Release release, List<Payload> files)
        {
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8))
            using (var sha = SHA256.Create())
            {
                writer.Write("R5M selection v1");
                writer.Write(release.Version);
                writer.Write(release.Tier);
                foreach (Payload file in files)
                {
                    writer.Write(file.Path);
                    writer.Write(file.Size);
                    writer.Write(file.Sha256);
                }
                writer.Flush();
                bytes.Position = 0;
                return Hex(sha.ComputeHash(bytes));
            }
        }

        private static List<string> CheckFiles(string app, List<Payload> files, CancellationToken token,
            Action<string, long, long> progress, bool allowReleasedCache = false)
        {
            long total = TotalSize(files);
            long checkedBytes = 0;
            var bad = new List<string>();
            var removed = allowReleasedCache && app != null ? ReleasedPaths(app, files) : null;
            foreach (Payload file in files)
            {
                token.ThrowIfCancellationRequested();
                bool released = false;
                try
                {
                    string path = app == null ? null : PayloadPath(app, file.Path, false);
                    released = removed != null && removed.Contains(file.Path) && FileSize(path) < 0;
                    if (!released && !Matches(path, file, token))
                        bad.Add(file.Path);
                }
                catch (IOException)
                {
                    bad.Add(file.Path);
                }
                catch (UnauthorizedAccessException)
                {
                    bad.Add(file.Path);
                }
                checkedBytes += file.Size;
                Report(progress, (released ? "Released cache: " : "Verifying ") + file.Path, checkedBytes, total);
            }
            return bad;
        }

        private static void CheckLayout(string app, List<Payload> files, CancellationToken token)
        {
            var expected = new HashSet<string>(StringComparer.Ordinal);
            var directories = new HashSet<string>(StringComparer.Ordinal);
            foreach (Payload file in files)
            {
                string path = file.Path.Replace('/', '\\');
                expected.Add(path);
                for (string parent = Path.GetDirectoryName(path); !String.IsNullOrEmpty(parent);
                    parent = Path.GetDirectoryName(parent))
                    directories.Add(parent);
            }
            var pending = new Stack<string>();
            pending.Push(app);
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    token.ThrowIfCancellationRequested();
                    string relative = entry.Substring(app.Length + 1);
                    if (DirectoryPresent(entry, false))
                    {
                        if (!directories.Contains(relative)) throw new InvalidDataException("Unexpected staged directory: " + relative);
                        pending.Push(entry);
                    }
                    else if (!expected.Remove(relative))
                        throw new InvalidDataException("Unexpected staged file: " + relative);
                }
            }
            if (expected.Count != 0) throw new InvalidDataException("A staged payload file is missing.");
        }

        private static string PayloadPath(string app, string relative, bool createParents)
        {
            string directory = app;
            string[] parts = relative.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                directory = Path.Combine(directory, parts[i]);
                if (createParents) EnsureDirectory(directory);
                else if (!DirectoryPresent(directory, false)) return null;
            }
            return Path.Combine(directory, parts[parts.Length - 1]);
        }

        private static bool CopyVerified(string app, string part, Payload file, CancellationToken token)
        {
            if (app == null) return false;
            FileStream original;
            try
            {
                string source = PayloadPath(app, file.Path, false);
                if (FileSize(source) != file.Size) return false;
                original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }

            using (var from = original)
            using (var sha = SHA256.Create())
            {
                if (from.Length != file.Size) return false;
                using (var to = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize))
                {
                    byte[] buffer = new byte[BufferSize];
                    int count;
                    while ((count = from.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer, 0, count, null, 0);
                        to.Write(buffer, 0, count);
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    to.Flush(true);
                }
                if (Hex(sha.Hash) == file.Sha256) return true;
            }
            // This exact file was created exclusively by the failed copy above.
            EnsureSingleLink(part);
            File.Delete(part);
            return false;
        }

        private static bool Matches(string path, Payload file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (path == null || FileSize(path) != file.Size) return false;
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
            using (var sha = SHA256.Create())
            {
                RequireSingleLink(input);
                byte[] buffer = new byte[BufferSize];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, count, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return input.Length == file.Size && Hex(sha.Hash) == file.Sha256;
            }
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static long TotalSize(IEnumerable<Payload> files)
        {
            long total = 0;
            foreach (Payload file in files) total = checked(total + file.Size);
            return total;
        }

        private static void Report(Action<string, long, long> progress, string message, long bytes, long total)
        {
            if (progress != null) progress(message, bytes, total);
        }

        private static string PartPath(string parts, int index)
        {
            return Path.Combine(parts, index.ToString(CultureInfo.InvariantCulture) + ".part");
        }

        private static long FileSize(string path)
        {
            return path != null && FilePresent(path) ? new FileInfo(path).Length : -1;
        }

        private static void CheckSpace(DriveInfo drive, long required)
        {
            if (drive.AvailableFreeSpace < required)
                throw new IOException("Insufficient free space for an independent playable copy. Required additional bytes: " +
                    required.ToString(CultureInfo.InvariantCulture));
        }

        private static long AllocationUnit(string root)
        {
            uint sectors, bytes, free, total;
            if (!GetDiskFreeSpace(root, out sectors, out bytes, out free, out total))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (long)sectors * bytes;
        }

        private static void PreserveUnexpected(string path, string stage)
        {
            if (!FilePresent(path)) return;
            EnsureSingleLink(path);
            string quarantine = EnsureDirectory(Path.Combine(stage, "preserved"));
            MoveDurable(path, Path.Combine(quarantine, Guid.NewGuid().ToString("N") + ".bad"), false);
        }

        internal static string EnsureDirectory(string path)
        {
            if (!DirectoryPresent(path))
            {
                Directory.CreateDirectory(path);
                DirectoryPresent(path);
            }
            return path;
        }

        internal static bool FilePresent(string path)
        {
            FileAttributes? attributes = Attributes(path);
            if (attributes == null) return false;
            if ((attributes.Value & FileAttributes.Directory) != 0)
                throw new IOException("Expected an ordinary file: " + path);
            return true;
        }

        internal static bool DirectoryPresent(string path, bool requireDirectory = true)
        {
            FileAttributes? attributes = Attributes(path);
            if (attributes == null) return false;
            if ((attributes.Value & FileAttributes.Directory) != 0) return true;
            if (requireDirectory) throw new IOException("Expected an ordinary directory: " + path);
            return false;
        }

        private static FileAttributes? Attributes(string path)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Reparse points are outside launcher ownership: " + path);
                return attributes;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static void EnsureSingleLink(string path)
        {
            if (!FilePresent(path)) throw new FileNotFoundException("Expected an owned file.", path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                RequireSingleLink(stream);
        }

        private static void RequireSingleLink(FileStream stream, bool allowUnlinked = false)
        {
            FileInformation info;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (info.LinkCount != 1 && !(allowUnlinked && info.LinkCount == 0))
                throw new IOException("Hardlinked files are outside launcher ownership: " + stream.Name);
        }

        private static void PinDirectories(string path, List<SafeFileHandle> pins)
        {
            string current = Path.GetPathRoot(path);
            pins.Add(PinDirectory(current));
            foreach (string part in path.Substring(current.Length).Split('\\'))
            {
                current = Path.Combine(current, part);
                pins.Add(PinDirectory(current));
            }
        }

        private static SafeFileHandle PinDirectory(string path)
        {
            const uint ReadAttributes = 0x80, ShareReadWrite = 3, Open = 3;
            const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
            var handle = CreateFile(path, ReadAttributes, ShareReadWrite, IntPtr.Zero, Open,
                BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            try
            {
                FileInformation info = PhysicalCacheHandle(handle, path);
                if ((info.Attributes & (uint)FileAttributes.Directory) == 0)
                    throw new IOException("Expected an ordinary directory: " + path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static CacheFile OpenCacheFile(string path, string parked, long size, bool wasParked)
        {
            const uint ReadWriteDelete = 0xC0010000, ShareRead = 1, Open = 3;
            const uint OpenReparsePoint = 0x00200000, ScanSequentially = 0x08000000;
            var handle = CreateFile(path, ReadWriteDelete, ShareRead, IntPtr.Zero, Open,
                OpenReparsePoint | ScanSequentially, IntPtr.Zero);
            try
            {
                FileInformation info = PhysicalCacheHandle(handle, path);
                if ((info.Attributes & (uint)FileAttributes.Directory) != 0 || info.LinkCount != 1)
                    throw new IOException("Expected a single-link cache file: " + path);
                RequireDefaultStream(handle, path);
                string identity = info.VolumeSerial.ToString("x8", CultureInfo.InvariantCulture) +
                    info.IndexHigh.ToString("x8", CultureInfo.InvariantCulture) +
                    info.IndexLow.ToString("x8", CultureInfo.InvariantCulture);
                return new CacheFile(new FileStream(handle, FileAccess.Read, BufferSize), identity, parked, size, wasParked);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static void RequireDefaultStream(SafeFileHandle handle, string path)
        {
            // Deleting the signed data stream would also discard user-added
            // alternate streams, whose contents the manifest does not cover.
            const uint FileStreamInfo = 7, Capacity = 2048;
            const int StreamNameOffset = 24;
            const string DefaultStream = "::$DATA";
            IntPtr data = Marshal.AllocHGlobal((int)Capacity);
            try
            {
                if (!GetFileInformationByHandleEx(handle, FileStreamInfo, data, Capacity))
                    throw new IOException("Cannot verify cache streams: " + path, new Win32Exception(Marshal.GetLastWin32Error()));
                if (Marshal.ReadInt32(data, 0) != 0 || Marshal.ReadInt32(data, 4) != DefaultStream.Length * 2 ||
                    Marshal.PtrToStringUni(IntPtr.Add(data, StreamNameOffset), DefaultStream.Length) != DefaultStream)
                    throw new IOException("Cache file contains an alternate data stream: " + path);
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        private static FileInformation PhysicalCacheHandle(SafeFileHandle handle, string path)
        {
            FileInformation info;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info))
                throw new IOException("Cannot open a physical cache path: " + path, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((info.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("Reparse points are outside launcher ownership: " + path);
            var normalized = new StringBuilder(path.Length + 1024);
            uint count = GetFinalPathNameByHandle(handle, normalized, (uint)normalized.Capacity, 0);
            if (count == 0 || count >= normalized.Capacity ||
                !String.Equals(normalized.ToString().TrimEnd('\\'), (@"\\?\" + path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cache path resolved through an alias: " + path);
            return info;
        }

        private static void RenameCacheFile(CacheFile file)
        {
            const uint FileRenameInfo = 3;
            byte[] name = Encoding.Unicode.GetBytes(file.PendingPath);
            int rootOffset = Marshal.OffsetOf(typeof(RenameInfo), "RootDirectory").ToInt32();
            int lengthOffset = Marshal.OffsetOf(typeof(RenameInfo), "NameLength").ToInt32();
            int nameOffset = Marshal.OffsetOf(typeof(RenameInfo), "FirstNameCharacter").ToInt32();
            int size = nameOffset + name.Length + 2;
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(data, 0, 0); // No replacement.
                Marshal.WriteIntPtr(data, rootOffset, IntPtr.Zero);
                Marshal.WriteInt32(data, lengthOffset, name.Length);
                Marshal.Copy(name, 0, IntPtr.Add(data, nameOffset), name.Length);
                Marshal.WriteInt16(data, size - 2, 0);
                SafeFileHandle handle = file.Stream.SafeFileHandle;
                if (!SetFileInformationByHandle(handle, FileRenameInfo, data, (uint)size) ||
                    !FlushFileBuffers(handle))
                    throw new IOException("Cannot park the cache file: " + file.PendingPath,
                        new Win32Exception(Marshal.GetLastWin32Error()));
                PhysicalCacheHandle(handle, file.PendingPath);
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        private static void DeleteParkedCacheFile(CacheFile file)
        {
            const uint FileDispositionInfo = 4;
            SafeFileHandle handle = file.Stream.SafeFileHandle;
            if (PhysicalCacheHandle(handle, file.PendingPath).LinkCount != 1)
                throw new IOException("Hardlinked files are outside launcher ownership: " + file.PendingPath);
            IntPtr data = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(data, 0, 1);
                if (!SetFileInformationByHandle(handle, FileDispositionInfo, data, 1))
                    throw new IOException("Cannot release the parked cache file: " + file.PendingPath,
                        new Win32Exception(Marshal.GetLastWin32Error()));
            }
            finally { Marshal.FreeHGlobal(data); }
            file.Dispose();
            if (FilePresent(file.PendingPath)) throw new IOException("Cache file is still open: " + file.PendingPath);
        }

        private static void MoveDurable(string from, string to, bool replace)
        {
            const uint WriteThrough = 8;
            const uint ReplaceExisting = 1;
            if (!MoveFileEx(from, to, WriteThrough | (replace ? ReplaceExisting : 0)))
                throw new IOException("Could not publish " + to, new Win32Exception(Marshal.GetLastWin32Error()));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation;
            public System.Runtime.InteropServices.ComTypes.FILETIME Access;
            public System.Runtime.InteropServices.ComTypes.FILETIME Write;
            public uint VolumeSerial;
            public uint SizeHigh;
            public uint SizeLow;
            public uint LinkCount;
            public uint IndexHigh;
            public uint IndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RenameInfo
        {
            public uint ReplaceExisting;
            public IntPtr RootDirectory;
            public uint NameLength;
            public ushort FirstNameCharacter;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, uint informationClass, IntPtr information, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, uint informationClass, IntPtr information, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle file);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool MoveFileEx(string existingName, string newName, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector,
            out uint freeClusters, out uint totalClusters);
    }
}
