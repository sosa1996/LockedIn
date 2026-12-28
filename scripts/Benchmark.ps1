#requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$oldTier=$env:DOTNET_TieredCompilation
Push-Location $root
try {
    & .\Build.ps1 -CompileOnly
    $runner='.\tests\bin\Release\net10.0-windows\win-x64\LockedIn.Tests.exe'
    # Avoid hot code changing JIT tiers halfway through a sample series.
    $env:DOTNET_TieredCompilation='0'
    & $runner --profile-only
    if($LASTEXITCODE){throw 'Core comparison failed.'}
    & $runner --profile-mail --managed
    if($LASTEXITCODE){throw 'Managed mail benchmark failed.'}
    & $runner --profile-mail
    if($LASTEXITCODE){throw 'Hybrid mail benchmark failed.'}
} finally {
    $env:DOTNET_TieredCompilation=$oldTier
    Pop-Location
}
