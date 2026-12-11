param([string]$Version = '0.1.0-preview.1', [string]$SdkPackages)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-preview\.(0|[1-9][0-9]*) { throw 'Invalid version.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$name = "InterceptorTGUI-$Version-win-x64"
$out = Join-Path $root "artifacts/$name"
$zip = "$out.zip"
if ((Test-Path $out) -or (Test-Path $zip)) { throw 'Output exists; remove it explicitly or choose another version.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
& dotnet publish (Join-Path $root 'InterceptorTGUI.csproj') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false "-p:Version=$Version" -o $out
if ($LASTEXITCODE -ne 0) { throw 'Host publish failed.' }
& dotnet publish (Join-Path $root 'tools/Interceptor.Recorder/Interceptor.Recorder.csproj') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false "-p:Version=$Version" -o (Join-Path $out 'recorder')
if ($LASTEXITCODE -ne 0) { throw 'Recorder publish failed.' }
$tools = Join-Path $out 'tools'
New-Item -ItemType Directory -Path $tools -Force | Out-Null
foreach ($file in @('setup.ps1','start.ps1','tray.ps1')) { Copy-Item (Join-Path $PSScriptRoot $file) $tools }
Copy-Item (Join-Path $PSScriptRoot 'update.ps1') (Join-Path $out 'update.ps1')
Copy-Item (Join-Path $root 'docs/SDK.md') $out
Copy-Item (Join-Path $root 'docs/UPDATES.md') $out
if ($SdkPackages) {
    $sdk = Join-Path $out 'sdk'
    New-Item -ItemType Directory -Path $sdk | Out-Null
    foreach ($id in @('InterceptorTGUI.Core','InterceptorTGUI.Sdk','InterceptorTGUI.Sdk.DependencyInjection')) {
        $package = Join-Path $SdkPackages "$id.$Version.nupkg"
        if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "Missing SDK package $id.$Version" }
        Copy-Item -LiteralPath $package -Destination $sdk
    }
}
Copy-Item (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'fixtures/replay-gps.json') $out
Copy-Item (Join-Path $root 'fixtures/replay-research.json') $out
# Manifest tracks only distribution-owned files; settings and keys live in LocalApplicationData.
$entries = @(Get-ChildItem -LiteralPath $out -Recurse -File | Sort-Object FullName | ForEach-Object {
    @{
        path = $_.FullName.Substring($out.Length + 1).Replace('\','/')
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$manifest = @{ format = 1; version = $Version; runtime = 'win-x64'; files = $entries }
[IO.File]::WriteAllText((Join-Path $out 'release-manifest.json'), ($manifest | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip" + [Environment]::NewLine)
Write-Host "Created $zip"
) { throw 'Invalid version.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$name = "InterceptorTGUI-$Version-win-x64"
$out = Join-Path $root "artifacts/$name"
$zip = "$out.zip"
if ((Test-Path $out) -or (Test-Path $zip)) { throw 'Output exists; remove it explicitly or choose another version.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
& dotnet publish (Join-Path $root 'InterceptorTGUI.csproj') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false "-p:Version=$Version" -o $out
if ($LASTEXITCODE -ne 0) { throw 'Host publish failed.' }
& dotnet publish (Join-Path $root 'tools/Interceptor.Recorder/Interceptor.Recorder.csproj') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false "-p:Version=$Version" -o (Join-Path $out 'recorder')
if ($LASTEXITCODE -ne 0) { throw 'Recorder publish failed.' }
$tools = Join-Path $out 'tools'
New-Item -ItemType Directory -Path $tools -Force | Out-Null
foreach ($file in @('setup.ps1','start.ps1','tray.ps1')) { Copy-Item (Join-Path $PSScriptRoot $file) $tools }
Copy-Item (Join-Path $PSScriptRoot 'update.ps1') (Join-Path $out 'update.ps1')
Copy-Item (Join-Path $root 'docs/SDK.md') $out
Copy-Item (Join-Path $root 'docs/UPDATES.md') $out
if ($SdkPackages) {
    $sdk = Join-Path $out 'sdk'
    New-Item -ItemType Directory -Path $sdk | Out-Null
    foreach ($id in @('InterceptorTGUI.Core','InterceptorTGUI.Sdk','InterceptorTGUI.Sdk.DependencyInjection')) {
        $package = Join-Path $SdkPackages "$id.$Version.nupkg"
        if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "Missing SDK package $id.$Version" }
        Copy-Item -LiteralPath $package -Destination $sdk
    }
}
Copy-Item (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'fixtures/replay-gps.json') $out
Copy-Item (Join-Path $root 'fixtures/replay-research.json') $out
# Manifest tracks only distribution-owned files; settings and keys live in LocalApplicationData.
$entries = @(Get-ChildItem -LiteralPath $out -Recurse -File | Sort-Object FullName | ForEach-Object {
    @{
        path = $_.FullName.Substring($out.Length + 1).Replace('\','/')
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$manifest = @{ format = 1; version = $Version; runtime = 'win-x64'; files = $entries }
[IO.File]::WriteAllText((Join-Path $out 'release-manifest.json'), ($manifest | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip" + [Environment]::NewLine)
Write-Host "Created $zip"
