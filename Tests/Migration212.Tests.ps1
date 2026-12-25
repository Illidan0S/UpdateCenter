# Offline preflight. Use the three archived releases, never a candidate or the installed app.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Public211Directory,
    [Parameter(Mandatory)][string]$Public202Directory,
    [Parameter(Mandatory)][string]$Public210Directory
)

$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'Verify-ReleaseMigration.ps1'
$probe = Join-Path $PSScriptRoot 'Verify-Public200Candidate.ps1'
$smoke = Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64/UpdateCenter.SmokeTests.exe'
$sources = [ordered]@{'2.0.2'=$Public202Directory; '2.1.0'=$Public210Directory; '2.1.1'=$Public211Directory}
$oldProfile = $env:UPDATECENTER_TEST_PROFILE_210

function Assert-Rejection([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -cne $Reason) { throw }
        Write-Output "PASS Rejected $Reason"
        return
    }
    throw "Expected rejection: $Reason"
}

$result = @(& $smoke --migration-contract-212)
$result
if ($LASTEXITCODE -ne 0 -or 'PASS MigrationContract212' -cnotin $result) {
    throw 'The 2.1.2 receiver contract failed.'
}
foreach ($version in $sources.Keys) {
    $scratch = [IO.Directory]::CreateTempSubdirectory('UpdateCenter.ReleaseMigration.').FullName
    try {
        if ($version -ceq '2.0.2') {
            # Stop before the release gate could request a download. An empty candidate must never pass.
            $paths = @{CandidateDirectory=$scratch; Public211Directory=$Public211Directory;
                Public202Directory=$Public202Directory; Public210Directory=$Public210Directory}
            Assert-Rejection { & $gate @paths } 'Unexpected release asset count for 2.1.2.'
            Assert-Rejection { & $gate @paths -Public200Directory $scratch } 'Target 2.1.2 does not accept a 2.0.0 predecessor.'
            Assert-Rejection { & $gate @paths -Public115Directory $scratch } 'Target 2.1.2 does not accept a 1.x predecessor.'
            Assert-Rejection { & $gate -CandidateDirectory $scratch -Public202Directory $Public202Directory } 'Provide all three local predecessor directories or none.'
            Assert-Rejection { & $probe -PublicDirectory $Public211Directory -ProfileOnly } 'Specify the actual predecessor for 2.1.2.'
            Assert-Rejection { & $probe -PublicDirectory $Public211Directory -PublicVersion '2.0.0' -ProfileOnly } 'Unexpected predecessor 2.0.0 for 2.1.2.'
        }
        $suffix = $version.Replace('.', '')
        $env:UPDATECENTER_TEST_PROFILE_210 = Join-Path $scratch "profile-$suffix"
        $result = @(& $probe -PublicDirectory $sources[$version] -PublicVersion $version -ProfileOnly)
        $result
        foreach ($check in 'IgnoresWithdrawn201Portable','IgnoresWithdrawn201Setup','DetectsSynthetic212Portable',
            'DetectsSynthetic212Setup','WroteIsolatedSettingsHistoryAndController','SetupContainsExactPublicPortable',
            'ChecksSynthetic212MarkerPortable','ChecksSynthetic212MarkerSetup','PreparesSynthetic212SetupCommand') {
            if (-not ($result -cmatch "^PASS Public$suffix$check( |$)")) { throw "Missing $check for $version" }
        }
        $escapedVersion = [regex]::Escape($version)
        if (-not ($result -cmatch "^PASS CompiledSetupIdentity $escapedVersion ")) { throw "Missing compiled Setup identity for $version" }
        if ($result -match 'VerifiedHandoffs|FinalMigration') { throw 'Profile-only test emitted a release receipt.' }
        $result = @(& $smoke --migration-profile-212 $version)
        $result
        if ($LASTEXITCODE -ne 0 -or "PASS MigrationProfile212 $version" -cnotin $result) {
            throw "Incomplete profile migration test for $version"
        }
    }
    finally {
        $env:UPDATECENTER_TEST_PROFILE_210 = $oldProfile
        $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
        if ([IO.Path]::GetDirectoryName($scratch) -eq $temp -and [IO.Path]::GetFileName($scratch).StartsWith('UpdateCenter.ReleaseMigration.')) {
            Remove-Item -LiteralPath $scratch -Recurse -Force
        }
    }
}
Write-Output 'PASS Migration212OfflinePreflight'
