<#
.SYNOPSIS
Copies the Family Docs library, including .versions, into a new dated snapshot.

.DESCRIPTION
Only reads from the source. Every run makes a new folder
<Destination>\snapshots\<yyyyMMdd-HHmmss> holding files\ and manifest.csv
(path, size and SHA-256 of each file). Nothing from earlier runs is changed or
removed. A run that fails leaves a folder ending in .partial, which the other
scripts ignore. Exits with code 1 on failure.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\Backup-FamilyDocs.ps1
#>
[CmdletBinding()]
param(
    [string]$Source = 'E:\FamilyDocs',
    [string]$Destination = 'M:\Backups\FamilyDocs'
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'FamilyDocsBackup.Common.ps1')

$log = $null
function Write-Log([string]$Message) {
    $line = '{0}  {1}' -f (Get-Date -Format 's'), $Message
    Write-Host $line
    if ($log) { Add-Content -LiteralPath $log -Value $line -Encoding UTF8 }
}

try {
    $Source = Get-FullPath $Source
    $Destination = Get-FullPath $Destination
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { throw "Source folder not found: $Source" }
    if (Test-PathOverlap $Source $Destination) { throw "Source and destination must not contain each other." }

    [void][IO.Directory]::CreateDirectory($Destination)
    $log = Join-Path $Destination 'backup.log'

    # The app writes "<name>.tmp-<32 hex>" and then renames it; skip those half-written files.
    $files = @(Get-RelativeFile $Source | Where-Object { $_ -notmatch '\.tmp-[0-9a-f]{32}$' } | Sort-Object)
    if ($files.Count -eq 0) { throw "No files in $Source. Not making an empty backup." }

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $final = Join-Path $Destination "snapshots\$stamp"
    $partial = "$final.partial"
    if ((Test-Path -LiteralPath $final) -or (Test-Path -LiteralPath $partial)) { throw "Snapshot $stamp already exists." }
    [void][IO.Directory]::CreateDirectory((Join-Path $partial 'files'))

    Write-Log "Backup of $Source started ($($files.Count) files)."
    $bytes = 0
    $manifest = foreach ($relative in $files) {
        $copy = Join-Path $partial "files\$relative"
        Copy-NewFile (Join-Path $Source $relative) $copy
        # Hash the copy, then check the original still matches it.
        $hash = Get-Sha256 $copy
        if ($hash -ne (Get-Sha256 (Join-Path $Source $relative))) {
            throw "Copy does not match the original (changed during the backup?): $relative"
        }
        $length = (New-Object IO.FileInfo((ConvertTo-LongPath $copy))).Length
        $bytes += $length
        [pscustomobject]@{ Path = $relative; Length = $length; SHA256 = $hash }
    }
    $manifest | Export-Csv -LiteralPath (Join-Path $partial 'manifest.csv') -NoTypeInformation -Encoding UTF8
    [IO.Directory]::Move($partial, $final)

    Write-Log "Backup finished: $($files.Count) files, $bytes bytes, $final"
    exit 0
}
catch {
    Write-Log "BACKUP FAILED: $($_.Exception.Message)"
    exit 1
}
