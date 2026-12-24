#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Install', 'Update', 'Repair', 'Uninstall')]
    [string] $Action
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or -not [Environment]::Is64BitProcess) {
    throw 'Bitte 64-Bit-Windows-PowerShell (powershell.exe) als Administrator verwenden.'
}

$serviceName = 'HellmachineLinkAgent'
$account = "NT SERVICE\$serviceName"
$eventSource = 'Hellmachine.Link.Agent'
$root = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Hellmachine Link'
$dataRoot = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Hellmachine Link'
$data = Join-Path $dataRoot 'Agent'
$current = Join-Path $root 'Current'
$agent = Join-Path $current 'Agent\Hellmachine.Link.Agent.exe'
$desktop = Join-Path $current 'Desktop\Hellmachine.Link.Desktop.exe'
$serviceCommand = '"{0}" --service' -f $agent
$marker = Join-Path $root 'installation.txt'
$maintenance = Join-Path $root 'maintenance.lock'
$markerContents = 'Hellmachine.Link.Setup/v1'
$menuLink = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Hellmachine Link.lnk'
$startupLink = Join-Path ([Environment]::GetFolderPath('CommonStartup')) 'Hellmachine Link.lnk'
$admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$users = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545')

function Invoke-ServiceControl {
    param([string[]] $Arguments)
    & "$env:SystemRoot\System32\sc.exe" @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Windows-Dienstaktion fehlgeschlagen (Exitcode $LASTEXITCODE)."
    }
}

function Get-AgentService {
    Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'"
}

function Assert-PlainDirectory {
    param([string] $Path)
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Verzeichnis kann nicht sicher verwendet werden: $Path"
    }
}

function Assert-PlainTree {
    param([string] $Path)
    Assert-PlainDirectory $Path
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Paket oder Installationsbaum enthaelt einen Verweis: $($item.Name)"
        }
        if ($item.PSIsContainer) {
            Assert-PlainTree $item.FullName
        }
    }
}

function New-DirectoryRule {
    param(
        [Security.Principal.SecurityIdentifier] $Sid,
        [Security.AccessControl.FileSystemRights] $Rights
    )
    [Security.AccessControl.FileSystemAccessRule]::new(
        $Sid, $Rights, 'ContainerInherit, ObjectInherit', 'None', 'Allow')
}

function Initialize-ManagedDirectory {
    param(
        [string] $Path,
        [Security.Principal.SecurityIdentifier] $Reader,
        [Security.Principal.SecurityIdentifier] $Writer,
        [switch] $VerifyOnly
    )

    if (Test-Path -LiteralPath $Path) {
        Assert-PlainDirectory $Path
        $acl = Get-Acl -LiteralPath $Path
        $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier])
        $trusted = @($admins.Value, $system.Value)
        if ($null -ne $Writer) {
            $trusted += $Writer.Value
        }

        if ($owner.Value -notin $trusted -or -not $acl.AreAccessRulesProtected) {
            throw "Vorhandenes Verzeichnis hat einen unerwarteten Besitzer oder geerbte Rechte: $Path"
        }
        $writeRights = [Security.AccessControl.FileSystemRights]::Write -bor
            [Security.AccessControl.FileSystemRights]::Delete -bor
            [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor
            [Security.AccessControl.FileSystemRights]::ChangePermissions -bor
            [Security.AccessControl.FileSystemRights]::TakeOwnership
        foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $writeRights) -and
                $rule.IdentityReference.Value -notin $trusted) {
                throw "Vorhandenes Verzeichnis ist fuer einen unerwarteten Benutzer schreibbar: $Path"
            }
        }

        if ($VerifyOnly) { return }
        if ($null -ne $Reader) {
            $acl.SetAccessRule((New-DirectoryRule $Reader 'ReadAndExecute'))
        }
        if ($null -ne $Writer) {
            $acl.SetAccessRule((New-DirectoryRule $Writer 'Modify'))
        }
        Set-Acl -LiteralPath $Path -AclObject $acl
        return
    }

    if ($VerifyOnly) { throw "Verzeichnis fehlt: $Path" }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($admins)
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-DirectoryRule $admins 'FullControl'))
    $acl.AddAccessRule((New-DirectoryRule $system 'FullControl'))
    if ($null -ne $Reader) {
        $acl.AddAccessRule((New-DirectoryRule $Reader 'ReadAndExecute'))
    }
    if ($null -ne $Writer) {
        $acl.AddAccessRule((New-DirectoryRule $Writer 'Modify'))
    }

    [IO.DirectoryInfo]::new($Path).Create($acl)
}

function Assert-DesktopClosed {
    $instances = Get-CimInstance Win32_Process -Filter "Name='Hellmachine.Link.Desktop.exe'"
    if ($instances | Where-Object { $_.ExecutablePath -and $_.ExecutablePath -eq $desktop }) {
        throw 'Bitte Hellmachine Link in allen Sitzungen ueber das Tray-Symbol beenden und Setup erneut starten.'
    }
}

