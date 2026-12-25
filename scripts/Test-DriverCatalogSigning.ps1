#requires -Version 7.6
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Directory) { throw 'Choose a new test directory.' }
$null = New-Item -ItemType Directory -Path $Directory
$directoryPath = (Resolve-Path -LiteralPath $Directory).Path
$key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $payload = Join-Path $directoryPath 'input.json'
    $output = Join-Path $directoryPath 'fixture.json'
    $now = [DateTime]::UtcNow
    $data = @{
        purpose='UpdateCenter.DriverCatalog.v1'; sequence=43
        issuedUtc=$now.AddMinutes(-1).ToString('o'); expiresUtc=$now.AddHours(1).ToString('o')
        catalog=@{schemaVersion=1;catalogVersion='1.0.3';entries=@(@{
            id='intel.net.123';vendor='Intel';deviceName='Intel Ethernet';version='2.0.0.0'
            hardwareIds=@('PCI\VEN_8086&DEV_15F3&SUBSYS_00008086');architectures=@('x64')
            packageType='exe-net-v1';signerSubjects=@('CN=Intel Corporation, O=Intel Corporation, C=US')
            sha256=('C'*64);activeInfSha256=('A'*64)
            downloadUrl='https://downloadmirror.intel.com/123/IntelNet.exe'
            releasePageUrl='https://www.intel.com/download/123/'
        })}
    }
    [IO.File]::WriteAllText($payload,($data | ConvertTo-Json -Depth 10 -Compress))
    $signer = Join-Path $PSScriptRoot 'New-SignedDriverCatalog.ps1'
    $pin = & $signer -PayloadPath $payload -OutputPath $output -SigningKey $key
    $signed = Get-Content -Raw -LiteralPath $output | ConvertFrom-Json
    $bytes = [IO.File]::ReadAllBytes($payload)
    if ($pin -ne [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -or
        $signed.payload -ne [Convert]::ToBase64String($bytes) -or
        -not $key.VerifyData($bytes,[Convert]::FromBase64String($signed.signature),
            [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) { throw 'Signature did not verify.' }
    $rejected=$false
    try { $null = & $signer -PayloadPath $payload -OutputPath $output -SigningKey $key } catch { $rejected=$true }
    if (-not $rejected) { throw 'Existing artifact overwritten.' }
    # Synthetic D8 catalog for --intel-provisioned. Never a production offer.
    $hardwareSigner='CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
    $data.catalog.entries=@(
        @{
            id='d8.radio';vendor='Intel';deviceName='Intel(R) Wireless Bluetooth(R)';version='24.90.0.3'
            hardwareIds=@('USB\VID_8087&PID_0032&REV_0001');architectures=@('x64');minimumWindowsBuild=19045
            packageType='exe-intel-bluetooth-v1';signerSubjects=@('CN=Intel Corporation, O=Intel Corporation, S=California, C=US, OID.2.5.4.15=Private Organization, OID.1.3.6.1.4.1.311.60.2.1.2=California, OID.1.3.6.1.4.1.311.60.2.1.3=US, SERIALNUMBER=1636032')
            sha256='020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8';activeInfSha256='B9E7846DF5E916D82777D3CD4441004162EAA3F91A1B29208FF57EB9017CFFF4'
            downloadUrl='https://downloadmirror.intel.com/932829/BT-24.90.0-64UWD-Win10-Win11.exe'
            releasePageUrl='https://www.intel.com/content/www/us/en/download/18649/intel-wireless-bluetooth-drivers-for-windows-10-and-windows-11.html'
        }
        @{
            id='d8.wired';vendor='Intel';deviceName='Intel(R) Ethernet Controller I226-V';version='2.1.5.12'
            hardwareIds=@('PCI\VEN_8086&DEV_125C&SUBSYS_00008086');architectures=@('x64');minimumWindowsBuild=22000
            packageType='zip-intel-ethernet-v1';signerSubjects=@($hardwareSigner)
            sha256='A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB';activeInfSha256='BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C'
            downloadUrl='https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip'
            releasePageUrl='https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html'
        }
        @{
            id='d8.wifi';vendor='Intel';deviceName='Intel(R) Wi-Fi 6E AX211 160MHz';version='24.90.0.3'
            hardwareIds=@('PCI\VEN_8086&DEV_51F0&SUBSYS_00908086');architectures=@('x64')
            packageType='zip-intel-wifi-24.90.0';signerSubjects=@($hardwareSigner)
            sha256='59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125'
            downloadUrl='https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip'
            releasePageUrl='https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html'
        }
    )
    $data.sequence=44
    [IO.File]::WriteAllText($payload,($data | ConvertTo-Json -Depth 10 -Compress))
    $null = & $signer -PayloadPath $payload -OutputPath (Join-Path $directoryPath 'intel.json') -SigningKey $key
    $data.purpose='not-a-catalog'
    [IO.File]::WriteAllText($payload,($data | ConvertTo-Json -Depth 10 -Compress))
    $rejected=$false
    try { $null = & $signer -PayloadPath $payload -OutputPath ($output+'.invalid') -SigningKey $key } catch { $rejected=$true }
    if (-not $rejected -or (Test-Path -LiteralPath ($output+'.invalid'))) { throw 'Accepted different purpose.' }
    [IO.File]::WriteAllText((Join-Path $directoryPath 'public.txt'), $pin)
    Write-Output 'PASS catalog signing with ephemeral key, exact input, no overwrite, purpose restricted.'
} finally { $key.Dispose() }
