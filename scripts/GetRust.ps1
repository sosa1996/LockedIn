#requires -Version 7.4
# Optional local toolchain for Windows PCs without Rust. Run from a trusted checkout.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
if (-not $IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64.' }
$ProgressPreference='SilentlyContinue'
$base=Split-Path -Parent $PSScriptRoot
$cache=[IO.Directory]::CreateDirectory((Join-Path $base '.tools/rust-archives')).FullName
$target=Join-Path $base '.tools/rust'
if (Test-Path -LiteralPath $target) {throw 'Local Rust folder already exists. It was not changed.'}
# SHA-256 of the .tar.gz archives in the 2026-12-24 stable release manifest.
$hashes=[ordered]@{
    'rust-mingw'='47b0c2af0b844f5c6582f0b388568aec365b5d56fd1232f0bd881b8629b81ffe'
    'cargo'='98e3090311bb908af0438b71203c43df198d5f981803abdf7a54d6b47dba0c22'
    'rustc'='6e6889270a534bd683eccfd77ab02b85fd7a117c86182943c093f4542fd4d768'
    'rust-std'='ad659fcd7efa25f0507ecc1c41333c515760a2231d4d81330dd682ecf3135e4e'
}
$stage=[IO.Directory]::CreateDirectory((Join-Path $cache ('stage-'+[Guid]::NewGuid().ToString('N')))).FullName
foreach ($component in $hashes.Keys) {
    $name="$component-1.101.0-x86_64-pc-windows-gnu"
    $archive=Join-Path $cache "$name.tar.gz"
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $hashes[$component]){
        Invoke-WebRequest -Uri "https://static.rust-lang.org/dist/2026-12-24/$name.tar.gz" -OutFile $archive -TimeoutSec 300
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $hashes[$component]) {throw "SHA-256 mismatch for $name."}
    $inner=if($component -eq 'rust-std'){'rust-std-x86_64-pc-windows-gnu'}else{$component}
    tar.exe -xf $archive -C $stage --strip-components 2 "$name/$inner"
    if ($LASTEXITCODE) {throw "Unable to unpack $name."}
    Write-Host "Verified $name"
}
if ((Split-Path -Parent ([IO.Path]::GetFullPath($stage))) -ne $cache -or
    [IO.Path]::GetFullPath($target) -ne [IO.Path]::Combine($base,'.tools','rust')) { throw 'Unexpected toolchain location.' }
[IO.Directory]::Move($stage,$target)
& (Join-Path $target 'bin/rustc.exe') --version
if ($LASTEXITCODE) {throw 'Compiler check failed.'}
