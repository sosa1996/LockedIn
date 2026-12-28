[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Application,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'The Windows .NET Framework 4.x compiler is required for Setup.' }
$app = (Get-Item -LiteralPath $Application).FullName
$destinationDir = [IO.Directory]::CreateDirectory($Destination).FullName
$intermediate = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/installer')).FullName
$remove = Join-Path $intermediate 'Uninstall.exe'
$setup = Join-Path $destinationDir 'LockedInSetup.exe'
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must have three parts.' }
$attrs = Join-Path $intermediate 'Metadata.cs'
$assemblyInfo = @"
using System.Reflection;
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyProduct("LockedIn")]
[assembly: AssemblyCompany("LockedIn")]
[assembly: AssemblyTitle("LockedIn Setup")]
"@
[IO.File]::WriteAllText($attrs,$assemblyInfo)
$compilerArgs = @('/nologo','/target:winexe','/optimize+','/platform:x64','/codepage:65001','/warnaserror+',
    "/win32icon:$root\src\Assets\LockedIn.ico","/win32manifest:$root\src\app.manifest",
    '/reference:System.dll','/reference:System.Core.dll','/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll')
& $csc @compilerArgs "/out:$remove" $attrs "$root\installer\Product.cs" "$root\installer\Uninstall.cs"
if ($LASTEXITCODE -ne 0) { throw 'Uninstaller compilation failed.' }
$manifest = Join-Path $intermediate 'LockedIn.install'
$hashes = [string[]]@('LockedIn per-user x64',$version,(Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash,(Get-FileHash -LiteralPath $remove -Algorithm SHA256).Hash)
[IO.File]::WriteAllLines($manifest,$hashes,[Text.Encoding]::ASCII)
& $csc @compilerArgs "/out:$setup" "/resource:$app,LockedIn.exe" "/resource:$remove,Uninstall.exe" "/resource:$manifest,LockedIn.install" $attrs "$root\installer\Product.cs" "$root\installer\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'Setup compilation failed.' }
Write-Host "Built $setup"
