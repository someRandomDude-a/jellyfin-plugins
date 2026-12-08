param([string]$Archive = '')
$ErrorActionPreference = 'Stop'
if (![OperatingSystem]::IsWindows() -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'This published win-x64 storage fixture currently requires Windows x64; it is not a host compatibility matrix'
}
. (Join-Path $PSScriptRoot 'test-targets.ps1')
Initialize-TestTargets
$arguments = @((Join-Path $PSScriptRoot 'notifications-published-upgrade.mjs'))
if ($Archive) { $arguments += "--archive=$([IO.Path]::GetFullPath($Archive))" }
& node @arguments
if ($LASTEXITCODE) { throw 'Published Notifications storage upgrade checks failed; see retained results.json' }
