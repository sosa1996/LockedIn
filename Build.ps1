#requires -Version 7.4
[CmdletBinding()]
param(
    [switch]$NoRestore,
    [switch]$LoadTest,
    [switch]$Audit,
    [switch]$SignUpdate,
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Build on Windows x64 with PowerShell 7.4+.' }
Push-Location -LiteralPath $PSScriptRoot
try {
    . .\scripts\Env.ps1
    & .\scripts\Rust.ps1 -Test:(-not $CompileOnly)
    $tests = '.\tests\LockedIn.Tests.csproj'
    $testHost = '.\tests\bin\Release\net10.0-windows\win-x64\LockedIn.Tests.exe'
    $root = $PSScriptRoot
    if (-not $NoRestore) {
        Invoke-DotNetBuild restore $tests '-p:SelfContained=true' --locked-mode --configfile .\NuGet.config --verbosity minimal
    }
    Invoke-DotNetBuild build $tests --no-restore '-p:SelfContained=true' -c Release --verbosity minimal
    if ($CompileOnly) { return }
    if ($Audit) { & .\scripts\Audit.ps1 }

    & $testHost --managed --core-only
    if ($LASTEXITCODE -ne 0) { throw "Managed fallback checks failed ($LASTEXITCODE)." }
    $testArguments = @('--ui')
    if ($LoadTest) { $testArguments += '--load' }
    & $testHost @testArguments
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)." }
    $work = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/publish')).FullName
    $release = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/Release')).FullName
    $publish = @('publish','src/LockedIn.csproj','-c','Release','-r','win-x64','--self-contained','true',
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true',
        '-p:PublishTrimmed=false','-p:EnableSingleFileAnalyzer=false','--no-restore','-o',$work,'--verbosity','minimal')
    Invoke-DotNetBuild @publish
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
    Test-LockedInExecutable (Join-Path $release 'LockedInSetup.exe') '--verify'
    & .\scripts\Package.ps1 -Release $release -SignUpdate:$SignUpdate
    Write-Host "Release files are in $release"
} finally {
    Pop-Location
}
