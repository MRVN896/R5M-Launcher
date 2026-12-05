[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Channel,
    [Parameter(Mandatory=$true)][string]$MetadataDir,
    [string]$BaseUrl = $(if ($env:R5M_CHANNEL_BASE_URL) { $env:R5M_CHANNEL_BASE_URL } else { 'https://r5mrvn.com' }),
    [string]$AdminKey = $env:R5M_ADMIN_KEY
)
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($AdminKey)) {
    $keyFile = Join-Path $env:USERPROFILE '.r5m-admin-key'
    if (-not (Test-Path -LiteralPath $keyFile -PathType Leaf)) {
        throw "Admin key not provided (-AdminKey / R5M_ADMIN_KEY) and key file not found: $keyFile"
    }
    $AdminKey = (Get-Content -LiteralPath $keyFile -Raw -Encoding Ascii).Trim()
}
$adminKey = $AdminKey.Trim()
if ($adminKey.Length -lt 32) {
    throw 'Invalid admin key format.'
}

$root = (Resolve-Path -LiteralPath $MetadataDir).ProviderPath
$cleanBase = $BaseUrl.TrimEnd('/')
$allowedExt = @('.json', '.sig', '.torrent', '.txt')

$files = Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
    $allowedExt -contains $_.Extension.ToLowerInvariant() -and
    $_.Name -notmatch 'private' -and
    $_.Name -notmatch '\.xml$'
}
if ($files.Count -eq 0) {
    throw "No eligible metadata files (.json/.sig/.torrent/.txt) found in $root"
}

$uploaded = @()
foreach ($f in $files) {
    if ($f.Length -gt 524288) {
        throw "Refusing to upload file > 512 KB to metadata host: $($f.FullName) ($($f.Length) bytes)"
    }
    $rel = $f.FullName.Substring($root.Length).TrimStart('\', '/').Replace('\', '/')
    $uri = "$cleanBase/api/channel/$Channel/$rel"
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    $resp = Invoke-RestMethod -Method Put -Uri $uri -Headers @{ 'X-R5M-Admin-Key' = $adminKey } -Body $bytes -ContentType 'application/octet-stream'
    $uploaded += [pscustomobject]@{
        Path = $rel
        Size = $resp.size
        Sha256 = $resp.sha256
        Url = $resp.url
    }
}

$uploaded | ConvertTo-Json -Depth 4
