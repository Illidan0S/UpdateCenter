[CmdletBinding(DefaultParameterSetName='Candidate')]
param(
    [Parameter(Mandatory)][string]$PublicDirectory,
    [ValidateSet('2.0.0','2.0.2','2.1.0','2.1.1','2.1.2','2.1.3')][string]$PublicVersion,
    [Parameter(Mandatory, ParameterSetName='Candidate')][string]$CandidateDirectory,
    [Parameter(Mandatory, ParameterSetName='Profile')][switch]$ProfileOnly,
    [Parameter(Mandatory, ParameterSetName='Fixture')][string]$OfflineFixtureDirectory
)

$ErrorActionPreference = 'Stop'
$published = (Resolve-Path -LiteralPath $PublicDirectory).ProviderPath
if ($OfflineFixtureDirectory) { $candidate = (Resolve-Path -LiteralPath $OfflineFixtureDirectory).ProviderPath }
elseif (-not $ProfileOnly) { $candidate = (Resolve-Path -LiteralPath $CandidateDirectory).ProviderPath }
. (Join-Path $PSScriptRoot '../scripts/ReleaseArtifactPolicy.ps1')
$probe = Join-Path $PSScriptRoot 'Public200Candidate'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $tempRoot ("UpdateCenter.Public200Probe." + [Guid]::NewGuid().ToString('N'))
$assemblies = Join-Path $scratch 'shipped'
$compiled = Join-Path $scratch 'compiled'
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../UpdateCenter.csproj') -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ }
if (@($version).Count -ne 1 -or $version -cnotin '2.0.2','2.1.0','2.1.1','2.1.2','2.1.3','2.1.4') { throw 'Unsupported public migration target.' }
if ($version -cin '2.1.1','2.1.2','2.1.3','2.1.4') {
    if (-not $PublicVersion) { throw "Specify the actual predecessor for $version." }
    $predecessors = switch ($version) {
        '2.1.4' { '2.0.0','2.0.2','2.1.0','2.1.1','2.1.2','2.1.3' }
        '2.1.3' { '2.0.0','2.0.2','2.1.0','2.1.1','2.1.2' }
        '2.1.2' { '2.0.2','2.1.0','2.1.1' }
        '2.1.1' { '2.0.0','2.0.2','2.1.0' }
    }
    if ($PublicVersion -cnotin $predecessors) { throw "Unexpected predecessor $PublicVersion for $version." }
}
else {
    $expected = if ($version -ceq '2.1.0') { '2.0.2' } else { '2.0.0' }
    if ($ProfileOnly -or ($PublicVersion -and $PublicVersion -cne $expected)) { throw 'Unexpected historical migration route.' }
    $PublicVersion = $expected
}
$source = 'Public' + $PublicVersion.Replace('.', '')
if ($OfflineFixtureDirectory -and ($version -cnotin '2.1.3','2.1.4' -or
    (Get-Item -LiteralPath (Join-Path $candidate "UpdateCenter-Setup-v$version.exe")).VersionInfo.FileDescription.Trim() -cne 'Offline fixture only')) {
    throw "Only the non-installable $version fixture is allowed for this test."
}
$mode = if ($PublicVersion -ceq '2.0.0') { 'historical' } else { 'approved' }
Confirm-ReleaseAssets $published $PublicVersion $mode
$candidateFiles = @("UpdateCenter-v$version-Portable.exe", "UpdateCenter-v$version-Portable.exe.sha256",
    "UpdateCenter-Setup-v$version.exe", "UpdateCenter-Setup-v$version.exe.sha256", "UpdateCenter-v$version-update.json")
function Get-CandidateHashes {
    foreach ($name in $candidateFiles) {
        (Get-FileHash -LiteralPath (Join-Path $candidate $name) -Algorithm SHA256).Hash
    }
}

