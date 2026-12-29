# No credentials, offers from the network, installer launches or release receipts.
# With -PortablePath the sender exercises the real Portable and an inert Setup PE.
# Without it, both offers are text fixtures. Release verification uses a separate gate.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Public200Directory,
    [Parameter(Mandatory)][string]$Public202Directory,
    [Parameter(Mandatory)][string]$Public210Directory,
    [Parameter(Mandatory)][string]$Public211Directory,
    [Parameter(Mandatory)][string]$Public212Directory,
    [Parameter(Mandatory)][string]$Public213Directory,
    [string]$PortablePath,
    [string]$InnoCompilerPath
)

$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'Verify-ReleaseMigration.ps1'
$probe = Join-Path $PSScriptRoot 'Verify-Public200Candidate.ps1'
$smokeDir = Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64'
$smoke = Join-Path $smokeDir 'UpdateCenter.SmokeTests.exe'
$windowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$sources = [ordered]@{'2.0.0'=$Public200Directory; '2.0.2'=$Public202Directory; '2.1.0'=$Public210Directory;
    '2.1.1'=$Public211Directory; '2.1.2'=$Public212Directory; '2.1.3'=$Public213Directory}
$oldProfile = $env:UPDATECENTER_TEST_PROFILE_210
. (Join-Path $PSScriptRoot '../scripts/ReleaseArtifactPolicy.ps1')

function Assert-Rejection([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -cne $Reason) { throw }
        Write-Output "PASS Rejected $Reason"
        return
    }
    throw "Expected rejection: $Reason"
}

function New-OfflinePair([string]$Directory) {
    $compiler = if ($InnoCompilerPath) { (Resolve-Path -LiteralPath $InnoCompilerPath).Path }
                else { (Get-Command ISCC.exe -CommandType Application).Source }
    if ((Get-FileHash -LiteralPath $compiler -Algorithm SHA256).Hash -cne 'E0F9F1DC32032650C6629F6DEE41EB6D20BA140E4E3C07C25D8A24F9BA781644') {
        throw 'Expected the Inno Setup 7.1.1 compiler used by the release tests.'
    }
    $portable = Join-Path $Directory 'UpdateCenter-v2.1.4-Portable.exe'
    $setup = Join-Path $Directory 'UpdateCenter-Setup-v2.1.4.exe'
    [IO.File]::Copy((Resolve-Path -LiteralPath $PortablePath).Path, $portable)
    & $compiler /Qp "/O$Directory" (Join-Path $PSScriptRoot 'Public200Candidate/OfflineSetup214.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the test-only, non-installable PE.' }
    [IO.File]::Move((Join-Path $Directory 'OfflineSetupFixture.exe'), $setup)
    foreach ($path in $portable,$setup) {
        $sha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        [IO.File]::WriteAllText("$path.sha256", "$sha  $([IO.Path]::GetFileName($path))")
    }
    New-UnsignedUpdateManifest $Directory '2.1.4'
    & python -B (Join-Path $PSScriptRoot 'Public200Candidate/check_local_portable.py') $Directory $smokeDir '2.1.4'
    if ($LASTEXITCODE -ne 0) { throw 'Local Portable or negative Setup identity check failed.' }
}

$result = @(& $smoke --migration-offline-contract-214)
$result
if ($LASTEXITCODE -ne 0 -or 'PASS MigrationOfflineContract214' -cnotin $result) { throw 'The local 2.1.4 receiver contract failed.' }
$scratch = [IO.Directory]::CreateTempSubdirectory('UpdateCenter.ReleaseMigration.').FullName
try {
    $paths = @{CandidateDirectory=$scratch}
    foreach ($version in $sources.Keys) { $paths['Public' + $version.Replace('.', '') + 'Directory'] = $sources[$version] }
    Assert-Rejection { & $gate @paths } 'Unexpected release asset count for 2.1.4.'
    Assert-Rejection { & $gate @paths -Public115Directory $scratch } 'Target 2.1.4 does not accept a 1.x predecessor.'
    Assert-Rejection { & $gate -CandidateDirectory $scratch -Public213Directory $Public213Directory } 'Provide all six local predecessor directories or none.'
    Assert-Rejection { & $probe -PublicDirectory $Public213Directory -ProfileOnly } 'Specify the actual predecessor for 2.1.4.'

    $mode = @{ProfileOnly=$true}
    if ($PortablePath) {
        $pair = [IO.Directory]::CreateDirectory((Join-Path $scratch 'offline-pair')).FullName
        New-OfflinePair $pair
        $mode = @{OfflineFixtureDirectory=$pair}
    }
    foreach ($version in $sources.Keys) {
        $suffix = $version.Replace('.', '')
        $public = (Resolve-Path -LiteralPath $sources[$version]).Path
        $env:UPDATECENTER_TEST_PROFILE_210 = Join-Path $scratch "profile-$suffix"
        $result = @(& $probe -PublicDirectory $public -PublicVersion $version @mode)
        $result
        $checks = @('IgnoresWithdrawn201Portable','IgnoresWithdrawn201Setup','WroteIsolatedSettingsHistoryAndController','SetupContainsExactPublicPortable')
        if ($PortablePath) {
            $checks += 'ChecksOfflineFixture214Portable','ChecksOfflineFixture214Setup','OfflineFixture214NoReleaseReceipt',
                'PreparesAuthorizedSetupHandoffWithoutLaunch','RollsBackRcPortableOnStartupTimeout'
        } else {
            $checks += 'DetectsSynthetic214Portable','DetectsSynthetic214Setup','ChecksSynthetic214MarkerPortable',
                'ChecksSynthetic214MarkerSetup','PreparesSynthetic214SetupCommand'
        }
        foreach ($check in $checks) {
            if (-not ($result -cmatch "^PASS Public$suffix$check( |$)")) { throw "Missing $check for $version" }
        }
        $escapedVersion = [regex]::Escape($version)
        if (-not ($result -cmatch "^PASS CompiledSetupIdentity $escapedVersion ")) { throw "Missing compiled Setup identity for $version" }
        if ($result -match 'VerifiedHandoffs|FinalMigration') { throw 'Offline test emitted a release receipt.' }
        if ($PortablePath) {
            $result = @(& $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'UnsignedSetupRelease.Tests.ps1') -CandidateDirectory $pair -PredecessorDirectory $public -PredecessorVersion $version)
            if ($LASTEXITCODE -ne 0 -or "PASS SetupMigration214_$version" -cnotin $result) { throw "Setup predicate failed for $version" }
            Write-Output "PASS OfflineSetupPredicate $version"
            $result = @(& $smoke --migration-offline-214 $public $pair $version)
            $expected = "PASS MigrationOfflineReceiver214 $version"
        } else {
            $result = @(& $smoke --migration-profile-214 $version)
            $expected = "PASS MigrationProfile214 $version"
        }
        $result
        if ($LASTEXITCODE -ne 0 -or $expected -cnotin $result) { throw "Incomplete migration test for $version" }
    }
    if ($PortablePath) { Write-Output 'PASS Migration214OfflinePortableAndInertSetup' }
    else { Write-Output 'PASS Migration214OfflinePreflight' }
}
finally {
    $env:UPDATECENTER_TEST_PROFILE_210 = $oldProfile
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ([IO.Path]::GetDirectoryName($scratch) -eq $temp -and [IO.Path]::GetFileName($scratch).StartsWith('UpdateCenter.ReleaseMigration.')) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
