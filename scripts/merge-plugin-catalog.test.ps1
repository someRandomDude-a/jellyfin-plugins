$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('opencode/catalog-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $root | Out-Null
try {
    $old = Join-Path $root 'old.json'; $next = Join-Path $root 'next.json'; $output = Join-Path $root 'merged.json'
    function Entry($id, $version) { $tag='v'+(($version -split '\.')[0..2] -join '.'); @{ guid=$id; name=$id; versions=@(@{ version=$version; checksum='abc'; targetAbi='12.3.0.0'; sourceUrl="https://github.com/test/repository/releases/download/$tag/$id-$version.zip" }) } }
    $a = '09514a9e-f7a0-4c5a-91bc-3a46338298ca'; $b = '4b047046-a550-4415-b204-4206f1f18201'
    $unchanged = Entry $b '2.0.0.0'
    ConvertTo-Json -InputObject @((Entry $a '1.0.0.0'), $unchanged) -Depth 10 | Set-Content $old
    ConvertTo-Json -InputObject @((Entry $a '1.1.0.0')) -Depth 10 | Set-Content $next
    & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output
    $result = @(Get-Content $output -Raw | ConvertFrom-Json)
    if ($result.Count -ne 2 -or @($result | Where-Object guid -eq $a)[0].versions.Count -ne 2) { throw 'Plugin/history lost' }
    if ((@($result | Where-Object guid -eq $b)[0] | ConvertTo-Json -Depth 10 -Compress) -ne ($unchanged | ConvertTo-Json -Depth 10 -Compress)) { throw 'Other plugin changed' }
    Copy-Item $output $old -Force
    & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output
    $tampered = @(Get-Content $next -Raw | ConvertFrom-Json); $tampered[0].versions[0].checksum = 'changed'
    ConvertTo-Json -InputObject $tampered -Depth 10 | Set-Content $next
    $rejected = $false
    try { & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output } catch { $rejected = $true }
    if (!$rejected) { throw 'Immutable version replacement accepted' }
    $calls = [Collections.Generic.List[object]]::new()
    $global:publishedParent = $null
    function gh {
        $arguments = @($args); $raw = $input | Out-String
        $body = if ($raw.Trim()) { $raw | ConvertFrom-Json } else { $null }
        $calls.Add(@{ arguments=$arguments; body=$body }); $global:LASTEXITCODE = 0
        $path = @($arguments | Where-Object { $_ -like 'repos/test/repository/*' })
        $path = if ($path.Count) { $path[0] } else { '' }
        if ($path -match '/git/matching-refs/heads/catalog$') {
            if ($global:publishedParent) { return '[{"ref":"refs/heads/catalog","object":{"sha":"parent-sha"}}]' }
            return '[]'
        }
        if ($path -match '/git/matching-refs/heads/') { return '[]' }
        if ($path -eq 'repos/test/repository/git/commits/parent-sha') { return '{"tree":{"sha":"tree-sha"}}' }
        if ($path -match '/git/trees/tree-sha') {
            $entries = @('linux-x64','linux-arm64','win-x64' | ForEach-Object { @{ path="manifest-$_.json"; sha="blob-$_" } }) + @{ path='releases.json'; sha='blob-summary' }
            return (ConvertTo-Json -InputObject @{ tree=@($entries); truncated=$false } -Depth 10 -Compress)
        }
        if ($path -match '/git/blobs/blob-(linux-x64|linux-arm64|win-x64)$') {
            $bytes = [Text.Encoding]::UTF8.GetBytes((Get-Content (Join-Path $root "published-$($Matches[1]).json") -Raw))
            return (ConvertTo-Json -InputObject @{ encoding='base64'; content=[Convert]::ToBase64String($bytes) } -Compress)
        }
        if ($path -match '/git/blobs/blob-summary$') { return (ConvertTo-Json -InputObject @{ encoding='base64'; content=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{}')) } -Compress) }
        return '{"sha":"mock-sha"}'
    }
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject @((Entry $a '1.1.0.0')) -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root
    $tree = @($calls | Where-Object { $_.arguments -contains 'repos/test/repository/git/trees' })
    $refs = @($calls | Where-Object { ($_.arguments -join ' ') -match 'repos/test/repository/git/refs' })
    if ($tree.Count -ne 1 -or $tree[0].body.tree.Count -ne 4 -or $refs.Count -ne 1 -or ($refs[0].body.ref -ne 'refs/heads/catalog' -and ($refs[0].arguments -join ' ') -notmatch 'git/refs/heads/catalog') -or !($tree[0].body.tree.path -contains 'releases.json')) { throw 'Platform feeds and release metadata must publish atomically to the combined branch' }
    $suite = @((Entry $a '1.2.0.0'), (Entry $b '2.1.0.0'))
    foreach ($id in @('bc9c3d3e-6da3-4ee5-91cd-c429d58ad901','3de88ba1-6d5c-49f5-854b-65a72f473f21','c18d78ec-4b70-47cf-a0d2-936d987c37ba')) { $suite += Entry $id '1.0.0.0' }
    # The retired standalone plugin is history, not a current release target.
    $retired = Entry 'a6429fb2-c67c-459d-b6a7-579c4a05dace' '0.3.16.0'
    ConvertTo-Json -InputObject (@(Get-Content $old -Raw | ConvertFrom-Json) + $retired) -Depth 10 | Set-Content $old
    ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content $next
    & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output
    $result = @(Get-Content $output -Raw | ConvertFrom-Json)
    if ($result.Count -ne 6 -or @($result | Where-Object guid -eq $a)[0].versions.Count -ne 3 -or @($result | Where-Object guid -eq $b)[0].versions.Count -ne 2) { throw 'Suite merge lost plugin history' }
    if (@($result | Where-Object guid -eq $retired.guid)[0].versions[0].version -ne '0.3.16.0') { throw 'Retired plugin history was not retained' }
    Copy-Item $output $old -Force
    & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output
    if ((Get-Content $old -Raw) -cne (Get-Content $output -Raw)) { throw 'Suite merge not idempotent' }
    $published = Join-Path $root 'published.json'
    & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $published -ExcludeIdentity $retired.guid
    $dropped = @(Get-Content $published -Raw | ConvertFrom-Json)
    if ($dropped.Count -ne 5 -or @($dropped | Where-Object guid -eq $retired.guid).Count) { throw 'Retired identity was not removed from the published catalog' }
    $retiredTarget = Join-Path $root 'retired-target.json'
    ConvertTo-Json -InputObject @($retired) -Depth 10 | Set-Content $retiredTarget
    $rejected = $false
    try { & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $retiredTarget -Previous $old -Output $output -ExcludeIdentity $retired.guid } catch { $rejected = $true }
    if (!$rejected) { throw 'Excluded identity accepted as a release target' }
    $suite[1].versions[0].checksum = 'changed'
    ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content $next
    $rejected = $false
    try { & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output } catch { $rejected = $true }
    if (!$rejected) { throw 'Suite immutable version replacement accepted' }
    $suite[1].versions[0].checksum = 'abc'
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
        Copy-Item $old (Join-Path $root "published-$runtime.json") -Force
    }
    $calls.Clear()
    $global:publishedParent = $true
    & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins
    $tree = @($calls | Where-Object { $_.arguments -contains 'repos/test/repository/git/trees' })
    $refs = @($calls | Where-Object { ($_.arguments -join ' ') -match 'repos/test/repository/git/refs' })
    $blobs = @($calls | Where-Object { $_.arguments -contains 'repos/test/repository/git/blobs' })
    if ($tree.Count -ne 1 -or $tree[0].body.tree.Count -ne 4 -or $refs.Count -ne 1 -or $blobs.Count -ne 4) { throw 'Suite catalogs and release metadata must publish atomically' }
    if ($tree[0].body.base_tree -ne 'tree-sha') { throw 'Suite publication must build on the existing catalog tree' }
    foreach ($blob in $blobs[0..2]) {
        $entries = @([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($blob.body.content)) | ConvertFrom-Json)
        if ($entries.Count -ne 5) { throw 'Published suite catalog lost released entries' }
        if (@($entries | Where-Object guid -eq $retired.guid).Count) { throw 'Published suite catalog still advertises the retired plugin' }
    }
    $summary=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($blobs[3].body.content)) | ConvertFrom-Json
    if (@($summary.PSObject.Properties).Count -ne 5 -or $summary.PSObject.Properties.Name -contains 'AutomaticDeletionRequests' -or $summary.PrivateSyncPlay.version -ne '1.2.0.0' -or $summary.DiscordBridge.version -ne '2.1.0.0') { throw 'README metadata lost independently published plugin versions or kept the retired plugin' }
    $calls.Clear(); $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root } catch { $rejected = $true }
    if (!$rejected -or $calls.Count) { throw 'Selected mode accepted a suite or wrote before validation' }
    $manager = Entry '280b0e25-bd86-4b8e-bd44-5d78ef04547d' '2.0.0.0'
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject @($manager) -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins -Manager
    $blobs = @($calls | Where-Object { $_.arguments -contains 'repos/test/repository/git/blobs' })
    if ($blobs.Count -ne 4) { throw 'Manager publication requires three catalogs and the summary' }
    foreach ($blob in $blobs[0..2]) {
        $entries = @([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($blob.body.content)) | ConvertFrom-Json)
        if ($entries.Count -ne 1 -or $entries[0].guid -ne $manager.guid) { throw 'Manager cutover left a standalone binary installable' }
    }
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        Copy-Item (Join-Path $root "manifest-$runtime.json") (Join-Path $root "published-$runtime.json") -Force
        ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    $calls.Clear(); $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins } catch { $rejected = $_.Exception.Message -like 'Standalone modules*' }
    if (!$rejected -or @($calls | Where-Object { $_.arguments -contains 'PATCH' }).Count) { throw 'Standalone publication revived old identities after Manager cutover' }
    $calls.Clear()
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject @($retired) -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root } catch { $rejected = $true }
    if (!$rejected -or $calls.Count) { throw 'Selected mode accepted the retired identity or contacted GitHub' }
    # A retired or unexpected extra identity must fail before any GitHub API call.
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject (@($suite) + $retired) -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins } catch { $rejected = $true }
    if (!$rejected -or $calls.Count) { throw 'Retired or unexpected suite identity accepted or contacted GitHub' }
    # A missing current identity must also fail before any GitHub API call.
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject @($suite[0..3]) -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins } catch { $rejected = $true }
    if (!$rejected -or $calls.Count) { throw 'Incomplete current suite accepted or contacted GitHub' }
    foreach ($runtime in @('linux-x64','linux-arm64','win-x64')) {
        ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content (Join-Path $root "manifest-$runtime.json")
    }
    $mismatched = @($suite[0..3]) + @((Entry '1aa06e5f-4760-4397-a547-ae037cd4b722' '1.0.0.0'))
    ConvertTo-Json -InputObject $mismatched -Depth 10 | Set-Content (Join-Path $root 'manifest-win-x64.json')
    $rejected = $false
    try { & "$PSScriptRoot/publish-combined-catalog.ps1" -Repository test/repository -Directory $root -AllPlugins } catch { $rejected = $true }
    if (!$rejected -or $calls.Count) { throw 'Mismatched suite identities accepted' }
    $suite[4] = $suite[0]
    ConvertTo-Json -InputObject $suite -Depth 10 | Set-Content $next
    $rejected = $false
    try { & "$PSScriptRoot/merge-plugin-catalog.ps1" -Incoming $next -Previous $old -Output $output } catch { $rejected = $true }
    if (!$rejected) { throw 'Duplicate incoming identities accepted' }
    Write-Output 'PASS combined catalog: single/suite publication, preserved history, retired-identity removal, idempotence, immutable versions and cross-platform identity validation (mocked GitHub only)'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
