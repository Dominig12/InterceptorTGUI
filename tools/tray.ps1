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
    $script:restartRequested = $false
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
    $restart = $menu.Items.Add('Restart service')
    $modulesMenu = $menu.Items.Add('Modules...')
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
        if (!$running -and $script:restartRequested -and !$script:exitRequested) {
            $script:restartRequested = $false
            Start-Host
            return
        }
        $restart.Enabled = $running -and !$script:stopping -and !$script:exitRequested
        $modulesMenu.Enabled = !$running -and !$script:exitRequested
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
    function Edit-Modules {
        if ($script:child -or $script:exitRequested) { return }
        $form = $null
        $temp = $null
        try {
            $initial = [IO.File]::ReadAllText($settingsPath)
            $config = $initial | ConvertFrom-Json
            $info = [Diagnostics.ProcessStartInfo]::new($binary,'--list-modules-json')
            $info.WorkingDirectory = $root; $info.UseShellExecute = $false
            $info.CreateNoWindow = $true; $info.RedirectStandardOutput = $true
            $catalogProcess = [Diagnostics.Process]::Start($info)
            try {
                $json = $catalogProcess.StandardOutput.ReadToEnd()
                $catalogProcess.WaitForExit()
                if ($catalogProcess.ExitCode -ne 0) { throw 'Unable to load module catalog.' }
            } finally { $catalogProcess.Dispose() }
            $catalog = @($json | ConvertFrom-Json)
            if ($catalog.Count -eq 0) { throw 'No registered modules.' }
            $form = [Windows.Forms.Form]::new()
            $form.Text = 'InterceptorTGUI - Modules'
            $form.StartPosition = 'CenterScreen'; $form.Size = [Drawing.Size]::new(600,680)
            $form.MinimumSize = [Drawing.Size]::new(480,460)
            $layout = [Windows.Forms.TableLayoutPanel]::new()
            $layout.Dock = 'Fill'; $layout.ColumnCount = 1; $layout.RowCount = 3
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Absolute,65))
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Percent,100))
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Absolute,55))
            $intro = [Windows.Forms.Label]::new()
            $intro.Dock = 'Fill'; $intro.Padding = [Windows.Forms.Padding]::new(10)
            $intro.Text = 'Select active modules and interfaces. New authorization is local only; enable capture only where permitted. Existing keys and other settings are unchanged.'
            $layout.Controls.Add($intro,0,0)
            $scroll = [Windows.Forms.FlowLayoutPanel]::new()
            $scroll.Dock = 'Fill'; $scroll.AutoScroll = $true
            $scroll.FlowDirection = 'TopDown'; $scroll.WrapContents = $false
            $layout.Controls.Add($scroll,0,1)
            $rows = [Collections.Generic.List[object]]::new()
            foreach ($m in $catalog) {
                $names = @($m.datasets | ForEach-Object { $_.interfaces } | Sort-Object -Unique)
                $group = [Windows.Forms.FlowLayoutPanel]::new()
                $group.FlowDirection = 'TopDown'; $group.WrapContents = $false
                $group.AutoSize = $true; $group.MinimumSize = [Drawing.Size]::new(420,0)
                $group.Padding = [Windows.Forms.Padding]::new(8)
                $master = [Windows.Forms.CheckBox]::new()
                $master.Text = [string]$m.id; $master.AutoSize = $true; $master.ThreeState = $true
                $master.AutoCheck = $false
                $master.Font = [Drawing.Font]::new($master.Font,[Drawing.FontStyle]::Bold)
                $group.Controls.Add($master)
                $members = [Collections.Generic.List[object]]::new()
                foreach ($name in $names) {
                    $check = [Windows.Forms.CheckBox]::new()
                    $check.Text = [string]$name; $check.AutoSize = $true
                    $check.Margin = [Windows.Forms.Padding]::new(24,2,2,2)
                    $check.Checked = $config.enabledInterfaces -ccontains $name
                    $check.Tag = [string]$name
                    $group.Controls.Add($check); $members.Add($check); $rows.Add($check)
                }
                $master.Tag = $members
                foreach ($member in $members) {
                    # The sender belongs to the actual clicked group, not a loop-captured variable.
                    $member.Tag = @{ Name = [string]$member.Text; Master = $master }
                    $member.Add_CheckedChanged({
                        param($sender,$eventArgs)
                        $parent = $sender.Tag.Master
                        $count = @($parent.Tag | Where-Object { $_.Checked }).Count
                        $parent.CheckState = if ($count -eq 0) {'Unchecked'} elseif ($count -eq $parent.Tag.Count) {'Checked'} else {'Indeterminate'}
                    })
                }
                $master.Add_Click({
                    param($sender,$eventArgs)
                    $enable = $sender.CheckState -ne [Windows.Forms.CheckState]::Checked
                    foreach ($child in $sender.Tag) { $child.Checked = $enable }
                    $sender.CheckState = if ($enable) {'Checked'} else {'Unchecked'}
                })
                $count = @($members | Where-Object { $_.Checked }).Count
                $master.CheckState = if ($count -eq 0) {'Unchecked'} elseif ($count -eq $members.Count) {'Checked'} else {'Indeterminate'}
                $scroll.Controls.Add($group)
            }
            $buttons = [Windows.Forms.FlowLayoutPanel]::new()
            $buttons.Dock = 'Fill'; $buttons.FlowDirection = 'RightToLeft'
            $save = [Windows.Forms.Button]::new(); $save.Text = 'Save and start'; $save.AutoSize = $true
            $save.DialogResult = 'Yes'; $buttons.Controls.Add($save)
            $saveOnly = [Windows.Forms.Button]::new(); $saveOnly.Text = 'Save'; $saveOnly.AutoSize = $true
            $saveOnly.DialogResult = 'OK'; $buttons.Controls.Add($saveOnly)
            $cancel = [Windows.Forms.Button]::new(); $cancel.Text = 'Cancel'; $cancel.AutoSize = $true
            $cancel.DialogResult = 'Cancel'; $buttons.Controls.Add($cancel)
            $layout.Controls.Add($buttons,0,2); $form.Controls.Add($layout); $form.CancelButton = $cancel
            $result = $form.ShowDialog()
            if ($result -notin @([Windows.Forms.DialogResult]::OK,[Windows.Forms.DialogResult]::Yes)) { return }
            $selected = @($rows | Where-Object { $_.Checked } | ForEach-Object { [string]$_.Tag.Name })
            $newlyAuthorized = @($selected | Where-Object { $config.authorizedInterfaces -cnotcontains $_ })
            if ($newlyAuthorized.Count -gt 0) {
                $answer = [Windows.Forms.MessageBox]::Show("Authorize these new interfaces locally? Only enable if permitted by the server/operator.`n`n$($newlyAuthorized -join ', ')",'InterceptorTGUI',[Windows.Forms.MessageBoxButtons]::YesNo,[Windows.Forms.MessageBoxIcon]::Warning)
                if ($answer -ne [Windows.Forms.DialogResult]::Yes) { return }
            }
            # Disabling capture does not implicitly revoke an existing authorization.
            $config.authorizedInterfaces = @(@($config.authorizedInterfaces) + $newlyAuthorized | Sort-Object -Unique)
            $config.enabledInterfaces = @($selected)
            $temp = $settingsPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            [IO.File]::WriteAllText($temp,($config | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
            & $binary --validate-settings $temp | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Invalid module configuration.' }
            if ([IO.File]::ReadAllText($settingsPath) -cne $initial) { throw 'Settings changed elsewhere. Open Modules again.' }
            $backup = $temp + '.bak'
            [IO.File]::Replace($temp,$settingsPath,$backup)
            Remove-Item -LiteralPath $backup -ErrorAction SilentlyContinue
            if ($result -eq [Windows.Forms.DialogResult]::Yes) { Start-Host }
        } catch { Notify ("Unable to save modules: " + $_.Exception.Message) }
        finally {
            if ($temp -and (Test-Path -LiteralPath $temp)) { Remove-Item -LiteralPath $temp -ErrorAction SilentlyContinue }
            if ($form) { $form.Dispose() }
        }
    }
    $start.Add_Click({ Start-Host })
    $stop.Add_Click({ Stop-Host })
    $restart.Add_Click({ $script:restartRequested = $true; Stop-Host })
    $modulesMenu.Add_Click({ Edit-Modules })
    $dashboard.Add_Click({ if ($script:child -and !$script:child.HasExited) { Start-Process "http://127.0.0.1:$script:port/" } })
    $exit.Add_Click({ $script:restartRequested = $false; $script:exitRequested = $true; Stop-Host })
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
