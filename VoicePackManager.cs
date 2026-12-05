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
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace R5M
{
    internal sealed class VoicePackFileSpec
    {
        public string Path;
        public long Size;
        public string Sha256;
        public string Url;
        public string MirrorUrl;
    }

    internal sealed class VoicePackBankPatchSpec
    {
        public string Target;
        public string PreSha256;
        public string PostSha256;
        public long Size;
        public string Sha256;
        public string Url;
        public string MirrorUrl;
    }

    internal sealed class VoicePackSpec
    {
        public string Id;
        public string Name;
        public string Language;
        public string Version;
        public string Note;
        public long DownloadBytes;
        public long DiskBytes;
        public List<VoicePackFileSpec> Files;
        public VoicePackBankPatchSpec BankPatch;
    }

    internal sealed class VoicePackManifest
    {
        public string Channel;
        public List<VoicePackSpec> Packs;
    }

    internal sealed class InstalledVoicePackFile
    {
        public string path { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public bool backed_up { get; set; }
        public string backup_name { get; set; }
        public long orig_bytes { get; set; }
        public string orig_sha256 { get; set; }
    }

    internal sealed class InstalledVoicePackBankPatch
    {
        public string target { get; set; }
        public string pre_sha256 { get; set; }
        public string post_sha256 { get; set; }
        public long bytes { get; set; }
        public string revert_patch { get; set; }
    }

    internal sealed class InstalledVoicePackReceipt
    {
        public string id { get; set; }
        public string name { get; set; }
        public string language { get; set; }
        public string version { get; set; }
        public List<InstalledVoicePackFile> files { get; set; }
        public InstalledVoicePackBankPatch bank_patch { get; set; }
    }

    internal enum VoicePackInstallState
    {
        NotInstalled = 0,
        Installed = 1,
        BuiltIn = 2
    }

    internal sealed class VoicePackStatus
    {
        public VoicePackSpec Spec;
        public VoicePackInstallState State;
        public InstalledVoicePackReceipt Receipt;
        public long OnDiskBytes;
    }

    internal static class VoicePackManager
    {
        internal const string SidecarName = "voicepacks.json";
        private const string StateDirName = ".r5m-voicepacks";
        private const string InstalledDirName = "installed";
        private const string BackupsDirName = "backups";
        private const string StagingDirName = "staging";
        private const uint FSCTL_SET_SPARSE = 0x000900C4;
        private const int IoBufSize = 1024 * 1024;
        private const int RangeThreads = 6;
        private const int RangeChunkMb = 4;
        private const long SlowRouteThresholdBps = 150L * 1024L;
        private const int SlowRouteDurationMs = 12000;
        private const long MinFullVoiceOnDiskBytes = 100L * 1024L * 1024L;
        private const long MaxSingleVoiceFileBytes = 8L * 1024L * 1024L * 1024L;
        private const long MaxBankPatchBytes = 64L * 1024L * 1024L;
        private static readonly byte[] PatchMagic = Encoding.ASCII.GetBytes("R5MPATCH");
        private static readonly Regex PackIdRx = new Regex(@"\A[a-z0-9][a-z0-9._-]{0,31}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DigestRx = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex VersionRx = new Regex(@"\A[0-9A-Za-z][0-9A-Za-z._-]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex LangRx = new Regex(@"\A(english|mandarin)\z", RegexOptions.CultureInvariant);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static VoicePackManifest FetchManifest(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] rawManifest, rawSig;
            IDictionary<string, object> parsed;
            if (!Feed.TryReadSignedSidecar(source, SidecarName, publicKeyXml, token, out rawManifest, out rawSig, out parsed))
                return null;

            long schema = ReadInt64(parsed, "schema");
            if (schema != 1)
                throw new InvalidDataException("不支持的语音包清单 schema。");

            string channel = ReadStr(parsed, "channel").Trim();
            if (String.IsNullOrEmpty(channel) || channel.Length > 32)
                throw new InvalidDataException("语音包清单缺少有效通道名。");

            object rawPacksObj;
            if (!parsed.TryGetValue("packs", out rawPacksObj) || !(rawPacksObj is object[]))
                throw new InvalidDataException("语音包清单缺少 packs 数组。");
            var rawPacks = (object[])rawPacksObj;
            if (rawPacks.Length > 16)
                throw new InvalidDataException("语音包清单项数量超出上限。");

            var packs = new List<VoicePackSpec>(rawPacks.Length);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in rawPacks)
            {
                token.ThrowIfCancellationRequested();
                var rec = item as IDictionary<string, object>;
                if (rec == null) throw new InvalidDataException("语音包条目格式无效。");
                string id = ReadStr(rec, "id").Trim();
                if (!PackIdRx.IsMatch(id) || !seenIds.Add(id))
                    throw new InvalidDataException("无效或重复的语音包 ID：" + id);
                string name = ReadStr(rec, "name").Trim();
                if (name.Length == 0 || name.Length > 128)
                    throw new InvalidDataException("无效的语音包名称：" + id);
                string lang = ReadStr(rec, "language").Trim().ToLowerInvariant();
                if (!LangRx.IsMatch(lang))
                    throw new InvalidDataException("不支持的语音包语言：" + lang);
                string version = ReadStr(rec, "version").Trim();
                if (!VersionRx.IsMatch(version))
                    throw new InvalidDataException("无效的语音包版本号：" + version);
                string note = ReadOptionalStr(rec, "note");
                if (note.Length > 512) note = note.Substring(0, 512);

                object rawFilesObj;
                if (!rec.TryGetValue("files", out rawFilesObj) || !(rawFilesObj is object[]))
                    throw new InvalidDataException("语音包缺少 files 列表：" + id);
                var rawFiles = (object[])rawFilesObj;
                if (rawFiles.Length == 0 || rawFiles.Length > 16)
                    throw new InvalidDataException("语音包文件数无效：" + id);

                var files = new List<VoicePackFileSpec>(rawFiles.Length);
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long computedDisk = 0;
                long computedDownload = 0;
                foreach (object fObj in rawFiles)
                {
                    var frec = fObj as IDictionary<string, object>;
                    if (frec == null) throw new InvalidDataException("语音包文件对象无效：" + id);
                    string rel = Feed.SafeRelative(ReadStr(frec, "path"));
                    ValidateVoiceTargetPath(rel, allowBank: false);
                    if (!seenPaths.Add(rel))
                        throw new InvalidDataException("语音包包含重复文件：" + rel);
                    long sz = ReadInt64(frec, "size");
                    if (sz <= 0 || sz > MaxSingleVoiceFileBytes)
                        throw new InvalidDataException("语音包文件大小超出范围：" + rel);
                    string sha = ReadStr(frec, "sha256").Trim().ToLowerInvariant();
                    if (!DigestRx.IsMatch(sha))
                        throw new InvalidDataException("语音包文件 SHA-256 无效：" + rel);
                    string url = ValidateSignedUrl(ReadStr(frec, "url").Trim());
                    string mirror = ReadOptionalStr(frec, "mirror_url");
                    if (mirror.Length > 0) mirror = ValidateSignedUrl(mirror);
                    files.Add(new VoicePackFileSpec
                    {
                        Path = rel,
                        Size = sz,
                        Sha256 = sha,
                        Url = url,
                        MirrorUrl = mirror.Length > 0 ? mirror : null
                    });
                    computedDisk = checked(computedDisk + sz);
                    computedDownload = checked(computedDownload + sz);
                }

                VoicePackBankPatchSpec bankPatch = null;
                object bpObj;
                if (rec.TryGetValue("bank_patch", out bpObj) && bpObj != null)
                {
                    var bp = bpObj as IDictionary<string, object>;
                    if (bp == null) throw new InvalidDataException("语音包 bank_patch 格式无效：" + id);
                    string target = Feed.SafeRelative(ReadStr(bp, "target"));
                    if (!String.Equals(target, "audio/ship/general.mbnk", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("bank_patch 仅允许作用于 audio/ship/general.mbnk：" + target);
                    string preSha = ReadStr(bp, "pre_sha256").Trim().ToLowerInvariant();
                    string postSha = ReadStr(bp, "post_sha256").Trim().ToLowerInvariant();
                    string pSha = ReadStr(bp, "sha256").Trim().ToLowerInvariant();
                    if (!DigestRx.IsMatch(preSha) || !DigestRx.IsMatch(postSha) || !DigestRx.IsMatch(pSha))
                        throw new InvalidDataException("bank_patch 摘要格式无效：" + id);
                    long pSize = ReadInt64(bp, "size");
                    if (pSize <= 92 || pSize > MaxBankPatchBytes)
                        throw new InvalidDataException("bank_patch 大小超出范围：" + id);
                    string pUrl = ValidateSignedUrl(ReadStr(bp, "url").Trim());
                    string pMirror = ReadOptionalStr(bp, "mirror_url");
                    if (pMirror.Length > 0) pMirror = ValidateSignedUrl(pMirror);
                    bankPatch = new VoicePackBankPatchSpec
                    {
                        Target = "audio/ship/general.mbnk",
                        PreSha256 = preSha,
                        PostSha256 = postSha,
                        Size = pSize,
                        Sha256 = pSha,
                        Url = pUrl,
                        MirrorUrl = pMirror.Length > 0 ? pMirror : null
                    };
                    computedDownload = checked(computedDownload + pSize);
                }

                long dlBytes = ReadOptionalInt64(rec, "download_bytes", computedDownload);
                long diskBytes = ReadOptionalInt64(rec, "disk_bytes", computedDisk);
                packs.Add(new VoicePackSpec
                {
                    Id = id,
                    Name = name,
                    Language = lang,
                    Version = version,
                    Note = note,
                    DownloadBytes = dlBytes > 0 ? dlBytes : computedDownload,
                    DiskBytes = diskBytes > 0 ? diskBytes : computedDisk,
                    Files = files,
                    BankPatch = bankPatch
                });
            }

            return new VoicePackManifest { Channel = channel, Packs = packs };
        }

        internal static List<InstalledVoicePackReceipt> ListInstalled(string gameRoot)
        {
            var list = new List<InstalledVoicePackReceipt>();
            if (String.IsNullOrWhiteSpace(gameRoot)) return list;
            string root = NormalizeRootQuiet(gameRoot);
            if (root == null) return list;
            string dir = Path.Combine(Path.Combine(root, StateDirName), InstalledDirName);
            if (!Directory.Exists(dir)) return list;
            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                InstalledVoicePackReceipt rec = ReadReceiptFile(file);
                if (rec != null) list.Add(rec);
            }
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.id, b.id));
            return list;
        }

        internal static Dictionary<string, Tuple<long, string>> GetInstalledFileOverrides(string gameRoot)
        {
            var map = new Dictionary<string, Tuple<long, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (InstalledVoicePackReceipt rec in ListInstalled(gameRoot))
            {
                if (rec.files != null)
                {
                    foreach (InstalledVoicePackFile f in rec.files)
                    {
                        if (f != null && !String.IsNullOrEmpty(f.path) && !String.IsNullOrEmpty(f.sha256))
                            map[f.path.Replace('\\', '/')] = Tuple.Create(f.bytes, f.sha256.ToLowerInvariant());
                    }
                }
                if (rec.bank_patch != null && !String.IsNullOrEmpty(rec.bank_patch.target) && !String.IsNullOrEmpty(rec.bank_patch.post_sha256))
                {
                    map[rec.bank_patch.target.Replace('\\', '/')] = Tuple.Create(rec.bank_patch.bytes, rec.bank_patch.post_sha256.ToLowerInvariant());
                }
            }
            return map;
        }

        internal static bool HasFullVoiceFiles(string gameRoot, string language)
        {
            string root = NormalizeRootQuiet(gameRoot);
            if (root == null) return false;
            string lang = (language ?? "").Trim().ToLowerInvariant();
            if (lang == "english")
            {
                string m0 = Path.Combine(root, @"audio\ship\general_english.mstr");
                string m1 = Path.Combine(root, @"audio\ship\general_english_patch_1.mstr");
                return File.Exists(m0) && File.Exists(m1) && GetFileSizeOnDisk(m0) >= MinFullVoiceOnDiskBytes;
            }
            if (lang == "mandarin")
            {
                string m0 = Path.Combine(root, @"audio\ship\general_mandarin.mstr");
                string m1 = Path.Combine(root, @"audio\ship\general_mandarin_patch_1.mstr");
                return File.Exists(m0) && File.Exists(m1) && GetFileSizeOnDisk(m0) >= MinFullVoiceOnDiskBytes;
            }
            return false;
        }

        internal static VoicePackStatus InspectStatus(string gameRoot, VoicePackSpec spec)
        {
            var st = new VoicePackStatus
            {
                Spec = spec,
                State = VoicePackInstallState.NotInstalled,
                Receipt = null,
                OnDiskBytes = 0
            };
            string root = NormalizeRootQuiet(gameRoot);
            if (root == null || spec == null) return st;

            string recPath = ReceiptPath(root, spec.Id);
            InstalledVoicePackReceipt rec = File.Exists(recPath) ? ReadReceiptFile(recPath) : null;
            if (rec != null && rec.files != null && rec.files.Count > 0)
            {
                bool allPresent = true;
                long diskSum = 0;
                foreach (InstalledVoicePackFile rf in rec.files)
                {
                    string p = Path.Combine(root, rf.path.Replace('/', '\\'));
                    if (!File.Exists(p) || new FileInfo(p).Length != rf.bytes)
                    {
                        allPresent = false;
                        break;
                    }
                    long onDisk = GetFileSizeOnDisk(p);
                    if (onDisk > 0) diskSum += onDisk;
                }
                if (allPresent)
                {
                    st.State = VoicePackInstallState.Installed;
                    st.Receipt = rec;
                    st.OnDiskBytes = diskSum;
                    return st;
                }
            }

            if (HasFullVoiceFiles(root, spec.Language))
            {
                long diskSum = 0;
                foreach (VoicePackFileSpec f in spec.Files)
                {
                    string p = Path.Combine(root, f.Path.Replace('/', '\\'));
                    if (File.Exists(p))
                    {
                        long d = GetFileSizeOnDisk(p);
                        if (d > 0) diskSum += d;
                    }
                }
                st.State = VoicePackInstallState.BuiltIn;
                st.OnDiskBytes = diskSum;
            }
            return st;
        }

        internal static InstalledVoicePackReceipt Install(string gameRoot, string catalogSource, VoicePackSpec spec,
            CancellationToken token, Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            if (spec == null) throw new ArgumentNullException("spec");
            ValidatePackId(spec.Id);
            if (spec.Files == null || spec.Files.Count == 0)
                throw new InvalidDataException("语音包缺少有效文件列表：" + spec.Id);

            string root = NormalizeVerifiedRoot(gameRoot);

            // Guard: if this voice pack is already built-in (e.g. 30GB full-s30 already ships full stock English voice)
            // and has no prior receipt, do not clobber built-in stock files unnecessarily unless files are missing/sparse.
            VoicePackStatus currentStatus = InspectStatus(root, spec);
            if (currentStatus.State == VoicePackInstallState.BuiltIn)
            {
                // Verify whether the built-in files already match signed SHA-256; if they do, record nothing & succeed cleanly.
                bool allMatch = true;
                foreach (VoicePackFileSpec f in spec.Files)
                {
                    string p = Path.Combine(root, f.Path.Replace('/', '\\'));
                    long len;
                    if (!File.Exists(p) || !String.Equals(HashFile(p, token, out len), f.Sha256, StringComparison.OrdinalIgnoreCase) || len != f.Size)
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                    throw new InvalidOperationException("当前游戏目录已内置完整的「" + spec.Name + "」，无需重复下载安装。");
            }

            // If previously installed via launcher, cleanly restore baseline first so backups stay anchored to base install.
            if (File.Exists(ReceiptPath(root, spec.Id)))
                Remove(root, spec.Id, token);

            string stateRoot = EnsureDir(Path.Combine(root, StateDirName));
            string installedDir = EnsureDir(Path.Combine(stateRoot, InstalledDirName));
            string backupsRoot = EnsureDir(Path.Combine(stateRoot, BackupsDirName));
            string stagingRoot = EnsureDir(Path.Combine(stateRoot, StagingDirName));
            // Deterministic staging dir per pack+version so MultiThreadHttpDownloader .r5mchunks resumes cleanly across pauses/restarts!
            string stage = EnsureDir(Path.Combine(stagingRoot, spec.Id + "-" + spec.Version));
            string backupDir = Path.Combine(backupsRoot, spec.Id);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);

            // Decide if bank_patch applies to this install (only when general.mbnk matches pre_sha256, e.g. 7GB neon-r3!)
            bool needBankPatch = false;
            string bankTargetPath = null;
            if (spec.BankPatch != null)
            {
                bankTargetPath = Path.Combine(root, spec.BankPatch.Target.Replace('/', '\\'));
                if (File.Exists(bankTargetPath))
                {
                    if (progress != null) progress("正在检查音频索引 bank 状态…", 0, spec.DownloadBytes);
                    long bankLen;
                    string bankSha = HashFile(bankTargetPath, token, out bankLen);
                    if (String.Equals(bankSha, spec.BankPatch.PreSha256, StringComparison.OrdinalIgnoreCase))
                        needBankPatch = true;
                }
            }

            long totalDownload = 0;
            foreach (VoicePackFileSpec f in spec.Files) totalDownload = checked(totalDownload + f.Size);
            if (needBankPatch) totalDownload = checked(totalDownload + spec.BankPatch.Size);

            // Step 1: Multi-thread resumable download (6 threads x 4 MiB, Direct Guangzhou first, Cloudflare fallback, SHA-256 verified!)
            long completedBefore = 0;
            var stagedFiles = new List<Tuple<VoicePackFileSpec, string>>();
            foreach (VoicePackFileSpec f in spec.Files)
            {
                token.ThrowIfCancellationRequested();
                string partPath = Path.Combine(stage, f.Sha256 + ".bin");
                string displayName = Path.GetFileName(f.Path);
                DownloadVoiceBlob(catalogSource, f.Url, f.MirrorUrl, displayName, f.Size, f.Sha256,
                    partPath, completedBefore, totalDownload, token, progress);
                completedBefore += f.Size;
                stagedFiles.Add(Tuple.Create(f, partPath));
            }

            string stagedBankPatchPath = null;
            if (needBankPatch)
            {
                token.ThrowIfCancellationRequested();
                stagedBankPatchPath = Path.Combine(stage, spec.BankPatch.Sha256 + ".r5mpatch");
                DownloadVoiceBlob(catalogSource, spec.BankPatch.Url, spec.BankPatch.MirrorUrl,
                    "general.mbnk 7GB 语音补丁", spec.BankPatch.Size, spec.BankPatch.Sha256,
                    stagedBankPatchPath, completedBefore, totalDownload, token, progress);
                completedBefore += spec.BankPatch.Size;
            }

            // Step 2: Prepare patched general.mbnk + reverse .r5mpatch (only 3.3 MB backup instead of 279 MB!) if needed
            string patchedBankTmp = null;
            string revertPatchTmp = null;
            long bankFileBytes = 0;
            if (needBankPatch)
            {
                if (progress != null) progress("正在应用 7GB 英文语音索引补丁…", totalDownload, totalDownload);
                patchedBankTmp = Path.Combine(stage, "general.mbnk.patched.tmp");
                revertPatchTmp = Path.Combine(stage, "revert_bank.r5mpatch");
                ApplyR5mPatch(bankTargetPath, stagedBankPatchPath, patchedBankTmp, revertPatchTmp,
                    spec.BankPatch.PreSha256, spec.BankPatch.PostSha256, token, out bankFileBytes);
            }

            // Step 3: Atomically install all files with sparse-aware backup & full rollback on error!
            var receiptFiles = new List<InstalledVoicePackFile>();
            InstalledVoicePackBankPatch appliedBankPatch = null;
            bool createdBackupDir = false;
            try
            {
                int idx = 0;
                foreach (var pair in stagedFiles)
                {
                    token.ThrowIfCancellationRequested();
                    VoicePackFileSpec f = pair.Item1;
                    string stagedPath = pair.Item2;
                    string target = Path.Combine(root, f.Path.Replace('/', '\\'));
                    EnsureDir(Path.GetDirectoryName(target));

                    var recFile = new InstalledVoicePackFile
                    {
                        path = f.Path,
                        bytes = f.Size,
                        sha256 = f.Sha256,
                        backed_up = false,
                        backup_name = "",
                        orig_bytes = 0,
                        orig_sha256 = ""
                    };

                    if (File.Exists(target))
                    {
                        if (!createdBackupDir)
                        {
                            EnsureDir(backupDir);
                            createdBackupDir = true;
                        }
                        string bname = idx.ToString("D3", CultureInfo.InvariantCulture) + ".bak";
                        string bpath = Path.Combine(backupDir, bname);
                        long origBytes;
                        string origSha;
                        if (progress != null) progress("正在备份原始文件 " + Path.GetFileName(f.Path) + "…", totalDownload, totalDownload);
                        CopySparseAware(target, bpath, token, out origBytes, out origSha);
                        recFile.backed_up = true;
                        recFile.backup_name = bname;
                        recFile.orig_bytes = origBytes;
                        recFile.orig_sha256 = origSha;
                        try
                        {
                            File.Delete(target);
                        }
                        catch (IOException ex)
                        {
                            throw new IOException("无法写入 " + f.Path + "，请先关闭正在运行的游戏后再安装语音包。", ex);
                        }
                    }

                    File.Move(stagedPath, target);
                    receiptFiles.Add(recFile);
                    idx++;
                }

                if (needBankPatch)
                {
                    if (!createdBackupDir)
                    {
                        EnsureDir(backupDir);
                        createdBackupDir = true;
                    }
                    string savedRevert = Path.Combine(backupDir, "revert_bank.r5mpatch");
                    if (File.Exists(savedRevert)) File.Delete(savedRevert);
                    File.Move(revertPatchTmp, savedRevert);

                    try
                    {
                        if (File.Exists(bankTargetPath)) File.Delete(bankTargetPath);
                        File.Move(patchedBankTmp, bankTargetPath);
                    }
                    catch (IOException ex)
                    {
                        throw new IOException("无法更新 audio/ship/general.mbnk，请先关闭正在运行的游戏后再安装语音包。", ex);
                    }

                    appliedBankPatch = new InstalledVoicePackBankPatch
                    {
                        target = spec.BankPatch.Target,
                        pre_sha256 = spec.BankPatch.PreSha256,
                        post_sha256 = spec.BankPatch.PostSha256,
                        bytes = bankFileBytes,
                        revert_patch = "revert_bank.r5mpatch"
                    };
                }
            }
            catch
            {
                // Rollback bank patch if already applied
                if (appliedBankPatch != null && bankTargetPath != null)
                {
                    try
                    {
                        string savedRevert = Path.Combine(backupDir, appliedBankPatch.revert_patch);
                        if (File.Exists(savedRevert) && File.Exists(bankTargetPath))
                        {
                            string rbTmp = bankTargetPath + ".r5m-rb-" + Guid.NewGuid().ToString("N");
                            long rbBytes;
                            ApplyR5mPatch(bankTargetPath, savedRevert, rbTmp, null,
                                appliedBankPatch.post_sha256, appliedBankPatch.pre_sha256, CancellationToken.None, out rbBytes);
                            File.Delete(bankTargetPath);
                            File.Move(rbTmp, bankTargetPath);
                        }
                    }
                    catch (Exception) { }
                }
                // Rollback moved files in reverse order
                for (int i = receiptFiles.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        InstalledVoicePackFile rf = receiptFiles[i];
                        string target = Path.Combine(root, rf.path.Replace('/', '\\'));
                        if (File.Exists(target)) File.Delete(target);
                        if (rf.backed_up)
                        {
                            string bpath = Path.Combine(backupDir, rf.backup_name);
                            if (File.Exists(bpath)) File.Move(bpath, target);
                        }
                    }
                    catch (Exception) { }
                }
                if (Directory.Exists(backupDir))
                {
                    try { Directory.Delete(backupDir, true); } catch (IOException) { }
                }
                throw;
            }

            var receipt = new InstalledVoicePackReceipt
            {
                id = spec.Id,
                name = spec.Name,
                language = spec.Language,
                version = spec.Version,
                files = receiptFiles,
                bank_patch = appliedBankPatch
            };
            WriteJsonAtomic(Path.Combine(installedDir, spec.Id + ".json"), receipt);

            // Clean staging directory only after receipt is committed cleanly
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (progress != null) progress("语音包 " + spec.Name + " 安装完成", totalDownload, totalDownload);
            return receipt;
        }

        internal static void Remove(string gameRoot, string packId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidatePackId(packId);
            string root = NormalizeVerifiedRoot(gameRoot);
            string recPath = ReceiptPath(root, packId);
            if (!File.Exists(recPath))
                throw new InvalidOperationException("语音包 " + packId + " 尚未通过启动器安装（内置语音包无需卸载）。");

            InstalledVoicePackReceipt receipt = ReadReceiptFile(recPath);
            if (receipt == null || receipt.files == null)
                throw new InvalidDataException("语音包收据已损坏：" + packId);

            string backupDir = Path.Combine(Path.Combine(Path.Combine(root, StateDirName), BackupsDirName), packId);

            // Step 1: Revert general.mbnk patch first if applied
            if (receipt.bank_patch != null)
            {
                token.ThrowIfCancellationRequested();
                string bankTarget = Path.Combine(root, receipt.bank_patch.target.Replace('/', '\\'));
                string revertPath = Path.Combine(backupDir, receipt.bank_patch.revert_patch ?? "");
                if (!File.Exists(revertPath))
                    throw new FileNotFoundException("缺少音频索引回滚补丁，无法卸载：" + receipt.bank_patch.target, revertPath);
                long curLen;
                string curSha = HashFile(bankTarget, token, out curLen);
                if (String.Equals(curSha, receipt.bank_patch.post_sha256, StringComparison.OrdinalIgnoreCase))
                {
                    string tmp = bankTarget + ".r5m-revert-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        long outLen;
                        ApplyR5mPatch(bankTarget, revertPath, tmp, null,
                            receipt.bank_patch.post_sha256, receipt.bank_patch.pre_sha256, token, out outLen);
                        try
                        {
                            File.Delete(bankTarget);
                            File.Move(tmp, bankTarget);
                        }
                        catch (IOException ex)
                        {
                            throw new IOException("无法还原 audio/ship/general.mbnk，请先关闭正在运行的游戏后再卸载语音包。", ex);
                        }
                    }
                    finally
                    {
                        if (File.Exists(tmp)) { try { File.Delete(tmp); } catch (IOException) { } }
                    }
                }
                else if (!String.Equals(curSha, receipt.bank_patch.pre_sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("audio/ship/general.mbnk 已被其他操作修改，拒绝盲目回滚。");
                }
            }

            // Step 2: Restore backed-up sparse stubs OR delete added files
            foreach (InstalledVoicePackFile rf in receipt.files)
            {
                token.ThrowIfCancellationRequested();
                ValidateVoiceTargetPath(rf.path, allowBank: false);
                string target = Path.Combine(root, rf.path.Replace('/', '\\'));
                if (rf.backed_up)
                {
                    string bpath = Path.Combine(backupDir, rf.backup_name);
                    if (!File.Exists(bpath))
                        throw new FileNotFoundException("缺少语音包基线备份，无法还原：" + rf.path, bpath);
                    string tmp = target + ".r5m-restore-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        long restoredBytes;
                        string restoredSha;
                        CopySparseAware(bpath, tmp, token, out restoredBytes, out restoredSha);
                        if (restoredBytes != rf.orig_bytes || !String.Equals(restoredSha, rf.orig_sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("基线备份 SHA-256 校验失败：" + rf.path);
                        try
                        {
                            if (File.Exists(target)) File.Delete(target);
                            File.Move(tmp, target);
                        }
                        catch (IOException ex)
                        {
                            throw new IOException("无法还原 " + rf.path + "，请先关闭正在运行的游戏后再卸载语音包。", ex);
                        }
                    }
                    finally
                    {
                        if (File.Exists(tmp)) { try { File.Delete(tmp); } catch (IOException) { } }
                    }
                }
                else
                {
                    if (File.Exists(target))
                    {
                        try { File.Delete(target); }
                        catch (IOException ex)
                        {
                            throw new IOException("无法删除 " + rf.path + "，请先关闭正在运行的游戏后再卸载语音包。", ex);
                        }
                    }
                }
            }

            File.Delete(recPath);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
        }

        internal static List<string> Verify(string gameRoot, string packId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidatePackId(packId);
            string root = NormalizeVerifiedRoot(gameRoot);
            string recPath = ReceiptPath(root, packId);
            if (!File.Exists(recPath))
                throw new InvalidOperationException("语音包 " + packId + " 尚未安装。");

            InstalledVoicePackReceipt receipt = ReadReceiptFile(recPath);
            if (receipt == null || receipt.files == null)
                throw new InvalidDataException("语音包收据已损坏：" + packId);

            var bad = new List<string>();
            foreach (InstalledVoicePackFile rf in receipt.files)
            {
                token.ThrowIfCancellationRequested();
                string target = Path.Combine(root, rf.path.Replace('/', '\\'));
                if (!File.Exists(target))
                {
                    bad.Add(rf.path);
                    continue;
                }
                long actualLen;
                string actualSha = HashFile(target, token, out actualLen);
                if (actualLen != rf.bytes || !String.Equals(actualSha, rf.sha256, StringComparison.OrdinalIgnoreCase))
                    bad.Add(rf.path);
            }
            if (receipt.bank_patch != null)
            {
                token.ThrowIfCancellationRequested();
                string bankTarget = Path.Combine(root, receipt.bank_patch.target.Replace('/', '\\'));
                long actualLen;
                if (!File.Exists(bankTarget) ||
                    !String.Equals(HashFile(bankTarget, token, out actualLen), receipt.bank_patch.post_sha256, StringComparison.OrdinalIgnoreCase) ||
                    actualLen != receipt.bank_patch.bytes)
                    bad.Add(receipt.bank_patch.target);
            }
            return bad;
        }

        private static void DownloadVoiceBlob(
            string catalogSource,
            string urlOrRelative,
            string mirrorUrlOrNull,
            string displayName,
            long expectedSize,
            string expectedSha256,
            string partPath,
            long globalBaseBytes,
            long globalTotalBytes,
            CancellationToken token,
            Action<string, long, long> progress)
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

            // If file already staged & SHA-256 verified from previous interrupted attempt, reuse instantly!
            if (File.Exists(partPath) && new FileInfo(partPath).Length == expectedSize &&
                !File.Exists(MultiThreadHttpDownloader.BitmapPathFor(partPath)))
            {
                long existingLen;
                if (String.Equals(HashFile(partPath, token, out existingLen), expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (progress != null) progress("已复用校验缓存 · " + displayName, globalBaseBytes + expectedSize, globalTotalBytes);
                    return;
                }
            }

            if (localSrcPath != null || expectedSize < 8L * 1024L * 1024L)
            {
                Feed.DownloadVerifiedUrlDirectFirst(catalogSource, urlOrRelative, expectedSize, expectedSha256,
                    partPath, SlowRouteThresholdBps, SlowRouteDurationMs, token,
                    delegate(long done)
                    {
                        if (progress != null)
                            progress("下载 " + displayName, globalBaseBytes + done, globalTotalBytes);
                    });
                return;
            }

            List<Feed.HotfixRoute> routes = Feed.BuildDirectFirstRoutes(absoluteUri, mirrorUri);
            MultiThreadHttpDownloader.DownloadHotfixChunked(
                routes, displayName, expectedSize, expectedSha256, expectedSha256, partPath,
                RangeThreads, RangeChunkMb, SlowRouteThresholdBps, SlowRouteDurationMs, token,
                delegate(long fileDone, int downBps, int threads, string routeLabel)
                {
                    if (progress != null)
                    {
                        string msg = String.Format(CultureInfo.InvariantCulture,
                            "MTHTTP|down={0}|threads={1}|mirror={2} · {3}",
                            downBps, threads, routeLabel ?? "广州直连", displayName);
                        progress(msg, globalBaseBytes + fileDone, globalTotalBytes);
                    }
                });
        }

        private static void ApplyR5mPatch(
            string srcBankPath,
            string patchPath,
            string dstBankPath,
            string reversePatchOutOrNull,
            string expectedPreSha,
            string expectedPostSha,
            CancellationToken token,
            out long outputBytes)
        {
            byte[] bankBytes = File.ReadAllBytes(srcBankPath);
            outputBytes = bankBytes.Length;
            string actualPre = ComputeSha256Hex(bankBytes);
            if (!String.Equals(actualPre, expectedPreSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("音频索引补丁前像 SHA-256 不匹配。");

            byte[] patchBytes = File.ReadAllBytes(patchPath);
            if (patchBytes.Length < 92)
                throw new InvalidDataException("音频索引补丁文件头不完整。");
            for (int i = 0; i < 8; i++)
                if (patchBytes[i] != PatchMagic[i])
                    throw new InvalidDataException("音频索引补丁魔数无效。");

            uint ver = BitConverter.ToUInt32(patchBytes, 8);
            ulong expectedFileSize = BitConverter.ToUInt64(patchBytes, 12);
            if (ver != 1 || (long)expectedFileSize != bankBytes.Length)
                throw new InvalidDataException("音频索引补丁版本或目标大小不匹配。");

            string hdrPre = HexSlice(patchBytes, 20, 32);
            string hdrPost = HexSlice(patchBytes, 52, 32);
            if (!String.Equals(hdrPre, expectedPreSha, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(hdrPost, expectedPostSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("音频索引补丁头摘要与签名清单不一致。");

            uint count = BitConverter.ToUInt32(patchBytes, 84);
            uint recSize = BitConverter.ToUInt32(patchBytes, 88);
            long entryBytes = checked(8L + (long)recSize);
            long expectedPatchLen = checked(92L + (long)count * entryBytes);
            if (recSize == 0 || recSize > 4096 || expectedPatchLen != patchBytes.Length)
                throw new InvalidDataException("音频索引补丁记录长度校验失败。");

            byte[] revBuf = reversePatchOutOrNull != null ? new byte[patchBytes.Length] : null;
            if (revBuf != null)
            {
                Buffer.BlockCopy(patchBytes, 0, revBuf, 0, 20);
                // Swap pre <-> post in reverse patch header!
                Buffer.BlockCopy(patchBytes, 52, revBuf, 20, 32);
                Buffer.BlockCopy(patchBytes, 20, revBuf, 52, 32);
                Buffer.BlockCopy(patchBytes, 84, revBuf, 84, 8);
            }

            long pos = 92;
            for (uint i = 0; i < count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                long off = checked((long)BitConverter.ToUInt64(patchBytes, (int)pos));
                if (off < 0 || off + recSize > bankBytes.Length)
                    throw new InvalidDataException("音频索引补丁偏移越界。");
                if (revBuf != null)
                {
                    Buffer.BlockCopy(patchBytes, (int)pos, revBuf, (int)pos, 8);
                    Buffer.BlockCopy(bankBytes, (int)off, revBuf, (int)(pos + 8), (int)recSize);
                }
                Buffer.BlockCopy(patchBytes, (int)(pos + 8), bankBytes, (int)off, (int)recSize);
                pos += entryBytes;
            }

            string actualPost = ComputeSha256Hex(bankBytes);
            if (!String.Equals(actualPost, expectedPostSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("音频索引补丁应用后 SHA-256 校验失败。");

            if (File.Exists(dstBankPath)) File.Delete(dstBankPath);
            File.WriteAllBytes(dstBankPath, bankBytes);
            if (revBuf != null)
            {
                if (File.Exists(reversePatchOutOrNull)) File.Delete(reversePatchOutOrNull);
                File.WriteAllBytes(reversePatchOutOrNull, revBuf);
            }
        }

        internal static long GetFileSizeOnDisk(string path)
        {
            if (String.IsNullOrEmpty(path) || !File.Exists(path)) return -1;
            uint high;
            uint low = GetCompressedFileSizeW(path, out high);
            if (low == 0xFFFFFFFFu)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 0)
                {
                    try { return new FileInfo(path).Length; }
                    catch (IOException) { return -1; }
                }
            }
            return ((long)high << 32) | low;
        }

        private static void CopySparseAware(string srcPath, string dstPath, CancellationToken token, out long length, out string sha256)
        {
            byte[] buf = new byte[IoBufSize];
            using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, IoBufSize))
            using (var dst = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, IoBufSize))
            using (var sha = SHA256.Create())
            {
                bool sparse = TrySetSparse(dst.SafeFileHandle);
                long total = src.Length;
                long pos = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buf, 0, n, null, 0);
                    if (sparse)
                    {
                        int off = 0;
                        while (off < n)
                        {
                            int pageEnd = Math.Min(off + 4096, n);
                            int plen = pageEnd - off;
                            if (plen == 4096 && IsAllZero(buf, off, plen))
                            {
                                pos += plen;
                                dst.Seek(pos, SeekOrigin.Begin);
                            }
                            else
                            {
                                dst.Write(buf, off, plen);
                                pos += plen;
                            }
                            off = pageEnd;
                        }
                    }
                    else
                    {
                        dst.Write(buf, 0, n);
                        pos += n;
                    }
                }
                dst.SetLength(total);
                dst.Flush(true);
                sha.TransformFinalBlock(buf, 0, 0);
                length = total;
                sha256 = Hex(sha.Hash);
            }
        }

        private static bool IsAllZero(byte[] buf, int offset, int count)
        {
            int end = offset + count;
            for (int i = offset; i < end; i++)
                if (buf[i] != 0) return false;
            return true;
        }

        private static string HashFile(string path, CancellationToken token, out long length)
        {
            byte[] buf = new byte[IoBufSize];
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, IoBufSize))
            using (var sha = SHA256.Create())
            {
                length = src.Length;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buf, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                return Hex(sha.Hash);
            }
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(data));
        }

        private static string NormalizeVerifiedRoot(string gameRoot)
        {
            LocalGame.Inspect(gameRoot);
            return Path.GetFullPath(gameRoot).TrimEnd('\\', '/');
        }

        private static string NormalizeRootQuiet(string gameRoot)
        {
            if (String.IsNullOrWhiteSpace(gameRoot)) return null;
            try
            {
                string full = Path.GetFullPath(gameRoot).TrimEnd('\\', '/');
                return Directory.Exists(full) ? full : null;
            }
            catch (Exception) { return null; }
        }

        private static void ValidatePackId(string packId)
        {
            if (String.IsNullOrEmpty(packId) || !PackIdRx.IsMatch(packId))
                throw new ArgumentException("无效的语音包标识：" + packId);
        }

        private static void ValidateVoiceTargetPath(string rel, bool allowBank)
        {
            string norm = Feed.SafeRelative(rel).ToLowerInvariant();
            bool ok = norm.StartsWith("audio/ship/general_", StringComparison.Ordinal) && norm.EndsWith(".mstr", StringComparison.Ordinal);
            if (allowBank && norm == "audio/ship/general.mbnk") ok = true;
            if (!ok)
                throw new InvalidDataException("语音包目标路径超出允许范围：" + rel);
        }

        private static string ValidateSignedUrl(string url)
        {
            if (String.IsNullOrWhiteSpace(url) || url.Length > 512)
                throw new InvalidDataException("语音包下载地址无效。");
            if (url.StartsWith("/", StringComparison.Ordinal))
            {
                if (url.StartsWith("//", StringComparison.Ordinal) || url.IndexOf("..", StringComparison.Ordinal) >= 0)
                    throw new InvalidDataException("语音包相对下载地址无效：" + url);
                return url;
            }
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) ||
                    (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) ||
                    u.UserInfo.Length != 0 || u.Fragment.Length != 0)
                    throw new InvalidDataException("语音包绝对下载地址无效：" + url);
                return url;
            }
            return Feed.SafeRelative(url);
        }

        private static string ReceiptPath(string root, string packId)
        {
            return Path.Combine(Path.Combine(Path.Combine(root, StateDirName), InstalledDirName), packId + ".json");
        }

        private static InstalledVoicePackReceipt ReadReceiptFile(string path)
        {
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var rec = serializer.Deserialize<InstalledVoicePackReceipt>(File.ReadAllText(path, StrictUtf8));
                if (rec == null || String.IsNullOrEmpty(rec.id) || !PackIdRx.IsMatch(rec.id) || rec.files == null)
                    return null;
                foreach (InstalledVoicePackFile f in rec.files)
                {
                    if (f == null || String.IsNullOrEmpty(f.path) || f.sha256 == null || !DigestRx.IsMatch(f.sha256.ToLowerInvariant()))
                        return null;
                }
                return rec;
            }
            catch (Exception) { return null; }
        }

        private static void WriteJsonAtomic(string path, object value)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] data = StrictUtf8.GetBytes(new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.Serialize(value));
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
                if (File.Exists(tmp)) { try { File.Delete(tmp); } catch (IOException) { } }
            }
        }

        private static string EnsureDir(string dir)
        {
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string ReadStr(IDictionary<string, object> obj, string key)
        {
            object v;
            if (!obj.TryGetValue(key, out v) || !(v is string))
                throw new InvalidDataException("语音包清单缺少字符串字段：" + key);
            return (string)v;
        }

        private static string ReadOptionalStr(IDictionary<string, object> obj, string key)
        {
            object v;
            if (!obj.TryGetValue(key, out v) || !(v is string)) return String.Empty;
            return ((string)v).Trim();
        }

        private static long ReadInt64(IDictionary<string, object> obj, string key)
        {
            object v;
            if (!obj.TryGetValue(key, out v))
                throw new InvalidDataException("语音包清单缺少整数字段：" + key);
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            if (v is decimal) return (long)(decimal)v;
            throw new InvalidDataException("语音包清单整数字段无效：" + key);
        }

        private static long ReadOptionalInt64(IDictionary<string, object> obj, string key, long fallback)
        {
            object v;
            if (!obj.TryGetValue(key, out v) || v == null) return fallback;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            if (v is decimal) return (long)(decimal)v;
            return fallback;
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static string HexSlice(byte[] buf, int offset, int count)
        {
            var sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
                sb.Append(buf[offset + i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static bool TrySetSparse(SafeFileHandle handle)
        {
            uint returned;
            return DeviceIoControl(handle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr inBuf, uint inSize,
            IntPtr outBuf, uint outSize, out uint bytesReturned, IntPtr overlapped);
    }
}
