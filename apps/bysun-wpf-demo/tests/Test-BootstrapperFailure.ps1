#requires -Version 7.5
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $InstallRoot,
    [Parameter(Mandatory)][string] $Manifest,
    [Parameter(Mandatory)][string] $Package,
    [Parameter(Mandatory)][ValidateSet('BadHash','BadSignature','Rollback')][string] $Case
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $InstallRoot).Path
$current = Join-Path $root 'Current'
$exe = Join-Path $current 'BYSUN.Demo.exe'
$bootstrapper = Join-Path $root 'Updater/BYSUN.Update.Bootstrapper.exe'
$versionFile = Join-Path $current '.bysun-version'
if ((Get-Content -LiteralPath $versionFile -Raw).Trim() -cne '1.0.0') {
    throw 'Use a fresh, installed version 1.0.0 for the failure case.'
}
$before = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$jobId = [guid]::NewGuid().ToString('N')
$job = Join-Path $root ".bysun/jobs/$jobId"
$null = [IO.Directory]::CreateDirectory($job)
$pendingManifest = Join-Path $job 'manifest.json'
$pendingPackage = Join-Path $job 'package.zip'
Copy-Item -LiteralPath $Manifest -Destination $pendingManifest
Copy-Item -LiteralPath $Package -Destination $pendingPackage

if ($Case -eq 'BadHash') {
    $file = [IO.File]::Open($pendingPackage, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite)
    try {
        $position = [long]($file.Length / 2)
        $file.Position = $position
        $value = $file.ReadByte()
        if ($value -eq -1) { throw 'Unable to alter the test package.' }
        $file.Position = $position
        $file.WriteByte([byte]($value -bxor 1))
    } finally { $file.Dispose() }
} elseif ($Case -eq 'BadSignature') {
    $envelope = Get-Content -LiteralPath $pendingManifest -Raw | ConvertFrom-Json
    $signature = [Convert]::FromBase64String($envelope.signature)
    $signature[0] = [byte]($signature[0] -bxor 1)
    $envelope.signature = [Convert]::ToBase64String($signature)
    $envelope | ConvertTo-Json -Compress | Set-Content -LiteralPath $pendingManifest -Encoding utf8NoBOM
}

$lockWorker = $null
try {
    if ($Case -eq 'Rollback') {
        $lockInfo = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
        $lockInfo.UseShellExecute = $false
        $lockInfo.CreateNoWindow = $true
        $lockInfo.RedirectStandardOutput = $true
        foreach ($arg in @('-NoProfile','-File',(Join-Path $PSScriptRoot 'Lock-Staging.ps1'),
            '-InstallRoot',$root,'-TimeoutSeconds','45')) {
            $lockInfo.ArgumentList.Add($arg)
        }
        $lockWorker = [Diagnostics.Process]::Start($lockInfo)
        $ready = $lockWorker.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
        if ($ready -notlike 'READY:*') { throw "The lock watcher did not start: $ready" }
        Write-Output $ready
    }

    # A finished process identity exercises the same Bootstrapper CLI as a WPF handoff after the host has exited.
    $hostInfo = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    $hostInfo.UseShellExecute = $false
    $hostInfo.CreateNoWindow = $true
    foreach ($arg in @('-NoProfile','-Command','Start-Sleep -Milliseconds 350')) { $hostInfo.ArgumentList.Add($arg) }
    $hostProcess = [Diagnostics.Process]::Start($hostInfo)
    try {
        $exitedPid = $hostProcess.Id
        $ticks = $hostProcess.StartTime.ToUniversalTime().Ticks
        if (!$hostProcess.WaitForExit(10000)) { throw 'Test host did not exit.' }
    } finally { $hostProcess.Dispose() }

    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path (Split-Path -Parent $root) 'bundles'
    $bootstrapInfo = [Diagnostics.ProcessStartInfo]::new($bootstrapper)
    $bootstrapInfo.UseShellExecute = $false
    $bootstrapInfo.CreateNoWindow = $true
    $bootstrapInfo.RedirectStandardError = $true
    foreach ($arg in @('apply',$jobId,[string]$exitedPid,[string]$ticks)) { $bootstrapInfo.ArgumentList.Add($arg) }
    $worker = [Diagnostics.Process]::Start($bootstrapInfo)
    try {
        $read = $worker.StandardError.ReadToEndAsync()
        if (!$worker.WaitForExit(45000)) { throw 'Bootstrapper did not finish the failure case.' }
        $output = $read.GetAwaiter().GetResult()
        $output.TrimEnd() | Write-Output
        if ($worker.ExitCode -ne 1) { throw "Expected Bootstrapper exit code 1, got $($worker.ExitCode)." }
    } finally { $worker.Dispose() }

    if ($lockWorker) {
        if (!$lockWorker.WaitForExit(15000)) { throw 'The rollback watcher did not finish.' }
        $lockWorker.StandardOutput.ReadToEnd().TrimEnd() | Write-Output
        if ($lockWorker.ExitCode -ne 0) { throw 'The native staging lock did not verify rollback.' }
    }
    $expected = switch ($Case) {
        'BadHash' { 'Package SHA-256 differs from the signed manifest' }
        'BadSignature' { 'Manifest signature is invalid' }
        'Rollback' { 'Previous installation restored' }
    }
    if ($output -notmatch [regex]::Escape($expected)) { throw "Bootstrapper did not report the expected failure: $expected." }
    $after = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
    if ($before -cne $after -or $version -cne '1.0.0') { throw 'Failure did not preserve the installed baseline.' }
    Write-Output "PASS: $Case retained EXE SHA-256 $after and .bysun-version $version."
} finally {
    if ($lockWorker) {
        if (!$lockWorker.HasExited) { $lockWorker.Kill() }
        $lockWorker.Dispose()
    }
}
