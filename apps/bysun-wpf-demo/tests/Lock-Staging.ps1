#requires -Version 7.5
[CmdletBinding()]
param([Parameter(Mandatory)][string] $InstallRoot, [int] $TimeoutSeconds = 45)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This real file-sharing test requires Windows.' }
Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class DemoWindowsShareLock
{
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle Open(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
}
"@
$root = (Resolve-Path -LiteralPath $InstallRoot).Path
$staging = Join-Path $root '.bysun-staging'
$log = Join-Path $root '.bysun/update.log'
if (Test-Path -LiteralPath $staging) { throw 'Use a fresh test installation with no staging directory.' }
$watcher = [IO.FileSystemWatcher]::new($root, '.bysun-staging')
$watcher.NotifyFilter = [IO.NotifyFilters]::DirectoryName
$lock = $null
try {
    Write-Output 'READY: waiting to take a real Windows directory handle on new staging.'
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (![IO.Directory]::Exists($staging)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'The real installer did not create staging in time.' }
        $null = $watcher.WaitForChanged([IO.WatcherChangeTypes]::Created, 100)
    }
    $lock = [DemoWindowsShareLock]::Open($staging, 1, 3, [IntPtr]::Zero, 3, 0x02000000, [IntPtr]::Zero)
    if ($lock.IsInvalid) { throw "Windows refused the staging handle ($([Runtime.InteropServices.Marshal]::GetLastWin32Error()))." }
    Write-Output 'LOCKED: Windows staging directory is open without FILE_SHARE_DELETE.'
    do {
        Start-Sleep -Milliseconds 30
        $lines = if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Raw } else { '' }
        if ($lines -match 'Previous installation restored\.') {
            if ((Get-Content -LiteralPath (Join-Path $root 'Current/.bysun-version') -Raw).Trim() -cne '1.0.0') {
                throw 'Rollback log was present but the old version marker was not restored.'
            }
            Write-Output 'PASS: Bootstrapper rolled back the failed directory move to version 1.0.0.'
            return
        }
        if ($lines -match 'Installed bysun-wpf-demo 1\.1\.0\.') { throw 'Windows did not enforce the intended staging lock.' }
    } until ([DateTime]::UtcNow -ge $deadline)
    throw 'No rollback was observed before timeout.'
} finally {
    if ($lock) { $lock.Dispose() }
    $watcher.Dispose()
}
