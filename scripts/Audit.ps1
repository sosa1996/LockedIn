#requires -Version 7.4
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Env.ps1"
Push-Location -LiteralPath $root
try {
    $check = dotnet package list --project .\src\LockedIn.csproj --no-restore --include-transitive --vulnerable --format json --config .\NuGet.config
    if ($LASTEXITCODE -ne 0) {throw 'NuGet advisory query failed.'}
    $report = $check | ConvertFrom-Json -AsHashtable
    if ($report.problems -or $report.projects.Count -ne 1) {throw 'NuGet could not complete the advisory query.'}
    foreach ($project in $report.projects) {
        foreach ($target in $project.frameworks) {
            if ($target.topLevelPackages -or $target.transitivePackages) {
                Write-Output $check
                throw 'Review the known vulnerabilities before publishing.'
            }
        }
    }
    Write-Host 'NuGet reported no known vulnerabilities in the application package graph.'
    $packages=(Get-Content -LiteralPath .\src\packages.lock.json -Raw | ConvertFrom-Json -AsHashtable).dependencies['net10.0-windows7.0']
    $assets = Get-Content -LiteralPath .\src\obj\project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $runtimes = $assets.project.frameworks['net10.0-windows7.0'].downloadDependencies
    if (-not $runtimes) { $runtimes = $assets.project.frameworks.Values[0].downloadDependencies }
    foreach ($runtime in $runtimes) {
        if ($runtime.name -in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64') {
            $version = [regex]::Match($runtime.version,'\d+\.\d+\.\d+').Value
            $packages[$runtime.name] = @{ resolved=$version }
        }
    }
    if (-not $packages.Contains('Microsoft.NETCore.App.Runtime.win-x64') -or -not $packages.Contains('Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
        throw 'Restore the win-x64 self-contained runtime packages first.'
    }
    $archives = foreach ($entry in $packages.GetEnumerator()) {
        $dir=Join-Path $env:NUGET_PACKAGES ($entry.Key.ToLowerInvariant()+'/'+$entry.Value.resolved)
        $pkg=Get-ChildItem -LiteralPath $dir -Filter '*.nupkg' -File
        if ($pkg.Count -ne 1) {throw "Missing package archive for $($entry.Key)."}
        Write-Host ("{0} {1}  SHA256 {2}" -f $entry.Key,$entry.Value.resolved,(Get-FileHash -LiteralPath $pkg.FullName -Algorithm SHA256).Hash)
        $pkg.FullName
    }
    Invoke-DotNetBuild nuget verify --all @archives --verbosity normal
} finally {Pop-Location}
