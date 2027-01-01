#requires -Version 7.4
[CmdletBinding()]
param(
    [switch]$RequireBoth,
    [switch]$Hosted,
    [hashtable]$Candidate,
    [string]$Directory = (Join-Path (Split-Path -Parent $PSScriptRoot) '.local')
)
$ErrorActionPreference = 'Stop'
# Only single-line, public app IDs can enter build arguments. Do not pass an OAuth
# download, client secret, token or path to a key to MSBuild.
$ids = [ordered]@{Microsoft=''; Google=''}
foreach ($provider in @('Microsoft','Google')) {
    if ($null -ne $Candidate) {
        $value = ([string]$Candidate[$provider]).Trim()
        if ($value.Length -eq 0 -and -not $RequireBoth) { continue }
    } else {
        $file = if ($Hosted -and $provider -eq 'Google') { 'Google.hosted.id' } else { "$provider.id" }
        $path = Join-Path $Directory $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            if ($RequireBoth) { throw "Missing $provider desktop app ID. See docs/Publisher.md." }
            Write-Host "$provider sign-in requires a local registration in this build."
            continue
        }
        $item = Get-Item -LiteralPath $path
        if ($item.Length -gt 512 -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a short $provider desktop app ID file."
        }
        $value = [IO.File]::ReadAllText($item.FullName).Trim()
    }
    if ($provider -eq 'Microsoft') {
        $id = [Guid]::Empty
        if (-not [Guid]::TryParseExact($value,'D',[ref]$id) -or $id -eq [Guid]::Empty) {
            throw 'Invalid Microsoft public application ID.'
        }
    } elseif ($value.Length -ge 300 -or $value -cnotmatch '\A[0-9]+-[a-zA-Z0-9_-]+\.apps\.googleusercontent\.com\z') {
        throw 'Expected a public Google Desktop app client ID only.'
    }
    $ids[$provider] = $value
    if ($null -eq $Candidate) { Write-Host "$provider public desktop ID included." }
}
[pscustomobject]$ids
