[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    if (-not (Get-Command node -CommandType Application -ErrorAction SilentlyContinue)) {
        throw 'Website, browser extension and Stream Deck checks require Node.js on PATH.'
    }
    & node --check website/site.js
    if ($LASTEXITCODE -ne 0) { throw 'Website JavaScript syntax check failed.' }
    & node --test 'integrations/browser/tests/*.test.js' integrations/browser/experiment/detector.test.js
    if ($LASTEXITCODE -ne 0) { throw 'Browser extension tests failed.' }
    & node --test integrations/stream-deck/plugin.test.js scripts/tests/pages-recovery.test.mjs scripts/tests/website-navigation.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Stream Deck or website tests failed.' }
    & pwsh -NoProfile -File scripts/tests/test-website.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Website build checks failed.' }
}
finally {
    Pop-Location
}
