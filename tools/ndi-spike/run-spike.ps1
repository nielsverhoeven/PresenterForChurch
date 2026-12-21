# SPDX-License-Identifier: GPL-3.0-only
<#
.SYNOPSIS
  Spike S1: starts pfc-engine (test pattern) and Pfc.NdiGateway for one NDI source.
.EXAMPLE
  .\run-spike.ps1                                   # 1080p60 UYVA source "PFC Stream" on all NICs
.EXAMPLE
  .\run-spike.ps1 -Adapter 192.0.2.10 -Discovery discovery.example
.EXAMPLE
  .\run-spike.ps1 -Name "PFC Audience" -Format uyvy -Fps 30
#>
param(
    [string]$Name = "PFC Stream",
    [ValidateSet("uyva", "uyvy")][string]$Format = "uyva",
    [string]$Fps = "60",
    [int]$Width = 1920,
    [int]$Height = 1080,
    [string]$Adapter,
    [string]$Discovery,
    [int]$Seconds = 0,
    [string]$Bin = (Join-Path $PSScriptRoot "bin")
)
$ErrorActionPreference = "Stop"
$engine = Join-Path $Bin "pfc-engine.exe"
$gateway = Join-Path $Bin "Pfc.NdiGateway.exe"
foreach ($f in $engine, $gateway) { if (-not (Test-Path $f)) { throw "Missing $f. Run build-spike.ps1 first." } }

$safe = ($Name -replace '[^A-Za-z0-9]', '-').ToLowerInvariant()
$ring = Join-Path $env:TEMP "pfc-$safe.ring"
$gwArgs = @("--ring", $ring, "--name", $Name)
if ($Adapter) { $gwArgs += @("--adapter", $Adapter) }
if ($Discovery) { $gwArgs += @("--discovery", $Discovery) }
if ($Seconds -gt 0) { $gwArgs += @("--seconds", ($Seconds + 3)) }
$engArgs = @("test-pattern", "--ring", $ring, "--width", $Width, "--height", $Height, "--fps", $Fps, "--format", $Format)
if ($Seconds -gt 0) { $engArgs += @("--seconds", $Seconds) }

Write-Host "Ring: $ring"
# Start-Process does not quote arguments with spaces ("PFC Stream"): quote each one.
$gwArgLine = ($gwArgs | ForEach-Object { '"' + ($_ -replace '"', '\"') + '"' }) -join ' '
$gw = Start-Process -FilePath $gateway -ArgumentList $gwArgLine -NoNewWindow -PassThru
Start-Sleep -Milliseconds 300
try {
    & $engine @engArgs
} finally {
    # Give the gateway a moment to repeat the last frame, then stop it.
    Start-Sleep -Seconds 2
    if (-not $gw.HasExited) { Stop-Process -Id $gw.Id }
}
