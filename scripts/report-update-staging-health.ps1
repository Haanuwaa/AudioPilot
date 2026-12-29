[CmdletBinding()]
param(
    [switch]$Recovered,
    [ValidateSet('setup','authority','renewal','readback','verification','summary','unknown')][string]$FailureStage = 'unknown',
    [ValidateSet('staging','stable')][string]$Channel = 'staging',
    [ValidatePattern('^https://github.com/Haanuwaa/AudioPilot/actions/runs/[0-9]+$')][string]$RunUrl
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$heartbeatVariable = "UPDATE_$($Channel.ToUpperInvariant())_HEARTBEAT_URL"
$heartbeat = [Environment]::GetEnvironmentVariable($heartbeatVariable, 'Process')
[Environment]::SetEnvironmentVariable($heartbeatVariable, $null, 'Process')
$heartbeatFailed = $false
if ($Recovered -and $heartbeat) {
    try {
        $uri = $null
        $check = [guid]::Empty
        if (-not [Uri]::TryCreate($heartbeat, [UriKind]::Absolute, [ref]$uri) -or
            $uri.Scheme -cne 'https' -or $uri.Host -cne 'hc-ping.com' -or $uri.Port -ne 443 -or
            $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
            -not [guid]::TryParseExact($uri.AbsolutePath.TrimStart('/'), 'D', [ref]$check) -or $check -eq [guid]::Empty -or
            $uri.AbsolutePath -cne ('/' + $check.ToString('D'))) { throw 'Invalid independent heartbeat endpoint.' }
        $null = Invoke-WebRequest -Uri $uri -Method Get -MaximumRedirection 0 -TimeoutSec 15 -ErrorAction Stop
    }
    catch { $heartbeatFailed = $true; $Recovered = $false }
}
$title = "[Updater $Channel] Feed maintenance needs attention"
$issues = @(& gh issue list --repo Haanuwaa/AudioPilot --state open --author 'github-actions[bot]' --search ('in:title "' + $title + '"') --json number,title,body | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $Channel maintenance alerts." }
$matching = @($issues | Where-Object title -CEQ $title)
if ($Recovered) {
    foreach ($issue in $matching) {
        & gh issue close $issue.number --repo Haanuwaa/AudioPilot
        if ($LASTEXITCODE -ne 0) { throw "Cannot close the resolved $Channel alert." }
    }
}
else {
    if (-not $RunUrl) { throw 'A failed maintenance run URL is required.' }
    $stage = if ($heartbeatFailed) { 'heartbeat' } else { $FailureStage }
    $marker = '<!-- AudioPilot latest maintenance failure -->'
    $latest = "$marker`nLatest failure at $([DateTimeOffset]::UtcNow.ToString('u')) in **$stage**. [Inspect the run]($RunUrl)."
    if ($matching.Count -eq 0) {
        $body = "The $Channel feed renewal, its expiry check or independent heartbeat failed. Inspect $RunUrl. Do not reset trust history or publish new package approvals to silence this alert. Installed applications remain usable. Expired metadata must block update installation."
        & gh issue create --repo Haanuwaa/AudioPilot --title $title --body "$body`n`n$latest"
        if ($LASTEXITCODE -ne 0) { throw 'Cannot create the maintenance alert.' }
    }
    elseif ($Channel -eq 'stable') {
        # Keep the original incident and one current failure even when Actions history is pruned.
        $issue = $matching[0]
        $original = ([string]$issue.body -split [regex]::Escape($marker), 2)[0].TrimEnd()
        & gh issue edit $issue.number --repo Haanuwaa/AudioPilot --body "$original`n`n$latest"
        if ($LASTEXITCODE -ne 0) { throw 'Cannot update the stable maintenance alert.' }
    }
}
if ($heartbeatFailed) { throw "The independent $Channel heartbeat failed. Check feed renewal separately. The private monitor URL is omitted." }
