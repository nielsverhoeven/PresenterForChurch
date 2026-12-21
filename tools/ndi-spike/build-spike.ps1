# SPDX-License-Identifier: GPL-3.0-only
# Builds pfc-engine (release) and Pfc.NdiGateway (NativeAOT, win-x64) into tools\ndi-spike\bin.
# Needs: Rust (rustup, stable) and the .NET 10 SDK with the "Desktop development with C++" build tools for NativeAOT.
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$bin = Join-Path $PSScriptRoot "bin"
New-Item -ItemType Directory -Force $bin | Out-Null
Push-Location (Join-Path $root "src\native")
try { cargo build --release -p pfc-engine; Copy-Item "target\release\pfc-engine.exe" $bin -Force } finally { Pop-Location }
dotnet publish (Join-Path $root "src\dotnet\Pfc.NdiGateway") -c Release -r win-x64 -o $bin
Write-Host "Built into $bin"
