#requires -Version 7.4
[CmdletBinding()]
param(
    [switch]$NoRestore,
    [switch]$LoadTest,
    [switch]$Audit,
    [switch]$SignUpdate,
    [switch]$RequireBrowserSignIn,
    [switch]$GooglePreview,
    [ValidateNotNullOrEmpty()][string]$MicrosoftManifest,
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Build on Windows x64 with PowerShell 7.4+.' }
$microsoftOnly = $PSBoundParameters.ContainsKey('MicrosoftManifest')
if (($microsoftOnly -and ($RequireBrowserSignIn -or $GooglePreview)) -or ($GooglePreview -and $RequireBrowserSignIn)) {
    throw 'Choose one distribution mode. See docs/Publisher.md.'
}
if ($microsoftOnly) {
    $info = Get-Item -LiteralPath $MicrosoftManifest -ErrorAction Stop
    $MicrosoftManifest = $info.FullName
}
Push-Location -LiteralPath $PSScriptRoot
try {
    . .\scripts\Env.ps1
    $googleHost = ''
    if ($microsoftOnly) {
        # Public Microsoft distribution never consumes a local Google registration.
        $issuedId = & .\scripts\MicrosoftRegistration.ps1 -ManifestPath $MicrosoftManifest
        $clients = & .\scripts\ProviderIds.ps1 -Candidate @{Microsoft=$issuedId}
        Write-Host 'Validated Microsoft desktop registration for personal and organizational accounts.'
    } else {
        $clients = & .\scripts\ProviderIds.ps1 -RequireBoth:($RequireBrowserSignIn -or $GooglePreview) -Hosted:$RequireBrowserSignIn
        if ($RequireBrowserSignIn) {
            $hostFile = Get-Item -LiteralPath '.local/Google.host' -ErrorAction Stop
            if ($hostFile.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $hostFile.Length -gt 255) {
                throw 'Expected a public sign-in hostname.'
            }
            $googleHost = [IO.File]::ReadAllText($hostFile.FullName).Trim()
            if ($googleHost.Length -gt 253 -or $googleHost -cnotmatch '\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}\z') {
                throw 'Use a lowercase DNS hostname only, without a scheme, path, port or credentials.'
            }
            if (Test-Path -LiteralPath '.local/Google.mailbox' -PathType Leaf) {
                $old = & .\scripts\ProviderIds.ps1
                if ($clients.Google -ceq $old.Google) { throw 'Use a separate hosted Google client.' }
            }
        }
    }
    # Some Google desktop clients require the owner credential at both token exchanges.
    # This marker is a policy choice. No private client material enters MSBuild.
    $mailboxOnly = $false
    if (!$RequireBrowserSignIn -and $clients.Google -and (Test-Path -LiteralPath '.local/Google.mailbox' -PathType Leaf)) {
        $mode = Get-Item -LiteralPath '.local/Google.mailbox'
        if ($mode.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $mode.Length -gt 32 -or
            [IO.File]::ReadAllText($mode.FullName).Trim() -cne 'required') { throw 'Invalid Google mailbox setting.' }
        $mailboxOnly = $true
        Write-Host 'Google requires a one-time connection on the owner PC.'
    }
    if ($GooglePreview -and -not $mailboxOnly) {
        throw 'The Google preview needs both public IDs and the per-mailbox registration marker.'
    }
    $publicUpdate = $RequireBrowserSignIn -and $SignUpdate
    $providerArgs = @("-p:LockedInGitHubUpdates=$publicUpdate",
        "-p:LockedInMicrosoftDesktopId=$($clients.Microsoft)", "-p:LockedInGoogleDesktopId=$($clients.Google)",
        "-p:LockedInGoogleMailboxOnly=$mailboxOnly", "-p:LockedInMicrosoftDistribution=$microsoftOnly",
        "-p:LockedInGoogleSignInHost=$googleHost")
    & .\scripts\Rust.ps1 -Test:(-not $CompileOnly)
    $tests = '.\tests\LockedIn.Tests.csproj'
    $testHost = '.\tests\bin\Release\net10.0-windows\win-x64\LockedIn.Tests.exe'
    $root = $PSScriptRoot
    if (-not $NoRestore) {
        Invoke-DotNetBuild restore $tests '-p:SelfContained=true' --locked-mode --configfile .\NuGet.config --verbosity minimal
    }
    Invoke-DotNetBuild build $tests @providerArgs --no-restore '-p:SelfContained=true' -c Release --verbosity minimal
    if ($CompileOnly) { return }
    & .\scripts\MicrosoftRegistration.ps1 -SelfTest
    if ($Audit) { & .\scripts\Audit.ps1 }

    & $testHost --managed --core-only
    if ($LASTEXITCODE -ne 0) { throw "Managed fallback checks failed ($LASTEXITCODE)." }
    $testArguments = @('--ui')
    if ($LoadTest) { $testArguments += '--load' }
    & $testHost @testArguments
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)." }
    $work = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/publish')).FullName
    $releaseFolder = 'artifacts/Release'
    if ($GooglePreview -or $RequireBrowserSignIn) {
        # Keep the known-working Microsoft release runnable during local testing.
        $version = ([xml](Get-Content -LiteralPath .\Directory.Build.props -Raw)).Project.PropertyGroup.Version
        if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
        $flavor = if ($GooglePreview) { 'Google' } else { 'Hosted' }
        $releaseFolder = "artifacts/Release-$version-$flavor"
    }
    $release = [IO.Directory]::CreateDirectory((Join-Path $root $releaseFolder)).FullName
    if ((Get-Item -LiteralPath $release).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Choose a local release directory without links.'
    }
    $publish = @('publish','src/LockedIn.csproj','-c','Release','-r','win-x64','--self-contained','true',
        # Keep assemblies file-backed. Compress the installer payload and portable ZIP instead.
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=false',
        '-p:PublishTrimmed=false','-p:EnableSingleFileAnalyzer=false','--no-restore','-o',$work,'--verbosity','minimal')
    Invoke-DotNetBuild @publish @providerArgs
    $app = Join-Path $release 'LockedIn.exe'
    Copy-Item -LiteralPath (Join-Path $work 'LockedIn.exe') -Destination $app -Force
    & .\scripts\MakeInstaller.ps1 -Application $app -Destination $release
    function Test-LockedInExecutable([string]$Path,[string]$Option) {
        $start = [Diagnostics.Stopwatch]::StartNew()
        $child = Start-Process -FilePath $Path -ArgumentList $Option -PassThru -WindowStyle Hidden
        try {
            if (-not $child.WaitForExit(120000)) {throw "Timed out testing $Path."}
            if ($child.ExitCode -ne 0) {throw "$Path $Option failed with code $($child.ExitCode)."}
            Write-Host "PASS $([IO.Path]::GetFileName($Path)) $Option in $($start.ElapsedMilliseconds) ms"
        } finally { $child.Dispose() }
    }
    Test-LockedInExecutable $app '--self-test'
    $expectedProviders = if ($clients.Google -and $clients.Microsoft) { 'both' }
        elseif ($clients.Google) { 'google' }
        elseif ($clients.Microsoft) { 'microsoft' }
        else { 'none' }
    Test-LockedInExecutable $app "--verify-provider-set=$expectedProviders"
    if ($mailboxOnly) { Test-LockedInExecutable $app '--verify-google-mailbox' }
    if ($microsoftOnly) { Test-LockedInExecutable $app '--verify-microsoft-distribution' }
    if ($RequireBrowserSignIn) { Test-LockedInExecutable $app '--verify-provider-ids' }
    Test-LockedInExecutable (Join-Path $release 'LockedInSetup.exe') '--verify'
    & .\scripts\Package.ps1 -Release $release -SignUpdate:$SignUpdate
    & .\scripts\VerifyRelease.ps1 -Release $release -RequireSigned:$SignUpdate
    if ($publicUpdate) {
        Test-LockedInExecutable $app '--verify-signed-build'
        & $testHost --verify-update $release
        if ($LASTEXITCODE -ne 0) { throw "The packaged GitHub update did not pass the desktop check." }
    }
    Write-Host "Release files are in $release"
} finally {
    Pop-Location
}
