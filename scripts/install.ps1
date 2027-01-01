<#
.SYNOPSIS
  Installs or updates SSS (Session Self Service) as an IIS application.

.DESCRIPTION
  Run in an elevated Windows PowerShell on the IIS server (for example the Web Studio server).
  The script
    - checks IIS, the ASP.NET Core Module and the required IIS features,
    - copies the published application (keeps sss.config.json and logs on updates, uses app_offline.htm),
    - creates a dedicated app pool: no managed code, AlwaysRunning, no idle timeout, no periodic recycle,
    - creates the IIS application below an existing site (default: Default Web Site/sss) with preload enabled,
    - enables Windows authentication and disables anonymous access for that application,
    - grants the app pool identity read access to the app and write access to the log folder,
    - writes a starter sss.config.json if none exists and runs a smoke test.
  Use -WhatIf to see what would change.
  -Interactive asks for the few required values. -Update replaces only the files (configuration, app pool and
  permissions stay as they are), keeps the previous version and restores it if the smoke test fails.

.PARAMETER SourcePath
  Folder with the published application (the "app" folder of the release zip).

.PARAMETER ServiceAccount
  Recommended: a group-managed service account, e.g. CORP\svc-sss$ . It must be installed on this server
  (Install-ADServiceAccount) and hold a Citrix delegated-administration role (read sessions, log off, read Monitor data).
  Without it the app pool runs as ApplicationPoolIdentity, which reaches other servers as the machine account.

.PARAMETER HelpdeskGroup
  Optional AD group (e.g. CORP\SSS-Helpdesk) whose members may find users and log off their sessions.
  Written to a new sss.config.json only; for an existing configuration edit Sss:Helpdesk:Group yourself.

.PARAMETER AuditorGroup
  AD group that may read the audit trail (Sss:Roles:AuditorGroup). Written to a new sss.config.json only.

.PARAMETER AdminGroup
  AD group that sees the Status tab (Sss:Roles:AdminGroup). Without it every helpdesk member does. Written to a new sss.config.json only.

.PARAMETER AuditShare
  Shared folder (UNC path) that receives a copy of the audit trail from every server (Sss:Audit:Sinks:Unc). Written to a new sss.config.json only.

.PARAMETER Discovery
  Find the other Delivery Controllers of the site automatically (Sss:Citrix:Discovery) from the controllers given. Written to a new sss.config.json only.

.PARAMETER HealthEndpoint
  Opens GET <app>/healthz for anonymous access so a load balancer can probe it (answers only {"status":"ok"} or 503).
  Works together with -Update.

.PARAMETER MetricsEndpoint
  Opens GET <app>/metrics for anonymous access so Prometheus can scrape it. SSS answers only to the addresses in Sss:Metrics:AllowedIps
  (and only when Sss:Metrics:Enabled is true). Works together with -Update.

.EXAMPLE
  .\install.ps1 -Controllers ddc01.corp.local,ddc02.corp.local -ServiceAccount 'CORP\svc-sss$' -HelpdeskGroup 'CORP\SSS-Helpdesk'

.EXAMPLE
  .\install.ps1 -Interactive

.EXAMPLE
  .\install.ps1 -Update

.EXAMPLE
  .\install.ps1 -Uninstall
#>
#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$SourcePath = (Join-Path $PSScriptRoot 'app'),
    [string]$SiteName = 'Default Web Site',
    [string]$AppPath = 'sss',
    [string]$AppPoolName = 'SSS',
    [string]$PhysicalPath = 'C:\inetpub\sss',
    [string]$ServiceAccount = '',
    [string[]]$Controllers = @(),
    [string]$HelpdeskGroup = '',
    [string]$AuditorGroup = '',
    [string]$AdminGroup = '',
    [string]$AuditShare = '',
    [switch]$Discovery,
    [switch]$Interactive,
    [switch]$Update,
    [switch]$Uninstall,
    [switch]$ConfigEditor,
    [switch]$ManagedConfigEditor,
    [switch]$SkipSmokeTest,
    [switch]$HealthEndpoint,
    [switch]$MetricsEndpoint
)

