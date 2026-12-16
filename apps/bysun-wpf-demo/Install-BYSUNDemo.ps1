#requires -Version 7.5
[CmdletBinding()]
param(
    [string] $InstallRoot = "$env:LOCALAPPDATA\BYSUN\Demo",
    [string] $Package = (Join-Path $PSScriptRoot 'bysun-wpf-demo-1.0.0.zip'),
    [string] $SignedManifest = (Join-Path $PSScriptRoot 'manifest-1.0.0.json'),
    [string] $PublicKey = (Join-Path $PSScriptRoot 'demo.public.pem'),
    [string] $Bootstrapper = (Join-Path $PSScriptRoot 'BYSUN.Update.Bootstrapper.exe'),
    [string] $ManifestUrl = 'https://raw.githubusercontent.com/thuannaris/bysun-update-registry-demo/bysun-demo-registry/manifest.json',
    [string] $UpdatePublicKey,
    [string] $ToolsDirectory = (Join-Path $PSScriptRoot 'tools')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'This first-install demonstration package targets Windows x64.'
}
. (Join-Path $ToolsDirectory 'Registry.ps1')
$trustedKey = Get-Content -LiteralPath $PublicKey -Raw
$bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $SignedManifest).Path)
$snapshot = Read-SignedManifest $bytes $trustedKey -AllowExpired
$entry = @($snapshot.releases | Where-Object { $_.appId -ceq 'bysun-wpf-demo' -and $_.version -ceq '1.0.0' -and $_.channel -ceq 'stable' })
if ($entry.Count -ne 1) { throw 'The signed snapshot does not describe BYSUN Demo 1.0.0 Stable.' }
$stats = & (Join-Path $ToolsDirectory 'Get-PackageHash.ps1') -Package $Package -EntryPoint 'BYSUN.Demo.exe'
if ($stats.sha256 -ine $entry[0].sha256 -or $stats.packageSize -ne $entry[0].packageSize -or
    $stats.expandedSize -ne $entry[0].expandedSize) {
    throw 'The baseline package does not match its signed manifest.'
}
$uri = [uri]$ManifestUrl
if (!$uri.IsAbsoluteUri -or $uri.Scheme -cne 'https' -or $uri.UserInfo -or $uri.Fragment) {
    throw 'The update URL must use HTTPS.'
}
$feedKey = if ($UpdatePublicKey) { Get-Content -LiteralPath $UpdatePublicKey -Raw } else { $trustedKey }
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallRoot)
if (Test-Path -LiteralPath $root) { throw 'InstallRoot already exists. Choose a new installation directory.' }
$parent = [IO.Path]::GetDirectoryName($root)
if (!$parent) { throw 'A dedicated installation directory is required.' }
$pending = Join-Path $parent ('.bysun-demo-install-' + [guid]::NewGuid().ToString('N'))
$updater = Join-Path $pending 'Updater'
$current = Join-Path $pending 'Current'
$null = [IO.Directory]::CreateDirectory($updater)
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Package).Path, $current)
Copy-Item -LiteralPath $Bootstrapper -Destination (Join-Path $updater 'BYSUN.Update.Bootstrapper.exe')
[IO.File]::WriteAllText((Join-Path $current '.bysun-version'), '1.0.0')
$settings = [ordered]@{
    appId = 'bysun-wpf-demo'
    channel = 'stable'
    manifestUrl = $uri.AbsoluteUri
    publicKeyPem = $feedKey
    entryPoint = 'BYSUN.Demo.exe'
} | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $updater 'update-config.json'), $settings)
[IO.Directory]::Move($pending, $root)
Write-Host "Verified and installed BYSUN Demo 1.0.0 in $root"
Write-Host (Join-Path $root 'Current/BYSUN.Demo.exe')
