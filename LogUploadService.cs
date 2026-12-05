using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace R5M
{
    internal sealed class LogUploadResult
    {
        public string ReportId;
        public string RouteLabel;
        public string EndpointUrl;
        public long ZipBytes;
        public int FileCount;
        public string Sha256;
        public string CreatedAt;
        public string LocalArchivePath;
    }

    internal static class LogUploadService
    {
        internal const string DirectUploadUrl = "http://106.52.123.29/api/v1/logs/upload";
        internal const string PrimaryUploadUrl = "https://r5mrvn.com/api/v1/logs/upload";
        private const string DirectHealthUrl = "http://106.52.123.29/healthz";
        private const string PrimaryHealthUrl = "https://r5mrvn.com/api/health";
        private const string OfficialGameServerHost = "101.42.252.148";

        private const long MaxZipBytes = 15L * 1024L * 1024L;          // 15 MiB strict cap
        private const long TargetSoftBudgetBytes = 14L * 1024L * 1024L; // Stop adding extra logs past 14 MiB compressed
        private const int MaxSingleLogRawBytes = 4 * 1024 * 1024;       // 4 MiB tail-cap per huge text log
        private const int HeadPreserveBytes = 64 * 1024;                // Keep first 64 KiB header on truncated logs
        private const int MaxClientLogs = 8;
        private const int MaxLauncherNativeLogs = 10;
        private const int MaxServerSessions = 3;
        private const int UploadTimeoutMs = 60000;

        private static readonly object LauncherLogLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // Privacy sanitization regexes (C# 5 compatible, compiled once)
        private static readonly Regex UrlCredsRx = new Regex(
            @"(https?://)([^/\s@:]+:[^/\s@]+@)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex HeaderSecretRx = new Regex(
            @"(?im)^([ \t]*(?:Authorization|Proxy-Authorization|Cookie|Set-Cookie|X-R5M-Admin-Key|X-Auth-Token|X-Api-Key|X-Session-Token)\s*:\s*)(.+)$",
            RegexOptions.CultureInvariant);

        private static readonly Regex KvSecretRx = new Regex(
            @"(?i)(\b(?:access_token|refresh_token|nucleus_token|session_token|auth_token|ea_token|steam_ticket|session_ticket|api_key|apikey|token|password|passwd|secret|cookie|rcon_password|sv_password)\s*[=:]\s*)(?:""([^""\r\n]*)""|'([^'\r\n]*)'|([^\s&;,\]\}""']+))",
            RegexOptions.CultureInvariant);

        private static readonly Regex JsonSecretRx = new Regex(
            @"(?i)(""(?:token|access_token|accessToken|refresh_token|refreshToken|nucleus_token|nucleusToken|auth_token|authToken|ea_token|eaToken|steam_ticket|steamTicket|session_ticket|sessionTicket|cookie|password|passwd|secret|api_key|apiKey)""\s*:\s*"")([^""\r\n]*)("")",
            RegexOptions.CultureInvariant);

        private static readonly Regex CliSecretRx = new Regex(
            @"(?i)((?:^|\s)[+\-](?:nucleus_token|auth_token|ea_token|steam_ticket|token|password|sv_password|rcon_password)\s+)(?:""[^""\r\n]*""|[^\s]+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex BearerInlineRx = new Regex(
            @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*",
            RegexOptions.CultureInvariant);

        private static readonly Regex LongTicketHexRx = new Regex(
            @"(?i)(\b(?:ticket|nucleus|steamauth|steam_auth|session_id|sessionid)\b[^\r\n]{0,24})([0-9a-f]{48,})",
            RegexOptions.CultureInvariant);

        private static readonly Regex WinUserPathRx = new Regex(
            @"(?i)([A-Z]:(?:\\\\|\\|/)Users(?:\\\\|\\|/))([^\\/\r\n""]+)(?=\\\\|\\|/|$|""|\s)",
            RegexOptions.CultureInvariant);

        internal static void AppendLauncherLog(string category, string message)
        {
            if (String.IsNullOrWhiteSpace(message)) return;
            try
            {
                string dir = LauncherSettings.DataDirectory();
                if (String.IsNullOrWhiteSpace(dir)) return;
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "launcher.log");
                lock (LauncherLogLock)
                {
                    try
                    {
                        if (File.Exists(logPath) && new FileInfo(logPath).Length > 1024 * 1024)
                        {
                            string oldPath = Path.Combine(dir, "launcher.prev.log");
                            if (File.Exists(oldPath)) File.Delete(oldPath);
                            File.Move(logPath, oldPath);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }

                    string line = String.Format(CultureInfo.InvariantCulture,
                        "[{0}] [{1}] {2}{3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                        String.IsNullOrEmpty(category) ? "INFO" : category,
                        SanitizeText(message.Replace("\r", " ").Replace("\n", " ")),
                        Environment.NewLine);
                    File.AppendAllText(logPath, line, Utf8NoBom);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static string SanitizeText(string text)
        {
            if (String.IsNullOrEmpty(text)) return String.Empty;
            string s = text;
            s = UrlCredsRx.Replace(s, "$1[REDACTED]@");
            s = HeaderSecretRx.Replace(s, "$1[REDACTED]");
            s = JsonSecretRx.Replace(s, "$1[REDACTED]$3");
            s = KvSecretRx.Replace(s, "$1[REDACTED]");
            s = CliSecretRx.Replace(s, "$1[REDACTED]");
            s = BearerInlineRx.Replace(s, "$1 [REDACTED]");
            s = LongTicketHexRx.Replace(s, "$1[REDACTED_HEX]");
            s = WinUserPathRx.Replace(s, "$1[USER]");
            return s;
        }

        internal static string ResolveLogsFolderToOpen(LauncherSettings settings, string explicitGameRoot)
        {
            string gameRoot = ResolveEffectiveGameRoot(settings, explicitGameRoot);
            if (!String.IsNullOrWhiteSpace(gameRoot))
            {
                string gameLogs = Path.Combine(gameRoot, "platform", "logs");
                if (Directory.Exists(gameLogs)) return gameLogs;
                if (Directory.Exists(gameRoot)) return gameRoot;
            }
            string dataDir = LauncherSettings.DataDirectory();
            if (!String.IsNullOrWhiteSpace(dataDir))
            {
                try { Directory.CreateDirectory(dataDir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return dataDir;
            }
            return String.Empty;
        }

        internal static string ResolveEffectiveGameRoot(LauncherSettings settings, string explicitGameRoot)
        {
            if (!String.IsNullOrWhiteSpace(explicitGameRoot) && Directory.Exists(explicitGameRoot))
                return Path.GetFullPath(explicitGameRoot);

            if (settings != null)
            {
                try
                {
                    string playable = LauncherService.Playable(settings.Root, settings.Game);
                    if (!String.IsNullOrWhiteSpace(playable) && Directory.Exists(playable))
                        return Path.GetFullPath(playable);
                }
                catch (Exception) { }

                if (!String.IsNullOrWhiteSpace(settings.Game) && Directory.Exists(settings.Game))
                    return Path.GetFullPath(settings.Game);

                if (!String.IsNullOrWhiteSpace(settings.Root))
                {
                    string installsDir = Path.Combine(settings.Root, ".r5m-managed", "native", "installs");
                    if (Directory.Exists(installsDir))
                    {
                        try
                        {
                            string bestDir = null;
                            DateTime bestTime = DateTime.MinValue;
                            foreach (string sub in Directory.GetDirectories(installsDir))
                            {
                                DateTime t = Directory.GetLastWriteTimeUtc(sub);
                                if (t > bestTime) { bestTime = t; bestDir = sub; }
                            }
                            if (bestDir != null) return bestDir;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    if (Directory.Exists(settings.Root))
                        return Path.GetFullPath(settings.Root);
                }
            }
            return String.Empty;
        }

        internal static LogUploadResult CollectAndUpload(
            LauncherSettings settings,
            string explicitGameRoot,
            CancellationToken token,
            Action<string> onStatus,
            string customEndpointOverride,
            string dryRunSaveZipPath)
        {
            Feed.EnsureTls12Enabled();
            Action<string> report = delegate(string msg)
            {
                if (onStatus != null) onStatus(msg);
            };

            string gameRoot = ResolveEffectiveGameRoot(settings, explicitGameRoot);
            report("正在探测环境与网络连通性…");
            token.ThrowIfCancellationRequested();

            var netProbes = RunQuickNetworkProbes(token);

            report("正在收集并脱敏启动器与游戏日志…");
            token.ThrowIfCancellationRequested();

            string tempZipPath = !String.IsNullOrWhiteSpace(dryRunSaveZipPath)
                ? Path.GetFullPath(dryRunSaveZipPath)
                : Path.Combine(Path.GetTempPath(), "r5m_logs_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");

            string tempDir = Path.GetDirectoryName(tempZipPath);
            if (!String.IsNullOrWhiteSpace(tempDir))
                Directory.CreateDirectory(tempDir);

            int entryCount = 0;
            long zipBytes = 0;
            string sha256Hex = String.Empty;

            try
            {
                entryCount = BuildSanitizedZipArchive(tempZipPath, settings, gameRoot, netProbes, token);
                zipBytes = new FileInfo(tempZipPath).Length;
                if (zipBytes <= 0)
                    throw new InvalidDataException("生成的日志压缩包为空。");
                if (zipBytes > MaxZipBytes)
                    throw new InvalidDataException("日志压缩包体积超过 15 MB 上限，无法上传。");

                using (var fs = File.OpenRead(tempZipPath))
                using (var sha = SHA256.Create())
                {
                    sha256Hex = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                }

                if (!String.IsNullOrWhiteSpace(dryRunSaveZipPath))
                {
                    return new LogUploadResult
                    {
                        ReportId = "DRY-RUN",
                        RouteLabel = "本地打包演练",
                        EndpointUrl = String.Empty,
                        ZipBytes = zipBytes,
                        FileCount = entryCount,
                        Sha256 = sha256Hex,
                        CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        LocalArchivePath = tempZipPath
                    };
                }

                report(String.Format(CultureInfo.InvariantCulture,
                    "正在上传脱敏日志包（{0}，{1} 个文件）…",
                    FormatBytes(zipBytes), entryCount));
                token.ThrowIfCancellationRequested();

                LogUploadResult uploaded = UploadZipResilient(tempZipPath, zipBytes, customEndpointOverride, token, report);
                if (String.IsNullOrEmpty(uploaded.Sha256)) uploaded.Sha256 = sha256Hex;
                if (uploaded.FileCount <= 0) uploaded.FileCount = entryCount;
                if (uploaded.ZipBytes <= 0) uploaded.ZipBytes = zipBytes;

                AppendLauncherLog("LOG_UPLOAD", "Uploaded bundle report_id=" + uploaded.ReportId +
                    " route=" + uploaded.RouteLabel + " bytes=" + uploaded.ZipBytes + " files=" + uploaded.FileCount);
                return uploaded;
            }
            finally
            {
                if (String.IsNullOrWhiteSpace(dryRunSaveZipPath))
                {
                    try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private sealed class CandidateFile
        {
            public string SourcePath;
            public string ArchivePath;
            public DateTime LastWriteUtc;
            public int Priority;
        }

        private static int BuildSanitizedZipArchive(
            string outputZipPath,
            LauncherSettings settings,
            string gameRoot,
            Dictionary<string, object> netProbes,
            CancellationToken token)
        {
            var candidates = new List<CandidateFile>();
            var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedArchivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, string, int> addFile = delegate(string srcPath, string arcPath, int priority)
            {
                if (String.IsNullOrWhiteSpace(srcPath) || String.IsNullOrWhiteSpace(arcPath)) return;
                try
                {
                    string full = Path.GetFullPath(srcPath);
                    if (!File.Exists(full) || !seenSources.Add(full)) return;
                    var fi = new FileInfo(full);
                    if (fi.Length == 0 && !arcPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return;
                    if (full.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)) return;
                    candidates.Add(new CandidateFile
                    {
                        SourcePath = full,
                        ArchivePath = arcPath.Replace('\\', '/').TrimStart('/'),
                        LastWriteUtc = fi.LastWriteTimeUtc,
                        Priority = priority
                    });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
            };

            // 1. Launcher data dir logs & settings
            string launcherDataDir = LauncherSettings.DataDirectory();
            if (!String.IsNullOrWhiteSpace(launcherDataDir) && Directory.Exists(launcherDataDir))
            {
                addFile(Path.Combine(launcherDataDir, "settings.json"), "launcher/settings.json", 10);
                AddNewestMatchingFiles(launcherDataDir, "*.log", 6, "launcher/", 15, addFile);
                AddNewestMatchingFiles(launcherDataDir, "*.txt", 4, "launcher/", 20, addFile);
            }

            // 2. Managed native install/update logs under settings.Root
            if (settings != null && !String.IsNullOrWhiteSpace(settings.Root))
            {
                string nativeLogs = Path.Combine(settings.Root, ".r5m-managed", "native", "logs");
                if (Directory.Exists(nativeLogs))
                    AddNewestMatchingFiles(nativeLogs, "*.log", MaxLauncherNativeLogs, "launcher/native_logs/", 25, addFile);
            }

            // 3. Game root diagnostic reports, client_s30 logs, crash logs, server logs
            if (!String.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
            {
                string platDir = Path.Combine(gameRoot, "platform");
                string logsDir = Path.Combine(platDir, "logs");

                // Highest priority: crash/disconnect diagnostics & crash text
                addFile(Path.Combine(logsDir, "r5m_last_diag_report.txt"), "game/r5m_last_diag_report.txt", 5);
                addFile(Path.Combine(gameRoot, "r5m_last_diag_report.txt"), "game/root_r5m_last_diag_report.txt", 5);
                addFile(Path.Combine(logsDir, "r5m_diag_state.json"), "game/r5m_diag_state.json", 6);
                addFile(Path.Combine(logsDir, "loader_trace.txt"), "game/loader_trace.txt", 7);
                addFile(Path.Combine(gameRoot, "apex_crash.txt"), "game/apex_crash.txt", 5);
                addFile(Path.Combine(gameRoot, "error.log"), "game/root_error.log", 8);
                addFile(Path.Combine(gameRoot, "console.log"), "game/root_console.log", 9);
                addFile(Path.Combine(platDir, "error.log"), "game/platform_error.log", 8);
                addFile(Path.Combine(platDir, "console.log"), "game/platform_console.log", 9);
                addFile(Path.Combine(logsDir, "error.log"), "game/logs_error.log", 8);
                addFile(Path.Combine(logsDir, "console.log"), "game/logs_console.log", 9);

                AddNewestMatchingFiles(logsDir, "r5m_diag_*.txt", 6, "game/diag/", 6, addFile);
                AddNewestMatchingFiles(gameRoot, "r5m_diag_*.txt", 6, "game/root_diag/", 6, addFile);

                // Hotfix / map materialization markers
                addFile(Path.Combine(gameRoot, ".mrvn-maps-materialized"), "game/state/mrvn-maps-materialized.txt", 12);
                addFile(Path.Combine(gameRoot, ".mrvn-map-host"), "game/state/mrvn-map-host.txt", 12);
                addFile(Path.Combine(gameRoot, ".mrvn-disk-opt-v1"), "game/state/mrvn-disk-opt-v1.txt", 12);
                string hotfixDir = Path.Combine(gameRoot, ".r5m-hotfix");
                if (Directory.Exists(hotfixDir))
                    AddNewestMatchingFiles(hotfixDir, "*.json", 4, "game/state/hotfix/", 12, addFile);

                // Client S30 logs (newest 8, newest gets highest priority!)
                string clientLogsDir = Path.Combine(logsDir, "client_s30");
                if (Directory.Exists(clientLogsDir))
                    AddNewestMatchingFiles(clientLogsDir, "*.log", MaxClientLogs, "game/client_s30/", 30, addFile);

                // Local listen/dedi server logs (newest 3 sessions)
                string serverLogsDir = Path.Combine(logsDir, "server");
                if (Directory.Exists(serverLogsDir))
                {
                    addFile(Path.Combine(serverLogsDir, "latest.txt"), "game/server/latest.txt", 35);
                    try
                    {
                        var sessDirs = new List<DirectoryInfo>();
                        foreach (string sub in Directory.GetDirectories(serverLogsDir))
                            sessDirs.Add(new DirectoryInfo(sub));
                        sessDirs.Sort(delegate(DirectoryInfo a, DirectoryInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                        int taken = 0;
                        foreach (DirectoryInfo sdir in sessDirs)
                        {
                            if (taken >= MaxServerSessions) break;
                            taken++;
                            string prefix = "game/server/" + sdir.Name + "/";
                            addFile(Path.Combine(sdir.FullName, "apex_crash.txt"), prefix + "apex_crash.txt", 36);
                            addFile(Path.Combine(sdir.FullName, "error.log"), prefix + "error.log", 37);
                            addFile(Path.Combine(sdir.FullName, "script.log"), prefix + "script.log", 38);
                            addFile(Path.Combine(sdir.FullName, "warning.log"), prefix + "warning.log", 39);
                            addFile(Path.Combine(sdir.FullName, "script_warning.log"), prefix + "script_warning.log", 40);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            // Sort by priority ascending, then newest first
            candidates.Sort(delegate(CandidateFile a, CandidateFile b)
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                return cmp != 0 ? cmp : b.LastWriteUtc.CompareTo(a.LastWriteUtc);
            });

            // Collect .dmp inventory metadata ONLY (never pack raw .dmp binaries!)
            var dumpEntries = CollectDumpMetadata(gameRoot);
            var metaObj = BuildMetaObject(settings, gameRoot, netProbes, dumpEntries.Count);

            var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            string metaJson = SanitizeText(ser.Serialize(metaObj));
            string dumpsJson = SanitizeText(ser.Serialize(new Dictionary<string, object>
            {
                { "count", dumpEntries.Count },
                { "note", "仅收集 .dmp 元数据，不上传原始崩溃转储二进制文件" },
                { "dumps", dumpEntries }
            }));

            int writtenCount = 0;
            var skippedFiles = new List<string>();

            using (var fs = new FileStream(outputZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, true, Utf8NoBom))
            {
                WriteTextEntry(zip, "meta.json", metaJson, usedArchivePaths);
                writtenCount++;
                WriteTextEntry(zip, "dumps_inventory.json", dumpsJson, usedArchivePaths);
                writtenCount++;

                foreach (CandidateFile cand in candidates)
                {
                    token.ThrowIfCancellationRequested();

                    // Flush stream length check to enforce strict <= 15 MiB budget
                    if (fs.Length >= TargetSoftBudgetBytes)
                    {
                        skippedFiles.Add(cand.ArchivePath + " (budget_limit)");
                        continue;
                    }

                    string text = ReadAndTruncateLogText(cand.SourcePath);
                    if (text == null) continue;
                    string clean = SanitizeText(text);
                    if (WriteTextEntry(zip, cand.ArchivePath, clean, usedArchivePaths))
                        writtenCount++;
                }

                if (skippedFiles.Count > 0)
                {
                    WriteTextEntry(zip, "truncated_manifest.txt",
                        "以下较旧文件因 15 MB 压缩包体积上限被自动跳过：\n" + String.Join("\n", skippedFiles.ToArray()),
                        usedArchivePaths);
                    writtenCount++;
                }
            }

            return writtenCount;
        }

        private static bool WriteTextEntry(ZipArchive zip, string archivePath, string content, HashSet<string> usedPaths)
        {
            string norm = archivePath.Replace('\\', '/').TrimStart('/');
            if (String.IsNullOrEmpty(norm) || !usedPaths.Add(norm))
                return false;
            ZipArchiveEntry entry = zip.CreateEntry(norm, CompressionLevel.Optimal);
            byte[] bytes = Utf8NoBom.GetBytes(content ?? String.Empty);
            using (Stream es = entry.Open())
                es.Write(bytes, 0, bytes.Length);
            return true;
        }

        private static void AddNewestMatchingFiles(
            string dir,
            string pattern,
            int maxFiles,
            string archivePrefix,
            int basePriority,
            Action<string, string, int> addFile)
        {
            if (String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            try
            {
                var files = new List<FileInfo>();
                foreach (string p in Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                    files.Add(new FileInfo(p));
                files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                int count = Math.Min(maxFiles, files.Count);
                for (int i = 0; i < count; i++)
                {
                    addFile(files[i].FullName, archivePrefix + files[i].Name, basePriority + i);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string ReadAndTruncateLogText(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= MaxSingleLogRawBytes)
                    {
                        byte[] buf = ReadExactOrAvailable(fs, (int)len);
                        return DecodeCleanUtf8(buf);
                    }

                    byte[] headBuf = ReadExactOrAvailable(fs, HeadPreserveBytes);
                    int tailLen = MaxSingleLogRawBytes - HeadPreserveBytes;
                    fs.Seek(len - tailLen, SeekOrigin.Begin);
                    byte[] tailBuf = ReadExactOrAvailable(fs, tailLen);
                    return DecodeCleanUtf8(headBuf) +
                        String.Format(CultureInfo.InvariantCulture,
                            "\n\n--- [R5M LOG UPLOADER: TRUNCATED {0} BYTES FROM MIDDLE OF {1} BYTE LOG] ---\n\n",
                            len - MaxSingleLogRawBytes, len) +
                        DecodeCleanUtf8(tailBuf);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static byte[] ReadExactOrAvailable(Stream s, int count)
        {
            if (count <= 0) return new byte[0];
            byte[] buf = new byte[count];
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            if (total == count) return buf;
            byte[] trimmed = new byte[total];
            Buffer.BlockCopy(buf, 0, trimmed, 0, total);
            return trimmed;
        }

        private static string DecodeCleanUtf8(byte[] buf)
        {
            if (buf == null || buf.Length == 0) return String.Empty;
            string s = Encoding.UTF8.GetString(buf);
            if (s.IndexOf('\0') >= 0)
                s = s.Replace("\0", String.Empty);
            return s;
        }

        private static List<Dictionary<string, object>> CollectDumpMetadata(string gameRoot)
        {
            var results = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, string, string, SearchOption> scan = delegate(string dir, string pattern, string tag, SearchOption opt)
            {
                if (String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (string p in Directory.GetFiles(dir, pattern, opt))
                    {
                        if (!seen.Add(p)) continue;
                        var fi = new FileInfo(p);
                        results.Add(new Dictionary<string, object>
                        {
                            { "source", tag },
                            { "name", fi.Name },
                            { "size_bytes", fi.Length },
                            { "last_write_utc", fi.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) }
                        });
                        if (results.Count >= 64) return;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };

            if (!String.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
            {
                scan(gameRoot, "*.dmp", "game_root", SearchOption.TopDirectoryOnly);
                scan(Path.Combine(gameRoot, "platform", "logs"), "*.dmp", "game_logs", SearchOption.AllDirectories);
            }
            string crashDumps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
            scan(crashDumps, "r5apex*.dmp", "local_crashdumps", SearchOption.TopDirectoryOnly);
            scan(crashDumps, "R5M*.dmp", "local_crashdumps", SearchOption.TopDirectoryOnly);

            results.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return String.Compare(Convert.ToString(b["last_write_utc"], CultureInfo.InvariantCulture),
                    Convert.ToString(a["last_write_utc"], CultureInfo.InvariantCulture), StringComparison.Ordinal);
            });
            return results;
        }

        private static Dictionary<string, object> BuildMetaObject(
            LauncherSettings settings,
            string gameRoot,
            Dictionary<string, object> netProbes,
            int dumpCount)
        {
            var meta = new Dictionary<string, object>();
            meta["schema"] = "r5m-log-bundle/v1";
            meta["created_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            meta["created_local"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            meta["launcher_version"] = LauncherUpdater.CurrentVersion;
            meta["launcher_sha256"] = LauncherUpdater.RunningExeSha256();
            meta["os_version"] = DescribeOsVersion();
            meta["clr_version"] = Environment.Version.ToString();
            meta["ui_culture"] = CultureInfo.CurrentUICulture.Name;
            meta["processor_count"] = Environment.ProcessorCount;
            meta["system_proxy"] = Feed.DescribeConfiguredProxy();
            meta["dump_files_found"] = dumpCount;

            if (settings != null)
            {
                meta["settings"] = new Dictionary<string, object>
                {
                    { "source", SanitizeText(settings.Source ?? String.Empty) },
                    { "root", SanitizeText(settings.Root ?? String.Empty) },
                    { "game", SanitizeText(settings.Game ?? String.Empty) },
                    { "tier", settings.Tier ?? String.Empty },
                    { "port", settings.Port },
                    { "text_language", settings.TextLanguage ?? String.Empty },
                    { "voice_language", settings.VoiceLanguage ?? String.Empty },
                    { "custom_launch_args", SanitizeText(settings.CustomLaunchArgs ?? String.Empty) },
                    { "seed_after_download", settings.SeedAfterDownload },
                    { "download_mode", settings.DownloadMode ?? String.Empty }
                };
            }

            meta["resolved_game_root"] = SanitizeText(gameRoot ?? String.Empty);
            if (!String.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
            {
                try { meta["game_inspect"] = SanitizeText(LocalGame.Inspect(gameRoot)); }
                catch (Exception ex) { meta["game_inspect_error"] = SanitizeText(ex.Message); }

                meta["installed_mods"] = ListSubdirectoryNames(Path.Combine(gameRoot, "mods"));
                meta["reaper_mods"] = ListSubdirectoryNames(Path.Combine(gameRoot, "reaper", "mods"));

                var addons = new List<Dictionary<string, object>>();
                try
                {
                    foreach (InstalledAddonReceipt rec in AddonManager.ListInstalled(gameRoot))
                    {
                        addons.Add(new Dictionary<string, object>
                        {
                            { "id", rec.id ?? String.Empty },
                            { "kind", rec.kind ?? String.Empty },
                            { "language", rec.language ?? String.Empty },
                            { "version", rec.version ?? String.Empty }
                        });
                    }
                }
                catch (Exception) { }
                meta["installed_addons"] = addons;

                var voicePacks = new List<Dictionary<string, object>>();
                try
                {
                    foreach (InstalledVoicePackReceipt vp in VoicePackManager.ListInstalled(gameRoot))
                    {
                        voicePacks.Add(new Dictionary<string, object>
                        {
                            { "id", vp.id ?? String.Empty },
                            { "language", vp.language ?? String.Empty },
                            { "version", vp.version ?? String.Empty },
                            { "bank_patched", vp.bank_patch != null }
                        });
                    }
                }
                catch (Exception) { }
                meta["installed_voicepacks"] = voicePacks;
                try
                {
                    meta["has_english_voice"] = VoicePackManager.HasFullVoiceFiles(gameRoot, "english");
                    meta["has_mandarin_voice"] = VoicePackManager.HasFullVoiceFiles(gameRoot, "mandarin");
                }
                catch (Exception) { }

                string hotfixVer = ReadHotfixVersionSummary(gameRoot);
                if (!String.IsNullOrEmpty(hotfixVer))
                {
                    meta["hotfix_version"] = hotfixVer;
                    meta["game_version"] = hotfixVer;
                }
                else
                {
                    string resolvedVer, editionVer, detailVer;
                    try
                    {
                        if (LocalGame.TryResolveGameRoot(gameRoot, out resolvedVer, out editionVer, out detailVer) &&
                            !String.IsNullOrWhiteSpace(editionVer))
                        {
                            meta["game_version"] = SanitizeText(editionVer);
                        }
                    }
                    catch (Exception) { }
                }
            }

            meta["network_probes"] = netProbes;
            return meta;
        }

        private static string DescribeOsVersion()
        {
            string arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        string prod = Convert.ToString(key.GetValue("ProductName"), CultureInfo.InvariantCulture) ?? String.Empty;
                        string disp = Convert.ToString(key.GetValue("DisplayVersion"), CultureInfo.InvariantCulture) ?? String.Empty;
                        string build = Convert.ToString(key.GetValue("CurrentBuildNumber"), CultureInfo.InvariantCulture) ?? String.Empty;
                        int buildNum;
                        if (Int32.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out buildNum) && buildNum >= 22000 &&
                            prod.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            prod = prod.Replace("Windows 10", "Windows 11");
                        }
                        object ubr = key.GetValue("UBR");
                        string fullBuild = ubr != null ? (build + "." + Convert.ToString(ubr, CultureInfo.InvariantCulture)) : build;
                        string label = (prod + " " + disp).Trim();
                        if (!String.IsNullOrEmpty(label) && !String.IsNullOrEmpty(fullBuild))
                            return label + " (Build " + fullBuild + ", " + arch + ")";
                    }
                }
            }
            catch (Exception) { }
            return Environment.OSVersion.VersionString + " (" + arch + ")";
        }

        private static List<string> ListSubdirectoryNames(string dir)
        {
            var list = new List<string>();
            if (String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return list;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                    list.Add(Path.GetFileName(sub));
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        private static string ReadHotfixVersionSummary(string gameRoot)
        {
            try
            {
                string hfDir = Path.Combine(gameRoot, ".r5m-hotfix");
                if (!Directory.Exists(hfDir)) return String.Empty;
                string newest = null;
                DateTime newestTime = DateTime.MinValue;
                foreach (string p in Directory.GetFiles(hfDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    DateTime t = File.GetLastWriteTimeUtc(p);
                    if (t > newestTime) { newestTime = t; newest = p; }
                }
                if (newest == null) return String.Empty;
                string raw = File.ReadAllText(newest, Encoding.UTF8);
                var ser = new JavaScriptSerializer { MaxJsonLength = 256 * 1024 };
                var map = ser.DeserializeObject(raw) as IDictionary<string, object>;
                if (map != null)
                {
                    object ver, id;
                    string vs = map.TryGetValue("version", out ver) ? Convert.ToString(ver, CultureInfo.InvariantCulture) : String.Empty;
                    string ids = map.TryGetValue("id", out id) ? Convert.ToString(id, CultureInfo.InvariantCulture) : String.Empty;
                    if (!String.IsNullOrEmpty(vs) || !String.IsNullOrEmpty(ids))
                        return (vs + " " + ids).Trim();
                }
                return Path.GetFileNameWithoutExtension(newest);
            }
            catch (Exception) { return String.Empty; }
        }

        private static Dictionary<string, object> RunQuickNetworkProbes(CancellationToken token)
        {
            var results = new Dictionary<string, object>();
            results["direct_gz_106_52_123_29"] = ProbeHttpGet(DirectHealthUrl, true, 3000, token);
            results["r5mrvn_https_direct"] = ProbeHttpGet(PrimaryHealthUrl, true, 3500, token);
            results["r5mrvn_https_proxy"] = ProbeHttpGet(PrimaryHealthUrl, false, 3500, token);
            results["game_server_101_42_252_148"] = ProbeHostPing(OfficialGameServerHost, 2500);
            return results;
        }

        private static Dictionary<string, object> ProbeHttpGet(string url, bool bypassProxy, int timeoutMs, CancellationToken token)
        {
            var res = new Dictionary<string, object>();
            res["url"] = url;
            res["bypass_proxy"] = bypassProxy;
            var sw = Stopwatch.StartNew();
            try
            {
                token.ThrowIfCancellationRequested();
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "R5M-Launcher/" + LauncherUpdater.CurrentVersion;
                req.AllowAutoRedirect = false;
                if (bypassProxy) req.Proxy = null;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                    res["ok"] = ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300);
                    res["status"] = (int)resp.StatusCode;
                    res["elapsed_ms"] = sw.ElapsedMilliseconds;
                }
            }
            catch (WebException ex)
            {
                sw.Stop();
                res["ok"] = false;
                res["elapsed_ms"] = sw.ElapsedMilliseconds;
                using (var httpResp = ex.Response as HttpWebResponse)
                {
                    if (httpResp != null) res["status"] = (int)httpResp.StatusCode;
                }
                res["error"] = SanitizeText(ex.Message);
            }
            catch (Exception ex)
            {
                sw.Stop();
                res["ok"] = false;
                res["elapsed_ms"] = sw.ElapsedMilliseconds;
                res["error"] = SanitizeText(ex.Message);
            }
            return res;
        }

        private static Dictionary<string, object> ProbeHostPing(string host, int timeoutMs)
        {
            var res = new Dictionary<string, object>();
            res["host"] = host;
            try
            {
                using (var ping = new Ping())
                {
                    PingReply reply = ping.Send(host, timeoutMs);
                    if (reply != null)
                    {
                        res["ok"] = (reply.Status == IPStatus.Success);
                        res["status"] = reply.Status.ToString();
                        res["rtt_ms"] = reply.RoundtripTime;
                    }
                    else
                    {
                        res["ok"] = false;
                        res["status"] = "NullReply";
                    }
                }
            }
            catch (Exception ex)
            {
                res["ok"] = false;
                res["error"] = SanitizeText(ex.Message);
            }
            return res;
        }

        private sealed class UploadRoute
        {
            public string Url;
            public bool BypassProxy;
            public string Label;
        }

        private static LogUploadResult UploadZipResilient(
            string zipPath,
            long zipBytes,
            string customEndpointOverride,
            CancellationToken token,
            Action<string> report)
        {
            var routes = new List<UploadRoute>();
            if (!String.IsNullOrWhiteSpace(customEndpointOverride))
            {
                bool isDirectIp = customEndpointOverride.IndexOf("106.52.123.29", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  customEndpointOverride.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0;
                routes.Add(new UploadRoute { Url = customEndpointOverride.Trim(), BypassProxy = isDirectIp, Label = isDirectIp ? "直连指定接口" : "指定接口" });
                if (!isDirectIp)
                    routes.Add(new UploadRoute { Url = customEndpointOverride.Trim(), BypassProxy = true, Label = "直连绕过代理" });
            }
            else
            {
                // Mainland China direct Guangzhou first (identical resilience model as Launcher v1.2.12+)
                routes.Add(new UploadRoute { Url = DirectUploadUrl, BypassProxy = true, Label = "广州直连" });
                routes.Add(new UploadRoute { Url = PrimaryUploadUrl, BypassProxy = true, Label = "官网直连" });
                routes.Add(new UploadRoute { Url = PrimaryUploadUrl, BypassProxy = false, Label = "官网系统代理" });
            }

            var errors = new List<string>();
            for (int i = 0; i < routes.Count; i++)
            {
                UploadRoute route = routes[i];
                token.ThrowIfCancellationRequested();
                if (i > 0)
                    report("正在切换至「" + route.Label + "」重试上传…");

                try
                {
                    return PostZipToRoute(zipPath, zipBytes, route, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    errors.Add(route.Label + ": " + SanitizeText(ex.Message));
                }
            }

            string proxyHint = Feed.DescribeConfiguredProxy();
            string errDetail = String.Join(" | ", errors.ToArray());
            throw new IOException("所有日志上传线路均失败（系统代理：" + proxyHint + "）：" + errDetail);
        }

        private static LogUploadResult PostZipToRoute(string zipPath, long zipBytes, UploadRoute route, CancellationToken token)
        {
            var req = (HttpWebRequest)WebRequest.Create(route.Url);
            req.Method = "POST";
            req.ContentType = "application/zip";
            req.ContentLength = zipBytes;
            req.Timeout = UploadTimeoutMs;
            req.ReadWriteTimeout = UploadTimeoutMs;
            req.AllowAutoRedirect = false;
            req.KeepAlive = false;
            req.UserAgent = "R5M-Launcher/" + LauncherUpdater.CurrentVersion;
            req.Headers["X-R5M-Launcher-Version"] = LauncherUpdater.CurrentVersion;
            if (route.BypassProxy) req.Proxy = null;

            using (CancellationTokenRegistration reg = token.Register(delegate { try { req.Abort(); } catch (Exception) { } }))
            {
                using (var inStream = File.OpenRead(zipPath))
                using (Stream reqStream = req.GetRequestStream())
                {
                    byte[] buf = new byte[65536];
                    int read;
                    while ((read = inStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        reqStream.Write(buf, 0, read);
                    }
                }

                string responseText = String.Empty;
                int statusCode = 0;
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        statusCode = (int)resp.StatusCode;
                        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                            responseText = sr.ReadToEnd();
                    }
                }
                catch (WebException wex)
                {
                    using (var errResp = wex.Response as HttpWebResponse)
                    {
                        if (errResp != null)
                        {
                            statusCode = (int)errResp.StatusCode;
                            try
                            {
                                using (var sr = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8))
                                    responseText = sr.ReadToEnd();
                            }
                            catch (IOException) { }
                            string serverErr = ExtractJsonError(responseText);
                            throw new IOException("HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) +
                                (!String.IsNullOrEmpty(serverErr) ? " (" + serverErr + ")" : ""));
                        }
                    }
                    throw;
                }

                if (statusCode < 200 || statusCode >= 300)
                    throw new IOException("服务器返回状态码 HTTP " + statusCode.ToString(CultureInfo.InvariantCulture));

                var ser = new JavaScriptSerializer { MaxJsonLength = 65536 };
                var map = ser.DeserializeObject(responseText) as IDictionary<string, object>;
                if (map == null || !map.ContainsKey("report_id"))
                    throw new InvalidDataException("服务器返回了无效的日志回执响应。");

                string reportId = Convert.ToString(map["report_id"], CultureInfo.InvariantCulture);
                if (String.IsNullOrWhiteSpace(reportId))
                    throw new InvalidDataException("服务器未返回有效的反馈单号。");

                object vBytes, vFiles, vSha, vCreated;
                return new LogUploadResult
                {
                    ReportId = reportId.Trim(),
                    RouteLabel = route.Label,
                    EndpointUrl = route.Url,
                    ZipBytes = map.TryGetValue("received_bytes", out vBytes) ? Convert.ToInt64(vBytes, CultureInfo.InvariantCulture) : zipBytes,
                    FileCount = map.TryGetValue("file_count", out vFiles) ? Convert.ToInt32(vFiles, CultureInfo.InvariantCulture) : 0,
                    Sha256 = map.TryGetValue("sha256", out vSha) ? Convert.ToString(vSha, CultureInfo.InvariantCulture) : String.Empty,
                    CreatedAt = map.TryGetValue("created_at", out vCreated) ? Convert.ToString(vCreated, CultureInfo.InvariantCulture) : String.Empty
                };
            }
        }

        private static string ExtractJsonError(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) return String.Empty;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 32768 };
                var map = ser.DeserializeObject(json) as IDictionary<string, object>;
                object err;
                if (map != null && map.TryGetValue("error", out err) && err != null)
                    return Convert.ToString(err, CultureInfo.InvariantCulture);
            }
            catch (Exception) { }
            return String.Empty;
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L)
                return (bytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
            if (bytes >= 1024L)
                return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }
    }
}