$ErrorActionPreference = 'Stop'
if ($ManagedConfigEditor -and (-not $Update -or $ConfigEditor)) {
    throw 'Use -ManagedConfigEditor with -Update on an existing installation. Select only one editor mode.'
}
function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Ok($m)   { Write-Host "    $m" -ForegroundColor Green }
function Warn($m) { Write-Host "    WARNING: $m" -ForegroundColor Yellow }

if ($Interactive -and -not $Update -and -not $Uninstall) {
    function Ask($prompt, $default) {
        $suffix = if ($default) { " [$default]" } else { '' }
        $v = Read-Host "$prompt$suffix"
        if ([string]::IsNullOrWhiteSpace($v)) { return $default } else { return $v.Trim() }
    }
    Write-Host 'SSS installation: press Enter to accept the value in brackets.' -ForegroundColor Cyan
    if ($Controllers.Count -eq 0) {
        $c = Ask 'Delivery Controller(s), comma separated (empty = demo mode)' ''
        if ($c) { $Controllers = @($c -split '\s*,\s*' | Where-Object { $_ }) }
    }
    if (-not $ServiceAccount) { $ServiceAccount = Ask 'Service account (gMSA, e.g. CORP\svc-sss$; empty = app pool identity)' '' }
    if (-not $HelpdeskGroup) { $HelpdeskGroup = Ask 'Helpdesk AD group (e.g. CORP\SSS-Helpdesk; empty = no helpdesk)' '' }
    if (-not $AuditorGroup) { $AuditorGroup = Ask 'Auditor AD group that may read the audit trail (e.g. CORP\SSS-Auditors; empty = none)' '' }
    if (-not $AdminGroup) { $AdminGroup = Ask 'Admin AD group for the Status tab (empty = every helpdesk member)' '' }
    if (-not $AuditShare) { $AuditShare = Ask 'Shared folder for a central copy of the audit trail (e.g. \\fs01\sss-audit; empty = none)' '' }
    if (-not $Discovery -and $Controllers.Count -gt 0) { $Discovery = (Ask 'Find the other controllers of the site automatically? (y/N)' 'N') -match '^(y|j)' }
    if (-not $HealthEndpoint) { $HealthEndpoint = (Ask 'Open /healthz for a load balancer probe without credentials? (y/N)' 'N') -match '^(y|j)' }
    $SiteName = Ask 'IIS site' $SiteName
    $AppPath = Ask 'Application path' $AppPath
    $PhysicalPath = Ask 'Install folder' $PhysicalPath
}

if ($AppPath -notmatch '^[A-Za-z0-9_-]+$') { throw "AppPath '$AppPath' may only contain letters, digits, '_' and '-'." }
if ($AppPoolName -notmatch '^[A-Za-z0-9_ -]+$') { throw "AppPoolName '$AppPoolName' contains invalid characters." }

Step 'Checking IIS'
Import-Module WebAdministration -ErrorAction Stop
if (-not (Test-Path "IIS:\Sites\$SiteName")) { throw "IIS site '$SiteName' not found. Use -SiteName to pick an existing site." }

$appIisPath = "IIS:\Sites\$SiteName\$AppPath"
$poolIisPath = "IIS:\AppPools\$AppPoolName"

