#requires -Version 7.6
# One local build only. Neither production signing nor a key export.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [ValidatePattern('^PCI\\VEN_8086&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}$')][string]$WifiHardwareId,
    [ValidatePattern('^PCI\\VEN_8086&DEV_(15F3|125C)&SUBSYS_[0-9A-F]{8}$')][string]$EthernetHardwareId
)
$ErrorActionPreference = 'Stop'
if (!$WifiHardwareId -and !$EthernetHardwareId) { throw 'Supply at least one exact PCI hardware ID.' }
if (Test-Path -LiteralPath $Directory) { throw 'Choose a new trial directory.' }
$dir = (New-Item -ItemType Directory -Path $Directory).FullName
$publishedBy = 'CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
$entries = @()
if ($WifiHardwareId) {
    $id = $WifiHardwareId.ToUpperInvariant()
    # The app checks every Wi-Fi subsystem against the D8 allow-list, even for signed entries.
    $model = if ($id.Contains('&DEV_2725&')) { 'AX210' } else { 'AX211' }
    $entries += @{
        id='trial.intel.wifi';vendor='Intel';deviceName="Intel(R) Wi-Fi 6E $model 160MHz";version='24.90.0.3'
        hardwareIds=@($id);architectures=@('x64');minimumWindowsBuild=17763
        packageType='zip-intel-wifi-24.90.0';signerSubjects=@($publishedBy)
        sha256='59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125'
        downloadUrl='https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip'
        releasePageUrl='https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html'
    }
}
if ($EthernetHardwareId) {
    $id = $EthernetHardwareId.ToUpperInvariant()
    $model = if ($id.Contains('&DEV_15F3&')) { 'I225-V' } else { 'I226-V' }
    $entries += @{
        id='trial.intel.ethernet';vendor='Intel';deviceName="Intel(R) Ethernet Controller $model";version='2.1.5.12'
        hardwareIds=@($id);architectures=@('x64');minimumWindowsBuild=22000
        packageType='zip-intel-ethernet-v1';signerSubjects=@($publishedBy)
        sha256='A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB'
        activeInfSha256='BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C'
        downloadUrl='https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip'
        releasePageUrl='https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html'
    }
}
$now = [DateTime]::UtcNow
$body = @{
    purpose='UpdateCenter.DriverCatalog.v1'; sequence=1
    issuedUtc=$now.ToString('o'); expiresUtc=$now.AddHours(24).ToString('o')
    catalog=@{schemaVersion=1;catalogVersion='intel-trial-v1';entries=$entries}
}
$path = Join-Path $dir 'input.json'
[IO.File]::WriteAllText($path, ($body | ConvertTo-Json -Depth 10 -Compress))
$key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $pin = & (Join-Path $PSScriptRoot 'New-SignedDriverCatalog.ps1') -PayloadPath $path -OutputPath (Join-Path $dir 'trial.json') -SigningKey $key
    [IO.File]::WriteAllText((Join-Path $dir 'public.txt'), $pin)
    Write-Output "Local Intel trial only. Entries $($entries.Count). Expires $($body.expiresUtc)."
} finally { $key.Dispose() }
