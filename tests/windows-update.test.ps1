# Synthetic update/rollback, no network, no running service, no DPAPI changes.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('interceptor-update-test-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools/update.ps1'
New-Item -ItemType Directory -Path $root | Out-Null
function Create-Package([string]$version,[string]$content,[bool]$old) {
    $dir = Join-Path $root $version
    New-Item -ItemType Directory -Path (Join-Path $dir 'tools') -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination (Join-Path $dir 'update.ps1')
    Set-Content -LiteralPath (Join-Path $dir 'InterceptorTGUI.exe') -Value $content
    Set-Content -LiteralPath (Join-Path $dir 'tools/start.ps1') -Value '# synthetic'
    Set-Content -LiteralPath (Join-Path $dir 'appsettings.json') -Value '{"default":true}'
    if ($old) { Set-Content -LiteralPath (Join-Path $dir 'obsolete.dll') -Value 'old' }
    else { Set-Content -LiteralPath (Join-Path $dir 'new.dll') -Value 'new' }
    $entries = @(Get-ChildItem -LiteralPath $dir -File -Recurse | ForEach-Object {
        @{path=$_.FullName.Substring($dir.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()}
    })
    @{format=1;version=$version;runtime='win-x64';files=$entries} | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $dir 'release-manifest.json') -Encoding UTF8
    return $dir
}
try {
    $old = Create-Package '0.1.10-preview.1' 'old host' $true
    $new = Create-Package '1.0.0' 'new host' $false
    $install = Join-Path $root 'installed'
    Move-Item -LiteralPath $old -Destination $install
    Set-Content -LiteralPath (Join-Path $install 'appsettings.json') -Value '{"custom":true}'
    Set-Content -LiteralPath (Join-Path $install 'user-data.txt') -Value 'keep me'
    New-Item -ItemType Directory -Path (Join-Path $install 'data') | Out-Null
    Set-Content -LiteralPath (Join-Path $install 'data/keys.json') -Value 'private local state'
    $zip = Join-Path $root 'InterceptorTGUI-1.0.0-win-x64.zip'
    Compress-Archive -Path (Join-Path $new '*') -DestinationPath $zip
    $checksum = "$zip.sha256"
    $update = Join-Path $install 'update.ps1'
    Set-Content -LiteralPath $checksum -Value (('0'*64) + '  ' + (Split-Path -Leaf $zip))
    $rejected = $false
    try { & $update -ArchivePath $zip -ChecksumPath $checksum } catch { $rejected = $_.Exception.Message -like '*SHA-256 mismatch*' }
    if (!$rejected -or (Get-Content -LiteralPath (Join-Path $install 'InterceptorTGUI.exe') -Raw).Trim() -ne 'old host') {
        throw 'Bad checksum did not preserve installation.'
    }
    Set-Content -LiteralPath $checksum -Value ((Get-FileHash -LiteralPath $zip).Hash + '  ' + (Split-Path -Leaf $zip))
    & $update -ArchivePath $zip -ChecksumPath $checksum -CheckOnly
    & $update -ArchivePath $zip -ChecksumPath $checksum
    $m = Get-Content -LiteralPath (Join-Path $install 'release-manifest.json') -Raw | ConvertFrom-Json
    if ($m.version -ne '1.0.0' -or (Test-Path (Join-Path $install 'obsolete.dll')) -or
        !(Test-Path (Join-Path $install 'new.dll')) -or
        (Get-Content -LiteralPath (Join-Path $install 'InterceptorTGUI.exe') -Raw).Trim() -ne 'new host' -or
        (Get-Content -LiteralPath (Join-Path $install 'appsettings.json') -Raw).Trim() -ne '{"custom":true}' -or
        (Get-Content -LiteralPath (Join-Path $install 'user-data.txt') -Raw).Trim() -ne 'keep me') { throw 'Update state mismatch.' }
    if ((Get-Content -LiteralPath (Join-Path $install 'data/keys.json') -Raw).Trim() -ne 'private local state') { throw 'Update changed instance data.' }
    $backup = @(Get-ChildItem -LiteralPath $root -Directory -Filter 'installed.backup-*')
    if ($backup.Count -ne 1) { throw 'Expected one backup.' }
    & $update -RollbackFrom $backup[0].FullName
    $m = Get-Content -LiteralPath (Join-Path $install 'release-manifest.json') -Raw | ConvertFrom-Json
    if ($m.version -ne '0.1.10-preview.1' -or !(Test-Path (Join-Path $install 'obsolete.dll')) -or
        (Test-Path (Join-Path $install 'new.dll')) -or
        (Get-Content -LiteralPath (Join-Path $install 'InterceptorTGUI.exe') -Raw).Trim() -ne 'old host' -or
        (Get-Content -LiteralPath (Join-Path $install 'user-data.txt') -Raw).Trim() -ne 'keep me') { throw 'Rollback state mismatch.' }
    Write-Host 'PASS updater: checksum rejection, package verification, managed files, config preservation and rollback'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
