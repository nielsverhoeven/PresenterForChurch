# SPDX-License-Identifier: GPL-3.0-only
# Build the engine and the NDI gateway, then run the desktop app from source.
# Usage: .\tools\run-dev.ps1 [pfc-desktop arguments]   e.g. --library C:\temp\pfc.db --demo --no-engine
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
Write-Host '== engine (cargo build --release -p pfc-engine)'
Push-Location (Join-Path $root 'src/native')
try { cargo build --release -p pfc-engine; if ($LASTEXITCODE -ne 0) { throw 'cargo build failed' } } finally { Pop-Location }
Write-Host '== NDI gateway (dotnet build)'
dotnet build (Join-Path $root 'src/dotnet/Pfc.NdiGateway') -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'gateway build failed' }
Write-Host '== desktop app'
dotnet run --project (Join-Path $root 'src/dotnet/Pfc.Desktop') -c Release -- @args
