# Run on a disposable Windows CI account only. Does not launch DreamSeeker.
param([Parameter(Mandatory=$true)][string]$Package)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path $Package).Path
$directory = Join-Path $root 'data'
if (Test-Path $directory) { throw 'Refusing to overwrite an existing settings directory.' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
try { $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
$child = $null
try {
    & (Join-Path $root 'tools/setup.ps1') -AuthorizedInterfaces Gps -Port $port -DisableCache
    $config = Get-Content -Raw (Join-Path $directory 'settings.json') | ConvertFrom-Json
    if ($config.cacheEnabled -or $config.port -ne $port) { throw 'Unexpected setup configuration.' }
    $settingsFile = Join-Path $directory 'settings.json'
    $keysFile = Join-Path $directory 'keys.json'
    $beforeKeys = (Get-FileHash -Algorithm SHA256 $keysFile).Hash
    # Exercise replacing an existing configuration under the same shell and account.
    & (Join-Path $root 'tools/setup.ps1') -AuthorizedInterfaces Gps,PowerMonitor -Port $port -DisableCache -ReplaceSettings
    $config = Get-Content -Raw $settingsFile | ConvertFrom-Json
    if ($config.cacheEnabled -or $config.port -ne $port -or
        @($config.authorizedInterfaces).Count -ne 2 -or
        @($config.enabledInterfaces).Count -ne 2 -or
        $config.authorizedInterfaces -notcontains 'Gps' -or
        $config.authorizedInterfaces -notcontains 'PowerMonitor' -or
        $config.enabledInterfaces -notcontains 'Gps' -or
        $config.enabledInterfaces -notcontains 'PowerMonitor') { throw 'Replacement did not apply.' }
    if ((Get-FileHash -Algorithm SHA256 $keysFile).Hash -ne $beforeKeys) { throw 'Replacement changed keys.' }
    $beforeSettings = (Get-FileHash -Algorithm SHA256 $settingsFile).Hash
    $rejected = $false
    try {
        & (Join-Path $root 'tools/setup.ps1') -AuthorizedInterfaces NonexistentInterface -Port $port -DisableCache -ReplaceSettings
    } catch { $rejected = $true }
    if (!$rejected -or (Get-FileHash -Algorithm SHA256 $settingsFile).Hash -ne $beforeSettings) {
        throw 'Invalid replacement did not preserve existing settings.'
    }
    if ((Get-FileHash -Algorithm SHA256 $keysFile).Hash -ne $beforeKeys) { throw 'Invalid replacement changed keys.' }
    # Clear the expected native validation failure only after rollback assertions pass.
    $global:LASTEXITCODE = 0
    Write-Host 'PASS existing settings replacement and invalid replacement rollback'
    $keys = Get-Content -Raw (Join-Path $directory 'keys.json') | ConvertFrom-Json
    function Unprotect([string]$value) {
        return ([Net.NetworkCredential]::new('',(ConvertTo-SecureString $value))).Password
    }
    $read = Unprotect $keys.read
    $write = Unprotect $keys.ingest
    $admin = Unprotect $keys.admin
    if ($read.Length -lt 32 -or $read -eq $write -or $read -eq $admin -or $write -eq $admin) { throw 'Invalid keys.' }
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $root 'InterceptorTGUI.exe'))
    $info.WorkingDirectory = $root; $info.UseShellExecute = $false
    $info.CreateNoWindow = $true; $info.RedirectStandardInput = $true
    $info.EnvironmentVariables['Interceptor__ReadKey'] = $read
    $info.EnvironmentVariables['Interceptor__IngestKey'] = $write
    $info.EnvironmentVariables['Interceptor__AdminKey'] = $admin
    $info.EnvironmentVariables['Interceptor__ManagedSettings'] = 'true'
    $info.EnvironmentVariables['Interceptor__ManagedSettingsPath'] = $settingsFile
    $info.EnvironmentVariables['Interceptor__LauncherStdin'] = 'true'
    $child = [Diagnostics.Process]::Start($info)
    $base = "http://127.0.0.1:$port"
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $health = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($child.HasExited) { throw 'Managed host exited during startup.' }
        try {
            $health = Invoke-RestMethod "$base/api/v1/health" -Headers @{Authorization="Bearer $read"} -TimeoutSec 2
            break
        } catch { Start-Sleep -Milliseconds 250 }
    }
    if ($null -eq $health -or $health.mode -ne 'live') { throw 'Managed host did not become ready.' }
    $settings = Invoke-RestMethod "$base/api/v1/admin/settings" -Headers @{Authorization="Bearer $admin"} -TimeoutSec 5
    if ($settings.active.cacheEnabled -or $settings.restartRequired) { throw 'Unexpected active configuration.' }
    if (!$settings.profileAvailable -or $settings.active.actionsEnabled) { throw 'Unexpected profile capabilities.' }
    $metadata = $settings | ConvertTo-Json -Depth 20
    foreach ($secret in @($read,$admin,$write)) {
        if ($metadata.Contains($secret)) { throw 'Profile metadata exposed a credential.' }
    }
    # No test may replace an existing client profile or publish test credentials.
    foreach ($scenario in @(@{key=$read;status=401},@{key=$write;status=401},@{key=$admin;status=400})) {
        $status = 0
        try {
            Invoke-RestMethod "$base/api/v1/admin/profile?actions=true&replace=false" -Method Post -Headers @{Authorization="Bearer $($scenario.key)"} -TimeoutSec 5 | Out-Null
        } catch { $status = [int]$_.Exception.Response.StatusCode }
        if ($status -ne $scenario.status) { throw 'Unexpected profile export authorization result.' }
    }
    Write-Host 'PASS profile metadata, key separation and unavailable action key rejection'
    $child.StandardInput.WriteLine('stop')
    $child.StandardInput.Flush()
    $child.StandardInput.Close()
    if (!$child.WaitForExit(15000)) { throw 'Graceful shutdown timed out.' }
    if ($child.ExitCode -ne 0) { throw "Host exit code $($child.ExitCode)." }
    Write-Host 'PASS packaged setup, DPAPI, managed host and graceful stdin shutdown'
} finally {
    if ($child) {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
    if (Test-Path $directory) { Remove-Item -Recurse -Force $directory }
}

# Reached only if all assertions and cleanup succeeded.
exit 0
