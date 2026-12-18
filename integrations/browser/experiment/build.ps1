#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$output = Join-Path $root 'artifacts/browser-speech-lab'
$null = New-Item -ItemType Directory -Path $output -Force
foreach ($name in 'detector.js', 'frames.js', 'lab.html', 'lab.js', 'manifest.json') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $output
}
Copy-Item -LiteralPath (Join-Path $root 'AudioPilot/Services/Speech/silero_vad_16k_op15.onnx') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.txt') -Destination $output
Write-Output $output
