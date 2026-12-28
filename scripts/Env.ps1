$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_CLI_HOME = Join-Path $root '.tools/cli'
$env:NUGET_PACKAGES = Join-Path $root '.tools/packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $root '.tools/http'
$localSdk = Join-Path $root '.tools/dotnet/dotnet.exe'
if (Test-Path -LiteralPath $localSdk) {
    $env:DOTNET_ROOT = Split-Path -Parent $localSdk
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
if ((dotnet --version) -notlike '10.*') { throw 'Use a .NET 10 SDK on Windows x64.' }
function Invoke-DotNetBuild {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE)" }
}
