param(
    [Parameter(Mandatory)] [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) {
    throw "System csc.exe not found at $csc"
}

$srcDir = $PSScriptRoot
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$outExe = Join-Path $OutputDirectory 'r5m_platform_cli.exe'
$outDll = Join-Path $OutputDirectory 'R5mPlatform.dll'

$libSources = @(
    (Join-Path $srcDir 'R5mPlatformConfig.cs'),
    (Join-Path $srcDir 'R5mConnectionClient.cs')
)
$cliSources = $libSources + @((Join-Path $srcDir 'Program.cs'))

& $csc /nologo /target:library /platform:x64 /optimize+ /warn:4 /warnaserror+ `
    /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll `
    /out:$outDll @libSources
if ($LASTEXITCODE -ne 0) { throw "Failed building R5mPlatform.dll (exit $LASTEXITCODE)" }

& $csc /nologo /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror+ `
    /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll `
    /out:$outExe @cliSources
if ($LASTEXITCODE -ne 0) { throw "Failed building r5m_platform_cli.exe (exit $LASTEXITCODE)" }

$dllHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $outDll).Hash.ToLowerInvariant()
$exeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $outExe).Hash.ToLowerInvariant()
[pscustomobject]@{
    dll = $outDll
    dll_bytes = (Get-Item -LiteralPath $outDll).Length
    dll_sha256 = $dllHash
    exe = $outExe
    exe_bytes = (Get-Item -LiteralPath $outExe).Length
    exe_sha256 = $exeHash
} | ConvertTo-Json -Compress
