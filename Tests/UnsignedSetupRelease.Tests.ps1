[CmdletBinding()]
param(
    [string]$CandidateDirectory,
    [string]$PredecessorDirectory,
    [ValidateSet('2.0.0','2.0.2','2.1.0','2.1.1','2.1.2','2.1.3')][string]$PredecessorVersion
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5) { throw 'Run this fixture using Windows PowerShell 5.1, as Setup does.' }
if ([bool]$CandidateDirectory -ne [bool]$PredecessorDirectory) { throw 'Supply both candidate and predecessor directories.' }

if ($PredecessorVersion -and -not $CandidateDirectory) { throw 'Predecessor version requires candidate and predecessor directories.' }

# Read only the production JSON predicate. The network and Setup entry points are never called.
$file = Join-Path $PSScriptRoot '..\scripts\UnsignedSetupChecksum.iss'
$source = Get-Content -LiteralPath $file -Raw
$match = [regex]::Match($source, '(?ms)^function ReleaseMetadataPolicy: String;\s+begin\s+Result :=\s*(?<body>.*?)^end;')
if (-not $match.Success) { throw 'The Setup verification predicate was not found.' }
$parts = foreach ($line in ($match.Groups['body'].Value.Trim() -split '\r?\n')) {
    if ($line.Trim() -notmatch "^'(?<literal>(?:[^']|'')*)'\s*(?:\+|;)$") { throw "Unsupported Pascal literal: $line" }
    $Matches.literal.Replace("''", "'")
}
$policy = [scriptblock]::Create(($parts -join ''))
$commands = @($policy.Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))
if ($commands.Count -ne 2 -or @($commands | Where-Object { $_.GetCommandName() -cne 'Microsoft.PowerShell.Utility\ConvertFrom-Json' }).Count -gt 0) {
    throw 'The release predicate must use only the system JSON parser.'
}

$setupHash = 'a' * 64
$sidecarHash = 'b' * 64
$setupSize = 300
$sidecarSize = 98
$targetVersion = '2.0.0'
$name = 'UpdateCenter-Setup-v2.0.0.exe'
$root = 'https://github.com/Illidan0S/UpdateCenter/releases/'
$cases = @('valid', 'previous114', 'previous113', 'sameVersion', 'downgrade', 'wrongTag', 'draft', 'prerelease', 'missingDraft', 'stringDraft', 'otherPage',
    'noExecutable', 'duplicateExecutable', 'foreignAsset', 'wrongDigest', 'wrongSize',
    'noSidecar', 'duplicateSidecar', 'wrongSidecarDigest', 'wrongSidecarSize', 'unuploaded', 'wrongRoot', 'invalidJson')
foreach ($case in $cases) {
    $installedVersion = '1.1.5.0'
    $exe = @{ name = $name; state = 'uploaded'; size = $setupSize; digest = "sha256:$setupHash";
        browser_download_url = $root + 'download/v2.0.0/' + $name }
    $side = @{ name = $name + '.sha256'; state = 'uploaded'; size = $sidecarSize; digest = "sha256:$sidecarHash";
        browser_download_url = $exe.browser_download_url + '.sha256' }
    $release = @{ tag_name = 'v2.0.0'; html_url = $root + 'tag/v2.0.0'; draft = $false; prerelease = $false;
        body = 'Text mentioning "draft": true and {"digest":"untrusted"}'; assets = @($exe, $side) }
    switch ($case) {
        previous114 { $installedVersion = '1.1.4.0' }
        previous113 { $installedVersion = '1.1.3.0' }
        sameVersion { $installedVersion = '2.0.0.0' }
        downgrade { $installedVersion = '2.0.1.0' }
        wrongTag { $release.tag_name = 'v2.0.1' }
        draft { $release.draft = $true }
        prerelease { $release.prerelease = $true }
        missingDraft { $release.Remove('draft') }
        stringDraft { $release.draft = 'false' }
        otherPage { $release.html_url = $root + 'tag/v2.0.1' }
        noExecutable { $release.assets = @($side) }
        duplicateExecutable { $release.assets += $exe }
        foreignAsset { $exe.browser_download_url = 'https://example.invalid/setup' }
        wrongDigest { $exe.digest = $side.digest }
        wrongSize { $exe.size++ }
        noSidecar { $release.assets = @($exe) }
        duplicateSidecar { $release.assets += $side }
        wrongSidecarDigest { $side.digest = $exe.digest }
        wrongSidecarSize { $side.size = "$sidecarSize" }
        unuploaded { $side.state = 'new' }
    }
    $json = $release | ConvertTo-Json -Compress -Depth 4
    if ($case -eq 'wrongRoot') { $json = '[' + $json + ']' }
    if ($case -eq 'invalidJson') { $json = '{broken' }
    try { $accepted = & $policy } catch { $accepted = $false }
    if ($accepted -isnot [bool] -or $accepted -ne ($case -in @('valid', 'previous114'))) { throw "Unexpected admission for $case." }
    Write-Output "PASS $case"
}

