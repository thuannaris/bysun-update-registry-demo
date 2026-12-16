[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PayloadPath,
    [Parameter(Mandatory)][string] $PublicKeyPath,
    [Parameter(Mandatory)][string] $OutputPath
)
. (Join-Path $PSScriptRoot 'Registry.ps1')
if (!$env:BYSUN_MANIFEST_PRIVATE_KEY_PEM) { throw 'Signing secret is missing.' }
$bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $PayloadPath).Path)
$publicKey = Get-Content -LiteralPath $PublicKeyPath -Raw
$signed = New-SignedManifest $bytes $publicKey $env:BYSUN_MANIFEST_PRIVATE_KEY_PEM
$stream = [IO.File]::Open($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath),
    [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try { $stream.Write($signed, 0, $signed.Length) } finally { $stream.Dispose() }
