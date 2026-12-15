# Shared helpers for the backup scripts. Dot-sourced; does nothing on its own.
# Paths are handled with the \\?\ prefix so that long version file names work in
# Windows PowerShell 5.1.

function Get-FullPath([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    return [IO.Path]::GetFullPath($full).TrimEnd('\')
}

function ConvertTo-LongPath([string]$FullPath) {
    if ($FullPath.StartsWith('\\?\')) { return $FullPath }
    if ($FullPath.StartsWith('\\')) { return '\\?\UNC\' + $FullPath.Substring(2) }
    return '\\?\' + $FullPath
}

# True when one folder is the other, or is inside it.
function Test-PathOverlap([string]$First, [string]$Second) {
    $a = $First + '\'
    $b = $Second + '\'
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or
           $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}

# Every file under $Root, as paths relative to it. Includes hidden files and .versions.
function Get-RelativeFile([string]$Root) {
    $longRoot = ConvertTo-LongPath ($Root + '\')
    $pending = New-Object 'System.Collections.Generic.Stack[string]'
    $pending.Push($longRoot)
    while ($pending.Count -gt 0) {
        foreach ($entry in [IO.Directory]::GetFileSystemEntries($pending.Pop())) {
            $attributes = [IO.File]::GetAttributes($entry)
            if ($attributes -band [IO.FileAttributes]::ReparsePoint) {
                # A link could lead anywhere, so stop instead of silently leaving it out.
                if ($attributes -band [IO.FileAttributes]::Directory) { throw "Linked folder found, not backed up: $entry" }
            }
            if ($attributes -band [IO.FileAttributes]::Directory) { $pending.Push($entry) }
            else { $entry.Substring($longRoot.Length) }
        }
    }
}

# Opens for reading without blocking the app from replacing the file while we read it.
function Open-SharedRead([string]$FullPath) {
    $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    return New-Object IO.FileStream((ConvertTo-LongPath $FullPath), [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
}

function Get-Sha256([string]$FullPath) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = Open-SharedRead $FullPath
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $sha.Dispose() }
}

# Copies one file to a new file (never over an existing one).
function Copy-NewFile([string]$From, [string]$To) {
    $target = ConvertTo-LongPath $To
    [void][IO.Directory]::CreateDirectory($target.Substring(0, $target.LastIndexOf('\')))
    $in = Open-SharedRead $From
    try {
        $out = New-Object IO.FileStream($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $in.CopyTo($out); $out.Flush($true) }
        finally { $out.Dispose() }
    }
    finally { $in.Dispose() }
    [IO.File]::SetLastWriteTimeUtc($target, [IO.File]::GetLastWriteTimeUtc((ConvertTo-LongPath $From)))
}

# The newest finished snapshot under <BackupRoot>\snapshots.
function Get-LatestSnapshot([string]$BackupRoot) {
    $folder = Join-Path $BackupRoot 'snapshots'
    if (-not (Test-Path -LiteralPath $folder)) { throw "No snapshots folder in $BackupRoot" }
    $latest = Get-ChildItem -LiteralPath $folder -Directory |
        Where-Object { $_.Name -match '^\d{8}-\d{6}$' } |
        Sort-Object Name | Select-Object -Last 1
    if (-not $latest) { throw "No finished snapshot in $folder" }
    return $latest.FullName
}

function Get-SevenZip {
    $exe = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "7-Zip is not installed ($exe not found)." }
    return $exe
}
