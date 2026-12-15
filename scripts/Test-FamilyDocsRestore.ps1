<#
.SYNOPSIS
Restores a backup into an empty scratch folder and checks every file's SHA-256.

.DESCRIPTION
Restores the newest snapshot (or -Snapshot, or an encrypted -Archive, for which
7-Zip asks for the password) into -ScratchPath, then compares what was restored
with the manifest. It also reports how the live library differs from the backup,
which is expected after later edits and does not fail the test. The live library
is only read. The restored copy is left in place; delete it when you are done.
Exits with code 1 if the restore does not match.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\Test-FamilyDocsRestore.ps1
#>
[CmdletBinding()]
param(
    [string]$BackupRoot = 'M:\Backups\FamilyDocs',
    [string]$Snapshot,
    [string]$Archive,
    [string]$ScratchPath = (Join-Path $env:TEMP ('FamilyDocs-restore-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [string]$Source = 'E:\FamilyDocs'
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'FamilyDocsBackup.Common.ps1')

try {
    $ScratchPath = Get-FullPath $ScratchPath
    $Source = Get-FullPath $Source
    $BackupRoot = Get-FullPath $BackupRoot
    if (Test-PathOverlap $ScratchPath $Source) { throw "The scratch folder must be away from the live library." }
    if (Test-PathOverlap $ScratchPath $BackupRoot) { throw "The scratch folder must be away from the backup." }
    if ((Test-Path -LiteralPath $ScratchPath) -and
        (-not (Test-Path -LiteralPath $ScratchPath -PathType Container) -or
         @(Get-ChildItem -LiteralPath $ScratchPath -Force).Count -gt 0)) {
        throw "The scratch folder is not empty: $ScratchPath"
    }
    [void][IO.Directory]::CreateDirectory($ScratchPath)
    $restored = Join-Path $ScratchPath 'files'

    if ($Archive) {
        $Archive = Get-FullPath $Archive
        Write-Host "Restoring $Archive into $ScratchPath"
        & (Get-SevenZip) x "-o$ScratchPath" $Archive
        if ($LASTEXITCODE -ne 0) { throw "7-Zip could not extract the archive (exit code $LASTEXITCODE)." }
        $manifest = @(Import-Csv -LiteralPath (Join-Path $ScratchPath 'manifest.csv') -Encoding UTF8)
    }
    else {
        if (-not $Snapshot) { $Snapshot = Get-LatestSnapshot $BackupRoot }
        $Snapshot = Get-FullPath $Snapshot
        Write-Host "Restoring $Snapshot into $ScratchPath"
        $manifest = @(Import-Csv -LiteralPath (Join-Path $Snapshot 'manifest.csv') -Encoding UTF8)
        $stored = Join-Path $Snapshot 'files'
        foreach ($relative in @(Get-RelativeFile $stored)) {
            Copy-NewFile (Join-Path $stored $relative) (Join-Path $restored $relative)
        }
    }
    if ($manifest.Count -eq 0) { throw "The manifest is empty." }

    $problems = @()
    $expected = @{}
    foreach ($item in $manifest) {
        $expected[$item.Path] = $item.SHA256
        $file = Join-Path $restored $item.Path
        if (-not [IO.File]::Exists((ConvertTo-LongPath $file))) { $problems += "missing: $($item.Path)" }
        elseif ((Get-Sha256 $file) -ne $item.SHA256) { $problems += "different: $($item.Path)" }
    }
    foreach ($relative in @(Get-RelativeFile $restored)) {
        if (-not $expected.ContainsKey($relative)) { $problems += "not in manifest: $relative" }
    }

    if (Test-Path -LiteralPath $Source -PathType Container) {
        $live = @(Get-RelativeFile $Source | Where-Object { $_ -notmatch '\.tmp-[0-9a-f]{32}$' })
        $same = 0; $changed = 0; $new = 0
        foreach ($relative in $live) {
            if (-not $expected.ContainsKey($relative)) { $new++ }
            elseif ((Get-Sha256 (Join-Path $Source $relative)) -eq $expected[$relative]) { $same++ }
            else { $changed++ }
        }
        $gone = $expected.Count - $same - $changed
        Write-Host "Live library compared with this backup: $same identical, $changed changed, $new new, $gone no longer there."
    }

    if ($problems.Count -gt 0) {
        $problems | ForEach-Object { Write-Host "  $_" }
        throw "$($problems.Count) problem(s) in the restored copy."
    }
    Write-Host "RESTORE TEST PASSED: $($manifest.Count) files match their SHA-256 hashes. Restored copy: $ScratchPath"
    exit 0
}
catch {
    Write-Host "RESTORE TEST FAILED: $($_.Exception.Message)"
    exit 1
}
