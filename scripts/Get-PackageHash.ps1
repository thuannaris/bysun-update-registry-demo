[CmdletBinding()]
param([Parameter(Mandatory)][string] $Package, [string] $EntryPoint)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Package
if ($file.Length -le 0 -or $file.Length -ge 2GB) { throw 'Release asset must be between 1 byte and 2 GiB exclusive.' }
$zip = [IO.Compression.ZipFile]::OpenRead($file.FullName)
try {
    if ($zip.Entries.Count -lt 1 -or $zip.Entries.Count -gt 20000) { throw 'ZIP entry count out of range.' }
    $expanded = [long]0
    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $hasEntryPoint = !$EntryPoint
    foreach ($entry in $zip.Entries) {
        $directory = $entry.FullName.EndsWith('/')
        $name = $entry.FullName.TrimEnd('/')
        $parts = $name.Split('/')
        if ($name.Length -gt 1024 -or $parts.Count -gt 32 -or
            $parts[0] -ieq '.bysun-version' -or !$paths.Add($name) -or
            ($entry.ExternalAttributes -band 0x400) -or
            (($entry.ExternalAttributes -shr 16) -band 0xF000) -notin @(0, $(if ($directory) { 0x4000 } else { 0x8000 }))) {
            throw 'Unsafe or duplicate ZIP entry.'
        }
        foreach ($part in $parts) {
            $stem = $part.Split('.')[0].TrimEnd(' ')
            if (!$part -or $part.Length -gt 255 -or $part -match '[<>:"/\\|?*\x00-\x1f]|[ .]$' -or
                $stem -match '\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z') {
                throw 'ZIP entry cannot be installed on Windows.'
            }
        }
        if ($directory -and $entry.Length) { throw 'Unexpected content in ZIP directory entry.' }
        if (!$directory -and $name -ceq $EntryPoint) { $hasEntryPoint = $true }
        $expanded += $entry.Length
    }
    if (!$hasEntryPoint) { throw 'ZIP is missing its AppId entry point.' }
    if ($expanded -le 0) { throw 'ZIP is empty.' }
} finally { $zip.Dispose() }
[ordered]@{
    sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    packageSize = $file.Length
    expandedSize = $expanded
}
