#requires -Version 7.4
# Developer-only static extraction for --intel-bluetooth-real.
# No execution of the SFX, Windows Installer, or extracted files.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
$tool = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) '7-Zip\7z.exe'
if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw 'Local 7-Zip required for static inspection.' }
if ($Package -notmatch '^[A-Za-z]:\\' -or $env:TEMP -notmatch '^[A-Za-z]:\\') { throw 'Local paths required.' }
$inputFile = Get-Item -LiteralPath $Package
if ($inputFile.Length -ne 72017120 -or $inputFile.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw 'Unexpected input.'
}
$stream = [IO.File]::OpenRead($inputFile.FullName)
try {
    if ([Convert]::ToHexString([Security.Cryptography.SHA512]::HashData($stream)) -ne
        '636A552CD02DABFF565FABF613E1612C219D9222A277C8047E4106224481605916C05C48AE0DFABA81674955592D0E3E2C556BECBB56AB257A13EA5AACEB454F') { throw 'Wrong Intel Bluetooth distribution.' }
    $stream.Position = 0
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne
        '020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8') { throw 'Wrong Intel Bluetooth executable.' }
    # Literal MSI File keys mapped through Component and Directory. Preserve
    # opaque names so nothing is extracted as a runnable SYS, DLL or EXE.
    $members = @(
        'fil3258EF467782AF3EC07BA568612B826E','fil2CD4B5C1935F85AAAF5505488E453230','fil6A4E6C1EE7089F1B7123531C87A042C6',
        'fil37491C6B2D61357904E0B478BBE7E270','fil57844EE1EFB33209C46E14F972731C89','filB5DDF12BCB5C616CCC5C86F7D0CB02DD'
    )
    $dir = [IO.Directory]::CreateTempSubdirectory('UpdateCenter-BT-')
    $null = & $tool e $inputFile.FullName ("-o" + $dir.FullName) -aos @members
    if ($LASTEXITCODE -ne 0 -or $dir.GetFileSystemInfos().Length -ne $members.Count) { throw 'Unexpected embedded cabinet.' }
    foreach ($name in $members) {
        $file = Get-Item -LiteralPath (Join-Path $dir.FullName $name)
        if ($file.Length -le 0 -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected member.' }
    }
    # The smoke mode verifies each SHA-256, CAT signature and membership.
    Write-Output $dir.FullName
} finally { $stream.Dispose() }
