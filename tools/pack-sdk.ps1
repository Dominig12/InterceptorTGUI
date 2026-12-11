param([string]$Version = '0.1.0-preview.1')
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid package version.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = Join-Path $root "artifacts/nuget/$Version"
if (Test-Path $out) { throw 'Package output exists. Choose a new version or remove the output explicitly.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
foreach ($project in @('Interceptor.Core','Interceptor.Sdk','Interceptor.Sdk.DependencyInjection')) {
    $path = Join-Path $root "src/$project/$project.csproj"
    & dotnet pack $path -c Release -o $out "-p:Version=$Version" "-p:PackageVersion=$Version"
    if ($LASTEXITCODE -ne 0) { throw "Pack failed: $project" }
}
Get-ChildItem $out -Filter *.nupkg | Select-Object Name,Length
Write-Host "Local NuGet feed: $out"
