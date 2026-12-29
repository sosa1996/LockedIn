#requires -Version 7.4
[CmdletBinding()]
param([switch]$SelfTest)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use pwsh -STA -File .\scripts\ConfigurePublisher.ps1 on Windows.'
}
Add-Type -AssemblyName PresentationFramework
$project = Split-Path -Parent $PSScriptRoot
$validation = Join-Path $PSScriptRoot 'ProviderIds.ps1'
$configFolder = Join-Path $project '.local'
$layout = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    Title="LockedIn | Publisher setup" Width="570" SizeToContent="Height" ResizeMode="CanMinimize"
    WindowStartupLocation="CenterScreen" Background="White" FontFamily="Segoe UI" FontSize="14" Foreground="#1B2D42">
    <Window.Resources>
        <Style TargetType="TextBlock">
            <Setter Property="TextWrapping" Value="Wrap"/>
            <Setter Property="Margin" Value="0,4,0,6"/>
        </Style>
        <Style TargetType="Button">
            <Setter Property="Padding" Value="10,6"/>
            <Setter Property="Margin" Value="0,3,8,4"/>
        </Style>
        <Style TargetType="TextBox">
            <Setter Property="Padding" Value="7"/>
            <Setter Property="MaxLength" Value="512"/>
            <Setter Property="Margin" Value="0,3,0,0"/>
        </Style>
    </Window.Resources>
    <ScrollViewer VerticalScrollBarVisibility="Auto">
        <StackPanel Margin="25,18,25,21">
            <TextBlock Text="Enable browser sign-in" FontSize="23" FontWeight="SemiBold"/>
            <TextBlock Text="Enter only public desktop IDs. Keep tokens, passwords, client secrets and JSON files private. For local setup in LockedIn, use Settings → Accounts → Advanced provider settings."/>
            <TextBlock Text="1   Microsoft" FontSize="17" FontWeight="SemiBold" Margin="0,14,0,4"/>
            <TextBlock Text="For a public Microsoft release, choose any organization and personal accounts. Add http://localhost under Mobile and desktop. Use the downloaded Entra app manifest to check your registration and build without Google."/>
            <WrapPanel>
                <Button Name="Entra">App registrations</Button>
                <Button Name="MicrosoftRelease">Build from Microsoft manifest…</Button>
            </WrapPanel>
            <TextBlock Text="For local testing, you can also enter a public ID."/>
            <Label Target="{Binding ElementName=Microsoft}" Padding="0,6,0,0">Application (client) ID</Label>
            <TextBox Name="Microsoft"/>
            <TextBlock Text="2   Google" FontSize="17" FontWeight="SemiBold" Margin="0,14,0,4"/>
            <TextBlock Text="Enable Gmail API, set up the audience and consent screen, then create a Desktop app client. Copy just the public client ID."/>
            <WrapPanel>
                <Button Name="Gmail">Gmail API</Button>
                <Button Name="Audience">Audience</Button>
                <Button Name="Clients">Google clients</Button>
            </WrapPanel>
            <Label Target="{Binding ElementName=Google}" Padding="0,6,0,0">Google Desktop client ID</Label>
            <TextBox Name="Google"/>
            <TextBlock Text="Saving updates the selected IDs, runs release tests and refreshes artifacts\Release. It will not publish or install anything." Foreground="#4E5E72" Margin="0,16,0,4"/>
            <TextBlock Name="Problem" Foreground="#A42531" Visibility="Collapsed"/>
            <WrapPanel HorizontalAlignment="Right" Margin="0,8,0,0">
                <Button Name="Guide">Setup guide</Button>
                <Button IsCancel="True">Cancel</Button>
                <Button Name="Build" FontWeight="SemiBold" IsDefault="True" Background="#1267AE" Foreground="White">Save and build</Button>
            </WrapPanel>
        </StackPanel>
    </ScrollViewer>
