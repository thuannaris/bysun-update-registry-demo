[CmdletBinding()]
param([Parameter(Mandatory)][string] $OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$null = New-Item -ItemType Directory -Path $output -Force
$root = Split-Path -Parent $PSScriptRoot
$commit = 'a' * 40
$build = Join-Path $root 'scripts/Build-Package.ps1'
$oldRepository = $env:GITHUB_REPOSITORY
$oldKey = $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$env:GITHUB_REPOSITORY = 'local-fixture/registry-test'
$env:BYSUN_MANIFEST_PRIVATE_KEY_PEM = $key.ExportPkcs8PrivateKeyPem()
$publicKey = $key.ExportSubjectPublicKeyInfoPem()
$publicFile = Join-Path $output 'demo.public.pem'
[IO.File]::WriteAllText($publicFile, $publicKey)
try {
    foreach ($releaseVersion in '1.0.0','1.1.0-beta.1','1.1.0') {
        & $build -AppId bysun-demo -Version $releaseVersion -OutputDirectory $output -Demo
    }

    $stable = Join-Path $output 'bysun-demo-1.0.0.zip'
    . (Join-Path $root 'scripts/Release.ps1') -AppId bysun-demo -Version '1.0.0' -Commit $commit -Package $stable -PublicKeyPath $publicFile -Demo
    $testState = @{
        releases = @{}; tags = @{}; events = [Collections.Generic.List[string]]::new()
        manifest = $null; sha = $null; uploadFault = $false; publishFault = $false; wrongDigest = $false
        writes = 0; uploads = 0
    }

    function Assert-That([bool] $Condition, [string] $Message) {
        if (!$Condition) { throw "FAIL: $Message" }
    }
    function Expect-Failure([scriptblock] $Action, [string] $Pattern) {
        try { & $Action } catch {
            if ($_.Exception.Message -notmatch $Pattern) { throw }
            return
        }
        throw "Expected failure for $Pattern."
    }

    # In-memory GitHub REST contract. The build, ZIP, digest, signing and verification are real.
    function Invoke-RegistryGitHub {
        param([string] $Method, [string] $Path, $Body, [string] $File, [switch] $AllowMissing)
        $testState.events.Add("$Method $Path")
        switch -Regex ($Path) {
            '^$' { return @{ private = $false; visibility = 'public' } }
            '^/git/ref/heads/bysun-demo-registry$' { return @{ ref = $Path } }
            '^/commits\?' { return ,@() }
            '^/contents/manifest.json' {
                if ($Method -eq 'GET') {
                    if ($testState.manifest) { return @{ encoding = 'base64'; sha = $testState.sha; content = $testState.manifest } }
                    return $null
                }
                if ($testState.publishFault) { throw 'Injected manifest publication conflict.' }
                Assert-That ($testState.sha -eq $Body['sha']) 'Catalog updates must be conditional on the previous blob.'
                $testState.manifest = $Body.content
                ++$testState.writes
                $testState.sha = "sha-$($testState.writes)"
                return @{ content = @{ sha = $testState.sha } }
            }
            '^/git/ref/tags/(.+)$' {
                $tagName = $Matches[1]
                if ($testState.tags.ContainsKey($tagName)) { return @{ object = @{ type = 'commit'; sha = $testState.tags[$tagName] } } }
                if ($AllowMissing) { return $null }
                throw 'Mock tag missing.'
            }
            '^/releases/tags/(.+)$' {
                $tagName = $Matches[1]
                if ($testState.releases.ContainsKey($tagName) -and !$testState.releases[$tagName].draft) {
                    return $testState.releases[$tagName]
                }
                return $null
            }
            '^/releases\?' { return ,@($testState.releases.Values) }
            '^/releases$' {
                $id = $testState.releases.Count + 1
                $release = @{
                    id = $id; tag_name = $Body.tag_name; draft = $true; prerelease = $Body.prerelease
                    body = $Body.body; commit = $Body.target_commitish; assets = @()
                }
                $testState.releases[$Body.tag_name] = $release
                return $release
            }
            '^/releases/(\d+)/assets\?' {
                $id = [long]$Matches[1]
                $release = @($testState.releases.Values | Where-Object id -eq $id)[0]
                if ($Method -eq 'GET') { return ,$release.assets }
                if ($testState.uploadFault) { throw 'Injected asset upload failure.' }
                $name = [IO.Path]::GetFileName($File)
                $stats = & (Join-Path $root 'scripts/Get-PackageHash.ps1') -Package $File
                $sha = if ($testState.wrongDigest) { '0' * 64 } else { $stats.sha256 }
                $release.assets = @(@{
                    name = $name; size = $stats.packageSize; digest = "sha256:$sha"; state = 'uploaded'
                    browser_download_url = "https://github.com/$($env:GITHUB_REPOSITORY)/releases/download/$($release.tag_name)/$name"
                })
                ++$testState.uploads
                return $release.assets[0]
            }
            '^/releases/(\d+)$' {
                $id = [long]$Matches[1]
                $release = @($testState.releases.Values | Where-Object id -eq $id)[0]
                Assert-That ($release.draft -and $release.assets.Count -eq 1) 'A Release must be a draft with an asset before publication.'
                $release.draft = $false
                $testState.tags[$release.tag_name] = $release.commit
                return $release
            }
            default { throw "Unexpected mock endpoint $Method $Path" }
        }
    }

    $testState.uploadFault = $true
    Expect-Failure { Invoke-RegistryRelease } 'upload failure'
    Assert-That (!$testState.manifest) 'Failed upload published a manifest.'
    $testState.uploadFault = $false
    $testState.wrongDigest = $true
    Expect-Failure { Invoke-RegistryRelease } 'SHA-256 differs'
    Assert-That (!$testState.manifest) 'Mismatched upload published a manifest.'
    $testState.releases['bysun-demo-v1.0.0'].assets = @() # Remove failed fixture, never a production operation.
    $testState.wrongDigest = $false
    $testState.publishFault = $true
    Expect-Failure { Invoke-RegistryRelease } 'publication conflict'
    Assert-That (!$testState.manifest) 'A rejected conditional write changed the feed.'
    $testState.publishFault = $false
    $uploads = $testState.uploads
    Invoke-RegistryRelease
    Assert-That ($testState.uploads -eq $uploads -and $testState.writes -eq 1) 'Recovering the feed rewrote the published ZIP.'
    Expect-Failure { Invoke-RegistryRelease } 'does not advance'
    Assert-That ($testState.uploads -eq $uploads) 'Duplicate release attempted an upload.'
    Assert-That ($testState.releases['bysun-demo-v1.0.0'].draft -eq $false) 'Stable remains a draft.'

    $Version = '1.1.0-beta.1'
    $Package = Join-Path $output "bysun-demo-$Version.zip"
    Invoke-RegistryRelease
    $signed = [Convert]::FromBase64String($testState.manifest)
    $catalog = Read-SignedManifest $signed $publicKey
    Assert-That ($catalog.releases.Count -eq 2) 'Stable/Beta are not independent.'
    Assert-That ($testState.releases['bysun-demo-v1.1.0-beta.1'].prerelease -eq $true) 'Beta GitHub flag missing.'
    [IO.File]::WriteAllBytes((Join-Path $output 'manifest.stable-and-beta.json'), $signed)

    $Version = '1.1.0'
    $Package = Join-Path $output "bysun-demo-$Version.zip"
    Invoke-RegistryRelease
    $signed = [Convert]::FromBase64String($testState.manifest)
    $catalog = Read-SignedManifest $signed $publicKey
    Assert-That ($catalog.releases.Count -eq 1 -and $catalog.releases[0].version -eq '1.1.0') 'Stable promotion retained an obsolete beta.'
    [IO.File]::WriteAllBytes((Join-Path $output 'manifest.json'), $signed)
    $wrongKey = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try { Expect-Failure { Read-SignedManifest $signed ($wrongKey.ExportSubjectPublicKeyInfoPem()) } 'Invalid ECDSA' }
    finally { $wrongKey.Dispose() }

    $Version = '1.0.0'
    $Package = $stable
    Expect-Failure { Invoke-RegistryRelease } 'does not advance'
    $AppId = 'bysun-media'
    Expect-Failure { Invoke-RegistryRelease } 'not registered'
    Assert-That ((Compare-SemVer '1.0.0-beta.11' '1.0.0-beta.2') -gt 0) 'SemVer numeric prerelease ordering.'
    Assert-That ((Compare-SemVer '1.0.0' '1.0.0-beta.99') -gt 0) 'Stable must follow prerelease.'
    $testState.events | Set-Content -LiteralPath (Join-Path $output 'api-events.txt')
    Write-Host 'PASS: demo build and tests; Stable/Beta; upload and digest failures; conditional manifest update; retry; promotion; duplicate/downgrade and AppId guards.'
} finally {
    $key.Dispose()
    $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM = $oldKey
    $env:GITHUB_REPOSITORY = $oldRepository
}
