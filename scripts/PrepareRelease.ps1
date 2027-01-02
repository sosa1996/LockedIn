#requires -Version 7.4
# Prepare the two public downloads. This script never pushes or publishes.
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$NoRestore,
    [switch]$LoadTest
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$files = [ordered]@{
    'Directory.Build.props' = '(?<=<Version>)[0-9.]+(?=</Version>)'
    'src/app.manifest'      = '(?<=<assemblyIdentity version=")[0-9.]+(?=\.0" name="LockedIn\.Desktop")'
    'native/Cargo.toml'     = '(?m)(?<=^version = ")[0-9.]+(?="\r?$)'
    'native/Cargo.lock'     = '(?m)(?<=^name = "lockedin_core"\r?\nversion = ")[0-9.]+(?="\r?$)'
}
$old = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (!$Version) { $Version = $old }
if ($Version -cnotmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z' -or
    @($Version.Split('.') | Where-Object { [int]$_ -gt 65534 }).Count -or [version]$Version -lt [version]$old) {
    throw 'Use a three-part release number equal to or newer than the current build.'
}
$changes = @{}
foreach ($entry in $files.GetEnumerator()) {
    $path = Join-Path $root $entry.Key
    if ((Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected link in version inputs.' }
    $text = [IO.File]::ReadAllText($path)
    $found = [regex]::Matches($text,$entry.Value)
    if ($found.Count -ne 1 -or $found[0].Value -cne $old) { throw "Inconsistent version in $($entry.Key)." }
    if ($old -cne $Version) { $changes[$path] = [regex]::Replace($text,$entry.Value,$Version) }
}
foreach ($entry in $changes.GetEnumerator()) {
    [IO.File]::WriteAllText($entry.Key,$entry.Value,[Text.UTF8Encoding]::new($false))
}
& (Join-Path $root 'Build.ps1') -RequireBrowserSignIn -SignUpdate -NoRestore:$NoRestore -LoadTest:$LoadTest
$artifacts = Join-Path $root 'artifacts'
$release = Join-Path $artifacts "Release-$Version-Hosted"
$publish = Join-Path $artifacts "GitHub/$Version"
foreach ($dir in @($artifacts,(Join-Path $artifacts 'GitHub'),$publish)) {
    if ([IO.Directory]::CreateDirectory($dir).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected link in output path.' }
}
$outputs = [ordered]@{ 'LockedIn.Installer.exe'='LockedInSetup.exe'; 'LockedIn.Portable.zip'='LockedIn-win-x64.zip' }
foreach ($file in Get-ChildItem -LiteralPath $publish -Force) {
    if ($file.Name -cnotin $outputs.Keys -or $file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'The GitHub output folder contains unexpected files.'
    }
}
foreach ($entry in $outputs.GetEnumerator()) {
    $from = Join-Path $release $entry.Value
    $to = Join-Path $publish $entry.Key
    Copy-Item -LiteralPath $from -Destination $to -Force
    if ((Get-FileHash -LiteralPath $to).Hash -cne (Get-FileHash -LiteralPath $from).Hash) { throw 'Release copy failed verification.' }
}
Write-Host "Ready for GitHub tag $Version. Attach both files from $publish to the latest stable release."
