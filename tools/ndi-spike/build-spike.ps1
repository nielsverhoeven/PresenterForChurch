# SPDX-License-Identifier: GPL-3.0-only
# Builds pfc-engine (release) and Pfc.NdiGateway (NativeAOT, win-x64) into tools\ndi-spike\bin.
# Needs: Rust (rustup, stable), the .NET 10 SDK and the Visual Studio C++ build tools (for the NativeAOT link).
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$bin = Join-Path $PSScriptRoot "bin"
New-Item -ItemType Directory -Force $bin | Out-Null

# The NativeAOT link step calls vswhere.exe to find the C++ linker; it is often not on PATH.
$vswhereDir = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if (-not (Get-Command vswhere.exe -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $vswhereDir "vswhere.exe"))) {
    $env:PATH = "$vswhereDir;$env:PATH"
}

function Invoke-Checked([string]$what, [scriptblock]$cmd) {
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

Push-Location (Join-Path $root "src\native")
try {
    Invoke-Checked "cargo build" { cargo build --release -p pfc-engine }
    Copy-Item "target\release\pfc-engine.exe" $bin -Force
} finally { Pop-Location }
Invoke-Checked "dotnet publish" { dotnet publish (Join-Path $root "src\dotnet\Pfc.NdiGateway") -c Release -r win-x64 -o $bin }
foreach ($f in "pfc-engine.exe", "Pfc.NdiGateway.exe") {
    if (-not (Test-Path (Join-Path $bin $f))) { throw "$f is missing after the build" }
}
Write-Host "Built into $bin"
