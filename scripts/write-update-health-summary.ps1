param([Parameter(Mandatory)][string]$ReportPath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$report = Get-Content -LiteralPath $ReportPath -Raw | ConvertFrom-Json -DateKind String
if ($report.channel -cne 'stable' -or $report.action -notin 'checked','renewed','unchanged') { throw 'Invalid stable health report.' }
function Format-Deadline([string]$Value, [int]$Hours = 0) {
    [DateTimeOffset]::Parse($Value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime.AddHours($Hours).ToString('u')
}
"### Stable feed $($report.action)"
"TUF timestamp revision $([long]$report.metadataVersion)"
''
'| Role | Revision | Expires (UTC) | Maintenance |'
'| --- | ---: | --- | --- |'
"| Timestamp | $([long]$report.metadataVersion) | $(Format-Deadline $report.expires.timestamp) | Automatic renewal due $(Format-Deadline $report.expires.timestamp -18) |"
"| Snapshot | $([long]$report.snapshotVersion) | $(Format-Deadline $report.expires.snapshot) | Automatic |"
"| Targets | $([long]$report.targetsVersion) | $(Format-Deadline $report.expires.targets) | Renew offline before $(Format-Deadline $report.expires.targets -168) |"
"| Root | $([long]$report.rootVersion) | $(Format-Deadline $report.expires.root) | Rotate offline before $(Format-Deadline $report.expires.root -336) |"
''
"Online signing stops at $(Format-Deadline $report.expires.targets -24) unless targets are renewed."
if ($report.warnings.Count) { '**Attention required. Review the expiry warnings in the health report.**' }
