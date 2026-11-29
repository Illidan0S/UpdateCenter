param([Parameter(Mandatory)][ValidateSet('verify','publish')][string]$Mode)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = 'Illidan0S/UpdateCenter'
$product = 'fd46b74c581ad515700abe40706296f6f1d8c501'
$tag = 'v2.0.2'
$releaseId = 461874560
$api = "repos/$repo"
$releasePath = "$api/releases/$releaseId"
$notesHash = 'CC4963442B19011EAFC1CACEAD36853133B95D2EC45549B021B1C8A88BCA2BA6'
# Independent pins from the approved FREEZE-RC2.json and the verified draft receipt.
$assets = @(
    @{name='UpdateCenter-Setup-v2.0.2.exe'; id=807780837; bytes=54721294; sha='04818D3958E975F8177C293B24452C7205706460908EAF605CAB6D8D473F2AA3'}
    @{name='UpdateCenter-Setup-v2.0.2.exe.sha256'; id=807780990; bytes=97; sha='B9379436AEF719ED3ADF5C737DD71A3BA98C656ED2D328D5D01FA72E5E24AAF7'}
    @{name='UpdateCenter-v2.0.2-Portable.exe'; id=807781031; bytes=199435678; sha='3A7484BF9E8ACDE5F89230B5BCBFB195EE81FE12A45FBD63DF02B7D532488191'}
    @{name='UpdateCenter-v2.0.2-Portable.exe.sha256'; id=807781450; bytes=100; sha='C03A2564EC58817B80A449E1AA5800BB23AB825170A0CB285591A7B7A0876EC6'}
    @{name='UpdateCenter-v2.0.2-update.json'; id=807781493; bytes=230; sha='333E670EAE0FAFA935EFA1353F197E0D58E3D20FE4ECFAC38ABF9660EF0374AE'}
)

function Read-Api([string]$Path) {
    $data = gh api $Path
    if ($LASTEXITCODE -ne 0) { throw "GitHub API read failed for $Path" }
    $data | ConvertFrom-Json
}

function Confirm-Repository {
    if ($env:GITHUB_REPOSITORY -cne $repo -or $env:GITHUB_REF -cne 'refs/heads/main' -or
        $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:RELEASE_TAG -cne $tag -or
        $env:RELEASE_VERSION -cne '2.0.2' -or $env:UNSIGNED_UPDATE_APPROVED_TAG -cne $tag) {
        throw 'Repository, ref, event, version or repository approval differs.'
    }
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cne $env:GITHUB_SHA -or $head -ceq $product) { throw 'Unexpected workflow checkout.' }
    $workflowBase = 'f3a4944d503796193a9ed9a64f878e2ffacd3dce'
    $parents = git show -s --format=%P HEAD
    if ($LASTEXITCODE -ne 0 -or $parents -cne $workflowBase) { throw 'Unexpected workflow revision parent.' }
    $baseParents = git show -s --format=%P $workflowBase
    if ($LASTEXITCODE -ne 0 -or $baseParents -cne $product) { throw 'Unexpected product parent of the workflow.' }
    $changed = @(git diff --name-only $product HEAD --)
    $expected = @('.github/scripts/Publish-Frozen202.ps1','.github/workflows/publish-frozen-202.yml')
    if ($LASTEXITCODE -ne 0 -or $changed.Count -ne 2 -or (Compare-Object $expected $changed -CaseSensitive)) {
        throw 'Workflow commit includes unexpected changes.'
    }
    $main = Read-Api "$api/git/ref/heads/main"
    if ($main.object.sha -cne $head) { throw 'main moved from the dispatched workflow commit.' }
}

function Confirm-AssetMetadata($release) {
    if ($release.assets.Count -ne $assets.Count) { throw 'Expected exactly five assets.' }
    foreach ($pin in $assets) {
        $match = @($release.assets | Where-Object name -CEQ $pin.name)
        if ($match.Count -ne 1) { throw "Missing or duplicate asset $($pin.name)" }
        $asset = $match[0]
        if ($asset.id -ne $pin.id -or $asset.size -ne $pin.bytes -or $asset.state -cne 'uploaded' -or
            $asset.digest -cne ('sha256:' + $pin.sha.ToLowerInvariant())) { throw "Unexpected asset $($pin.name)" }
    }
}

function Confirm-Draft {
    $release = Read-Api $releasePath
    $body = [Text.Encoding]::UTF8.GetBytes($release.body.Replace("`r`n","`n"))
    if ($release.id -ne $releaseId -or !$release.draft -or $release.prerelease -or $null -ne $release.published_at -or
        $release.tag_name -cne $tag -or $release.target_commitish -cne $product -or
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($body)) -cne $notesHash) {
        throw 'Draft ID, release state, destination or release notes changed.'
    }
    Confirm-AssetMetadata $release
}

