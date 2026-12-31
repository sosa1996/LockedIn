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
        if ($runtime.name -in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64',
            'Microsoft.NETCore.App.Crossgen2.win-x64','Microsoft.AspNetCore.App.Runtime.win-x64') {
            $version = [regex]::Match($runtime.version,'\d+\.\d+\.\d+').Value
            $packages[$runtime.name] = @{ resolved=$version }
        }
    }
    if (-not $packages.Contains('Microsoft.NETCore.App.Runtime.win-x64') -or -not $packages.Contains('Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
        throw 'Restore the win-x64 self-contained runtime packages first.'
    }
    if (-not $packages.Contains('Microsoft.NETCore.App.Crossgen2.win-x64')) {
        throw 'Restore the win-x64 ReadyToRun compiler before auditing.'
    }
    $archives = foreach ($entry in $packages.GetEnumerator()) {
        $dir=Join-Path $env:NUGET_PACKAGES ($entry.Key.ToLowerInvariant()+'/'+$entry.Value.resolved)
        $pkg=Get-ChildItem -LiteralPath $dir -Filter '*.nupkg' -File
        if ($pkg.Count -ne 1) {throw "Missing package archive for $($entry.Key)."}
        Write-Host ("{0} {1}  SHA256 {2}" -f $entry.Key,$entry.Value.resolved,(Get-FileHash -LiteralPath $pkg.FullName -Algorithm SHA256).Hash)
        $pkg.FullName
    }
    Invoke-DotNetBuild nuget verify --all @archives --verbosity normal
    # Query only the names and versions of the three public Rust packages.
    $dependencies = Get-Content -LiteralPath '.\native\dependencies.json' -Raw | ConvertFrom-Json
    $queries = @($dependencies | ForEach-Object { @{package=@{name=$_.name;ecosystem='crates.io'};version=$_.version} })
    $payload = @{queries=$queries} | ConvertTo-Json -Depth 6 -Compress
    $report = Invoke-RestMethod -Uri 'https://api.osv.dev/v1/querybatch' -Method Post -ContentType 'application/json' -Body $payload -TimeoutSec 30 -MaximumRedirection 0
    if (@($report.results).Count -ne $queries.Count) {throw 'Unexpected OSV advisory result count.'}
    for($i = 0; $i -lt $queries.Count; ++$i) {
       $package = $queries[$i].package.name
       if ($report.results[$i].vulns -or $report.results[$i].next_page_token) {
           $ids = $report.results[$i].vulns.id -join ', '
           throw "Review current OSV advisories for $package ($ids)."
       }
       Write-Host "OSV returned no advisories for $package $($queries[$i].version)"
    }
} finally {Pop-Location}
