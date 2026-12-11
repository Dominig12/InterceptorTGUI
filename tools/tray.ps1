# Run from the published Windows folder after tools/setup.ps1.
# No elevated privileges, scheduled task, auto-start, or remote shutdown API.
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows is required.' }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$binary = Join-Path $root 'InterceptorTGUI.exe'
. (Join-Path $PSScriptRoot 'instance.ps1')
$directory = Get-InstanceData $root
$settingsPath = Join-Path $directory 'settings.json'
$keysPath = Join-Path $directory 'keys.json'
if (!(Test-Path $binary)) { throw 'Run this from the published distribution.' }
if (!(Test-Path $settingsPath) -or !(Test-Path $keysPath)) { throw 'Run tools/setup.ps1 first.' }
$mutex = [Threading.Mutex]::new($false,'Local\InterceptorTGUI.Installation')
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (!$owned) { throw 'A tray launcher is already running.' }
    $script:child = $null
    $script:stopping = $false
    $script:exitRequested = $false
    $script:port = 0
    function Notify([string]$message) {
        [void][Windows.Forms.MessageBox]::Show($message,'InterceptorTGUI')
    }
    function Unprotect([string]$value) {
        return ([Net.NetworkCredential]::new('',(ConvertTo-SecureString $value))).Password
    }
    $menu = [Windows.Forms.ContextMenuStrip]::new()
    $state = $menu.Items.Add('Stopped'); $state.Enabled = $false
    $start = $menu.Items.Add('Start service')
    $stop = $menu.Items.Add('Stop service')
    $dashboard = $menu.Items.Add('Open dashboard')
    $exit = $menu.Items.Add('Exit')
    $icon = [Windows.Forms.NotifyIcon]::new()
    $icon.Icon = [Drawing.SystemIcons]::Application
    $icon.Text = 'InterceptorTGUI'
    $icon.ContextMenuStrip = $menu
    $icon.Visible = $true
    $timer = [Windows.Forms.Timer]::new(); $timer.Interval = 500
    function Refresh-State {
        if ($script:child -and $script:child.HasExited) {
            $code = $script:child.ExitCode
            $script:child.Dispose(); $script:child = $null; $script:stopping = $false
            if ($code -ne 0 -and !$script:exitRequested) { Notify "Service exited with code $code. Run tools/start.ps1 for console diagnostics." }
        }
        $running = $null -ne $script:child
        $start.Enabled = !$running -and !$script:exitRequested
        $stop.Enabled = $running -and !$script:stopping
        $dashboard.Enabled = $running -and !$script:stopping
        $state.Text = if ($script:stopping) {'Stopping…'} elseif ($running) {'Process running'} else {'Stopped'}
        if ($script:exitRequested -and !$running) { [Windows.Forms.Application]::ExitThread() }
    }
    function Start-Host {
        if ($script:child -or $script:exitRequested) { return }
        try {
            $config = Get-Content -Raw $settingsPath | ConvertFrom-Json
            $script:port = [int]$config.port
            if ($script:port -lt 1024 -or $script:port -gt 65535) { throw 'Invalid port.' }
            $keys = Get-Content -Raw $keysPath | ConvertFrom-Json
            $info = [Diagnostics.ProcessStartInfo]::new($binary)
            $info.WorkingDirectory = $root; $info.UseShellExecute = $false
            $info.CreateNoWindow = $true; $info.RedirectStandardInput = $true
            $info.EnvironmentVariables['Interceptor__IngestKey'] = Unprotect $keys.ingest
            $info.EnvironmentVariables['Interceptor__ReadKey'] = Unprotect $keys.read
            $info.EnvironmentVariables['Interceptor__AdminKey'] = Unprotect $keys.admin
            $info.EnvironmentVariables['Interceptor__ManagedSettings'] = 'true'
            $info.EnvironmentVariables['Interceptor__ManagedSettingsPath'] = $settingsPath
            [void]$info.EnvironmentVariables.Remove('Interceptor__ActionKey')
            if ($config.actionsEnabled) {
                $encrypted = Get-Content -LiteralPath (Join-Path $directory 'action-key.txt') -Raw
                $info.EnvironmentVariables['Interceptor__ActionKey'] = Unprotect $encrypted.Trim()
            }
            $info.EnvironmentVariables['Interceptor__LauncherStdin'] = 'true'
            $script:child = [Diagnostics.Process]::Start($info)
        } catch { Notify "Unable to start service. Run tools/start.ps1 for console diagnostics." }
        Refresh-State
    }
    function Stop-Host {
        if ($script:child -and !$script:child.HasExited -and !$script:stopping) {
            $script:stopping = $true
            try { $script:child.StandardInput.WriteLine('stop'); $script:child.StandardInput.Flush() }
            catch { Notify 'Could not request graceful shutdown. Inspect the console/process.' }
            finally { try { $script:child.StandardInput.Close() } catch {} }
        }
        Refresh-State
    }
    $start.Add_Click({ Start-Host })
    $stop.Add_Click({ Stop-Host })
    $dashboard.Add_Click({ if ($script:child -and !$script:child.HasExited) { Start-Process "http://127.0.0.1:$script:port/" } })
    $exit.Add_Click({ $script:exitRequested = $true; Stop-Host })
    $timer.Add_Tick({ Refresh-State })
    try { Refresh-State; $timer.Start(); [Windows.Forms.Application]::Run() }
    finally {
        $timer.Stop(); $timer.Dispose(); $icon.Visible = $false; $icon.Dispose(); $menu.Dispose()
        if ($script:child) {
            try { $script:child.StandardInput.Close() } catch {}
            $script:child.Dispose()
        }
    }
} finally { if ($owned) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