function Confirm-NoCompetingBuild {
    $active = @(gh api --paginate "$api/actions/workflows/release.yml/runs?per_page=100" --jq '.workflow_runs[] | select(.status != "completed") | .id')
    if ($LASTEXITCODE -ne 0 -or $active.Count -ne 0) { throw "Competing or unverifiable release.yml run: $active" }
}

function Confirm-ReleaseBytes([string]$Directory) {
    foreach ($pin in $assets) {
        $path = Join-Path $Directory $pin.name
        if ((Get-Item -LiteralPath $path).Length -ne $pin.bytes -or (Get-FileHash -LiteralPath $path).Hash -cne $pin.sha) {
            throw "Downloaded bytes differ for $($pin.name)"
        }
        if ($pin.name.EndsWith('.exe')) {
            $info = (Get-Item -LiteralPath $path).VersionInfo
            if ($info.ProductVersion.Trim() -cne '2.0.2' -or $info.FileVersion.Trim() -cne '2.0.2.0' -or
                (Get-AuthenticodeSignature -LiteralPath $path).Status -ne 'NotSigned') { throw "Unexpected binary metadata for $($pin.name)" }
        }
        Write-Host "$($pin.sha)  $($pin.name)"
    }
    $modeVerified = Get-VerifiedArtifactMode ([xml](Get-Content -Raw -LiteralPath 'UpdateCenter.csproj'))
    if ($modeVerified -cne 'approved') { throw 'Release policy did not approve this unsigned release.' }
    Confirm-ReleaseAssets $Directory '2.0.2' $modeVerified
}

function Confirm-TagAbsent {
    $result = @(git ls-remote --refs "https://github.com/$repo.git" "refs/tags/$tag")
    if ($LASTEXITCODE -ne 0 -or $result.Count -ne 0) { throw 'Tag already exists or its absence could not be established.' }
}
function Confirm-TagTarget {
    $ref = Read-Api "$api/git/ref/tags/$tag"
    if ($ref.ref -cne "refs/tags/$tag" -or $ref.object.type -cne 'commit' -or $ref.object.sha -cne $product) {
        throw 'Git tag does not point directly to the approved product.'
    }
}

Confirm-Repository
. ./scripts/ReleaseArtifactPolicy.ps1
Confirm-TagAbsent
Confirm-NoCompetingBuild
Confirm-Draft
$latest = Read-Api "$api/releases/latest"
if ($latest.id -ne 449257254 -or $latest.tag_name -cne 'v2.0.0') { throw 'Unexpected previous public release.' }

$directory = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString()))).FullName
if ($PSVersionTable.PSVersion -lt [version]'7.4') { throw 'Binary redirection requires PowerShell 7.4 or later.' }
foreach ($pin in $assets) {
    $path = Join-Path $directory $pin.name
    gh api -H 'Accept: application/octet-stream' "$api/releases/assets/$($pin.id)" > $path
    if ($LASTEXITCODE -ne 0) { throw "Cannot download asset $($pin.id)" }
}
Confirm-ReleaseBytes $directory
Confirm-Draft
if ($Mode -ceq 'verify') {
    Confirm-TagAbsent
    Write-Host "Verified draft $releaseId at $product."
    return
}

$event = Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
if ($event.inputs.mode -cne 'publish') { throw 'A separate explicit publish dispatch is required.' }
$runs = Read-Api "$api/actions/workflows/publish-frozen-202.yml/runs?event=workflow_dispatch&branch=main&head_sha=$env:GITHUB_SHA&per_page=100"
$prior = @($runs.workflow_runs | Where-Object {
    $_.display_title -ceq 'Frozen RC2 / verify' -and $_.head_sha -ceq $env:GITHUB_SHA -and
    $_.run_number -lt [int]$env:GITHUB_RUN_NUMBER -and $_.conclusion -ceq 'success'
})
if (!$prior.Count) { throw 'Missing successful independent verify-only dispatch on this workflow commit.' }
Confirm-Repository
Confirm-NoCompetingBuild
Confirm-TagAbsent
gh api --method POST "$api/git/refs" -f "ref=refs/tags/$tag" -f "sha=$product" --silent
if ($LASTEXITCODE -ne 0) { throw 'Tag creation failed. Read the remote ref before taking further action.' }
Confirm-TagTarget
Confirm-Draft
Confirm-ReleaseBytes $directory
Confirm-NoCompetingBuild
Confirm-TagTarget
Confirm-Draft
$published = gh api --method PATCH $releasePath -f "tag_name=$tag" -f "target_commitish=$product" -F draft=false -F prerelease=false -f make_latest=true
if ($LASTEXITCODE -ne 0) { throw 'Publication response uncertain. Read this release by ID.' }
$release = $published | ConvertFrom-Json
if ($release.id -ne $releaseId -or $release.draft -or $release.prerelease -or $release.tag_name -cne $tag -or !$release.published_at) {
    throw 'Unexpected publication response.'
}
Confirm-AssetMetadata $release
Write-Host "Published $($release.html_url) from $product."
