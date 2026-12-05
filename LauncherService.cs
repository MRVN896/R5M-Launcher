using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace R5M
{
    internal sealed class LauncherSettings
    {
        public string Source { get; set; }
        public string Root { get; set; }
        public string Game { get; set; }
        public string Tier { get; set; }
        public int Port { get; set; }
        public string TextLanguage { get; set; }
        public string VoiceLanguage { get; set; }
        public string CustomLaunchArgs { get; set; }
        public bool SeedAfterDownload { get; set; }
        public int SeedUploadLimitKBps { get; set; }
        public string DownloadMode { get; set; }

        private static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string FilePath = ResolveSettingsPath();

        internal static string DataDirectory()
        {
            return Path.GetDirectoryName(FilePath);
        }

        private static string ResolveSettingsPath()
        {
            string overrideDir = Environment.GetEnvironmentVariable("R5M_LAUNCHER_SETTINGS_DIR");
            if (!String.IsNullOrWhiteSpace(overrideDir))
            {
                string trimmed = overrideDir.Trim();
                if (trimmed.Length >= 4 && ((trimmed[0] >= 'A' && trimmed[0] <= 'Z') || (trimmed[0] >= 'a' && trimmed[0] <= 'z')) &&
                    trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
                    return Path.Combine(Path.GetFullPath(trimmed), "settings.json");
            }
            return Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "R5M", "Launcher", "settings.json");
        }

        private static string ResolveDefaultSource()
        {
            string envUrl = Environment.GetEnvironmentVariable("R5M_CHANNEL_URL");
            if (!String.IsNullOrWhiteSpace(envUrl))
                return envUrl.Trim();
            try
            {
                using (Stream raw = Assembly.GetExecutingAssembly().GetManifestResourceStream("R5M.DefaultSource"))
                {
                    if (raw != null)
                    {
                        using (var reader = new StreamReader(raw, Encoding.UTF8))
                        {
                            string embedded = reader.ReadToEnd().Trim();
                            if (!String.IsNullOrWhiteSpace(embedded))
                                return embedded;
                        }
                    }
                }
            }
            catch (Exception) { }
            return "https://r5mrvn.com/channel/v1/catalog.json";
        }

        public static LauncherSettings Load()
        {
            var result = new LauncherSettings {
                Source = ResolveDefaultSource(),
                Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "R5M", "Game"),
                Game = "", Tier = "small", Port = 39671, TextLanguage = "schinese", VoiceLanguage = "english",
                CustomLaunchArgs = "",
                SeedAfterDownload = false, SeedUploadLimitKBps = 4096, DownloadMode = "auto"
            };
            ApplyPreferences(result, Path.Combine(Home, "launcher.defaults.json"));
            ApplyPreferences(result, FilePath);
            return result;
        }

        private static void ApplyPreferences(LauncherSettings result, string file)
        {
            if (!File.Exists(file)) return;
            try
            {
                if (new FileInfo(file).Length > 32768 || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return;
                string rawText = File.ReadAllText(file, Encoding.UTF8);
                var ser = new JavaScriptSerializer { MaxJsonLength = 32768 };
                var data = ser.Deserialize<LauncherSettings>(rawText);
                var rawMap = ser.DeserializeObject(rawText) as IDictionary<string, object>;
                if (data == null) return;
                if (!String.IsNullOrWhiteSpace(data.Source)
                    && !(data.Source.EndsWith("local-channel\\catalog.json", StringComparison.OrdinalIgnoreCase) && !File.Exists(data.Source))
                    && !data.Source.Trim().EndsWith("/channel/p2p-test/catalog.json", StringComparison.OrdinalIgnoreCase))
                    result.Source = data.Source;
                if (!String.IsNullOrWhiteSpace(data.Root)) result.Root = data.Root;
                if (data.Game != null) result.Game = data.Game;
                if (data.Tier == "small" || data.Tier == "standard" || data.Tier == "full" || data.Tier == "c2" || data.Tier == "lite") result.Tier = data.Tier;
                if (data.Port >= 1 && data.Port <= 65535) result.Port = data.Port;
                if (data.TextLanguage == "schinese" || data.TextLanguage == "english") result.TextLanguage = data.TextLanguage;
                if (data.VoiceLanguage == "english" || data.VoiceLanguage == "mandarin") result.VoiceLanguage = data.VoiceLanguage;
                if (data.CustomLaunchArgs != null) result.CustomLaunchArgs = SanitizeCustomLaunchArgs(data.CustomLaunchArgs, false);
                if (rawMap != null && rawMap.ContainsKey("SeedAfterDownload")) result.SeedAfterDownload = data.SeedAfterDownload;
                if (rawMap != null && rawMap.ContainsKey("SeedUploadLimitKBps") && data.SeedUploadLimitKBps >= 0 && data.SeedUploadLimitKBps <= 102400)
                    result.SeedUploadLimitKBps = data.SeedUploadLimitKBps;
                if (data.DownloadMode == "auto" || data.DownloadMode == "http" || data.DownloadMode == "p2p")
                    result.DownloadMode = data.DownloadMode;
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
            catch (ArgumentException) {}
            catch (InvalidOperationException) {}
        }

        public const int MaxCustomLaunchArgsLength = 1024;

        private static bool TryNormalizeCustomLaunchArgChar(char c, out char normalized)
        {
            switch (c)
            {
                case '\r':
                case '\n':
                case '\t':
                case '\u00A0':
                case '\u3000':
                    normalized = ' ';
                    return true;
                case '\u201C':
                case '\u201D':
                case '\u201E':
                case '\u201F':
                case '\uFF02':
                    normalized = '"';
                    return true;
                case '\u2018':
                case '\u2019':
                case '\u201A':
                case '\u201B':
                case '\uFF07':
                    normalized = '\'';
                    return true;
                case '\u200B':
                case '\u200C':
                case '\u200D':
                case '\uFEFF':
                    normalized = '\0';
                    return false;
            }
            if (c >= '\uFF01' && c <= '\uFF5E')
            {
                normalized = (char)(c - 0xFEE0);
                return true;
            }
            if (Char.IsControl(c))
            {
                normalized = '\0';
                return false;
            }
            normalized = c;
            return true;
        }

        internal static string SanitizeCustomLaunchArgs(string raw, bool strict)
        {
            if (String.IsNullOrWhiteSpace(raw)) return String.Empty;
            var sb = new StringBuilder(raw.Length);
            bool lastSpace = false;
            int quoteCount = 0;
            char? firstNonAscii = null;
            for (int i = 0; i < raw.Length; i++)
            {
                char c;
                if (!TryNormalizeCustomLaunchArgChar(raw[i], out c)) continue;
                if (c > '\u007F')
                {
                    if (!firstNonAscii.HasValue) firstNonAscii = c;
                    c = ' ';
                }
                if (c == '"') quoteCount++;
                if (c == ' ')
                {
                    if (sb.Length == 0 || lastSpace) continue;
                    lastSpace = true;
                    sb.Append(' ');
                }
                else
                {
                    lastSpace = false;
                    sb.Append(c);
                }
            }
            if (strict && firstNonAscii.HasValue)
                throw new ArgumentException("自定义启动项仅支持英文字符、数字和常见半角符号，请检查并移除多余字符：" + firstNonAscii.Value);
            string clean = sb.ToString().Trim();
            if (clean.Length > MaxCustomLaunchArgsLength)
            {
                if (strict)
                    throw new ArgumentException("自定义启动项过长（最多 1024 个字符）。");
                clean = clean.Substring(0, MaxCustomLaunchArgsLength).TrimEnd();
            }
            if (strict && (quoteCount % 2) != 0)
                throw new ArgumentException("自定义启动项中包含未闭合的双引号，请检查后再保存。");
            return clean;
        }

        public void Save()
        {
            var dir = Path.GetDirectoryName(FilePath);
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] data = new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(this));
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(data, 0, data.Length);
                    f.Flush(true);
                }
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    internal static class LauncherService
    {
        private static readonly object DiskOptLock = new object();
        private static readonly Regex UrlSensitiveRx = new Regex(
            @"(https?://)([^/\s@]+@)?([^\s?#]+)(\?[^\s#]*)?(#[^\s]*)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string ReadPublicKey()
        {
            using (Stream raw = Assembly.GetExecutingAssembly().GetManifestResourceStream("R5M.UpdatePublicKey"))
            {
                if (raw == null) throw new InvalidDataException("启动器缺少更新签名公钥。");
                using (var r = new StreamReader(raw, Encoding.UTF8))
                    return r.ReadToEnd();
            }
        }

        internal static LauncherUpdateSpec CheckLauncherUpdate(string source, CancellationToken token)
        {
            return LauncherUpdater.Check(source, ReadPublicKey(), token);
        }

        internal static void ApplyLauncherSelfUpdate(string source, LauncherUpdateSpec spec, CancellationToken token,
            Action<string, long, long> progress)
        {
            LauncherUpdater.DownloadAndRestart(source, spec, token, progress);
        }

        internal static GameHotfixManifest FetchGameHotfix(string source, CancellationToken token)
        {
            return GameHotfix.FetchManifest(source, ReadPublicKey(), token);
        }

        internal static GameHotfixPlan PlanGameHotfix(string gameRoot, GameHotfixManifest manifest, CancellationToken token)
        {
            return GameHotfix.Plan(gameRoot, manifest, token);
        }

        internal static int ApplyGameHotfix(string gameRoot, string source, GameHotfixManifest manifest,
            CancellationToken token, Action<string, long, long> progress)
        {
            return GameHotfix.Apply(gameRoot, source, manifest, token, progress);
        }

        internal static HotfixRollbackSnapshot InspectHotfixRollback(string gameRoot)
        {
            return GameHotfix.TryInspectRollbackSnapshot(gameRoot);
        }

        internal static HotfixSkipRecord ReadHotfixSkip(string gameRoot)
        {
            return GameHotfix.TryReadSkipRecord(gameRoot);
        }

        internal static void ClearHotfixSkip(string gameRoot)
        {
            GameHotfix.ClearSkipMarker(gameRoot);
        }

        internal static HotfixRollbackResult RollbackLastHotfix(string gameRoot, CancellationToken token,
            Action<string, long, long> progress)
        {
            return GameHotfix.RollbackLast(gameRoot, token, progress);
        }

        internal static string PublicKeySha256()
        {
            using (Stream raw = Assembly.GetExecutingAssembly().GetManifestResourceStream("R5M.UpdatePublicKey"))
            {
                if (raw == null) return String.Empty;
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "").ToUpperInvariant();
            }
        }

        internal static string SanitizeForDisplay(string text)
        {
            if (String.IsNullOrEmpty(text)) return text;
            return UrlSensitiveRx.Replace(text, delegate(Match m)
            {
                string scheme = m.Groups[1].Value;
                string hostPath = m.Groups[3].Value;
                bool hadQuery = m.Groups[4].Success && m.Groups[4].Length > 0;
                return scheme + hostPath + (hadQuery ? "?[已隐藏参数]" : String.Empty);
            });
        }

        internal static CatalogSnapshot LoadCatalog(string source, CancellationToken token, out Dictionary<string, string> preflightErrors)
        {
            CatalogSnapshot snap = Feed.LoadCatalog(source, ReadPublicKey(), token);
            preflightErrors = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Release> entry in snap.Releases)
            {
                try { LocalGame.PreflightRelease(entry.Value); }
                catch (Exception ex) { preflightErrors[entry.Key] = ex.Message; }
            }
            return snap;
        }

        internal static InstallProgressSnapshot InspectSelection(string root, Release release)
        {
            return InstallStore.InspectProgress(root, release);
        }

        internal static Release Load(string source, string tier, CancellationToken token)
        {
            Release release = Feed.Load(source, ReadPublicKey(), tier, token);
            LocalGame.PreflightRelease(release);
            return release;
        }

        internal static List<AddonSpec> LoadAddons(string source, CancellationToken token)
        {
            return Feed.LoadAddons(source, ReadPublicKey(), token);
        }

        internal static InstalledAddonReceipt InstallAddon(string gameRoot, string source, string addonId,
            CancellationToken token, Action<string, long, long> progress)
        {
            List<AddonSpec> addons = LoadAddons(source, token);
            AddonSpec selected = addons.Find(item => String.Equals(item.Id, addonId, StringComparison.OrdinalIgnoreCase));
            if (selected == null)
                throw new InvalidDataException("当前签名目录源中未找到扩展包：" + addonId);
            return AddonManager.Install(gameRoot, source, selected, token, progress);
        }

        internal static void RemoveAddon(string gameRoot, string addonId, CancellationToken token)
        {
            AddonManager.Remove(gameRoot, addonId, token);
        }

        internal static List<string> VerifyAddon(string gameRoot, string addonId, CancellationToken token)
        {
            return AddonManager.Verify(gameRoot, addonId, token);
        }

        internal static VoicePackManifest FetchVoicePacks(string source, CancellationToken token)
        {
            return VoicePackManager.FetchManifest(source, ReadPublicKey(), token);
        }

        internal static InstalledVoicePackReceipt InstallVoicePack(string gameRoot, string source, string packId,
            CancellationToken token, Action<string, long, long> progress)
        {
            VoicePackManifest mf = FetchVoicePacks(source, token);
            if (mf == null || mf.Packs == null)
                throw new InvalidDataException("当前更新通道未提供已签名的语音包清单（voicepacks.json）。");
            VoicePackSpec selected = mf.Packs.Find(item => String.Equals(item.Id, packId, StringComparison.OrdinalIgnoreCase));
            if (selected == null)
                throw new InvalidDataException("当前签名语音包清单中未找到：" + packId);
            return VoicePackManager.Install(gameRoot, source, selected, token, progress);
        }

        internal static void RemoveVoicePack(string gameRoot, string packId, CancellationToken token)
        {
            VoicePackManager.Remove(gameRoot, packId, token);
        }

        internal static List<string> VerifyVoicePack(string gameRoot, string packId, CancellationToken token)
        {
            return VoicePackManager.Verify(gameRoot, packId, token);
        }

        internal static string Apply(string root, string source, Release release, CancellationToken token,
            Action<string,long,long> progress, int p2pUploadLimitKBps = 4096, string downloadMode = "auto")
        {
            return Install(root, source, release, token, progress, false, p2pUploadLimitKBps, downloadMode);
        }

        internal static string Repair(string root, string source, Release release, CancellationToken token,
            Action<string,long,long> progress, int p2pUploadLimitKBps = 4096, string downloadMode = "auto")
        {
            return Install(root, source, release, token, progress, true, p2pUploadLimitKBps, downloadMode);
        }

        private static string Install(string root, string source, Release release, CancellationToken token,
            Action<string,long,long> progress, bool repair, int p2pUploadLimitKBps, string downloadMode)
        {
            bool native = LocalGame.HasNativeInstaller(release);
            InstallStore.Apply(root, source, release, token, progress, allowReleasedCache: native, p2pUploadLimitKBps: p2pUploadLimitKBps, downloadMode: downloadMode);
            if (!native) return null;
            string archive = InstallStore.ActiveDirectory(root, release);
            Action<string> report = (line) => { if (progress != null) progress(line, -1, -1); };
            try
            {
                string installedPath = repair ? GameChannel.Repair(root, archive, token, report)
                                              : GameChannel.Materialize(root, archive, token, report);
                if (!String.IsNullOrEmpty(installedPath))
                {
                    GameHotfix.PruneDiskBloatBestEffort(installedPath);
                    GameHotfix.EnsureRetroLzxBestEffort(installedPath, token);
                    if (!repair)
                    {
                        try
                        {
                            report("正在自动释放已解压的离线安装缓存…");
                            GameChannel.TrimCache(root, release, token, null);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { }
                    }
                }
                return installedPath;
            }
            catch (TrimmedTransportRequiredException)
            {
                report("重新获取已释放的安装载体。保留现有游戏目录。");
                InstallStore.Apply(root, source, release, token, progress, allowReleasedCache: false, p2pUploadLimitKBps: p2pUploadLimitKBps, downloadMode: downloadMode);
                archive = InstallStore.ActiveDirectory(root, release);
                string recoveredPath = repair ? GameChannel.Repair(root, archive, token, report)
                                              : GameChannel.Materialize(root, archive, token, report);
                if (!String.IsNullOrEmpty(recoveredPath))
                {
                    GameHotfix.PruneDiskBloatBestEffort(recoveredPath);
                    GameHotfix.EnsureRetroLzxBestEffort(recoveredPath, token);
                }
                return recoveredPath;
            }
        }

        internal static long OptimizeExistingInstallBestEffort(string managedRoot, string gameRoot, CatalogSnapshot catalog,
            bool allowTrimCache, bool pruneStaging, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return 0;
            bool lockTaken = false;
            try
            {
                Monitor.TryEnter(DiskOptLock, 0, ref lockTaken);
                if (!lockTaken) return 0;
                if (token.IsCancellationRequested || GameHotfix.IsGameRunningInRootSafe(gameRoot)) return 0;

                long freedBytes = 0;

                // 1. Auto-trim leftover v2 transport .xz cache (-7.32 GB) for existing installs when SeedAfterDownload == false
                if (allowTrimCache && catalog != null && catalog.Releases != null && !String.IsNullOrWhiteSpace(managedRoot))
                {
                    try
                    {
                        string currentManaged = GameChannel.Current(managedRoot);
                        if (!String.IsNullOrEmpty(currentManaged) &&
                            String.Equals(Path.GetFullPath(currentManaged).TrimEnd('\\'),
                                Path.GetFullPath(gameRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (Release rel in catalog.Releases.Values)
                            {
                                if (token.IsCancellationRequested || GameHotfix.IsGameRunningInRootSafe(gameRoot)) break;
                                if (rel == null || !LocalGame.HasNativeInstaller(rel)) continue;
                                try
                                {
                                    if (InstallStore.ActiveDirectory(managedRoot, rel) == null) continue;
                                    long r = GameChannel.TrimCache(managedRoot, rel, token, null);
                                    if (r > 0) freedBytes += r;
                                    break;
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception) { }
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { }
                }

                if (token.IsCancellationRequested || GameHotfix.IsGameRunningInRootSafe(gameRoot)) return freedBytes;

                // 2. Prune crash .dmp (>1), orphaned sibling installs, obsolete versions, and stale staging/backup dirs
                GameHotfix.PruneDiskBloatBestEffort(gameRoot);
                GameHotfix.CleanupStaleStagingBestEffort(gameRoot, pruneStaging);

                if (token.IsCancellationRequested || GameHotfix.IsGameRunningInRootSafe(gameRoot)) return freedBytes;

                // 3. Materialize any remaining placeholders and delete duplicate 1.93 GB range-allmaps.bin (Fix 4)
                LocalGame.EnsureMaterializedMaps(gameRoot);

                if (token.IsCancellationRequested || GameHotfix.IsGameRunningInRootSafe(gameRoot)) return freedBytes;

                // 4. One-time retro WOF LZX compression on existing uncompressed high-gain files
                GameHotfix.EnsureRetroLzxBestEffort(gameRoot, token);
                return freedBytes;
            }
            catch (Exception)
            {
                return 0;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(DiskOptLock);
            }
        }

        internal static long TrimCache(string root, Release release, CancellationToken token, Action<string,long,long> progress)
        {
            if (!LocalGame.HasNativeInstaller(release)) throw new InvalidOperationException("此发行没有可释放的原生安装载体。");
            token.ThrowIfCancellationRequested();
            Feed.RequireRecoverySource(release, root);
            return GameChannel.TrimCache(root, release, token, progress);
        }

        internal static List<string> Verify(string root, string source, Release release, CancellationToken token,
            Action<string,long,long> progress)
        {
            string archive;
            var bad = InstallStore.Verify(root, release, token, progress, out archive);
            if (bad.Count == 0 && LocalGame.HasNativeInstaller(release))
                bad.AddRange(GameChannel.VerifyGame(root, archive, token, progress));
            return bad;
        }

        internal static string Playable(string root, string linkedGame)
        {
            if (!String.IsNullOrWhiteSpace(linkedGame))
            {
                string norm = Path.GetFullPath(linkedGame);
                if (File.Exists(Path.Combine(norm, "r5apex_dx12.exe")))
                    return norm;
                string resolved, ed, detail;
                if (LocalGame.TryResolveGameRoot(norm, out resolved, out ed, out detail))
                    return resolved;
                return norm;
            }
            if (String.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
            string current = GameChannel.Current(root);
            if (current != null) return current;
            string installsDir = Path.Combine(root, ".r5m-managed", "native", "installs");
            if (Directory.Exists(installsDir))
            {
                try
                {
                    foreach (string sub in Directory.GetDirectories(installsDir))
                    {
                        if (File.Exists(Path.Combine(sub, "r5apex_dx12.exe")))
                            return sub;
                    }
                }
                catch (Exception) { }
            }
            string active = InstallStore.ActiveDirectory(root);
            if (active != null && File.Exists(Path.Combine(active, "r5apex_dx12.exe")))
                return active;
            return null;
        }
    }
}
