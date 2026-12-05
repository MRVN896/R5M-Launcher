<#
.SYNOPSIS
Builds and runs the cache-release regression on a fresh local NTFS directory.

.DESCRIPTION
Uses the Windows x64 .NET Framework C# compiler and the normal offline
publisher. The temporary signing key is removed after publication. The run
directory retains the authored fixture, public key, binary and result.log.
Use a short physical scratch path for the .NET Framework path length limit.

.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\r5m_launcher\tests\test_cache_release.ps1
#>
[CmdletBinding()]
param([string] $WorkRoot = [IO.Path]::GetTempPath())

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This regression requires Windows.' }

$parent = Get-Item -LiteralPath $WorkRoot -Force
if ($parent -isnot [IO.DirectoryInfo] -or $parent.FullName -notmatch '\A[A-Z]:\\' -or
    [IO.DriveInfo]::new($parent.Root.FullName).DriveType -eq [IO.DriveType]::Network) {
    throw 'WorkRoot must be an existing local scratch directory.'
}
for ($folder = $parent; $null -ne $folder; $folder = $folder.Parent) {
    if (($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "WorkRoot must be a physical directory: $($folder.FullName)"
    }
    foreach ($marker in '.git', '.r5m-owner-v1-7e2042a7', 'catalog.json.sig') {
        if (Test-Path -LiteralPath (Join-Path $folder.FullName $marker)) {
            throw "WorkRoot must be outside repositories, managed installations and signed feeds: $($folder.FullName)"
        }
    }
}

$run = Join-Path $parent.FullName ('r5m-cr-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
if (Test-Path -LiteralPath $run) { throw "Use a fresh fixture path: $run" }
$inputDirectory = Join-Path $run 'input'
[void] [IO.Directory]::CreateDirectory((Join-Path $inputDirectory 'map-store'))
Write-Output "Evidence $run"

$utf8 = [Text.UTF8Encoding]::new($false)
foreach ($name in 'core.bin', 'starpak-private-payload.bin', 'map-store/range-allmaps.bin',
    'map-store/range-s31maps.extra', 'map-store/range-s31maps.tsv', 'core.index.zlib', 'Offline Install.exe', 'retained.txt') {
    [IO.File]::WriteAllText((Join-Path $inputDirectory $name), "Authored cache fixture $name`n", $utf8)
}

$launcher = Split-Path $PSScriptRoot -Parent
$publisher = Join-Path $launcher 'publish.ps1'
$keys = Join-Path $run 'keys'
$privateKey = Join-Path $keys 'private.xml'
$publicKey = Join-Path $keys 'public.xml'
try {
    & $publisher -GenerateKey -KeyDirectory $keys -LabRoot $run | Out-Null
    & $publisher -Output (Join-Path $run 'feed') -SigningKey $privateKey -TrustedPublicKey $publicKey `
        -LabRoot $run -Channel test -Small $inputDirectory -SmallVersion 1.0.0 | Out-Null
} finally {
    if (Test-Path -LiteralPath $privateKey) {
        $key = Get-Item -LiteralPath $privateKey -Force
        if ($key.PSIsContainer -or $key.LinkType -or ($key.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected an ordinary test signing key: $privateKey"
        }
        Remove-Item -LiteralPath $privateKey
    }
}

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Windows x64 .NET Framework compiler required.' }
$binary = Join-Path $run 'CacheReleaseProbe.exe'
$manifest = Join-Path $launcher 'app.manifest'
$sources = @(
    'Feed.cs', 'P2pEngine.cs', 'MultiThreadHttpDownloader.cs', 'InstallStore.cs',
    'GameChannel.cs', 'LocalSpireShim.cs', 'LocalGame.cs', 'GameHotfix.cs',
    'LauncherUpdater.cs', 'AddonManager.cs', 'VoicePackManager.cs', 'LogUploadService.cs',
    'CrashNotice.cs', 'LauncherService.cs', 'NoirTheme.cs', 'LauncherForm.cs'
) | ForEach-Object { Join-Path $launcher $_ }
$sources += (Join-Path $launcher 'r5m_platform\cs\R5mPlatformConfig.cs'), (Join-Path $launcher 'r5m_platform\cs\R5mConnectionClient.cs'), (Join-Path $PSScriptRoot 'CacheReleaseProbe.cs')
& $compiler /nologo /platform:x64 /langversion:5 /warnaserror+ /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll `
    "/win32manifest:$manifest" "/out:$binary" $sources
if ($LASTEXITCODE -ne 0) { throw 'Cache release fixture build failed.' }

& $binary $run 2>&1 | Tee-Object -FilePath (Join-Path $run 'result.log')
if ($LASTEXITCODE -ne 0) { throw "Cache release regression failed. Evidence $run" }
