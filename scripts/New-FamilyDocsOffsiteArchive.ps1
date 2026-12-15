<#
.SYNOPSIS
Packs the newest snapshot into an AES-256 encrypted 7-Zip file for off-site keeping.

.DESCRIPTION
Uploads nothing. 7-Zip asks for the password twice: once to encrypt and once to
test the result, which catches a mistyped password. The password is never put on
the command line or saved. File names inside the archive are encrypted too.
Without the password the archive cannot be opened, so keep it somewhere safe
that is not on this PC. Exits with code 1 on failure.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\New-FamilyDocsOffsiteArchive.ps1
#>
[CmdletBinding()]
param(
    [string]$BackupRoot = 'M:\Backups\FamilyDocs',
    [string]$OutputFolder = 'M:\Backups\FamilyDocs\offsite'
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'FamilyDocsBackup.Common.ps1')

try {
    $sevenZip = Get-SevenZip
    $snapshot = Get-LatestSnapshot (Get-FullPath $BackupRoot)
    $OutputFolder = Get-FullPath $OutputFolder
    [void][IO.Directory]::CreateDirectory($OutputFolder)

    $final = Join-Path $OutputFolder ('FamilyDocs-' + (Split-Path $snapshot -Leaf) + '.7z')
    $partial = "$final.partial"
    if ((Test-Path -LiteralPath $final) -or (Test-Path -LiteralPath $partial)) {
        throw "Already exists, not overwriting: $final (or its .partial)"
    }

    Push-Location -LiteralPath $snapshot
    try { & $sevenZip a -t7z -mhe=on -p $partial files manifest.csv }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "7-Zip failed to create the archive (exit code $LASTEXITCODE)." }

    Write-Host "Type the same password again to test the archive."
    & $sevenZip t $partial
    if ($LASTEXITCODE -ne 0) { throw "The archive did not pass its test. Left as $partial; delete it and run again." }

    [IO.File]::Move($partial, $final)
    Write-Host "Encrypted archive ready: $final"
    exit 0
}
catch {
    Write-Host "ARCHIVE FAILED: $($_.Exception.Message)"
    exit 1
}