</Window>
"@
$window = [Windows.Markup.XamlReader]::Parse($layout)
$window.MaxHeight = [Math]::Max(360, [Windows.SystemParameters]::WorkArea.Height - 42)
$window.Icon = [Windows.Media.Imaging.BitmapImage]::new([uri](Join-Path $project 'src/Assets/LockedIn.ico'))
$ms = $window.FindName('Microsoft')
$google = $window.FindName('Google')
$problem = $window.FindName('Problem')
function Show-LockedInIssue([string]$Description) {
    $problem.Text = $Description
    $problem.Visibility = 'Visible'
}
function Open-LockedInPage([string]$Target) {
    try {
        $start = [Diagnostics.ProcessStartInfo]::new($Target)
        $start.UseShellExecute = $true
        $null = [Diagnostics.Process]::Start($start)
    } catch { Show-LockedInIssue 'Windows could not open this page. See docs/Publisher.md.' }
}
$window.FindName('Entra').Add_Click({ Open-LockedInPage 'https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade' })
$window.FindName('MicrosoftRelease').Add_Click({
    try {
        $picker = [Microsoft.Win32.OpenFileDialog]::new()
        $picker.Title = 'Choose your Microsoft Entra app manifest'
        $picker.Filter = 'Microsoft Graph manifest (*.json)|*.json'
        $picker.CheckFileExists = $true
        if ($picker.ShowDialog($window) -ne $true) { return }
        $null = & (Join-Path $PSScriptRoot 'MicrosoftRegistration.ps1') -ManifestPath $picker.FileName
        $window.Tag = [pscustomobject]@{ ManifestPath=$picker.FileName }
        $window.DialogResult = $true
    } catch { Show-LockedInIssue $_.Exception.Message }
})
$window.FindName('Gmail').Add_Click({ Open-LockedInPage 'https://console.cloud.google.com/apis/library/gmail.googleapis.com' })
$window.FindName('Audience').Add_Click({ Open-LockedInPage 'https://console.cloud.google.com/auth/audience' })
$window.FindName('Clients').Add_Click({ Open-LockedInPage 'https://console.cloud.google.com/auth/clients' })
$window.FindName('Guide').Add_Click({ Open-LockedInPage (Join-Path $project 'docs/Publisher.md') })
function Read-LockedInForm {
    $entry = & $validation -Candidate @{ Microsoft=$ms.Text; Google=$google.Text }
    if (-not $entry.Microsoft -and -not $entry.Google) { throw 'Enter at least one desktop application ID.' }
    return $entry
}
if ($SelfTest) {
    # Do not load existing IDs, save settings, start a build or open a browser.
    $ms.Text = [guid]::NewGuid().ToString()
    $google.Text = '1234567890-test.apps.googleusercontent.com'
    $result = Read-LockedInForm
    if ($result.Microsoft -cne $ms.Text -or $result.Google -cne $google.Text) {throw 'Invalid form bindings'}
    $google.Text = ''
    if ((Read-LockedInForm).Microsoft -cne $ms.Text) { throw 'Microsoft-only setup failed' }
    $google.Text = $result.Google
    $ms.Text = ''
    if ((Read-LockedInForm).Google -cne $google.Text) { throw 'Google-only setup failed' }
    $google.Text = ''
    $empty = $false
    try { $null = Read-LockedInForm } catch { $empty = $true }
    if (-not $empty) { throw 'Expected rejection for an empty form' }
    $ms.Text = $result.Microsoft
    $google.Text = '{"installed":{"client_secret":"dummy"}}'
    $rejected = $false
    try { $null = Read-LockedInForm } catch { $rejected = $true }
    if (-not $rejected) { throw 'Expected rejection for non-public credential input' }
    $window.Content.Measure([Windows.Size]::new(550,900))
    $size = $window.Content.DesiredSize
    if ($size.Height -lt 320 -or $size.Height -gt 840) { throw 'Window did not lay out' }
    $window.Content.Arrange([Windows.Rect]::new(0,0,550,$size.Height))
    $window.Content.UpdateLayout()
    if ($window.FindName('Build').ActualWidth -lt 75 -or $ms.ActualWidth -lt 300) { throw 'Setup form is clipped' }
    if ($window.FindName('MicrosoftRelease').ActualWidth -lt 120) { throw 'Microsoft release action is clipped' }
    & (Join-Path $PSScriptRoot 'MicrosoftRegistration.ps1') -SelfTest
    'PASS publisher form, Microsoft release action, single or both public IDs, rejection of empty input and credential JSON'
    return
}
$old = & $validation
$ms.Text = $old.Microsoft
$google.Text = $old.Google
$window.FindName('Build').Add_Click({
    try {
        $entry = Read-LockedInForm
        foreach ($name in 'Microsoft','Google') {
            if ($old.$name -and -not $entry.$name) { throw "Restore the saved $name ID or replace it with another valid ID." }
        }
        $window.Tag = $entry
        $window.DialogResult = $true
    } catch { Show-LockedInIssue $_.Exception.Message }
})
if ($window.ShowDialog() -ne $true) { return }
$ids = $window.Tag
if ($ids.PSObject.Properties['ManifestPath']) {
    & (Join-Path $project 'Build.ps1') -MicrosoftManifest $ids.ManifestPath -Audit -LoadTest
    [void][Windows.MessageBox]::Show('Microsoft release built in artifacts\Release. Test one personal and one work or school mailbox before sharing.', 'LockedIn')
    return
}
$conf = [IO.Directory]::CreateDirectory($configFolder)
if ($conf.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Use a local configuration directory.' }
foreach ($name in 'Microsoft','Google') {
    $path = Join-Path $configFolder "$name.id"
    if ([IO.File]::Exists($path) -and [IO.File]::GetAttributes($path).HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Refusing to write a redirected settings file.'
    }
    if ($ids.$name -cne $old.$name) {
        $stage = Join-Path $configFolder ([guid]::NewGuid().ToString('N')+'.tmp')
        [IO.File]::WriteAllText($stage, $ids.$name, [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($stage, $path, $true)
    }
}
$both = [bool]($ids.Microsoft -and $ids.Google -and -not (Test-Path -LiteralPath (Join-Path $configFolder 'Google.mailbox')))
& (Join-Path $project 'Build.ps1') -RequireBrowserSignIn:$both -Audit -LoadTest
[void][Windows.MessageBox]::Show('The new copy is in artifacts\Release. Test each configured sign-in with controlled accounts before distribution.', 'LockedIn')
