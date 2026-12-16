function Invoke-RegistryGitHub {
    param([string] $Method, [string] $Path, $Body, [string] $File, [switch] $AllowMissing)
    if ($env:GITHUB_REPOSITORY -cnotmatch '\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z' -or !$env:GH_TOKEN) {
        throw 'GitHub repository or Actions token is missing.'
    }
    $repository = $env:GITHUB_REPOSITORY
    $base = if ($File) { "https://uploads.github.com/repos/$repository" } else { "https://api.github.com/repos/$repository" }
    $request = @{
        Method = $Method
        Uri = "$base$Path"
        Headers = @{
            Authorization = "Bearer $($env:GH_TOKEN)"
            Accept = 'application/vnd.github+json'
            'X-GitHub-Api-Version' = '2022-11-28'
        }
        MaximumRedirection = 0
        SkipHttpErrorCheck = $true
        TimeoutSec = $(if ($File) { 900 } else { 60 })
    }
    if ($File) {
        $request.InFile = $File
        $request.ContentType = 'application/zip'
    } elseif ($null -ne $Body) {
        $request.Body = $script:Utf8.GetBytes(($Body | ConvertTo-Json -Depth 8 -Compress))
        $request.ContentType = 'application/json'
    }
    $response = Invoke-WebRequest @request
    if ($AllowMissing -and $response.StatusCode -eq 404) { return $null }
    if ($response.StatusCode -lt 200 -or $response.StatusCode -ge 300) {
        throw "GitHub $Method failed with HTTP $($response.StatusCode) for the registry operation."
    }
    if ($response.Content) { Read-RegistryJson $response.Content }
}

function Get-RegistryState([string] $PublicKey) {
    $repo = Invoke-RegistryGitHub GET ''
    if ($repo.private -ne $false -or $repo.visibility -ne 'public') {
        throw 'A public GitHub repository is required for token-free updates.'
    }
    $branch = $script:RegistryBranch
    $null = Invoke-RegistryGitHub GET "/git/ref/heads/$branch"
    $current = Invoke-RegistryGitHub GET "/contents/manifest.json?ref=$branch" -AllowMissing
    if (!$current) {
        $history = Invoke-RegistryGitHub GET "/commits?path=manifest.json&sha=$branch&per_page=1"
        if ($history.Count) { throw 'A previously published manifest is missing. Restore the branch before publishing.' }
        return @{ sha = $null; releases = @() }
    }
    if ($current.encoding -ne 'base64' -or !$current.sha) { throw 'Registry manifest content is unreadable.' }
    $bytes = [Convert]::FromBase64String($current.content)
    $payload = Read-SignedManifest $bytes $PublicKey -AllowExpired
    @{ sha = $current.sha; releases = $payload.releases }
}

function Publish-RegistryManifest([byte[]] $Bytes, [string] $PreviousSha) {
    $body = @{
        message = 'Publish signed BYSUN update manifest'
        branch = $script:RegistryBranch
        content = [Convert]::ToBase64String($Bytes)
    }
    if ($PreviousSha) { $body.sha = $PreviousSha }
    $null = Invoke-RegistryGitHub PUT '/contents/manifest.json' -Body $body
}

function Get-ExistingRelease([string] $Tag) {
    $existing = Invoke-RegistryGitHub GET "/releases/tags/$Tag" -AllowMissing
    if ($existing) { return $existing }

    # Drafts may be absent from the by-tag endpoint. The list endpoint includes drafts for this writer.
    for ($page = 1; $page -le 500; $page++) {
        $batch = Invoke-RegistryGitHub GET "/releases?per_page=100&page=$page"
        $found = @($batch | Where-Object { $_.tag_name -ceq $Tag })
        if ($found.Count -gt 1) { throw 'Multiple GitHub Releases claim the same tag.' }
        if ($found.Count -eq 1) { return $found[0] }
        if ($batch.Count -lt 100) { return $null }
    }
    throw 'Release inventory too large to verify draft uniqueness.'
}

function Assert-ReleaseAsset($Asset, [string] $Name, [string] $Url, $Stats) {
    if ($Asset.name -cne $Name -or ($Url -and $Asset.browser_download_url -cne $Url) -or
        $Asset.state -ne 'uploaded' -or $Asset.size -ne $Stats.packageSize -or
        $Asset.digest -cne "sha256:$($Stats.sha256)") {
        throw 'GitHub Release asset identity, state, length or SHA-256 differs from the verified ZIP.'
    }
}

function Get-VerifiedAssets([long] $Id, [string] $Name, [string] $Url, $Stats) {
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        $assets = Invoke-RegistryGitHub GET "/releases/$Id/assets?per_page=100"
        if ($assets.Count -gt 1) { throw 'A BYSUN Release must contain exactly one package asset.' }
        if ($assets.Count -eq 1 -and $assets[0].digest) {
            Assert-ReleaseAsset $assets[0] $Name $Url $Stats
            return $assets[0]
        }
        if ($attempt -lt 5) { Start-Sleep -Seconds 2 }
    }
    throw 'GitHub has not confirmed a complete Release asset and digest.'
}

function Assert-GitTag([string] $Tag, [string] $Commit) {
    $ref = Invoke-RegistryGitHub GET "/git/ref/tags/$Tag"
    if ($ref.object.type -cne 'commit' -or $ref.object.sha -cne $Commit) {
        throw 'Release tag does not point to the selected source commit.'
    }
}

function Publish-GitHubRelease([string] $Tag, [string] $Commit, [string] $Notes, [bool] $Beta,
    [string] $PackagePath, [string] $AssetName, [string] $PackageUrl, $Stats) {
    $marker = "BYSUN-REGISTRY-v1 commit=$Commit sha256=$($Stats.sha256)"
    $body = "$Notes`n`n<!-- $marker -->"
    $release = Get-ExistingRelease $Tag
    if (!$release) {
        $tagRef = Invoke-RegistryGitHub GET "/git/ref/tags/$Tag" -AllowMissing
        if ($tagRef) { throw 'Git tag already exists without a Registry Release.' }
        $release = Invoke-RegistryGitHub POST '/releases' -Body @{
            tag_name = $Tag; target_commitish = $Commit; name = $Tag; body = $body
            draft = $true; prerelease = $Beta; make_latest = 'false'
        }
    }
    if ($release.tag_name -cne $Tag -or $release.body -cne $body -or $release.prerelease -ne $Beta) {
        throw 'An existing Release conflicts with the selected AppId, source or ZIP.'
    }
    $id = [long]$release.id
    if ($release.draft) {
        $assets = Invoke-RegistryGitHub GET "/releases/$id/assets?per_page=100"
        if ($assets.Count -eq 0) {
            $encoded = [uri]::EscapeDataString($AssetName)
            $null = Invoke-RegistryGitHub POST "/releases/$id/assets?name=$encoded" -File $PackagePath
        }
        $null = Get-VerifiedAssets $id $AssetName '' $Stats
        $tagRef = Invoke-RegistryGitHub GET "/git/ref/tags/$Tag" -AllowMissing
        if ($tagRef) { Assert-GitTag $Tag $Commit }
        $release = Invoke-RegistryGitHub PATCH "/releases/$id" -Body @{ draft = $false; make_latest = 'false' }
        if ($release.draft -ne $false) { throw 'GitHub did not publish the draft.' }
    }
    Assert-GitTag $Tag $Commit
    $null = Get-VerifiedAssets $id $AssetName $PackageUrl $Stats
}
