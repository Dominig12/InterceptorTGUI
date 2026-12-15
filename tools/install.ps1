# Windows PowerShell 5.1 / PowerShell 7. Run from an empty installation directory.
[CmdletBinding()]
param(
    [string]$Interfaces = 'Gps,Telesci',
    [ValidateRange(1024,65535)][int]$Port = 5000,
    [switch]$EnableActions,
    [switch]$ReplaceSettings,
    [switch]$ImportLegacyKeys,
    [switch]$Start,
    [string]$ArchivePath,
    [string]$ChecksumPath
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitOperatingSystem) { throw 'Windows x64 is required.' }
$location = Get-Location
if ($location.Provider.Name -ne 'FileSystem') { throw 'Use a filesystem directory.' }
$root = [IO.Path]::GetFullPath($location.ProviderPath).TrimEnd('\')
if ($root -eq [IO.Path]::GetPathRoot($root + '\').TrimEnd('\')) { throw 'Use a dedicated installation directory, not a drive root.' }
function Assert-RegularPath([string]$path) {
    $item = Get-Item -LiteralPath $path -Force
    while ($null -ne $item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse points are not supported: $($item.FullName)" }
        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }
}
Assert-RegularPath $root
if (@(Get-ChildItem -LiteralPath $root -Force).Count) { throw 'Current directory must be empty. For existing installations use Update.cmd or update.ps1.' }
if ([bool]$ArchivePath -ne [bool]$ChecksumPath) { throw 'Specify ArchivePath and ChecksumPath together.' }
$allowed = @($Interfaces -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
if (!$allowed.Count) { throw 'Specify explicitly authorized interface names.' }
if ($EnableActions -and !(@($allowed | Where-Object { $_ -cin @('Gps','Telesci','ArcadeTetris','NtosTetris','ProblemComputer') }).Count)) {
    throw 'Actions require at least one authorized action-capable interface: Gps, Telesci, ArcadeTetris, NtosTetris or ProblemComputer.'
}
$app = Join-Path $root 'app'
$state = Join-Path $app 'data'
$stage = Join-Path ([IO.Path]::GetTempPath()) ('InterceptorTGUI-install-' + [Guid]::NewGuid().ToString('N'))
$locks = @()
$held = @()
function Safe-Relative([string]$relative) {
    if (!$relative -or $relative -notmatch '^[A-Za-z0-9._ /-]+$' -or $relative.StartsWith('/') -or $relative.EndsWith('/')) {
        throw "Unsafe archive path: $relative"
    }
    foreach ($segment in $relative.Split('/')) {
        if (!$segment -or $segment -in @('.','..') -or $segment.EndsWith('.') -or $segment.EndsWith(' ') -or
            $segment -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') { throw "Unsafe archive path: $relative" }
    }
}
function Hash([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
try {
    foreach ($name in @('Local\InterceptorTGUI.Installation','Local\InterceptorTGUI.Tray')) {
        $mutex = [Threading.Mutex]::new($false,$name)
        $locks += $mutex
        $owned = $false
        try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
        if (!$owned) { throw 'Close existing InterceptorTGUI launchers and tray first.' }
        $held += $mutex
    }
    if (Get-Process -Name 'InterceptorTGUI','Interceptor.Recorder' -ErrorAction SilentlyContinue) { throw 'Stop the existing host and recorder first.' }
    New-Item -ItemType Directory -Path $stage | Out-Null
    if (!$ArchivePath) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $repo = 'Dominig12/InterceptorTGUI'
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers @{'User-Agent'='InterceptorTGUI-Installer'} -TimeoutSec 60
        if ($release.draft -or $release.prerelease -or [string]$release.tag_name -notmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
            throw 'No supported stable release is available.'
        }
        $version = ([string]$release.tag_name).Substring(1)
        $name = "InterceptorTGUI-$version-win-x64.zip"
        $assets = @($release.assets | ForEach-Object { $_.name })
        if ($assets -notcontains $name -or $assets -notcontains "$name.sha256") { throw 'Release archive or checksum is missing.' }
        $zip = Join-Path $stage $name
        $checksum = "$zip.sha256"
        $url = "https://github.com/$repo/releases/download/v$version/$name"
        Invoke-WebRequest -UseBasicParsing -Uri "$url.sha256" -OutFile $checksum -TimeoutSec 120
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $zip -TimeoutSec 600
    } else {
        $zip = (Resolve-Path -LiteralPath $ArchivePath).ProviderPath
        $checksum = (Resolve-Path -LiteralPath $ChecksumPath).ProviderPath
        $name = [IO.Path]::GetFileName($zip)
        if ($name -notmatch '^InterceptorTGUI-((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-preview\.(?:0|[1-9][0-9]*))?)-win-x64\.zip$') { throw 'Unexpected archive name.' }
        $version = $Matches[1]
    }
    $parts = @((Get-Content -LiteralPath $checksum -Raw).Trim() -split '\s+')
    if ($parts.Count -ne 2 -or $parts[0] -notmatch '^[a-fA-F0-9]{64}$' -or $parts[1] -cne $name -or
        (Hash $zip) -ne $parts[0].ToLowerInvariant()) { throw 'Release SHA-256 checksum mismatch.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $extract = Join-Path $stage 'extract'
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $seen = @{}
        [long]$total = 0
        if ($archive.Entries.Count -gt 10000) { throw 'Too many ZIP entries.' }
        foreach ($entry in $archive.Entries) {
            $rel = $entry.FullName.Replace('\','/').TrimEnd('/')
            Safe-Relative $rel
            if ($seen.ContainsKey($rel)) { throw "Duplicate ZIP path: $rel" }
            $seen[$rel] = $true
            $total += $entry.Length
            if ($total -gt 1073741824) { throw 'Expanded archive exceeds 1 GiB.' }
        }
    } finally { $archive.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$extract)
    $manifestPath = Join-Path $extract 'release-manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.format -ne 1 -or $manifest.runtime -ne 'win-x64' -or $manifest.version -cne $version -or
        !$manifest.files -or @($manifest.files).Count -gt 10000) { throw 'Invalid release manifest.' }
    $files = @{}
    foreach ($entry in $manifest.files) {
        $rel = [string]$entry.path
        Safe-Relative $rel
        if ($rel -eq 'release-manifest.json' -or $files.ContainsKey($rel) -or [string]$entry.sha256 -notmatch '^[a-fA-F0-9]{64}$') { throw "Invalid manifest entry: $rel" }
        $file = Join-Path $extract $rel
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Hash $file) -ne ([string]$entry.sha256).ToLowerInvariant()) {
            throw "Package file failed verification: $rel"
        }
        $files[$rel] = $true
    }
    foreach ($file in Get-ChildItem -LiteralPath $extract -File -Recurse -Force) {
        $rel = $file.FullName.Substring($extract.Length + 1).Replace('\','/')
        if ($rel -ne 'release-manifest.json' -and !$files.ContainsKey($rel)) { throw "Unlisted file: $rel" }
    }
    foreach ($required in @('InterceptorTGUI.exe','tools/setup.ps1','tools/start.ps1','tools/tray.ps1','tools/instance.ps1','update.ps1')) {
        if (!$files.ContainsKey($required)) { throw "Release $version does not support isolated installation (missing $required). Install a release with local instance storage (1.0.2 or newer)." }
    }
    foreach ($reserved in @('keys.txt','Start.cmd','Tray.cmd','Update.cmd','Export-Keys.cmd','Export-Keys.ps1','data','app')) {
        if (Test-Path -LiteralPath (Join-Path $extract $reserved)) { throw "Archive contains a reserved local file: $reserved" }
    }
    if (@(Get-ChildItem -LiteralPath $root -Force).Count) { throw 'Installation directory changed during download.' }
    New-Item -ItemType Directory -Path $app | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $extract -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $app -Recurse
    }
    . (Join-Path $app 'tools/instance.ps1')
    Protect-InstanceDirectory $state
    if ($ImportLegacyKeys) {
        $legacy = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'InterceptorTGUI'
        if (!(Test-Path -LiteralPath (Join-Path $legacy 'keys.json') -PathType Leaf)) { throw 'Legacy encrypted keys were not found.' }
        Copy-Item -LiteralPath (Join-Path $legacy 'keys.json') -Destination $state
        $oldAction = Join-Path $legacy 'action-key.txt'
        if (Test-Path -LiteralPath $oldAction -PathType Leaf) { Copy-Item -LiteralPath $oldAction -Destination $state }
    }
    # Local files are deliberately not distribution-owned. Updates preserve them.
    $export = @'
$ErrorActionPreference = 'Stop'
$state = Join-Path $PSScriptRoot 'data'
$config = Get-Content -LiteralPath (Join-Path $state 'settings.json') -Raw | ConvertFrom-Json
$keys = Get-Content -LiteralPath (Join-Path $state 'keys.json') -Raw | ConvertFrom-Json
function Unprotect([string]$value) {
    ([Net.NetworkCredential]::new('',(ConvertTo-SecureString $value))).Password
}
$read = Unprotect $keys.read
$ingest = Unprotect $keys.ingest
$admin = Unprotect $keys.admin
$action = ''
if ($config.actionsEnabled) {
    $action = Unprotect ((Get-Content -LiteralPath (Join-Path $state 'action-key.txt') -Raw).Trim())
}
$values = @($read,$ingest,$admin)
if ($config.actionsEnabled) { $values += $action }
if (@($values | Where-Object { $_.Length -lt 32 }).Count -or @($values | Select-Object -Unique).Count -ne $values.Count) { throw 'Invalid local keys.' }
$path = Join-Path (Split-Path -Parent $PSScriptRoot) 'keys.txt'
if (Test-Path -LiteralPath $path) {
    $item = Get-Item -LiteralPath $path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe keys.txt path.' }
} else {
    $file = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    $file.Dispose()
}
# Set a private ACL before writing any plaintext. Fail if ACLs are unsupported.
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$acl = [Security.AccessControl.FileSecurity]::new()
$acl.SetOwner($sid)
$acl.SetAccessRuleProtection($true,$false)
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))
if ($PSVersionTable.PSEdition -eq 'Core') {
    [IO.FileSystemAclExtensions]::SetAccessControl([IO.FileInfo]::new($path),$acl)
} else {
    [IO.File]::SetAccessControl($path,$acl)
}
$lines = [string[]]@(
    '# PRIVATE: do not share, commit, or include in logs. Give applications only the keys they need.',
    "BaseAddress=http://127.0.0.1:$($config.port)",
    "ReadKey=$read",
    "ActionKey=$action",
    "IngestKey=$ingest",
    "AdminKey=$admin",
    "ActionsEnabled=$($config.actionsEnabled)"
)
[IO.File]::WriteAllLines($path,$lines,[Text.UTF8Encoding]::new($false))
Write-Host "Private keys exported to $path"
'@
    [IO.File]::WriteAllText((Join-Path $app 'Export-Keys.ps1'),$export,[Text.UTF8Encoding]::new($false))
    $launchers = @{
        'Start.cmd' = 'app\tools\start.ps1'
        'Tray.cmd' = 'app\tools\tray.ps1'
        'Update.cmd' = 'app\update.ps1'
        'Export-Keys.cmd' = 'app\Export-Keys.ps1'
    }
    foreach ($launcher in $launchers.Keys) {
        $lines = [string[]]@('@echo off','setlocal',('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0' + $launchers[$launcher] + '" %*'),'set "result=%errorlevel%"','if not "%result%"=="0" pause','exit /b %result%')
        [IO.File]::WriteAllLines((Join-Path $root $launcher),$lines,[Text.Encoding]::ASCII)
    }
    & (Join-Path $app 'tools/setup.ps1') -AuthorizedInterfaces $allowed -Port $Port -EnableActions:$EnableActions -ReplaceSettings:$ReplaceSettings
    & (Join-Path $app 'Export-Keys.ps1')
    Write-Host "InterceptorTGUI $version installed in $root"
    Write-Host "Run Start.cmd (console), Tray.cmd (tray), Update.cmd (upgrade), Export-Keys.cmd (refresh keys)."
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    foreach ($mutex in $held) { $mutex.ReleaseMutex() }
    foreach ($mutex in $locks) { $mutex.Dispose() }
}
if ($Start) { Start-Process -FilePath (Join-Path $root 'Start.cmd') -WorkingDirectory $root }
