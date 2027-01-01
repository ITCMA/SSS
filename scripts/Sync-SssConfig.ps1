<#
.SYNOPSIS
  Compares sss.config.json on several SSS servers and, on request, rolls a reference configuration out to them one server at a time.

.DESCRIPTION
  Without -Apply nothing is changed: the script reads the configuration of every server (through the administrative share), compares it
  with the reference and names the sections that differ. Whitespace and the order of keys do not matter, the order of list entries does.

  With -Apply each server that differs is handled in turn, so the others keep serving:
    1. validate the staged reference with the target's local overrides,
    2. save the original in an administrator-only backup directory,
    3. confirm drain on the node's HTTPS health URL and atomically replace the file,
    4. recycle IIS and confirm the same health URL before continuing.
  Supply individual node URLs in -HealthUrls. -NoRestart stages just one node and leaves it drained.

  Settings that belong to one server only (paths, a local bootstrap controller) go into sss.local.json, which this script never touches.

  Needs: read/write access to the administrative share of the servers (\\server\C$) and, for the recycle, PowerShell remoting (WinRM) to them.
  Compatible with Windows PowerShell 5.1.

.PARAMETER Servers
  Computer names of all SSS servers (the same list as Sss:Instances:Expected).

.PARAMETER ReferenceFile
  A local sss.config.json that is the reference (for example from your configuration repository). Without it the first server is the reference.

.PARAMETER RemoteFolder
  Installation folder on the servers (the -PhysicalPath of install.ps1).

.PARAMETER AppPoolName
  Application pool to recycle.

.PARAMETER Apply
  Roll the reference out. Without it the script only compares.

.PARAMETER DrainSeconds
  How long to wait after the drain flag is set before the file is replaced. Make it longer than the probe interval of the load balancer times its failure count.

.EXAMPLE
  .\Sync-SssConfig.ps1 -Servers iis01,iis02,iis03

.EXAMPLE
  .\Sync-SssConfig.ps1 -Servers iis01,iis02,iis03 -ReferenceFile .\sss.config.json -Apply -DrainSeconds 60
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)][string[]]$Servers,
    [string]$ReferenceFile = '',
    [string]$RemoteFolder = 'C:\inetpub\sss',
    [string]$AppPoolName = 'SSS',
    [switch]$Apply,
    [int]$DrainSeconds = 45,
    [switch]$NoRestart,
    [hashtable]$HealthUrls = @{},
    [ValidateRange(1,365)][int]$BackupRetentionDays = 30
)

$ErrorActionPreference = 'Stop'
function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Ok($m)   { Write-Host "    $m" -ForegroundColor Green }
function Warn($m) { Write-Host "    WARNING: $m" -ForegroundColor Yellow }

if ($Servers | Where-Object { $_ -notmatch '^[A-Za-z0-9._-]{1,253}$' }) { throw 'A server name contains invalid characters.' }
if ($RemoteFolder -notmatch '^[A-Za-z]:\\') { throw "RemoteFolder must start with a drive letter, for example C:\inetpub\sss." }
if ($AppPoolName -notmatch '^[A-Za-z0-9_ -]+$') { throw 'AppPoolName contains invalid characters.' }
if ($DrainSeconds -lt 0 -or $DrainSeconds -gt 600) { throw 'DrainSeconds must be between 0 and 600.' }

function Get-RemotePath($server, $relative) {
    '\\{0}\{1}$\{2}' -f $server, $RemoteFolder.Substring(0, 1), (Join-Path $RemoteFolder.Substring(3) $relative)
}

# Canonical JSON: case-independent keys, ordinal values, list order preserved.
function ConvertTo-Canonical($value) {
    if ($null -eq $value) { return 'null' }
    if ($value -is [string]) { return (ConvertTo-Json -InputObject $value -Compress) }
    if ($value -is [bool]) { if ($value) { return 'true' } else { return 'false' } }
    if ($value -is [System.Management.Automation.PSCustomObject]) {
        $parts = @($value.PSObject.Properties | Sort-Object { $_.Name.ToLowerInvariant() } | ForEach-Object { (ConvertTo-Json -InputObject $_.Name.ToLowerInvariant() -Compress) + ':' + (ConvertTo-Canonical $_.Value) })
        return '{' + ($parts -join ',') + '}'
    }
    if ($value -is [System.Collections.IEnumerable]) { return '[' + ((@($value) | ForEach-Object { ConvertTo-Canonical $_ }) -join ',') + ']' }
    return (ConvertTo-Json -InputObject $value -Compress)
}

