# Rebuilds tinyasr.dll from a checkout of https://github.com/dkaraush/tinyasr (needs Rust, x86_64-pc-windows-gnu).
# Usage: powershell -ExecutionPolicy Bypass -File native\tinyasr\build.ps1 -Source <tinyasr checkout>
# The DLL here was built from commit c2e03f26442ab2e4b9e14c3919a85eede2f86d84. The normal app build does not need Rust.
param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference = 'Stop'
$target = Join-Path ([IO.Path]::GetTempPath()) 'claudive-tinyasr'
Push-Location $Source
try {
    $home_ = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
    $env:RUSTFLAGS = "--remap-path-prefix=$home_=cargo --remap-path-prefix=$((Get-Location).Path)=tinyasr -C strip=symbols"
    cargo rustc --release --lib --features c-api --crate-type cdylib --target-dir $target
    if ($LASTEXITCODE -ne 0) { throw 'cargo failed' }
}
finally { Pop-Location }
Copy-Item (Join-Path $target 'release\tinyasr.dll') $PSScriptRoot -Force
