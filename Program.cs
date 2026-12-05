using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("R5M Launcher")]
[assembly: AssemblyProduct("R5M")]
[assembly: AssemblyDescription("R5M 启动器")]
[assembly: AssemblyVersion("1.2.19.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.7.2")]

namespace R5M
{
    internal static class Program
    {
        private const int StdOutputHandle = -11, StdErrorHandle = -12;

        [STAThread]
        private static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            if (args.Length >= 4 && args[0] == "--post-update")
            {
                int oldPid;
                Int32.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out oldPid);
                LauncherUpdater.CleanupAfterUpdate(oldPid, args[2]);
                TryEnablePerMonitorDpiV2();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new LauncherForm(args[3]));
                return 0;
            }
            if (args.Length == 0)
            {
                LauncherUpdater.TryCleanupStaleBackups();
                TryEnablePerMonitorDpiV2();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new LauncherForm(null));
                return 0;
            }
            // Keep inherited pipe and file handles even when attaching supplies console handles.
            Stream output = IsRedirected(StdOutputHandle) ? Console.OpenStandardOutput() : null;
            Stream error = IsRedirected(StdErrorHandle) ? Console.OpenStandardError() : null;
            bool hasConsole = GetConsoleProcessList(new uint[1], 1) != 0 || AttachConsole(UInt32.MaxValue);
            Console.SetOut(new StreamWriter(output ?? Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            Console.SetError(new StreamWriter(error ?? Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
            using (var cancel = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler interrupt = (s, e) => { e.Cancel = true; cancel.Cancel(); };
                if (hasConsole) Console.CancelKeyPress += interrupt;
                try { return Command(args, cancel.Token); }
                catch (OperationCanceledException) { Console.Error.WriteLine("已暂停，可继续同一版本。"); return 3; }
                catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
                finally { if (hasConsole) Console.CancelKeyPress -= interrupt; }
            }
        }

        private static bool IsRedirected(int stream)
        {
            IntPtr handle = GetStdHandle(stream);
            uint mode;
            return GetFileType(handle) != 0 && !GetConsoleMode(handle, out mode);
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int stream);

        [DllImport("kernel32.dll")]
        private static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList(uint[] processes, uint count);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(uint process);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void TryEnablePerMonitorDpiV2()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            try { SetProcessDPIAware(); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }

        private static int Command(string[] args, CancellationToken token)
        {
            string cmd = args[0];
            if (args.Length == 1 && cmd == "--version")
            {
                Console.WriteLine("{0}\t{1}", LauncherUpdater.CurrentVersion, LauncherUpdater.RunningExeSha256());
                return 0;
            }
            if (args.Length == 2 && cmd == "--check-launcher-update")
            {
                LauncherUpdateSpec spec = LauncherService.CheckLauncherUpdate(args[1], token);
                if (spec == null) { Console.WriteLine("NONE"); return 0; }
                Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",
                    spec.IsNewer ? "UPDATE" : "CURRENT", spec.Version, spec.Size, spec.Sha256, spec.Notes);
                return 0;
            }
            if ((cmd == "--check-hotfix" && args.Length == 3) ||
                (cmd == "--apply-hotfix" && (args.Length == 3 || (args.Length == 4 && args[3] == "--respect-skip"))))
            {
                GameHotfixManifest mf = LauncherService.FetchGameHotfix(args[1], token);
                if (mf == null) { Console.WriteLine("NONE"); return 0; }
                string targetGame = ResolveCliGameRoot(args[2]);
                if (cmd == "--check-hotfix")
                {
                    GameHotfixPlan plan = LauncherService.PlanGameHotfix(targetGame, mf, token);
                    if (plan.IsSkipped)
                    {
                        Console.WriteLine("SKIPPED\t{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}",
                            mf.Version, mf.Id, plan.PendingFiles.Count, plan.PendingDeletes.Count, plan.DownloadBytes,
                            plan.ActiveSkip.RolledBackToVersion ?? String.Empty,
                            plan.ActiveSkip.RolledBackToId ?? String.Empty);
                        return 0;
                    }
                    Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}",
                        plan.IsNeeded ? "UPDATE" : "CURRENT", mf.Version, mf.Id,
                        plan.PendingFiles.Count, plan.PendingDeletes.Count, plan.DownloadBytes);
                    return 0;
                }
                bool respectSkip = args.Length == 4;
                if (respectSkip)
                {
                    GameHotfixPlan plan = LauncherService.PlanGameHotfix(targetGame, mf, token);
                    if (plan.IsSkipped)
                    {
                        Console.WriteLine("HOTFIX_SKIPPED\t{0}\t{1}\t{2}\t{3}",
                            mf.Version, mf.Id,
                            plan.ActiveSkip.RolledBackToVersion ?? String.Empty,
                            plan.ActiveSkip.RolledBackToId ?? String.Empty);
                        return 0;
                    }
                }
                int applied = LauncherService.ApplyGameHotfix(targetGame, args[1], mf, token, (msg, done, total) =>
                {
                    Console.Error.WriteLine("{0}\t{1}\t{2}", done, total, msg);
                });
                Console.WriteLine("HOTFIX_APPLIED\t{0}\t{1}\t{2}", mf.Version, mf.Id, applied);
                return 0;
            }
            if (args.Length == 2 && cmd == "--rollback-status")
            {
                string gameRoot = ResolveCliGameRoot(args[1]);
                HotfixRollbackSnapshot snap = LauncherService.InspectHotfixRollback(gameRoot);
                if (snap == null)
                {
                    Console.WriteLine("NONE");
                }
                else
                {
                    Console.WriteLine("AVAILABLE\t{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}",
                        snap.FromVersion ?? String.Empty,
                        snap.FromId ?? String.Empty,
                        snap.ToVersion ?? String.Empty,
                        snap.ToId ?? String.Empty,
                        snap.TotalAffectedCount,
                        snap.OverwrittenFiles.Count,
                        snap.DeletedFiles.Count,
                        snap.CreatedFiles.Count,
                        snap.CreatedUtc ?? String.Empty);
                }
                HotfixSkipRecord skip = LauncherService.ReadHotfixSkip(gameRoot);
                if (skip != null)
                {
                    Console.WriteLine("SKIP\t{0}\t{1}\t{2}\t{3}\t{4}",
                        skip.SkippedVersion ?? String.Empty,
                        skip.SkippedId ?? String.Empty,
                        skip.RolledBackToVersion ?? String.Empty,
                        skip.RolledBackToId ?? String.Empty,
                        skip.RolledBackUtc ?? String.Empty);
                }
                return 0;
            }
            if (args.Length == 2 && cmd == "--rollback-hotfix")
            {
                string gameRoot = ResolveCliGameRoot(args[1]);
                HotfixRollbackResult res = LauncherService.RollbackLastHotfix(gameRoot, token, (msg, done, total) =>
                {
                    Console.Error.WriteLine("{0}\t{1}\t{2}", done, total, msg);
                });
                Console.WriteLine("HOTFIX_ROLLED_BACK\t{0}\t{1}\t{2}\t{3}\t{4}",
                    res.FromVersion ?? String.Empty,
                    res.FromId ?? String.Empty,
                    res.ToVersion ?? String.Empty,
                    res.ToId ?? String.Empty,
                    res.TotalTouchedCount);
                return 0;
            }
            if (args.Length == 2 && cmd == "--inspect")
            {
                Console.WriteLine(LocalGame.Inspect(args[1]));
                return 0;
            }
            if (args.Length == 2 && cmd == "--inspect-fast")
            {
                Console.WriteLine(LocalGame.InspectFast(args[1]));
                return 0;
            }
            if (args.Length == 2 && cmd == "--has-local-host")
            {
                Console.WriteLine(LocalGame.HasLocalListenHost(args[1]) ? "true" : "false");
                return 0;
            }
            if (args.Length == 2 && cmd == "--current-game")
            {
                string path = LauncherService.Playable(args[1], null);
                if (path == null) throw new InvalidOperationException("此目录还没有可玩的托管版本。");
                Console.WriteLine(path);
                return 0;
            }
            if (cmd == "--launch-plan" && args.Length >= 3)
            {
                int port = Int32.Parse(args[2], CultureInfo.InvariantCulture);
                string reqText = "schinese", reqVoice = "english", platformConfig = null, serverId = null, customArgs = null;
                bool explicitLang = false;
                bool soloLocal = false;
                bool onlineMenu = false;
                for (int i = 3; i < args.Length; i++)
                {
                    if (args[i] == "--solo-local") { soloLocal = true; continue; }
                    if (args[i] == "--online-menu") { onlineMenu = true; continue; }
                    if (i + 1 >= args.Length) throw new ArgumentException("缺少选项值：" + args[i]);
                    if (args[i] == "--text-lang") { reqText = args[++i]; explicitLang = true; }
                    else if (args[i] == "--voice-lang") { reqVoice = args[++i]; explicitLang = true; }
                    else if (args[i] == "--platform-config") platformConfig = args[++i];
                    else if (args[i] == "--server") serverId = args[++i];
                    else if (args[i] == "--custom-args") customArgs = args[++i];
                    else throw new ArgumentException("未知启动选项：" + args[i]);
                }
                string textLang = reqText, voiceLang = reqVoice;
                if (explicitLang)
                    AddonManager.ResolveLaunchLanguages(args[1], reqText, reqVoice, out textLang, out voiceLang);
                ProcessStartInfo plan;
                if (onlineMenu)
                {
                    plan = LocalGame.OnlineMenuLaunchPlan(args[1], textLang, voiceLang, customArgs);
                }
                else if (soloLocal)
                {
                    plan = LocalGame.SoloLocalLaunchPlan(args[1], textLang, voiceLang, customArgs);
                }
                else if (!String.IsNullOrWhiteSpace(platformConfig))
                {
                    var cfg = R5M.Platform.PlatformConfig.LoadFromFile(platformConfig);
                    var client = new R5M.Platform.R5mConnectionClient(cfg);
                    var receipt = client.BuildValidatedPlan(serverId, new R5M.Platform.ClientIdentityContext());
                    plan = LocalGame.LaunchPlan(args[1], receipt.SelectedGamePort, textLang, voiceLang, customArgs);
                }
                else
                {
                    plan = (explicitLang || !String.IsNullOrEmpty(customArgs))
                        ? LocalGame.LaunchPlan(args[1], port, textLang, voiceLang, customArgs)
                        : LocalGame.LaunchPlan(args[1], port);
                }
                Console.WriteLine(plan.FileName);
                Console.WriteLine(plan.Arguments);
                return 0;
            }
            if (cmd == "--list-addons" && (args.Length == 2 || args.Length == 3))
            {
                var addons = LauncherService.LoadAddons(args[1], token);
                var installed = new Dictionary<string, InstalledAddonReceipt>(StringComparer.OrdinalIgnoreCase);
                if (args.Length == 3)
                {
                    foreach (var rec in AddonManager.ListInstalled(args[2]))
                        installed[rec.id] = rec;
                }
                foreach (var a in addons)
                {
                    long bytes = 0;
                    foreach (var f in a.Files) bytes = checked(bytes + f.Size);
                    InstalledAddonReceipt rec;
                    string state = installed.TryGetValue(a.Id, out rec) ? "installed:" + rec.version
                        : (a.Available ? "available" : "unavailable");
                    Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}",
                        a.Id, a.Kind, a.Language, a.Version, state, bytes, a.Note);
                }
                return 0;
            }
            if (cmd == "--install-addon" && args.Length == 4)
            {
                var elapsed = Stopwatch.StartNew();
                Action<string, long, long> progress = (file, done, total) => {
                    if (elapsed.ElapsedMilliseconds >= 2000 || (total > 0 && done == total))
                    {
                        Console.Error.WriteLine("{0}\t{1}\t{2}", done, total, file);
                        elapsed.Restart();
                    }
                };
                var rec = LauncherService.InstallAddon(args[3], args[1], args[2], token, progress);
                Console.WriteLine("INSTALLED_ADDON\t{0}\t{1}\t{2}", rec.id, rec.version, rec.files.Count);
                return 0;
            }
            if (cmd == "--remove-addon" && args.Length == 3)
            {
                LauncherService.RemoveAddon(args[2], args[1], token);
                Console.WriteLine("REMOVED_ADDON\t{0}", args[1]);
                return 0;
            }
            if (cmd == "--list-voicepacks" && (args.Length == 2 || args.Length == 3))
            {
                VoicePackManifest mf = LauncherService.FetchVoicePacks(args[1], token);
                if (mf == null || mf.Packs == null) { Console.WriteLine("NONE"); return 0; }
                string gameRoot = args.Length == 3 ? args[2] : null;
                foreach (VoicePackSpec p in mf.Packs)
                {
                    VoicePackStatus st = VoicePackManager.InspectStatus(gameRoot, p);
                    string state = st.State == VoicePackInstallState.Installed ? ("installed:" + st.Receipt.version)
                        : (st.State == VoicePackInstallState.BuiltIn ? "builtin" : "available");
                    Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}",
                        p.Id, p.Language, p.Version, state, p.DownloadBytes, p.DiskBytes, p.Name);
                }
                return 0;
            }
            if (cmd == "--install-voicepack" && args.Length == 4)
            {
                var elapsed = Stopwatch.StartNew();
                Action<string, long, long> progress = (msg, done, total) =>
                {
                    if (elapsed.ElapsedMilliseconds >= 2000 || (total > 0 && done == total))
                    {
                        Console.Error.WriteLine("{0}\t{1}\t{2}", done, total, msg);
                        elapsed.Restart();
                    }
                };
                InstalledVoicePackReceipt rec = LauncherService.InstallVoicePack(args[3], args[1], args[2], token, progress);
                Console.WriteLine("INSTALLED_VOICEPACK\t{0}\t{1}\t{2}\t{3}",
                    rec.id, rec.version, rec.files.Count, rec.bank_patch != null ? "bank-patched" : "direct");
                return 0;
            }
            if (cmd == "--verify-voicepack" && args.Length == 3)
            {
                List<string> bad = LauncherService.VerifyVoicePack(args[2], args[1], token);
                if (bad.Count == 0) { Console.WriteLine("VOICEPACK_OK\t{0}", args[1]); return 0; }
                foreach (string b in bad) Console.WriteLine("VOICEPACK_BAD\t{0}\t{1}", args[1], b);
                return 2;
            }
            if (cmd == "--remove-voicepack" && args.Length == 3)
            {
                LauncherService.RemoveVoicePack(args[2], args[1], token);
                Console.WriteLine("REMOVED_VOICEPACK\t{0}", args[1]);
                return 0;
            }
            if (cmd == "--verify-addon" && args.Length == 3)
            {
                var bad = LauncherService.VerifyAddon(args[2], args[1], token);
                foreach (string name in bad) Console.WriteLine(name);
                if (bad.Count != 0) return 2;
                Console.WriteLine("VERIFIED_ADDON\t{0}", args[1]);
                return 0;
            }
            if (args.Length == 3 && cmd == "--catalog")
            {
                var release = LauncherService.Load(args[1], args[2], token);
                long bytes = 0;
                foreach (var file in release.Files) bytes = checked(bytes + file.Size);
                Console.WriteLine("{0}\t{1}\t{2}\t{3}", release.Tier, release.Version, release.Files.Count, bytes);
                return 0;
            }
            if (cmd == "--resolve-game" && args.Length == 2)
            {
                string resolved, edition, detail;
                if (LocalGame.TryResolveGameRoot(args[1], out resolved, out edition, out detail))
                {
                    Console.WriteLine("RESOLVED\t{0}\t{1}", resolved, edition);
                    return 0;
                }
                Console.Error.WriteLine("RESOLVE_FAILED\t{0}", detail ?? "unknown");
                return 2;
            }
            if (cmd == "--optimize-disk" && (args.Length == 2 || args.Length == 4))
            {
                if (args.Length == 2)
                {
                    long freed = LauncherService.OptimizeExistingInstallBestEffort(null, args[1], null, false, true, token);
                    Console.WriteLine("OPTIMIZED_DISK\t{0}", freed);
                    return 0;
                }
                Dictionary<string, string> preflight;
                CatalogSnapshot snap = LauncherService.LoadCatalog(args[1], token, out preflight);
                string play = LauncherService.Playable(args[2], args[3] == "-" ? null : args[3]);
                long bytesFreed = LauncherService.OptimizeExistingInstallBestEffort(args[2], play, snap, true, true, token);
                Console.WriteLine("OPTIMIZED_DISK\t{0}\t{1}", bytesFreed, play ?? "");
                return 0;
            }
            if (cmd == "--upload-logs")
            {
                string explicitGame = null;
                string dryRunZip = null;
                string endpointOverride = null;
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--dry-run")
                    {
                        if (i + 1 >= args.Length) throw new ArgumentException("缺少选项值：--dry-run");
                        dryRunZip = args[++i];
                    }
                    else if (args[i] == "--endpoint")
                    {
                        if (i + 1 >= args.Length) throw new ArgumentException("缺少选项值：--endpoint");
                        endpointOverride = args[++i];
                    }
                    else if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException("未知选项：" + args[i]);
                    }
                    else if (explicitGame == null)
                    {
                        explicitGame = args[i] == "-" ? null : args[i];
                    }
                    else
                    {
                        throw new ArgumentException("多余参数：" + args[i]);
                    }
                }
                LauncherSettings cfg = LauncherSettings.Load();
                LogUploadResult res = LogUploadService.CollectAndUpload(
                    cfg,
                    explicitGame,
                    token,
                    msg => Console.Error.WriteLine(msg),
                    endpointOverride,
                    dryRunZip);
                if (!String.IsNullOrWhiteSpace(dryRunZip))
                {
                    Console.WriteLine("DRY_RUN_LOGS\t{0}\t{1}\t{2}\t{3}",
                        res.LocalArchivePath, res.ZipBytes, res.FileCount, res.Sha256);
                }
                else
                {
                    Console.WriteLine("UPLOADED_LOGS\t{0}\t{1}\t{2}\t{3}\t{4}",
                        res.ReportId, res.RouteLabel, res.ZipBytes, res.FileCount, res.Sha256);
                }
                return 0;
            }
            if ((args.Length == 4 || (args.Length == 6 && args[4] == "--mode")) &&
                (cmd == "--apply" || cmd == "--repair" || cmd == "--verify" || cmd == "--trim-cache"))
            {
                string source = args[1], tier = args[2], root = args[3];
                string dlMode = args.Length == 6 ? args[5] : "auto";
                var release = LauncherService.Load(source, tier, token);
                var elapsed = Stopwatch.StartNew();
                Action<string,long,long> progress = (file, done, total) => {
                    if (elapsed.ElapsedMilliseconds >= 1500 || (total > 0 && done == total))
                    {
                        Console.Error.WriteLine("{0}\t{1}\t{2}", done, total, file);
                        elapsed.Restart();
                    }
                };
                if (cmd == "--trim-cache")
                {
                    long bytes = LauncherService.TrimCache(root, release, token, progress);
                    Console.WriteLine("RELEASED " + bytes.ToString(CultureInfo.InvariantCulture));
                    return 0;
                }
                if (cmd == "--verify")
                {
                    var bad = LauncherService.Verify(root, source, release, token, progress);
                    foreach (string name in bad) Console.WriteLine(name);
                    if (bad.Count != 0) return 2;
                    Console.WriteLine("VERIFIED " + release.Version);
                    return 0;
                }
                string game = cmd == "--repair"
                    ? LauncherService.Repair(root, source, release, token, progress, 4096, dlMode)
                    : LauncherService.Apply(root, source, release, token, progress, 4096, dlMode);
                Console.WriteLine(game ?? InstallStore.ActiveDirectory(root, release));
                return 0;
            }
            Console.Error.WriteLine("R5M Launcher " + LauncherUpdater.CurrentVersion + "\n--catalog SOURCE TIER\n--apply|--verify|--repair|--trim-cache SOURCE TIER ROOT\n--check-hotfix|--apply-hotfix SOURCE GAME [--respect-skip]\n--rollback-status|--rollback-hotfix GAME\n--current-game ROOT\n--inspect GAME\n--launch-plan GAME PORT [--text-lang schinese|english] [--voice-lang english|mandarin]\n--list-addons SOURCE [GAME]\n--install-addon SOURCE ADDON_ID GAME\n--remove-addon ADDON_ID GAME\n--verify-addon ADDON_ID GAME\n--upload-logs [GAME|-] [--dry-run ZIP] [--endpoint URL]");
            return cmd == "--help" && args.Length == 1 ? 0 : 64;
        }

        private static string ResolveCliGameRoot(string pathArg)
        {
            if (String.IsNullOrWhiteSpace(pathArg))
                throw new ArgumentException("游戏目录路径不能为空。");
            string full = Path.GetFullPath(pathArg);
            if (Directory.Exists(Path.Combine(full, ".r5m-hotfix")) ||
                File.Exists(Path.Combine(full, "r5apex_dx12.exe")))
                return full;
            string playable = LauncherService.Playable(full, null);
            return !String.IsNullOrWhiteSpace(playable) ? playable : full;
        }
    }
}
