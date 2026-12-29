[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [string]$Public200Directory,
    [string]$Public115Directory,
    [string]$Public202Directory,
    [string]$Public210Directory,
    [string]$Public211Directory,
    [string]$Public212Directory,
    [string]$Public213Directory,
    [switch]$ExportVerifiedHashes
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts/ReleaseArtifactPolicy.ps1')
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'UpdateCenter.csproj') -Raw
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -cnotin '2.0.2','2.1.0','2.1.1','2.1.2','2.1.3','2.1.4') { throw 'Unsupported release migration target.' }
if ($Public213Directory -and $version -cne '2.1.4') { throw 'A 2.1.3 predecessor requires target 2.1.4.' }
if ($Public212Directory -and $version -cnotin '2.1.3','2.1.4') { throw 'A 2.1.2 predecessor requires target 2.1.3 or 2.1.4.' }
if ($Public211Directory -and $version -cnotin '2.1.2','2.1.3','2.1.4') { throw 'A 2.1.1 predecessor requires target 2.1.2, 2.1.3 or 2.1.4.' }
if ($version -cin '2.1.1','2.1.2','2.1.3','2.1.4') {
    $targetCode = $version.Replace('.', '')
    if ($Public115Directory) { throw "Target $version does not accept a 1.x predecessor." }
    if ($version -cin '2.1.3','2.1.4') {
        $sources = [ordered]@{'2.0.0'=$Public200Directory; '2.0.2'=$Public202Directory; '2.1.0'=$Public210Directory;
            '2.1.1'=$Public211Directory; '2.1.2'=$Public212Directory}
        if ($version -ceq '2.1.4') { $sources['2.1.3'] = $Public213Directory }
    } elseif ($version -ceq '2.1.2') {
        if ($Public200Directory) { throw 'Target 2.1.2 does not accept a 2.0.0 predecessor.' }
        $sources = [ordered]@{'2.0.2'=$Public202Directory; '2.1.0'=$Public210Directory; '2.1.1'=$Public211Directory}
    } else {
        $sources = [ordered]@{'2.0.0'=$Public200Directory; '2.0.2'=$Public202Directory; '2.1.0'=$Public210Directory}
    }
    $supplied = @($sources.Values | Where-Object { $_ }).Count
    if ($supplied -ne 0 -and $supplied -ne $sources.Count) {
        if ($version -ceq '2.1.4') { throw 'Provide all six local predecessor directories or none.' }
        if ($version -ceq '2.1.3') { throw 'Provide all five local predecessor directories or none.' }
        throw 'Provide all three local predecessor directories or none.'
    }
}
elseif ($Public210Directory) { throw 'A 2.1.0 predecessor requires target 2.1.1.' }
if ($version -ceq '2.0.2' -and $Public202Directory) { throw 'A 2.0.2 predecessor requires target 2.1.0.' }
if ($version -ceq '2.1.0' -and ($Public115Directory -or $Public200Directory)) { throw 'Target 2.1.0 requires the public 2.0.2 files.' }
$smoke = Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64/UpdateCenter.SmokeTests.exe'
$windowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$scratch = [IO.Directory]::CreateTempSubdirectory('UpdateCenter.ReleaseMigration.').FullName
$oldFixtures = $env:UPDATECENTER_FUTURE_FIXTURES
$oldProfile210 = $env:UPDATECENTER_TEST_PROFILE_210

function Remove-MigrationScratch([string]$Directory) {
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ([IO.Path]::GetDirectoryName($Directory) -eq $temp -and [IO.Path]::GetFileName($Directory).StartsWith('UpdateCenter.ReleaseMigration.')) {
        Remove-Item -LiteralPath $Directory -Recurse -Force
    }
}

