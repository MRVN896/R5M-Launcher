[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$PublicKeyFile = (Join-Path $PSScriptRoot 'dev-public-key.xml'),
    [string]$P2pEngineFile = '',
    [string]$DefaultSource = '',
    [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$key = (Resolve-Path -LiteralPath $PublicKeyFile).ProviderPath
$xml = [xml](Get-Content -LiteralPath $key -Raw)
if ($xml.DocumentElement.Name -ne 'RSAKeyValue' -or $xml.RSAKeyValue.ChildNodes.Count -ne 2 -or
    -not $xml.RSAKeyValue.Modulus -or -not $xml.RSAKeyValue.Exponent -or
    [Convert]::FromBase64String($xml.RSAKeyValue.Modulus).Length -lt 256) { throw 'Expected an RSA public key.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Windows x64 .NET Framework compiler required for building.' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
$null = [IO.Directory]::CreateDirectory($out)
$exe = Join-Path $out 'R5M Launcher.exe'
if (Test-Path -LiteralPath $exe) { throw "Use a new output directory: $exe" }
$platformDir = Join-Path $PSScriptRoot 'r5m_platform\cs'
if (-not (Test-Path -LiteralPath $platformDir -PathType Container)) {
    $platformDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'r5m_platform\cs'
}
$tempP2pFiles = @()
$programPath = Join-Path $PSScriptRoot 'Program.cs'
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    if ($Version -notmatch '\A([0-9]+)\.([0-9]+)\.([0-9]+)(?:\.([0-9]+))?\z') {
        throw "Invalid Version format (expected X.Y.Z or X.Y.Z.W): $Version"
    }
    $asmVer = if ($Matches[4]) { "$($Matches[1]).$($Matches[2]).$($Matches[3]).$($Matches[4])" } else { "$($Matches[1]).$($Matches[2]).$($Matches[3]).0" }
    $verTmp = Join-Path ([IO.Path]::GetTempPath()) ("r5m_ver_" + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($verTmp)
    $tmpProg = Join-Path $verTmp 'Program.cs'
    $progTxt = [IO.File]::ReadAllText($programPath, [Text.Encoding]::UTF8)
    $progTxt = [regex]::Replace($progTxt, '\[assembly:\s*AssemblyVersion\("[^"]+"\)\]', "[assembly: AssemblyVersion(`"$asmVer`")]")
    [IO.File]::WriteAllText($tmpProg, $progTxt, (New-Object System.Text.UTF8Encoding($false)))
    $programPath = $tmpProg
    $tempP2pFiles += $verTmp
}
$files = @('Feed.cs','P2pEngine.cs','MultiThreadHttpDownloader.cs','InstallStore.cs','GameChannel.cs','LocalSpireShim.cs','LocalGame.cs','GameHotfix.cs','LauncherUpdater.cs','AddonManager.cs','VoicePackManager.cs','LogUploadService.cs','CrashNotice.cs','LauncherService.cs','NoirTheme.cs','LauncherForm.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }) +
    @($programPath) +
    @('R5mPlatformConfig.cs','R5mConnectionClient.cs' | ForEach-Object { Join-Path $platformDir $_ })
$cscArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/langversion:5', '/optimize+',
    '/warn:4', '/warnaserror+', '/utf8output', '/codepage:65001',
    "/out:$exe",
    "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')",
    "/resource:$key,R5M.UpdatePublicKey",
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll', '/reference:System.Web.Extensions.dll', '/reference:System.IO.Compression.dll'
)
if (-not [string]::IsNullOrWhiteSpace($DefaultSource)) {
    $srcTmp = Join-Path ([IO.Path]::GetTempPath()) ("r5m_src_" + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($srcTmp)
    $srcFile = Join-Path $srcTmp 'default_source.txt'
    [IO.File]::WriteAllText($srcFile, $DefaultSource.Trim(), (New-Object System.Text.UTF8Encoding($false)))
    $cscArgs += "/resource:$srcFile,R5M.DefaultSource"
    $tempP2pFiles += $srcTmp
}
if (-not [string]::IsNullOrWhiteSpace($P2pEngineFile)) {
    $p2pPath = (Resolve-Path -LiteralPath $P2pEngineFile).ProviderPath
    if (-not (Test-Path -LiteralPath $p2pPath -PathType Leaf)) { throw "P2P engine binary not found: $P2pEngineFile" }
    $p2pSha = (Get-FileHash -LiteralPath $p2pPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $tmpDir = Join-Path ([IO.Path]::GetTempPath()) ("r5m_p2p_embed_" + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($tmpDir)
    $deflatePath = Join-Path $tmpDir 'r5m_p2p.deflate'
    $shaPath = Join-Path $tmpDir 'r5m_p2p.sha256'
    $inStream = [IO.File]::OpenRead($p2pPath)
    try {
        $outStream = [IO.File]::Create($deflatePath)
        try {
            $deflate = New-Object System.IO.Compression.DeflateStream($outStream, [System.IO.Compression.CompressionLevel]::Optimal, $true)
            try { $inStream.CopyTo($deflate) } finally { $deflate.Dispose() }
        } finally { $outStream.Dispose() }
    } finally { $inStream.Dispose() }
    [IO.File]::WriteAllText($shaPath, $p2pSha, (New-Object System.Text.ASCIIEncoding))
    $cscArgs += "/resource:$deflatePath,R5M.P2pEngine"
    $cscArgs += "/resource:$shaPath,R5M.P2pEngineSha256"
    $tempP2pFiles += $tmpDir
}
$iconPath = Join-Path $PSScriptRoot 'r5m.ico'
if (Test-Path -LiteralPath $iconPath -PathType Leaf) {
    $cscArgs += "/win32icon:$iconPath"
}
$cscArgs += $files
try {
    & $compiler $cscArgs
    if ($LASTEXITCODE -ne 0) { throw 'R5M launcher build failed.' }
} finally {
    foreach ($d in $tempP2pFiles) {
        if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
Get-FileHash -LiteralPath $exe -Algorithm SHA256
