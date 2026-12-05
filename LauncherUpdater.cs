using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace R5M
{
    internal sealed class LauncherUpdateSpec
    {
        public string Version;
        public long Size;
        public string Sha256;
        public string Url;
        public string Notes;
        public bool IsNewer;
        public string RunningSha256;
    }

    internal static class LauncherUpdater
    {
        internal static readonly string CurrentVersion = ResolveCurrentVersion();
        private const long MinLauncherBytes = 64 * 1024;
        private const long MaxLauncherBytes = 64L * 1024 * 1024;
        private static readonly Regex HashRx = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex SemVerRx = new Regex(
            @"\A([0-9]+)\.([0-9]+)\.([0-9]+)(?:-([A-Za-z0-9.-]+))?(?:\+[A-Za-z0-9.-]+)?\z",
            RegexOptions.CultureInvariant);
        private static string cachedRunningSha;

        private static string ResolveCurrentVersion()
        {
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            if (v == null) return "0.0.0";
            return String.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}",
                v.Major, v.Minor, Math.Max(0, v.Build));
        }

        internal static string RunningExePath()
        {
            string loc = Assembly.GetExecutingAssembly().Location;
            if (String.IsNullOrWhiteSpace(loc))
            {
                using (Process p = Process.GetCurrentProcess())
                    loc = p.MainModule != null ? p.MainModule.FileName : null;
            }
            if (String.IsNullOrWhiteSpace(loc))
                throw new InvalidOperationException("无法定位当前启动器可执行文件路径。");
            return Path.GetFullPath(loc);
        }

        internal static string RunningExeSha256()
        {
            if (!String.IsNullOrEmpty(cachedRunningSha)) return cachedRunningSha;
            string exe = RunningExePath();
            using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sha = SHA256.Create())
            {
                cachedRunningSha = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
            return cachedRunningSha;
        }

        internal static LauncherUpdateSpec Check(string source, string publicKeyXml, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] rawManifest, rawSig;
            IDictionary<string, object> parsed;
            if (!Feed.TryReadSignedSidecar(source, "launcher.json", publicKeyXml, token, out rawManifest, out rawSig, out parsed))
                return null;

            long schema = ReadLong(parsed, "schema");
            if (schema != 1)
                throw new InvalidDataException("不支持的启动器更新清单 schema。");

            string version = ReadStr(parsed, "version").Trim();
            if (!SemVerRx.IsMatch(version))
                throw new InvalidDataException("启动器更新清单版本号无效：" + version);

            long size = ReadLong(parsed, "size");
            if (size < MinLauncherBytes || size > MaxLauncherBytes)
                throw new InvalidDataException("启动器更新包体积超出安全范围。");

            string sha256 = ReadStr(parsed, "sha256").Trim().ToLowerInvariant();
            if (!HashRx.IsMatch(sha256))
                throw new InvalidDataException("启动器更新清单 SHA-256 格式无效。");

            string url = ReadStr(parsed, "url").Trim();
            if (String.IsNullOrWhiteSpace(url) || url.Length > 512)
                throw new InvalidDataException("启动器更新清单下载地址无效。");

            string notes = parsed.ContainsKey("notes") && parsed["notes"] is string
                ? ((string)parsed["notes"]).Trim()
                : String.Empty;
            if (notes.Length > 512) notes = notes.Substring(0, 512);

            string runningSha = RunningExeSha256();
            bool sameBinary = String.Equals(runningSha, sha256, StringComparison.OrdinalIgnoreCase);
            int cmp = CompareSemVer(version, CurrentVersion);
            bool newer = !sameBinary && cmp >= 0;

            return new LauncherUpdateSpec
            {
                Version = version,
                Size = size,
                Sha256 = sha256,
                Url = url,
                Notes = notes,
                IsNewer = newer,
                RunningSha256 = runningSha
            };
        }

        internal static void DownloadAndRestart(string source, LauncherUpdateSpec spec, CancellationToken token,
            Action<string, long, long> progress)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            string currentExe = RunningExePath();
            string dir = Path.GetDirectoryName(currentExe);
            if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new DirectoryNotFoundException("当前启动器目录不可用。");

            string tmpPath = Path.Combine(dir, Path.GetFileName(currentExe) + ".update." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                try
                {
                    using (var probe = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        probe.Flush();
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new UnauthorizedAccessException(
                        "当前启动器目录无写入权限，无法原地热更新。请将启动器移至桌面或普通用户目录后重试。", ex);
                }

                if (progress != null)
                    progress("正在下载启动器热更新 v" + spec.Version, 0, spec.Size);

                Feed.DownloadVerifiedUrlDirectFirst(source, spec.Url, spec.Size, spec.Sha256, tmpPath,
                    150L * 1024, 12000, token,
                    bytes => { if (progress != null) progress("正在下载启动器热更新 v" + spec.Version, bytes, spec.Size); });

                token.ThrowIfCancellationRequested();
                VerifyPeAndHash(tmpPath, spec.Size, spec.Sha256);

                if (progress != null)
                    progress("校验通过，正在原子替换并重启启动器…", spec.Size, spec.Size);

                P2pEngine.StopBackgroundSeeding();
                LocalGame.StopLocalSpireShim();

                string backupPath = currentExe + ".old";
                TryDeleteFile(backupPath);
                if (File.Exists(backupPath))
                    backupPath = currentExe + ".old." + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);

                bool movedOriginal = false;
                try
                {
                    MoveWithRetry(currentExe, backupPath);
                    movedOriginal = true;
                    MoveWithRetry(tmpPath, currentExe);
                }
                catch
                {
                    if (movedOriginal && !File.Exists(currentExe) && File.Exists(backupPath))
                    {
                        try { MoveWithRetry(backupPath, currentExe); }
                        catch (Exception) { }
                    }
                    throw;
                }

                int myPid = Process.GetCurrentProcess().Id;
                var psi = new ProcessStartInfo
                {
                    FileName = currentExe,
                    Arguments = "--post-update " + myPid.ToString(CultureInfo.InvariantCulture) + " \"" + backupPath + "\" \"" + spec.Version + "\"",
                    WorkingDirectory = dir,
                    UseShellExecute = false
                };
                if (Process.Start(psi) == null)
                    throw new InvalidOperationException("已替换启动器文件，但未能拉起新进程，请手动重新打开。");
            }
            catch
            {
                TryDeleteFile(tmpPath);
                throw;
            }
        }

        internal static void CleanupAfterUpdate(int oldPid, string backupPath)
        {
            if (oldPid > 0)
            {
                try
                {
                    using (Process p = Process.GetProcessById(oldPid))
                        p.WaitForExit(8000);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            if (!String.IsNullOrWhiteSpace(backupPath))
                DeleteWithRetry(backupPath);
            TryCleanupStaleBackups();
        }

        internal static void TryCleanupStaleBackups()
        {
            try
            {
                string exe = RunningExePath();
                string dir = Path.GetDirectoryName(exe);
                string name = Path.GetFileName(exe);
                if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (string file in Directory.EnumerateFiles(dir, name + ".old*"))
                    TryDeleteFile(file);
                foreach (string file in Directory.EnumerateFiles(dir, name + ".update.*.tmp"))
                    TryDeleteFile(file);
            }
            catch (Exception) { }
        }

        internal static int CompareSemVer(string left, string right)
        {
            Match ml = SemVerRx.Match(left ?? String.Empty);
            Match mr = SemVerRx.Match(right ?? String.Empty);
            if (!ml.Success || !mr.Success)
                return StringComparer.Ordinal.Compare(left ?? String.Empty, right ?? String.Empty);
            for (int i = 1; i <= 3; i++)
            {
                int a = Int32.Parse(ml.Groups[i].Value, CultureInfo.InvariantCulture);
                int b = Int32.Parse(mr.Groups[i].Value, CultureInfo.InvariantCulture);
                if (a != b) return a < b ? -1 : 1;
            }
            bool preL = ml.Groups[4].Success && ml.Groups[4].Length > 0;
            bool preR = mr.Groups[4].Success && mr.Groups[4].Length > 0;
            if (!preL && preR) return 1;
            if (preL && !preR) return -1;
            if (preL && preR) return StringComparer.Ordinal.Compare(ml.Groups[4].Value, mr.Groups[4].Value);
            return 0;
        }

        private static void VerifyPeAndHash(string path, long expectedSize, string expectedSha256)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Length != expectedSize)
                    throw new InvalidDataException("下载的启动器文件大小不匹配。");
                byte[] header = new byte[2];
                if (fs.Read(header, 0, 2) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    throw new InvalidDataException("下载的启动器不是有效的 Windows 可执行文件。");
                fs.Position = 0;
                using (var sha = SHA256.Create())
                {
                    string actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (!String.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("下载的启动器 SHA-256 校验失败。");
                }
            }
        }

        private static void DeleteWithRetry(string path)
        {
            for (int i = 0; i < 12; i++)
            {
                if (!File.Exists(path)) return;
                TryDeleteFile(path);
                if (!File.Exists(path)) return;
                Thread.Sleep(250);
            }
        }

        private static void MoveWithRetry(string src, string dst)
        {
            ClearReadOnly(src);
            ClearReadOnly(dst);
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    File.Move(src, dst);
                    return;
                }
                catch (IOException)
                {
                    if (i == 9) throw;
                    Thread.Sleep(150);
                }
                catch (UnauthorizedAccessException)
                {
                    if (i == 9) throw;
                    ClearReadOnly(src);
                    ClearReadOnly(dst);
                    Thread.Sleep(150);
                }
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
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                ClearReadOnly(path);
                File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string ReadStr(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v) || !(v is string))
                throw new InvalidDataException("启动器更新清单缺少字符串字段：" + key);
            return (string)v;
        }

        private static long ReadLong(IDictionary<string, object> map, string key)
        {
            object v;
            if (!map.TryGetValue(key, out v))
                throw new InvalidDataException("启动器更新清单缺少整数字段：" + key);
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            throw new InvalidDataException("启动器更新清单字段类型错误：" + key);
        }
    }
}
