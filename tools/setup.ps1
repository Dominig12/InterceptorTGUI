# Windows only; execute while the service is stopped.
param(
    [string[]]$AuthorizedInterfaces,
    [ValidateRange(1024,65535)][int]$Port = 5000,
    [switch]$DisableCache,
    [switch]$EnableActions,
    [switch]$ReplaceSettings
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows DPAPI is required.' }
. (Join-Path $PSScriptRoot 'instance.ps1')
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$directory = Get-InstanceData $root
$settingsPath = Join-Path $directory 'settings.json'
$keysPath = Join-Path $directory 'keys.json'
$actionKeyPath = Join-Path $directory 'action-key.txt'
if ((Test-Path $settingsPath) -and -not $ReplaceSettings) { throw 'Settings already exist. Use -ReplaceSettings while stopped to explicitly reprovision authorization.' }
if ($null -eq $AuthorizedInterfaces) {
    $AuthorizedInterfaces = @((Read-Host 'Enter explicitly authorized interface names separated by commas (blank for none)') -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}
# The service validates these against its built-in registry at startup.
$AuthorizedInterfaces = @($AuthorizedInterfaces | Where-Object { $_ } | Select-Object -Unique)
if ($directory -eq (Join-Path $root 'data')) { Protect-InstanceDirectory $directory }
else { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
if (-not (Test-Path $keysPath)) {
    $keys = @{}
    foreach ($role in @('ingest','read','admin')) {
        $value = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
        $keys[$role] = ConvertFrom-SecureString (ConvertTo-SecureString $value -AsPlainText -Force)
    }
    $temporary = $keysPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $keys | ConvertTo-Json | Set-Content -Encoding UTF8 $temporary
        Move-Item -Path $temporary -Destination $keysPath
    } finally { if (Test-Path $temporary) { Remove-Item $temporary } }
}
# Existing read/admin/ingest keys are unchanged. Action access is separately provisioned.
if ($EnableActions -and $DisableCache) { throw 'Actions require cache capture.' }
if ($EnableActions -and !(Test-Path -LiteralPath $actionKeyPath)) {
    $value = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    $encrypted = ConvertFrom-SecureString (ConvertTo-SecureString $value -AsPlainText -Force)
    $tmpKey = $actionKeyPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($tmpKey,$encrypted)
        [IO.File]::Move($tmpKey,$actionKeyPath)
    } finally { if (Test-Path -LiteralPath $tmpKey) { Remove-Item -LiteralPath $tmpKey } }
}
$config = @{
    port = $Port
    cacheEnabled = -not $DisableCache.IsPresent
    actionsEnabled = $EnableActions.IsPresent
    authorizedInterfaces = @($AuthorizedInterfaces)
    enabledInterfaces = @($AuthorizedInterfaces)
}
$temporary = $settingsPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    [IO.File]::WriteAllText($temporary, ($config | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))
    $project = Join-Path $PSScriptRoot '../InterceptorTGUI.csproj'
    $binary = Join-Path $PSScriptRoot '../InterceptorTGUI.exe'
    Push-Location (Split-Path -Parent $project)
    try {
        if (Test-Path $binary) { & $binary --validate-settings $temporary }
        else { & dotnet run --project $project --no-launch-profile -- --validate-settings $temporary }
        if ($LASTEXITCODE -ne 0) { throw 'Settings validation or project build failed; existing settings were not changed.' }
    } finally { Pop-Location }
    if (Test-Path $settingsPath) {
        # Windows PowerShell can coerce a null string argument to an empty path.
        # Use an explicit same-directory backup path; retain it if replacement fails.
        $backup = $temporary + '.bak'
        [IO.File]::Replace($temporary,$settingsPath,$backup)
        Remove-Item -LiteralPath $backup -ErrorAction SilentlyContinue
    }
    else { [IO.File]::Move($temporary,$settingsPath) }
} finally { if (Test-Path $temporary) { Remove-Item $temporary } }
Write-Host "Settings prepared in $directory."
Write-Host 'Start using tools/start.ps1. Use tools/start.ps1 -ShowKeys to display local keys.'
