[CmdletBinding()]
param(
    [string]$CoverageRoot = "artifacts/testresults/coverage/unit",
    [string]$PolicyPath = ".github/quality/coverage-policy.json"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $PolicyPath -PathType Leaf)) {
    throw "Coverage policy file not found: $PolicyPath"
}

if (-not (Test-Path -LiteralPath $CoverageRoot -PathType Container)) {
    throw "Coverage results directory not found: $CoverageRoot"
}

$policy = Get-Content -LiteralPath $PolicyPath -Raw | ConvertFrom-Json
[decimal]$minimumCoverage = $policy.minimumCoveragePercent
[decimal]$ratchetStep = $policy.ratchetStepPercent
[decimal]$nextTarget = $policy.nextTargetPercent

if ($minimumCoverage -le 0) {
    throw "Coverage policy minimumCoveragePercent must be > 0."
}

if ($ratchetStep -le 0) {
    throw "Coverage policy ratchetStepPercent must be > 0."
}

if ($nextTarget -lt $minimumCoverage) {
    throw "Coverage policy invalid: nextTargetPercent ($nextTarget) is below minimumCoveragePercent ($minimumCoverage)."
}

$latestRunPath = Join-Path $CoverageRoot 'latest.json'
if (-not (Test-Path -LiteralPath (Join-Path $CoverageRoot 'run.json') -PathType Leaf) -and (Test-Path -LiteralPath $latestRunPath -PathType Leaf)) {
    $pointer = Get-Content -LiteralPath $latestRunPath -Raw | ConvertFrom-Json -AsHashtable
    if ($pointer.Owner -ne 'AudioPilot.TestRunner' -or $pointer.RunId -cnotmatch '^[a-f0-9]{32}$') { throw 'Invalid coverage run identity.' }
    $CoverageRoot = Join-Path $CoverageRoot $pointer.RunId
}
$runDirectory = Get-Item -LiteralPath $CoverageRoot
if ($runDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Coverage run directory cannot be a link.' }
$run = Get-Content -LiteralPath (Join-Path $runDirectory.FullName 'run.json') -Raw | ConvertFrom-Json -AsHashtable
if ($run.Owner -ne 'AudioPilot.TestRunner' -or $run.RunId -cnotmatch '^[a-f0-9]{32}$' -or
    $run.RunId -cne $runDirectory.Name -or $run.ExitCode -isnot [long] -or $run.ExitCode -ne 0 -or
    $run.Focused -isnot [bool] -or $run.Focused -or $run.Category -ne 'unit') {
    throw 'Coverage requires a successful complete unit run; selected results are invalid, failed, focused, or another category.'
}
$coverageFiles = @(Get-ChildItem -LiteralPath $CoverageRoot -Recurse -Filter "*.cobertura.xml")
if ($coverageFiles.Count -ne 1) {
    throw "Expected exactly one Cobertura report in '$CoverageRoot', but found $($coverageFiles.Count). Run scripts/run-tests.ps1 with -Coverage to create a clean report directory."
}

# Stream the report. Method entries duplicate class lines, and partial classes may share source lines.
if (-not ('AudioPilotCoverage' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

public sealed class AudioPilotCoverage
{
    public int Total { get; private set; }
    public int Covered { get; private set; }
    public int Excluded { get; private set; }

    public AudioPilotCoverage(string path)
    {
        var files = new Dictionary<string, Dictionary<int, bool>>(StringComparer.OrdinalIgnoreCase);
        var generated = new Regex(@"(^|[\\/])obj[\\/]|\.g(?:\.i)?\.cs$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        using var xml = XmlReader.Create(path);
        if (xml.MoveToContent() != XmlNodeType.Element || xml.Name != "coverage")
            throw new InvalidDataException("Invalid Cobertura root.");
        while (xml.ReadToFollowing("class"))
        {
            string file = xml.GetAttribute("filename");
            if (xml.Depth != 4 || string.IsNullOrWhiteSpace(file))
                throw new InvalidDataException("Invalid Cobertura class or missing source path.");
            bool exclude = generated.IsMatch(file);
            if (!files.TryGetValue(file, out var lines)) files.Add(file, lines = new Dictionary<int, bool>());
            using var cls = xml.ReadSubtree();
            while (cls.ReadToFollowing("lines"))
            {
                if (cls.Depth != 1) continue;
                using var entries = cls.ReadSubtree();
                while (entries.ReadToFollowing("line"))
                {
                    if (entries.Depth != 1) continue;
                    if (exclude) { Excluded++; continue; }
                    if (!int.TryParse(entries.GetAttribute("number"), out int number) || number <= 0 ||
                        !long.TryParse(entries.GetAttribute("hits"), out long hits) || hits < 0)
                        throw new InvalidDataException("Invalid Cobertura line in " + file);
                    if (!lines.TryGetValue(number, out bool covered)) Total++;
                    if (covered) continue;
                    lines[number] = hits > 0;
                    if (hits > 0) Covered++;
                }
            }
        }
    }
}
'@
}
$counts = [AudioPilotCoverage]::new($coverageFiles[0].FullName)
$totalLines = $counts.Total
$coveredLines = $counts.Covered
$excludedGeneratedLines = $counts.Excluded
if ($totalLines -eq 0) {
    throw "Coverage report did not contain valid production source lines."
}

[decimal]$coveragePercent = [decimal]$coveredLines * 100 / $totalLines
$displayPercent = [Math]::Round($coveragePercent, 2)
# Keep the display on the same side of each threshold as the measured value.
if ($coveragePercent.CompareTo($minimumCoverage) -ne $displayPercent.CompareTo($minimumCoverage) -or
    $coveragePercent.CompareTo($nextTarget) -ne $displayPercent.CompareTo($nextTarget)) {
    $displayPercent = $coveragePercent
}

Write-Host "Computed unique production line coverage: $displayPercent% ($coveredLines/$totalLines; minimum: $minimumCoverage%; next target: $nextTarget%; excluded generated lines: $excludedGeneratedLines)"

if ($coveragePercent -lt $minimumCoverage) {
    throw "Coverage baseline failed: $displayPercent% ($coveredLines/$totalLines) is below $minimumCoverage%."
}

if ($coveragePercent -ge $nextTarget) {
    throw "Coverage ratchet threshold reached: $displayPercent% ($coveredLines/$totalLines) >= $nextTarget%. Update $PolicyPath in this change."
}
