Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:RegistryRoot = Split-Path -Parent $PSScriptRoot
$script:Utf8 = [Text.UTF8Encoding]::new($false, $true)
$script:RegistryBranch = 'bysun-registry'
$script:ManifestLimit = 1MB

function Read-RegistryJson([string] $Text) {
    if (-not ('RegistryCrypto' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'RegistryCrypto.cs') }
    [RegistryCrypto]::CheckJson($Text)
    ConvertFrom-Json -InputObject $Text -AsHashtable -NoEnumerate -DateKind String
}

function Assert-Fields($Object, [string[]] $Names) {
    if ($Object -isnot [System.Collections.IDictionary] -or $Object.Count -ne $Names.Count) {
        throw 'Unexpected JSON field count or type.'
    }
    foreach ($key in $Object.Keys) {
        if ($key -cnotin $Names) { throw "Unexpected JSON field '$key'." }
    }
}

function Get-SemVer([string] $Value) {
    $pattern = '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z'
    $match = [regex]::Match($Value, $pattern)
    if (!$match.Success -or $Value.Length -gt 256) { throw 'Invalid SemVer.' }
    $pre = @()
    if ($match.Groups[4].Success) { $pre = $match.Groups[4].Value.Split('.') }
    if (@($pre | Where-Object { $_ -cmatch '\A0[0-9]+\z' }).Count) { throw 'Leading zeros in prerelease.' }
    $core = @($match.Groups[1].Value, $match.Groups[2].Value, $match.Groups[3].Value)
    @{ core = $core; pre = $pre; metadata = $match.Groups[5].Success }
}

function Compare-Digits([string] $Left, [string] $Right) {
    if ($Left.Length -ne $Right.Length) { return $Left.Length.CompareTo($Right.Length) }
    [string]::CompareOrdinal($Left, $Right)
}

function Compare-SemVer([string] $Left, [string] $Right) {
    $a = Get-SemVer $Left
    $b = Get-SemVer $Right
    for ($i = 0; $i -lt 3; $i++) {
        $result = Compare-Digits $a.core[$i] $b.core[$i]
        if ($result) { return $result }
    }
    if (!$a.pre.Count -or !$b.pre.Count) { return ([int](!$a.pre.Count)).CompareTo([int](!$b.pre.Count)) }
    for ($i = 0; $i -lt [Math]::Min($a.pre.Count, $b.pre.Count); $i++) {
        $x = $a.pre[$i]
        $y = $b.pre[$i]
        $numericX = $x -cmatch '\A[0-9]+\z'
        $numericY = $y -cmatch '\A[0-9]+\z'
        if ($numericX -ne $numericY) { return ([int]$numericY).CompareTo([int]$numericX) }
        $result = if ($numericX) { Compare-Digits $x $y } else { [string]::CompareOrdinal($x, $y) }
        if ($result) { return $result }
    }
    $a.pre.Count.CompareTo($b.pre.Count)
}

function Assert-AppId([string] $AppId) {
    if ($AppId -cnotmatch '\A[a-z0-9][a-z0-9-]{0,62}[a-z0-9]\z') { throw 'Invalid Registry AppId.' }
}

function Get-App([string] $AppId, [switch] $Demo) {
    Assert-AppId $AppId
    if ($Demo) { $apps = @((Read-RegistryJson (Get-Content (Join-Path $script:RegistryRoot 'registry/demo.json') -Raw))) }
    else { $apps = Read-RegistryJson (Get-Content (Join-Path $script:RegistryRoot 'registry/apps.json') -Raw) }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $apps) {
        Assert-Fields $entry @('appId','entryPoint')
        Assert-AppId $entry.appId
        if (!$seen.Add($entry.appId) -or $entry.entryPoint -cnotmatch '\A[A-Za-z0-9_-][A-Za-z0-9_.-]*\.exe\z') {
            throw 'Invalid or duplicate application mapping.'
        }
    }
    $selected = @($apps | Where-Object { $_.appId -ceq $AppId })
    if ($selected.Count -ne 1) { throw "AppId '$AppId' is not registered for this workflow." }
    $selected[0]
}

function Get-RegistryReleaseVersion([string] $Version) {
    $parsed = Get-SemVer $Version
    if ($parsed.metadata -or $Version.Length -gt 80 -or
        @($parsed.core | Where-Object { (Compare-Digits $_ '65534') -gt 0 }).Count) {
        throw 'Release tag version must omit build metadata, fit 80 characters, and use core fields <= 65534.'
    }
    if ($parsed.pre.Count) { 'beta' } else { 'stable' }
}

