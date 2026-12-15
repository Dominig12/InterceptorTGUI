# Local installation settings. Keep the legacy flat launcher working until it is migrated.
function Get-InstanceData([string]$root) {
    $local = Join-Path $root 'data'
    if (!(Test-Path -LiteralPath $local) -and (Test-Path -LiteralPath (Join-Path $root 'Export-Keys.ps1'))) {
        $legacy = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'InterceptorTGUI'
        if (Test-Path -LiteralPath (Join-Path $legacy 'settings.json')) { return $legacy }
    }
    return $local
}
function Protect-InstanceDirectory([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path | Out-Null }
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe instance data directory.' }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($sid)
    $acl.SetAccessRuleProtection($true,$false)
    $inherit = [Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [Security.AccessControl.InheritanceFlags]::ObjectInherit
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::FullControl,$inherit,
        [Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
    # Persist only the modified owner and access rules. Set-Acl can also request
    # audit privileges on reconfiguration, which a standard user does not have.
    if ($PSVersionTable.PSEdition -eq 'Core') {
        [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]$item,$acl)
    } else {
        [IO.Directory]::SetAccessControl($item.FullName,$acl)
    }
}
