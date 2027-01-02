#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Release,
    [switch]$SignUpdate
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8 = [Text.UTF8Encoding]::new($false)
$files = Get-Content -LiteralPath (Join-Path $root 'SourceFiles.txt') | Where-Object { $_.Trim().Length -gt 0 }
if (-not ($files -contains 'SourceFiles.txt') -or ($files | Sort-Object -Unique).Count -ne $files.Count) { throw 'Check the source manifest.' }
foreach ($relative in $files) {
    if ($relative -notmatch '^[A-Za-z0-9_./-]+$' -or $relative.Contains('..') -or
        $relative -notmatch '^(\.editorconfig|\.gitignore|\.gitattributes|Build\.ps1|README\.md|NuGet\.config|Directory\.Build\.props|SourceFiles\.txt|native/\.cargo/config\.toml|(docs|installer|scripts|src|tests|native|signin)/[^.].+)$' -or
        $relative -match '(^|/)(credentials|client_secret)[^/]*\.json$' -or
        $relative -match '(^|/)(bin|obj|target|artifacts|node_modules|\.vercel|\.local|\.tools)/|(^|/)\.env|\.(exe|dll|pfx|key|db|pst|eml|msg|zip|log)$') {
        throw "Forbidden source path $relative."
    }
    $item = Get-Item -LiteralPath (Join-Path $root $relative)
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw "Expected a regular file $relative."}
}
function New-LockedInArchive([string]$Name,[string[]]$Paths,[switch]$Portable) {
    $dest = Join-Path $Release $Name
    $sink = [IO.File]::Open($dest,[IO.FileMode]::Create)
    try {
        $zip = [IO.Compression.ZipArchive]::new($sink,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            foreach ($path in $Paths) {
                $base = if ($path -in 'LockedIn.exe','lockedin-update.json') { $Release } else { $root }
                $level = if ($path -eq 'lockedin-update.json') { [IO.Compression.CompressionLevel]::NoCompression } else { [IO.Compression.CompressionLevel]::SmallestSize }
                $entry = $zip.CreateEntry($path,$level)
                $entry.LastWriteTime = [DateTimeOffset]::new(2026,1,1,0,0,0,[TimeSpan]::Zero)
                $stream = $entry.Open()
                try {
                    $inputFile = [IO.File]::OpenRead((Join-Path $base $path))
                    try { $inputFile.CopyTo($stream) } finally {$inputFile.Dispose()}
                } finally { $stream.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $sink.Dispose() }
    $verify = [IO.Compression.ZipFile]::OpenRead($dest)
    try {
        if ($verify.Entries.Count -ne $Paths.Count) {throw "Wrong number of files in $Name."}
        foreach ($entry in $verify.Entries) {
            $base = if ($entry.FullName -in 'LockedIn.exe','lockedin-update.json') { $Release } else { $root }
            $original = (Get-FileHash -LiteralPath (Join-Path $base $entry.FullName) -Algorithm SHA256).Hash
            $inputFile = $entry.Open()
            try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($inputFile)) }
            finally { $inputFile.Dispose() }
            if ($original -cne $actual) {throw "Archive mismatch in $Name for $($entry.FullName)."}
        }
        Write-Host "PASS verified $($Paths.Count) files in $Name"
    } finally { $verify.Dispose() }
}
# Help and license notices are already embedded in the app. Keep the small
# signed record first so 1.0.1 can validate the installer from a range request.
$portable = @('LockedIn.exe')
$artifacts = @('LockedIn.exe','LockedInSetup.exe','LockedIn-win-x64.zip','LockedIn-source.zip')
$manifest = Join-Path $Release 'lockedin-update.json'
if ($SignUpdate) {
    $version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    $digest = (Get-FileHash -LiteralPath (Join-Path $Release 'LockedInSetup.exe') -Algorithm SHA256).Hash
    $bytes = $utf8.GetBytes(("LockedIn/releases/win-x64{0}{1}{0}{2}{0}" -f [char]10,$version,$digest))
    $protectedKey = [IO.File]::ReadAllBytes((Join-Path $root '.local/release.key'))
    $rsa = [Security.Cryptography.RSA]::Create()
    $public = [Security.Cryptography.RSA]::Create()
    try {
        $plain = [Security.Cryptography.ProtectedData]::Unprotect($protectedKey,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
        $used = 0
        $rsa.ImportPkcs8PrivateKey($plain,[ref]$used)
        if ($used -ne $plain.Length) {throw 'Invalid local signing key.'}
        $algo = [Security.Cryptography.HashAlgorithmName]::SHA256
        $padding = [Security.Cryptography.RSASignaturePadding]::Pss
        $signature = $rsa.SignData($bytes,$algo,$padding)
        $public.ImportFromPem([IO.File]::ReadAllText((Join-Path $root 'src/Assets/UpdateKey.pem')))
        if (-not $public.VerifyData($bytes,$signature,$algo,$padding)) {throw 'The signing key does not match the embedded verification key.'}
        $data = [ordered]@{Version=$version; Sha256=$digest; Signature=[Convert]::ToBase64String($signature)}
        [IO.File]::WriteAllText($manifest,($data | ConvertTo-Json),$utf8)
        $artifacts += 'lockedin-update.json'
        # First, stored without compression, so GitHub needs to send only a short prefix.
        $portable = @('lockedin-update.json') + $portable
        Write-Host 'PASS release manifest signed and verified'
    } finally {
        if ($plain) { [Array]::Clear($plain,0,$plain.Length) }
        $rsa.Dispose()
        $public.Dispose()
    }
} elseif (Test-Path -LiteralPath $manifest) {
    # Never distribute a stale manifest left by a previously signed build.
    [IO.File]::Move($manifest,(Join-Path $root ('artifacts/previous-release-'+[Guid]::NewGuid().ToString('N')+'.json')))
}
New-LockedInArchive 'LockedIn-win-x64.zip' $portable -Portable
New-LockedInArchive 'LockedIn-source.zip' $files
$hashes = foreach ($f in $artifacts) {
    (Get-FileHash -LiteralPath (Join-Path $Release $f) -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $f
}
[IO.File]::WriteAllLines((Join-Path $Release 'SHA256SUMS.txt'),[string[]]$hashes,$utf8)
Write-Output $hashes
