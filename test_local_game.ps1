[CmdletBinding()]
param(
    [string]$WorkRoot = $(if ($env:R5M_WORK_ROOT) { $env:R5M_WORK_ROOT } else { [IO.Path]::GetTempPath().TrimEnd('\') }),
    [string]$RunsRoot = $(if ($env:R5M_RUNS_ROOT) { $env:R5M_RUNS_ROOT } else { [IO.Path]::GetTempPath().TrimEnd('\') })
)
$ErrorActionPreference = 'Stop'
$work = $WorkRoot
$runs = $RunsRoot
$trial = Join-Path $work ('r5m-local-game-check-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $trial
$suite = Join-Path $trial 'LocalGameChecks.cs'
$program = Join-Path $trial 'LocalGameChecks.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$physical = New-Item -ItemType Directory -Path (Join-Path $trial 'physical-target')
$null = New-Item -ItemType Junction -Path (Join-Path $trial 'target-alias') -Target $physical.FullName

@'
using System;
using System.Diagnostics;
using System.IO;
using R5M;

static class LocalGameChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Reject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        catch (System.ComponentModel.Win32Exception) { return; }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Accepted " + message);
    }

    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().FullName + ": " + error.Message);
            Console.Error.WriteLine(error.StackTrace);
            return 1;
        }
    }

    static void Run(string[] args)
    {
        string work = args[0], runs = args[1], trial = args[2];
        string full = Path.Combine(runs, "offline-dynamic-installed-c2");
        string lite = Path.Combine(runs, "legend-voice-lite-hq-fresh");
        string main = Path.Combine(work, "standalone-private-client-c2-1");
        string slim = Path.Combine(work, "legend-voice-lite-final", "installer");
        string fresh = Path.Combine(trial, "new instal 中文");
        Check(LocalGame.Inspect(full).Contains("全语音"), "Full label");
        Check(LocalGame.Inspect(lite).Contains("语音极简"), "Lite label");
        ProcessStartInfo plan = LocalGame.LaunchPlan(lite, 39671);
        Check(plan.FileName == Path.Combine(lite, "Tournament Map Host.exe") && plan.WorkingDirectory == lite &&
            !plan.UseShellExecute && plan.CreateNoWindow, "Host launch plan");
        Check(plan.Arguments == "--game-root \"" + lite + "\" --store \"" + Path.Combine(lite, "map-store") +
            "\" -- -nodiscord -novid -hd_textures 0 +miles_language english" +
            " +cl_onlineAuthEnable 0 +backtrace_enabled 0 +spire_matchmaking_enabled 0 +connect 127.0.0.1:39671", "Host arguments");
        Reject(() => LocalGame.LaunchPlan(full, 0), "port zero");
        Reject(() => LocalGame.LaunchPlan(full, 65536), "port overflow");
        Reject(() => LocalGame.LaunchPlan(lite + "\\..", 39671), "parent alias");
        Reject(() => LocalGame.LaunchPlan(lite + "\" --flag", 39671), "argument injection");
        Reject(() => LocalGame.LaunchPlan(Path.Combine(runs, "stock-client-comparison"), 39671), "stock client");

        plan = LocalGame.InstallPlan(main, fresh);
        Check(plan.FileName == Path.Combine(main, "Offline Install.exe") && plan.WorkingDirectory == main &&
            !plan.UseShellExecute && plan.CreateNoWindow && !Directory.Exists(fresh), "Read-only install plan");
        Check(plan.Arguments == "--archive \"" + main + "\" --dest \"" + fresh + "\"", "Install arguments");
        Directory.CreateDirectory(fresh);
        Check(LocalGame.InstallPlan(slim, fresh).WorkingDirectory == slim, "Empty lite directory");
        File.Copy(Path.Combine(full, ".mrvn-offline-v8"), Path.Combine(fresh, ".mrvn-offline-v8"));
        string stage = Path.Combine(fresh, ".mrvn-offline-v8-staging");
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "{12345678-90ab-cdef-1234-567890abcdef}.part"), "owned staging fixture");
        Check(LocalGame.InstallPlan(main, fresh).WorkingDirectory == main, "Matching interrupted install");
        Reject(() => LocalGame.InstallPlan(slim, fresh), "different package marker");
        File.WriteAllText(Path.Combine(fresh, "unexpected.txt"), "unrelated");
        Reject(() => LocalGame.InstallPlan(main, fresh), "unexpected partial file");
        Reject(() => LocalGame.InstallPlan(main, full), "completed install");
        Reject(() => LocalGame.InstallPlan(main, Path.Combine(main, "new")), "source descendant");
        Reject(() => LocalGame.InstallPlan(main, Path.Combine(trial, "target-alias", "new")), "destination junction");
        string protectedEnv = Environment.GetEnvironmentVariable("R5M_PROTECTED_ROOTS");
        if (string.IsNullOrEmpty(protectedEnv))
        {
            protectedEnv = Path.Combine(trial, "protected-root-fixture");
            Directory.CreateDirectory(protectedEnv);
            Environment.SetEnvironmentVariable("R5M_PROTECTED_ROOTS", protectedEnv);
        }
        string firstProtected = protectedEnv.Split(';')[0];
        Reject(() => LocalGame.InstallPlan(main, Path.Combine(firstProtected, "new")), "protected env mirror");
        Console.WriteLine("Published B launch/install plans and destination guards passed. No game or installer launched.");
    }
}
'@ | Set-Content -LiteralPath $suite -Encoding UTF8

& $compiler /nologo /langversion:5 /platform:x64 /target:exe /codepage:65001 /r:System.Web.Extensions.dll "/out:$program" (Join-Path $PSScriptRoot 'Feed.cs') (Join-Path $PSScriptRoot 'LocalGame.cs') $suite
if ($LASTEXITCODE) { throw "LocalGame checks did not compile ($LASTEXITCODE)." }
& $program $work $runs $trial
if ($LASTEXITCODE) { throw "LocalGame checks failed ($LASTEXITCODE)." }
