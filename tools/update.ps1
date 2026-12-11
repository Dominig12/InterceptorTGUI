# Run from the installed distribution, with host, recorder and tray closed.
# Windows PowerShell 5.1 / PowerShell 7. No elevation or .NET SDK needed.
param(
    [switch]$CheckOnly,
    [switch]$MigrateLegacy,
    [string]$ArchivePath,
    [string]$ChecksumPath,
    [string]$RollbackFrom
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows is required.' }
$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path.TrimEnd('\')
if (!(Test-Path -LiteralPath (Join-Path $root 'InterceptorTGUI.exe') -PathType Leaf)) {
    throw 'Place update.ps1 in the extracted installation root, next to InterceptorTGUI.exe.'
}
$parent = Split-Path -Parent $root
if (!$parent -or $root -eq [IO.Path]::GetPathRoot($root).TrimEnd('\')) { throw 'Use a dedicated installation directory.' }
$manifestName = 'release-manifest.json'
$manifestPath = Join-Path $root $manifestName
$stage = $null
$backup = $null
$held = @()
$locks = @()

function Assert-RegularPath([string]$path) {
    $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    while ($null -ne $item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point is not supported: $($item.FullName)" }
        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }
}
function Safe-Path([string]$base, [string]$relative) {
    if ([string]::IsNullOrWhiteSpace($relative) -or $relative -notmatch '^[A-Za-z0-9._ /-]+$' -or
        $relative.StartsWith('/') -or $relative.EndsWith('/')) { throw "Invalid package path: $relative" }
    Assert-RegularPath $base
    $full = $base
    foreach ($segment in $relative.Split('/')) {
        if (!$segment -or $segment -eq '.' -or $segment -eq '..' -or $segment.EndsWith('.') -or
            $segment.EndsWith(' ') -or $segment -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') {
            throw "Unsafe package path: $relative"
        }
        $full = Join-Path $full $segment
        $item = Get-Item -LiteralPath $full -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Reparse point is not supported: $full"
        }
    }
    $full = [IO.Path]::GetFullPath($full)
    if (!$full.StartsWith($base.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Path escapes installation.' }
    return $full
}
function Parse-Version([string]$value) {
    if ($value -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-preview\.(0|[1-9][0-9]*))?$') {
        throw "Unsupported release version: $value"
    }
    # Stable releases sort after previews of the same major.minor.patch.
    $revision = [int]::MaxValue
    if ($Matches.ContainsKey(4)) { $revision = [int]$Matches[4] }
    return [version]::new([int]$Matches[1],[int]$Matches[2],[int]$Matches[3],$revision)
}
function Get-Hash([string]$path) { return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Read-Manifest([string]$base, [switch]$Verify) {
    $path = Safe-Path $base $manifestName
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $manifestName" }
    $m = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($m.format -ne 1 -or $m.runtime -ne 'win-x64' -or !$m.files -or @($m.files).Count -gt 10000) { throw 'Invalid release manifest.' }
    [void](Parse-Version $m.version)
    $map = @{}
    foreach ($f in $m.files) {
        $rel = [string]$f.path
        $target = Safe-Path $base $rel
        if ($rel -eq 'data' -or $rel.StartsWith('data/',[StringComparison]::OrdinalIgnoreCase) -or $rel -eq $manifestName -or $map.ContainsKey($rel) -or [string]$f.sha256 -notmatch '^[a-fA-F0-9]{64}$') {
            throw "Invalid or duplicate manifest entry: $rel"
        }
        $map[$rel] = ([string]$f.sha256).ToLowerInvariant()
        if ($Verify -and (!(Test-Path -LiteralPath $target -PathType Leaf) -or (Get-Hash $target) -ne $map[$rel])) {
            throw "Package file failed verification: $rel"
        }
    }
    foreach ($required in @('InterceptorTGUI.exe','update.ps1','tools/start.ps1')) {
        if (!$map.ContainsKey($required)) { throw "Missing required file: $required" }
    }
    if ($Verify) {
        foreach ($f in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
            $rel = $f.FullName.Substring($base.Length + 1).Replace('\','/')
            if ($rel -ne $manifestName -and !$map.ContainsKey($rel)) { throw "Unlisted package file: $rel" }
        }
    }
    return @{ version = [string]$m.version; files = $map }
}
function Assert-Stopped {
    if (Get-Process -Name 'InterceptorTGUI','Interceptor.Recorder' -ErrorAction SilentlyContinue) {
        throw 'Stop InterceptorTGUI and the recorder before updating.'
    }
}
function Restore-Journal([string]$from, $journal) {
    # Validate all backup paths and bytes before changing the installation.
    if ($journal.format -ne 1 -or $journal.root -ne $root -or !$journal.entries -or @($journal.entries).Count -gt 20001) {
        throw 'Backup does not match this installation.'
    }
    $seen = @{}
    foreach ($entry in $journal.entries) {
        $rel = [string]$entry.path
        $target = Safe-Path $root $rel
        if ($seen.ContainsKey($rel) -or (Test-Path -LiteralPath $target -PathType Container)) { throw "Invalid rollback path: $rel" }
        $seen[$rel] = $true
        if ($entry.existed -isnot [bool]) { throw 'Invalid backup entry.' }
        if ($entry.existed) {
            $source = Safe-Path $from "files/$rel"
            if (!(Test-Path -LiteralPath $source -PathType Leaf) -or (Get-Hash $source) -ne $entry.sha256) { throw "Backup verification failed: $rel" }
        }
    }
    foreach ($entry in $journal.entries) {
        $rel = [string]$entry.path
        $target = Safe-Path $root $rel
        if ($entry.existed) {
            $source = Safe-Path $from "files/$rel"
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            Copy-Item -LiteralPath $source -Destination $target -Force
        } elseif (Test-Path -LiteralPath $target -PathType Leaf) {
            Remove-Item -LiteralPath $target -Force
        }
    }
}
function New-Backup([string[]]$paths) {
    $dir = Join-Path $parent ((Split-Path -Leaf $root) + '.backup-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $entries = @()
    foreach ($rel in $paths) {
        $target = Safe-Path $root $rel
        if (Test-Path -LiteralPath $target -PathType Container) { throw "File collides with existing directory: $rel" }
        $exists = Test-Path -LiteralPath $target -PathType Leaf
        $hash = $null
        if ($exists) {
            $saved = Safe-Path $dir "files/$rel"
            New-Item -ItemType Directory -Path (Split-Path -Parent $saved) -Force | Out-Null
            Copy-Item -LiteralPath $target -Destination $saved
            $hash = Get-Hash $saved
        }
        $entries += @{path=$rel; existed=[bool]$exists; sha256=$hash}
    }
    $j = @{format=1;root=$root;entries=$entries}
    [IO.File]::WriteAllText((Join-Path $dir 'journal.json'),($j | ConvertTo-Json -Depth 5),(New-Object Text.UTF8Encoding($false)))
    return $dir
}

try {
    Assert-RegularPath $root
    if (($ArchivePath -and !$ChecksumPath) -or ($ChecksumPath -and !$ArchivePath)) { throw 'Supply ArchivePath and ChecksumPath together.' }
    if ($RollbackFrom -and ($CheckOnly -or $ArchivePath -or $MigrateLegacy)) { throw 'RollbackFrom cannot be combined with update options.' }
    foreach ($name in @('Local\InterceptorTGUI.Installation','Local\InterceptorTGUI.Tray')) {
        $mutex = [Threading.Mutex]::new($false,$name)
        $locks += $mutex
        $owned = $false
        try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
        if (!$owned) { throw 'Close the tray and any console launcher before updating.' }
        $held += $mutex
    }
    Assert-Stopped

    if ($RollbackFrom) {
        $from = (Resolve-Path -LiteralPath $RollbackFrom).Path
        Assert-RegularPath $from
        $journal = Get-Content -LiteralPath (Safe-Path $from 'journal.json') -Raw | ConvertFrom-Json
        if ($journal.root -ne $root) { throw 'Backup belongs to a different installation.' }
        $paths = @($journal.entries | ForEach-Object { [string]$_.path })
        if (!$paths.Count) { throw 'Empty backup journal.' }
        $backup = New-Backup $paths
        try { Restore-Journal $from $journal }
        catch {
            $original = $_
            try { Restore-Journal $backup (Get-Content -LiteralPath (Join-Path $backup 'journal.json') -Raw | ConvertFrom-Json) }
            catch { throw "Rollback and recovery failed. Recover from $backup. Error: $_" }
            throw $original
        }
        Write-Host "Restored previous files. Reverse backup: $backup"
        return
    }

    $old = $null
    if (Test-Path -LiteralPath $manifestPath) { $old = Read-Manifest $root }
    elseif (!$MigrateLegacy) { throw 'Legacy install has no manifest. Use -MigrateLegacy once or extract a new release into a clean folder.' }
    $stage = Join-Path $parent ((Split-Path -Leaf $root) + '.update-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $version = $null
    if ($ArchivePath) {
        $zip = (Resolve-Path -LiteralPath $ArchivePath).Path
        $checksum = (Resolve-Path -LiteralPath $ChecksumPath).Path
        if ((Split-Path -Leaf $zip) -notmatch '^InterceptorTGUI-(.+)-win-x64\.zip$') { throw 'Unexpected archive name.' }
        $version = $Matches[1]
        [void](Parse-Version $version)
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $headers = @{'User-Agent'='InterceptorTGUI-Updater';'Accept'='application/vnd.github+json'}
        $releases = Invoke-RestMethod -Uri 'https://api.github.com/repos/Dominig12/InterceptorTGUI/releases?per_page=100' -Headers $headers -TimeoutSec 30
        $best = $null
        foreach ($release in $releases) {
            if ($release.draft -or [string]$release.tag_name -notmatch '^v(.+)$') { continue }
            $candidate = $Matches[1]
            try { $parsed = Parse-Version $candidate } catch { continue }
            $asset = "InterceptorTGUI-$candidate-win-x64.zip"
            $names = @($release.assets | ForEach-Object { $_.name })
            if ($names -notcontains $asset -or $names -notcontains "$asset.sha256") { continue }
            if ($null -eq $best -or $parsed -gt $best) { $best = $parsed; $version = $candidate }
        }
        if (!$version) { throw 'No compatible published Windows release found.' }
        if ($old -and (Parse-Version $version) -le (Parse-Version $old.version)) {
            Write-Host "Already current: $($old.version)"; return
        }
        Write-Host "Available release: $version"
        if ($CheckOnly) { return }
        $name = "InterceptorTGUI-$version-win-x64.zip"
        $zip = Join-Path $stage $name
        $checksum = "$zip.sha256"
        $url = "https://github.com/Dominig12/InterceptorTGUI/releases/download/v$version/$name"
        Invoke-WebRequest -UseBasicParsing -Uri "$url.sha256" -OutFile $checksum -TimeoutSec 30
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $zip -TimeoutSec 300
    }
    if ($old -and (Parse-Version $version) -le (Parse-Version $old.version)) {
        Write-Host "Already current: $($old.version)"; return
    }
    $line = (Get-Content -LiteralPath $checksum -Raw).Trim()
    if ($line -notmatch '^([a-fA-F0-9]{64})\s+(\S+)$' -or $Matches[2] -ne (Split-Path -Leaf $zip)) { throw 'Invalid checksum file.' }
    $expectedHash = $Matches[1].ToLowerInvariant()
    if ((Get-Hash $zip) -ne $expectedHash) { throw 'Archive SHA-256 mismatch; installation unchanged.' }
    if ($CheckOnly) { Write-Host "Verified archive: $version"; return }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $extract = Join-Path $stage 'payload'
    New-Item -ItemType Directory -Path $extract | Out-Null
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $seen = @{}
        [long]$total = 0
        if ($archive.Entries.Count -gt 10000) { throw 'Too many ZIP entries.' }
        foreach ($entry in $archive.Entries) {
            $rel = $entry.FullName.Replace('\','/').TrimEnd('/')
            [void](Safe-Path $extract $rel)
            if ($seen.ContainsKey($rel)) { throw "Duplicate ZIP path: $rel" }
            $seen[$rel] = $true
            $total += $entry.Length
            if ($total -gt 1073741824) { throw 'Expanded archive exceeds 1 GiB.' }
        }
    } finally { $archive.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$extract)
    $new = Read-Manifest $extract -Verify
    if ($new.version -ne $version) { throw 'Archive manifest version mismatch.' }
    $changes = @{}
    foreach ($rel in $new.files.Keys) {
        $target = Safe-Path $root $rel
        # Preserve local configuration overrides. In managed mode settings are outside this folder.
        if ($rel -eq 'appsettings.json' -and (Test-Path -LiteralPath $target -PathType Leaf)) {
            if (!$old -or !$old.files.ContainsKey($rel) -or (Get-Hash $target) -ne $old.files[$rel]) {
                Write-Host 'Preserving customized appsettings.json'; continue
            }
        }
        if ((Test-Path -LiteralPath $target) -and $old -and !$old.files.ContainsKey($rel)) {
            throw "New package file collides with an unmanaged local file: $rel"
        }
        if (!(Test-Path -LiteralPath $target -PathType Leaf) -or (Get-Hash $target) -ne $new.files[$rel]) { $changes[$rel] = 'copy' }
    }
    if ($old) {
        foreach ($rel in $old.files.Keys) {
            if ($new.files.ContainsKey($rel)) { continue }
            $target = Safe-Path $root $rel
            if (Test-Path -LiteralPath $target -PathType Leaf) {
                if ((Get-Hash $target) -ne $old.files[$rel]) { Write-Host "Preserving modified obsolete file: $rel"; continue }
                $changes[$rel] = 'remove'
            }
        }
    }
    $changes[$manifestName] = 'copy'
    $paths = @($changes.Keys | Where-Object { $_ -ne $manifestName } | Sort-Object) + @($manifestName)
    Assert-Stopped
    $backup = New-Backup $paths
    Write-Host "Recovery backup created: $backup"
    try {
        foreach ($rel in $paths) {
            $target = Safe-Path $root $rel
            if ($changes[$rel] -eq 'remove') { Remove-Item -LiteralPath $target -Force }
            else {
                $source = Safe-Path $extract $rel
                New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
                Copy-Item -LiteralPath $source -Destination $target -Force
            }
        }
    } catch {
        $original = $_
        try { Restore-Journal $backup (Get-Content -LiteralPath (Join-Path $backup 'journal.json') -Raw | ConvertFrom-Json) }
        catch { throw "Update and automatic rollback failed. Recover from $backup. Error: $_" }
        throw $original
    }
    Write-Host "Updated to $version. Settings and DPAPI keys were not changed."
    Write-Host "Backup: $backup"
    Write-Host "Rollback: .\update.ps1 -RollbackFrom '$backup'"
    Write-Host 'Start the service using tools/start.ps1 or tools/tray.ps1.'
} finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
    foreach ($mutex in $held) { $mutex.ReleaseMutex() }
    foreach ($mutex in $locks) { $mutex.Dispose() }
}
