param(
    [Parameter(Mandatory)][string]$InnoCompilerPath,
    [switch]$ElevatedSetup
)

$ErrorActionPreference = 'Stop'
$directory = [IO.Directory]::CreateTempSubdirectory('UpdateCenter-SetupRestart-')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
try {
    & $compiler /nologo /target:exe "/out:$($directory.FullName)\RestartProbe.exe" (Join-Path $PSScriptRoot 'SetupRestartProbe.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the inert restart probe.' }
    & $InnoCompilerPath '/Qp' "/DProbeDirectory=$($directory.FullName)" "/O$($directory.FullName)" (Join-Path $PSScriptRoot 'SetupRestartFixture.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the restart fixture.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $expectedSid = $identity.User.Value }
    finally { $identity.Dispose() }
    $start = @{
        FilePath = Join-Path $directory.FullName 'SetupRestartFixture.exe'
        ArgumentList = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
        WindowStyle = 'Hidden'
        PassThru = $true
    }
    if ($ElevatedSetup) { $start.Verb = 'RunAs' }
    $process = Start-Process @start
    try {
        if (!$process.WaitForExit(30000) -or $process.ExitCode -ne 1) {
            throw 'The fixture must abort before installing anything.'
        }
    }
    finally { $process.Dispose() }
    $setupResult = Get-Content -LiteralPath (Join-Path $directory.FullName 'setup-result.txt') -Raw
    if ($setupResult -cne 'passed') { throw 'The desktop rejected the restart or an invalid restart was accepted.' }
    $setupElevation = Get-Content -LiteralPath (Join-Path $directory.FullName 'setup-elevation.txt') -Raw
    if ($setupElevation -cne ([int]$ElevatedSetup.IsPresent).ToString()) { throw 'The fixture started with an unexpected elevation state.' }
    $childResult = Join-Path $directory.FullName 'child-result.txt'
    for ($i = 0; $i -lt 50 -and !(Test-Path -LiteralPath $childResult); $i++) {
        Start-Sleep -Milliseconds 100
    }
    $result = Get-Content -LiteralPath $childResult
    if ($result.Count -ne 3 -or $result[0] -cne $expectedSid -or
        $result[1] -cne [string](Get-Process -Id $PID).SessionId -or $result[2] -cne 'not elevated') {
        throw 'Unexpected restart token, user or interactive session.'
    }
    Write-Output 'PASS NativeSetupRestartSameUserWithoutElevation'
}
finally {
    Write-Output "Restart fixture evidence: $($directory.FullName)"
}