function Read-Config($path) {
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $raw = Get-Content -LiteralPath $path -Raw -Encoding UTF8
    $result = @{ Raw = $raw; Sections = @{}; Whole = ''; Parsed = $true }
    try {
        # Preserve quoted strings while dropping comments for Windows PowerShell 5.1.
        $clean = [regex]::Replace($raw, '"(?:\\.|[^"\\])*"|//[^\r\n]*|/\*[\s\S]*?\*/', {
            param($m) if ($m.Value.StartsWith('"')) { $m.Value } else { ' ' }
        })
        $clean = [regex]::Replace($clean, '"(?:\\.|[^"\\])*"|,(?=\s*[}\]])', {
            param($m) if ($m.Value.StartsWith('"')) { $m.Value } else { '' }
        })
        $json = ConvertFrom-Json -InputObject $clean -ErrorAction Stop
        if ($json -isnot [pscustomobject]) { throw 'Expected a JSON object.' }
        $result.Whole = ConvertTo-Canonical $json
        $root = $json
        if ($json.PSObject.Properties['Sss']) { $root = $json.Sss }
        foreach ($p in $root.PSObject.Properties) { $result.Sections[$p.Name] = ConvertTo-Canonical $p.Value }
    } catch {
        $result.Parsed = $false
        $result.Whole = ''
    }
    return $result
}

function Get-Differences($reference, $other) {
    if ($null -eq $other) { return @('(file missing)') }
    if (-not $reference.Parsed -or -not $other.Parsed) { return @('(invalid JSON)') }
    if ([string]::Equals($reference.Whole, $other.Whole, [StringComparison]::Ordinal)) { return @() }
    $names = @($reference.Sections.Keys) + @($other.Sections.Keys) | Sort-Object -Unique
    return @($names | Where-Object { -not [string]::Equals($reference.Sections[$_], $other.Sections[$_], [StringComparison]::Ordinal) })
}

Step 'Reading the configuration of every server'
$configs = @{}
foreach ($s in $Servers) {
    $path = Get-RemotePath $s 'sss.config.json'
    try { $configs[$s] = Read-Config $path; Ok "$s : $path" }
    catch { $configs[$s] = $null; Warn "$s : not readable ($($_.Exception.Message))" }
}

if ($ReferenceFile) {
    $reference = Read-Config $ReferenceFile
    if ($null -eq $reference) { throw "ReferenceFile '$ReferenceFile' not found." }
    $referenceName = $ReferenceFile
} else {
    $referenceName = $Servers[0]
    $reference = $configs[$referenceName]
    if ($null -eq $reference) { throw "The reference server $referenceName has no readable sss.config.json." }
}

Step "Comparison with the reference ($referenceName)"
$drift = @()
foreach ($s in $Servers) {
    $diff = @(Get-Differences $reference $configs[$s])
    if ($diff.Count -eq 0) { Ok "$s : identical" }
    else { Warn "$s : differs in $($diff -join ', ')"; $drift += $s }
}
if ($drift.Count -eq 0) { Write-Host 'All servers have the same configuration.' -ForegroundColor Green; return }
if (-not $Apply) {
    Write-Host ''
    Write-Host "$($drift.Count) server(s) differ. Run again with -Apply to roll the reference out (one server at a time)." -ForegroundColor Yellow
    exit 2
}

