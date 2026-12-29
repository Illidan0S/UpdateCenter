[CmdletBinding()]
param([string]$SmokeRunner)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$policyPath = Join-Path $root 'scripts/ReleaseArtifactPolicy.ps1'
if (!(Test-Path -LiteralPath $policyPath -PathType Leaf)) { throw 'Missing exact-tag release and manifest contract.' }
. $policyPath

function Check([bool]$Value, [string]$Case) {
    if (!$Value) { throw "FAIL $Case" }
    Write-Output "PASS $Case"
}
function Reject([scriptblock]$Action, [string]$Case) {
    try { & $Action | Out-Null } catch { Write-Output "PASS $Case"; return }
    throw "FAIL $Case (accepted)"
}
function Project([string]$Version, [string]$OptIn) {
    [xml]"<Project><PropertyGroup><Version>$Version</Version><UnsignedReleaseVersion>$OptIn</UnsignedReleaseVersion></PropertyGroup></Project>"
}
$repo = 'Illidan0S/UpdateCenter'
$v = '8.7.6'
$tag = 'v8.7.6'
$app = Project $v $v
Check ((Get-UnsignedReleaseMode $app $tag $tag $repo) -ceq 'approved') 'ExactProjectTagAndRepositoryOptIn'
[xml]$current = Get-Content -LiteralPath (Join-Path $root 'UpdateCenter.csproj') -Raw
$props = $current.SelectSingleNode('/Project/PropertyGroup[Version]')
Check ($props.Version -ceq '2.1.4' -and $props.AssemblyVersion -ceq '2.1.4.0' -and
    $props.FileVersion -ceq '2.1.4.0' -and $props.InformationalVersion -ceq '2.1.4' -and
    $props.UnsignedReleaseVersion -ceq '2.1.4') 'Coherent214ProjectAndSetupVersion'
Reject { Get-UnsignedReleaseMode $current 'v2.1.4' 'v2.1.3' $repo } 'PreviousReleaseCannotApprove214'
Check ((Get-UnsignedReleaseMode $current 'v2.1.4' 'v2.1.4' $repo) -ceq 'approved') 'Exact214ApprovalRequired'
$next = Project '2.1.0' '2.1.0'
Reject { Get-UnsignedReleaseMode $next 'v2.1.0' 'v2.0.2' $repo } 'PreviousReleaseCannotApprove210'
Check ((Get-UnsignedReleaseMode $next 'v2.1.0' 'v2.1.0' $repo) -ceq 'approved') 'Exact210ApprovalRequired'
Check ((Get-UnsignedReleaseMode (Project $v '2.0.0') $tag $tag $repo) -ceq 'signed') 'StaleProjectPolicyNeedsSignature'
Check ((Get-UnsignedReleaseMode (Project '2.0.0' '2.0.0') 'v2.0.0' $tag $repo) -ceq 'historical') 'Corrected200HistoricalFourAssets'
Check ((Get-UnsignedReleaseMode (Project '2.0.1' '2.0.1') 'v2.0.1' 'v2.0.1' $repo) -ceq 'signed') 'Published201NeverAuthorized'
foreach ($bad in '', 'v8.7.5', 'V8.7.6', 'v8.*.*', ' v8.7.6') {
    Reject { Get-UnsignedReleaseMode $app $tag $bad $repo } "RejectApproval[$bad]"
}
Reject { Get-UnsignedReleaseMode $app '' $tag $repo } 'UntaggedOptInRefused'
Reject { Get-UnsignedReleaseMode $app 'V8.7.6' $tag $repo } 'TagCaseMatters'
Reject { Get-UnsignedReleaseMode $app $tag $tag 'different/UpdateCenter' } 'ForeignRepository'
Reject { Get-UnsignedReleaseMode (Project '08.7.6' '08.7.6') 'v08.7.6' 'v08.7.6' $repo } 'NoncanonicalVersion'
Check ((Get-UnsignedReleaseMode (Project '1.9.0' '1.9.0') 'v1.9.0' 'v1.9.0' $repo) -ceq 'signed') 'ArbitraryHistoricalVersionNeedsSignature'

