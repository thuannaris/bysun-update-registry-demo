[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $AppId,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [switch] $Demo
)
. (Join-Path $PSScriptRoot 'Registry.ps1')
$app = Get-App $AppId -Demo:$Demo
$null = Get-RegistryReleaseVersion $Version
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$adapter = Join-Path $script:RegistryRoot "apps/$AppId/Build.ps1"
$notes = Join-Path $script:RegistryRoot "apps/$AppId/notes/$Version.md"
if (!(Test-Path -LiteralPath $adapter -PathType Leaf) -or !(Test-Path -LiteralPath $notes -PathType Leaf)) {
    throw "The registered app needs its reviewed source adapter and notes for version $Version."
}
$staging = Join-Path ([IO.Path]::GetTempPath()) ('bysun-build-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $staging
try {
    & $adapter -Version $Version -StagingDirectory $staging
    if (!(Test-Path -LiteralPath (Join-Path $staging $app.entryPoint) -PathType Leaf)) {
        throw "Build is missing configured entry point $($app.entryPoint)."
    }
    $null = [IO.Directory]::CreateDirectory($output)
    $package = Join-Path $output "$AppId-$Version.zip"
    $archive = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $options = [IO.EnumerationOptions]::new()
        $options.RecurseSubdirectories = $true
        $options.AttributesToSkip = [IO.FileAttributes]::ReparsePoint
        [string[]]$files = [IO.Directory]::GetFiles($staging, '*', $options)
        [Array]::Sort($files, [StringComparer]::Ordinal)
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($staging, $file).Replace('\','/')
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $source = [IO.File]::OpenRead($file)
            try {
                $target = $entry.Open()
                try { $source.CopyTo($target) } finally { $target.Dispose() }
            } finally { $source.Dispose() }
        }
    } finally { $archive.Dispose() }
    $null = & (Join-Path $PSScriptRoot 'Get-PackageHash.ps1') -Package $package -EntryPoint $app.entryPoint
    Write-Host "Built and verified $package."
} finally {
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ([IO.Path]::GetFullPath($staging).StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $staging) -cmatch '\Abysun-build-[a-f0-9]{32}\z') {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