function Assert-Payload($Payload, [switch] $AllowExpired) {
    Assert-Fields $Payload @('schemaVersion','expiresUtc','releases')
    $expiry = [DateTimeOffset]::MinValue
    if ($Payload.schemaVersion -isnot [long] -or $Payload.schemaVersion -ne 1 -or
        $Payload.expiresUtc -isnot [string] -or $Payload.expiresUtc -cnotmatch '(Z|\+00:00)\z' -or
        ![DateTimeOffset]::TryParse($Payload.expiresUtc, [cultureinfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::None, [ref]$expiry) -or
        (!$AllowExpired -and $expiry -le [DateTimeOffset]::UtcNow) -or
        $Payload.releases -isnot [array] -or $Payload.releases.Count -gt 2048) {
        throw 'Invalid or expired manifest v1 payload.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $Payload.releases) {
        Assert-Fields $entry @('appId','version','channel','releaseNotes','packageUrl','sha256','packageSize','expandedSize')
        Assert-AppId $entry.appId
        $version = Get-SemVer $entry.version
        $channel = if ($version.pre.Count) { 'beta' } else { 'stable' }
        $uri = $null
        if ($entry.appId -isnot [string] -or $entry.version -isnot [string] -or $entry.channel -cne $channel -or
            !$seen.Add("$($entry.appId)/$channel") -or $entry.releaseNotes -isnot [string] -or
            $entry.releaseNotes.Length -gt 32768 -or $entry.packageUrl -isnot [string] -or
            $entry.packageUrl -match '[\\\x00-\x1f]' -or
            ![uri]::TryCreate($entry.packageUrl, [UriKind]::Absolute, [ref]$uri) -or
            $uri.Scheme -ne 'https' -or !$uri.Host -or $uri.UserInfo -or $uri.Fragment -or
            $entry.sha256 -isnot [string] -or $entry.sha256 -cnotmatch '\A[0-9a-fA-F]{64}\z' -or
            $entry.packageSize -isnot [long] -or $entry.packageSize -le 0 -or $entry.packageSize -ge 2GB -or
            $entry.expandedSize -isnot [long] -or $entry.expandedSize -le 0) {
            throw 'Invalid or duplicate manifest release.'
        }
    }
}

function Read-SignedManifest([byte[]] $EnvelopeBytes, [string] $PublicKey, [switch] $AllowExpired) {
    if ($EnvelopeBytes.Length -gt $script:ManifestLimit) { throw 'Manifest exceeds 1 MiB.' }
    $envelope = Read-RegistryJson ($script:Utf8.GetString($EnvelopeBytes))
    Assert-Fields $envelope @('payload','signature')
    if ($envelope.payload -isnot [string] -or $envelope.signature -isnot [string]) { throw 'Invalid envelope.' }
    $bytes = [Convert]::FromBase64String($envelope.payload)
    $signature = [Convert]::FromBase64String($envelope.signature)
    if (![RegistryCrypto]::Verify($bytes, $signature, $PublicKey)) { throw 'Invalid ECDSA manifest signature.' }
    $payload = Read-RegistryJson ($script:Utf8.GetString($bytes))
    Assert-Payload $payload -AllowExpired:$AllowExpired
    $payload
}

function New-SignedManifest([byte[]] $PayloadBytes, [string] $PublicKey, [string] $PrivateKey) {
    $payload = Read-RegistryJson ($script:Utf8.GetString($PayloadBytes))
    Assert-Payload $payload
    $signature = [RegistryCrypto]::Sign($PayloadBytes, $PrivateKey)
    $envelope = [ordered]@{
        payload = [Convert]::ToBase64String($PayloadBytes)
        signature = [Convert]::ToBase64String($signature)
    } | ConvertTo-Json -Compress
    $bytes = $script:Utf8.GetBytes($envelope)
    $null = Read-SignedManifest $bytes $PublicKey
    return ,$bytes
}

function Get-NewPayload([object[]] $Releases) {
    [ordered]@{
        schemaVersion = 1
        expiresUtc = [DateTimeOffset]::UtcNow.AddDays(30).ToString('yyyy-MM-ddTHH:mm:ssZ')
        releases = @($Releases | Sort-Object -Property appId,channel)
    } | ConvertTo-Json -Depth 8 -Compress
}
