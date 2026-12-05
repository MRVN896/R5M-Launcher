using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using R5M;

internal static class CacheReleaseProbe
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] CacheFiles =
    {
        "core.bin", "starpak-private-payload.bin", "map-store/range-allmaps.bin", "map-store/range-s31maps.extra"
    };
    private static Release release;
    private static string source, work;
    private static long cacheBytes;

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    private static string Install(string root)
    {
        InstallStore.Apply(root, source, release, None, null);
        string app = InstallStore.ActiveDirectory(root, release);
        if (app == null || !app.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Active generation must stay inside its fixture root.");
        return app;
    }

    private static long Trim(string root, CancellationToken token, Action<string, long, long> progress)
    {
        Feed.RequireRecoverySource(release, root);
        string state = InstallStore.ManagedState(root);
        using (InstallStore.LockManagedState(state, token))
            return InstallStore.ReleaseTransportCache(InstallStore.ActiveDirectory(root, release), release, token, progress);
    }

    private static string CacheJournal(string app, string name)
    {
        return Path.Combine(Path.GetDirectoryName(app), "cache-release", name);
    }

    private static bool MatchesInput(string app, string name)
    {
        string destination = Path.Combine(app, name);
        return File.Exists(destination) && File.ReadAllBytes(destination).SequenceEqual(
            File.ReadAllBytes(Path.Combine(work, "input", name)));
    }

    private static void CheckConcurrentRelease()
    {
        string root = Path.Combine(work, "concurrent");
        string initial = Install(root);
        Check(InstallStore.Verify(root, release, None, null).Count == 0, "initial signed generation verifies");

        using (var parked = new ManualResetEventSlim())
        using (var finish = new ManualResetEventSlim())
        using (var verifyStarted = new ManualResetEventSlim())
        using (var applyStarted = new ManualResetEventSlim())
        {
            var trim = Task.Factory.StartNew(() => Trim(root, None, (label, done, total) =>
            {
                if (!parked.IsSet && File.Exists(CacheJournal(initial, "0.pending")))
                {
                    parked.Set();
                    if (!finish.Wait(10000)) throw new TimeoutException("No release completion signal.");
                }
            }), TaskCreationOptions.LongRunning);
            if (!parked.Wait(10000))
                throw (Exception)trim.Exception ?? new TimeoutException("Cache never reached the parked phase.");
            var verify = Task.Factory.StartNew(() =>
            {
                verifyStarted.Set();
                return InstallStore.Verify(root, release, None, null);
            }, TaskCreationOptions.LongRunning);
            var apply = Task.Factory.StartNew(() =>
            {
                applyStarted.Set();
                InstallStore.Apply(root, source, release, None, null, allowReleasedCache: true);
            }, TaskCreationOptions.LongRunning);
            try
            {
                if (!verifyStarted.Wait(4000) || !applyStarted.Wait(4000))
                    throw new TimeoutException("Concurrent readers and writers did not start.");
                Thread.Sleep(300);
                Check(!verify.IsCompleted && !apply.IsCompleted, "Verify and Apply wait while release holds the owner lock");
            }
            finally { finish.Set(); }
            Check(Task.WaitAll(new Task[] { trim, verify, apply }, 12000) &&
                trim.Result == cacheBytes && verify.Result.Count == 0,
                "waiting Verify accepts the committed release");
        }

        Check(initial == InstallStore.ActiveDirectory(root, release), "Apply retains the healthy cache-free active generation");
        Check(CacheFiles.All(name => !File.Exists(Path.Combine(initial, name))) &&
            release.Files.Where(file => !CacheFiles.Contains(file.Path)).All(file => MatchesInput(initial, file.Path)),
            "only the four signed cache files are removed");
        Check(InstallStore.ReleasedTransportRequired(initial), "an install can request missing transport");
        string restored = Install(root);
        Check(restored != initial && !InstallStore.ReleasedTransportRequired(restored) &&
            CacheFiles.All(name => MatchesInput(restored, name)) && Directory.Exists(initial) &&
            release.Files.Where(file => !CacheFiles.Contains(file.Path)).All(file => MatchesInput(initial, file.Path)),
            "required transport comes from the signed source into a new generation, preserving the old one");
        Check(InstallStore.Verify(root, release, None, null).Count == 0, "restored generation verifies");
    }

    private static void CancelAt(string root, string app, string record)
    {
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                Trim(root, stop.Token, (label, done, total) =>
                {
                    if (File.Exists(CacheJournal(app, record))) stop.Cancel();
                });
            }
            catch (OperationCanceledException) { return; }
        }
        throw new InvalidOperationException("Cache release did not stop at " + record);
    }

    private static void CheckInterruptedRelease()
    {
        string root = Path.Combine(work, "interrupted");
        string app = Install(root);
        CancelAt(root, app, "0.pending");
        Check(File.Exists(CacheJournal(app, "intent")) && !File.Exists(CacheJournal(app, "committed")) &&
            InstallStore.Verify(root, release, None, null).Contains(CacheFiles[0]),
            "an interrupted intent does not excuse a missing transport file");
        CancelAt(root, app, "committed");
        Check(InstallStore.Verify(root, release, None, null).Count == CacheFiles.Length,
            "a committed but still parked transaction is not treated as complete");
        Check(Trim(root, None, null) == cacheBytes && Trim(root, None, null) == 0 &&
            InstallStore.ActiveDirectory(root, release) == app && InstallStore.Verify(root, release, None, null).Count == 0,
            "release resumes across interruptions and becomes idempotent");
    }

    private static void CreateJunction(string target, string path)
    {
        string script = "$ErrorActionPreference='Stop'; [void](New-Item -ItemType Junction -Path '" +
            path.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "')";
        var plan = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe"), "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        plan.CreateNoWindow = true;
        plan.UseShellExecute = false;
        plan.EnvironmentVariables.Remove("PSModulePath");
        using (Process process = Process.Start(plan))
        {
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                process.WaitForExit();
                throw new TimeoutException("Creating the fixture junction timed out.");
            }
            if (process.ExitCode != 0) throw new IOException("Could not create the fixture junction.");
        }
    }

    private static void CheckForeignJunction()
    {
        string root = Path.Combine(work, "guarded");
        string app = Install(root);
        string maps = Path.Combine(app, "map-store");
        string original = Path.Combine(app, "map-store-original");
        if ((File.GetAttributes(maps) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Expected a physical map directory before the fixture replacement.");
        Directory.Move(maps, original);
        string outside = Directory.CreateDirectory(Path.Combine(work, "independent")).FullName;
        string externalFile = Path.Combine(outside, "range-allmaps.bin");
        byte[] originalBytes = File.ReadAllBytes(Path.Combine(original, "range-allmaps.bin"));
        File.WriteAllBytes(externalFile, originalBytes);
        CreateJunction(outside, maps);
        try
        {
            bool refused = false;
            try { Trim(root, None, null); }
            catch (IOException) { refused = true; }
            Check(refused && File.ReadAllBytes(externalFile).SequenceEqual(originalBytes) && MatchesInput(app, CacheFiles[0]) &&
                !File.Exists(CacheJournal(app, "intent")),
                "release refuses a junction into a separate root without touching its data");
        }
        finally
        {
            Directory.Delete(maps, recursive: false);
            Directory.Move(original, maps);
        }
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1) throw new ArgumentException("Run this fixture through test_cache_release.ps1.");
            work = Path.GetFullPath(args[0]);
            source = Path.Combine(work, "feed", "catalog.json");
            string publicKey = File.ReadAllText(Path.Combine(work, "keys", "public.xml"));
            release = Feed.Load(source, publicKey, "small", None);
            cacheBytes = release.Files.Where(file => CacheFiles.Contains(file.Path)).Sum(file => file.Size);
            CheckConcurrentRelease();
            CheckInterruptedRelease();
            CheckForeignJunction();
            return 0;
        }
        catch (Exception error)
        {
            var aggregate = error as AggregateException;
            if (aggregate != null) error = aggregate.Flatten().InnerException;
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            Console.Error.WriteLine(error.StackTrace);
            return 1;
        }
    }
}
