<#
.SYNOPSIS
Builds a signed, versioned R5M catalog from explicit local tier directories.

.DESCRIPTION
Runs fully offline. Use Windows PowerShell 5.1 or PowerShell 7 on Windows.
Each selected source is a complete, curated folder. The publisher copies its
files, signs catalog.json, and renames the finished snapshot into a new output
directory. Its parent must already exist inside LabRoot.
OmitSmallTextNote and OmitSmallTextNoteSha256 explicitly omit a verified
top-level optional .txt note from the new Small snapshot.

The default public key is the fixed development resource beside this script.
Development output is for local testing. For a private production channel,
generate a separate key outside Git and point TrustedPublicKey to its public XML.
Pass that same public XML to build.ps1 through PublicKeyFile when building the
production launcher.
Keep private.xml on the offline signer. The catalog never supplies a trust key.
To rotate the signer, publish a fresh snapshot with the new public key and
distribute a launcher built with the new public key through a trusted channel.
PreviousCatalog verification always uses the active public key.

.EXAMPLE
.\publish.ps1 -Output '<your-work-root>\development-snapshot' `
  -SigningKey '<your-signer-dir>\private.xml' `
  -Small '<your-work-root>\owned-launcher-companion' -SmallVersion 1.0.0

.EXAMPLE
.\publish.ps1 -GenerateKey -KeyDirectory '<your-work-root>\production-signer'