function Stop-Agent {
    $controller = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($null -eq $controller) { return }
    try {
        if ($controller.Status -ne 'Stopped') {
            Stop-Service -InputObject $controller
            $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15))
        }
    }
    finally {
        $controller.Dispose()
    }
}

function Assert-OwnedShortcut {
    param([string] $Path)
    if (Test-Path -LiteralPath $Path) {
        $file = Get-Item -LiteralPath $Path -Force
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Verknuepfung kann nicht sicher verwendet werden: $Path"
        }
        $shell = New-Object -ComObject WScript.Shell
        if ($shell.CreateShortcut($Path).TargetPath -ne $desktop) {
            throw "Vorhandene Verknuepfung gehoert nicht zu Hellmachine Link: $Path"
        }
    }
}

function Set-LinkShortcut {
    param([string] $Path, [string] $Arguments)
    Assert-OwnedShortcut $Path
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($Path)
    $shortcut.TargetPath = $desktop
    $shortcut.Arguments = $Arguments
    $shortcut.WorkingDirectory = Split-Path $desktop -Parent
    $shortcut.Save()
}

function Remove-LinkShortcut {
    param([string] $Path)
    Assert-OwnedShortcut $Path
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Force
    }
}

function Assert-Healthy {
    param([string] $ExpectedVersion)
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        $health = & $agent --health --installed
        if ($LASTEXITCODE -eq 0 -and $health -match "^OK $([regex]::Escape($ExpectedVersion))(\+\S+)? WindowsService ") {
            return
        }
        Start-Sleep -Seconds 1
    }
    throw 'Der installierte Agent meldet keinen gesunden Start mit der erwarteten Version.'
}

