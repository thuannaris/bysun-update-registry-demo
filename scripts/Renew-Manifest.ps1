[CmdletBinding()]
param([Parameter(Mandatory)][string] $PublicKeyPath)
. (Join-Path $PSScriptRoot 'Registry.ps1')
. (Join-Path $PSScriptRoot 'GitHub.ps1')
if (!$env:BYSUN_MANIFEST_PRIVATE_KEY_PEM) { throw 'Signing secret is missing.' }
$publicKey = Get-Content -LiteralPath $PublicKeyPath -Raw
$state = Get-RegistryState $publicKey
if (!$state.sha) { throw 'Publish the first release before renewing an existing manifest.' }
$payload = $script:Utf8.GetBytes((Get-NewPayload $state.releases))
$signed = New-SignedManifest $payload $publicKey $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM
Publish-RegistryManifest $signed $state.sha
