# Called only after a successful script test. Keep failed fixtures for investigation.
param([Parameter(Mandatory)][string]$Path)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../lib/IsolatedBuild.ps1')
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts/testresults'))
$full = [IO.Path]::GetFullPath($Path)
$relative = [IO.Path]::GetRelativePath($root, $full)
if ($relative -cnotmatch '^(\.benchmark-cleanup|script-tests|validation-scripts)[/\\][a-f0-9]{32}$') {
    throw "Unexpected script test directory: $full"
}
Assert-AudioPilotBuildPath $full
if (Get-ChildItem -LiteralPath $full -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1) {
    throw "Refusing to remove a script fixture containing links: $full"
}
Remove-Item -LiteralPath $full -Recurse -Force
