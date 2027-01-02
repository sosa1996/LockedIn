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
    $version = ([xml](Get-Content -LiteralPath (Join-Path $base 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    $crate = (Get-Content -LiteralPath 'Cargo.toml' | Select-String '^version = "([0-9.]+)"$').Matches.Groups[1].Value
    if ($crate -cne $version) { throw 'Version mismatch. Use scripts/PrepareRelease.ps1 to update both Windows and Rust.' }
    $known = Get-Content -LiteralPath '.\dependencies.json' -Raw | ConvertFrom-Json
    if (($known.name | Sort-Object) -join ',' -cne 'byteorder-lite,image-webp,quick-error') {
        throw 'Unexpected Rust source list. Review the package graph and notices before releasing.'
    }
    foreach ($dependency in $known) {
        $folder = Join-Path 'vendor' $dependency.name
        $index = Join-Path $folder '.cargo-checksum.json'
        if ((Get-FileHash -LiteralPath $index).Hash -ine $dependency.manifest) { throw "Unexpected source manifest for $folder." }
        $meta = Get-Content -LiteralPath $index -Raw | ConvertFrom-Json -AsHashtable
        if ($meta.package -cne $dependency.registry) { throw "Unexpected package checksum for $folder." }
        $contents = Get-ChildItem -LiteralPath $folder -Recurse -Force
        if (@($contents | Where-Object { $_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) }).Count -or
            @($contents | Where-Object { !$_.PSIsContainer }).Count -ne ($meta.files.Count + 1)) { throw "Unexpected files in $folder." }
        foreach ($file in $meta.files.Keys) {
            if ($file -notmatch '^[-A-Za-z0-9_./]+$' -or $file -match '\.\.|^/' -or
                (Get-FileHash -LiteralPath (Join-Path $folder $file)).Hash -ine $meta.files[$file]) {
                throw "Unexpected source content for $folder."
            }
        }
    }
    if ($Test) {
        $packages = (cargo metadata --locked --offline --format-version 1 | ConvertFrom-Json).packages
        $expected = @("lockedin_core@$version") + @($known | ForEach-Object { $_.name + '@' + $_.version })
        $actual = @($packages | ForEach-Object { $_.name + '@' + $_.version })
        if ($LASTEXITCODE -or (Compare-Object $expected $actual) -or
            ($packages.targets.kind | Where-Object { $_ -in 'custom-build','proc-macro' })) {
            throw 'Unexpected Rust dependencies. Review the package graph and notices before releasing.'
        }
        Write-Host "Verified Rust package graph and all three vendored dependency trees."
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
