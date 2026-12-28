#requires -Version 7.4
[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference='Stop'
$base = Split-Path -Parent $PSScriptRoot
$local = Join-Path $base '.tools/rust/bin'
$oldPath = $env:PATH
$oldHome = $env:CARGO_HOME
$oldFlags = $env:CARGO_ENCODED_RUSTFLAGS
Push-Location (Join-Path $base 'native')
try {
    if (Test-Path -LiteralPath (Join-Path $local 'cargo.exe')) {
        $env:PATH="$local;$oldPath"
        $env:CARGO_HOME=Join-Path $base '.tools/cargo-home'
    }
    $env:CARGO_ENCODED_RUSTFLAGS="--remap-path-prefix=$base=/_/"
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw 'Use a stable x86_64 Windows Rust toolchain, 1.85 or newer.' }
    $hostInfo = (rustc -vV | Select-String '^host: ').Line
    if ($hostInfo -notmatch '^host: x86_64-pc-windows-(gnu|msvc)$') { throw 'Use an x64 Windows Rust toolchain.' }
    $target=Join-Path $base 'artifacts/rust'
    $flags=@('--locked','--offline','--release','--target-dir',$target)
    if ($Test) {
        $packages = (cargo metadata --locked --offline --format-version 1 | ConvertFrom-Json).packages
        if ($LASTEXITCODE -or $packages.Count -ne 1 -or $packages[0].name -ne 'lockedin_core' -or $packages[0].dependencies.Count -ne 0) {
            throw 'Unexpected Rust dependencies. Review the package graph and notices before releasing.'
        }
        Write-Host "Verified Rust package graph without external crates."
        cargo test @flags
        if ($LASTEXITCODE) {throw 'Rust tests failed.'}
    }
    cargo build @flags
    if ($LASTEXITCODE) {throw 'Rust compilation failed.'}
} finally {
    Pop-Location
    $env:PATH=$oldPath
    $env:CARGO_HOME=$oldHome
    $env:CARGO_ENCODED_RUSTFLAGS=$oldFlags
}