# Run the same predicate with the opt-in marker and immutable input bytes.
$portableHash = 'c' * 64
$previous114 = '77F8A59A663471BE09EB69DD38F1B126A4E7AF79FA09E573A544C04948B5369E'
$previous115 = '00912E56944F84B243ECF0F126CA2E67055F9BD3D1EAC98567E42636A198F826'
$corrected200 = '94C1265B2D53887BC537EAB66B5C04196D87A1EDF013826661A29FDA8201298C'
$public202 = '3A7484BF9E8ACDE5F89230B5BCBFB195EE81FE12A45FBD63DF02B7D532488191'
$setup202 = '04818D3958E975F8177C293B24452C7205706460908EAF605CAB6D8D473F2AA3'
$corrected210 = '1BFBE3DE40DD171208262729EABFA006DAAA682A6BB61D348CB8374DFF52C483'
$public211 = '772FC7E7D39DEAFC4D7BD058C4C79963C861C2E520D000113B4D3FC2115FD105'
$setup211 = 'A02585CA9EE3C241E3E92B489E3A9753024CB7CCC066DE9FB09F8E5D5E7A7E72'
$public212 = '0DD7FEF28B69D899904C652B000D2BB64676D05199CD7F255C35E5FE07C3E74C'
$setup212 = 'E99D7AC895228FF5970EC2B7C04B29044FD8578D34A3E8C8AD37D2FB39EEF2C6'
$public213 = 'F75E9940883FFE00B30D63C5038EC38CAB533F6B450E3DC5CFA324D50D07531B'
$setup213 = '71E8FA53E3AD3D8BAC8974AB741DEF124356240FE94562580E2EB31A0FEAC5A0'
$setup210 = 'A37F4C2161C70FB508052330F90184B21088D46D2E7A7048A4CF3732B734174A'
foreach ($case in @('optIn','fromApproved','fromLegacy','from201','same','downgrade','missingMarker','duplicateMarker','foreignMarker','wrongMarkerHash','wrongMarkerSize','wrongPortableHash','foreignPortable','duplicatePortable','wrongMarkerRepo','wrongMarkerTag','unsignedMarkerSchema','extraMarkerField','lowercaseMarkerHash','wrongMarkerSetup','badMarkerJson','duplicateMarkerKey','oversizedPortable',
        'rc202From114','rc202From115','rc202FromCorrected200','rc202FromOriginal200','rc202SwappedLegacyHash','rc202UnknownLegacyHash','rc202WithoutMarker','rc202From113','rc202From201','rc202SameVersion',
        'rc210From202','rc210SetupInsteadOfPayload','rc210Tampered202','rc210Unreadable202','rc210FromCorrected200','rc210Swapped200',
        'rc210From115','rc210From201','rc210Unlisted','rc210SameVersion','rc210WithoutMarker',
        'rc211FromCorrected200','rc211From202','rc211FromCorrected210','rc211FromOriginal210','rc211FromOriginal200',
        'rc211SetupInsteadOfPayload','rc211Swapped200','rc211Swapped202','rc211Swapped210','rc211Unreadable','rc211Tampered',
        'rc211From115','rc211From201','rc211Unlisted','rc211SameVersion','rc211Downgrade','rc211WithoutMarker',
        'rc212From202','rc212FromCorrected210','rc212From211','rc212Tampered211','rc212From200','rc212Swapped210',
        'rc212SetupInsteadOfPayload','rc212Local211','rc212From201','rc212SameVersion','rc212WithoutMarker',
        'rc213FromCorrected200','rc213From202','rc213FromCorrected210','rc213From211','rc213From212',
        'rc213From115','rc213From201','rc213Unlisted','rc213SameVersion','rc213Downgrade','rc213WithoutMarker',
        'rc213FromOriginal200','rc213FromOriginal210','rc213Swapped211','rc213Tampered212','rc213Unreadable','rc213SetupInsteadOfPayload',
        'rc214FromCorrected200','rc214From202','rc214FromCorrected210','rc214From211','rc214From212','rc214From213',
        'rc214From115','rc214From201','rc214Unlisted','rc214SameVersion','rc214Downgrade','rc214WithoutMarker',
        'rc214FromOriginal200','rc214FromOriginal210','rc214Swapped212','rc214Tampered213','rc214Unreadable','rc214SetupInsteadOfPayload')) {
    $targetVersion = if ($case.StartsWith('rc202')) { '2.0.2' } elseif ($case.StartsWith('rc210')) { '2.1.0' } elseif ($case.StartsWith('rc211')) { '2.1.1' } elseif ($case.StartsWith('rc212')) { '2.1.2' } elseif ($case.StartsWith('rc213')) { '2.1.3' } elseif ($case.StartsWith('rc214')) { '2.1.4' } else { '2.0.3' }
    $tag = "v$targetVersion"
    $name = "UpdateCenter-Setup-$tag.exe"
    $portableName = "UpdateCenter-$tag-Portable.exe"
    $markerName = "UpdateCenter-$tag-update.json"
    $installedVersion = '2.0.0.0'
    $installedHash = $corrected200
    if ($case.StartsWith('rc210')) {
        $installedVersion = '2.0.2.0'
        $installedHash = $public202
    }
    if ($case.StartsWith('rc212')) {
        $installedVersion = '2.1.1.0'
        $installedHash = $public211
    }
    if ($case.StartsWith('rc213')) {
        $installedVersion = '2.1.2.0'
        $installedHash = $public212
    }
    if ($case.StartsWith('rc214')) {
        $installedVersion = '2.1.3.0'
        $installedHash = $public213
    }
    $marker = [ordered]@{schema=1;repository='Illidan0S/UpdateCenter';tag=$tag;portableSha256=$portableHash.ToUpperInvariant();setupSha256=$setupHash.ToUpperInvariant()}
    switch ($case) {
        fromApproved { $installedVersion = '2.0.2.0' }
        fromLegacy { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc202From114 { $installedVersion = '1.1.4.0'; $installedHash = $previous114 }
        rc202From115 { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc202WithoutMarker { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc202SwappedLegacyHash { $installedVersion = '1.1.4.0'; $installedHash = $previous115 }
        rc202UnknownLegacyHash { $installedVersion = '1.1.5.0'; $installedHash = 'F' * 64 }
        rc202FromOriginal200 { $installedHash = '6F85D9945A14BDB94F52CE81FE5791338BB028408F676351DC457AA07D0EA64D' }
        rc202From113 { $installedVersion = '1.1.3.0'; $installedHash = $previous115 }
        rc202From201 { $installedVersion = '2.0.1.0' }
        rc202SameVersion { $installedVersion = '2.0.2.0' }
        rc210SetupInsteadOfPayload { $installedHash = $setup202 }
        rc210Tampered202 { $installedHash = '0' + $public202.Substring(1) }
        rc210Unreadable202 { $installedHash = '' }
        rc210FromCorrected200 { $installedVersion = '2.0.0.0'; $installedHash = $corrected200 }
        rc210Swapped200 { $installedVersion = '2.0.0.0' }
        rc210From115 { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc210From201 { $installedVersion = '2.0.1.0' }
        rc210Unlisted { $installedVersion = '2.0.3.0' }
        rc210SameVersion { $installedVersion = '2.1.0.0' }
        rc212From202 { $installedVersion = '2.0.2.0'; $installedHash = $public202 }
        rc212FromCorrected210 { $installedVersion = '2.1.0.0'; $installedHash = $corrected210 }
        rc212Tampered211 { $installedHash = '0' + $public211.Substring(1) }
        rc212From200 { $installedVersion = '2.0.0.0'; $installedHash = $corrected200 }
        rc212Swapped210 { $installedVersion = '2.1.0.0' }
        rc212SetupInsteadOfPayload { $installedHash = $setup211 }
        rc212Local211 { $installedHash = 'ACD103E6AD146953ED9204351EB781F6DEFAA2D124C23E5FA0CC1255B10AD0F2' }
        rc212From201 { $installedVersion = '2.0.1.0' }
        rc212SameVersion { $installedVersion = '2.1.2.0' }
        rc213FromCorrected200 { $installedVersion = '2.0.0.0'; $installedHash = $corrected200 }
        rc213From202 { $installedVersion = '2.0.2.0'; $installedHash = $public202 }
        rc213FromCorrected210 { $installedVersion = '2.1.0.0'; $installedHash = $corrected210 }
        rc213From211 { $installedVersion = '2.1.1.0'; $installedHash = $public211 }
        rc213From115 { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc213From201 { $installedVersion = '2.0.1.0' }
        rc213Unlisted { $installedVersion = '2.0.3.0' }
        rc213SameVersion { $installedVersion = '2.1.3.0' }
        rc213Downgrade { $installedVersion = '2.1.4.0' }
        rc213FromOriginal200 { $installedVersion = '2.0.0.0'; $installedHash = '6F85D9945A14BDB94F52CE81FE5791338BB028408F676351DC457AA07D0EA64D' }
        rc213FromOriginal210 { $installedVersion = '2.1.0.0'; $installedHash = '64EA5B76FC2DCE709B73346315BB3AED257BA0A4AB46871C25478D038215D0B3' }
        rc213Swapped211 { $installedVersion = '2.1.1.0' }
        rc213Tampered212 { $installedHash = '1' + $public212.Substring(1) }
        rc213Unreadable { $installedHash = '' }
        rc213SetupInsteadOfPayload { $installedHash = $setup212 }
        rc214FromCorrected200 { $installedVersion = '2.0.0.0'; $installedHash = $corrected200 }
        rc214From202 { $installedVersion = '2.0.2.0'; $installedHash = $public202 }
        rc214FromCorrected210 { $installedVersion = '2.1.0.0'; $installedHash = $corrected210 }
        rc214From211 { $installedVersion = '2.1.1.0'; $installedHash = $public211 }
        rc214From212 { $installedVersion = '2.1.2.0'; $installedHash = $public212 }
        rc214From115 { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc214From201 { $installedVersion = '2.0.1.0' }
        rc214Unlisted { $installedVersion = '2.0.3.0' }
        rc214SameVersion { $installedVersion = '2.1.4.0' }
        rc214Downgrade { $installedVersion = '2.1.5.0' }
        rc214FromOriginal200 { $installedVersion = '2.0.0.0'; $installedHash = '6F85D9945A14BDB94F52CE81FE5791338BB028408F676351DC457AA07D0EA64D' }
        rc214FromOriginal210 { $installedVersion = '2.1.0.0'; $installedHash = '64EA5B76FC2DCE709B73346315BB3AED257BA0A4AB46871C25478D038215D0B3' }
        rc214Swapped212 { $installedVersion = '2.1.2.0' }
        rc214Tampered213 { $installedHash = '0' + $public213.Substring(1) }
        rc214Unreadable { $installedHash = '' }
        rc214SetupInsteadOfPayload { $installedHash = $setup213 }
        rc211From202 { $installedVersion = '2.0.2.0'; $installedHash = $public202 }
        rc211FromCorrected210 { $installedVersion = '2.1.0.0'; $installedHash = $corrected210 }
        rc211FromOriginal210 { $installedVersion = '2.1.0.0'; $installedHash = '64EA5B76FC2DCE709B73346315BB3AED257BA0A4AB46871C25478D038215D0B3' }
        rc211FromOriginal200 { $installedHash = '6F85D9945A14BDB94F52CE81FE5791338BB028408F676351DC457AA07D0EA64D' }
        rc211SetupInsteadOfPayload { $installedVersion = '2.1.0.0'; $installedHash = $setup210 }
        rc211Swapped200 { $installedHash = $corrected210 }
        rc211Swapped202 { $installedVersion = '2.0.2.0' }
        rc211Swapped210 { $installedVersion = '2.1.0.0'; $installedHash = $public202 }
        rc211Unreadable { $installedHash = '' }
        rc211Tampered { $installedVersion = '2.1.0.0'; $installedHash = '0' + $corrected210.Substring(1) }
        rc211From115 { $installedVersion = '1.1.5.0'; $installedHash = $previous115 }
        rc211From201 { $installedVersion = '2.0.1.0' }
        rc211Unlisted { $installedVersion = '2.0.3.0' }
        rc211SameVersion { $installedVersion = '2.1.1.0' }
        rc211Downgrade { $installedVersion = '2.1.2.0' }
        from201 { $installedVersion = '2.0.1.0' }
        same { $installedVersion = '2.0.3.0' }
        downgrade { $installedVersion = '2.0.4.0' }
        wrongMarkerRepo { $marker.repository='other/UpdateCenter' }
        wrongMarkerTag { $marker.tag='v2.0.4' }
        unsignedMarkerSchema { $marker.schema='1' }
        extraMarkerField { $marker.Add('extra',0) }
        lowercaseMarkerHash { $marker.setupSha256=$setupHash }
        wrongMarkerSetup { $marker.setupSha256='D' * 64 }
    }
    $markerJson = $marker | ConvertTo-Json -Compress
    if ($case -eq 'badMarkerJson') { $markerJson='{' }
    if ($case -eq 'duplicateMarkerKey') { $markerJson = $markerJson.Replace('"schema":1', '"schema":0,"schema":1') }
    $markerBytes = [Text.Encoding]::UTF8.GetBytes($markerJson)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $markerHash=[BitConverter]::ToString($sha.ComputeHash($markerBytes)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }
    $markerSize = $markerBytes.Length
    $assets = @(foreach ($entry in @(@($name,$setupHash,$setupSize),@(($name+'.sha256'),$sidecarHash,$sidecarSize),@($markerName,$markerHash,$markerSize),@($portableName,$portableHash,123))) {
        @{name=$entry[0];digest=('sha256:'+$entry[1]);size=$entry[2];state='uploaded';browser_download_url=($root+'download/'+$tag+'/'+$entry[0])}
    })
    switch ($case) {
        missingMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc202WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc210WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc212WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc213WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc214WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        rc211WithoutMarker { $assets=@($assets[0],$assets[1],$assets[3]) }
        duplicateMarker { $assets += $assets[2] }
        foreignMarker { $assets[2].browser_download_url='https://example.invalid/update.json' }
        wrongMarkerHash { $assets[2].digest='sha256:'+('f'*64) }
        wrongMarkerSize { $assets[2].size++ }
        wrongPortableHash { $assets[3].digest='sha256:'+('f'*64) }
        foreignPortable { $assets[3].browser_download_url='https://example.invalid/portable' }
        duplicatePortable { $assets += $assets[3] }
        oversizedPortable { $assets[3].size=536870913 }
    }
    $json=@{tag_name=$tag;html_url=$root+'tag/'+$tag;draft=$false;prerelease=$false;assets=$assets} | ConvertTo-Json -Compress -Depth 4
    try { $accepted = & $policy } catch { $accepted=$false }
    if ($accepted -isnot [bool] -or $accepted -ne ($case -in @('optIn','fromApproved','rc202From114','rc202From115','rc202FromCorrected200','rc210From202','rc210FromCorrected200',
        'rc211FromCorrected200','rc211From202','rc211FromCorrected210','rc212From202','rc212FromCorrected210','rc212From211',
        'rc213FromCorrected200','rc213From202','rc213FromCorrected210','rc213From211','rc213From212',
        'rc214FromCorrected200','rc214From202','rc214FromCorrected210','rc214From211','rc214From212','rc214From213'))) { throw "Unexpected opt-in admission for $case." }
    Write-Output "PASS $case"
}

# Pascal callbacks are compiled by the packaging gate. This source-level guard
# checks the binding between the exercised predicate and both Inno effect boundaries.
$installer = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\installer.iss') -Raw
$destination = [regex]::Match($installer, '(?ms)^function SelfUpdateDestinationError: String;.*?^end;').Value
$prepare = [regex]::Match($installer, '(?ms)^function PrepareToInstall\(.*?^end;').Value
$install = [regex]::Match($installer, '(?ms)^procedure CurStepChanged\(.*?^end;').Value
if ($installer -cnotmatch '(?m)^\s*#if UnsignedReleaseVersion == "2\.0\.2" \|\| UnsignedReleaseVersion == "2\.1\.0" \|\| UnsignedReleaseVersion == "2\.1\.1" \|\| UnsignedReleaseVersion == "2\.1\.2" \|\| UnsignedReleaseVersion == "2\.1\.3" \|\| UnsignedReleaseVersion == "2\.1\.4"\s+#define PinSetupPredecessor\s+#endif' -or
    -not $source.Contains('VerifiedInstalledAppHash := ReadInstalledAppHash(SelfUpdateDirectory);') -or
    -not $source.Contains("GetSHA256OfFile(AddBackslash(Directory) + '{#MyAppExeName}')") -or
    -not $source.Contains("MarkerArgs := '`$installedHash = ''' + VerifiedInstalledAppHash") -or
    -not $destination.Contains('not VerifySelfUpdate(Directory, FileVersion)') -or
    -not $destination.Contains('(ReadInstalledAppHash(Directory) <> VerifiedInstalledAppHash)') -or
    -not $prepare.Contains('Result := SelfUpdateDestinationError;') -or
    $install -notmatch "(?s)if CurStep <> ssInstall then Exit;.*ErrorMessage := SelfUpdateDestinationError;.*if ErrorMessage <> '' then.*Abort;") {
    throw 'The installed app hash must be bound to the source policy and rechecked before close and install.'
}
Write-Output 'PASS Static_RegisteredAppHashRecheckedBeforeCloseAndInstall'

# The source client invokes /SELFUPDATE without /DIR. Keep its per-user Inno
# registration, owner and destination checks on both verification paths.
$appId = '{AA563914-ED53-47F0-A8E6-92232F72D06C}'
foreach ($required in @("AppId={$appId", "AppUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\${appId}_is1';",
        'UsePreviousAppDir=yes', 'PrivilegesRequired=lowest', "RegQueryStringValue(HKCU32, AppUninstallKey, 'InstallLocation', Directory)",
        'not IsLocalPathWithoutReparse(SourceExe)', 'IsOwnedByTokenUser(SourceExe, User.UserSid)',
        'IsOwnedByTokenUser(Directory, User.UserSid)', '(CompareText(Directory, SelfUpdateDirectory) <> 0)',
        '(CompareText(RemoveBackslashUnlessRoot(ExpandFileName(WizardDirValue)), Directory) <> 0)')) {
    if (-not $installer.Contains($required)) { throw "Missing Setup registration or destination guard: $required" }
}
Write-Output 'PASS Static_PerUserAppIdAndDestination'

if (-not $CandidateDirectory) { return }

# The stable GitHub API response is simulated. Every asset name, size, digest,
# checksum line and marker below comes from the supplied files on disk.
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).ProviderPath
$predecessors = (Resolve-Path -LiteralPath $PredecessorDirectory).ProviderPath
$targets = @('2.0.2','2.1.0','2.1.1','2.1.2','2.1.3','2.1.4' | Where-Object { Test-Path -LiteralPath (Join-Path $candidate "UpdateCenter-Setup-v$_.exe") -PathType Leaf })
if ($targets.Count -ne 1) { throw 'Expected exactly one supported Setup target.' }
$targetVersion = $targets[0]
if (($targetVersion -cin '2.1.1','2.1.2','2.1.3','2.1.4') -ne [bool]$PredecessorVersion) { throw 'Supply a predecessor version only for target 2.1.1, 2.1.2, 2.1.3 or 2.1.4.' }
$tag = "v$targetVersion"
. (Join-Path $PSScriptRoot '..\scripts\ReleaseArtifactPolicy.ps1')
Confirm-ReleaseAssets $candidate $targetVersion 'approved'
$name = "UpdateCenter-Setup-$tag.exe"
$sidecarName = "$name.sha256"
$markerName = "UpdateCenter-$tag-update.json"
function Get-FixedFileVersion([IO.FileInfo]$File) {
    $info = $File.VersionInfo
    return [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart).ToString()
}
$assets = @(foreach ($asset in Get-ChildItem -LiteralPath $candidate -File) {
    $digest = (Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($asset.Extension -ceq '.exe' -and (Get-FixedFileVersion $asset) -cne "$targetVersion.0") {
        throw "Wrong PE file version for $($asset.Name)."
    }
    @{name=$asset.Name; state='uploaded'; digest="sha256:$digest"; size=$asset.Length;
        browser_download_url=($root + 'download/' + $tag + '/' + $asset.Name)}
})
$json = @{tag_name=$tag; html_url=($root + 'tag/' + $tag); draft=$false; prerelease=$false; assets=$assets} | ConvertTo-Json -Compress -Depth 4
$fileInfo = @{}
foreach ($asset in $assets) { $fileInfo[$asset.name] = $asset }
$setupHash = $fileInfo[$name].digest.Substring(7)
$setupSize = $fileInfo[$name].size
$sidecarHash = $fileInfo[$sidecarName].digest.Substring(7)
$sidecarSize = $fileInfo[$sidecarName].size
$markerHash = $fileInfo[$markerName].digest.Substring(7)
$markerSize = $fileInfo[$markerName].size
$markerJson = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $candidate $markerName)))

# Official release executable digests. The public Setup builds consumed the
# same app bytes as the Portable asset. Include optional 1.1.4 if supplied.
if ($targetVersion -cin '2.1.1','2.1.2','2.1.3','2.1.4') {
    $known = @{
        '2.0.0'=@($corrected200,'8AA2B4BB7846FB5CE9EE45E4012B6AD920E05F06CEB64710B14B48B77200860F')
        '2.0.2'=@($public202,$setup202)
        '2.1.0'=@($corrected210,$setup210)
    }
    if ($targetVersion -ceq '2.1.2') { $known.Remove('2.0.0') }
    if ($targetVersion -cin '2.1.2','2.1.3','2.1.4') {
        $known['2.1.1'] = @($public211,$setup211)
    }
    if ($targetVersion -cin '2.1.3','2.1.4') { $known['2.1.2'] = @($public212,$setup212) }
    if ($targetVersion -ceq '2.1.4') { $known['2.1.3'] = @($public213,$setup213) }
    if (-not $known.ContainsKey($PredecessorVersion)) { throw 'Unexpected Setup predecessor.' }
    $mode = if ($PredecessorVersion -ceq '2.0.0') { 'historical' } else { 'approved' }
    Confirm-ReleaseAssets $predecessors $PredecessorVersion $mode
    $public = [ordered]@{ $PredecessorVersion = $known[$PredecessorVersion] }
} elseif ($targetVersion -ceq '2.1.0') {
    Confirm-ReleaseAssets $predecessors '2.0.2' 'approved'
    $public = [ordered]@{ '2.0.2'=@($public202,$setup202) }
} else {
    $public = [ordered]@{
        '1.1.5'=@($previous115,'91B3F3A8A75B7A199C19B6F1B9D5A496A7DC7BAA5D4B54C8446F5D434E74EB54')
        '2.0.0'=@($corrected200,'8AA2B4BB7846FB5CE9EE45E4012B6AD920E05F06CEB64710B14B48B77200860F')
    }
    if (@(Get-ChildItem -LiteralPath $predecessors -Filter '*v1.1.4*').Count -gt 0) {
        $public['1.1.4'] = @($previous114,'93A713252171B8B364E835FFF52CE3EB74D2F968C2D2609BE785EF758A98105C')
    }
}
foreach ($version in $public.Keys) {
    $names = @("UpdateCenter-v$version-Portable.exe","UpdateCenter-Setup-v$version.exe")
    for ($i = 0; $i -lt $names.Count; $i++) {
        $asset = Get-Item -LiteralPath (Join-Path $predecessors $names[$i])
        $digest = (Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash
        $sidecar = [IO.File]::ReadAllText($asset.FullName + '.sha256')
        $expectedLine = "$digest  $($asset.Name)"
        if ((Get-FixedFileVersion $asset) -cne "$version.0" -or $digest -cne $public[$version][$i] -or
            $sidecar -cnotin @($expectedLine, ($expectedLine + [char]10), ($expectedLine + [char]13 + [char]10))) {
            throw "Wrong public predecessor package or checksum for $($asset.Name)."
        }
        if ($i -eq 0) { $installedHash = $digest }
    }
    $installedVersion = "$version.0"
    if ((& $policy) -ne $true) { throw "The packaged v$targetVersion Setup predicate rejected the public v$version predecessor." }
    Write-Output "PASS PublicSetupPredecessor_$version $installedHash -> $setupHash (simulated stable release)"
}
if ($targetVersion -cin '2.1.0','2.1.1','2.1.2','2.1.3','2.1.4') {
    # Keep the actual PE version and the same release metadata for the negative control.
    $replacementDigit = if ($installedHash[0] -ceq '0') { '1' } else { '0' }
    $installedHash = $replacementDigit + $installedHash.Substring(1)
    if ((& $policy) -ne $false) { throw 'A substituted installed executable was accepted.' }
    if ($targetVersion -cin '2.1.1','2.1.2','2.1.3','2.1.4') {
        Write-Output "PASS SetupRejectsSubstitutedPayload_$PredecessorVersion"
        Write-Output "PASS SetupMigration$($targetVersion.Replace('.', ''))_$PredecessorVersion"
    } else {
        Write-Output 'PASS SetupRejectsSubstituted202Payload'
        Write-Output 'PASS SetupMigration210'
    }
}
