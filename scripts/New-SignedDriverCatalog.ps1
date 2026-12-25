#requires -Version 7.6
# Outside the application. The operator provides an existing ECDsa signing
# object, including non-exportable keys. Never serialize private key material.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadPath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][System.Security.Cryptography.ECDsa]$SigningKey
)
$ErrorActionPreference = 'Stop'
if ($SigningKey.ExportParameters($false).Curve.Oid.Value -ne [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256.Oid.Value) {
    throw 'Expected an ECDSA P-256 signing key.'
}
$inputFile = Get-Item -LiteralPath $PayloadPath -Force
if ($inputFile.Length -le 0 -or $inputFile.Length -gt 786000 -or
    ($inputFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid payload file.' }
$bytes = [IO.File]::ReadAllBytes($inputFile.FullName)
$options = [System.Text.Json.JsonDocumentOptions]::new()
$options.MaxDepth = 10
$options.AllowDuplicateProperties = $false
$doc = [System.Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]::new($bytes),$options)
try {
    $root = $doc.RootElement
    $issued = $root.GetProperty('issuedUtc').GetDateTimeOffset()
    $expiry = $root.GetProperty('expiresUtc').GetDateTimeOffset()
    $now = [DateTimeOffset]::UtcNow
    $catalog = $root.GetProperty('catalog')
    if ($root.GetProperty('purpose').GetString() -cne 'UpdateCenter.DriverCatalog.v1' -or
        $root.GetProperty('sequence').GetInt64() -lt 1 -or $issued -gt $now -or $expiry -le $now -or
        $issued.Offset -ne [TimeSpan]::Zero -or $expiry.Offset -ne [TimeSpan]::Zero -or
        ($expiry - $issued) -gt [TimeSpan]::FromDays(30) -or $catalog.GetProperty('schemaVersion').GetInt32() -ne 1 -or
        [string]::IsNullOrWhiteSpace($catalog.GetProperty('catalogVersion').GetString()) -or
        $catalog.GetProperty('entries').GetArrayLength() -gt 1024) { throw 'Invalid catalog metadata.' }
} finally { $doc.Dispose() }

$hash = [System.Security.Cryptography.HashAlgorithmName]::SHA256
$format = [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
$signature = $SigningKey.SignData($bytes,$hash,$format)
if (-not $SigningKey.VerifyData($bytes,$signature,$hash,$format)) { throw 'Signature verification failed.' }
$envelope = [ordered]@{
    payload = [Convert]::ToBase64String($bytes)
    signature = [Convert]::ToBase64String($signature)
} | ConvertTo-Json -Compress
$encoded = [Text.Encoding]::UTF8.GetBytes($envelope)
if ($encoded.Length -gt 1048576) { throw 'Envelope exceeds limit.' }
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $stream.Write($encoded,0,$encoded.Length); $stream.Flush($true) }
finally { $stream.Dispose() }
[Convert]::ToBase64String($SigningKey.ExportSubjectPublicKeyInfo())
