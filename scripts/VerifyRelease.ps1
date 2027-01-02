#requires -Version 7.4
# Use a trusted copy of the source tree for the expected files and public key.
# This check reads the release. It never runs an executable or extracts a ZIP.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Release,
    [switch]$RequireSigned
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$releaseDir = (Get-Item -LiteralPath $Release -Force).FullName
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version.' }
$identity = ([xml](Get-Content -LiteralPath (Join-Path $root 'src/app.manifest') -Raw)).assembly.assemblyIdentity.version
if ($identity -cne "$version.0") { throw 'The Windows manifest version is out of sync.' }
$files = @(Get-Content -LiteralPath (Join-Path $root 'SourceFiles.txt') | Where-Object { $_ })
$expected = @('LockedIn.exe','LockedInSetup.exe','LockedIn-source.zip','LockedIn-win-x64.zip')
$manifest = Join-Path $releaseDir 'lockedin-update.json'
$signed = Test-Path -LiteralPath $manifest -PathType Leaf
if ($RequireSigned -and !$signed) { throw 'Signed update metadata is missing.' }
if ($signed) { $expected += 'lockedin-update.json' }
$hashes = @{}
foreach ($line in (Get-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS.txt'))) {
    if ($line -cnotmatch '^([a-f0-9]{64})  ([a-zA-Z0-9_.-]+)$' -or $matches[2] -cnotin $expected) {
        throw 'Invalid checksum line or unexpected release file.'
    }
    $hashes.Add($matches[2], $matches[1])
}
foreach ($name in $expected) {
    $path = Join-Path $releaseDir $name
    $item = Get-Item -LiteralPath $path -Force
    if ($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $hashes[$name]) {
        throw "Unexpected release file or SHA-256 mismatch for $name."
    }
}
Write-Host "PASS release checksums for $($expected.Count) files"
foreach ($exe in 'LockedIn.exe','LockedInSetup.exe') {
    $metadata = (Get-Item -LiteralPath (Join-Path $releaseDir $exe)).VersionInfo
    if ($metadata.ProductVersion -cne $version -or $metadata.FileVersion -cne $version) {
        throw "Mismatched Windows version in $exe."
    }
}
Write-Host "PASS application and setup file and product versions match $version"
if ($signed) {
    $data = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    if ($data.Version -cne $version -or $data.Sha256 -cne $hashes['LockedInSetup.exe'].ToUpperInvariant()) {
        throw 'The update metadata refers to a different version or installer.'
    }
    $message = [Text.Encoding]::UTF8.GetBytes(('LockedIn/releases/win-x64{0}{1}{0}{2}{0}' -f [char]10,$version,$data.Sha256))
    $key = [Security.Cryptography.RSA]::Create()
    try {
        $key.ImportFromPem([IO.File]::ReadAllText((Join-Path $root 'src/Assets/UpdateKey.pem')))
        if (!$key.VerifyData($message, [Convert]::FromBase64String($data.Signature),
            [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)) {
            throw 'Unrecognized update signature.'
        }
    } finally { $key.Dispose() }
    Write-Host "PASS update signature binds the installer and version $version"
}
function Test-LockedInArchive([string]$Name, [string[]]$Paths) {
    $remaining = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in $Paths) {
        if ($path -cnotmatch '^[A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*$' -or $path -match '(^|/)(\.{1,2}|\.local|\.tools|\.git|bin|obj|target|artifacts)/' -or
            $path -match '\.(db|eml|pst|msg|log|pfx|key|dll)$' -or !$remaining.Add($path)) { throw 'Unexpected archive manifest.' }
    }
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $releaseDir $Name))
    try {
        foreach ($entry in $zip.Entries) {
            if (!$remaining.Remove($entry.FullName)) { throw "Duplicate or unexpected entry in $Name." }
            $base = if ($entry.FullName -cin 'LockedIn.exe','lockedin-update.json') { $releaseDir } else { $root }
            $item = Get-Item -LiteralPath (Join-Path $base $entry.FullName) -Force
            if ($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
                $item.Length -ne $entry.Length) { throw "Size or type mismatch for $($entry.FullName)." }
            $stream = $entry.Open()
            try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($digest -cne (Get-FileHash -LiteralPath $item.FullName).Hash) { throw "Changed content in $($entry.FullName)." }
        }
        if ($remaining.Count) { throw "Missing files in $Name." }
        Write-Host "PASS $($Paths.Count) matching entries in $Name"
    } finally { $zip.Dispose() }
}
Test-LockedInArchive 'LockedIn-source.zip' $files
$portable = @('LockedIn.exe','README.md') + @($files | Where-Object { $_ -like 'docs/*' })
if ($signed) { $portable = @('lockedin-update.json') + $portable }
Test-LockedInArchive 'LockedIn-win-x64.zip' $portable

