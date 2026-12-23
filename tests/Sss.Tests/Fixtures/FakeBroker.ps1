# Fake Citrix Broker cmdlets for testing sss-broker-worker.ps1 without a Delivery Controller.
$script:FakeSessions = @(
    [pscustomobject]@{ Uid = 101; SessionKey = [guid]'11111111-1111-1111-1111-111111111111'; UserSID = 'S-1-5-21-1-1-1-1001'; UserName = 'DEMO\alice'
        SessionState = 'Active'; SessionType = 'Desktop'; DesktopGroupName = 'DG-Desktops'; DNSName = 'vdi-01.demo.local'; MachineName = 'DEMO\VDI-01'
        StartTime = [datetime]'2026-10-29T08:00:00Z'; IdleDuration = [timespan]::FromSeconds(90); ClientName = 'LAPTOP-A'; ClientAddress = '10.0.0.5'; ApplicationsInUse = @() },
    [pscustomobject]@{ Uid = 102; SessionKey = $null; UserSID = 'S-1-5-21-1-1-1-1001'; UserName = 'DEMO\alice'
        SessionState = 'Disconnected'; SessionType = 'Application'; DesktopGroupName = 'DG-Apps'; DNSName = 'rds-01.demo.local'; MachineName = 'DEMO\RDS-01'
        StartTime = [datetime]'2026-10-28T08:00:00Z'; IdleDuration = $null; ClientName = 'Zürich-PC'; ClientAddress = '10.0.0.5'; ApplicationsInUse = @('Excel', 'Word') },
    [pscustomobject]@{ Uid = 201; SessionKey = $null; UserSID = 'S-1-5-21-1-1-1-2002'; UserName = 'DEMO\bob'
        SessionState = 'Active'; SessionType = 'Desktop'; DesktopGroupName = 'DG-Desktops'; DNSName = 'vdi-02.demo.local'; MachineName = 'DEMO\VDI-02'
        StartTime = [datetime]'2026-10-29T09:00:00Z'; IdleDuration = $null; ClientName = 'BOB-PC'; ClientAddress = '10.0.0.6'; ApplicationsInUse = @() }
)
$script:Stopped = New-Object System.Collections.ArrayList

# Controllers: "dead" ones fail, every call is remembered so tests can see the order.
$script:Contacted = New-Object System.Collections.ArrayList
function Get-BrokerSite {
    [CmdletBinding()]
    param([string]$AdminAddress)
    [void]$script:Contacted.Add($AdminAddress)
    if ($AdminAddress -like 'dead*') { throw "The Broker Service on $AdminAddress is not reachable." }
}
function Get-BrokerController {
    [CmdletBinding()]
    param([string]$AdminAddress)
    [pscustomobject]@{ DNSName = 'ddc1.demo.local'; State = 'Active'; ControllerVersion = '10.2507.0'; ZoneName = 'Primary' }
    [pscustomobject]@{ DNSName = 'ddc2.demo.local'; State = 'Active'; ControllerVersion = '10.2507.0'; ZoneName = 'Primary' }
    [pscustomobject]@{ DNSName = 'evil.example.com'; State = 'Active'; ControllerVersion = '10.2507.0'; ZoneName = 'Other' }
    [pscustomobject]@{ DNSName = 'ddc3.demo.local'; State = 'Failed'; ControllerVersion = '10.2507.0'; ZoneName = 'Primary' }
}

function Get-BrokerSession {
    [CmdletBinding()]
    param([string]$AdminAddress, [string]$UserSID, [int64]$Uid, [int]$MaxRecordCount)
    [void]$script:Contacted.Add($AdminAddress)
    if ($AdminAddress -like 'dead*') { throw "The Broker Service on $AdminAddress is not reachable." }
    $r = $script:FakeSessions
    if ($UserSID) { $r = @($r | Where-Object { $_.UserSID -eq $UserSID }) }
    if ($Uid) { $r = @($r | Where-Object { $_.Uid -eq $Uid }) }
    $r
}

function Stop-BrokerSession {
    [CmdletBinding()]
    param([string]$AdminAddress, [Parameter(Mandatory)]$InputObject)
    if ($InputObject.Uid -eq $env:SSS_FAKE_STOP_FAILS) { throw 'The session could not be ended.' }
    [void]$script:Stopped.Add([int64]$InputObject.Uid)
}

function Send-BrokerSessionMessage {
    [CmdletBinding()]
    param([string]$AdminAddress, [Parameter(Mandatory)]$InputObject, [string]$MessageStyle, [string]$Title, [string]$Text)
    [void]$script:Messaged.Add(("{0}|{1}|{2}" -f [int64]$InputObject.Uid, $Title, $Text))
}
$script:Messaged = New-Object System.Collections.ArrayList