if (-not $reference.Parsed) { throw 'The reference is invalid JSON. No servers were changed.' }
if ($NoRestart -and $drift.Count -ne 1) { throw '-NoRestart requires exactly one differing server.' }
foreach ($s in $drift) {
    $url = $null
    if (-not [uri]::TryCreate([string]$HealthUrls[$s], [UriKind]::Absolute, [ref]$url) -or
        $url.Scheme -ne 'https' -or $url.UserInfo -or $url.AbsolutePath -notmatch '/healthz$') {
        throw "Set -HealthUrls with a direct HTTPS /healthz URL for $s."
    }
}
foreach ($s in $drift) {
    if (-not $PSCmdlet.ShouldProcess($s, 'Validate, drain and replace sss.config.json')) { continue }
    Step "Updating $s"
    Invoke-Command -ComputerName $s -ArgumentList $RemoteFolder, $AppPoolName, $reference.Raw, $HealthUrls[$s], $DrainSeconds, ([bool]$NoRestart), $BackupRetentionDays -ScriptBlock {
        param($root, $pool, $json, $healthUrl, $delay, $deferRestart, $retention)
        $ErrorActionPreference = 'Stop'
        Import-Module WebAdministration
        Add-Type -AssemblyName System.Security
        function Assert-Health($expected, $seconds) {
            $until = [DateTime]::UtcNow.AddSeconds($seconds)
            do {
                try {
                    $r = Invoke-WebRequest -Uri $healthUrl -UseBasicParsing -MaximumRedirection 0 -TimeoutSec 10
                    if ($expected -eq 'ready' -and $r.StatusCode -eq 200 -and ($r.Content | ConvertFrom-Json).status -in 'ok','degraded') { return }
                } catch {
                    if ($expected -eq 'draining' -and $_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 503) {
                        $body = $_.ErrorDetails.Message
                        if (-not $body -and $_.Exception.Response -is [Net.HttpWebResponse]) {
                            $reader = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())
                            try { $body = $reader.ReadToEnd() } finally { $reader.Dispose() }
                        }
                        if ($body -match '"status"\s*:\s*"draining"') { return }
                    }
                }
                Start-Sleep -Seconds 2
            } while ([DateTime]::UtcNow -lt $until)
            throw "Health probe did not report $expected on $healthUrl."
        }

        $exe = Join-Path $root 'Sss.Web.exe'
        $target = Join-Path $root 'sss.config.json'
        $vault = Join-Path (Split-Path -Parent $root) ((Split-Path -Leaf $root) + '.config-backups')
        if ((Test-Path -LiteralPath $vault) -and ((Get-Item -LiteralPath $vault -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The backup directory is a reparse point.'
        }
        $acl = New-Object Security.AccessControl.DirectorySecurity
        $acl.SetAccessRuleProtection($true, $false)
        $acl.SetOwner((New-Object Security.Principal.SecurityIdentifier("S-1-5-32-544")))
        foreach ($id in 'S-1-5-18','S-1-5-32-544') {
            $sid = New-Object Security.Principal.SecurityIdentifier($id)
            $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
            $acl.AddAccessRule($rule)
        }
        New-Item -ItemType Directory -Force -Path $vault | Out-Null
        Set-Acl -LiteralPath $vault -AclObject $acl
        $actual = Get-Acl -LiteralPath $vault
        if (-not $actual.AreAccessRulesProtected -or @($actual.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference.Value -notin 'S-1-5-18','S-1-5-32-544' }).Count) { throw 'Backup ACL verification failed.' }
        $token = [Guid]::NewGuid().ToString('N')
        $stage = Join-Path $vault "$token.json"
        $backup = Join-Path $vault "$token.dpapi"
        $lockPath = Join-Path $vault 'rollout.lock'
        if ((Get-Item -LiteralPath $lockPath -Force -ErrorAction SilentlyContinue).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid rollout lock.' }
        $lease = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
        $ownsFlag = $false
        $replaced = $false
        $ready = $false
        try {
            [IO.File]::WriteAllText($stage, $json, (New-Object Text.UTF8Encoding($false)))
            & $exe --rollout-check $stage *> $null
            if ($LASTEXITCODE -ne 0) { throw 'The reference or target override failed SSS validation. Check both files with Test-SssConfig.ps1 on the target.' }
            $data = & $exe --config-data-directory
            if ($LASTEXITCODE -ne 0 -or -not $data) { throw 'Cannot determine the effective SSS data directory.' }
            $flag = Join-Path $data 'drain.flag'
            Assert-Health 'ready' 15
            $drain = [IO.File]::Open($flag, 'CreateNew', 'Write', 'None')
            $ownsFlag = $true
            $drain.Dispose()
            Assert-Health 'draining' 30
            Start-Sleep -Seconds $delay
            if ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid configuration target.' }
            $before = [IO.File]::ReadAllBytes($target)
            $cipher = [Security.Cryptography.ProtectedData]::Protect($before, $null, 'LocalMachine')
            [IO.File]::WriteAllBytes($backup, $cipher)
            $check = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($backup), $null, 'LocalMachine')
            if ([Convert]::ToBase64String($check) -cne [Convert]::ToBase64String($before)) { throw 'Backup verification failed.' }
            [IO.File]::Replace($stage, $target, $null)
            $replaced = $true
            if ($deferRestart) { Write-Warning 'Node remains drained until the application pool is restarted.'; return }
            Restart-WebAppPool -Name $pool
            Assert-Health 'ready' 90
            $ready = $true
            Get-ChildItem -LiteralPath $vault -File -Filter '*.dpapi' | Where-Object {
                $_.Name -match '^[0-9a-f]{32}\.dpapi$' -and $_.LastWriteTimeUtc -lt [DateTime]::UtcNow.AddDays(-$retention)
            } | Remove-Item -Force
        } catch {
            if ($replaced) {
                if (-not $ready -and -not (Test-Path -LiteralPath $flag)) {
                    try { $failedDrain = [IO.File]::Open($flag, 'CreateNew', 'Write', 'None'); $failedDrain.Dispose() }
                    catch { Write-Warning 'Could not recreate the drain flag. Remove the node from the load balancer manually.' }
                }
                Write-Warning "Rollout stopped. Verify the node before returning it to service. Protected backup: $backup"
            }
            elseif ($ownsFlag) { Remove-Item -LiteralPath $flag -Force }
            throw
        } finally {
            Remove-Item -LiteralPath $stage -Force -ErrorAction SilentlyContinue
            $lease.Dispose()
        }
    }
    Ok "$s : rollout step completed"
}