# ---------------------------------------------------------------------------------------------
if ($Uninstall) {
    Step 'Uninstalling'
    if ((Test-Path $appIisPath) -and $PSCmdlet.ShouldProcess($appIisPath, 'Remove IIS application')) {
        Remove-WebApplication -Name $AppPath -Site $SiteName
        Ok "Removed application $SiteName/$AppPath"
    }
    if ((Test-Path $poolIisPath) -and $PSCmdlet.ShouldProcess($poolIisPath, 'Remove app pool')) {
        Remove-WebAppPool -Name $AppPoolName
        Ok "Removed app pool $AppPoolName"
    }
    try {
        Clear-WebConfiguration -Filter '/system.webServer/security/authentication' -PSPath 'MACHINE/WEBROOT/APPHOST' -Location "$SiteName/$AppPath/healthz" -ErrorAction Stop
        Ok 'Removed the anonymous /healthz rule'
    } catch { }
    try {
        Clear-WebConfiguration -Filter '/system.webServer/security/authentication' -PSPath 'MACHINE/WEBROOT/APPHOST' -Location "$SiteName/$AppPath/metrics" -ErrorAction Stop
        Ok 'Removed the anonymous /metrics rule'
    } catch { }
    Write-Host "Files, sss.config.json and audit logs in $PhysicalPath were kept. Delete the folder manually if you no longer need them."
    return
}

if (-not (Get-WebGlobalModule -Name 'AspNetCoreModuleV2' -ErrorAction SilentlyContinue)) {
    throw 'The ASP.NET Core Module V2 is not installed. Install the ".NET Hosting Bundle" (any current .NET 10 bundle) and run this script again. The application itself is self-contained and needs no runtime.'
}
Ok 'ASP.NET Core Module V2 found'

if (Get-Command Get-WindowsFeature -ErrorAction SilentlyContinue) {
    foreach ($feature in 'Web-Windows-Auth', 'Web-AppInit') {
        $f = Get-WindowsFeature -Name $feature
        if ($f -and -not $f.Installed) {
            if ($PSCmdlet.ShouldProcess($feature, 'Install Windows feature')) {
                Install-WindowsFeature -Name $feature | Out-Null
                Ok "Installed Windows feature $feature"
            }
        } else { Ok "Windows feature $feature present" }
    }
} else {
    Warn 'Get-WindowsFeature is not available (client Windows?). Make sure "Windows Authentication" and "Application Initialization" are enabled.'
}

if ($ServiceAccount -and $ServiceAccount -notmatch '\$$') {
    Warn "ServiceAccount '$ServiceAccount' does not end with '$'. A group-managed service account (gMSA) is strongly recommended."
}

# ---------------------------------------------------------------------------------------------
Step 'Deploying files'
if (-not (Test-Path (Join-Path $SourcePath 'Sss.Web.dll')) -or -not (Test-Path (Join-Path $SourcePath 'web.config'))) {
    throw "SourcePath '$SourcePath' does not contain a published SSS application (Sss.Web.dll / web.config missing). Use the 'app' folder of the release zip."
}
if (-not (Test-Path (Join-Path $SourcePath 'Citrix\sss-broker-worker.ps1'))) { throw "Citrix\sss-broker-worker.ps1 is missing in '$SourcePath'." }

