param(
    [Parameter(Mandatory)][string]$ReleaseTag,
    [Parameter(Mandatory)][string]$DefaultBranch,
    [string]$ExpectedCommit,
    [switch]$RequireTag
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$source = git rev-parse HEAD
if ($LASTEXITCODE -or $source -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot resolve release source' }
if ($ExpectedCommit -and $source -cne $ExpectedCommit) { throw 'Checkout differs from tested immutable source' }
git merge-base --is-ancestor $source "refs/remotes/origin/$DefaultBranch"
if ($LASTEXITCODE) { throw 'Release source must already be merged into the default branch' }

git show-ref --verify --quiet "refs/tags/$ReleaseTag"
if ($LASTEXITCODE -eq 0) {
    $taggedCommit = git rev-parse "refs/tags/$ReleaseTag^{commit}"
    if ($LASTEXITCODE) { throw 'Cannot resolve existing tag commit' }
    if ($source -cne $taggedCommit) { throw 'Existing immutable tag belongs to another commit; use a new version for changes' }
} elseif ($LASTEXITCODE -ne 1 -or $RequireTag) {
    throw 'Cannot resolve immutable tag'
}
$source