if (-not $ProfileOnly) {
    Confirm-ReleaseAssets $candidate $version approved
    $before = @(Get-CandidateHashes)
}
if ([IO.Directory]::Exists($scratch)) { throw 'Test scratch already exists.' }
[void][IO.Directory]::CreateDirectory($assemblies)
try {
    $probeArgs = @($published, '--version', $PublicVersion, '--output', $assemblies)
    if (-not $ProfileOnly -and !$OfflineFixtureDirectory -and $version -cne '2.0.2') {
        $probeArgs += @('--target', $version, '--candidate', $candidate, '--smoke',
            (Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64'))
    }
    & python -B (Join-Path $probe 'read_packages.py') @probeArgs
    if ($LASTEXITCODE -ne 0) { throw "Could not verify $source packages and extract the original app assembly." }
    # Build only the test driver. No network package source is needed for the extracted assemblies.
    $offlineSource = [IO.Directory]::CreateDirectory((Join-Path $scratch 'empty-source')).FullName
    & dotnet build (Join-Path $probe 'Public200Candidate.csproj') -c Release --nologo --artifacts-path (Join-Path $scratch 'build') -o $compiled "-p:PublicAssemblyDirectory=$assemblies" "-p:PublicVersion=$PublicVersion" "-p:MigrationTarget=$version" "-p:RestoreSources=$offlineSource" -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw 'The public-binary test driver did not compile.' }
    if ($ProfileOnly) {
        # Inert text only. Exercise the same marker writer as the release, without a PE or a release receipt.
        $fixture = [IO.Directory]::CreateDirectory((Join-Path $scratch 'synthetic')).FullName
        foreach ($name in "UpdateCenter-v$version-Portable.exe", "UpdateCenter-Setup-v$version.exe") {
            $file = Join-Path $fixture $name
            [IO.File]::WriteAllText($file, "Test data for $name")
            $sha = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            [IO.File]::WriteAllText("$file.sha256", "$sha  $name")
        }
        New-UnsignedUpdateManifest $fixture $version
        & dotnet (Join-Path $compiled 'UpdateCenter.SmokeTests.dll') $published $fixture --profile-only
        if ($LASTEXITCODE -ne 0) { throw 'The offline profile and discovery check failed.' }
        return
    }
    if ($OfflineFixtureDirectory) {
        & dotnet (Join-Path $compiled 'UpdateCenter.SmokeTests.dll') $published $candidate --offline-fixture
        if ($LASTEXITCODE -ne 0) { throw 'The offline fixture check failed.' }
        if (Compare-Object $before @(Get-CandidateHashes) -SyncWindow 0) { throw 'Fixture changed during verification.' }
        return
    }
    $receiptPath = Join-Path $scratch 'completed.txt'
    & dotnet (Join-Path $compiled 'UpdateCenter.SmokeTests.dll') $published $candidate $receiptPath
    if ($LASTEXITCODE -ne 0) { throw 'The published updater compatibility check failed.' }
    if (-not [IO.File]::Exists($receiptPath)) { throw 'The test driver exited before confirming both package handoffs.' }
    $receipt = [IO.File]::ReadAllLines($receiptPath)
    $expectedPortable = "Portable $($before[0])"
    $expectedSetup = "Setup $($before[2]) UpdateCenter-Setup-v$version.exe runas /VERYSILENT /NORESTART /CLOSEAPPLICATIONS /SUPPRESSMSGBOXES /SELFUPDATE"
    if ($receipt.Count -ne 2 -or $receipt[0] -cne $expectedPortable -or $receipt[1] -cne $expectedSetup) {
        throw 'The completion receipt did not match both candidate hashes and the verified Setup command.'
    }
    Write-Output "PASS ${source}VerifiedHandoffs $($receipt -join ' | ')"
    if (Compare-Object $before @(Get-CandidateHashes) -SyncWindow 0) { throw 'Candidate assets changed during verification.' }
    Write-Output "PASS ${source}CandidateInputsUnchanged"
}
finally {
    $absolute = [IO.Path]::GetFullPath($scratch)
    if ([IO.Path]::GetDirectoryName($absolute) -eq [IO.Path]::TrimEndingDirectorySeparator($tempRoot) -and
        [IO.Path]::GetFileName($absolute) -match '^UpdateCenter\.Public200Probe\.[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
}
