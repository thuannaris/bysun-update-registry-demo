[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $AppId,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $Commit,
    [Parameter(Mandatory)][string] $Package,
    [Parameter(Mandatory)][string] $PublicKeyPath,
    [switch] $Demo
)
. (Join-Path $PSScriptRoot 'Registry.ps1')
. (Join-Path $PSScriptRoot 'GitHub.ps1')

function Invoke-RegistryRelease {
    $app = Get-App $AppId -Demo:$Demo
    if ($Demo) { $script:RegistryBranch = 'bysun-demo-registry' }
    if ($Commit -cnotmatch '\A[0-9a-f]{40}\z') { throw 'A full Git commit SHA is required.' }
    if (!$env:BYSUN_MANIFEST_PRIVATE_KEY_PEM) { throw 'Signing secret is missing.' }
    $channel = Get-RegistryReleaseVersion $Version
    $packagePath = (Resolve-Path -LiteralPath $Package).Path
    $assetName = "$AppId-$Version.zip"
    if ([IO.Path]::GetFileName($packagePath) -cne $assetName) { throw 'Package filename does not match AppId and version.' }
    $stats = & (Join-Path $PSScriptRoot 'Get-PackageHash.ps1') -Package $packagePath -EntryPoint $app.entryPoint
    $tag = "$AppId-v$Version"
    $repository = $env:GITHUB_REPOSITORY
    if ($repository -cnotmatch '\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z') { throw 'Invalid GitHub repository.' }
    $url = "https://github.com/$repository/releases/download/$tag/$assetName"
    $notePath = Join-Path $script:RegistryRoot "apps/$AppId/notes/$Version.md"
    $notes = (Get-Content -LiteralPath $notePath -Raw).Trim()
    if (!$notes -or $notes.Length -gt 32768) { throw 'Missing or oversized release notes.' }
    $publicKey = Get-Content -LiteralPath $PublicKeyPath -Raw
    $state = Get-RegistryState $publicKey

    $next = [Collections.Generic.List[object]]::new()
    foreach ($previous in $state.releases) {
        if ($previous.appId -cne $AppId) { $next.Add($previous); continue }
        $order = Compare-SemVer $Version $previous.version
        if (($previous.channel -ceq $channel -or $previous.channel -ceq 'stable') -and $order -le 0) {
            throw 'Version does not advance the current channel and Stable floor.'
        }
        if ($previous.channel -cne $channel -and !($channel -ceq 'stable' -and $order -ge 0)) { $next.Add($previous) }
    }
    $next.Add([ordered]@{
        appId = $AppId; version = $Version; channel = $channel; releaseNotes = $notes
        packageUrl = $url; sha256 = $stats.sha256; packageSize = $stats.packageSize; expandedSize = $stats.expandedSize
    })

    # Check the configured key pair before touching GitHub, then sign the final catalog after verified upload.
    $payload = $script:Utf8.GetBytes((Get-NewPayload $next.ToArray()))
    $null = New-SignedManifest $payload $publicKey $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM
    Publish-GitHubRelease $tag $Commit $notes ($channel -ceq 'beta') $packagePath $assetName $url $stats
    $payload = $script:Utf8.GetBytes((Get-NewPayload $next.ToArray()))
    $signed = New-SignedManifest $payload $publicKey $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM
    Publish-RegistryManifest $signed $state.sha
    Write-Host "Published $tag and updated $script:RegistryBranch/manifest.json."
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-RegistryRelease }
