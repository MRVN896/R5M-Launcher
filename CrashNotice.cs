using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace R5M
{
    internal sealed class CrashNoticeRecord
    {
        public string CrashId;
        public string GameRoot;
        public DateTime OccurredAtUtc;
        public string SourceKind;
        public string FaultSummary;
        public string ExceptionCode;
        public string FaultModuleOffset;
        public string DumpPath;
        public long DumpSizeBytes;
        public int DumpCount;
        public string LatestLogName;
        public string DetailExcerpt;
        public int? ExitCode;

        internal string FormatLocalTime()
        {
            return OccurredAtUtc == DateTime.MinValue
                ? "未知时间"
                : OccurredAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        internal string BuildClipboardSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("R5M 客户端崩溃摘要");
            sb.AppendLine("时间: " + FormatLocalTime());
            sb.AppendLine("来源: " + (SourceKind ?? "未知"));
            sb.AppendLine("归因: " + (FaultSummary ?? "未识别异常"));
            if (!String.IsNullOrWhiteSpace(ExceptionCode))
                sb.AppendLine("异常码: " + ExceptionCode);
            if (!String.IsNullOrWhiteSpace(FaultModuleOffset))
                sb.AppendLine("模块偏移: " + FaultModuleOffset);
            if (ExitCode.HasValue)
                sb.AppendLine("退出码: 0x" + unchecked((uint)ExitCode.Value).ToString("X8", CultureInfo.InvariantCulture) + " (" + ExitCode.Value.ToString(CultureInfo.InvariantCulture) + ")");
            if (!String.IsNullOrWhiteSpace(DumpPath))
                sb.AppendLine("崩溃转储: " + Path.GetFileName(DumpPath) + " (" + LogUploadService.FormatBytes(DumpSizeBytes) + ", 保存在 " + DumpPath + ")");
            else
                sb.AppendLine("崩溃转储: 未生成 (.dmp)");
            if (!String.IsNullOrWhiteSpace(LatestLogName))
                sb.AppendLine("关联日志: platform\\logs\\client_s30\\" + LatestLogName);
            if (!String.IsNullOrWhiteSpace(GameRoot))
                sb.AppendLine("游戏目录: " + GameRoot);
            if (!String.IsNullOrWhiteSpace(DetailExcerpt))
                sb.AppendLine("诊断摘录: " + DetailExcerpt);
            return sb.ToString().TrimEnd();
        }
    }

    internal sealed class LaunchCrashBaseline
    {
        public string GameRoot;
        public DateTime StartedUtc;
        public DateTime LatestDmpUtc;
        public DateTime LatestLogUtc;
        public DateTime DiagStateUtc;
        public DateTime ApexCrashTxtUtc;
        public string LatestUncleanInstanceId;
        public HashSet<string> PreexistingDumpFingerprints;
        public Dictionary<string, DateTime> PreexistingDumpTimesByName;
        public HashSet<string> PreexistingLogFingerprints;
        public Dictionary<string, DateTime> PreexistingLogTimesByName;
    }

    internal sealed class CrashNoticeAckState
    {
        public int schema { get; set; }
        public List<string> acknowledged_ids { get; set; }
        public Dictionary<string, long> root_watermarks_utc { get; set; }
    }

    internal sealed class CrashNoticeStore
    {
        private const int MaxStoredIds = 256;
        private readonly string filePath;
        private readonly object sync = new object();

        internal CrashNoticeStore(string customFilePath = null)
        {
            filePath = String.IsNullOrWhiteSpace(customFilePath)
                ? Path.Combine(LauncherSettings.DataDirectory(), "crash_notices.json")
                : customFilePath;
        }

        internal bool IsAcknowledged(CrashNoticeRecord record)
        {
            if (record == null || String.IsNullOrWhiteSpace(record.CrashId)) return false;
            lock (sync)
            {
                CrashNoticeAckState state = LoadLocked();
                if (state.acknowledged_ids != null)
                {
                    for (int i = 0; i < state.acknowledged_ids.Count; i++)
                    {
                        if (String.Equals(state.acknowledged_ids[i], record.CrashId, StringComparison.Ordinal))
                            return true;
                    }
                }
                if (record.OccurredAtUtc != DateTime.MinValue && !String.IsNullOrWhiteSpace(record.GameRoot) &&
                    state.root_watermarks_utc != null)
                {
                    string key = NormalizeRootKey(record.GameRoot);
                    long watermarkTicks;
                    if (state.root_watermarks_utc.TryGetValue(key, out watermarkTicks) &&
                        record.OccurredAtUtc.Ticks <= watermarkTicks)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        internal void Acknowledge(CrashNoticeRecord record)
        {
            if (record == null || String.IsNullOrWhiteSpace(record.CrashId)) return;
            lock (sync)
            {
                CrashNoticeAckState state = LoadLocked();
                if (state.acknowledged_ids == null)
                    state.acknowledged_ids = new List<string>();
                if (!ContainsExact(state.acknowledged_ids, record.CrashId))
                {
                    state.acknowledged_ids.Add(record.CrashId);
                    while (state.acknowledged_ids.Count > MaxStoredIds)
                        state.acknowledged_ids.RemoveAt(0);
                }

                if (state.root_watermarks_utc == null)
                    state.root_watermarks_utc = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                if (!String.IsNullOrWhiteSpace(record.GameRoot) && record.OccurredAtUtc != DateTime.MinValue)
                {
                    string key = NormalizeRootKey(record.GameRoot);
                    long prev;
                    long next = record.OccurredAtUtc.Ticks;
                    if (!state.root_watermarks_utc.TryGetValue(key, out prev) || next > prev)
                        state.root_watermarks_utc[key] = next;
                }

                SaveLocked(state);
            }
        }

        private static bool ContainsExact(List<string> list, string target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (String.Equals(list[i], target, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string NormalizeRootKey(string root)
        {
            try
            {
                return Path.GetFullPath(root.Trim()).TrimEnd('\\', '/').ToLowerInvariant();
            }
            catch (Exception)
            {
                return (root ?? String.Empty).Trim().ToLowerInvariant();
            }
        }

        private CrashNoticeAckState LoadLocked()
        {
            try
            {
                if (!File.Exists(filePath))
                    return NewEmptyState();
                var fi = new FileInfo(filePath);
                if (fi.Length <= 0 || fi.Length > 512 * 1024 || (fi.Attributes & FileAttributes.ReparsePoint) != 0)
                    return NewEmptyState();
                string raw = File.ReadAllText(filePath, Encoding.UTF8);
                var ser = new JavaScriptSerializer { MaxJsonLength = 512 * 1024 };
                var parsed = ser.Deserialize<CrashNoticeAckState>(raw);
                if (parsed == null)
                    return NewEmptyState();
                if (parsed.acknowledged_ids == null)
                    parsed.acknowledged_ids = new List<string>();
                if (parsed.root_watermarks_utc == null)
                    parsed.root_watermarks_utc = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                return parsed;
            }
            catch (Exception)
            {
                return NewEmptyState();
            }
        }

        private void SaveLocked(CrashNoticeAckState state)
        {
            try
            {
                state.schema = 1;
                string dir = Path.GetDirectoryName(filePath);
                if (!String.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                var ser = new JavaScriptSerializer { MaxJsonLength = 512 * 1024 };
                string json = ser.Serialize(state);
                string tmp = filePath + ".tmp." + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(filePath))
                    File.Replace(tmp, filePath, null, true);
                else
                    File.Move(tmp, filePath);
            }
            catch (Exception) { }
        }

        private static CrashNoticeAckState NewEmptyState()
        {
            return new CrashNoticeAckState
            {
                schema = 1,
                acknowledged_ids = new List<string>(),
                root_watermarks_utc = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            };
        }
    }

    internal static class CrashNoticeDetector
    {
        private const int MaxStartupAgeDays = 14;
        private const int LogTailBytes = 256 * 1024;
        private const int ExitErrorLookbackLines = 80;
        private static readonly Regex CrashLineRx = new Regex(
            @"\[CRASH\]\s+#\d+\s+code=(0x[0-9A-Fa-f]+)\s+at\s+([^\s]+)(?:\s+info=\[([^\]]+)\])?",
            RegexOptions.CultureInvariant);
        private static readonly Regex ExitProcessLineRx = new Regex(
            @"\[EXIT\]\s+ExitProcess\(\s*(0x[0-9A-Fa-f]+|-?\d+)\s*\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex EngineErrorLineRx = new Regex(
            @"\[ENGINE\]\[[^\]]*\]\[E\]\s*(.+)$",
            RegexOptions.CultureInvariant);
        private static readonly Regex ScriptErrorLineRx = new Regex(
            @"(?:UI|CLIENT|SERVER)?\s*SCRIPT\s+(?:COMPILE\s+)?ERROR\s*:\s*(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex GenericFatalLineRx = new Regex(
            @"(?:\[FATAL\]|Sys_Error|Host_Error|Engine Error|Assertion Failed)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LogLinePrefixRx = new Regex(
            @"^\s*\[\s*\d+(?:\.\d+)?\s*\]\s*(?:\[\s*\d+\s*\]\s*)?",
            RegexOptions.CultureInvariant);
        private static readonly Regex DmpFileNameRx = new Regex(
            @"([A-Za-z0-9_.\-\\/:]+\.dmp)(?=$|[^A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DiagCfgLineRx = new Regex(
            @"^\s*(r5m_diag_[a-z0-9_]+)\s+""([^""]*)""\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ApexCrashExceptionRx = new Regex(
            @"(?:exception|crash)\s*[:=]\s*([^\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class DumpInfo
        {
            public string FullPath;
            public string Name;
            public long SizeBytes;
            public DateTime LastWriteUtc;
        }

        private sealed class LogCrashInfo
        {
            public string FileName;
            public DateTime LastWriteUtc;
            public string ExceptionCode;
            public string FaultModuleOffset;
            public string ExtraInfo;
            public string RawLine;
            public int? LogExitCode;
            public string PrecedingErrorLine;
        }

        private sealed class DiagStateSnapshot
        {
            public DateTime StateUtc;
            public string Cause;
            public string Detail;
            public string LatestLog;
            public string LatestDmp;
            public string Mode;
            public string Code;
        }

        internal static LaunchCrashBaseline CaptureBaseline(string gameRoot)
        {
            var baseline = new LaunchCrashBaseline
            {
                GameRoot = gameRoot,
                StartedUtc = DateTime.UtcNow,
                LatestDmpUtc = DateTime.MinValue,
                LatestLogUtc = DateTime.MinValue,
                DiagStateUtc = DateTime.MinValue,
                ApexCrashTxtUtc = DateTime.MinValue,
                LatestUncleanInstanceId = null,
                PreexistingDumpFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                PreexistingDumpTimesByName = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase),
                PreexistingLogFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                PreexistingLogTimesByName = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
            };
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                return baseline;

            List<DumpInfo> dmps = CollectDumps(gameRoot);
            if (dmps.Count > 0)
                baseline.LatestDmpUtc = dmps[0].LastWriteUtc;
            for (int i = 0; i < dmps.Count; i++)
            {
                DumpInfo d = dmps[i];
                baseline.PreexistingDumpFingerprints.Add(MakeFileFingerprint(d.FullPath, d.SizeBytes, d.LastWriteUtc));
                DateTime prev;
                if (!baseline.PreexistingDumpTimesByName.TryGetValue(d.Name, out prev) || d.LastWriteUtc > prev)
                    baseline.PreexistingDumpTimesByName[d.Name] = d.LastWriteUtc;
            }

            string clientLogDir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
            if (Directory.Exists(clientLogDir))
            {
                try
                {
                    FileInfo[] logs = new DirectoryInfo(clientLogDir).GetFiles("*.log", SearchOption.TopDirectoryOnly);
                    for (int i = 0; i < logs.Length; i++)
                    {
                        FileInfo fi = logs[i];
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (fi.LastWriteTimeUtc > baseline.LatestLogUtc)
                            baseline.LatestLogUtc = fi.LastWriteTimeUtc;
                        baseline.PreexistingLogFingerprints.Add(MakeFileFingerprint(fi.FullName, fi.Length, fi.LastWriteTimeUtc));
                        DateTime prevLog;
                        if (!baseline.PreexistingLogTimesByName.TryGetValue(fi.Name, out prevLog) || fi.LastWriteTimeUtc > prevLog)
                            baseline.PreexistingLogTimesByName[fi.Name] = fi.LastWriteTimeUtc;
                    }
                }
                catch (Exception) { }
            }

            string diagJson = Path.Combine(gameRoot, "platform", "logs", "r5m_diag_state.json");
            if (File.Exists(diagJson))
            {
                try { baseline.DiagStateUtc = MaxTime(baseline.DiagStateUtc, new FileInfo(diagJson).LastWriteTimeUtc); }
                catch (IOException) { }
            }
            string diagCfg = Path.Combine(gameRoot, "platform", "cfg", "user", "r5m_diag_state.cfg");
            if (File.Exists(diagCfg))
            {
                try { baseline.DiagStateUtc = MaxTime(baseline.DiagStateUtc, new FileInfo(diagCfg).LastWriteTimeUtc); }
                catch (IOException) { }
            }

            string apexCrash = Path.Combine(gameRoot, "apex_crash.txt");
            if (File.Exists(apexCrash))
            {
                try { baseline.ApexCrashTxtUtc = new FileInfo(apexCrash).LastWriteTimeUtc; }
                catch (IOException) { }
            }

            string instId;
            DateTime ignoredUtc;
            if (TryFindUncleanReaperInstance(gameRoot, DateTime.MinValue, out instId, out ignoredUtc))
                baseline.LatestUncleanInstanceId = instId;

            return baseline;
        }

        internal static CrashNoticeRecord DetectUnacknowledgedCrash(string gameRoot, CrashNoticeStore store)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                return null;

            DateTime cutoff = DateTime.UtcNow.AddDays(-MaxStartupAgeDays);
            return InspectCore(gameRoot, cutoff, null, null, null, store);
        }

        internal static CrashNoticeRecord DetectPostLaunchCrash(
            string gameRoot,
            LaunchCrashBaseline baseline,
            int? exitedPid,
            int? exitCode,
            CrashNoticeStore store)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
                return null;

            DateTime afterUtc = baseline != null
                ? baseline.StartedUtc.AddSeconds(-2)
                : DateTime.UtcNow.AddMinutes(-5);
            return InspectCore(gameRoot, afterUtc, baseline, exitedPid, exitCode, store);
        }

        private static CrashNoticeRecord InspectCore(
            string gameRoot,
            DateTime minUtc,
            LaunchCrashBaseline baseline,
            int? exitedPid,
            int? exitCode,
            CrashNoticeStore store)
        {
            List<DumpInfo> dmps = CollectDumps(gameRoot);
            var sessionNewDmps = new List<DumpInfo>();
            var sessionNewDmpNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dmps.Count; i++)
            {
                if (IsEligibleDump(dmps[i], baseline, minUtc))
                {
                    sessionNewDmps.Add(dmps[i]);
                    sessionNewDmpNames.Add(dmps[i].Name);
                }
            }

            DumpInfo newestDmp = null;
            for (int i = 0; i < sessionNewDmps.Count; i++)
            {
                CrashNoticeRecord dmpStub = BuildDumpStub(gameRoot, sessionNewDmps[i]);
                if (store != null && store.IsAcknowledged(dmpStub))
                    continue;
                newestDmp = sessionNewDmps[i];
                break;
            }

            List<LogCrashInfo> logCrashes;
            List<LogCrashInfo> logExits;
            ScanRecentClientLogs(gameRoot, minUtc, baseline, baseline == null ? 6 : 4, out logCrashes, out logExits);
            LogCrashInfo newestLogCrash = FindFirstUnacknowledgedLog(logCrashes, true, gameRoot, store);
            LogCrashInfo newestLogExit = FindFirstUnacknowledgedLog(logExits, false, gameRoot, store);

            int? effectiveExitCode = exitCode;
            if ((!effectiveExitCode.HasValue || effectiveExitCode.Value == 0) &&
                newestLogExit != null && newestLogExit.LogExitCode.HasValue && newestLogExit.LogExitCode.Value != 0)
            {
                effectiveExitCode = newestLogExit.LogExitCode.Value;
            }

            DateTime apexCrashUtc;
            string apexCrashDetail;
            bool hasApexCrashTxt = TryReadApexCrashTxt(gameRoot,
                baseline != null ? MaxTime(minUtc, baseline.ApexCrashTxtUtc) : minUtc,
                out apexCrashUtc, out apexCrashDetail);

            DiagStateSnapshot diagSnap;
            DateTime diagFloor = baseline != null ? MaxTime(minUtc, baseline.DiagStateUtc) : minUtc;
            bool hasPrevCrashDiag = TryReadValidDiagStatePrevCrash(
                gameRoot, diagFloor, baseline, dmps, sessionNewDmpNames, effectiveExitCode,
                newestLogCrash, newestLogExit, store, out diagSnap);

            string uncleanInstId;
            DateTime uncleanUtc;
            bool hasUncleanReaper = TryFindUncleanReaperInstance(gameRoot, minUtc, out uncleanInstId, out uncleanUtc);
            if (hasUncleanReaper && baseline != null &&
                String.Equals(uncleanInstId, baseline.LatestUncleanInstanceId, StringComparison.OrdinalIgnoreCase))
            {
                hasUncleanReaper = false;
            }

            // 1. Prefer rich dump + matching [CRASH] or [EXIT] log correlation
            if (newestDmp != null)
            {
                LogCrashInfo matchedLog = FindMatchingLogCrash(logCrashes, newestDmp);
                if (matchedLog == null && newestLogCrash != null &&
                    Math.Abs((newestLogCrash.LastWriteUtc - newestDmp.LastWriteUtc).TotalSeconds) <= 180.0)
                {
                    matchedLog = newestLogCrash;
                }
                LogCrashInfo matchedExit = FindMatchingLogCrash(logExits, newestDmp);
                if (matchedExit == null && newestLogExit != null &&
                    Math.Abs((newestLogExit.LastWriteUtc - newestDmp.LastWriteUtc).TotalSeconds) <= 180.0)
                {
                    matchedExit = newestLogExit;
                }

                string code = matchedLog != null ? matchedLog.ExceptionCode : null;
                string modOff = matchedLog != null ? matchedLog.FaultModuleOffset : null;
                int? dmpExitCode = effectiveExitCode;
                if ((!dmpExitCode.HasValue || dmpExitCode.Value == 0) &&
                    matchedExit != null && matchedExit.LogExitCode.HasValue && matchedExit.LogExitCode.Value != 0)
                {
                    dmpExitCode = matchedExit.LogExitCode.Value;
                }
                string faultSummary = BuildFaultSummary(code, modOff, dmpExitCode, newestDmp);
                string excerpt = matchedLog != null
                    ? (!String.IsNullOrWhiteSpace(matchedLog.PrecedingErrorLine) ? matchedLog.PrecedingErrorLine : matchedLog.RawLine)
                    : (matchedExit != null
                        ? (!String.IsNullOrWhiteSpace(matchedExit.PrecedingErrorLine) ? matchedExit.PrecedingErrorLine : matchedExit.RawLine)
                        : (hasApexCrashTxt ? apexCrashDetail : (hasPrevCrashDiag ? diagSnap.Detail : null)));
                string logName = matchedLog != null ? matchedLog.FileName
                    : (matchedExit != null ? matchedExit.FileName : FindMatchingLogFileName(gameRoot, newestDmp));
                string crashId = BuildDumpCrashId(newestDmp);

                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = newestDmp.LastWriteUtc,
                    SourceKind = "客户端崩溃转储",
                    FaultSummary = faultSummary,
                    ExceptionCode = code,
                    FaultModuleOffset = modOff,
                    DumpPath = newestDmp.FullPath,
                    DumpSizeBytes = newestDmp.SizeBytes,
                    DumpCount = dmps.Count,
                    LatestLogName = logName,
                    DetailExcerpt = SanitizeExcerpt(excerpt),
                    ExitCode = dmpExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            // 2. [CRASH] entry recorded in client_s30 log without .dmp
            if (newestLogCrash != null)
            {
                string crashId = BuildLogCrashId(newestLogCrash);
                string excerpt = !String.IsNullOrWhiteSpace(newestLogCrash.PrecedingErrorLine)
                    ? newestLogCrash.PrecedingErrorLine
                    : newestLogCrash.RawLine;
                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = newestLogCrash.LastWriteUtc,
                    SourceKind = "客户端异常日志",
                    FaultSummary = BuildFaultSummary(newestLogCrash.ExceptionCode, newestLogCrash.FaultModuleOffset, effectiveExitCode, null),
                    ExceptionCode = newestLogCrash.ExceptionCode,
                    FaultModuleOffset = newestLogCrash.FaultModuleOffset,
                    DumpPath = null,
                    DumpSizeBytes = 0,
                    DumpCount = dmps.Count,
                    LatestLogName = newestLogCrash.FileName,
                    DetailExcerpt = SanitizeExcerpt(excerpt),
                    ExitCode = effectiveExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            // 3. [EXIT] ExitProcess(N != 0) + nearest preceding [ENGINE][...][E] / SCRIPT ERROR
            //    (catches child r5apex_dx12.exe crashes when Tournament Map Host.exe wrapper returns 0)
            if (newestLogExit != null && newestLogExit.LogExitCode.HasValue && newestLogExit.LogExitCode.Value != 0)
            {
                int logCode = newestLogExit.LogExitCode.Value;
                string hexCode = "0x" + unchecked((uint)logCode).ToString("X8", CultureInfo.InvariantCulture);
                string excerpt = !String.IsNullOrWhiteSpace(newestLogExit.PrecedingErrorLine)
                    ? newestLogExit.PrecedingErrorLine
                    : newestLogExit.RawLine;
                var rec = new CrashNoticeRecord
                {
                    CrashId = BuildLogExitId(newestLogExit),
                    GameRoot = gameRoot,
                    OccurredAtUtc = newestLogExit.LastWriteUtc,
                    SourceKind = "客户端致命错误退出",
                    FaultSummary = "引擎致命错误退出 (ExitProcess(" + logCode.ToString(CultureInfo.InvariantCulture) + "))",
                    ExceptionCode = hexCode,
                    DumpPath = null,
                    DumpSizeBytes = 0,
                    DumpCount = dmps.Count,
                    LatestLogName = newestLogExit.FileName,
                    DetailExcerpt = SanitizeExcerpt(excerpt),
                    ExitCode = logCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            // 4. apex_crash.txt
            if (hasApexCrashTxt)
            {
                string crashId = "apex_crash:" + apexCrashUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = apexCrashUtc,
                    SourceKind = "引擎崩溃报告",
                    FaultSummary = String.IsNullOrWhiteSpace(apexCrashDetail) ? "引擎生成了异常崩溃报告 (apex_crash.txt)" : apexCrashDetail,
                    DumpCount = dmps.Count,
                    LatestLogName = FindNewestLogName(gameRoot),
                    DetailExcerpt = SanitizeExcerpt(apexCrashDetail),
                    ExitCode = effectiveExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            // 5. Post-launch process fatal exit code without .dmp / log [EXIT]
            if (baseline != null && effectiveExitCode.HasValue && IsFatalProcessExitCode(effectiveExitCode.Value))
            {
                uint uCode = unchecked((uint)effectiveExitCode.Value);
                string hexCode = "0x" + uCode.ToString("X8", CultureInfo.InvariantCulture);
                string pidPart = exitedPid.HasValue ? exitedPid.Value.ToString(CultureInfo.InvariantCulture) : "0";
                DateTime nowUtc = DateTime.UtcNow;
                string crashId = "exit:" + baseline.StartedUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + pidPart + ":" + hexCode;
                string latestLog = FindNewestLogName(gameRoot);
                string logErr = FindRecentSessionErrorLine(gameRoot, minUtc, baseline);
                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = nowUtc,
                    SourceKind = "进程异常退出",
                    FaultSummary = "游戏进程异常退出（退出码 " + hexCode + " · " + DescribeExceptionCode(hexCode) + "）",
                    ExceptionCode = hexCode,
                    DumpCount = dmps.Count,
                    LatestLogName = latestLog,
                    DetailExcerpt = SanitizeExcerpt(!String.IsNullOrWhiteSpace(logErr)
                        ? logErr
                        : "进程 PID " + pidPart + " 返回非正常退出码 " + hexCode + "，未能写出完整转储文件。"),
                    ExitCode = effectiveExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            // 6. Validated r5m_diag_state.json / r5m_diag_state.cfg (never stale historical .dmp)
            if (hasPrevCrashDiag && diagSnap != null)
            {
                string crashId = "diagstate:" + diagSnap.StateUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + (diagSnap.LatestLog ?? "");
                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = diagSnap.StateUtc,
                    SourceKind = "Reaper 崩溃归档",
                    FaultSummary = !String.IsNullOrWhiteSpace(diagSnap.Cause) ? diagSnap.Cause : "检测到上次客户端异常崩溃退出",
                    DumpCount = dmps.Count,
                    LatestLogName = !String.IsNullOrWhiteSpace(diagSnap.LatestLog) ? diagSnap.LatestLog : FindNewestLogName(gameRoot),
                    DetailExcerpt = SanitizeExcerpt(diagSnap.Detail),
                    ExitCode = effectiveExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            if (hasUncleanReaper && !(baseline != null && (!effectiveExitCode.HasValue || effectiveExitCode.Value == 0)))
            {
                string crashId = "reaper:" + uncleanInstId.ToLowerInvariant();
                var rec = new CrashNoticeRecord
                {
                    CrashId = crashId,
                    GameRoot = gameRoot,
                    OccurredAtUtc = uncleanUtc,
                    SourceKind = "Reaper 进程监控",
                    FaultSummary = "Reaper 检测到上次客户端进程非正常中止",
                    DumpCount = dmps.Count,
                    LatestLogName = FindNewestLogName(gameRoot),
                    DetailExcerpt = "实例账本 " + uncleanInstId + " 未正常退出（无正常退场回执）。",
                    ExitCode = effectiveExitCode
                };
                if (store == null || !store.IsAcknowledged(rec))
                    return rec;
            }

            return null;
        }

        private static bool IsEligibleDump(DumpInfo d, LaunchCrashBaseline baseline, DateTime minUtc)
        {
            if (d == null) return false;
            if (baseline == null)
                return d.LastWriteUtc > minUtc;
            DateTime floor = baseline.StartedUtc.AddSeconds(-2);
            if (minUtc > floor) floor = minUtc;
            if (d.LastWriteUtc < floor)
                return false;
            string fp = MakeFileFingerprint(d.FullPath, d.SizeBytes, d.LastWriteUtc);
            if (baseline.PreexistingDumpFingerprints != null && baseline.PreexistingDumpFingerprints.Contains(fp))
                return false;
            DateTime prevTs;
            if (baseline.PreexistingDumpTimesByName != null &&
                baseline.PreexistingDumpTimesByName.TryGetValue(d.Name, out prevTs))
            {
                return d.LastWriteUtc > prevTs;
            }
            return d.LastWriteUtc > baseline.LatestDmpUtc || baseline.LatestDmpUtc == DateTime.MinValue || baseline.PreexistingDumpTimesByName == null || !baseline.PreexistingDumpTimesByName.ContainsKey(d.Name);
        }

        private static bool IsEligibleLogFile(FileInfo fi, LaunchCrashBaseline baseline, DateTime minUtc)
        {
            if (fi == null || (fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0)
                return false;
            if (baseline == null)
                return fi.LastWriteTimeUtc >= minUtc;
            if (fi.LastWriteTimeUtc < minUtc)
                return false;
            string fp = MakeFileFingerprint(fi.FullName, fi.Length, fi.LastWriteTimeUtc);
            if (baseline.PreexistingLogFingerprints != null && baseline.PreexistingLogFingerprints.Contains(fp))
                return false;
            DateTime prevTs;
            if (baseline.PreexistingLogTimesByName != null &&
                baseline.PreexistingLogTimesByName.TryGetValue(fi.Name, out prevTs))
            {
                return fi.LastWriteTimeUtc > prevTs;
            }
            return true;
        }

        private static string MakeFileFingerprint(string path, long sizeBytes, DateTime writeUtc)
        {
            return (path ?? String.Empty).Trim().ToLowerInvariant() + "|" +
                   sizeBytes.ToString(CultureInfo.InvariantCulture) + "|" +
                   writeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string BuildDumpCrashId(DumpInfo dmp)
        {
            return "dmp:" + dmp.Name.ToLowerInvariant() + ":" +
                   dmp.SizeBytes.ToString(CultureInfo.InvariantCulture) + ":" +
                   dmp.LastWriteUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static CrashNoticeRecord BuildDumpStub(string gameRoot, DumpInfo dmp)
        {
            return new CrashNoticeRecord
            {
                CrashId = BuildDumpCrashId(dmp),
                GameRoot = gameRoot,
                OccurredAtUtc = dmp.LastWriteUtc
            };
        }

        private static string BuildLogCrashId(LogCrashInfo logCrash)
        {
            return "logcrash:" + logCrash.FileName.ToLowerInvariant() + ":" +
                   (logCrash.FaultModuleOffset ?? "unknown") + ":" +
                   logCrash.LastWriteUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string BuildLogExitId(LogCrashInfo logExit)
        {
            int code = logExit.LogExitCode.HasValue ? logExit.LogExitCode.Value : 0;
            return "logexit:" + logExit.FileName.ToLowerInvariant() + ":" +
                   code.ToString(CultureInfo.InvariantCulture) + ":" +
                   logExit.LastWriteUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static LogCrashInfo FindFirstUnacknowledgedLog(List<LogCrashInfo> list, bool isCrashLine, string gameRoot, CrashNoticeStore store)
        {
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
            {
                LogCrashInfo item = list[i];
                if (store != null)
                {
                    var stub = new CrashNoticeRecord
                    {
                        CrashId = isCrashLine ? BuildLogCrashId(item) : BuildLogExitId(item),
                        GameRoot = gameRoot,
                        OccurredAtUtc = item.LastWriteUtc
                    };
                    if (store.IsAcknowledged(stub))
                        continue;
                }
                return item;
            }
            return null;
        }

        private static bool IsBenignCancelExitCode(int exitCode)
        {
            uint u = unchecked((uint)exitCode);
            return u == 0x40010004u || u == 0xC000013Au;
        }

        internal static bool IsFatalProcessExitCode(int exitCode)
        {
            if (exitCode == 0) return false;
            if (IsBenignCancelExitCode(exitCode)) return false; // User debugger/Ctrl-C/shutdown termination
            uint u = unchecked((uint)exitCode);
            if (u >= 0x80000000u) return true; // NTSTATUS / SEH exceptions & C++ EH (0xE06D7363)
            if (exitCode == 3) return true; // CRT abort() / engine ExitProcess(3)
            return false;
        }

        internal static string DescribeExceptionCode(string hexCode)
        {
            if (String.IsNullOrWhiteSpace(hexCode)) return "未知异常";
            string upper = hexCode.Trim().ToUpperInvariant();
            if (upper == "0XC0000005") return "内存访问违例";
            if (upper == "0XC00000FD") return "堆栈溢出";
            if (upper == "0XC000001D") return "非法指令";
            if (upper == "0XC0000094") return "整数除零异常";
            if (upper == "0XC0000409") return "栈缓冲区安全检查异常";
            if (upper == "0XC0000017") return "虚拟内存不足";
            if (upper == "0XC0000374") return "堆损坏异常";
            if (upper == "0XE06D7363") return "C++ 未捕获异常";
            if (upper == "0X80000003") return "致命断言 / 断点中断";
            if (upper == "0X00000003") return "进程异常中止 (abort)";
            return "原生异常退出";
        }

        private static string BuildFaultSummary(string code, string modOff, int? exitCode, DumpInfo dmp)
        {
            if (!String.IsNullOrWhiteSpace(modOff) && !String.IsNullOrWhiteSpace(code))
                return modOff + "（" + DescribeExceptionCode(code) + " " + code + "）";
            if (!String.IsNullOrWhiteSpace(modOff))
                return modOff + " 发生异常崩溃";
            if (!String.IsNullOrWhiteSpace(code))
                return DescribeExceptionCode(code) + "（" + code + "）";
            if (exitCode.HasValue && exitCode.Value != 0)
            {
                string hex = "0x" + unchecked((uint)exitCode.Value).ToString("X8", CultureInfo.InvariantCulture);
                return "进程异常退出（" + DescribeExceptionCode(hex) + " " + hex + "）";
            }
            if (dmp != null)
                return "生成崩溃转储 " + dmp.Name + "（" + LogUploadService.FormatBytes(dmp.SizeBytes) + "）";
            return "客户端发生未捕获异常退出";
        }

        private static List<DumpInfo> CollectDumps(string gameRoot)
        {
            var found = new List<DumpInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, string> scanDir = delegate(string dir, string pattern)
            {
                if (String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (string p in Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                    {
                        if (!seen.Add(p)) continue;
                        var fi = new FileInfo(p);
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0) continue;
                        found.Add(new DumpInfo
                        {
                            FullPath = fi.FullName,
                            Name = fi.Name,
                            SizeBytes = fi.Length,
                            LastWriteUtc = fi.LastWriteTimeUtc
                        });
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };

            scanDir(gameRoot, "*.dmp");
            scanDir(Path.Combine(gameRoot, "platform", "logs"), "*.dmp");
            scanDir(Path.Combine(gameRoot, "platform", "logs", "client_s30"), "*.dmp");
            string crashDumps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
            scanDir(crashDumps, "r5apex*.dmp");

            found.Sort(delegate(DumpInfo a, DumpInfo b) { return b.LastWriteUtc.CompareTo(a.LastWriteUtc); });
            return found;
        }

        private static void ScanRecentClientLogs(
            string gameRoot,
            DateTime minUtc,
            LaunchCrashBaseline baseline,
            int maxFiles,
            out List<LogCrashInfo> crashResults,
            out List<LogCrashInfo> exitResults)
        {
            crashResults = new List<LogCrashInfo>();
            exitResults = new List<LogCrashInfo>();
            string dir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
            if (!Directory.Exists(dir)) return;

            try
            {
                var files = new DirectoryInfo(dir).GetFiles("*.log", SearchOption.TopDirectoryOnly);
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                int checkedCount = 0;
                for (int i = 0; i < files.Length && checkedCount < maxFiles; i++)
                {
                    FileInfo fi = files[i];
                    if (fi.LastWriteTimeUtc < minUtc) break;
                    if (!IsEligibleLogFile(fi, baseline, minUtc)) continue;
                    checkedCount++;

                    string tail = ReadFileTailUtf8(fi.FullName, LogTailBytes);
                    if (String.IsNullOrEmpty(tail)) continue;

                    string[] lines = tail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    LogCrashInfo foundCrash = null;
                    LogCrashInfo foundExit = null;
                    for (int ln = lines.Length - 1; ln >= 0; ln--)
                    {
                        string line = lines[ln];
                        if (foundCrash == null)
                        {
                            Match mc = CrashLineRx.Match(line);
                            if (mc.Success)
                            {
                                foundCrash = new LogCrashInfo
                                {
                                    FileName = fi.Name,
                                    LastWriteUtc = fi.LastWriteTimeUtc,
                                    ExceptionCode = mc.Groups[1].Value,
                                    FaultModuleOffset = mc.Groups[2].Value,
                                    ExtraInfo = mc.Groups.Count > 3 && mc.Groups[3].Success ? mc.Groups[3].Value : null,
                                    RawLine = StripLogLinePrefix(line),
                                    PrecedingErrorLine = FindPrecedingFatalLogLine(lines, ln - 1)
                                };
                            }
                        }
                        if (foundExit == null)
                        {
                            Match me = ExitProcessLineRx.Match(line);
                            int parsedExit;
                            if (me.Success && TryParseExitCodeToken(me.Groups[1].Value, out parsedExit) &&
                                parsedExit != 0 && !IsBenignCancelExitCode(parsedExit))
                            {
                                foundExit = new LogCrashInfo
                                {
                                    FileName = fi.Name,
                                    LastWriteUtc = fi.LastWriteTimeUtc,
                                    RawLine = StripLogLinePrefix(line),
                                    LogExitCode = parsedExit,
                                    PrecedingErrorLine = FindPrecedingFatalLogLine(lines, ln - 1)
                                };
                            }
                        }
                        if (foundCrash != null && foundExit != null)
                            break;
                    }

                    if (foundCrash != null) crashResults.Add(foundCrash);
                    if (foundExit != null) exitResults.Add(foundExit);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string FindPrecedingFatalLogLine(string[] lines, int startIdx)
        {
            if (lines == null || startIdx < 0) return null;
            int minIdx = Math.Max(0, startIdx - ExitErrorLookbackLines);
            for (int ln = startIdx; ln >= minIdx; ln--)
            {
                string line = lines[ln];
                if (String.IsNullOrWhiteSpace(line)) continue;
                if (EngineErrorLineRx.IsMatch(line) || ScriptErrorLineRx.IsMatch(line) || GenericFatalLineRx.IsMatch(line))
                    return StripLogLinePrefix(line);
            }
            return null;
        }

        private static string FindRecentSessionErrorLine(string gameRoot, DateTime minUtc, LaunchCrashBaseline baseline)
        {
            string dir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
            if (!Directory.Exists(dir)) return null;
            try
            {
                FileInfo[] files = new DirectoryInfo(dir).GetFiles("*.log", SearchOption.TopDirectoryOnly);
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                for (int i = 0; i < files.Length && i < 3; i++)
                {
                    if (!IsEligibleLogFile(files[i], baseline, minUtc)) continue;
                    string tail = ReadFileTailUtf8(files[i].FullName, LogTailBytes);
                    if (String.IsNullOrEmpty(tail)) continue;
                    string[] lines = tail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    string found = FindPrecedingFatalLogLine(lines, lines.Length - 1);
                    if (!String.IsNullOrWhiteSpace(found))
                        return found;
                }
            }
            catch (Exception) { }
            return null;
        }

        private static string StripLogLinePrefix(string line)
        {
            if (String.IsNullOrWhiteSpace(line)) return null;
            return LogLinePrefixRx.Replace(line.Trim(), String.Empty).Trim();
        }

        private static bool TryParseExitCodeToken(string token, out int exitCode)
        {
            exitCode = 0;
            if (String.IsNullOrWhiteSpace(token)) return false;
            string s = token.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                uint hexVal;
                if (UInt32.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hexVal))
                {
                    exitCode = unchecked((int)hexVal);
                    return true;
                }
                return false;
            }
            return Int32.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode);
        }

        private static LogCrashInfo FindMatchingLogCrash(List<LogCrashInfo> logCrashes, DumpInfo dmp)
        {
            if (logCrashes == null || logCrashes.Count == 0 || dmp == null) return null;
            LogCrashInfo best = null;
            double bestDelta = 120.0;
            for (int i = 0; i < logCrashes.Count; i++)
            {
                double delta = Math.Abs((logCrashes[i].LastWriteUtc - dmp.LastWriteUtc).TotalSeconds);
                if (delta <= bestDelta)
                {
                    bestDelta = delta;
                    best = logCrashes[i];
                }
            }
            return best;
        }

        private static string FindMatchingLogFileName(string gameRoot, DumpInfo dmp)
        {
            if (dmp == null) return null;
            string dir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
            if (!Directory.Exists(dir)) return null;
            try
            {
                FileInfo[] files = new DirectoryInfo(dir).GetFiles("*.log", SearchOption.TopDirectoryOnly);
                FileInfo best = null;
                double bestDelta = 120.0;
                for (int i = 0; i < files.Length; i++)
                {
                    double delta = Math.Abs((files[i].LastWriteTimeUtc - dmp.LastWriteUtc).TotalSeconds);
                    if (delta <= bestDelta)
                    {
                        bestDelta = delta;
                        best = files[i];
                    }
                }
                return best != null ? best.Name : null;
            }
            catch (Exception) { return null; }
        }

        private static string FindNewestLogName(string gameRoot)
        {
            string dir = Path.Combine(gameRoot, "platform", "logs", "client_s30");
            FileInfo fi = Directory.Exists(dir) ? FindNewestFile(dir, "*.log") : null;
            return fi != null ? fi.Name : null;
        }

        private static FileInfo FindNewestFile(string dir, string pattern)
        {
            try
            {
                FileInfo[] files = new DirectoryInfo(dir).GetFiles(pattern, SearchOption.TopDirectoryOnly);
                FileInfo best = null;
                for (int i = 0; i < files.Length; i++)
                {
                    if ((files[i].Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (best == null || files[i].LastWriteTimeUtc > best.LastWriteTimeUtc)
                        best = files[i];
                }
                return best;
            }
            catch (Exception) { return null; }
        }

        private static bool TryReadApexCrashTxt(string gameRoot, DateTime minUtc, out DateTime writeUtc, out string summary)
        {
            writeUtc = DateTime.MinValue;
            summary = null;
            string path = Path.Combine(gameRoot, "apex_crash.txt");
            try
            {
                if (!File.Exists(path)) return false;
                var fi = new FileInfo(path);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0 || fi.LastWriteTimeUtc <= minUtc)
                    return false;
                writeUtc = fi.LastWriteTimeUtc;
                string txt = ReadFileTailUtf8(path, 32 * 1024);
                if (String.IsNullOrWhiteSpace(txt)) return false;
                Match m = ApexCrashExceptionRx.Match(txt);
                if (m.Success)
                {
                    summary = m.Groups[1].Value.Trim();
                }
                else
                {
                    string[] lines = txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    summary = lines.Length > 0 ? lines[0].Trim() : null;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        private static bool TryReadValidDiagStatePrevCrash(
            string gameRoot,
            DateTime minUtc,
            LaunchCrashBaseline baseline,
            List<DumpInfo> allDmps,
            HashSet<string> sessionNewDmpNames,
            int? effectiveExitCode,
            LogCrashInfo newestLogCrash,
            LogCrashInfo newestLogExit,
            CrashNoticeStore store,
            out DiagStateSnapshot snap)
        {
            snap = null;
            DiagStateSnapshot jsonSnap = ReadDiagStateJson(gameRoot, minUtc);
            DiagStateSnapshot cfgSnap = ReadDiagStateCfg(gameRoot, minUtc);

            if (jsonSnap == null && cfgSnap == null)
                return false;

            if (jsonSnap != null && cfgSnap != null)
            {
                snap = jsonSnap;
                if (String.IsNullOrWhiteSpace(snap.Cause)) snap.Cause = cfgSnap.Cause;
                if (String.IsNullOrWhiteSpace(snap.Detail)) snap.Detail = cfgSnap.Detail;
                if (String.IsNullOrWhiteSpace(snap.Code)) snap.Code = cfgSnap.Code;
                if (cfgSnap.StateUtc > snap.StateUtc) snap.StateUtc = cfgSnap.StateUtc;
            }
            else
            {
                snap = jsonSnap ?? cfgSnap;
            }

            // Bug A guard: r5m_diag_state.{cfg,json} is rewritten every startup with an old disk .dmp
            // (e.g. "发现崩溃转储 20261204_042048.dmp..."). Reject any .dmp citation that is NOT a
            // newly generated (post-baseline) / unacknowledged dump.
            List<string> citedDmps = ExtractReferencedDumpNames(snap.Cause, snap.Detail, snap.LatestDmp);
            if (citedDmps.Count > 0)
            {
                bool anyFreshValidDmp = false;
                for (int i = 0; i < citedDmps.Count; i++)
                {
                    string dmpName = citedDmps[i];
                    if (baseline != null)
                    {
                        if (sessionNewDmpNames != null && sessionNewDmpNames.Contains(dmpName))
                        {
                            anyFreshValidDmp = true;
                            break;
                        }
                    }
                    else
                    {
                        DumpInfo matchedDisk = FindDumpByName(allDmps, dmpName);
                        if (matchedDisk != null && matchedDisk.LastWriteUtc > minUtc &&
                            (store == null || !store.IsAcknowledged(BuildDumpStub(gameRoot, matchedDisk))))
                        {
                            anyFreshValidDmp = true;
                            break;
                        }
                    }
                }
                if (!anyFreshValidDmp)
                {
                    snap = null;
                    return false;
                }
            }
            else if (baseline != null &&
                     (!effectiveExitCode.HasValue || effectiveExitCode.Value == 0) &&
                     newestLogCrash == null && newestLogExit == null)
            {
                // Startup PREV_CRASH state written at launch before a clean session exit.
                if (String.Equals(snap.Code, "PREV_CRASH", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(snap.Mode, "collect", StringComparison.OrdinalIgnoreCase))
                {
                    snap = null;
                    return false;
                }
            }

            return true;
        }

        private static DiagStateSnapshot ReadDiagStateJson(string gameRoot, DateTime minUtc)
        {
            string path = Path.Combine(gameRoot, "platform", "logs", "r5m_diag_state.json");
            try
            {
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0 || fi.Length > 128 * 1024)
                    return null;
                if (fi.LastWriteTimeUtc <= minUtc) return null;
                string raw = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer { MaxJsonLength = 128 * 1024 };
                var map = ser.DeserializeObject(raw) as IDictionary<string, object>;
                if (map == null || !map.ContainsKey("prev_crash")) return null;
                object pc = map["prev_crash"];
                bool isPrevCrash = pc is bool
                    ? (bool)pc
                    : (String.Equals(Convert.ToString(pc, CultureInfo.InvariantCulture), "true", StringComparison.OrdinalIgnoreCase) ||
                       String.Equals(Convert.ToString(pc, CultureInfo.InvariantCulture), "1", StringComparison.OrdinalIgnoreCase));
                if (!isPrevCrash) return null;

                DateTime stateUtc = fi.LastWriteTimeUtc;
                if (map.ContainsKey("ts_utc") && map["ts_utc"] is string)
                {
                    DateTime parsedTs;
                    if (DateTime.TryParse((string)map["ts_utc"], CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsedTs))
                    {
                        stateUtc = parsedTs;
                    }
                }
                if (stateUtc <= minUtc) return null;

                return new DiagStateSnapshot
                {
                    StateUtc = stateUtc,
                    Cause = map.ContainsKey("cause") ? Convert.ToString(map["cause"], CultureInfo.InvariantCulture) : null,
                    Detail = map.ContainsKey("detail") ? Convert.ToString(map["detail"], CultureInfo.InvariantCulture) : null,
                    LatestLog = map.ContainsKey("latest_log") ? Convert.ToString(map["latest_log"], CultureInfo.InvariantCulture) : null,
                    LatestDmp = map.ContainsKey("latest_dmp") ? Convert.ToString(map["latest_dmp"], CultureInfo.InvariantCulture) : null,
                    Mode = map.ContainsKey("mode") ? Convert.ToString(map["mode"], CultureInfo.InvariantCulture) : null,
                    Code = map.ContainsKey("code") ? Convert.ToString(map["code"], CultureInfo.InvariantCulture) : null
                };
            }
            catch (Exception) { return null; }
        }

        private static DiagStateSnapshot ReadDiagStateCfg(string gameRoot, DateTime minUtc)
        {
            string path = Path.Combine(gameRoot, "platform", "cfg", "user", "r5m_diag_state.cfg");
            try
            {
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0 || fi.Length > 64 * 1024)
                    return null;
                if (fi.LastWriteTimeUtc <= minUtc) return null;

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                bool prevCrash = false;
                string cause = null, detail = null, code = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = DiagCfgLineRx.Match(lines[i]);
                    if (!m.Success) continue;
                    string key = m.Groups[1].Value.ToLowerInvariant();
                    string val = m.Groups[2].Value;
                    if (key == "r5m_diag_prev_crash")
                        prevCrash = (val == "1" || String.Equals(val, "true", StringComparison.OrdinalIgnoreCase));
                    else if (key == "r5m_diag_cause")
                        cause = val;
                    else if (key == "r5m_diag_detail")
                        detail = val;
                    else if (key == "r5m_diag_code")
                        code = val;
                }
                if (!prevCrash) return null;

                return new DiagStateSnapshot
                {
                    StateUtc = fi.LastWriteTimeUtc,
                    Cause = cause,
                    Detail = detail,
                    Code = code
                };
            }
            catch (Exception) { return null; }
        }

        private static List<string> ExtractReferencedDumpNames(params string[] inputs)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (inputs == null) return names;
            for (int i = 0; i < inputs.Length; i++)
            {
                string text = inputs[i];
                if (String.IsNullOrWhiteSpace(text)) continue;
                MatchCollection matches = DmpFileNameRx.Matches(text);
                for (int j = 0; j < matches.Count; j++)
                {
                    string raw = matches[j].Groups[1].Value;
                    string fileName;
                    try { fileName = Path.GetFileName(raw); }
                    catch (ArgumentException) { fileName = raw; }
                    if (!String.IsNullOrWhiteSpace(fileName) && seen.Add(fileName))
                        names.Add(fileName);
                }
            }
            return names;
        }

        private static DumpInfo FindDumpByName(List<DumpInfo> dmps, string fileName)
        {
            if (dmps == null || String.IsNullOrWhiteSpace(fileName)) return null;
            for (int i = 0; i < dmps.Count; i++)
            {
                if (String.Equals(dmps[i].Name, fileName, StringComparison.OrdinalIgnoreCase))
                    return dmps[i];
            }
            return null;
        }

        private static bool TryFindUncleanReaperInstance(string gameRoot, DateTime minUtc, out string instanceId, out DateTime updatedUtc)
        {
            instanceId = null;
            updatedUtc = DateTime.MinValue;
            string rolePath = Path.Combine(gameRoot, "reaper", "state", "role_safety_client.json");
            string instDir = Path.Combine(gameRoot, "reaper", "state", "instances");
            try
            {
                if (!Directory.Exists(instDir)) return false;
                int consecutive = 0;
                if (File.Exists(rolePath))
                {
                    string roleRaw = File.ReadAllText(rolePath, Encoding.UTF8);
                    var serRole = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 };
                    var roleMap = serRole.DeserializeObject(roleRaw) as IDictionary<string, object>;
                    if (roleMap != null && roleMap.ContainsKey("consecutiveCrashes"))
                        consecutive = Convert.ToInt32(roleMap["consecutiveCrashes"], CultureInfo.InvariantCulture);
                }

                FileInfo[] files = new DirectoryInfo(instDir).GetFiles("client_*.json", SearchOption.TopDirectoryOnly);
                if (files.Length == 0) return false;
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });

                var ser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 };
                string normTarget = Path.GetFullPath(gameRoot.Trim()).TrimEnd('\\', '/');
                for (int i = 0; i < files.Length && i < 12; i++)
                {
                    FileInfo fi = files[i];
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length <= 0 || fi.Length > 64 * 1024) continue;
                    string raw = File.ReadAllText(fi.FullName, Encoding.UTF8);
                    var map = ser.DeserializeObject(raw) as IDictionary<string, object>;
                    if (map == null) continue;
                    string runRoot = map.ContainsKey("runRoot") ? Convert.ToString(map["runRoot"], CultureInfo.InvariantCulture) : null;
                    if (!String.IsNullOrWhiteSpace(runRoot))
                    {
                        string normRun = Path.GetFullPath(runRoot.Trim()).TrimEnd('\\', '/');
                        if (!String.Equals(normRun, normTarget, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    string status = map.ContainsKey("status") ? Convert.ToString(map["status"], CultureInfo.InvariantCulture) : "";
                    if (String.Equals(status, "clean", StringComparison.OrdinalIgnoreCase))
                    {
                        // A clean exit occurred after any older unclean instance unless role summary still flags consecutiveCrashes > 0.
                        if (consecutive <= 0) return false;
                        continue;
                    }
                    if (String.Equals(status, "running", StringComparison.OrdinalIgnoreCase))
                    {
                        uint pid = 0;
                        if (map.ContainsKey("pid"))
                        {
                            try { pid = Convert.ToUInt32(map["pid"], CultureInfo.InvariantCulture); }
                            catch (Exception) { pid = 0; }
                        }
                        if (IsTrackedGameProcessStillAlive((int)pid))
                            continue;
                        // Process died while still marked "running" (un-reaped crash before next game boot).
                        DateTime tsRun = ParseLedgerTime(map, fi.LastWriteTimeUtc);
                        if (tsRun <= minUtc) return false;
                        instanceId = map.ContainsKey("instanceId")
                            ? Convert.ToString(map["instanceId"], CultureInfo.InvariantCulture)
                            : Path.GetFileNameWithoutExtension(fi.Name);
                        updatedUtc = tsRun;
                        return true;
                    }
                    if (String.Equals(status, "unclean_reaped", StringComparison.OrdinalIgnoreCase))
                    {
                        DateTime ts = ParseLedgerTime(map, fi.LastWriteTimeUtc);
                        if (ts <= minUtc) return false;
                        instanceId = map.ContainsKey("instanceId")
                            ? Convert.ToString(map["instanceId"], CultureInfo.InvariantCulture)
                            : Path.GetFileNameWithoutExtension(fi.Name);
                        updatedUtc = ts;
                        return true;
                    }
                }
                return false;
            }
            catch (Exception) { return false; }
        }

        private static DateTime ParseLedgerTime(IDictionary<string, object> map, DateTime fallbackUtc)
        {
            if (map != null && map.ContainsKey("updatedUtc") && map["updatedUtc"] is string)
            {
                DateTime parsed;
                if (DateTime.TryParse((string)map["updatedUtc"], CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                    return parsed;
            }
            return fallbackUtc;
        }

        private static bool IsTrackedGameProcessStillAlive(int pid)
        {
            if (pid <= 0) return true;
            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    return !proc.HasExited;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (Exception)
            {
                // Avoid false positives if process handle cannot be queried due to privileges.
                return true;
            }
        }

        private static string ReadFileTailUtf8(string path, int maxBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= 0) return String.Empty;
                    int toRead = (int)Math.Min(len, maxBytes);
                    if (len > toRead)
                        fs.Seek(len - toRead, SeekOrigin.Begin);
                    byte[] buf = new byte[toRead];
                    int read = 0;
                    while (read < toRead)
                    {
                        int n = fs.Read(buf, read, toRead - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return Encoding.UTF8.GetString(buf, 0, read).Replace("\0", String.Empty);
                }
            }
            catch (Exception) { return String.Empty; }
        }

        private static DateTime MaxTime(DateTime a, DateTime b)
        {
            return a >= b ? a : b;
        }

        private static string SanitizeExcerpt(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string s = LauncherService.SanitizeForDisplay(raw).Trim();
            if (s.Length > 260) s = s.Substring(0, 257) + "...";
            return s;
        }
    }

    /// <summary>
    /// Strict monochrome black / white / cool-silver Noir crash notice modal.
    /// Zero warm/red tones anywhere; displays concise Chinese crash attribution and provides
    /// one-click log upload (/api/v1/logs/upload), clipboard copy, and local deduplicated dismissal.
    /// </summary>
    internal sealed class NoirCrashNoticeDialog : Form
    {
        // Strict Noir Palette (#08080A / #111114 / #18181D / #C8CDD5 / #FFFFFF — ZERO red!)
        internal static readonly Color NoirBgOuter = Color.FromArgb(8, 8, 10);       // #08080A
        internal static readonly Color NoirBgSurface = Color.FromArgb(17, 17, 20);   // #111114
        internal static readonly Color NoirCardBg = Color.FromArgb(24, 24, 29);      // #18181D
        internal static readonly Color NoirInsetBg = Color.FromArgb(13, 13, 16);     // #0D0D10
        internal static readonly Color NoirBorder = Color.FromArgb(52, 55, 62);      // #34373E
        internal static readonly Color NoirSilver = Color.FromArgb(200, 205, 213);   // #C8CDD5
        internal static readonly Color NoirSilverMuted = Color.FromArgb(140, 145, 155);
        internal static readonly Color NoirWhite = Color.FromArgb(255, 255, 255);    // #FFFFFF

        private readonly CrashNoticeRecord record;
        private readonly LauncherSettings settings;
        private readonly Action<CrashNoticeRecord> onAcknowledge;
        private readonly Func<CancellationToken, Action<string>, Task<LogUploadResult>> uploadOverride;
        private readonly float dpiScale;

        private readonly NoirPillButton uploadBtn;
        private readonly NoirPillButton copyBtn;
        private readonly NoirPillButton dismissBtn;
        private readonly Label statusLbl;
        private readonly Panel headerBar;
        private readonly Panel badgeHost;
        private readonly Panel cardPanel;
        private readonly Panel statusBanner;
        private readonly Font btnPrimaryFont;

        private CancellationTokenSource uploadCts;
        private bool uploadInFlight;
        private readonly int footerPadX;
        private readonly int footerInnerW;
        private readonly int footerY;
        private readonly int footerBtnH;
        private bool acknowledged;
        private bool closeHover;
        private Rectangle closeRect;

        internal NoirCrashNoticeDialog(
            CrashNoticeRecord record,
            LauncherSettings settings,
            Action<CrashNoticeRecord> onAcknowledge,
            float dpiScale,
            Func<CancellationToken, Action<string>, Task<LogUploadResult>> uploadOverride = null)
        {
            if (record == null) throw new ArgumentNullException("record");
            this.record = record;
            this.settings = settings ?? LauncherSettings.Load();
            this.onAcknowledge = onAcknowledge;
            this.uploadOverride = uploadOverride;
            this.dpiScale = Math.Max(1.0f, dpiScale);

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            Text = "R5M 崩溃诊断";
            BackColor = NoirBgSurface;
            ForeColor = NoirWhite;

            int w = S(588);
            int pad = S(26);
            int innerW = w - pad * 2;
            int headerH = S(36);

            Font eyebrowF = NoirPalette.Mono(10f, this.dpiScale, FontStyle.Bold);
            Font titleF = NoirPalette.Sans(17.5f, this.dpiScale, FontStyle.Bold);
            Font subF = NoirPalette.Sans(12f, this.dpiScale, FontStyle.Regular);
            Font keyF = NoirPalette.Sans(11.5f, this.dpiScale, FontStyle.Bold);
            Font valF = NoirPalette.Sans(12f, this.dpiScale, FontStyle.Regular);
            Font monoF = NoirPalette.Mono(11f, this.dpiScale, FontStyle.Regular);
            Font statusF = NoirPalette.Sans(11.5f, this.dpiScale, FontStyle.Bold);
            Font btnF = NoirPalette.Sans(12.5f, this.dpiScale, FontStyle.Regular);
            Font btnPrimaryF = NoirPalette.Sans(12.5f, this.dpiScale, FontStyle.Bold);
            btnPrimaryFont = btnPrimaryF;

            // Top custom Noir header drag strip
            headerBar = new Panel
            {
                Bounds = new Rectangle(1, 1, w - 2, headerH),
                BackColor = NoirBgOuter
            };
            var headerTagLbl = new Label
            {
                Text = "R5M DIAGNOSTICS · NOIR NOTICE",
                Font = eyebrowF,
                ForeColor = NoirSilverMuted,
                BackColor = NoirBgOuter,
                Bounds = new Rectangle(pad, 1, innerW - S(42), headerH - 3),
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
            headerTagLbl.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) NoirWin32.DragWindow(this);
            };
            headerBar.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (closeRect.Contains(e.Location))
                    {
                        DismissAndClose();
                        return;
                    }
                    NoirWin32.DragWindow(this);
                }
            };
            headerBar.MouseMove += delegate(object s, MouseEventArgs e)
            {
                bool over = closeRect.Contains(e.Location);
                if (over != closeHover)
                {
                    closeHover = over;
                    headerBar.Cursor = over ? Cursors.Hand : Cursors.Default;
                    headerBar.Invalidate();
                }
            };
            headerBar.MouseLeave += delegate
            {
                if (closeHover)
                {
                    closeHover = false;
                    headerBar.Cursor = Cursors.Default;
                    headerBar.Invalidate();
                }
            };
            closeRect = new Rectangle(headerBar.Width - S(34), S(6), S(24), S(24));
            headerBar.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var borderPen = new Pen(NoirBorder, 1f))
                    g.DrawLine(borderPen, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1);
                if (closeHover)
                {
                    using (var hb = new SolidBrush(Color.FromArgb(34, 37, 44)))
                    using (GraphicsPath hp = NoirPalette.RoundedRect(new RectangleF(closeRect.X, closeRect.Y, closeRect.Width, closeRect.Height), S(6)))
                        g.FillPath(hb, hp);
                }
                float padX = S(7);
                using (var xp = new Pen(closeHover ? NoirWhite : NoirSilver, 1.5f))
                {
                    xp.StartCap = LineCap.Round;
                    xp.EndCap = LineCap.Round;
                    g.DrawLine(xp, closeRect.Left + padX, closeRect.Top + padX, closeRect.Right - padX, closeRect.Bottom - padX);
                    g.DrawLine(xp, closeRect.Right - padX, closeRect.Top + padX, closeRect.Left + padX, closeRect.Bottom - padX);
                }
            };
            headerBar.Controls.Add(headerTagLbl);

            int y = headerH + S(20);

            // Hero section: Monochrome vector alert badge + Title + Subtitle
            int badgeSize = S(42);
            badgeHost = new Panel
            {
                Bounds = new Rectangle(pad, y, badgeSize, badgeSize),
                BackColor = NoirBgSurface
            };
            badgeHost.Paint += PaintMonochromeAlertBadge;

            int textX = pad + badgeSize + S(14);
            int heroTextW = w - pad - textX;
            var titleLbl = new Label
            {
                Text = "检测到上次游戏异常退出",
                Font = titleF,
                ForeColor = NoirWhite,
                BackColor = NoirBgSurface,
                Bounds = new Rectangle(textX, y - S(2), heroTextW, S(28)),
                UseMnemonic = false
            };

            string subText = "游戏主菜单已保持纯净直达，不会再弹窗打断进服。以下脱敏崩溃记录与本地转储已保留，可一键上传至官网排查或直接关闭（本次关闭后不再重复提醒）。";
            Size subSz = TextRenderer.MeasureText(subText, subF, new Size(heroTextW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            var subLbl = new Label
            {
                Text = subText,
                Font = subF,
                ForeColor = NoirSilver,
                BackColor = NoirBgSurface,
                Bounds = new Rectangle(textX, titleLbl.Bottom + S(4), heroTextW, subSz.Height + S(4)),
                UseMnemonic = false
            };

            y = Math.Max(badgeHost.Bottom, subLbl.Bottom) + S(18);

            // Graphite detail card (#18181D)
            int cardPadX = S(18);
            int cardPadY = S(16);
            int labelColW = S(104);
            int valColW = innerW - cardPadX * 2 - labelColW - S(12);

            string timeText = record.FormatLocalTime() + "  (" + (record.SourceKind ?? "崩溃记录") + ")";
            string faultText = String.IsNullOrWhiteSpace(record.FaultSummary) ? "未知异常退出" : record.FaultSummary;
            string dumpText = !String.IsNullOrWhiteSpace(record.DumpPath)
                ? String.Format(CultureInfo.InvariantCulture, "{0}（{1} · 仅本地保留，关闭不删除）",
                    Path.GetFileName(record.DumpPath), LogUploadService.FormatBytes(record.DumpSizeBytes))
                : "未生成 .dmp 转储文件（已记录完整客户端日志）";
            if (!String.IsNullOrWhiteSpace(record.LatestLogName))
                dumpText += "\n日志: platform\\logs\\client_s30\\" + record.LatestLogName;

            Size faultSz = TextRenderer.MeasureText(faultText, valF, new Size(valColW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Size dumpSz = TextRenderer.MeasureText(dumpText, valF, new Size(valColW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

            cardPanel = new Panel
            {
                Location = new Point(pad, y),
                Width = innerW,
                BackColor = NoirBgSurface
            };

            int cy = cardPadY + S(2);
            int colGap = S(12);
            cy = AddInfoRow(cardPanel, "崩溃时间", timeText, cy, cardPadX, labelColW, colGap, valColW, keyF, valF, S(20), NoirSilverMuted, NoirWhite);
            cy += S(8);
            cy = AddInfoRow(cardPanel, "异常归因", faultText, cy, cardPadX, labelColW, colGap, valColW, keyF, valF, faultSz.Height + S(4), NoirSilverMuted, NoirWhite);
            cy += S(8);
            cy = AddInfoRow(cardPanel, "转储与日志", dumpText, cy, cardPadX, labelColW, colGap, valColW, keyF, valF, dumpSz.Height + S(4), NoirSilverMuted, NoirSilver);

            if (!String.IsNullOrWhiteSpace(record.DetailExcerpt))
            {
                cy += S(12);
                int excerptW = innerW - cardPadX * 2;
                Size exSz = TextRenderer.MeasureText(record.DetailExcerpt, monoF, new Size(excerptW - S(20), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                int boxH = Math.Min(S(92), exSz.Height + S(14));
                var excerptBox = new Panel
                {
                    Bounds = new Rectangle(cardPadX, cy, excerptW, boxH),
                    BackColor = NoirInsetBg
                };
                excerptBox.Paint += delegate(object s, PaintEventArgs e)
                {
                    using (var pen = new Pen(Color.FromArgb(42, 46, 54), 1f))
                        e.Graphics.DrawRectangle(pen, 0, 0, excerptBox.Width - 1, excerptBox.Height - 1);
                };
                var excerptLbl = new Label
                {
                    Text = record.DetailExcerpt,
                    Font = monoF,
                    ForeColor = NoirSilver,
                    BackColor = NoirInsetBg,
                    Bounds = new Rectangle(S(10), S(7), excerptW - S(20), boxH - S(14)),
                    UseMnemonic = false
                };
                excerptBox.Controls.Add(excerptLbl);
                cardPanel.Controls.Add(excerptBox);
                cy = excerptBox.Bottom;
            }

            cardPanel.Height = cy + cardPadY;
            cardPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rf = new RectangleF(0.5f, 0.5f, cardPanel.Width - 1.5f, cardPanel.Height - 1.5f);
                using (GraphicsPath gp = NoirPalette.RoundedRect(rf, S(10)))
                {
                    using (var fillBrush = new SolidBrush(NoirCardBg)) g.FillPath(fillBrush, gp);
                    using (var pen = new Pen(NoirBorder, 1f)) g.DrawPath(pen, gp);
                }
                // Crisp cool-silver hairline accent inside card top curve
                using (var topPen = new Pen(Color.FromArgb(85, 200, 205, 213), 1f))
                    g.DrawLine(topPen, S(12), 1f, cardPanel.Width - S(12), 1f);
            };

            y = cardPanel.Bottom + S(14);

            // Inline monochrome status banner (#0D0D10 / #C8CDD5 / #FFFFFF — ZERO red!)
            int statusH = S(48);
            statusBanner = new Panel
            {
                Bounds = new Rectangle(pad, y, innerW, statusH),
                BackColor = NoirBgSurface
            };
            statusBanner.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rf = new RectangleF(0.5f, 0.5f, statusBanner.Width - 1.5f, statusBanner.Height - 1.5f);
                using (GraphicsPath gp = NoirPalette.RoundedRect(rf, S(8)))
                {
                    using (var fillBrush = new SolidBrush(NoirInsetBg)) g.FillPath(fillBrush, gp);
                    using (var pen = new Pen(Color.FromArgb(46, 50, 58), 1f)) g.DrawPath(pen, gp);
                }
            };
            statusLbl = new Label
            {
                Text = "将自动脱敏收集本次崩溃相关日志与 .dmp 索引（绝不上传隐私密码或完整转储文件）。",
                Font = statusF,
                ForeColor = NoirSilver,
                BackColor = NoirInsetBg,
                Bounds = new Rectangle(S(14), S(4), innerW - S(28), statusH - S(8)),
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
            statusBanner.Controls.Add(statusLbl);

            y = statusBanner.Bottom + S(20);

            // Footer buttons: [复制崩溃摘要]  [关闭 / 不再提示本次崩溃]        [一键发送日志]
            footerPadX = pad;
            footerInnerW = innerW;
            footerY = y;
            footerBtnH = S(38);
            copyBtn = new NoirPillButton("复制崩溃摘要", NoirButtonKind.Soft)
            {
                Name = "CrashCopyBtn",
                Font = btnF,
                DpiScale = this.dpiScale
            };
            dismissBtn = new NoirPillButton("关闭 / 不再提示本次崩溃", NoirButtonKind.Soft)
            {
                Name = "CrashDismissBtn",
                Font = btnF,
                DpiScale = this.dpiScale
            };
            uploadBtn = new NoirPillButton("一键发送日志", NoirButtonKind.Primary)
            {
                Name = "CrashUploadBtn",
                Font = btnPrimaryF,
                DpiScale = this.dpiScale
            };

            LayoutFooterButtons();

            copyBtn.Click += delegate { CopySummaryToClipboard(); };
            dismissBtn.Click += delegate { DismissAndClose(); };
            uploadBtn.Click += async delegate { await UploadCrashLogsAsync(); };

            Controls.AddRange(new Control[]
            {
                headerBar, badgeHost, titleLbl, subLbl, cardPanel, statusBanner,
                copyBtn, dismissBtn, uploadBtn
            });

            ClientSize = new Size(w, footerY + footerBtnH + pad);
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    DismissAndClose();
                }
            };
            FormClosing += delegate
            {
                CancellationTokenSource cts = uploadCts;
                if (cts != null)
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
                MarkAcknowledgedOnce();
            };
            FormClosed += delegate
            {
                eyebrowF.Dispose();
                titleF.Dispose();
                subF.Dispose();
                keyF.Dispose();
                valF.Dispose();
                monoF.Dispose();
                statusF.Dispose();
                btnF.Dispose();
                btnPrimaryF.Dispose();
            };
        }

        private int S(float logicalPx)
        {
            return (int)Math.Round(logicalPx * dpiScale);
        }

        private static int AddInfoRow(
            Panel parent,
            string key,
            string val,
            int topY,
            int padX,
            int labelW,
            int colGap,
            int valW,
            Font keyF,
            Font valF,
            int minRowH,
            Color keyColor,
            Color valColor)
        {
            var kl = new Label
            {
                Text = key,
                Font = keyF,
                ForeColor = keyColor,
                BackColor = NoirCardBg,
                Bounds = new Rectangle(padX, topY, labelW, Math.Max(20, minRowH)),
                UseMnemonic = false
            };
            var vl = new Label
            {
                Text = val,
                Font = valF,
                ForeColor = valColor,
                BackColor = NoirCardBg,
                Bounds = new Rectangle(padX + labelW + colGap, topY, valW, Math.Max(20, minRowH)),
                UseMnemonic = false
            };
            parent.Controls.Add(kl);
            parent.Controls.Add(vl);
            return topY + Math.Max(kl.Height, vl.Height);
        }

        private void LayoutFooterButtons()
        {
            int copyW = copyBtn.MeasureIdealWidth(104, 15);
            int dismissW = dismissBtn.MeasureIdealWidth(112, 16);
            int uploadW = uploadBtn.MeasureIdealWidth(104, 18);
            int gap = S(10);
            int total = copyW + dismissW + uploadW + gap * 2;
            if (total > footerInnerW)
            {
                dismissW = Math.Max(S(100), footerInnerW - copyW - uploadW - gap * 2);
            }
            copyBtn.Bounds = new Rectangle(footerPadX, footerY, copyW, footerBtnH);
            dismissBtn.Bounds = new Rectangle(copyBtn.Right + gap, footerY, dismissW, footerBtnH);
            uploadBtn.Bounds = new Rectangle(footerPadX + footerInnerW - uploadW, footerY, uploadW, footerBtnH);
        }

        private void PaintMonochromeAlertBadge(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int size = badgeHost.Width;
            RectangleF outer = new RectangleF(1f, 1f, size - 2.5f, size - 2.5f);
            using (GraphicsPath box = NoirPalette.RoundedRect(outer, S(10)))
            {
                using (var bg = new SolidBrush(NoirCardBg)) g.FillPath(bg, box);
                using (var pen = new Pen(NoirSilver, 1.3f)) g.DrawPath(pen, box);
            }

            // Monochrome shield / rounded triangle outline + white exclamation mark
            float cx = size * 0.5f;
            float topY = size * 0.22f;
            float botY = size * 0.76f;
            float halfW = size * 0.28f;

            using (var tri = new GraphicsPath())
            {
                tri.AddLines(new[]
                {
                    new PointF(cx, topY),
                    new PointF(cx + halfW, botY),
                    new PointF(cx - halfW, botY)
                });
                tri.CloseFigure();
                using (var triPen = new Pen(NoirSilver, Math.Max(1.6f, 1.8f * dpiScale)))
                {
                    triPen.LineJoin = LineJoin.Round;
                    g.DrawPath(triPen, tri);
                }
            }

            using (var exPen = new Pen(NoirWhite, Math.Max(2.0f, 2.2f * dpiScale)))
            {
                exPen.StartCap = LineCap.Round;
                exPen.EndCap = LineCap.Round;
                g.DrawLine(exPen, cx, size * 0.39f, cx, size * 0.57f);
            }
            float dotR = Math.Max(1.3f, 1.45f * dpiScale);
            using (var dotBrush = new SolidBrush(NoirWhite))
            {
                g.FillEllipse(dotBrush, cx - dotR, size * 0.65f - dotR, dotR * 2f, dotR * 2f);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            using (var outerBrush = new SolidBrush(NoirBgOuter))
            {
                g.FillRectangle(outerBrush, 0, ClientSize.Height - 2, ClientSize.Width, 2);
            }
            using (var mutedPen = new Pen(Color.FromArgb(62, 66, 76), 1f))
                g.DrawRectangle(mutedPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyNoirChrome(Handle, true);
        }

        internal void TriggerCopyForTest()
        {
            CopySummaryToClipboard();
        }

        internal Task TriggerUploadForTestAsync()
        {
            return UploadCrashLogsAsync();
        }

        internal void TriggerDismissForTest()
        {
            DismissAndClose();
        }

        internal string CurrentStatusTextForTest
        {
            get { return statusLbl != null ? statusLbl.Text : String.Empty; }
        }

        private void CopySummaryToClipboard()
        {
            string summary = record.BuildClipboardSummary();
            bool copied = TryCopyText(summary);
            if (copied)
            {
                SetStatus("✓ 已将崩溃时间、异常归因与日志索引复制到剪贴板。", NoirWhite);
                LogUploadService.AppendLauncherLog("CRASH_NOTICE_COPY", "Copied crash summary id=" + record.CrashId);
            }
            else
            {
                SetStatus("剪贴板被系统占用，请关闭剪贴板工具后重试。", NoirSilver);
            }
        }

        private async Task UploadCrashLogsAsync()
        {
            if (uploadInFlight || IsDisposed) return;
            uploadInFlight = true;
            uploadBtn.Enabled = false;
            uploadBtn.Text = "正在发送日志…";
            SetStatus("正在脱敏打包崩溃与运行日志并上传至官网…", NoirSilver);

            var cts = new CancellationTokenSource();
            uploadCts = cts;
            try
            {
                LogUploadResult result = await Task.Run(delegate
                {
                    if (uploadOverride != null)
                        return uploadOverride(cts.Token, delegate(string st) { UpdateStatusSafe(st, NoirSilver); }).GetAwaiter().GetResult();

                    return LogUploadService.CollectAndUpload(
                        settings,
                        record.GameRoot,
                        cts.Token,
                        delegate(string st) { UpdateStatusSafe(st, NoirSilver); },
                        null,
                        null);
                }, cts.Token);

                if (IsDisposed) return;

                MarkAcknowledgedOnce();
                bool copiedId = TryCopyText(result.ReportId);
                string msg = String.Format(CultureInfo.InvariantCulture,
                    "✓ 日志已送达官网！工单号：{0}（{1} · {2}）{3}",
                    result.ReportId,
                    result.RouteLabel ?? "官网直连",
                    LogUploadService.FormatBytes(result.ZipBytes),
                    copiedId ? " · 工单号已复制" : String.Empty);
                SetStatus(msg, NoirWhite);
                uploadBtn.Text = "日志已上传 ✓";
                uploadBtn.Kind = NoirButtonKind.Soft;
                dismissBtn.Text = "完成并关闭";
                dismissBtn.Kind = NoirButtonKind.Primary;
                dismissBtn.Font = btnPrimaryFont;
                LayoutFooterButtons();
                dismissBtn.Focus();
                LogUploadService.AppendLauncherLog("CRASH_NOTICE_UPLOAD_OK",
                    "Uploaded crash log report_id=" + result.ReportId + " id=" + record.CrashId);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed)
                {
                    uploadBtn.Enabled = true;
                    uploadBtn.Text = "一键发送日志";
                    SetStatus("日志上传已取消。", NoirSilverMuted);
                }
            }
            catch (Exception error)
            {
                string errMsg = LauncherService.SanitizeForDisplay(String.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message);
                LogUploadService.AppendLauncherLog("CRASH_NOTICE_UPLOAD_ERR", errMsg);
                if (!IsDisposed)
                {
                    uploadBtn.Enabled = true;
                    uploadBtn.Text = "重试发送日志";
                    SetStatus("发送未完成：" + errMsg + "（可重试或先复制崩溃摘要）", NoirSilver);
                }
            }
            finally
            {
                if (ReferenceEquals(uploadCts, cts))
                    uploadCts = null;
                cts.Dispose();
                uploadInFlight = false;
            }
        }

        private void DismissAndClose()
        {
            MarkAcknowledgedOnce();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void MarkAcknowledgedOnce()
        {
            if (acknowledged) return;
            acknowledged = true;
            if (onAcknowledge != null)
            {
                try { onAcknowledge(record); }
                catch (Exception) { }
            }
        }

        private void UpdateStatusSafe(string msg, Color color)
        {
            if (IsDisposed || String.IsNullOrWhiteSpace(msg)) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)delegate { SetStatus(msg, color); }); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            SetStatus(msg, color);
        }

        private void SetStatus(string text, Color color)
        {
            if (statusLbl == null || statusLbl.IsDisposed) return;
            statusLbl.ForeColor = color;
            statusLbl.Text = text ?? String.Empty;
        }

        private static bool TryCopyText(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException) { return false; }
            catch (ThreadStateException) { return false; }
        }
    }
}