$mutex = [Threading.Mutex]::new($false, 'Global\Hellmachine.Link.Setup')
$locked = $false
$maintenanceSet = $false
try {
    try {
        $locked = $mutex.WaitOne(0)
    }
    catch [Threading.AbandonedMutexException] {
        $locked = $true
    }
    if (-not $locked) {
        throw 'Ein anderer Hellmachine-Link-Setupvorgang laeuft bereits.'
    }

    $existing = Get-AgentService
    $hasRoot = Test-Path -LiteralPath $root
    if ($hasRoot) {
        Initialize-ManagedDirectory -Path $root -VerifyOnly
        if (-not (Test-Path -LiteralPath $marker -PathType Leaf) -or
            ((Get-Item -LiteralPath $marker -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-Content -LiteralPath $marker -Raw).Trim() -ne $markerContents) {
            throw 'Der Produktordner ist keiner Hellmachine-Link-Installation zugeordnet.'
        }
    }
    if ($null -ne $existing -and (-not $hasRoot -or $existing.PathName -ne $serviceCommand)) {
        throw 'Der Windows-Dienstname ist bereits anderweitig belegt.'
    }

    $hasCurrent = Test-Path -LiteralPath $current
    if ($hasCurrent) { Assert-PlainDirectory $current }
    Assert-OwnedShortcut $menuLink
    Assert-OwnedShortcut $startupLink

    if ($Action -eq 'Uninstall') {
        if (-not $hasRoot) { return }
        Assert-PlainTree $root
        Set-Content -LiteralPath $maintenance -Value 'Uninstall' -Encoding ascii
        $maintenanceSet = $true
        Assert-DesktopClosed
        Remove-LinkShortcut $startupLink
        Remove-LinkShortcut $menuLink
        Stop-Agent
        if ($null -ne $existing) {
            Invoke-ServiceControl @('delete', $serviceName)
        }
        if ([Diagnostics.EventLog]::SourceExists($eventSource)) {
            [Diagnostics.EventLog]::DeleteEventSource($eventSource)
        }
        Get-ChildItem -LiteralPath $root -Force |
            Where-Object { $_.FullName -ne $marker -and $_.FullName -ne $maintenance } |
            Remove-Item -Recurse -Force
        Remove-Item -LiteralPath $marker, $maintenance -Force
        Remove-Item -LiteralPath $root -Force
        Write-Output 'Hellmachine Link wurde deinstalliert. Konfiguration, Logs und Benutzerdaten wurden erhalten.'
        return
    }

    if ($Action -eq 'Install' -and $hasCurrent) {
        throw 'Hellmachine Link ist bereits installiert. Bitte Update oder Repair waehlen.'
    }
    if ($Action -eq 'Update' -and (-not $hasCurrent -or $null -eq $existing)) {
        throw 'Keine vollstaendige Installation gefunden. Bitte Install oder Repair waehlen.'
    }

    $version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'version.txt') -Raw).Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Ungueltige Paketversion.'
    }
    foreach ($component in 'Agent', 'Desktop') {
        $source = Join-Path $PSScriptRoot $component
        Assert-PlainTree $source
        if (-not (Test-Path -LiteralPath (Join-Path $source "Hellmachine.Link.$component.exe") -PathType Leaf)) {
            throw "Das Paket enthaelt keine ausfuehrbare $component-Datei."
        }
    }

    if ($hasRoot) { Assert-PlainTree $root }
    if (-not $hasRoot) {
        Initialize-ManagedDirectory -Path $root -Reader $users
        Set-Content -LiteralPath $marker -Value $markerContents -Encoding ascii
    }
    Set-Content -LiteralPath $maintenance -Value $Action -Encoding ascii
    $maintenanceSet = $true
    Assert-DesktopClosed

    $changeId = [guid]::NewGuid().ToString('N')
    $staging = Join-Path $root "Staging-$changeId"
    $backup = Join-Path $root "Previous-$changeId"
    $newService = $false
    $newEventSource = $false
    $swapped = $false
    $wasRunning = $null -ne $existing -and $existing.State -eq 'Running'
    $hadMenu = Test-Path -LiteralPath $menuLink
    $hadStartup = Test-Path -LiteralPath $startupLink

    try {
        New-Item -ItemType Directory -Path $staging | Out-Null
        foreach ($component in 'Agent', 'Desktop') {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $component) -Destination $staging -Recurse
        }
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Setup.ps1') -Destination $staging

        Stop-Agent
        Assert-DesktopClosed
        if ($hasCurrent) {
            Move-Item -LiteralPath $current -Destination $backup
        }
        Move-Item -LiteralPath $staging -Destination $current
        $swapped = $true

        if ($null -eq $existing) {
            New-Service -Name $serviceName -BinaryPathName $serviceCommand -DisplayName 'Hellmachine Link Agent' `
                -Description 'Lokaler Hellmachine-Link-Agent fuer Status und Einstellungen' -StartupType Manual | Out-Null
            $newService = $true
        }

        if ($null -eq $existing -or $existing.StartName -ne $account) {
            Invoke-ServiceControl @('config', $serviceName, 'obj=', $account)
        }
        $serviceSid = [Security.Principal.NTAccount]::new($account).Translate([Security.Principal.SecurityIdentifier])
        Initialize-ManagedDirectory -Path $root -Reader $serviceSid
        Initialize-ManagedDirectory -Path $dataRoot -Reader $serviceSid
        Initialize-ManagedDirectory -Path $data -Writer $serviceSid

        if (-not [Diagnostics.EventLog]::SourceExists($eventSource)) {
            [Diagnostics.EventLog]::CreateEventSource($eventSource, 'Application')
            $newEventSource = $true
        }

        Invoke-ServiceControl @('failure', $serviceName, 'reset=', '86400', 'actions=', 'restart/5000/restart/15000/restart/60000')
        Invoke-ServiceControl @('failureflag', $serviceName, '1')
        Set-Service -Name $serviceName -StartupType Automatic
        Start-Service -Name $serviceName
        Assert-Healthy $version

        Set-LinkShortcut $menuLink '--installed'
        Set-LinkShortcut $startupLink '--installed --autostart'
    }
    catch {
        $failure = $_
        try {
            if ($swapped -or $newService) { Stop-Agent }
            if ($newService) { Invoke-ServiceControl @('delete', $serviceName) }
            if ($swapped -and (Test-Path -LiteralPath $current)) {
                Remove-Item -LiteralPath $current -Recurse -Force
            }
            if (Test-Path -LiteralPath $backup) {
                Move-Item -LiteralPath $backup -Destination $current
            }
            if (-not $hadMenu) { Remove-LinkShortcut $menuLink }
            if (-not $hadStartup) { Remove-LinkShortcut $startupLink }
            if ($newService -and $newEventSource) { [Diagnostics.EventLog]::DeleteEventSource($eventSource) }
            if ($wasRunning -and (Test-Path -LiteralPath $agent)) { Start-Service -Name $serviceName }
        }
        catch {
            Write-Warning "Ruecksetzen blieb unvollstaendig. Das letzte funktionierende Paket mit Repair einspielen. $($_.Exception.Message)"
        }

        throw $failure
    }
    finally {
        if (Test-Path -LiteralPath $staging) {
            Remove-Item -LiteralPath $staging -Recurse -Force
        }
    }

    if (Test-Path -LiteralPath $backup) {
        Remove-Item -LiteralPath $backup -Recurse -Force
    }
    Write-Output "Hellmachine Link $version ist installiert. Den Desktop ueber das Startmenue oeffnen."
}
finally {
    try {
        if ($maintenanceSet -and (Test-Path -LiteralPath $maintenance)) {
            Remove-Item -LiteralPath $maintenance -Force
        }
    }
    finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
