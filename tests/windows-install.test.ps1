# Disposable Windows CI account only. Uses the locally built release archive, not the network.
param([Parameter(Mandatory=$true)][string]$ArchivePath)
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $ArchivePath).ProviderPath
 $root = Join-Path ([IO.Path]::GetTempPath()) ('interceptor install test ' + [Guid]::NewGuid().ToString('N'))
$state = Join-Path $root 'app/data'
$installer = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools/install.ps1'
New-Item -ItemType Directory -Path $root | Out-Null
Push-Location $root
try {
    Set-Content -LiteralPath (Join-Path $root 'keep.txt') -Value 'untouched'
    $rejected = $false
    try { & $installer -ArchivePath $zip -ChecksumPath "$zip.sha256" -EnableActions } catch { $rejected = $_.Exception.Message -like '*must be empty*' }
    if (!$rejected -or (Get-Content -LiteralPath (Join-Path $root 'keep.txt')) -ne 'untouched') { throw 'Nonempty directory was not protected.' }
    Remove-Item -LiteralPath (Join-Path $root 'keep.txt')
    & $installer -ArchivePath $zip -ChecksumPath "$zip.sha256" -Interfaces 'Gps,Telesci' -Port 5123 -EnableActions
    foreach ($name in @('app/InterceptorTGUI.exe','app/release-manifest.json','Start.cmd','Tray.cmd','Update.cmd','Export-Keys.cmd','app/Export-Keys.ps1','keys.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Missing installed file: $name" }
    }
    $expectedRoot = @('app','Start.cmd','Tray.cmd','Update.cmd','Export-Keys.cmd','keys.txt') | Sort-Object
    $actualRoot = @(Get-ChildItem -LiteralPath $root -Force | ForEach-Object Name | Sort-Object)
    if (@(Compare-Object $expectedRoot $actualRoot).Count) { throw 'Installation root contains unexpected files.' }
    $config = Get-Content -LiteralPath (Join-Path $state 'settings.json') -Raw | ConvertFrom-Json
    if (!$config.actionsEnabled -or !$config.cacheEnabled -or $config.port -ne 5123 -or
        $config.authorizedInterfaces -notcontains 'Gps' -or $config.authorizedInterfaces -notcontains 'Telesci') { throw 'Installation settings mismatch.' }
    $keyFile = Join-Path $root 'keys.txt'
    $keys = ConvertFrom-StringData (Get-Content -LiteralPath $keyFile -Raw)
    $stored = Get-Content -LiteralPath (Join-Path $state 'keys.json') -Raw | ConvertFrom-Json
    function Unprotect([string]$value) { ([Net.NetworkCredential]::new('',(ConvertTo-SecureString $value))).Password }
    if ($keys.BaseAddress -ne 'http://127.0.0.1:5123' -or $keys.ReadKey -ne (Unprotect $stored.read) -or
        $keys.AdminKey -ne (Unprotect $stored.admin) -or $keys.IngestKey -ne (Unprotect $stored.ingest) -or
        $keys.ActionKey -ne (Unprotect ((Get-Content -LiteralPath (Join-Path $state 'action-key.txt') -Raw).Trim()))) { throw 'Exported credentials mismatch.' }
    $acl = Get-Acl -LiteralPath $keyFile
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $rules = @($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if (!$acl.AreAccessRulesProtected -or $rules.Count -ne 1 -or $rules[0].IdentityReference.Value -ne $sid) { throw 'Key file ACL is not private.' }
    & (Join-Path $root 'app/Export-Keys.ps1')
    if ((ConvertFrom-StringData (Get-Content -LiteralPath $keyFile -Raw)).ReadKey -ne $keys.ReadKey) { throw 'Refresh changed key.' }
    $second = Join-Path ([IO.Path]::GetTempPath()) ('interceptor second ' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $second | Out-Null
    Push-Location $second
    try {
        & $installer -ArchivePath $zip -ChecksumPath "$zip.sha256" -Interfaces 'Gps' -Port 5124
        $other = ConvertFrom-StringData (Get-Content -LiteralPath (Join-Path $second 'keys.txt') -Raw)
        if ($other.ReadKey -eq $keys.ReadKey -or $other.AdminKey -eq $keys.AdminKey -or $other.BaseAddress -ne 'http://127.0.0.1:5124' -or $other.ActionKey) { throw 'Installations are not isolated.' }
        if ((ConvertFrom-StringData (Get-Content -LiteralPath $keyFile -Raw)).ReadKey -ne $keys.ReadKey) { throw 'Second installation changed first keys.' }
    } finally { Pop-Location; Remove-Item -LiteralPath $second -Recurse -Force }
    Write-Host 'PASS clean installation root, independent settings and keys, private ACL and local launchers'
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