$offline = Join-Path $PhysicalPath 'app_offline.htm'
$exists = Test-Path $PhysicalPath
if ($Update -and -not $exists) { throw "-Update needs an existing installation in $PhysicalPath. Run without -Update for the first installation." }
# The copy below mirrors the folder, which deletes everything that is not part of SSS: never do that to a folder of something else.
if ($exists -and -not (Test-Path (Join-Path $PhysicalPath 'Sss.Web.dll'))) {
    $foreign = @(Get-ChildItem -LiteralPath $PhysicalPath -Force | Where-Object { $_.Name -notlike 'sss.*.json*' -and $_.Name -notin 'logs', 'data', 'app_offline.htm' })
    if ($foreign.Count -gt 0) { throw "$PhysicalPath is not empty and holds no SSS installation. The installation would delete its files. Use an empty or new folder (-PhysicalPath)." }
}
$previous = "$PhysicalPath.previous"
$rollbackReady = $false
$deploymentStarted = $false
$mirror = @('/MIR', '/XJ', '/R:2', '/W:2', '/XF', 'sss.config.json', 'sss.local.json', 'sss.config.json.bak-*', 'app_offline.htm',
    '/XD', 'logs', 'data', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')

$statePath = Join-Path $PhysicalPath 'data'
if ($Update -and -not $WhatIfPreference) {
    $packageChecker = Join-Path $SourcePath 'Sss.Web.exe'
    if ($ConfigEditor -or $ManagedConfigEditor) {
        $mode = & $packageChecker --config-editor-mode $PhysicalPath
        if ($LASTEXITCODE -ne 0) { throw 'Cannot determine configuration editor mode.' }
        if ($ManagedConfigEditor -and $mode -ne 'managed') { throw 'Set Sss:ManagedConfigEditor to true in the existing configuration first.' }
        if ($ConfigEditor -and $mode -eq 'managed') { throw 'Use -ManagedConfigEditor when managed mode is enabled.' }
    }
    $effectiveState = & $packageChecker --config-data-directory $PhysicalPath
    if ($LASTEXITCODE -ne 0 -or -not $effectiveState) { throw 'Cannot determine the effective SSS data directory before update.' }
    $statePath = [string]$effectiveState
    if ($statePath.StartsWith($PhysicalPath.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $mirror += @('/XD', $statePath, (Join-Path $SourcePath $statePath.Substring($PhysicalPath.TrimEnd('\').Length + 1)))
    } elseif ($statePath.TrimEnd('\') -ieq $PhysicalPath.TrimEnd('\')) {
        throw 'Sss:DataDirectory must not be the same as the application directory during a mirrored update.'
    }
}
function Copy-SssFiles($from, $to) {
    & robocopy $from $to @mirror | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Robocopy failed with exit code $LASTEXITCODE ($from -> $to)." }
}

function Test-SssSmoke {
    $hostName = [System.Net.Dns]::GetHostEntry([string]::Empty).HostName
    $targets = @()
    if (Get-WebBinding -Name $SiteName -Protocol 'https' -ErrorAction SilentlyContinue) { $targets += "https://$hostName/$AppPath/api/me" }
    if (Get-WebBinding -Name $SiteName -Protocol 'http' -ErrorAction SilentlyContinue) { $targets += "http://localhost/$AppPath/api/me" }
    foreach ($url in $targets) {
        try {
            $r = Invoke-WebRequest -Uri $url -UseDefaultCredentials -UseBasicParsing -TimeoutSec 60
            if ($r.StatusCode -eq 200 -and ($r.Content | ConvertFrom-Json).refreshSeconds) {
                Ok "GET $url -> $($r.StatusCode)"
                return $true
            }
        } catch { Warn "GET $url failed: $($_.Exception.Message)" }
    }
    return $false
}

trap {
    if (-not ($rollbackReady -and $deploymentStarted)) { break }
    $updateError = $_.Exception.Message
    try {
        Set-Content -Path $offline -Value '<html><body>SSS is being restored.</body></html>' -Encoding UTF8
        if ((Get-WebAppPoolState -Name $AppPoolName).Value -ne 'Stopped') { Stop-WebAppPool -Name $AppPoolName }
        Copy-SssFiles $previous $PhysicalPath
        Remove-Item -LiteralPath $offline -Force
        Start-WebAppPool -Name $AppPoolName
        if (-not (Test-SssSmoke)) { throw 'The restored installation did not pass the smoke test.' }
    } catch {
        throw "Update failed ($updateError). Rollback could not be verified ($($_.Exception.Message)). Keep this node out of rotation. The previous application files are in $previous. Restore them with the pool stopped, preserve configuration and data, then start the pool and check /api/me and the IIS event log."
    }
    throw "Update failed ($updateError). The previous installation was restored and passed the smoke test."
}

if ($Update -and -not $WhatIfPreference -and $PSCmdlet.ShouldProcess($previous, 'Back up and verify the installed application')) {
    if ((Test-Path -LiteralPath $previous) -and ((Get-Item -LiteralPath $previous -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The rollback directory is a reparse point.'
    }
    New-Item -ItemType Directory -Force -Path $previous | Out-Null
    foreach ($pattern in 'sss.config.json', 'sss.local.json', 'sss.config.json.bak-*') {
        Get-ChildItem -LiteralPath $previous -Filter $pattern -File -Force | Remove-Item -Force
    }
    Copy-SssFiles $PhysicalPath $previous
    & robocopy $PhysicalPath $previous @mirror /L | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Backup verification failed (robocopy exit code $LASTEXITCODE). Update aborted." }
    $rollbackReady = $true
}
if ($PSCmdlet.ShouldProcess($PhysicalPath, 'Copy application files')) {
    if ($Update -and -not $rollbackReady) { throw 'The update requires a verified backup.' }
    $deploymentStarted = $true
    New-Item -ItemType Directory -Force -Path $PhysicalPath | Out-Null
    if ($exists) {
        Set-Content -Path $offline -Value '<html><body>SSS is being updated. Please try again in a moment.</body></html>' -Encoding UTF8
        Start-Sleep -Seconds 3
    }
    try {
        Copy-SssFiles $SourcePath $PhysicalPath
    } finally {
        Remove-Item $offline -Force -ErrorAction SilentlyContinue
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $PhysicalPath 'logs') | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $PhysicalPath 'data\geo') | Out-Null
    Ok "Files copied to $PhysicalPath"
}

$configPath = Join-Path $PhysicalPath 'sss.config.json'
if ($Update) {
    if (-not $deploymentStarted -and -not $WhatIfPreference) { return }
    Ok 'Update mode: configuration, app pool and permissions stay unchanged'
    if (-not $ManagedConfigEditor -and $PSCmdlet.ShouldProcess($AppPoolName, 'Restart app pool')) { Restart-WebAppPool -Name $AppPoolName }
}
elseif (-not (Test-Path $configPath)) {
    if ($PSCmdlet.ShouldProcess($configPath, 'Write starter configuration')) {
        if ($Controllers.Count -gt 0) {
            $cfg = @{ Sss = @{ Provider = 'Citrix'; Citrix = @{ Controllers = @($Controllers); Workers = 2 } } }
        } else {
            $cfg = @{ Sss = @{ Provider = 'Mock' } }
            Warn 'No -Controllers given: SSS starts in demo mode (sample data). Edit sss.config.json and set Provider to "Citrix".'
        }
        if ($HelpdeskGroup) { $cfg.Sss.Helpdesk = @{ Group = $HelpdeskGroup } }
        if ($AuditorGroup -or $AdminGroup) {
            $cfg.Sss.Roles = @{}
            if ($AuditorGroup) { $cfg.Sss.Roles.AuditorGroup = $AuditorGroup }
            if ($AdminGroup) { $cfg.Sss.Roles.AdminGroup = $AdminGroup }
        }
        if ($Discovery -and $Controllers.Count -gt 0) { $cfg.Sss.Citrix.Discovery = @{ Enabled = $true } }
        if ($AuditShare) { $cfg.Sss.Audit = @{ PerServerFiles = $true; Sinks = @{ Unc = @(@{ Path = $AuditShare }) } } }
        # all data protection options, with their defaults, so that they are easy to find (docs/CONFIGURATION.md)
        $cfg.Sss.Privacy = [ordered]@{ UserNamesInInsights = $true; UserNamesOnMap = $true; UserNamesInTrend = $true; TrendUserDays = 90; TrendMinPeople = 1 }
        $json = ConvertTo-Json -InputObject $cfg -Depth 6
        [System.IO.File]::WriteAllText($configPath, $json, (New-Object System.Text.UTF8Encoding($false)))
        Ok "Wrote $configPath"
    }
} else {
    Ok 'Existing sss.config.json kept'
}

# The same checks SSS runs at startup, plus warnings; an error here would make the application refuse to start.
$checker = Join-Path $PhysicalPath 'Sss.Web.exe'
if ((Test-Path $checker) -and -not $WhatIfPreference) {
    Step 'Checking the configuration'
    $checkOutput = & $checker --check-config 2>&1
    $checkCode = $LASTEXITCODE
    foreach ($l in $checkOutput) {
        if ([string]$l -like '`[ERROR`]*') { Write-Host "    $l" -ForegroundColor Red }
        elseif ([string]$l -like '`[WARN*') { Write-Host "    $l" -ForegroundColor Yellow }
        else { Write-Host "    $l" }
    }
    if ($checkCode -ne 0 -and $Update) { throw 'The updated application rejected the configuration.' }
    if ($checkCode -ne 0) { Warn 'The configuration has errors; SSS would not start. Fix sss.config.json and run .\Test-SssConfig.ps1 to check it again.' }
}

# ---------------------------------------------------------------------------------------------
if (-not $Update) {
Step "Configuring app pool '$AppPoolName'"
if ($PSCmdlet.ShouldProcess($poolIisPath, 'Create/configure app pool')) {
    if (-not (Test-Path $poolIisPath)) { New-WebAppPool -Name $AppPoolName | Out-Null }
    Set-ItemProperty $poolIisPath -Name managedRuntimeVersion -Value ''
    Set-ItemProperty $poolIisPath -Name startMode -Value 'AlwaysRunning'
    Set-ItemProperty $poolIisPath -Name autoStart -Value $true
    Set-ItemProperty $poolIisPath -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
    Set-ItemProperty $poolIisPath -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
    if ($ServiceAccount) {
        Set-ItemProperty $poolIisPath -Name processModel -Value @{ identityType = 'SpecificUser'; userName = $ServiceAccount; password = '' }
        Ok "Identity: $ServiceAccount"
    } else {
        Warn 'Running as ApplicationPoolIdentity. Reaching the Delivery Controller needs a service account with a Citrix role (use -ServiceAccount).'
    }
    Ok 'No managed code, AlwaysRunning, idle timeout 0, periodic recycle off'
}

Step "Configuring application $SiteName/$AppPath"
if ($PSCmdlet.ShouldProcess($appIisPath, 'Create/configure application')) {
    if (-not (Test-Path $appIisPath)) {
        New-WebApplication -Name $AppPath -Site $SiteName -PhysicalPath $PhysicalPath -ApplicationPool $AppPoolName | Out-Null
    } else {
        Set-ItemProperty $appIisPath -Name applicationPool -Value $AppPoolName
        Set-ItemProperty $appIisPath -Name physicalPath -Value $PhysicalPath
    }
    Set-ItemProperty $appIisPath -Name preloadEnabled -Value $true

    $location = "$SiteName/$AppPath"
    $auth = '/system.webServer/security/authentication'
    Set-WebConfigurationProperty -Filter "$auth/windowsAuthentication" -Name enabled -Value $true -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $location
    Set-WebConfigurationProperty -Filter "$auth/anonymousAuthentication" -Name enabled -Value $false -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $location
    Ok 'Windows authentication on, anonymous off'
}

Step 'Setting permissions'
$identity = if ($ServiceAccount) { $ServiceAccount } else { "IIS AppPool\$AppPoolName" }
if ($PSCmdlet.ShouldProcess($PhysicalPath, "Grant $identity access")) {
    & icacls $PhysicalPath /grant "${identity}:(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed for $identity on $PhysicalPath" }
    & icacls (Join-Path $PhysicalPath 'logs') /grant "${identity}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed for $identity on logs" }
    & icacls (Join-Path $PhysicalPath 'data') /grant "${identity}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed for $identity on data" }
    Ok "${identity}: read on the application, modify on logs (audit trail) and data (controller list, forwarding positions)"
}

}   # end of "if (-not $Update)"

if ($MetricsEndpoint -and -not $Uninstall) {
    Step 'Metrics endpoint'
    # Only /metrics is opened; SSS itself restricts it to the addresses in Sss:Metrics:AllowedIps and it is off unless Sss:Metrics:Enabled is true.
    $metricsLocation = "$SiteName/$AppPath/metrics"
    $authSection = '/system.webServer/security/authentication'
    if ($PSCmdlet.ShouldProcess($metricsLocation, 'Allow anonymous access to /metrics')) {
        Set-WebConfigurationProperty -Filter "$authSection/anonymousAuthentication" -Name enabled -Value $true -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $metricsLocation
        Set-WebConfigurationProperty -Filter "$authSection/windowsAuthentication" -Name enabled -Value $false -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $metricsLocation
        Ok "GET /$AppPath/metrics is open without credentials (SSS checks the caller address)"
    }
}

if ($HealthEndpoint -and -not $Uninstall) {
    Step 'Load balancer probe'
    # Only /healthz is opened for anonymous access; it answers {"status":"ok"} or 503 and reveals nothing else.
    $healthLocation = "$SiteName/$AppPath/healthz"
    $auth = '/system.webServer/security/authentication'
    if ($PSCmdlet.ShouldProcess($healthLocation, 'Allow anonymous access to /healthz')) {
        Set-WebConfigurationProperty -Filter "$auth/anonymousAuthentication" -Name enabled -Value $true -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $healthLocation
        Set-WebConfigurationProperty -Filter "$auth/windowsAuthentication" -Name enabled -Value $false -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $healthLocation
        Ok "GET /$AppPath/healthz is open without credentials"
    }
    if (-not $SkipSmokeTest -and -not $WhatIfPreference) {
        $probeHost = [System.Net.Dns]::GetHostEntry([string]::Empty).HostName
        $probeUrl = if (Get-WebBinding -Name $SiteName -Protocol 'https' -ErrorAction SilentlyContinue) { "https://$probeHost/$AppPath/healthz" } else { "http://localhost/$AppPath/healthz" }
        try {
            $r = Invoke-WebRequest -Uri $probeUrl -UseBasicParsing -TimeoutSec 60
            Ok "GET $probeUrl without credentials -> $($r.StatusCode) $($r.Content)"
        } catch {
            Warn "GET $probeUrl without credentials failed: $($_.Exception.Message) (503 means the Broker is not reachable; 401 means the rule above did not apply, check the site's authentication settings)"
        }
    }
}

# The audit trail names people and the configuration may hold keys, but folders below inetpub are readable by every local user:
# take that away for these (administrators, the system and the app pool identity keep their access).
$identity = $null
if (Test-Path $poolIisPath) {
    $model = Get-ItemProperty $poolIisPath -Name processModel
    if ([string]$model.identityType -eq 'SpecificUser') { $identity = [string]$model.userName }
    elseif ([string]$model.identityType -eq 'ApplicationPoolIdentity') { $identity = "IIS AppPool\$AppPoolName" }
}
if ($identity -and $PSCmdlet.ShouldProcess($PhysicalPath, 'Restrict configuration, logs and data to administrators and the app pool')) {
    $private = @(@('logs', '(OI)(CI)M'), @('data', '(OI)(CI)M'), @('sss.config.json', 'R'), @('sss.local.json', 'R'))
    foreach ($old in Get-ChildItem -LiteralPath $PhysicalPath -Filter 'sss.config.json.bak-*') { $private += , @($old.Name, 'R') }
    foreach ($entry in $private) {
        $item = Join-Path $PhysicalPath $entry[0]
        if (-not (Test-Path -LiteralPath $item)) { continue }
        & icacls $item /grant "${identity}:$($entry[1])" | Out-Null
        $granted = $LASTEXITCODE
        if ($granted -eq 0) { & icacls $item /inheritance:d | Out-Null; & icacls $item /remove:g '*S-1-5-32-545' | Out-Null }
        if ($granted -ne 0 -or $LASTEXITCODE -ne 0) { Warn "Could not restrict $item; check who can read it." }
    }
    Ok 'Configuration, logs and data: no longer readable by every local user'
}

if (($ConfigEditor -or $ManagedConfigEditor) -and $PSCmdlet.ShouldProcess($PhysicalPath, 'Set configuration editor permissions')) {
    if (-not $identity) { throw 'Cannot determine the application pool identity.' }
    $checker = Join-Path $PhysicalPath 'Sss.Web.exe'
    $editorData = & $checker --config-data-directory
    if ($LASTEXITCODE -ne 0 -or -not $editorData) { throw 'Cannot determine Sss:DataDirectory for the editor.' }
    $folders = @(
        if ($ManagedConfigEditor) {
            Join-Path $editorData 'config-editor-managed'
            Join-Path $editorData 'config'
        } else {
            Join-Path $editorData 'config-editor'
        }
    )
    if (-not $ManagedConfigEditor -and [IO.Path]::GetPathRoot($editorData) -ine [IO.Path]::GetPathRoot($PhysicalPath)) { $folders += $PhysicalPath.TrimEnd('\') + '.editor-stage' }
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $admins = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')
    $acl.SetOwner($admins)
    foreach ($entry in @(@('S-1-5-18','FullControl'), @('S-1-5-32-544','FullControl'), @($identity,'Modify'))) {
        $sid = if ($entry[0] -match '^S-1-') { New-Object Security.Principal.SecurityIdentifier($entry[0]) }
            else { (New-Object Security.Principal.NTAccount($entry[0])).Translate([Security.Principal.SecurityIdentifier]) }
        $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, $entry[1], 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $acl.AddAccessRule($rule)
    }
    foreach ($folder in $folders) {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'An editor directory is a reparse point.' }
        Set-Acl -LiteralPath $folder -AclObject $acl
    }
    if ($ManagedConfigEditor) {
        $managedFile = Join-Path $editorData 'config\sss.managed.json'
        if ((Get-Item -LiteralPath $managedFile -Force -ErrorAction SilentlyContinue).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The managed configuration file is a reparse point.'
        }
        if (-not (Test-Path -LiteralPath $managedFile)) {
            [IO.File]::WriteAllText($managedFile, '{"Sss":{}}', (New-Object Text.UTF8Encoding($false)))
        }
        & icacls $managedFile /reset | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot set managed configuration file permissions.' }
    }
    $fileRight = if ($ManagedConfigEditor) { 'R' } else { 'M' }
    foreach ($name in 'sss.config.json', 'sss.local.json') {
        $file = Join-Path $PhysicalPath $name
        if (Test-Path -LiteralPath $file) {
            & icacls $file /grant:r "${identity}:$fileRight" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Cannot set edit-mode permissions on $name" }
        }
    }
}

$httpsBinding = Get-WebBinding -Name $SiteName -Protocol 'https' -ErrorAction SilentlyContinue
if (-not $Update -and -not $httpsBinding) { Warn "Site '$SiteName' has no HTTPS binding. Publish SSS over HTTPS only (the CSRF cookie is Secure)." }

if ($ManagedConfigEditor -and $PSCmdlet.ShouldProcess($AppPoolName, 'Restart app pool with managed configuration')) {
    if ((Get-WebAppPoolState -Name $AppPoolName).Value -eq 'Started') { Restart-WebAppPool -Name $AppPoolName }
}

if ($PSCmdlet.ShouldProcess($AppPoolName, 'Start app pool')) {
    if ((Get-WebAppPoolState -Name $AppPoolName).Value -ne 'Started') { Start-WebAppPool -Name $AppPoolName }
}

# ---------------------------------------------------------------------------------------------
if (-not $SkipSmokeTest -and -not $WhatIfPreference) {
    Step 'Smoke test'
    if (-not (Test-SssSmoke)) {
        if ($Update) { throw 'The updated application did not pass the smoke test.' }
        Warn 'Open the page in a browser using the server host name and check the IIS event log.'
    }
}

Write-Host ''
Write-Host "Done. SSS: $SiteName/$AppPath  |  files: $PhysicalPath  |  config: $configPath" -ForegroundColor Green
Write-Host 'Next: run .\Test-SssConfig.ps1 (checks the configuration), .\Test-SssSetup.ps1 (checks the wiring and prints a fix for each finding), then Test-SssCitrix.ps1 as the service account.'
