param([string]$Version = '0.1.0-preview')
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid version.' }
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
Copy-Item (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'fixtures/replay-gps.json') $out
Copy-Item (Join-Path $root 'fixtures/replay-research.json') $out
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip" + [Environment]::NewLine)
Write-Host "Created $zip"
