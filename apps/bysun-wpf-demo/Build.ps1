param([Parameter(Mandatory)][string] $Version, [Parameter(Mandatory)][string] $StagingDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/BYSUN.Demo.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained false "-p:Version=$Version" -o $StagingDirectory
if ($LASTEXITCODE) { throw 'BYSUN Demo WPF publish failed.' }
$exe = Join-Path $StagingDirectory 'BYSUN.Demo.exe'
$dll = Join-Path $StagingDirectory 'BYSUN.Demo.dll'
if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or !(Test-Path -LiteralPath $dll -PathType Leaf)) {
    throw 'The WPF executable or assembly is missing.'
}
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion -cne $Version) {
    throw 'The published WPF assembly reports a different version.'
}
Write-Host "Verified Windows WPF binaries with embedded version $Version."
