using System;
using System.Collections;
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
    internal sealed class InstalledAddonFile
    {
        public string path { get; set; }
        public long bytes { get; set; }
        public string sha256 { get; set; }
        public bool backed_up { get; set; }
        public string backup_name { get; set; }
        public long orig_bytes { get; set; }
        public string orig_sha256 { get; set; }
    }

    internal sealed class InstalledAddonReceipt
    {
        public string id { get; set; }
        public string name { get; set; }
        public string kind { get; set; }
        public string language { get; set; }
        public string version { get; set; }
        public List<InstalledAddonFile> files { get; set; }
    }

    internal static class AddonManager
    {
        private const string StateDirName = ".r5m-addons";
        private const string InstalledDirName = "installed";
        private const string BackupsDirName = "backups";
        private const string StagingDirName = "staging";
        private const string LzmaDllName = "liblzma-5.dll";
        private const string LzmaDllSha = "dc9edb9bd83b0371fe68d96cb3e70cd17b7a5aba958326a18f8210cb812432e9";
        private const uint FSCTL_SET_SPARSE = 0x000900C4;
        private const uint LzmaConcatenated = 0x08u;
        private const uint LzmaOk = 0u;
        private const uint LzmaStreamEnd = 1u;
        private const uint LzmaRun = 0u;
        private const uint LzmaFinish = 3u;
        private const ulong XzMemLimit = 4UL << 30;
        private const int IoBufSize = 1024 * 1024;
        private static readonly Regex AddonIdRx = new Regex(@"\A[a-z0-9][a-z0-9._-]{0,31}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DigestRx = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static List<InstalledAddonReceipt> ListInstalled(string gameRoot)
        {
            string root = NormalizeVerifiedRoot(gameRoot);
            var list = new List<InstalledAddonReceipt>();
            string dir = Path.Combine(Path.Combine(root, StateDirName), InstalledDirName);
            if (!Directory.Exists(dir)) return list;
            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                InstalledAddonReceipt rec = ReadReceiptFile(file);
                if (rec != null) list.Add(rec);
            }
            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.id, b.id));
            return list;
        }

        internal static InstalledAddonReceipt GetInstalled(string gameRoot, string addonId)
        {
            ValidateAddonId(addonId);
            string root = NormalizeVerifiedRoot(gameRoot);
            string path = ReceiptPath(root, addonId);
            if (!File.Exists(path)) return null;
            return ReadReceiptFile(path);
        }

        internal static InstalledAddonReceipt Install(string gameRoot, string source, AddonSpec addon,
            CancellationToken token, Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            if (addon == null) throw new ArgumentNullException("addon");
            ValidateAddonId(addon.Id);
            if (!addon.Available)
                throw new InvalidOperationException("扩展包 " + addon.Id + " 当前不可用：" + addon.Note);
            if (addon.Files == null || addon.Files.Count == 0)
                throw new InvalidDataException("扩展包 " + addon.Id + " 缺少签名载荷。");

            string root = NormalizeVerifiedRoot(gameRoot);
            if (File.Exists(ReceiptPath(root, addon.Id)))
            {
                // Cleanly restore previous version/install first so backups stay anchored to the exact base install.
                Remove(root, addon.Id, token);
            }

            string stateRoot = EnsureDir(Path.Combine(root, StateDirName));
            string installedDir = EnsureDir(Path.Combine(stateRoot, InstalledDirName));
            string backupsRoot = EnsureDir(Path.Combine(stateRoot, BackupsDirName));
            string stagingRoot = EnsureDir(Path.Combine(stateRoot, StagingDirName));
            string stage = EnsureDir(Path.Combine(stagingRoot, Guid.NewGuid().ToString("N")));
            string backupDir = Path.Combine(backupsRoot, addon.Id);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);

            try
            {
                // Step 1: Fetch all signed payloads into isolated staging directory (verified SHA-256 via Feed.Fetch!)
                long totalFetch = 0;
                foreach (Payload p in addon.Files) totalFetch = checked(totalFetch + p.Size);
                long fetched = 0;
                var stagedByRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Payload p in addon.Files)
                {
                    token.ThrowIfCancellationRequested();
                    string rel = Feed.SafeRelative(p.Path);
                    string partPath = Path.Combine(stage, "fetch_" + stagedByRel.Count.ToString(CultureInfo.InvariantCulture) + ".bin");
                    long baseDone = fetched;
                    Feed.Fetch(source, p, partPath, token, bytes =>
                    {
                        if (progress != null) progress("获取扩展包 " + addon.Id + " · " + rel, baseDone + bytes, totalFetch);
                    });
                    fetched += p.Size;
                    stagedByRel[rel] = partPath;
                    if (progress != null) progress("已验签 " + rel, fetched, totalFetch);
                }

                // Step 2: Materialize target game-relative files into staging (raw or xz-sparse)
                var stagedTargets = new List<Tuple<string, string, long, string>>(); // rel, stagedFile, bytes, sha256
                if (addon.Format == "raw")
                {
                    foreach (Payload p in addon.Files)
                    {
                        string rel = Feed.SafeRelative(p.Path);
                        ValidateTargetPath(rel);
                        stagedTargets.Add(Tuple.Create(rel, stagedByRel[rel], p.Size, p.Sha256));
                    }
                }
                else if (addon.Format == "xz-sparse")
                {
                    MaterializeXzSparse(root, stage, stagedByRel, stagedTargets, token, progress);
                }
                else
                {
                    throw new InvalidDataException("不支持的扩展包格式：" + addon.Format);
                }

                // Step 3: Backup any existing base files (sparse-aware!) & install new files with rollback on error
                var receiptFiles = new List<InstalledAddonFile>();
                bool createdBackupDir = false;
                try
                {
                    int idx = 0;
                    foreach (var item in stagedTargets)
                    {
                        token.ThrowIfCancellationRequested();
                        string rel = item.Item1;
                        string stagedFile = item.Item2;
                        long expectedBytes = item.Item3;
                        string expectedSha = item.Item4;
                        string target = Path.Combine(root, rel.Replace('/', '\\'));
                        EnsureDir(Path.GetDirectoryName(target));

                        var recFile = new InstalledAddonFile
                        {
                            path = rel,
                            bytes = expectedBytes,
                            sha256 = expectedSha,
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
                            CopySparseAware(target, bpath, token, out origBytes, out origSha);
                            recFile.backed_up = true;
                            recFile.backup_name = bname;
                            recFile.orig_bytes = origBytes;
                            recFile.orig_sha256 = origSha;
                            File.Delete(target);
                        }

                        File.Move(stagedFile, target);
                        receiptFiles.Add(recFile);
                        idx++;
                    }
                }
                catch
                {
                    // Best-effort rollback of already-moved files in reverse order
                    for (int i = receiptFiles.Count - 1; i >= 0; i--)
                    {
                        try
                        {
                            InstalledAddonFile rf = receiptFiles[i];
                            string target = Path.Combine(root, rf.path.Replace('/', '\\'));
                            if (File.Exists(target)) File.Delete(target);
                            if (rf.backed_up)
                            {
                                string bpath = Path.Combine(backupDir, rf.backup_name);
                                if (File.Exists(bpath)) File.Move(bpath, target);
                            }
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    if (Directory.Exists(backupDir))
                    {
                        try { Directory.Delete(backupDir, true); } catch (IOException) { }
                    }
                    throw;
                }

                var receipt = new InstalledAddonReceipt
                {
                    id = addon.Id,
                    name = addon.Name,
                    kind = addon.Kind,
                    language = addon.Language,
                    version = addon.Version,
                    files = receiptFiles
                };
                WriteJsonAtomic(Path.Combine(installedDir, addon.Id + ".json"), receipt);
                if (progress != null) progress("扩展包 " + addon.Id + " 安装完成", totalFetch, totalFetch);
                return receipt;
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    try { Directory.Delete(stage, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static void Remove(string gameRoot, string addonId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidateAddonId(addonId);
            string root = NormalizeVerifiedRoot(gameRoot);
            string recPath = ReceiptPath(root, addonId);
            if (!File.Exists(recPath))
                throw new InvalidOperationException("扩展包 " + addonId + " 尚未安装。");
            InstalledAddonReceipt receipt = ReadReceiptFile(recPath);
            if (receipt == null || receipt.files == null)
                throw new InvalidDataException("扩展包收据已损坏：" + addonId);

            string backupDir = Path.Combine(Path.Combine(Path.Combine(root, StateDirName), BackupsDirName), addonId);
            foreach (InstalledAddonFile rf in receipt.files)
            {
                token.ThrowIfCancellationRequested();
                ValidateTargetPath(rf.path);
                string target = Path.Combine(root, rf.path.Replace('/', '\\'));
                if (rf.backed_up)
                {
                    string bpath = Path.Combine(backupDir, rf.backup_name);
                    if (!File.Exists(bpath))
                        throw new FileNotFoundException("缺少基线备份文件，无法回滚：" + rf.path, bpath);
                    string tmp = target + ".r5m-restore-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        long restoredBytes;
                        string restoredSha;
                        CopySparseAware(bpath, tmp, token, out restoredBytes, out restoredSha);
                        if (restoredBytes != rf.orig_bytes || !String.Equals(restoredSha, rf.orig_sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("基线备份 SHA-256 校验失败：" + rf.path);
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(tmp, target);
                    }
                    finally
                    {
                        if (File.Exists(tmp)) { try { File.Delete(tmp); } catch (IOException) { } }
                    }
                }
                else
                {
                    if (File.Exists(target)) File.Delete(target);
                }
            }

            File.Delete(recPath);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
        }

        internal static List<string> Verify(string gameRoot, string addonId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidateAddonId(addonId);
            string root = NormalizeVerifiedRoot(gameRoot);
            string recPath = ReceiptPath(root, addonId);
            if (!File.Exists(recPath))
                throw new InvalidOperationException("扩展包 " + addonId + " 尚未安装。");
            InstalledAddonReceipt receipt = ReadReceiptFile(recPath);
            if (receipt == null || receipt.files == null)
                throw new InvalidDataException("扩展包收据已损坏：" + addonId);

            var bad = new List<string>();
            foreach (InstalledAddonFile rf in receipt.files)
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
            return bad;
        }

        internal static void ResolveLaunchLanguages(string gameRoot, string requestedText, string requestedVoice,
            out string textLang, out string voiceLang)
        {
            string root = NormalizeVerifiedRoot(gameRoot);
            bool hasEnText = File.Exists(Path.Combine(root, @"paks\Win64\localization_english.rpak"));
            bool hasZhVoice = VoicePackManager.HasFullVoiceFiles(root, "mandarin");

            string reqText = (requestedText ?? "schinese").Trim().ToLowerInvariant();
            if (reqText == "english")
            {
                if (!hasEnText)
                    throw new InvalidOperationException("尚未安装英文文本扩展包（en-text），请先安装后再切换英文界面。");
                textLang = "english";
            }
            else if (reqText == "schinese" || reqText == "auto" || reqText.Length == 0)
            {
                textLang = "schinese";
            }
            else
            {
                throw new ArgumentException("不支持的文本语言：" + requestedText);
            }

            string reqVoice = (requestedVoice ?? "english").Trim().ToLowerInvariant();
            if (reqVoice == "mandarin" || reqVoice == "zh" || reqVoice == "schinese")
            {
                if (!hasZhVoice)
                    throw new InvalidOperationException("尚未安装中文普通话语音包（zh-voice），请在右侧「工具与语言」中一键安装后再切换中文语音。");
                voiceLang = "mandarin";
            }
            else if (reqVoice == "english" || reqVoice == "silent" || reqVoice == "auto" || reqVoice.Length == 0)
            {
                voiceLang = "english";
            }
            else
            {
                throw new ArgumentException("不支持的语音语言：" + requestedVoice);
            }
        }

        private static void MaterializeXzSparse(string gameRoot, string stage, Dictionary<string, string> stagedByRel,
            List<Tuple<string, string, long, string>> outputs, CancellationToken token, Action<string, long, long> progress)
        {
            string indexPath;
            if (!stagedByRel.TryGetValue("addon.index.json", out indexPath))
                throw new InvalidDataException("xz-sparse 扩展包缺少 addon.index.json。");

            var serializer = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 32 };
            var doc = serializer.DeserializeObject(File.ReadAllText(indexPath, StrictUtf8)) as IDictionary<string, object>;
            if (doc == null || !doc.ContainsKey("format") || !Equals(doc["format"], "mrvn-addon-xz-v1") ||
                !doc.ContainsKey("carrier") || !doc.ContainsKey("files"))
                throw new InvalidDataException("不支持的 xz-sparse 扩展包索引格式。");

            var carrierObj = doc["carrier"] as IDictionary<string, object>;
            if (carrierObj == null || !carrierObj.ContainsKey("file") || !carrierObj.ContainsKey("bytes") || !carrierObj.ContainsKey("sha256"))
                throw new InvalidDataException("xz-sparse 索引缺少 carrier 描述。");
            string carrierRel = Feed.SafeRelative((string)carrierObj["file"]);
            string carrierPath;
            if (!stagedByRel.TryGetValue(carrierRel, out carrierPath))
                throw new InvalidDataException("xz-sparse 扩展包缺少载体文件：" + carrierRel);
            long carrierBytes = ToInt64(carrierObj["bytes"]);
            string carrierSha = ((string)carrierObj["sha256"]).ToLowerInvariant();
            long actualCarrierLen;
            if (HashFile(carrierPath, token, out actualCarrierLen) != carrierSha || actualCarrierLen != carrierBytes)
                throw new InvalidDataException("xz-sparse 载体文件校验失败：" + carrierRel);

            var filesMap = doc["files"] as IDictionary<string, object>;
            if (filesMap == null || filesMap.Count == 0)
                throw new InvalidDataException("xz-sparse 索引不包含输出文件。");

            var order = new List<string>();
            if (doc.ContainsKey("order") && doc["order"] is object[])
            {
                foreach (object o in (object[])doc["order"]) order.Add((string)o);
            }
            else
            {
                foreach (string k in filesMap.Keys) order.Add(k);
                order.Sort(StringComparer.Ordinal);
            }

            string dllPath = ResolveVerifiedLzmaDll(gameRoot, stagedByRel, token);
            IntPtr hMod = LoadLibraryExW(dllPath, IntPtr.Zero, 0x00000100u | 0x00000800u);
            if (hMod == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法加载 liblzma-5.dll：" + dllPath);

            try
            {
                var streamDecoder = GetDelegate<LzmaStreamDecoderFn>(hMod, "lzma_stream_decoder");
                var codeFn = GetDelegate<LzmaCodeFn>(hMod, "lzma_code");
                var endFn = GetDelegate<LzmaEndFn>(hMod, "lzma_end");

                var strm = new LzmaStream();
                if (streamDecoder(ref strm, XzMemLimit, LzmaConcatenated) != LzmaOk)
                    throw new InvalidDataException("无法初始化 XZ 解码器。");

                try
                {
                    using (var carrierStream = new FileStream(carrierPath, FileMode.Open, FileAccess.Read, FileShare.Read, IoBufSize))
                    {
                        byte[] inBuf = new byte[IoBufSize];
                        byte[] outBuf = new byte[IoBufSize];
                        byte[] zeroBuf = new byte[IoBufSize];
                        GCHandle hIn = GCHandle.Alloc(inBuf, GCHandleType.Pinned);
                        GCHandle hOut = GCHandle.Alloc(outBuf, GCHandleType.Pinned);
                        try
                        {
                            long carrierRead = 0;
                            bool streamEnded = false;
                            int outIdx = 0;
                            foreach (string rawRel in order)
                            {
                                token.ThrowIfCancellationRequested();
                                string rel = Feed.SafeRelative(rawRel);
                                ValidateTargetPath(rel);
                                var fobj = filesMap[rawRel] as IDictionary<string, object>;
                                if (fobj == null) throw new InvalidDataException("索引缺少文件项：" + rel);
                                long fBytes = ToInt64(fobj["bytes"]);
                                string fSha = ((string)fobj["sha256"]).ToLowerInvariant();
                                var exts = fobj["extents"] as object[];
                                if (exts == null) throw new InvalidDataException("索引缺少 extents：" + rel);

                                string dstPath = Path.Combine(stage, "out_" + outIdx.ToString("D3", CultureInfo.InvariantCulture) + ".bin");
                                outIdx++;
                                using (var outStream = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, IoBufSize))
                                using (var sha = SHA256.Create())
                                {
                                    TrySetSparse(outStream.SafeFileHandle);
                                    long pos = 0;
                                    foreach (object exObj in exts)
                                    {
                                        token.ThrowIfCancellationRequested();
                                        var pair = exObj as object[];
                                        if (pair == null || pair.Length != 2) throw new InvalidDataException("无效的 sparse extent。");
                                        long len = ToInt64(pair[0]);
                                        bool isZero = ToInt64(pair[1]) != 0;
                                        if (isZero)
                                        {
                                            long left = len;
                                            while (left > 0)
                                            {
                                                int take = (int)Math.Min(left, zeroBuf.Length);
                                                sha.TransformBlock(zeroBuf, 0, take, null, 0);
                                                left -= take;
                                            }
                                            pos += len;
                                            outStream.Seek(pos, SeekOrigin.Begin);
                                        }
                                        else
                                        {
                                            long left = len;
                                            while (left > 0)
                                            {
                                                token.ThrowIfCancellationRequested();
                                                int take = (int)Math.Min(left, outBuf.Length);
                                                ReadXzExact(carrierStream, carrierBytes, ref carrierRead, ref streamEnded,
                                                    ref strm, codeFn, inBuf, hIn.AddrOfPinnedObject(),
                                                    hOut.AddrOfPinnedObject(), take);
                                                outStream.Write(outBuf, 0, take);
                                                sha.TransformBlock(outBuf, 0, take, null, 0);
                                                pos += take;
                                                left -= take;
                                            }
                                        }
                                    }
                                    if (pos != fBytes) throw new InvalidDataException("解压后文件长度不匹配：" + rel);
                                    outStream.SetLength(fBytes);
                                    outStream.Flush(true);
                                    sha.TransformFinalBlock(zeroBuf, 0, 0);
                                    string actualSha = Hex(sha.Hash);
                                    if (!String.Equals(actualSha, fSha, StringComparison.OrdinalIgnoreCase))
                                        throw new InvalidDataException("解压后文件 SHA-256 不匹配：" + rel);
                                }
                                outputs.Add(Tuple.Create(rel, dstPath, fBytes, fSha));
                                if (progress != null) progress("已解压校验 " + rel, carrierRead, carrierBytes);
                            }

                            // Drain stream trailer and verify clean end
                            byte[] extra = new byte[64];
                            GCHandle hExtra = GCHandle.Alloc(extra, GCHandleType.Pinned);
                            try
                            {
                                while (!streamEnded)
                                {
                                    if (strm.avail_in == UIntPtr.Zero && carrierRead < carrierBytes)
                                    {
                                        int got = carrierStream.Read(inBuf, 0, (int)Math.Min(inBuf.Length, carrierBytes - carrierRead));
                                        if (got <= 0) throw new EndOfStreamException("XZ 载体意外结束。");
                                        carrierRead += got;
                                        strm.next_in = hIn.AddrOfPinnedObject();
                                        strm.avail_in = (UIntPtr)(ulong)got;
                                    }
                                    strm.next_out = hExtra.AddrOfPinnedObject();
                                    strm.avail_out = (UIntPtr)(ulong)extra.Length;
                                    uint action = (carrierRead == carrierBytes && strm.avail_in == UIntPtr.Zero) ? LzmaFinish : LzmaRun;
                                    uint ret = codeFn(ref strm, action);
                                    if ((ulong)strm.avail_out != (ulong)extra.Length)
                                        throw new InvalidDataException("XZ 载体末尾存在多余字节。");
                                    if (ret == LzmaStreamEnd) streamEnded = true;
                                    else if (ret != LzmaOk) throw new InvalidDataException("XZ 载体尾校验失败（code " + ret + "）。");
                                }
                            }
                            finally { hExtra.Free(); }
                        }
                        finally
                        {
                            hIn.Free();
                            hOut.Free();
                        }
                    }
                }
                finally
                {
                    endFn(ref strm);
                }
            }
            finally
            {
                FreeLibrary(hMod);
            }
        }

        private static void ReadXzExact(FileStream input, long totalBytes, ref long bytesRead, ref bool streamEnded,
            ref LzmaStream strm, LzmaCodeFn codeFn, byte[] inBuf, IntPtr inPtr, IntPtr outPtr, int count)
        {
            int filled = 0;
            while (filled < count)
            {
                if (streamEnded) throw new EndOfStreamException("XZ 流在预期字节前结束。");
                if (strm.avail_in == UIntPtr.Zero && bytesRead < totalBytes)
                {
                    int got = input.Read(inBuf, 0, (int)Math.Min(inBuf.Length, totalBytes - bytesRead));
                    if (got <= 0) throw new EndOfStreamException("XZ 载体读取不完整。");
                    bytesRead += got;
                    strm.next_in = inPtr;
                    strm.avail_in = (UIntPtr)(ulong)got;
                }
                strm.next_out = new IntPtr(outPtr.ToInt64() + filled);
                strm.avail_out = (UIntPtr)(ulong)(count - filled);
                uint action = (bytesRead == totalBytes && strm.avail_in == UIntPtr.Zero) ? LzmaFinish : LzmaRun;
                uint ret = codeFn(ref strm, action);
                int produced = (count - filled) - (int)(ulong)strm.avail_out;
                filled += produced;
                if (ret == LzmaStreamEnd)
                {
                    streamEnded = true;
                    if (filled < count) throw new EndOfStreamException("XZ 流提前结束。");
                }
                else if (ret != LzmaOk)
                {
                    throw new InvalidDataException("XZ 解压失败（code " + ret + "）。");
                }
                else if (produced == 0 && strm.avail_in != UIntPtr.Zero && bytesRead == totalBytes)
                {
                    throw new InvalidDataException("XZ 解码器无进展。");
                }
            }
        }

        private static string ResolveVerifiedLzmaDll(string gameRoot, Dictionary<string, string> stagedByRel, CancellationToken token)
        {
            var candidates = new List<string>();
            string stagedDll;
            if (stagedByRel.TryGetValue(LzmaDllName, out stagedDll))
                candidates.Add(stagedDll);
            candidates.Add(Path.Combine(gameRoot, LzmaDllName));
            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, LzmaDllName));
            candidates.Add(@"C:\Program Files\Git\mingw64\bin\liblzma-5.dll");
            foreach (string path in candidates)
            {
                if (String.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                long len;
                if (String.Equals(HashFile(path, token, out len), LzmaDllSha, StringComparison.OrdinalIgnoreCase))
                    return path;
            }
            throw new InvalidDataException("找不到已校验的 liblzma-5.dll（无法解压 xz-sparse 扩展包）。");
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

        private static string NormalizeVerifiedRoot(string gameRoot)
        {
            LocalGame.Inspect(gameRoot);
            return Path.GetFullPath(gameRoot).TrimEnd('\\', '/');
        }

        private static void ValidateAddonId(string addonId)
        {
            if (String.IsNullOrEmpty(addonId) || !AddonIdRx.IsMatch(addonId))
                throw new ArgumentException("无效的扩展包标识：" + addonId);
        }

        private static void ValidateTargetPath(string rel)
        {
            string normalized = Feed.SafeRelative(rel).ToLowerInvariant();
            bool allowed =
                (normalized.StartsWith("paks/win64/localization_", StringComparison.Ordinal) && normalized.EndsWith(".rpak", StringComparison.Ordinal)) ||
                (normalized.StartsWith("paks/win64/subtitles_", StringComparison.Ordinal) && normalized.EndsWith(".rpak", StringComparison.Ordinal)) ||
                (normalized.StartsWith("platform/localization/localization_", StringComparison.Ordinal) && normalized.EndsWith(".txt", StringComparison.Ordinal)) ||
                (normalized.StartsWith("audio/ship/general", StringComparison.Ordinal) && (normalized.EndsWith(".mstr", StringComparison.Ordinal) || normalized.EndsWith(".mbnk", StringComparison.Ordinal)));
            if (!allowed)
                throw new InvalidDataException("扩展包目标路径超出允许的本地化/语音目录范围：" + rel);
        }

        private static string ReceiptPath(string root, string addonId)
        {
            return Path.Combine(Path.Combine(Path.Combine(root, StateDirName), InstalledDirName), addonId + ".json");
        }

        private static InstalledAddonReceipt ReadReceiptFile(string path)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            var rec = serializer.Deserialize<InstalledAddonReceipt>(File.ReadAllText(path, StrictUtf8));
            if (rec == null || String.IsNullOrEmpty(rec.id) || !AddonIdRx.IsMatch(rec.id) || rec.files == null)
                return null;
            foreach (InstalledAddonFile f in rec.files)
            {
                if (f == null || String.IsNullOrEmpty(f.path) || f.sha256 == null || !DigestRx.IsMatch(f.sha256.ToLowerInvariant()))
                    return null;
            }
            return rec;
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

        private static long ToInt64(object v)
        {
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            throw new InvalidDataException("扩展包索引包含非整数数值。");
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static bool TrySetSparse(SafeFileHandle handle)
        {
            uint returned;
            return DeviceIoControl(handle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
        }

        private static T GetDelegate<T>(IntPtr module, string name) where T : class
        {
            IntPtr addr = GetProcAddress(module, name);
            if (addr == IntPtr.Zero) throw new InvalidDataException("liblzma-5.dll 缺少导出：" + name);
            return Marshal.GetDelegateForFunctionPointer(addr, typeof(T)) as T;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LzmaStream
        {
            public IntPtr next_in;
            public UIntPtr avail_in;
            public ulong total_in;
            public IntPtr next_out;
            public UIntPtr avail_out;
            public ulong total_out;
            public IntPtr allocator;
            public IntPtr internal_ptr;
            public IntPtr reserved_ptr1;
            public IntPtr reserved_ptr2;
            public IntPtr reserved_ptr3;
            public IntPtr reserved_ptr4;
            public ulong seek_pos;
            public ulong reserved_int2;
            public UIntPtr reserved_int3;
            public UIntPtr reserved_int4;
            public uint reserved_enum1;
            public uint reserved_enum2;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint LzmaStreamDecoderFn(ref LzmaStream strm, ulong memlimit, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint LzmaCodeFn(ref LzmaStream strm, uint action);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void LzmaEndFn(ref LzmaStream strm);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr inBuf, uint inSize,
            IntPtr outBuf, uint outSize, out uint bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
