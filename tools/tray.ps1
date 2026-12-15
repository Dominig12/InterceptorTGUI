# Run from the published Windows folder after tools/setup.ps1.
# No elevated privileges, scheduled task, auto-start, or remote shutdown API.
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Для запуска требуется Windows.' }
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$binary = Join-Path $root 'InterceptorTGUI.exe'
. (Join-Path $PSScriptRoot 'instance.ps1')
$directory = Get-InstanceData $root
$settingsPath = Join-Path $directory 'settings.json'
$keysPath = Join-Path $directory 'keys.json'
if (!(Test-Path $binary)) { throw 'Запускайте эту программу из установленного пакета.' }
if (!(Test-Path $settingsPath) -or !(Test-Path $keysPath)) { throw 'Сначала выполните tools/setup.ps1.' }
$mutex = [Threading.Mutex]::new($false,'Local\InterceptorTGUI.Installation')
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (!$owned) { throw 'Программа уже запущена в трее.' }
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
    $state = $menu.Items.Add('Остановлено'); $state.Enabled = $false
    $start = $menu.Items.Add('Запустить службу')
    $stop = $menu.Items.Add('Остановить службу')
    $restart = $menu.Items.Add('Перезапустить службу')
    $modulesMenu = $menu.Items.Add('Модули…')
    $dashboard = $menu.Items.Add('Открыть панель')
    $profilePage = $menu.Items.Add('Настроить профиль BM Tools…')
    $exit = $menu.Items.Add('Выход')
    $icon = [Windows.Forms.NotifyIcon]::new()
    $icon.Icon = [Drawing.SystemIcons]::Application
    $icon.Text = 'BM Tools · Интерцептор'
    $icon.ContextMenuStrip = $menu
    $icon.Visible = $true
    $timer = [Windows.Forms.Timer]::new(); $timer.Interval = 500
    function Refresh-State {
        if ($script:child -and $script:child.HasExited) {
            $code = $script:child.ExitCode
            $script:child.Dispose(); $script:child = $null; $script:stopping = $false
            if ($code -ne 0 -and !$script:exitRequested) { Notify "Служба завершилась с кодом $code. Подробности доступны в консоли tools/start.ps1." }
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
        $profilePage.Enabled = $dashboard.Enabled
        $state.Text = if ($script:stopping) {'Остановка…'} elseif ($running) {"Запущено · порт $script:port"} else {'Остановлено'}
        if ($script:exitRequested -and !$running) { [Windows.Forms.Application]::ExitThread() }
    }
    function Start-Host {
        if ($script:child -or $script:exitRequested) { return }
        try {
            $config = Get-Content -Raw $settingsPath | ConvertFrom-Json
            $script:port = [int]$config.port
            if ($script:port -lt 1024 -or $script:port -gt 65535) { throw 'Некорректный номер порта.' }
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
        } catch { Notify "Не удалось запустить службу. Подробности доступны в консоли tools/start.ps1." }
        Refresh-State
    }
    function Stop-Host {
        if ($script:child -and !$script:child.HasExited -and !$script:stopping) {
            $script:stopping = $true
            try { $script:child.StandardInput.WriteLine('stop'); $script:child.StandardInput.Flush() }
            catch { Notify 'Не удалось остановить службу. Проверьте состояние процесса.' }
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
                if ($catalogProcess.ExitCode -ne 0) { throw 'Не удалось получить список модулей.' }
            } finally { $catalogProcess.Dispose() }
            $catalog = @($json | ConvertFrom-Json)
            if ($catalog.Count -eq 0) { throw 'Нет зарегистрированных модулей.' }
            $form = [Windows.Forms.Form]::new()
            $form.Text = 'BM Tools · Интерцептор · Модули'
            $form.Font = [Drawing.Font]::new('Segoe UI',10)
            $form.BackColor = [Drawing.ColorTranslator]::FromHtml('#0B111B')
            $form.ForeColor = [Drawing.ColorTranslator]::FromHtml('#ECF3FA')
            $form.StartPosition = 'CenterScreen'; $form.Size = [Drawing.Size]::new(600,680)
            $form.MinimumSize = [Drawing.Size]::new(510,500)
            $layout = [Windows.Forms.TableLayoutPanel]::new()
            $layout.Dock = 'Fill'; $layout.ColumnCount = 1; $layout.RowCount = 3
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Absolute,78))
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Percent,100))
            [void]$layout.RowStyles.Add([Windows.Forms.RowStyle]::new([Windows.Forms.SizeType]::Absolute,55))
            $intro = [Windows.Forms.Label]::new()
            $intro.Dock = 'Fill'; $intro.Padding = [Windows.Forms.Padding]::new(10)
            $intro.Text = 'Выберите разрешённые на сервере интерфейсы. Новые разрешения действуют только на этом компьютере. Сохранённые ключи останутся прежними.'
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
                $group.BackColor = [Drawing.ColorTranslator]::FromHtml('#121D2C')
                $master = [Windows.Forms.CheckBox]::new()
                $master.ForeColor = [Drawing.ColorTranslator]::FromHtml('#52E2C2')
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
            $save = [Windows.Forms.Button]::new(); $save.Text = 'Сохранить и запустить'; $save.AutoSize = $true
            $save.DialogResult = 'Yes'; $buttons.Controls.Add($save)
            $saveOnly = [Windows.Forms.Button]::new(); $saveOnly.Text = 'Сохранить'; $saveOnly.AutoSize = $true
            $saveOnly.DialogResult = 'OK'; $buttons.Controls.Add($saveOnly)
            $cancel = [Windows.Forms.Button]::new(); $cancel.Text = 'Отмена'; $cancel.AutoSize = $true
            $cancel.DialogResult = 'Cancel'; $buttons.Controls.Add($cancel)
            foreach ($button in @($save, $saveOnly, $cancel)) {
                $button.FlatStyle = [Windows.Forms.FlatStyle]::Flat
                $button.ForeColor = $form.ForeColor
                $button.BackColor = [Drawing.ColorTranslator]::FromHtml('#19283A')
                $button.FlatAppearance.BorderColor = [Drawing.ColorTranslator]::FromHtml('#2A3D52')
                $button.Padding = [Windows.Forms.Padding]::new(5,2,5,2)
            }
            $save.ForeColor = $form.BackColor
            $save.BackColor = [Drawing.ColorTranslator]::FromHtml('#52E2C2')
            $layout.Controls.Add($buttons,0,2); $form.Controls.Add($layout); $form.CancelButton = $cancel
            $result = $form.ShowDialog()
            if ($result -notin @([Windows.Forms.DialogResult]::OK,[Windows.Forms.DialogResult]::Yes)) { return }
            $selected = @($rows | Where-Object { $_.Checked } | ForEach-Object { [string]$_.Tag.Name })
            $newlyAuthorized = @($selected | Where-Object { $config.authorizedInterfaces -cnotcontains $_ })
            if ($newlyAuthorized.Count -gt 0) {
                $answer = [Windows.Forms.MessageBox]::Show("Разрешить доступ к новым интерфейсам на этом компьютере? Убедитесь, что у вас есть разрешение сервера.`n`n$($newlyAuthorized -join ', ')",'InterceptorTGUI',[Windows.Forms.MessageBoxButtons]::YesNo,[Windows.Forms.MessageBoxIcon]::Warning)
                if ($answer -ne [Windows.Forms.DialogResult]::Yes) { return }
            }
            # Disabling capture does not implicitly revoke an existing authorization.
            $config.authorizedInterfaces = @(@($config.authorizedInterfaces) + $newlyAuthorized | Sort-Object -Unique)
            $config.enabledInterfaces = @($selected)
            $temp = $settingsPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            [IO.File]::WriteAllText($temp,($config | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
            & $binary --validate-settings $temp | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Проверьте выбранные модули.' }
            if ([IO.File]::ReadAllText($settingsPath) -cne $initial) { throw 'Настройки изменились. Откройте «Модули» ещё раз.' }
            $backup = $temp + '.bak'
            [IO.File]::Replace($temp,$settingsPath,$backup)
            Remove-Item -LiteralPath $backup -ErrorAction SilentlyContinue
            if ($result -eq [Windows.Forms.DialogResult]::Yes) { Start-Host }
        } catch { Notify ("Не удалось сохранить модули. " + $_.Exception.Message) }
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
    $profilePage.Add_Click({ if ($script:child -and !$script:child.HasExited) { Start-Process "http://127.0.0.1:$script:port/#settings" } })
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
