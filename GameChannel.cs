using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace R5M
{
    internal sealed class TrimmedTransportRequiredException : InvalidOperationException
    {
        internal TrimmedTransportRequiredException() : base("需要重新获取已释放的原生安装载体。") {}
    }

    internal static class GameChannel
    {
        private const string NativeState = "native";
        private const string ActiveName = "active";

        private sealed class Activation
        {
            internal string Attempt, Generation, Directory;
        }

        internal static string Materialize(string root, string archive, CancellationToken token, Action<string> status)
        {
            return Materialize(root, archive, token, status, RunInstaller, repair: false);
        }

        internal static string Repair(string root, string archive, CancellationToken token, Action<string> status)
        {
            return Materialize(root, archive, token, status, RunInstaller, repair: true);
        }

        internal static long TrimCache(string root, Release release, CancellationToken token, Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            string state = InstallStore.ManagedState(root);
            if (state == null) throw new InvalidOperationException("此目录尚无托管原生安装。");
            using (InstallStore.LockManagedState(state, token))
            {
                string archive = InstallStore.ActiveDirectory(Path.GetDirectoryName(state), release);
                Activation active = ReadActivation(state);
                if (archive == null || active == null || active.Generation != KitGeneration(archive))
                    throw new InvalidOperationException("只有已成功实装且仍为当前版本的签名载体可以释放。");
                string edition = LocalGame.ArchiveEdition(archive);
                if (!IsVerifiedEdition(active.Directory, edition))
                    throw new InvalidOperationException("当前游戏无法通过启动检查，不能释放安装载体。");
                return InstallStore.ReleaseTransportCache(archive, release, token, progress);
            }
        }

        internal static List<string> VerifyGame(string root, string archive, CancellationToken token, Action<string, long, long> progress)
        {
            token.ThrowIfCancellationRequested();
            string state = InstallStore.ManagedState(root);
            if (state == null) throw new InvalidOperationException("签名载体尚未安装。");
            string currentKit = RequireCurrentKit(state, archive);
            Activation active = ReadActivation(state);
            if (active == null) throw new InvalidOperationException("签名载体已下载，游戏尚未实装。");
            if (active.Generation != KitGeneration(currentKit))
                throw new InvalidOperationException("当前可玩游戏来自旧版或另一档位。请先完成当前载体的原生安装。");
            List<string> damaged = LocalGame.VerifyInstalled(active.Directory, currentKit, token, progress);
            token.ThrowIfCancellationRequested();
            RequireCurrentKit(state, currentKit);
            Activation final = ReadActivation(state);
            if (final == null || final.Attempt != active.Attempt)
                throw new InvalidOperationException("校验期间可玩版本已切换，请重试。");
            return damaged;
        }

#if R5M_TEST
        internal static string MaterializeTest(string root, string archive, CancellationToken token, Action<string> status,
            Func<ProcessStartInfo, ProcessStartInfo> substitute, bool repair = false)
        {
            return Materialize(root, archive, token, status,
                (plan, log, cancel, progress) => RunInstaller(substitute(plan), log, cancel, progress), repair);
        }
#endif

        internal static string Current(string root)
        {
            string state = InstallStore.ManagedState(root);
            Activation active = state == null ? null : ReadActivation(state);
            return active == null ? null : active.Directory;
        }

        private static Activation ReadActivation(string state)
        {
            string native = Path.Combine(state, NativeState);
            if (!InstallStore.DirectoryPresent(native)) return null;
            string attempt = InstallStore.ReadRecord(Path.Combine(native, ActiveName));
            if (!IsAttempt(attempt)) return null;
            string installs = Path.Combine(native, "installs"), receipts = Path.Combine(native, "receipts");
            if (!InstallStore.DirectoryPresent(installs) || !InstallStore.DirectoryPresent(receipts)) return null;
            string receipt = InstallStore.ReadRecord(Path.Combine(receipts, attempt));
            string destination = Path.Combine(installs, attempt);
            if (!InstallStore.IsGenerationName(receipt) || !InstallStore.DirectoryPresent(destination)) return null;
            return new Activation { Attempt = attempt, Generation = receipt, Directory = destination };
        }

        private static string Materialize(string root, string archive, CancellationToken token, Action<string> status,
            Action<ProcessStartInfo, string, CancellationToken, Action<string>> install, bool repair)
        {
            token.ThrowIfCancellationRequested();
            string state = InstallStore.ManagedState(root);
            if (state == null) throw new InvalidOperationException("需要先完成签名载体安装。");
            using (InstallStore.LockManagedState(state, token))
            {
                string currentKit = RequireCurrentKit(state, archive);
                string generation = KitGeneration(currentKit);
                string edition = LocalGame.ArchiveEdition(currentKit);
                string damagedAttempt = null;
                if (repair)
                {
                    Activation active = ReadActivation(state);
                    if (active != null && active.Generation == generation)
                    {
                        Report(status, "校验当前游戏文件：" + edition);
                        long lastReported = 0;
                        List<string> damaged = LocalGame.VerifyInstalled(active.Directory, currentKit, token,
                            (path, bytes, total) =>
                            {
                                if (bytes < total && bytes - lastReported < 128L * 1024 * 1024) return;
                                lastReported = bytes;
                                Report(status, "校验游戏文件 " + bytes.ToString(CultureInfo.InvariantCulture) + "/" +
                                    total.ToString(CultureInfo.InvariantCulture) + " B  " + path);
                            }, stopAfterFirst: true);
                        token.ThrowIfCancellationRequested();
                        if (damaged.Count == 0) return active.Directory;
                        damagedAttempt = active.Attempt;
                        Report(status, "检测到需要修复的文件：" + damaged[0]);
                    }
                }

                string native = InstallStore.EnsureDirectory(Path.Combine(state, NativeState));
                string installs = InstallStore.EnsureDirectory(Path.Combine(native, "installs"));
                string plans = InstallStore.EnsureDirectory(Path.Combine(native, "plans"));
                string receipts = InstallStore.EnsureDirectory(Path.Combine(native, "receipts"));
                int dash = generation.IndexOf('-');
                string selection = Path.Combine(plans, dash >= 0 ? generation.Substring(dash + 1) : generation);
                string attempt = InstallStore.ReadRecord(selection);
                string prior = InstallStore.ReadRecord(Path.Combine(native, ActiveName));
                if (IsAttempt(attempt) && attempt != damagedAttempt)
                {
                    string existing = Path.Combine(installs, attempt);
                    string receipt = Path.Combine(receipts, attempt);
                    if (InstallStore.FilePresent(receipt) || attempt == prior)
                    {
                        if (InstallStore.ReadRecord(receipt) == generation && IsVerifiedEdition(existing, edition))
                        {
                            if (!repair || LocalGame.VerifyInstalled(existing, currentKit, token, null, stopAfterFirst: true).Count == 0)
                                return Activate(native, attempt, existing, token);
                        }
                        // An attempt with a receipt could have been launched before.
                        // Preserve that directory if the player changed its contents.
                        attempt = null;
                    }
                }
                else
                {
                    attempt = null;
                }

                if (InstallStore.ReleasedTransportRequired(currentKit))
                    throw new TrimmedTransportRequiredException();

                string destination;
                if (attempt == null)
                {
                    attempt = Guid.NewGuid().ToString("N");
                    destination = Path.Combine(installs, attempt);
                    if (InstallStore.DirectoryPresent(destination))
                        throw new IOException("原生安装槽已存在，请重试。");
                    InstallStore.WriteRecord(selection, attempt, true);
                }
                else
                {
                    destination = Path.Combine(installs, attempt);
                }

                token.ThrowIfCancellationRequested();
                Report(status, "验证原生安装计划：" + edition);
                ProcessStartInfo plan = LocalGame.ManagedInstallPlan(currentKit, destination, state);
                string logs = InstallStore.EnsureDirectory(Path.Combine(native, "logs"));
                string log = Path.Combine(logs, attempt + "-" + Guid.NewGuid().ToString("N") + ".log");
                install(plan, log, token, status);

                // Write the receipt before checking cancellation so an installer
                // that has finished can be recovered without invoking it again.
                if (LocalGame.Inspect(destination) != edition)
                    throw new InvalidDataException("原生安装结束，但实装版本与签名载体不匹配。");
                LocalGame.EnsureMaterializedMaps(destination);
                InstallStore.WriteRecord(Path.Combine(receipts, attempt), generation, false);
                return Activate(native, attempt, destination, token);
            }
        }

        private static string RequireCurrentKit(string state, string archive)
        {
            string current = InstallStore.ActiveDirectory(Path.GetDirectoryName(state));
            if (current == null) throw new InvalidOperationException("签名载体尚未安装。");
            if (archive == null || !String.Equals(current, archive.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("签名载体已切换，请使用当前已验证的载体重试。");
            return current;
        }

        private static string KitGeneration(string archive)
        {
            return Path.GetFileName(Path.GetDirectoryName(archive));
        }

        private static string Activate(string native, string attempt, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string pointer = Path.Combine(native, ActiveName);
            if (InstallStore.ReadRecord(pointer) != attempt)
                InstallStore.WriteRecord(pointer, attempt, true);
            return destination;
        }

        private static bool IsVerifiedEdition(string path, string edition)
        {
            try { return LocalGame.Inspect(path) == edition; }
            catch (InvalidOperationException) { return false; }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        private static bool IsAttempt(string attempt)
        {
            Guid parsed;
            return Guid.TryParseExact(attempt, "N", out parsed) && attempt == parsed.ToString("N");
        }

        private static void RunInstaller(ProcessStartInfo plan, string log, CancellationToken token, Action<string> status)
        {
            plan.UseShellExecute = false;
            plan.RedirectStandardOutput = true;
            plan.RedirectStandardError = true;
            plan.StandardOutputEncoding = Encoding.UTF8;
            plan.StandardErrorEncoding = Encoding.UTF8;
            var pending = new ConcurrentQueue<string>();
            using (var process = new Process { StartInfo = plan })
            using (var transcript = new StreamWriter(new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)))
            {
                string lastError = null;
                process.OutputDataReceived += (sender, args) =>
                {
                    if (args.Data != null) pending.Enqueue("stdout  " + args.Data);
                };
                process.ErrorDataReceived += (sender, args) =>
                {
                    if (args.Data != null) pending.Enqueue("stderr  " + args.Data);
                };
                Action drain = () =>
                {
                    string line;
                    while (pending.TryDequeue(out line))
                    {
                        if (line.StartsWith("stderr  ", StringComparison.Ordinal))
                            lastError = line.Substring(8);
                        transcript.WriteLine(line);
                        Report(status, line);
                    }
                    transcript.Flush();
                };
                token.ThrowIfCancellationRequested();
                if (!process.Start()) throw new InvalidOperationException("无法启动已验证的原生安装器。");
                try
                {
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    while (!process.WaitForExit(100))
                    {
                        token.ThrowIfCancellationRequested();
                        drain();
                    }
                    process.WaitForExit(); // Also drains the asynchronous pipe readers.
                    drain();
                    string exit = process.ExitCode.ToString(CultureInfo.InvariantCulture);
                    transcript.WriteLine("exit    " + exit);
                    transcript.Flush();
                    Report(status, "原生安装器退出码 " + exit);
                    if (process.ExitCode != 0)
                        throw new IOException("原生安装未完成（退出码 " + exit + "）。" +
                            (lastError == null ? "" : " " + lastError) + " 日志：" + log);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try { process.Kill(); }
                        catch (InvalidOperationException) { if (!process.HasExited) throw; }
                        process.WaitForExit();
                        string line;
                        while (pending.TryDequeue(out line))
                            transcript.WriteLine(line);
                        transcript.WriteLine("interrupted    " + process.ExitCode.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
        }

        private static void Report(Action<string> status, string message)
        {
            if (status != null) status(message);
        }
    }
}
