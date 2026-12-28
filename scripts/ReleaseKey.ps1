# Requires PowerShell 7 on Windows. This creates a publisher key, not a code signing certificate.
# The private key stays DPAPI-protected in .local and must never be included with the source.
[CmdletBinding()]
param([switch]$ReplacePublicKey)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$public = Join-Path $root 'src/Assets/UpdateKey.pem'
$local = Join-Path $root '.local'
$protectedKey = Join-Path $local 'release.key'
if (Test-Path -LiteralPath $protectedKey) { throw 'A signing key already exists. No changes made.' }
if ((Test-Path -LiteralPath $public) -and -not $ReplacePublicKey) { throw 'This tree already has a trusted public key. Use -ReplacePublicKey only for your own distribution.' }
[IO.Directory]::CreateDirectory($local) | Out-Null
$rsa = [System.Security.Cryptography.RSA]::Create(3072)
try {
    $plain = $rsa.ExportPkcs8PrivateKey()
    $enc = [System.Security.Cryptography.ProtectedData]::Protect($plain, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    [IO.File]::WriteAllBytes($protectedKey, $enc)
    [IO.File]::WriteAllText($public, $rsa.ExportSubjectPublicKeyInfoPem() + [Environment]::NewLine)
    Write-Host 'Wrote public verification key and local Windows-protected release key.'
} finally {
    if ($plain) {[Array]::Clear($plain,0,$plain.Length)}
    $rsa.Dispose()
}