$sandbox = [IO.Directory]::CreateTempSubdirectory('updatecenter-release-fixture-').FullName
$portable = "UpdateCenter-$tag-Portable.exe"
$setup = "UpdateCenter-Setup-$tag.exe"
$marker = "UpdateCenter-$tag-update.json"
$markerPath = Join-Path $sandbox $marker
try {
    foreach ($name in $portable, $setup) {
        $path = Join-Path $sandbox $name
        [IO.File]::WriteAllText($path, "fixture $name")
        $sha = (Get-FileHash -LiteralPath $path).Hash
        [IO.File]::WriteAllText("$path.sha256", "$sha  $name")
    }
    Confirm-ReleaseAssets $sandbox $v 'signed'
    Confirm-ReleaseAssets $sandbox $v 'historical'
    Reject { Confirm-ReleaseAssets $sandbox $v 'approved' } 'MissingManifest'
    New-UnsignedUpdateManifest $sandbox $v
    Confirm-ReleaseAssets $sandbox $v 'approved'
    $receipt = (Get-FileHash -LiteralPath (Get-ChildItem -LiteralPath $sandbox -File | Sort-Object Name).FullName -Algorithm SHA256).Hash -join ','
    Confirm-MigrationReceipt $sandbox approved $receipt
    $draft = @{tag_name=$tag; draft=$true; prerelease=$false; assets=@(foreach ($item in Get-ChildItem -LiteralPath $sandbox -File) {
        @{name=$item.Name; state='uploaded'; size=$item.Length; digest='sha256:' + (Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant()}
    })}
    Confirm-MigrationDraft $sandbox approved $receipt $tag $draft
    Write-Output 'PASS MatchingDraftReceipt'
    Reject { Confirm-MigrationDraft $sandbox approved $receipt 'v8.7.7' $draft } 'WrongDraftTag'
    $draft.draft = $false
    Reject { Confirm-MigrationDraft $sandbox approved $receipt $tag $draft } 'NotPrivateDraft'
    $draft.draft = $true
    foreach ($remote in $draft.assets) {
        $digest = $remote.digest
        $remote.digest = ''
        Reject { Confirm-MigrationDraft $sandbox approved $receipt $tag $draft } "MissingDraftDigest[$($remote.name)]"
        $remote.digest = $digest
    }
    Reject { Confirm-MigrationReceipt $sandbox signed $receipt } 'MigrationRequiresApprovedMode'
    Reject { Confirm-MigrationReceipt $sandbox approved '' } 'MissingMigrationReceipt'
    foreach ($asset in Get-ChildItem -LiteralPath $sandbox -File) {
        $bytes = [IO.File]::ReadAllBytes($asset.FullName)
        try {
            [IO.File]::AppendAllText($asset.FullName, 'x')
            Reject { Confirm-MigrationReceipt $sandbox approved $receipt } "MigrationReceiptRejectsChange[$($asset.Name)]"
        } finally { [IO.File]::WriteAllBytes($asset.FullName, $bytes) }
    }
    $original = [IO.File]::ReadAllBytes($markerPath)
    $json = [Text.Encoding]::UTF8.GetString($original) | ConvertFrom-Json
    Check (($json.PSObject.Properties.Name -join ',') -ceq 'schema,repository,tag,portableSha256,setupSha256' -and
        $json.schema -is [long] -and $json.schema -eq 1 -and $json.repository -ceq $repo -and $json.tag -ceq $tag -and
        $json.portableSha256 -ceq (Get-FileHash -LiteralPath (Join-Path $sandbox $portable)).Hash -and
        $json.setupSha256 -ceq (Get-FileHash -LiteralPath (Join-Path $sandbox $setup)).Hash) 'ManifestBindsBothFinalByteStreams'
    if (!$SmokeRunner) {
        $SmokeRunner = Join-Path $PSScriptRoot 'UpdateCenter.SmokeTests/bin/Release/net10.0-windows10.0.17763.0/win-x64/UpdateCenter.SmokeTests.exe'
    }
    $notesPath = Join-Path $root 'docs/RELEASE-2.1.2.md'
    $output = @(& $SmokeRunner --migration-notes-212 $notesPath)
    $output
    if ($LASTEXITCODE -ne 0 -or 'PASS MigrationNotes212' -cnotin $output) { throw 'Invalid 2.1.2 release notes.' }
    $notesPath = Join-Path $root 'docs/RELEASE-2.1.3.md'
    $output = @(& $SmokeRunner --migration-notes-213 $notesPath)
    $output
    if ($LASTEXITCODE -ne 0 -or 'PASS MigrationNotes213' -cnotin $output) { throw 'Invalid 2.1.3 release notes.' }
    $notesPath = Join-Path $root 'docs/RELEASE-2.1.4.md'
    $output = @(& $SmokeRunner --migration-notes-214 $notesPath)
    $output
    if ($LASTEXITCODE -ne 0 -or 'PASS MigrationNotes214' -cnotin $output) { throw 'Invalid 2.1.4 release notes.' }
    & $SmokeRunner --unsigned-update-authorization $markerPath
    if ($LASTEXITCODE -ne 0) { throw 'Production authorization reader rejected the workflow fixture.' }
    Reject { New-UnsignedUpdateManifest $sandbox $v } 'ExistingManifestNeverOverwritten'
    Reject { Confirm-ReleaseAssets $sandbox $v 'signed' } 'SignedReleaseRejectsUnexpectedManifest'
    Reject { Confirm-ReleaseAssets $sandbox $v 'historical' } 'HistoricalReleaseRejectsUnexpectedManifest'
    [IO.File]::WriteAllText($markerPath, [Text.Encoding]::UTF8.GetString($original).Replace($tag, 'v8.7.5'))
    Reject { Confirm-ReleaseAssets $sandbox $v 'approved' } 'IncorrectManifestTag'
    [IO.File]::WriteAllBytes($markerPath, $original)
    $portablePath = Join-Path $sandbox $portable
    [IO.File]::AppendAllText($portablePath, 'changed')
    [IO.File]::WriteAllText("$portablePath.sha256", "$( (Get-FileHash -LiteralPath $portablePath).Hash )  $portable")
    Reject { Confirm-ReleaseAssets $sandbox $v 'approved' } 'ReplacedPortableAndSidecarDoNotMatchApproval'
    [IO.File]::Delete($markerPath)
    $line = [IO.File]::ReadAllText("$portablePath.sha256")
    [IO.File]::WriteAllText("$portablePath.sha256", $line, [Text.Encoding]::Unicode)
    Reject { Confirm-ReleaseAssets $sandbox $v 'signed' } 'SidecarMustBeReadableByProduct'
} finally {
    foreach ($name in $portable, $setup, "$portable.sha256", "$setup.sha256", $marker) { [IO.File]::Delete((Join-Path $sandbox $name)) }
    [IO.Directory]::Delete($sandbox)
}

$workflow = Get-Content -LiteralPath (Join-Path $root '.github/workflows/release.yml') -Raw
Check (!$workflow.Contains('--clobber') -and $workflow.Contains('--verify-tag') -and
    $workflow.Contains('refs/tags/$releaseTag^{commit}') -and $workflow.Contains('vars.UNSIGNED_UPDATE_APPROVED_TAG')) 'WorkflowNeverReplacesAssetsAndBindsCommit'
Check ([regex]::Matches($workflow, '(?m)^\s+Confirm-ReleaseAssets ').Count -eq 2 -and
    [regex]::Matches($workflow, '(?m)^\s+New-UnsignedUpdateManifest ').Count -eq 1 -and
    [regex]::Matches($workflow, '(?m)^\s+\$mode = Get-VerifiedArtifactMode ').Count -eq 2) 'IndependentBuildAndPublicationValidation'

$qa = Get-Content -LiteralPath (Join-Path $root '.github/workflows/rc-verify.yml') -Raw
foreach ($suite in '--scan-213','--features-213','--ui-213',
        '--scope-recipe','--copy-selection','--msi-identity','--msix-upgrades','--r3-b1') {
    $command = "run: dotnet run --project .\Tests\UpdateCenter.SmokeTests --configuration Release --no-build --no-restore -- $suite"
    foreach ($job in $workflow,$qa) {
        $runs = [regex]::Matches($job, '(?m)^ +' + [regex]::Escape($command) + '\r?$')
        Check ($runs.Count -eq 1) "SingleOfflineCommand$suite"
        $position = $runs[0].Index
        Check ($position -gt $job.IndexOf('Initialize-TestTemp.ps1') -and
            $job.IndexOf('Initialize-TestTemp.ps1') -gt 0 -and
            $position -lt $job.IndexOf('Verify-ReleaseMigration.ps1')) "IsolatedPreMigrationSuite$suite"
    }
}
Check ($qa.Contains('branches: [qa/rc-202-self-update, qa/rc-210-self-update, qa/rc-211-self-update, qa/rc-212-self-update, qa/rc-213-self-update, qa/rc-214-self-update]') -and $qa.Contains('contents: read') -and
    !$qa.Contains('contents: write') -and !$qa.Contains('gh release') -and !$qa.Contains('tags:') -and
    $qa.Contains('Verify-ReleaseMigration.ps1')) 'DedicatedQaBranchChecksMigrationWithoutPublishing'
$gate = $workflow.IndexOf('Verify-ReleaseMigration.ps1')
Check ($gate -gt $workflow.IndexOf('Confirm-ReleaseAssets $artifacts') -and
    $gate -lt $workflow.IndexOf('actions/upload-artifact')) 'MigrationChecksFinalBytesBeforeUpload'
$stagedGate = $workflow.IndexOf('Confirm-MigrationReceipt $env:CANDIDATE_DIRECTORY')
Check ($workflow.Contains('$staging = $env:GITHUB_REF -ceq ''refs/heads/qa/replacement-214''') -and
    $workflow.Contains('$env:GITHUB_EVENT_NAME -cne ''workflow_dispatch''') -and
    $workflow.Contains('$env:GITHUB_REPOSITORY -cne ''Illidan0S/UpdateCenter''') -and
    $workflow.Contains('$env:RELEASE_TAG_INPUT -cne ''v2.1.4'' -or $env:UNSIGNED_UPDATE_APPROVED_TAG -cne ''v2.1.4''') -and
    $workflow.Contains('$tagCommit -cne ''92d168861ffce61200d72662878816b24345dbd7''') -and
    $workflow.Contains('git merge-base --is-ancestor $tagCommit $env:GITHUB_SHA') -and
    $workflow.Contains('elseif ($LASTEXITCODE -ne 0 -or $tagCommit -ne $env:GITHUB_SHA)')) 'Replacement214RequiresApprovedBranchAndOriginalTag'
Check ($stagedGate -gt $gate -and $stagedGate -lt $workflow.IndexOf('actions/upload-artifact') -and
    $workflow.Contains('VERIFIED_HASHES: ${{ steps.migration.outputs.hashes }}') -and
    $workflow.Contains('git ls-remote --exit-code --refs origin $tagRef $branchRef') -and
    $workflow.Contains('release_tag: ${{ steps.version.outputs.publish_tag }}') -and
    $workflow.Contains("if: needs.build.outputs.release_tag != '' && github.ref != 'refs/heads/qa/replacement-214'") -and
    $workflow.IndexOf('contents: write') -gt $workflow.IndexOf('actions/upload-artifact')) 'Replacement214ChecksReceiptWithoutPublishing'
Check ($workflow.Contains("if: (steps.version.outputs.value == '2.0.2' || steps.version.outputs.value == '2.1.0' || steps.version.outputs.value == '2.1.1' || steps.version.outputs.value == '2.1.2' || steps.version.outputs.value == '2.1.3' || steps.version.outputs.value == '2.1.4') && steps.version.outputs.unsigned_release == 'true'") -and
    $workflow.Contains('CANDIDATE_DIRECTORY: ${{ steps.package.outputs.directory }}') -and
    $workflow.Contains('Verify-ReleaseMigration.ps1 -CandidateDirectory $env:CANDIDATE_DIRECTORY')) 'FinalMigrationRequiredIncluding214'
Check ([regex]::Matches($workflow, 'qa/rc-212-self-update').Count -eq 4) 'Qa212IsolatedFromPublishing'
Check ([regex]::Matches($workflow, 'qa/rc-213-self-update').Count -eq 4) 'Qa213IsolatedFromPublishing'
Check ([regex]::Matches($workflow, 'qa/rc-214-self-update').Count -eq 4) 'Qa214IsolatedFromPublishing'
Check ($workflow.Contains('if ($env:RELEASE_TAG -cin ''v2.1.2'',''v2.1.3'',''v2.1.4'') { ''--draft'' }')) 'Release214RemainsDraft'
Check ($workflow.Contains('if ($env:RELEASE_TAG -cin ''v2.1.3'',''v2.1.4'')') -and
    $workflow.IndexOf('Confirm-MigrationDraft $env:ASSET_DIRECTORY') -gt $workflow.IndexOf('gh release create')) 'VerifyUploadedDraftDigests'
$compare = $workflow.IndexOf('Confirm-MigrationReceipt $env:ASSET_DIRECTORY $mode $env:MIGRATED_HASHES')
Check ($workflow.Contains('$env:RELEASE_VERSION -cin @(''2.1.0'', ''2.1.1'', ''2.1.2'', ''2.1.3'', ''2.1.4'')') -and
    $workflow.Contains('-ExportVerifiedHashes')) 'RequireMigrationReceiptIncluding214'
Check ($workflow.Contains('migration_hashes: ${{ steps.migration.outputs.hashes }}') -and
    $workflow.Contains('MIGRATED_HASHES: ${{ needs.build.outputs.migration_hashes }}') -and
    $compare -gt $workflow.IndexOf('Confirm-ReleaseAssets $env:ASSET_DIRECTORY') -and
    $compare -lt $workflow.IndexOf('gh release create')) 'PublicationBoundToMigratedAssets'