.EXAMPLE
.\publish.ps1 -Output '<your-work-root>\private-snapshot' `
  -SigningKey '<your-work-root>\production-signer\private.xml' `
  -TrustedPublicKey '<your-work-root>\production-signer\public.xml' `
  -Channel private -Small '<your-work-root>\curated-small' -SmallVersion 1.0.0

.EXAMPLE
.\publish.ps1 -Output '<your-work-root>\private-snapshot-next' `
  -SigningKey '<your-work-root>\production-signer\private.xml' `
  -TrustedPublicKey '<your-work-root>\production-signer\public.xml' `
  -Channel private -PreviousCatalog '<your-work-root>\private-snapshot\catalog.json' `
  -Standard '<your-work-root>\curated-standard' -StandardVersion 1.2.0
#>
[CmdletBinding(DefaultParameterSetName = 'Publish')]
param(
    [Parameter(ParameterSetName = 'Key', Mandatory)][switch] $GenerateKey,
    [Parameter(ParameterSetName = 'Key', Mandatory)][string] $KeyDirectory,
    [string] $LabRoot = $(if ($env:R5M_WORK_ROOT) { $env:R5M_WORK_ROOT } else { Join-Path ([IO.Path]::GetTempPath()) 'r5m-publish-work' }),

    [Parameter(ParameterSetName = 'Publish', Mandatory)][string] $Output,
    [Parameter(ParameterSetName = 'Publish', Mandatory)][string] $SigningKey,
    [Parameter(ParameterSetName = 'Publish')][string] $TrustedPublicKey,
    [Parameter(ParameterSetName = 'Publish')][string] $Channel = 'development',
    [Parameter(ParameterSetName = 'Publish')][string] $Small,
    [Parameter(ParameterSetName = 'Publish')][string] $SmallVersion,
    [Parameter(ParameterSetName = 'Publish')][string] $OmitSmallTextNote,
    [Parameter(ParameterSetName = 'Publish')][string] $OmitSmallTextNoteSha256,
    [Parameter(ParameterSetName = 'Publish')][string] $Standard,
    [Parameter(ParameterSetName = 'Publish')][string] $StandardVersion,
    [Parameter(ParameterSetName = 'Publish')][string] $Full,
    [Parameter(ParameterSetName = 'Publish')][string] $FullVersion,
    [Parameter(ParameterSetName = 'Publish')][string] $C2,
    [Parameter(ParameterSetName = 'Publish')][string] $C2Version,
    [Parameter(ParameterSetName = 'Publish')][string] $Lite,
    [Parameter(ParameterSetName = 'Publish')][string] $LiteVersion,
    [Parameter(ParameterSetName = 'Publish')][string] $PreviousCatalog,
    [Parameter(ParameterSetName = 'Publish')][string] $AddonsJson
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$repo = $PSScriptRoot
if ((Test-Path -LiteralPath (Join-Path $PSScriptRoot 'r5m_launcher.sln')) -or
    (Split-Path $PSScriptRoot -Leaf) -ieq 'r5m_launcher') {
    $parentRepo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    if ($parentRepo) { $repo = $parentRepo }
}
$tiers = @('small', 'standard', 'full', 'c2', 'lite')
$maxManifest = 8MB
$maxKey = 16KB
$maxFiles = 16384
$maxFile = 64GB
$maxRelease = 256GB
$oid = [Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256')
$deviceName = '\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9]|LPT[0-9])\z'
$versionPattern = '\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z'

function Get-CanonicalPath([string] $Path) {
    if ($Path -notmatch '\A[A-Za-z]:[\\/]' -or $Path.Substring(2).Contains(':')) {
        throw "A physical absolute Windows path is required: $Path"
    }
    $normalized = $Path.Replace('/', '\')
    if ($normalized.Length -gt 3) { $normalized = $normalized.TrimEnd('\') }
    $full = [IO.Path]::GetFullPath($normalized)
    if (!$full.Equals($normalized, [StringComparison]::OrdinalIgnoreCase)) { throw "A canonical Windows path is required: $Path" }
    foreach ($part in $normalized.Substring(3).Split('\')) {
        if ($part -eq '' -and $normalized.Length -eq 3) { continue }
        if ($part -eq '' -or $part.StartsWith(' ') -or $part.EndsWith(' ') -or $part.EndsWith('.') -or
            $part.Contains('~') -or $part.Split('.')[0].TrimEnd(' ') -match $deviceName) {
            throw "Invalid physical Windows path: $Path"
        }
    }
    return $full
}

function Test-Inside([string] $Path, [string] $Root) {
    return $Path.Equals($Root, [StringComparison]::OrdinalIgnoreCase) -or
        $Path.StartsWith($Root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Get-PhysicalItem([string] $Path, [bool] $Directory) {
    $item = Get-Item -LiteralPath $Path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
        $item.PSIsContainer -ne $Directory -or (!$Directory -and $item.LinkType)) {
        throw "A physical item without links is required: $Path"
    }
    return $item
}

function Assert-PhysicalChain([string] $Path, [bool] $Directory) {
    [void] (Get-PhysicalItem $Path $Directory)
    for ($parent = [IO.Path]::GetDirectoryName($Path); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
        [void] (Get-PhysicalItem $parent $true)
    }
}

function Assert-LabPath([string] $Path) {
    if (!(Test-Inside $Path $lab) -or (Test-Inside $Path $repo)) {
        throw "The path must be inside the lab and outside the source repository: $Path"
    }
}

function Assert-NoGit([string] $Path) {
    for ($parent = $Path; $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
        if (Test-Path -LiteralPath (Join-Path $parent '.git')) {
            throw "Key material and publication output must stay outside Git worktrees: $Path"
        }
    }
}

function New-Stage([string] $Destination) {
    Assert-LabPath $Destination
    if (Test-Path -LiteralPath $Destination) { throw "The output path already exists: $Destination" }
    $parent = [IO.Path]::GetDirectoryName($Destination)
    Assert-PhysicalChain $parent $true
    Assert-NoGit $parent
    $stage = Join-Path $parent ('.r5m-publish-' + [Guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $stage) { throw "The staging path already exists: $stage" }
    [void] [IO.Directory]::CreateDirectory($stage)
    return $stage
}

function Remove-Stage([string] $Stage, [string] $Destination) {
    $parent = [IO.Path]::GetDirectoryName($Stage)
    if ($parent -ne [IO.Path]::GetDirectoryName($Destination) -or
        [IO.Path]::GetFileName($Stage) -cnotmatch '\A\.r5m-publish-[0-9a-f]{32}\z') {
        throw "Unexpected staging path: $Stage"
    }
    Assert-LabPath $Stage
    Assert-PhysicalChain $Stage $true
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Stage)
    while ($pending.Count) {
        foreach ($item in Get-ChildItem -LiteralPath ($pending.Pop()) -Force) {
            [void] (Get-PhysicalItem $item.FullName $item.PSIsContainer)
            if ($item.PSIsContainer) { $pending.Push($item.FullName) }
        }
    }
    [IO.Directory]::Delete($Stage, $true)
}

function Complete-Stage([string] $Stage, [string] $Destination) {
    Assert-LabPath $Stage
    Assert-LabPath $Destination
    Assert-PhysicalChain $Stage $true
    if ([IO.Path]::GetDirectoryName($Stage) -ne [IO.Path]::GetDirectoryName($Destination) -or
        (Test-Path -LiteralPath $Destination)) {
        throw "Publication requires a new sibling directory: $Destination"
    }
    [IO.Directory]::Move($Stage, $Destination)
}

function Write-NewBytes([string] $Path, [byte[]] $Bytes) {
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $stream.Write($Bytes, 0, $Bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}

function Read-LimitedBytes([string] $Path, [int] $Limit) {
    Assert-PhysicalChain $Path $false
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($stream.Length -gt $Limit) { throw "Metadata exceeds the size limit: $Path" }
        $bytes = [byte[]]::new([int] $stream.Length)
        $offset = 0
        while ($offset -lt $bytes.Length) {
            $count = $stream.Read($bytes, $offset, $bytes.Length - $offset)
            if (!$count) { throw "Metadata changed while reading: $Path" }
            $offset += $count
        }
        if ($stream.ReadByte() -ne -1) { throw "Metadata changed while reading: $Path" }
        return ,$bytes
    } finally { $stream.Dispose() }
}

function New-Rsa {
    $provider = [Security.Cryptography.CspParameters]::new(24)
    $provider.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
    return [Security.Cryptography.RSACryptoServiceProvider]::new(3072, $provider)
}

function Import-Key([byte[]] $Bytes, [bool] $Private) {
    $rsa = New-Rsa
    try {
        $xml = [Xml.XmlDocument]::new()
        $xml.XmlResolver = $null
        $xml.LoadXml($utf8.GetString($Bytes).TrimStart([char] 0xFEFF))
        if ($xml.DocumentType -or $xml.DocumentElement.Name -cne 'RSAKeyValue') { throw 'Expected RSA key XML.' }
        $rsa.FromXmlString($xml.DocumentElement.OuterXml)
        if ($rsa.PublicOnly -eq $Private -or $rsa.KeySize -lt 3072) {
            throw 'A signing key requires the expected public/private role and at least 3072 RSA bits.'
        }
        return $rsa
    } catch {
        $rsa.Dispose()
        throw
    }
}

function Assert-Version([string] $Value) {
    if ($Value.Length -gt 64 -or $Value -cnotmatch $versionPattern) { throw "Invalid release version: $Value" }
}

function Assert-RelativePath([string] $Path) {
    if (!$Path -or $Path.Length -gt 1024 -or $Path -cmatch '[^ -~]|[\\\"<>:|?*%~]') {
        throw "Invalid signed relative path: $Path"
    }
    $parts = $Path.Split('/')
    if ($parts.Length -gt 32) { throw "Too many directories in the signed path: $Path" }
    foreach ($part in $parts) {
        if (!$part -or $part.Length -gt 255 -or $part.StartsWith(' ') -or $part.EndsWith(' ') -or
            $part.EndsWith('.') -or $part.Split('.')[0].TrimEnd(' ') -match $deviceName) {
            throw "Invalid signed relative path: $Path"
        }
    }
}

function Assert-Fields($Object, [string[]] $Names) {
    if ($Object -isnot [pscustomobject] -or @($Object.PSObject.Properties).Count -ne $Names.Count) {
        throw 'Unexpected signed catalog object.'
    }
    foreach ($name in $Names) {
        if ($Object.PSObject.Properties.Name -cnotcontains $name) { throw "Missing signed catalog field: $name" }
    }
}

function Get-SourcePaths([string] $Root, [string] $KeyPath, [string] $PublishPath, [string] $OmittedNote) {
    if ((Test-Inside $KeyPath $Root) -or (Test-Inside $Root ([IO.Path]::GetDirectoryName($KeyPath))) -or
        (Test-Inside $PublishPath $Root) -or (Test-Inside $Root $PublishPath)) {
        throw "A tier source cannot overlap the signing key or the publication output: $Root"
    }
    $paths = [Collections.Generic.List[string]]::new()
    $pending = [Collections.Generic.Stack[string]]::new()
    $omitted = $false
    $pending.Push($Root)
    while ($pending.Count) {
        $folder = $pending.Pop()
        $items = @(Get-ChildItem -LiteralPath $folder -Force)
        if (!$items.Count) { throw "An empty directory cannot be published: $folder" }
        foreach ($item in $items) {
            if (($item.Attributes -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)) -ne 0 -or
                $item.Name -ieq '.git' -or $item.Name -ieq 'private.xml') {
                throw "Private, hidden or repository content cannot be included: $($item.FullName)"
            }
            [void] (Get-PhysicalItem $item.FullName $item.PSIsContainer)
            if ($OmittedNote -and $folder -ceq $Root -and $item.Name -ceq $OmittedNote) {
                if ($item.PSIsContainer -or $item.Length -gt 64KB -or
                    (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ine $OmitSmallTextNoteSha256) {
                    throw "The optional Small note does not match its declared SHA-256: $($item.FullName)"
                }
                $omitted = $true
                continue
            }
            if ($item.PSIsContainer) {
                $pending.Push($item.FullName)
            } else {
                $relative = $item.FullName.Substring($Root.Length + 1).Replace('\', '/')
                Assert-RelativePath $relative
                $paths.Add($relative)
                if ($paths.Count -gt $maxFiles) { throw "Too many payload files in $Root" }
            }
        }
    }
    if ($OmittedNote -and !$omitted) { throw "The optional Small note was not found: $OmittedNote" }
    if (!$paths.Count) { throw "A tier must include at least one payload file: $Root" }
    $paths.Sort([StringComparer]::Ordinal)
    return ,$paths.ToArray()
}

function Assert-CatalogPaths([string[]] $Paths) {
    $names = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in $Paths) {
        Assert-RelativePath $relative
        if ($names.ContainsKey($relative)) { throw "Duplicate or conflicting payload path: $relative" }
        $names.Add($relative, $relative)
        for ($slash = $relative.IndexOf('/'); $slash -ge 0; $slash = $relative.IndexOf('/', $slash + 1)) {
            $parent = $relative.Substring(0, $slash)
            if ($names.ContainsKey($parent) -and $names[$parent] -cne "$parent/") {
                throw "Conflicting payload directory: $parent"
            }
            $names[$parent] = "$parent/"
        }
    }
}

function Copy-Payload([string] $Source, [string] $Destination, [long] $Expected) {
    Assert-PhysicalChain $Source $false
    $sourceStream = [IO.File]::Open($Source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($sourceStream.Length -ne $Expected -or $Expected -lt 0 -or $Expected -gt $maxFile) {
            throw "Unexpected payload size: $Source"
        }
        if ($Expected -gt 0 -and $Expected -le $maxKey) {
            # Exclude private RSA XML before opening any destination file.
            $candidate = [byte[]]::new([int] $Expected)
            $offset = 0
            while ($offset -lt $candidate.Length) {
                $count = $sourceStream.Read($candidate, $offset, $candidate.Length - $offset)
                if (!$count) { throw "Incomplete payload: $Source" }
                $offset += $count
            }
            $ascii = [Text.Encoding]::ASCII.GetString($candidate)
            $unicode = [Text.Encoding]::Unicode.GetString($candidate)
            [Array]::Clear($candidate, 0, $candidate.Length)
            foreach ($text in @($ascii, $unicode)) {
                if ($text -cmatch '<RSAKeyValue(?:\s|>)' -and $text -cmatch '<(?:P|Q|D|DP|DQ|InverseQ)>') {
                    throw "Private RSA key XML cannot be published: $Source"
                }
            }
            $sourceStream.Position = 0
        }
        [void] [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
        $output = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $hash = [Security.Cryptography.SHA256]::Create()
            try {
                $buffer = [byte[]]::new(1MB)
                $remaining = $Expected
                while ($remaining -gt 0) {
                    $count = $sourceStream.Read($buffer, 0, [int] [Math]::Min([long] $buffer.Length, $remaining))
                    if (!$count) { throw "Incomplete payload: $Source" }
                    $output.Write($buffer, 0, $count)
                    [void] $hash.TransformBlock($buffer, 0, $count, $buffer, 0)
                    $remaining -= $count
                }
                if ($sourceStream.ReadByte() -ne -1) { throw "Payload changed during the copy: $Source" }
                [void] $hash.TransformFinalBlock([byte[]]::new(0), 0, 0)
                $output.Flush($true)
                return [BitConverter]::ToString($hash.Hash).Replace('-', '').ToLowerInvariant()
            } finally { $hash.Dispose() }
        } finally { $output.Dispose() }
    } finally { $sourceStream.Dispose() }
}

function Read-Previous([string] $Path, $PublicKey) {
    Assert-LabPath $Path
    if ([IO.Path]::GetFileName($Path) -cne 'catalog.json') { throw 'The previous catalog must be catalog.json.' }
    $bytes = Read-LimitedBytes $Path $maxManifest
    $signature = [Convert]::FromBase64String($utf8.GetString((Read-LimitedBytes "$Path.sig" $maxKey)))
    if (!$PublicKey.VerifyData($bytes, $oid, $signature)) { throw 'Previous catalog signature verification failed.' }
    $catalog = ConvertFrom-Json -InputObject ($utf8.GetString($bytes))
    Assert-Fields $catalog @('schema', 'channel', 'releases')
    if ($catalog.schema -ne 1 -or $catalog.channel -cne $Channel -or $catalog.releases -isnot [array] -or
        $catalog.releases.Count -lt 1 -or $catalog.releases.Count -gt $tiers.Count) {
        throw 'The signed previous catalog must use the same channel and schema.'
    }
    $releases = @{}
    foreach ($release in $catalog.releases) {
        Assert-Fields $release @('tier', 'version', 'files')
        if ($tiers -cnotcontains $release.tier -or $releases.ContainsKey($release.tier)) {
            throw 'The previous catalog lists an unknown or duplicate tier.'
        }
        Assert-Version $release.version
        if ($release.files -isnot [array] -or $release.files.Count -lt 1 -or $release.files.Count -gt $maxFiles) {
            throw 'The previous catalog has an invalid file list.'
        }
        $total = 0L
        foreach ($entry in $release.files) {
            Assert-Fields $entry @('path', 'size', 'sha256', 'url')
            Assert-RelativePath $entry.path
            Assert-RelativePath $entry.url
            if ($entry.url -cne "versions/$($release.tier)/$($release.version)/$($entry.path)" -or
                ($entry.size -isnot [int] -and $entry.size -isnot [long]) -or $entry.size -lt 0 -or
                $entry.size -gt $maxFile -or $entry.sha256 -cnotmatch '\A[0-9a-f]{64}\z') {
                throw "Invalid signed record in the previous catalog: $($entry.path)"
            }
            $total += $entry.size
            if ($total -gt $maxRelease) { throw 'The previous catalog exceeds the per-tier size limit.' }
        }
        Assert-CatalogPaths @($release.files.path)
        $releases.Add($release.tier, $release)
    }
    return $releases
}

$lab = Get-CanonicalPath $LabRoot
if ($lab.Length -le 3) { throw 'LabRoot must be a dedicated directory.' }
Assert-LabPath $lab
Assert-PhysicalChain $lab $true

if ($GenerateKey) {
    $destination = Get-CanonicalPath $KeyDirectory
    $stage = New-Stage $destination
    try {
        $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetOwner($owner)
        $acl.SetAccessRuleProtection($true, $false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $owner, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        Set-Acl -LiteralPath $stage -AclObject $acl
        $rsa = New-Rsa
        try {
            Write-NewBytes (Join-Path $stage 'private.xml') ($utf8.GetBytes($rsa.ToXmlString($true)))
            Write-NewBytes (Join-Path $stage 'public.xml') ($utf8.GetBytes($rsa.ToXmlString($false)))
        } finally { $rsa.Dispose() }
        Complete-Stage $stage $destination
        $stage = $null
        Write-Output (Join-Path $destination 'public.xml')
    } finally {
        if ($stage) { Remove-Stage $stage $destination }
    }
    return
}

if ($Channel -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z') { throw 'Invalid channel name.' }
if ($OmitSmallTextNote -or $OmitSmallTextNoteSha256) {
    if (!$Small -or $OmitSmallTextNote -notmatch '\A[^\\/:*?\"<>|\x00-\x1f]+\.txt\z' -or
        $OmitSmallTextNoteSha256 -notmatch '\A[0-9a-f]{64}\z') {
        throw 'OmitSmallTextNote requires a Small source, a top-level .txt filename, and its SHA-256.'
    }
}
$destination = Get-CanonicalPath $Output
$keyPath = Get-CanonicalPath $SigningKey
Assert-LabPath $keyPath
Assert-NoGit ([IO.Path]::GetDirectoryName($keyPath))
if (Test-Inside $destination ([IO.Path]::GetDirectoryName($keyPath))) {
    throw 'The output cannot be placed under the signing key directory.'
}
if (!$TrustedPublicKey) {
    if ($Channel -cne 'development') { throw 'Choose an explicit trusted public key for a non-development channel.' }
    $TrustedPublicKey = Join-Path $PSScriptRoot 'dev-public-key.xml'
}
$publicPath = Get-CanonicalPath $TrustedPublicKey
$keyBytes = Read-LimitedBytes $keyPath $maxKey
$private = $null
try {
    $private = Import-Key $keyBytes $true
    $public = Import-Key (Read-LimitedBytes $publicPath $maxKey) $false
    try {
        if ($private.ToXmlString($false) -cne $public.ToXmlString($false)) {
            throw 'The signing key does not match the selected trusted public key.'
        }
        $digest = [Security.Cryptography.SHA256]::Create()
        try { $keyHash = [BitConverter]::ToString($digest.ComputeHash($keyBytes)).Replace('-', '').ToLowerInvariant() }
        finally { $digest.Dispose() }

        $changed = @{}
        foreach ($item in @(@('small', $Small, $SmallVersion), @('standard', $Standard, $StandardVersion), @('full', $Full, $FullVersion), @('c2', $C2, $C2Version), @('lite', $Lite, $LiteVersion))) {
            $tier, $directory, $version = $item
            if (!$directory -and !$version) { continue }
            if (!$directory -or !$version) { throw "Specify both the $tier source directory and version." }
            Assert-Version $version
            $root = Get-CanonicalPath $directory
            Assert-LabPath $root
            Assert-PhysicalChain $root $true
            $omittedNote = if ($tier -ceq 'small') { $OmitSmallTextNote }
            $paths = Get-SourcePaths $root $keyPath $destination $omittedNote
            Assert-CatalogPaths $paths
            $changed.Add($tier, @{ Root = $root; Version = $version; Paths = $paths; OmittedNote = $omittedNote })
        }
        if (!$changed.Count) { throw 'Specify at least one tier source directory and version.' }

        $previous = @{}
        if ($PreviousCatalog) {
            $previousPath = Get-CanonicalPath $PreviousCatalog
            $oldRoot = [IO.Path]::GetDirectoryName($previousPath)
            if ((Test-Inside $destination $oldRoot) -or (Test-Inside $oldRoot $destination)) {
                throw 'The new output must be independent of the previous catalog directory.'
            }
            $previous = Read-Previous $previousPath $public
            foreach ($tier in $changed.Keys) {
                if ($previous.ContainsKey($tier) -and $changed[$tier].Version -ieq $previous[$tier].version) {
                    throw "Choose a new version for the changed $tier tier."
                }
            }
        }

        $stage = New-Stage $destination
        try {
            $releases = [Collections.Generic.List[object]]::new()
            foreach ($tier in $tiers) {
                $files = [Collections.Generic.List[object]]::new()
                if ($changed.ContainsKey($tier)) {
                    $inputTier = $changed[$tier]
                    $version = $inputTier.Version
                    $total = 0L
                    foreach ($path in $inputTier.Paths) {
                        $url = "versions/$tier/$version/$path"
                        Assert-RelativePath $url
                        $sourcePath = Join-Path $inputTier.Root ($path.Replace('/', '\'))
                        $size = (Get-PhysicalItem $sourcePath $false).Length
                        $total += $size
                        if ($size -gt $maxFile -or $total -gt $maxRelease) { throw "Payload size limit exceeded: $path" }
                        $hash = Copy-Payload $sourcePath (Join-Path $stage ($url.Replace('/', '\'))) $size
                        if ($hash -ceq $keyHash) { throw "The signing key is present in the tier source: $path" }
                        $files.Add([ordered]@{ path = $path; size = $size; sha256 = $hash; url = $url })
                    }
                    $after = Get-SourcePaths $inputTier.Root $keyPath $destination $inputTier.OmittedNote
                    if (($after -join "`n") -cne ($inputTier.Paths -join "`n")) {
                        throw "The source directory changed during publication: $($inputTier.Root)"
                    }
                } elseif ($previous.ContainsKey($tier)) {
                    $old = $previous[$tier]
                    $version = $old.version
                    foreach ($entry in $old.files) {
                        $relative = $entry.url.Replace('/', '\')
                        $hash = Copy-Payload (Join-Path $oldRoot $relative) (Join-Path $stage $relative) $entry.size
                        if ($hash -cne $entry.sha256 -or $hash -ceq $keyHash) {
                            throw "The retained $tier payload failed verification: $($entry.path)"
                        }
                        $files.Add([ordered]@{ path = $entry.path; size = $entry.size; sha256 = $hash; url = $entry.url })
                    }
                } else { continue }
                $releases.Add([ordered]@{ tier = $tier; version = $version; files = $files.ToArray() })
            }
            $addonsList = [Collections.Generic.List[object]]::new()
            if ($AddonsJson) {
                $addonsPath = Get-CanonicalPath $AddonsJson
                Assert-LabPath $addonsPath
                $parsedAddons = ConvertFrom-Json -InputObject ($utf8.GetString((Read-LimitedBytes $addonsPath $maxManifest)))
                $addonDefs = if ($parsedAddons -is [array]) { $parsedAddons } elseif ($null -ne $parsedAddons) { @($parsedAddons) } else { @() }
                $seenAddonIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                foreach ($def in $addonDefs) {
                    $aid = [string] $def.id
                    if ($aid -cnotmatch '\A[a-z0-9][a-z0-9._-]{0,31}\z' -or !$seenAddonIds.Add($aid)) {
                        throw "Invalid or duplicate addon id: $aid"
                    }
                    $aversion = [string] $def.version
                    Assert-Version $aversion
                    $akind = [string] $def.kind
                    if ($akind -cne 'text' -and $akind -cne 'voice') { throw "Invalid addon kind: $akind" }
                    $alang = [string] $def.language
                    if ($alang -cnotmatch '\A[a-z][a-z0-9_-]{0,31}\z') { throw "Invalid addon language: $alang" }
                    $aformat = [string] $def.format
                    if ($aformat -cne 'raw' -and $aformat -cne 'xz-sparse') { throw "Invalid addon format: $aformat" }
                    $aavail = [bool] $def.available
                    $afiles = [Collections.Generic.List[object]]::new()
                    if ($aavail) {
                        $aroot = Get-CanonicalPath ([string] $def.source)
                        Assert-LabPath $aroot
                        Assert-PhysicalChain $aroot $true
                        $apaths = Get-SourcePaths $aroot $keyPath $destination $null
                        Assert-CatalogPaths $apaths
                        $atotal = 0L
                        foreach ($apath in $apaths) {
                            $aurl = "addons/$aid/$aversion/$apath"
                            Assert-RelativePath $aurl
                            $asrc = Join-Path $aroot ($apath.Replace('/', '\'))
                            $asize = (Get-PhysicalItem $asrc $false).Length
                            $atotal += $asize
                            if ($asize -gt $maxFile -or $atotal -gt $maxRelease) { throw "Addon payload size limit exceeded: $apath" }
                            $ahash = Copy-Payload $asrc (Join-Path $stage ($aurl.Replace('/', '\'))) $asize
                            if ($ahash -ceq $keyHash) { throw "The signing key is present in addon source: $apath" }
                            $afiles.Add([ordered]@{ path = $apath; size = $asize; sha256 = $ahash; url = $aurl })
                        }
                    }
                    $addonsList.Add([ordered]@{
                        id = $aid
                        name = [string] $def.name
                        kind = $akind
                        language = $alang
                        version = $aversion
                        available = $aavail
                        format = $aformat
                        note = [string] $def.note
                        files = $afiles.ToArray()
                    })
                }
            }
            $catalog = [ordered]@{ schema = 1; channel = $Channel; releases = $releases.ToArray() }
            if ($addonsList.Count -gt 0) {
                $catalog['addons'] = $addonsList.ToArray()
            }
            $bytes = $utf8.GetBytes((ConvertTo-Json -InputObject $catalog -Depth 12 -Compress) + "`n")
            if ($bytes.Length -gt $maxManifest) { throw 'The serialized catalog exceeds the size limit.' }
            $signature = [Convert]::ToBase64String($private.SignData($bytes, $oid))
            Write-NewBytes (Join-Path $stage 'catalog.json') $bytes
            Write-NewBytes (Join-Path $stage 'catalog.json.sig') ($utf8.GetBytes($signature + "`n"))
            Complete-Stage $stage $destination
            $stage = $null
            Write-Output (Join-Path $destination 'catalog.json')
        } finally {
            if ($stage) { Remove-Stage $stage $destination }
        }
    } finally { $public.Dispose() }
} finally {
    [Array]::Clear($keyBytes, 0, $keyBytes.Length)
    if ($private) { $private.Dispose() }
}
