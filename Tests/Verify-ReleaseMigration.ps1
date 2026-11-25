[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [string]$Public200Directory,
    [string]$Public115Directory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts/ReleaseArtifactPolicy.ps1')
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$version = '2.0.2'
$smoke = Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64/UpdateCenter.SmokeTests.exe'
$windowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$scratch = [IO.Directory]::CreateTempSubdirectory('UpdateCenter.ReleaseMigration.').FullName
$oldFixtures = $env:UPDATECENTER_FUTURE_FIXTURES

function Run-Smoke([string[]]$Options, [string]$FinalPass) {
    $output = @(& $smoke @Options)
    $exitCode = $LASTEXITCODE
    $output
    if ($exitCode -ne 0 -or "PASS $FinalPass" -notin $output) {
        throw "Migration test did not finish: $($Options[0])"
    }
}

function Get-PublicDirectory([string]$Directory, [string]$Version) {
    if ($Directory) { return (Resolve-Path -LiteralPath $Directory).Path }
    $dest = New-Item -ItemType Directory -Path (Join-Path $scratch "public-$Version")
    foreach ($exe in "UpdateCenter-v$Version-Portable.exe", "UpdateCenter-Setup-v$Version.exe") {
        foreach ($name in $exe, "$exe.sha256") {
            Invoke-WebRequest -Uri "https://github.com/Illidan0S/UpdateCenter/releases/download/v$Version/$name" -OutFile (Join-Path $dest $name)
        }
    }
    return $dest.FullName
}

try {
    Confirm-ReleaseAssets $candidate $version approved
    $public115 = Get-PublicDirectory $Public115Directory '1.1.5'
    $public200 = Get-PublicDirectory $Public200Directory '2.0.0'
    $legacyFiles = @{
        'UpdateCenter-v1.1.5-Portable.exe' = '00912E56944F84B243ECF0F126CA2E67055F9BD3D1EAC98567E42636A198F826'
        'UpdateCenter-Setup-v1.1.5.exe' = '91B3F3A8A75B7A199C19B6F1B9D5A496A7DC7BAA5D4B54C8446F5D434E74EB54'
        'UpdateCenter-v1.1.5-Portable.exe.sha256' = 'CF4854A83411CA1D90A99094EFF86E09FFF5939DFD809D830160D0208380E2DB'
        'UpdateCenter-Setup-v1.1.5.exe.sha256' = '51FF1F027377F362E5B8EFAA3B09BBA8CE21BD4808D2ADAC2299C687C92F2D70'
    }
    foreach ($name in $legacyFiles.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $public115 $name)).Hash -cne $legacyFiles[$name]) {
            throw "Unexpected published v1.1.5 file: $name"
        }
    }
    & (Join-Path $PSScriptRoot 'Verify-Public200Candidate.ps1') -PublicDirectory $public200 -CandidateDirectory $candidate

    $previous = Join-Path $public115 'UpdateCenter-v1.1.5-Portable.exe'
    Run-Smoke @('--app-update-detection') 'PendingOfferSurvivesCooldownAndManualCheck'
    Run-Smoke @('--self-update-migration', $previous) 'Legacy115SettingsAndHistorySurviveInPlaceUpdate'
    Run-Smoke @('--legacy-portable-202', $previous, $candidate) 'LegacyCommitsOnlyAfterStartupConfirmation'
    Run-Smoke @('--unsigned-update-authorization', (Join-Path $candidate "UpdateCenter-v$version-update.json")) 'TamperedMarkerRejectedByProductionReader'

    # The PowerShell 5.1 Setup predicate is exercised as data. No Setup is started.
    $predecessors = New-Item -ItemType Directory -Path (Join-Path $scratch 'predecessors')
    foreach ($item in @(@{Dir=$public115; Version='1.1.5'}, @{Dir=$public200; Version='2.0.0'})) {
        foreach ($name in "UpdateCenter-v$($item.Version)-Portable.exe", "UpdateCenter-Setup-v$($item.Version).exe") {
            foreach ($asset in $name, "$name.sha256") {
                Copy-Item -LiteralPath (Join-Path $item.Dir $asset) -Destination $predecessors.FullName
            }
        }
    }
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'UnsignedSetupRelease.Tests.ps1') -CandidateDirectory $candidate -PredecessorDirectory $predecessors.FullName
    if ($LASTEXITCODE -ne 0) { throw 'Setup compatibility verification failed.' }

    $env:UPDATECENTER_FUTURE_FIXTURES = Join-Path $scratch 'future'
    & (Join-Path $PSScriptRoot 'Build-FutureUnsignedFixtures.ps1') -OutputDirectory $env:UPDATECENTER_FUTURE_FIXTURES
    Run-Smoke @('--future-unsigned-update', (Join-Path $candidate "UpdateCenter-v$version-Portable.exe")) 'SourceUpdateCommitsSelectedFutureAfterWindowAcknowledgement'
    Confirm-ReleaseAssets $candidate $version approved
}
finally {
    $env:UPDATECENTER_FUTURE_FIXTURES = $oldFixtures
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ([IO.Path]::GetDirectoryName($scratch) -eq $temp -and [IO.Path]::GetFileName($scratch).StartsWith('UpdateCenter.ReleaseMigration.')) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
