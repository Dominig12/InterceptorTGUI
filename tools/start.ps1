param([switch]$ShowKeys)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows DPAPI is required.' }
. (Join-Path $PSScriptRoot 'instance.ps1')
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$directory = Get-InstanceData $root
$settingsPath = Join-Path $directory 'settings.json'
$keysPath = Join-Path $directory 'keys.json'
if (!(Test-Path $settingsPath) -or !(Test-Path $keysPath)) { throw 'Run tools/setup.ps1 first.' }
$keys = Get-Content -Raw $keysPath | ConvertFrom-Json
function Unprotect-Key([string]$encrypted) {
    $secure = ConvertTo-SecureString $encrypted
    return ([System.Net.NetworkCredential]::new('', $secure)).Password
}
$names = @('Interceptor__IngestKey','Interceptor__ReadKey','Interceptor__AdminKey','Interceptor__ManagedSettings','Interceptor__ManagedSettingsPath','Interceptor__ActionKey')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
try {
    $env:Interceptor__IngestKey = Unprotect-Key $keys.ingest
    $env:Interceptor__ReadKey = Unprotect-Key $keys.read
    $env:Interceptor__AdminKey = Unprotect-Key $keys.admin
    $env:Interceptor__ManagedSettings = 'true'
    $env:Interceptor__ManagedSettingsPath = $settingsPath
    $config = Get-Content -Raw $settingsPath | ConvertFrom-Json
    $env:Interceptor__ActionKey = $null
    if ($config.actionsEnabled) {
        $encrypted = Get-Content -LiteralPath (Join-Path $directory 'action-key.txt') -Raw
        $env:Interceptor__ActionKey = Unprotect-Key $encrypted.Trim()
    }
    Write-Host "Dashboard: http://127.0.0.1:$($config.port)/"
    if ($ShowKeys) {
        Write-Host "Read key: $env:Interceptor__ReadKey"
        Write-Host "Admin key: $env:Interceptor__AdminKey"
        Write-Host "Ingest key: $env:Interceptor__IngestKey"
        if ($config.actionsEnabled) { Write-Host "Action key: $env:Interceptor__ActionKey" }
        return
    }
    $project = Join-Path $PSScriptRoot '../InterceptorTGUI.csproj'
    $binary = Join-Path $PSScriptRoot '../InterceptorTGUI.exe'
    $installationLock = [Threading.Mutex]::new($false,'Local\InterceptorTGUI.Installation')
    $owned = $false
    try {
        try { $owned = $installationLock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
        if (!$owned) { throw 'An update or another console launcher is running.' }
        Push-Location (Split-Path -Parent $project)
        try {
        if (Test-Path $binary) { & $binary }
        else { & dotnet run --project $project --no-launch-profile }
        if ($LASTEXITCODE -ne 0) { throw "Service exited with code $LASTEXITCODE." }
        } finally { Pop-Location }
    } finally { if ($owned) { $installationLock.ReleaseMutex() }; $installationLock.Dispose() }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
}
