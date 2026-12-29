#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='File')]
param(
    [Parameter(Mandatory, ParameterSetName='File')][string]$ManifestPath,
    [Parameter(Mandatory, ParameterSetName='Test')][switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
# Accept a Graph-format Entra application export. Only its public appId leaves this
# script. Never copy the manifest or a credential into a build property or log.
function Read-LockedInMicrosoftManifest([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    if ($file -isnot [IO.FileInfo] -or $file.Extension -ine '.json' -or $file.Length -lt 1 -or $file.Length -gt 524288 -or
        $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $file.FullName.StartsWith('\\')) {
        throw 'Choose a small local Microsoft Entra application manifest in JSON format.'
    }
    try {
        $raw = [IO.File]::ReadAllText($file.FullName, [Text.UTF8Encoding]::new($false,$true))
        if ($raw -match '"(client_secret|secretText|private_key|refresh_token|access_token)"\s*:\s*"[^"]+') { throw 'Credentials' }
        $manifest = ConvertFrom-Json -InputObject $raw -AsHashtable -Depth 30 -ErrorAction Stop
        if ($manifest -isnot [Collections.IDictionary]) { throw 'Wrong root' }
        return $manifest
    } catch { throw 'Choose a Microsoft Graph app manifest without secrets or tokens.' }
}

function Assert-LockedInMicrosoftRegistration([Collections.IDictionary]$App) {
    $id = [guid]::Empty
    if ($App.appId -isnot [string] -or -not [guid]::TryParseExact($App.appId,'D',[ref]$id) -or $id -eq [guid]::Empty) {
        throw 'The manifest needs the issued Application (client) ID. A template or object ID cannot enable sign-in.'
    }
    if ($App.displayName -cne 'LockedIn' -or $App.signInAudience -cne 'AzureADandPersonalMicrosoftAccount' -or
        $App.api.requestedAccessTokenVersion -ne 2) {
        throw 'Use LockedIn with the audience for any Entra directory and personal Microsoft accounts and token version 2.'
    }
    if ($App.publicClient.redirectUris -isnot [array] -or $App.publicClient.redirectUris.Count -ne 1 -or
        $App.publicClient.redirectUris[0] -cnotin 'http://localhost','http://localhost/' -or
        $App.web.redirectUris.Count -gt 0 -or $App.spa.redirectUris.Count -gt 0 -or
        $App.web.implicitGrantSettings.enableAccessTokenIssuance -or $App.web.implicitGrantSettings.enableIdTokenIssuance) {
        throw 'Use only the mobile and desktop redirect http://localhost. Disable implicit grants.'
    }
    if ($App.passwordCredentials.Count -gt 0 -or $App.keyCredentials.Count -gt 0 -or $App.isFallbackPublicClient) {
        throw 'Use a dedicated desktop registration without keys, secrets or fallback public-client flows.'
    }
    if ($App.requiredResourceAccess -isnot [array] -or $App.requiredResourceAccess.Count -ne 1 -or
        $App.requiredResourceAccess[0].resourceAppId -ine '00000003-0000-0000-c000-000000000000') {
        throw 'Configure only Microsoft Graph delegated permissions for this desktop client.'
    }
    $permissions = $App.requiredResourceAccess[0].resourceAccess
    $required = @(
        'e1fe6dd8-ba31-4d61-89e7-88639da4683d', # User.Read
        '024d486e-b451-40bb-833d-3e66d98c5c73', # Mail.ReadWrite
        'e383f46e-2787-4529-855e-0e479a3ffac0', # Mail.Send
        '7427e0e9-2fba-42fe-b0c0-848c9e6a8182'  # offline_access
    )
    # A declaration lets the publisher document optional features for administrators.
    # ProviderOptions.Scope still requests only what this account is configured to use.
    $sharedRead = '5df07973-7d5d-46ed-9847-1271055cbd51' # Mail.ReadWrite.Shared
    $sharedSend = 'a367ab51-6b49-43bf-a716-a1fb06d2a174' # Mail.Send.Shared
    $allowed = $required + @(
        '1ec239c2-d7c9-4623-a91a-a9775856bb36', # Calendars.ReadWrite
        '818c620a-27a9-40bd-a6a5-d96f7d610b4b', # MailboxSettings.ReadWrite
        $sharedRead, $sharedSend
    )
    if ($permissions -isnot [array] -or $permissions.Count -lt $required.Count -or $permissions.Count -gt $allowed.Count) {
        throw 'Declare only the delegated Microsoft Graph permissions listed in docs/Microsoft.md.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($permission in $permissions) {
        if ($permission -isnot [Collections.IDictionary] -or $permission.type -isnot [string] -or
            $permission.type -cne 'Scope' -or $permission.id -isnot [string] -or
            $permission.id -notin $allowed -or -not $seen.Add($permission.id)) {
            throw 'Unexpected, repeated or application-level Graph permission. See docs/Microsoft.md.'
        }
    }
    if (-not $seen.IsSupersetOf([string[]]$required)) {
        throw 'Use delegated User.Read, Mail.ReadWrite, Mail.Send and offline_access.'
    }
    if ($seen.Contains($sharedRead) -ne $seen.Contains($sharedSend)) {
        throw 'Declare both shared mailbox permissions together or omit both.'
    }
    return $id.ToString('D')
}

if ($SelfTest) {
    $template = Join-Path $PSScriptRoot 'Microsoft.application.json'
    $valid = Read-LockedInMicrosoftManifest $template
    $valid.appId = [guid]::NewGuid().ToString('D')
    if ((Assert-LockedInMicrosoftRegistration $valid) -ne $valid.appId) { throw 'Unexpected app ID.' }
    $all = $valid.requiredResourceAccess[0].resourceAccess
    if ($all.Count -ne 8) { throw 'The publisher template must cover each supported feature.' }
    # Keep older basic-mail registrations usable. Check order independence and
    # every combination of calendar, automatic replies and shared mail.
    foreach ($features in 0..7) {
        $subset = $all[3..0]
        if ($features -band 1) { $subset += $all[4] }
        if ($features -band 2) { $subset += $all[5] }
        if ($features -band 4) { $subset += $all[7..6] }
        $valid.requiredResourceAccess[0].resourceAccess = $subset
        if ((Assert-LockedInMicrosoftRegistration $valid) -ne $valid.appId) { throw 'Optional feature validation failed.' }
    }
    $cases = @(
        { param($a) $a.Remove('appId'); $a.id = [guid]::NewGuid().ToString() }
        { param($a) $a.signInAudience = 'AzureADMyOrg' }
        { param($a) $a.signInAudience = 'PersonalMicrosoftAccount' }
        { param($a) $a.signInAudience = 'AzureADMultipleOrgs' }
        { param($a) $a.api.requestedAccessTokenVersion = 1 }
        { param($a) $a.publicClient.redirectUris = @('http://localhost.example.invalid/') }
        { param($a) $a.web = @{redirectUris=@('https://example.invalid/')} }
        { param($a) $a.web = @{implicitGrantSettings=@{enableAccessTokenIssuance=$true}} }
        { param($a) $a.passwordCredentials = @(@{keyId='dummy'}) }
        { param($a) $a.isFallbackPublicClient = $true }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[0].type = 'Role' }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[4].type = 'Role' }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[4].id = 'ef54d2bf-783f-4e0f-bca1-3210c0444d99' }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[5].id = [guid]::NewGuid().ToString() }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[5].id = $a.requiredResourceAccess[0].resourceAccess[4].id.ToUpperInvariant() }
        { param($a) $a.requiredResourceAccess[0].resourceAccess = $a.requiredResourceAccess[0].resourceAccess[1..7] }
        { param($a) $a.requiredResourceAccess[0].resourceAccess = $a.requiredResourceAccess[0].resourceAccess[0..6] }
        { param($a) $a.requiredResourceAccess[0].resourceAccess = $a.requiredResourceAccess[0].resourceAccess[0,1,2,3,4,5,7] }
        { param($a) $a.requiredResourceAccess[0].resourceAccess += @{type='Scope';id=[guid]::NewGuid().ToString()} }
        { param($a) $a.requiredResourceAccess[0].resourceAccess[2].id = $a.requiredResourceAccess[0].resourceAccess[0].id }
        { param($a) $a.requiredResourceAccess[0].resourceAccess = @() }
        { param($a) $a.requiredResourceAccess[0].resourceAppId = [guid]::NewGuid().ToString() }
    )
    foreach ($alter in $cases) {
        $bad = Read-LockedInMicrosoftManifest $template
        $bad.appId = $valid.appId
        & $alter $bad
        $blocked = $false
        try { $null = Assert-LockedInMicrosoftRegistration $bad } catch { $blocked = $true }
        if (-not $blocked) { throw 'Unsafe or unsupported registration passed the check.' }
    }
    Write-Host "PASS Microsoft desktop registration, 8 feature combinations and $($cases.Count) invalid configurations"
    return
}
Assert-LockedInMicrosoftRegistration (Read-LockedInMicrosoftManifest $ManifestPath)
