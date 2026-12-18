[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublicDirectory,
    [Parameter(Mandatory)][string]$CandidateDirectory
)

$ErrorActionPreference = 'Stop'
$published = (Resolve-Path -LiteralPath $PublicDirectory).ProviderPath
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).ProviderPath
$probe = Join-Path $PSScriptRoot 'Public200Candidate'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $tempRoot ("UpdateCenter.Public200Probe." + [Guid]::NewGuid().ToString('N'))
$assemblies = Join-Path $scratch 'shipped'
$compiled = Join-Path $scratch 'compiled'
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../UpdateCenter.csproj') -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ }
if (@($version).Count -ne 1 -or $version -cnotin '2.0.2','2.1.0') { throw 'Unsupported public migration target.' }
$public202 = $version -ceq '2.1.0'
$source = if ($public202) { 'Public202' } else { 'Public200' }
$candidateFiles = @("UpdateCenter-v$version-Portable.exe", "UpdateCenter-v$version-Portable.exe.sha256",
    "UpdateCenter-Setup-v$version.exe", "UpdateCenter-Setup-v$version.exe.sha256", "UpdateCenter-v$version-update.json")
function Get-CandidateHashes {
    foreach ($name in $candidateFiles) {
        (Get-FileHash -LiteralPath (Join-Path $candidate $name) -Algorithm SHA256).Hash
    }
}

$before = @(Get-CandidateHashes)
if ([IO.Directory]::Exists($scratch)) { throw 'Test scratch already exists.' }
[void][IO.Directory]::CreateDirectory($assemblies)
try {
    $probeArgs = @($published, $assemblies)
    if ($public202) {
        $probeArgs += @($candidate, (Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64'))
    }
    & python -B (Join-Path $probe 'read_packages.py') @probeArgs
    if ($LASTEXITCODE -ne 0) { throw "Could not verify $source packages and extract the original app assembly." }
    # Build only the test driver. The project references the verified, extracted DLLs by path.
    & dotnet build (Join-Path $probe 'Public200Candidate.csproj') -c Release --nologo --artifacts-path (Join-Path $scratch 'build') -o $compiled "-p:PublicAssemblyDirectory=$assemblies" "-p:Public202=$public202" -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw 'The public-binary test driver did not compile.' }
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