# JEA endpoint on a VDA: the fakes remember which machine was contacted.
$script:JeaMachines = New-Object System.Collections.ArrayList
function New-PSSession {
    [CmdletBinding()]
    param([string]$ComputerName, [string]$ConfigurationName)
    [void]$script:JeaMachines.Add("$ComputerName|$ConfigurationName")
    # a runspace of its own that knows only the commands of the endpoint, like the restricted session on a VDA
    $state = [System.Management.Automation.Runspaces.InitialSessionState]::CreateDefault()
    foreach ($n in 'Get-SssProcess', 'Stop-SssProcess', 'Get-SssPolicy', 'Get-SssHdx', 'Get-SssProfile') {
        $state.Commands.Add((New-Object System.Management.Automation.Runspaces.SessionStateFunctionEntry($n, (Get-Item "function:$n").Definition)))
    }
    $runspace = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace($state)
    $runspace.Open()
    [pscustomobject]@{ Machine = $ComputerName; Runspace = $runspace }
}
function Remove-PSSession { [CmdletBinding()] param($Session) $Session.Runspace.Dispose() }
function Get-SssProcess {
    [CmdletBinding()]
    param([string]$UserSid)
    if ($UserSid -eq 'S-1-5-21-1-1-1-1001') {
        [pscustomobject]@{ Id = 4120; Name = 'explorer'; SessionId = 2; Started = '2026-10-29T08:00:00.0000000Z'; MemoryMb = 150; Window = ''; IsApp = $true; Description = 'Windows Explorer' }
        [pscustomobject]@{ Id = 5304; Name = 'chrome'; SessionId = 2; Started = '2026-10-29T08:30:00.0000000Z'; MemoryMb = 600; Window = 'Wiki - Chrome'; IsApp = $true; Description = 'Google Chrome' }
    }
}
function Stop-SssProcess {
    [CmdletBinding()]
    param([string]$UserSid, [int]$ProcessId, [switch]$Force)
    if ($ProcessId -eq 4120) { return 'not-owned' }
    if ($Force) { 'killed' } else { 'closed' }
}
function Get-SssPolicy {
    [CmdletBinding()]
    param([string]$UserSid)
    if ($UserSid -eq 'S-1-5-21-1-1-1-1001') {
        [pscustomobject]@{ SessionId = 2; Path = 'User'; Name = 'ClipboardRedirection'; Value = '1' }
        [pscustomobject]@{ SessionId = 2; Path = 'Computer\Printing'; Name = 'AutoCreateClientPrinters'; Value = '2' }
    }
}
function Get-SssHdx {
    [CmdletBinding()]
    param([string]$UserSid, [switch]$IdsOnly, [switch]$LiveOnly)
    if ($UserSid -eq 'S-1-5-21-1-1-1-1001') {
        if ($LiveOnly) { [pscustomobject]@{ SessionId = 2; Started = '2026-11-10T08:00:00.0000000Z'; Instance = 'Session 2'; Counters = @([pscustomobject]@{ Name = 'Latency - Last Recorded'; Value = 31 }); Printers = @(); Drives = @(); Notes = @() }; return }
        [pscustomobject]@{ SessionId = 2; Started = '2026-11-10T08:00:00.0000000Z'; Instance = 'Session 2'
            Counters = @([pscustomobject]@{ Name = 'Output Session Bandwidth'; Value = 1840.5 }, [pscustomobject]@{ Name = 'Latency - Session Average'; Value = 42 })
            Printers = @([pscustomobject]@{ Name = 'Office (from PC) in session 2'; Driver = 'HP Universal'; Default = $true })
            Drives = @('Connection\ClientDrives=C:,D:'); Notes = @() }
    }
}
function Get-SssProfile {
    [CmdletBinding()]
    param([string]$UserSid, [int]$ScanSeconds)
    [pscustomobject]@{ Type = 'FSLogix'; Loaded = $true; LocalPath = 'C:\Users\alice'; StorePath = $null; Container = '\\files\profiles\alice\Profile.vhdx'; ContainerMb = 9120; ContainerMaxMb = 30720
        Roaming = $false; Temporary = $false; Mandatory = $false; SizeMb = 6480; SizePartial = ($ScanSeconds -lt 10); ScanSeconds = 3; Notes = @('Status=0')
        Tree = @([pscustomobject]@{ Path = 'AppData'; Mb = 4210 }, [pscustomobject]@{ Path = 'Documents'; Mb = 1360 })
        Files = @([pscustomobject]@{ Path = 'Documents\b.bin'; Mb = 900 })
        Redirected = @([pscustomobject]@{ Name = 'Desktop'; Target = '\\files\home\alice\Desktop' })
        Settings = @([pscustomobject]@{ Source = 'FSLogix'; Name = 'SizeInMBs'; Value = '30720' }); Exclusions = @(); LocalProfiles = 4 }
}
