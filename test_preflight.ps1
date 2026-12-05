$ErrorActionPreference = 'Stop'
$lab = if ($env:R5M_WORK_ROOT) { $env:R5M_WORK_ROOT } else { [IO.Path]::GetTempPath().TrimEnd('\') }
$trial = Join-Path $lab ('release-preflight-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $trial
$utf8 = [Text.UTF8Encoding]::new($false)
$provider = [Security.Cryptography.CspParameters]::new(24)
$provider.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new(2048, $provider)
$oid = [Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256')
$publicKey = Join-Path $trial 'fixture-public.xml'
$unknown = '0' * 64

# Only catalog metadata is created. No fixture holds executable or game payloads.
function New-Entries([switch]$Lite) {
    $coreIndex = if ($Lite) { '598661|0fafe4f5d1c68b298ddaf34eebab31a303f34b0564ee64a087f8dff5d7393f60' }
                 else { '697854|1bde95a7a9851a6d7c77f2a1ffdf4ef028137a1a94281018505353d6b1495966' }
    $coreBytes = if ($Lite) { 4654271680 } else { 7837581743 }
    $rows = @(
        "core.index.zlib|$coreIndex"
        "core.bin|$coreBytes|$unknown"
        "starpak-private-payload.bin|6167873110|$unknown"
        'starpak-private-index.zlib|5333740|68ddcd9e922ec8a9dd87d0da4c2967cdcc860706e1f7d952f0a9b4a1ad8c0128'
        'Offline Install.exe|351744|59ceb9f7f7b7e7276fa612bf895a2dbd18a884a5b9aee87b01c614ead79bd143'
        'Join Tournament.exe|23552|54c13e83dcbcdde5657d3de3eeb03051178c620fbd990f132c33f4f79de820bb'
        'Join Tournament.exe.sha256|66|20f81bcba1bdaa278193f1e61252b8a7f392ad8d8f7a310465e8ba434e158d9c'
        'Tournament Map Host.exe|396800|4f81511bd1eb98cb92ebb9a17471ae243e5cf0de5dc8514f7c860aa1037cd1b6'
        'libzstd.dll|1218273|b95c223a9548a9ecf51377c962e0bc8f0c51eb0c6f67a296dbc885996f0dd40d'
        'zlib1.dll|128488|93e9243a44c29200eeacaf9658efe2558581770e4b11ca4b500e18e424a6e3b5'
        'Zstandard-LICENSE.txt|1549|7055266497633c9025b777c78eb7235af13922117480ed5c674677ADC381C9D8'
        'LICENSE-zlib.txt|1002|e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2'
        "map-store/range-allmaps.bin|2797075814|$unknown"
        "map-store/range-s31maps.extra|1818042389|$unknown"
        'map-store/range-s31maps.tsv|9616965|a78c0fae13ebd0dd36375146bf191a69e08daf198f12f8d603db74bf60870659'
    )
    foreach ($row in $rows) {
        $path, $bytes, $hash = $row.Split('|')
        [ordered]@{ path=$path; size=[long]$bytes; sha256=$hash; url="versions/small/0.1.0/$path" }
    }
}

function Test-OptionalNote([string]$Launcher, [string]$Catalog) {
    # Feed schema 1 only publishes ASCII asset paths. Exercise the optional historical
    # note directly at the native adapter, with the rest of the metadata verified by Feed.
    $source = Join-Path $trial 'NoteFixture.cs'
    $program = Join-Path $trial 'NoteFixture.exe'
    @'
using System;
using System.Reflection;
using System.Threading;
static class NoteFixture
{
    static void Main(string[] args)
    {
        var launcher = Assembly.LoadFrom(args[0]);
        const BindingFlags method = BindingFlags.Static | BindingFlags.NonPublic;
        var load = launcher.GetType("R5M.LauncherService").GetMethod("Load", method);
        object release = load.Invoke(null, new object[] { args[1], "small", CancellationToken.None });
        Type payload = launcher.GetType("R5M.Payload");
        object note = Activator.CreateInstance(payload, true);
        payload.GetField("Path").SetValue(note, "开始安装 C2.1.txt");
        payload.GetField("Size").SetValue(note, 342L);
        payload.GetField("Sha256").SetValue(note, new string('0', 64));
        var files = (System.Collections.IList)release.GetType().GetField("Files").GetValue(release);
        files.Add(note);
        launcher.GetType("R5M.LocalGame").GetMethod("PreflightRelease", method).Invoke(null, new[] { release });
        Console.WriteLine("historical-note-at-native-adapter passed");
    }
}
'@ | Set-Content -LiteralPath $source -Encoding utf8
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 "/out:$program" $source
    if ($LASTEXITCODE) { throw 'Historical note fixture failed to compile.' }
    & $program $Launcher $Catalog
    if ($LASTEXITCODE) { throw 'Historical note fixture failed.' }
}

function Invoke-Case([string]$Name, [array]$Entries, [string]$ExpectedPart = '', [switch]$Apply) {
    $root = Join-Path $trial $Name
    $null = New-Item -ItemType Directory -Path $root
    $manifest = Join-Path $root 'catalog.json'
    $catalog = @{ schema=1; channel='preflight-fixture'; releases=@(@{tier='small';version='0.1.0';files=$Entries}) }
    $bytes = $utf8.GetBytes(($catalog | ConvertTo-Json -Depth 8 -Compress))
    [IO.File]::WriteAllBytes($manifest, $bytes)
    [IO.File]::WriteAllText($manifest+'.sig', [Convert]::ToBase64String($rsa.SignData($bytes, $oid)), $utf8)
    $install = Join-Path $root 'install'
    $arguments = if ($Apply) { @('--apply', "`"$manifest`"", 'small', "`"$install`"") }
                 else { @('--catalog', "`"$manifest`"", 'small') }
    $stdout = Join-Path $root 'stdout.txt'
    $stderr = Join-Path $root 'stderr.txt'
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru -Wait `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $code = $process.ExitCode
    $process.Dispose()
    if (Test-Path -LiteralPath $install) { throw "Preflight case $Name created an install directory." }
    if ($ExpectedPart) {
        $errorText = [IO.File]::ReadAllText($stderr, $utf8)
        if ($code -ne 1 -or !$errorText.Contains('当前启动器尚未支持此载体') -or !$errorText.Contains($ExpectedPart) -or
            !$errorText.Contains('请先更新启动器')) { throw "Unexpected preflight result in $Name ($code): $errorText" }
    }
    elseif ($code -ne 0 -or ![IO.File]::ReadAllText($stdout, $utf8).StartsWith("small`t0.1.0`t")) {
        throw "Compatible catalog $Name failed ($code): $([IO.File]::ReadAllText($stderr, $utf8))"
    }
    "$Name passed"
}

try {
    [IO.File]::WriteAllText($publicKey, $rsa.ToXmlString($false), $utf8)
    $binary = Join-Path $trial 'build'
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $binary -PublicKeyFile $publicKey | Out-Null
    $exe = Join-Path $binary 'R5M Launcher.exe'
    Invoke-Case 'full' @(New-Entries)
    Test-OptionalNote $exe (Join-Path $trial 'full/catalog.json')
    Invoke-Case 'lite-without-note' @(New-Entries -Lite)
    Invoke-Case 'non-game-nested-name' @(@{path='tools/Offline Install.exe';size=5;sha256=$unknown;url='tool.exe'})

    $entries = @(New-Entries)
    ($entries | Where-Object path -eq 'core.index.zlib').sha256 = $unknown
    Invoke-Case 'unregistered-core-before-copy' $entries 'core.index.zlib' -Apply
    $entries = @(New-Entries)
    ($entries | Where-Object path -eq 'starpak-private-payload.bin').size--
    Invoke-Case 'different-star-volume-bytes' $entries 'starpak-private-payload.bin'
    $entries = @(New-Entries -Lite)
    ($entries | Where-Object path -eq 'map-store/range-allmaps.bin').size--
    Invoke-Case 'different-map-volume-bytes' $entries 'map-store/range-allmaps.bin'
    $entries = @(New-Entries | Where-Object path -ne 'map-store/range-s31maps.tsv')
    Invoke-Case 'missing-map-index' $entries 'map-store/range-s31maps.tsv'
    $entries = @(New-Entries)
    ($entries | Where-Object path -eq 'Offline Install.exe').sha256 = $unknown
    Invoke-Case 'changed-native-installer' $entries 'Offline Install.exe'
    $entries = @(New-Entries -Lite)
    ($entries | Where-Object path -eq 'libzstd.dll').sha256 = $unknown
    Invoke-Case 'changed-codec' $entries 'libzstd.dll'
    $entries = @(New-Entries) + @(@{path='map-store/dictionary.bin';size=5;sha256=$unknown;url='dict.bin'})
    Invoke-Case 'unregistered-map-format' $entries 'map-store/dictionary.bin'
    "Evidence at $trial"
}
finally { $rsa.Dispose() }
