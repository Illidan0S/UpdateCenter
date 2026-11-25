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
$candidateFiles = @('UpdateCenter-v2.0.2-Portable.exe', 'UpdateCenter-v2.0.2-Portable.exe.sha256',
    'UpdateCenter-Setup-v2.0.2.exe', 'UpdateCenter-Setup-v2.0.2.exe.sha256', 'UpdateCenter-v2.0.2-update.json')
function Get-CandidateHashes {
    foreach ($name in $candidateFiles) {
        (Get-FileHash -LiteralPath (Join-Path $candidate $name) -Algorithm SHA256).Hash
    }
}

$before = @(Get-CandidateHashes)
if ([IO.Directory]::Exists($scratch)) { throw 'Test scratch already exists.' }
[void][IO.Directory]::CreateDirectory($assemblies)
try {
    & python -B (Join-Path $probe 'read_packages.py') $published $assemblies
    if ($LASTEXITCODE -ne 0) { throw 'Could not verify the published 2.0.0 packages and extract their app assembly.' }
    # Build only the test driver. The project references the verified, extracted DLLs by path.
    & dotnet build (Join-Path $probe 'Public200Candidate.csproj') -c Release --nologo --artifacts-path (Join-Path $scratch 'build') -o $compiled "-p:PublicAssemblyDirectory=$assemblies" -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw 'The public-binary test driver did not compile.' }
    $receiptPath = Join-Path $scratch 'completed.txt'
    & dotnet (Join-Path $compiled 'UpdateCenter.SmokeTests.dll') $published $candidate $receiptPath
    if ($LASTEXITCODE -ne 0) { throw 'The published updater compatibility check failed.' }
    if (-not [IO.File]::Exists($receiptPath)) { throw 'The test driver exited before confirming both package handoffs.' }
    $receipt = [IO.File]::ReadAllLines($receiptPath)
    $expectedPortable = "Portable $($before[0])"
    $expectedSetup = "Setup $($before[2]) UpdateCenter-Setup-v2.0.2.exe runas /VERYSILENT /NORESTART /CLOSEAPPLICATIONS /SUPPRESSMSGBOXES /SELFUPDATE"
    if ($receipt.Count -ne 2 -or $receipt[0] -cne $expectedPortable -or $receipt[1] -cne $expectedSetup) {
        throw 'The completion receipt did not match both candidate hashes and the verified Setup command.'
    }
    Write-Output "PASS Public200VerifiedHandoffs $($receipt -join ' | ')"
    if (Compare-Object $before @(Get-CandidateHashes) -SyncWindow 0) { throw 'Candidate assets changed during verification.' }
    Write-Output 'PASS Public200CandidateInputsUnchanged'
}
finally {
    $absolute = [IO.Path]::GetFullPath($scratch)
    if ([IO.Path]::GetDirectoryName($absolute) -eq [IO.Path]::TrimEndingDirectorySeparator($tempRoot) -and
        [IO.Path]::GetFileName($absolute) -match '^UpdateCenter\.Public200Probe\.[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
}