function Run-Smoke([string[]]$Options, [string]$FinalPass) {
    $output = @(& $smoke @Options)
    $exitCode = $LASTEXITCODE
    $output
    if ($exitCode -ne 0 -or "PASS $FinalPass" -cnotin $output) {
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
    if ($Version -cin '2.0.2','2.1.0','2.1.1','2.1.2','2.1.3') {
        $name = "UpdateCenter-v$Version-update.json"
        Invoke-WebRequest -Uri "https://github.com/Illidan0S/UpdateCenter/releases/download/v$Version/$name" -OutFile (Join-Path $dest $name)
    }
    return $dest.FullName
}

function Confirm-Public([string]$Directory, [string]$Version) {
    $mode = if ($Version -ceq '2.0.0') { 'historical' } else { 'approved' }
    Confirm-ReleaseAssets $Directory $Version $mode
    # Keep one set of byte pins for both the extraction and the final check.
    & python -B (Join-Path $PSScriptRoot 'Public200Candidate/read_packages.py') $Directory --version $Version
    if ($LASTEXITCODE -ne 0) { throw "Published v$Version bytes do not match." }
}

function Get-CandidateHashes {
    $paths = @(Get-ChildItem -LiteralPath $candidate -File -Force | Sort-Object Name).FullName
    return (Get-FileHash -LiteralPath $paths -Algorithm SHA256).Hash -join ','
}

try {
    Confirm-ReleaseAssets $candidate $version approved
    if ($version -cin '2.1.1','2.1.2','2.1.3','2.1.4') {
        $before = Get-CandidateHashes
        if ($version -cin '2.1.2','2.1.3','2.1.4') {
            Run-Smoke @("--migration-contract-$targetCode") "MigrationContract$targetCode"
        }
        Run-Smoke @('--app-update-detection') 'PendingOfferSurvivesCooldownAndManualCheck'
        Run-Smoke @('--unsigned-update-authorization', (Join-Path $candidate "UpdateCenter-v$version-update.json")) 'TamperedMarkerRejectedByProductionReader'
        foreach ($previous in $sources.Keys) {
            $public = Get-PublicDirectory $sources[$previous] $previous
            # A fresh exchange for each writer also isolates the temporary Agent store.
            $exchange = [IO.Directory]::CreateTempSubdirectory('UpdateCenter.ReleaseMigration.').FullName
            try {
                $suffix = $previous.Replace('.', '')
                $env:UPDATECENTER_TEST_PROFILE_210 = Join-Path $exchange "profile-$suffix"
                & (Join-Path $PSScriptRoot 'Verify-Public200Candidate.ps1') -PublicDirectory $public -PublicVersion $previous -CandidateDirectory $candidate
                Run-Smoke @("--migration-$targetCode", $public, $candidate, $previous) "Migration$targetCode"
                $result = @(& $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'UnsignedSetupRelease.Tests.ps1') -CandidateDirectory $candidate -PredecessorDirectory $public -PredecessorVersion $previous)
                $result
                if ($LASTEXITCODE -ne 0 -or "PASS SetupMigration${targetCode}_$previous" -cnotin $result) {
                    throw "Setup $previous to $version verification failed."
                }
                Confirm-Public $public $previous
                Confirm-ReleaseAssets $candidate $version approved
                if ((Get-CandidateHashes) -cne $before) { throw 'Candidate assets changed during migration verification.' }
                Write-Output "PASS DirectMigration$targetCode $previous Setup Portable"
            }
            finally {
                Remove-MigrationScratch $exchange
            }
        }
        if ($ExportVerifiedHashes) {
            "hashes=$before" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
        }
        Write-Output "PASS FinalMigration$targetCode $before"
        return
    }
    if ($version -ceq '2.1.0') {
        $before = Get-CandidateHashes
        $public202 = Get-PublicDirectory $Public202Directory '2.0.2'
        Confirm-Public $public202 '2.0.2'
        $env:UPDATECENTER_TEST_PROFILE_210 = Join-Path $scratch 'profile-202'
        & (Join-Path $PSScriptRoot 'Verify-Public200Candidate.ps1') -PublicDirectory $public202 -CandidateDirectory $candidate
        Run-Smoke @('--app-update-detection') 'PendingOfferSurvivesCooldownAndManualCheck'
        Run-Smoke @('--unsigned-update-authorization', (Join-Path $candidate "UpdateCenter-v$version-update.json")) 'TamperedMarkerRejectedByProductionReader'
        Run-Smoke @('--migration-210', $public202, $candidate) 'Migration210'
        $result = @(& $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'UnsignedSetupRelease.Tests.ps1') -CandidateDirectory $candidate -PredecessorDirectory $public202)
        $result
        if ($LASTEXITCODE -ne 0 -or 'PASS SetupMigration210' -cnotin $result) { throw 'Setup 2.0.2 to 2.1.0 verification failed.' }
        Confirm-Public $public202 '2.0.2'
        Confirm-ReleaseAssets $candidate $version approved
        if ((Get-CandidateHashes) -cne $before) { throw 'Candidate assets changed during migration verification.' }
        if ($ExportVerifiedHashes) {
            "hashes=$before" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
        }
        Write-Output "PASS FinalMigration210 $before"
        return
    }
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
    $env:UPDATECENTER_TEST_PROFILE_210 = $oldProfile210
    Remove-MigrationScratch $scratch
}
