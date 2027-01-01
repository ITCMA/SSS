# Configuration reference

[Deutsch](CONFIGURATION.de.md)

SSS reads `appsettings.json` (defaults, shipped with the application) and then `sss.config.json` next to it (your settings, kept by `install.ps1 -Update`). Everything lives in the section `Sss`. Write only what you change:

```json
{
  "Sss": {
    "Provider": "Citrix",
    "Citrix": { "Controllers": [ "ddc01.corp.local", "ddc02.corp.local" ] },
    "Helpdesk": { "Group": "CORP\\SSS-Helpdesk" }
  }
}
```

- Keys are case-insensitive. A key SSS does not know is ignored but reported: the **Status** tab shows it as "Configuration keys", `Test-SssSetup.ps1` warns, and the application log names it (usually a wrong nesting, for example `Sss:UseHttps` instead of `Sss:Citrix:Monitor:UseHttps`).
- Environment variables work as well, with `__` as separator: `Sss__Citrix__Workers=4`. They override the files.
- `sss.local.json` (optional, next to it) is read after `sss.config.json` and overrides it. Keep `sss.config.json` identical on all servers of a [multi-server setup](MULTI-SERVER.md#server-list-and-configuration) and put settings that belong to one server only (paths, a local bootstrap controller) here. `install.ps1 -Update` keeps both files.
- A change takes effect after the app pool is recycled (`Restart-WebAppPool SSS`).
- Values are validated at startup. A wrong value stops the application with a clear message in the Windows event log (source *IIS AspNetCore Module V2*) instead of running in an unsafe state.

## Editing and checking the configuration

SSS has no configuration GUI on purpose: a web page that writes its own configuration would give an attacker who reaches the application a way to change roles and audit settings, and it would cause drift between servers. These tools help instead:

| Tool | What it does |
|---|---|
| **Examples** in `docs\examples` | complete starting points: `sss.config.single-server.json`, `sss.config.enterprise.json` (roles, discovery, balancing, audit destinations, metrics), `sss.config.multi-server.json` (server list, shared key ring) and `sss.local.example.json` (settings of one server only). Copy one, replace the names. |
| **Schema** `docs\sss.config.schema.json` | describes every setting with type, default, allowed values and description. In Visual Studio Code add `"$schema": "<path>/sss.config.schema.json"` as the first key (the examples do) and you get completion, the description of each setting and a warning for an unknown or wrongly typed key. The file is generated from the program and checked by the tests, so it always matches the version. |
| **`Test-SssConfig.ps1`** | checks a configuration without starting SSS: the errors that would stop it, and warnings (for example no auditor group, HTTP-only Monitor, several servers without a shared key ring, unknown keys). `.\Test-SssConfig.ps1` checks what is installed, `.\Test-SssConfig.ps1 -Path .\new.json` checks a file before you copy it to a server. Exit code 0 = no errors. `install.ps1` runs the same check after every install and update. |
| **Status tab, "Effective configuration"** (Admin) | every setting SSS runs with, and where the value comes from: `sss.config.json`, `sss.local.json`, an environment variable or the default. Editor for selected settings, secrets masked. The quickest way to see why one server behaves differently from another. |

`install.ps1 -Interactive` also asks for the auditor and admin groups, a central audit folder and controller discovery and writes them into the first `sss.config.json` (the same as `-AuditorGroup`, `-AdminGroup`, `-AuditShare`, `-Discovery`).

## General

| Key | Default | Meaning |
|---|---|---|
| `Provider` | `Mock` | `Citrix` for a real site. `Mock` serves demo data and shows a banner. |
| `RefreshSeconds` | `30` | Automatic refresh interval of the web interface. |
| `StoreFrontUrl` | `""` | Optional absolute `http(s)` address; the interface then shows an "Open StoreFront" link (to start or reconnect sessions). |
| `Shadow:Enabled` | `true` | The **Remote support** button for the helpdesk: SSS checks rights, reason and ownership, audits (`shadow`) and hands the link to the starter on the helpdesk PC, which runs `mstsc /shadow`. It appears only when `Citrix:Processes:Enabled` is on too (the Windows session id is read on the VDA). See [SHADOW.md](SHADOW.md). |
| `Shadow:AllowLevel1`, `AllowLevel2`, `AllowLevel3` | `true` | Which helpdesk level may use it; set one to `false` to switch it off for that level. |
| `Shadow:Control` | `true` | `true`: the helpdesk may take over mouse and keyboard (the user is always asked first); `false`: view only. |
| `Overlap:Enabled` | `true` | The hint for **parallel sessions** of one user (tip card in the user's view and in the helpdesk view, list in Insights). See [PARALLEL.md](PARALLEL.md). |
| `Overlap:Days` | `7` | How many days back sessions are compared (1 to 30). |
| `Overlap:MinMinutes` | `0` | Overlaps shorter than this are ignored; `0` shows every overlap. |
| `Overlap:SameDeliveryGroupOnly` | `false` | `true`: only sessions of the same delivery group count; `false`: others are shown too, worded as a note. |
| `Overlap:IgnoreDeliveryGroups` | `[]` | Delivery groups where parallel use is harmless; overlaps involving one of them are ignored. |
| `PathBase` | none | Application path for local runs behind a prefix. Behind IIS the ASP.NET Core Module sets it; leave it empty. |

## Authentication (`Sss:Auth`)

| Key | Default | Meaning |
|---|---|---|
| `Mode` | `Iis` | `Iis` = the Windows authentication of IIS identifies the user (production). `Dev` = fixed demo user, only accepted when `ASPNETCORE_ENVIRONMENT=Development`. |
| `DevUserName`, `DevUserSid`, `DevIsHelpdesk`, `DevRoles` | demo values | Development mode only. `DevRoles` is a list such as `"L2,Auditor"` (`L1`, `L2`, `L3`, `Auditor`, `Admin`). |

## Helpdesk (`Sss:Helpdesk`)

| Key | Default | Meaning |
|---|---|---|
| `Group` | `""` | AD group (`DOMAIN\Group`) whose members have all helpdesk rights (level 3: find users, see and log off their sessions, send messages, processes, profile, expert view, status). Kept for existing installations; finer levels are in `Sss:Roles`. Resolved to a SID at startup; if it cannot be resolved the group grants nothing. |
| `ReasonRequired` | `false` | When `true`, require a ticket number or reason (any text, not checked) for every helpdesk log-off, message, process list, profile, process termination and report closure; it is written to the audit trail. See [Roles](ROLES.md#ticket-number-or-reason-optional-can-be-made-mandatory). |
| `BulkAlertThreshold` | `5` | A helpdesk request that logs off this many sessions or more also writes the event `alert:bulk-logoff`. 0 = off. |
| `MaxSessions` | `1000` | Upper limit of the farm-wide session overview. |
| `MessageTitle` | `IT Helpdesk` | Title of messages sent to a session. |

## Roles (`Sss:Roles`)

AD groups (`DOMAIN\Group`) for `Level1Group`, `Level2Group`, `Level3Group`, `AuditorGroup` and `AdminGroup`; all empty by default. What each role may do: [Roles](ROLES.md).

## Citrix (`Sss:Citrix`)

| Key | Default | Meaning |
|---|---|---|
| `Controllers` | `[]` | Delivery Controller host names, tried in order (failover). Required for `Provider = Citrix` (or set `Discovery:Bootstrap`). Letters, digits, `.`, `_`, `-` only. |
| `Discovery` | off | Finds all controllers of the site from one of them: `Enabled`, `Bootstrap`, `RefreshMinutes` (15), `AllowedSuffixes`, `IncludeInactive`. See [Controllers](CONTROLLERS.md#discovery). |
| `Balancing` | `Failover` | `Strategy` (`Failover`, `RoundRobin`, `LeastLatency`), `Preferred` (controllers or zones), `FailureThreshold` (3), `OpenSeconds` (30). See [Controllers](CONTROLLERS.md#spreading-the-requests). |
| `Workers` | `2` | Warm PowerShell workers (1-16). Each holds the loaded Citrix snap-in (about 60-100 MB). |
| `RequestTimeoutSeconds` | `20` | Time limit of one Broker or Monitor request. |
| `PowerShellPath` | `powershell.exe` | Windows PowerShell 5.1 host with the Citrix snap-ins. |
| `WorkerScript` | next to the app | Path of `sss-broker-worker.ps1`. Only change for tests. |
| `SnapinOverride` | none | Test hook (fake cmdlets). Refused outside the Development environment. |

### Monitor (`Sss:Citrix:Monitor`)

History, quality data and the expert view come from the Monitor OData service (the data source of Director).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | `false` = live sessions and log-off only, no history, no quality, no expert view. |
| `UseHttps` | `true` | Scheme of the derived addresses. Set `false` when the Monitor service answers on `http://` only (see [Monitor over HTTPS](MULTI-SERVER.md#monitor-over-https)). |
| `BaseUrl` | derived | One explicit address, e.g. `https://ddc01.corp.local/Citrix/Monitor/OData/v4/Data/`. Overrides the derived address. |
| `BaseUrls` | derived | One address per controller, tried in order. Default: `{scheme}://{controller}/Citrix/Monitor/OData/v4/Data/` for every entry of `Controllers`. |
| `MetricsDateField` | `CollectedDate` | `SessionMetrics` property that picks the newest sample. |
| `IcaRttField` | `IcaRttMS` | Property with the ICA round-trip time in ms. |
| `BandwidthField` | `OutputBandwidthAvailable` | Property with the bandwidth towards the client (bit/s on CVAD 2507). |
| `BandwidthDivisor` | `1000` | Converts the bandwidth field to kbit/s. |
| `MaxPages` | `5` | Upper limit of OData pages followed per query. |

The field names are verified on CVAD 2203, 2402, 2507 and 2607 with `Test-SssCitrix.ps1`. Field names must be plain identifiers (they end up in a query).

### Processes (`Sss:Citrix:Processes`)

Listing and ending the applications and processes of a session, and reading the profile type and size. Off by default. Needs the JEA endpoint on the VDAs; see [Ending applications and processes](PROCESSES.md).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns the feature on (the "Processes" button appears in the expert view). |
| `Configuration` | `SSS.Processes` | Name of the JEA session configuration on the VDAs (`Install-SssJea.ps1 -ConfigurationName`). |
| `Audience` | `All` | `All` = users for their own sessions and the helpdesk; `Helpdesk` = helpdesk only. |
| `TimeoutSeconds` | `60` | Time limit of a process request (connecting to the VDA is slower than a Broker call). |
| `ProfileInfo` | `true` | Shows profile type and size in the expert view (button "Check profile type and size"). Uses the same JEA endpoint, so it needs `Enabled = true`. |
| `ProfileScanSeconds` | `20` | Time limit of the profile folder scan on the VDA; `0` = type only, no size. |
| `LiveMetrics` | `true` | Reads latency and bandwidth of an active session live on its VDA and shows them where the Citrix Monitor has no value. Uses the same JEA endpoint, so it needs `Enabled = true`. |
| `LiveSeconds` | `15` | Seconds between two live measurements of the same session (10 to 300). Within this time everybody gets the same reading. |

## Quality thresholds (`Sss:Quality`)

Traffic lights in the session list. Values at or above *Warn* turn yellow, at or above *Crit* red (bandwidth: at or below).

| Key | Default | Meaning |
|---|---|---|
| `RttWarnMs` / `RttCritMs` | `80` / `150` | ICA round-trip time, "Your device & network". |
| `BandwidthWarnKbps` / `BandwidthCritKbps` | `1500` / `400` | Available bandwidth (lower is worse). |
| `LogonWarnSeconds` / `LogonCritSeconds` | `45` / `90` | Logon duration, "Data center & VDA". |
| `LoadWarn` / `LoadCrit` | `7000` / `9000` | Machine load index (0-10000). |

## Rate limits (`Sss:RateLimit`)

Per user (per IP when no user is known), per server.

| Key | Default | Meaning |
|---|---|---|
| `LogoffRequestsPerMinute` | `10` | Log-off and end-process requests. |
| `ReadRequestsPerMinute` | `120` | Listing sessions, details, process lists, CSV export. |
| `HelpdeskRequestsPerMinute` | `60` | All helpdesk calls per helpdesk user. |

## Audit (`Sss:Audit`)

| Key | Default | Meaning |
|---|---|---|
| `Directory` | `logs` | Folder of the audit trail; relative paths are based on the application folder. The app pool identity needs *modify* on it. |
| `PerServerFiles` | `false` | `true` = `audit-YYYYMMDD-SERVER.jsonl`, so several servers can write into one shared folder. |
| `OpsStream` | `true` | Warnings and errors of SSS itself go into a second stream `ops-YYYYMMDD.jsonl` and through the same destinations. |
| `RetentionDays` | `0` | Delete local files older than this once every destination has passed them. 0 = keep. |
| `Sinks` | none | Central destinations: `Unc`, `Syslog`, `Http`, `Snmp` (each a list). Every destination has `Enabled`, `Name`, `Streams`, `Include`, `OnlyProblems`, `BatchSize` and its own keys. All of it is described in [Audit trail and central logging](AUDIT.md#destinations). |

Format and fields: [Audit trail](AUDIT.md#the-record).

## Data protection (`Sss:Privacy`)

By default the helpdesk sees everything. Each option makes it stricter; which ones you need, decide with your data protection officer and, where there is one, the works council.

| Key | Default | Meaning |
|---|---|---|
| `UserNamesInInsights` | `true` | User names in Insights: findings, crashes, failures, disconnected and parallel sessions, machine page, trend. `false` = "••• 1" instead of the name, without a button to the user and without device names. |
| `UserNamesOnMap` | `true` | User and device names on the map. `false` = "••• 1" instead. |
| `UserNamesInTrend` | `true` | Keep daily figures per user (logons, logon time, failures, crashes) and show who has problems again and again. `false` = nothing is kept about users, and what was kept is deleted. |
| `TrendUserDays` | `90` | The daily figures of users are deleted after this many days (7 to 400). |
| `TrendMinPeople` | `1` | The trend keeps a machine or delivery group on its own only when at least this many people used it on a day (1 to 100). `1` = all. With `3`, a personal PC does not show when its owner worked. |

```json
"Sss": {
  "Privacy": {
    "UserNamesInInsights": true,
    "UserNamesOnMap": true,
    "UserNamesInTrend": true,
    "TrendUserDays": 90,
    "TrendMinPeople": 1
  }
}
```

With `UserNamesInInsights: false`, Insights omits audit events from the timeline. Auditors can still read the originals in the audit trail.

SSS checks report and trend retention on startup and hourly while running, even if the feature is disabled or the Monitor is unavailable. **Status** shows the cleanup time in UTC or an error on the responsible server. Demo trends are generated in memory.

Changes apply after a restart of the app pool. Stricter settings also remove what the trend has kept, at the next cleanup; relaxed ones read it back as far as the Monitor still has it. The session list, the helpdesk search, a user's page, problem reports and the audit trail always work with names. Related: `Sss:Environment:LocationHistoryDays` (how far back places go, `0` = live only), `Sss:Audit:RetentionDays`, `Sss:Reports:RetentionDays`, `Sss:Trend:RetentionDays`.

## Data folder (`Sss:DataDirectory`)

Default `data` next to the application. Holds what SSS keeps between restarts: the forwarding positions of the audit destinations, the cached controller list, the drain flag and the daily figures of the trend. The app pool identity needs *modify* on it (`install.ps1` sets it). Kept on updates.

## SSS servers (`Sss:Instances`)

| Key | Default | Meaning |
|---|---|---|
| `Directory` | `""` | Shared folder every SSS server can write; each server reports there and reads the others. Empty = single server. |
| `Expected` | `[]` | Computer names of all SSS servers. A listed server that does not report is `missing`, a reporting one that is not listed `unexpected`. |
| `HeartbeatSeconds` | `60` | How often a server reports. |
| `StaleSeconds` | `180` | A server that has not reported for this long counts as not running. |

See [Server list and configuration](MULTI-SERVER.md#server-list-and-configuration).

## Environment (`Sss:Environment`)

| Key | Default | Meaning |
|---|---|---|
| `Locations` | `[]` | Your sites: a list of `{ "Name": "...", "Networks": [ "10.20.0.0/16", ... ] }`. The Environment tab counts sessions per location; the most specific network wins. Three more keys put a network on the [map](MAP.md): `Country` (English name or two-letter code), `City`, and `Kind` (`Office`, `Home`, `Vpn` or `Other`), shown with the last places of a user. |
| `Locations[].Latitude`, `Locations[].Longitude` | – | Optional site coordinates as a pair of numbers in decimal degrees (−90 to 90, −180 to 180). |
| `OfflineGeoIp` | `false` | Local IP estimates from `geo/city.mmdb` in the data directory. [Installation and limitations](MAP.md). |
| `PreferOfflineGeoIp` | `false` | With `OfflineGeoIp` enabled, prefer a successful public client IP lookup over the Citrix location. |
| `LocationHistoryDays` | `30` | How many days back the map and the last places of a user go (0 to 30). 0 = live sessions only. This shows where people were: agree on it with your data protection officer. |
| `MinClientVersion` | `{}` | Oldest acceptable Workspace app version per platform (`"*"` = every other platform). Older clients are marked in the Environment tab and their users get a hint. Empty = no check. |
| `HintOutdatedClient` | `true` | Show the user the hint when the own Workspace app is below the minimum. |

Details and privacy notes: [Environment](ENVIRONMENT.md). The field names of the client version and platform in the Monitor are `Sss:Citrix:Monitor:ClientVersionField` and `ClientPlatformField`.

## Alerts (`Sss:Alerts`)

Description and examples for this and the next two sections: [Alerts and problem reports](NOTIFICATIONS.md).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Watch the site and report problems to the destinations of `Sss:Notify`. |
| `CheckSeconds` | `120` | Seconds between two checks (60 to 3600). |
| `ConfirmMinutes` | `5` | A problem is reported when it has lasted this long, and as solved when it has been gone as long. 0 = at once. |
| `Kinds` | `[]` | `Registration`, `Logon`, `Load`, `Failures`, `Citrix`. Empty = all. |
| `MinLogons` | `5` | Slow logons count only from this many logons of a delivery group in the last hour. |
| `FailuresPerHour` | `10` | Connection failures within an hour from which they are reported. 0 = never. |

## Destinations of messages (`Sss:Notify`)

| Key | Default | Meaning |
|---|---|---|
| `Language` | `en` | Language of the messages: `en` or `de`. |
| `Webhooks` | `[]` | List of `Name`, `Url` (secret, best in `sss.local.json`), `Format` (`Teams` = adaptive card for a Teams workflow, `Text` = `{"text": "..."}` for Slack, Mattermost and others) and `Topics` (`Alerts`, `Reports`; empty = both). |
| `Mail:Host`, `Mail:Port` | `""`, `25` | Mail server. Empty = no e-mail. |
| `Mail:StartTls` | `true` | Encrypt with STARTTLS. Port 465 is not supported. |
| `Mail:From`, `Mail:To` | `""`, `[]` | Sender and list of recipients. |
| `Mail:UserName`, `Mail:PasswordFile` | `""` | Login, if the mail server asks for one. The password is read from the file. |
| `Mail:Topics` | `[]` | `Alerts`, `Reports`; empty = both. |

## Overall view and trend (`Sss:Trend`)

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | Collect a few figures per day and show "Overall view and trend" in Insights. |
| `RetentionDays` | `400` | The daily figures are deleted after this many days (30 to 1100). |
| `FailuresWarn` | `5` | From this many connection failures per 100 logons the trend calls for attention (0.5 to 100, `0` = no limit). Only failures after which the user did not get in within 15 minutes count. |

The figures are in the folder `trend` of the data folder, with several servers in that of `Sss:Instances:Directory`, where one server writes them. What is kept about single people: [data protection](#data-protection-sssprivacy). Details: [Insights](INSIGHTS.md#overall-view-and-trend).

## Problem reports (`Sss:Reports`)

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Users see the button *Report a problem*. |
| `Directory` | `""` | Folder of the reports. Empty = `reports` in the data folder. Several servers need a shared folder. |
| `RetentionDays` | `14` | Reports are deleted after this many days (1 to 365). |
| `MaxPerUserPerDay` | `10` | Reports one user can send within 24 hours. |

## Metrics (`Sss:Metrics`)

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Serves `GET /metrics` (Prometheus text format, no personal data). IIS must allow anonymous access to the path (`install.ps1 -MetricsEndpoint`). |
| `AllowedIps` | `[]` | Addresses or networks (`10.0.5.0/24`) that may read it. The server itself is always allowed. |

## Health probe (`Sss:Health`)

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | Serves `GET /healthz` for load balancers. IIS must allow anonymous access to that one path (`install.ps1 -HealthEndpoint`). Details: [Operations](OPERATIONS.md#health-probe-for-load-balancers). |

## Several servers (`Sss:DataProtection`)

| Key | Default | Meaning |
|---|---|---|
| `KeyDirectory` | `""` | Shared folder for the key ring, so CSRF tokens issued by one server are accepted by the others. Empty = keys stay on the server. |
| `ProtectToSid` | `""` | Optional SID (for example of the gMSA) the keys are encrypted for with DPAPI-NG. Windows only. Without a `KeyDirectory`, the keys are kept in `data\keys` and encrypted with DPAPI (machine scope) automatically. |

More on multi-server setups: [Several controllers and servers](MULTI-SERVER.md).

## Logging

Standard ASP.NET Core logging, configured in `appsettings.json` under `Logging`. The default level is `Warning`; unknown configuration keys, HTTP-only Monitor access and worker problems are logged there. In IIS the output goes to the Windows event log only for startup failures (the ASP.NET Core Module); enable `stdoutLogEnabled` in `web.config` temporarily if you need the full console output.

The Monitor HTTP startup warning remains in standard application logging, Status and configuration checks. It no longer enters the ops stream displayed in Audit or its forwarding destinations. Existing entries are retained.

## Edit configuration in the portal

1. Set `Sss:Roles:AdminGroup` on the server and recycle IIS. Sign in as a member and open **Status → Effective configuration → Edit configuration**. The expert table shows settings loaded by the current process and their sources.
2. Open a group such as **Sites and networks**. Edit a value or choose **Add row** or **Delete row** for lists such as controllers, networks and sites. **Remove setting from file** drops that option from its target, allowing the next source or default to take effect. **Default** puts the built-in value in the draft. Manage credentials, access groups, webhook addresses, environment-managed values and lists merged from several sources on the server.
3. Edit one target file at a time. Saving reformats JSON and removes comments. Validate, review the draft, and save with a reason when required. Use **Activate** to restart. For external changes, validate the files in the portal and recycle the IIS application pool manually. Repair invalid files on the server first.
4. The JSON export contains edited options only. A `null` marker denotes a setting to remove manually. Back up the target file, merge the changes, run `Test-SssConfig.ps1` and recycle the app pool. Keep the rest of the target file intact.

Back up the configuration and keys separately before running `.\install.ps1 -Update -ConfigEditor` with your IIS parameters as administrator. This gives the pool identity modify access to the **entire existing** `sss.config.json` and `sss.local.json` files. Create an absent local file as administrator first if you need it. The installer protects `<DataDirectory>\config-editor` for administrators, SYSTEM and the pool identity. A custom data directory on another drive also gets a protected `<install folder>.editor-stage` beside the application for same-volume replacement. The portal shows individual file, backup, key and audit readiness.

**Configuration history** shows the time, actor, operation ID and changed fields. Compare a version with the current file or another version of that file. Restore updates the recorded fields. When the current file still matches the immediately following revision, SSS can restore the original bytes. `Sss:ConfigHistoryLimit` caps protected versions (default 10, 1–50). `Sss:ConfigBackupRetentionDays` controls retention (default 30 days, 1–365). The prior version matching the current revision remains available until superseded. Backups are protected by ASP.NET Data Protection. Protect the key store and keep a separate backup for startup failures. Keep credentials out of audit reasons.

### Managed configuration and online release checks

For optional managed mode, set `Sss:ManagedConfigEditor` to `true` in the administrator-managed configuration. Run `.\install.ps1 -Update -ManagedConfigEditor` on an existing IIS installation. The installer protects `<DataDirectory>\config` and `<DataDirectory>\config-editor-managed` and reduces the pool's direct permissions on the existing primary and local configuration files to read access. Use the security view to check effective access if additional group or inherited permissions apply. The configured admin group is still required.

`<DataDirectory>\config\sss.managed.json` takes precedence for explicitly permitted operational scalars, including refresh, helpdesk display limits, quality thresholds, the client hint and selected overlap settings. Keep roles, credentials, controllers, network lists, privacy, audit and online options in administrator-managed configuration. Startup and rollout validation reject invalid managed content. Back up the file independently and correct invalid content as an administrator with IIS stopped. Existing legacy history remains in its original backup directory. Managed mode has separate history, and its settings apply per farm node.

`Sss:OnlineReleaseCheck` defaults to `false`. If enabled, an administrator can use **Status → Diagnostics and updates** to check the latest stable GitHub release on demand. The server requires outbound HTTPS to `api.github.com`. Local release notes and SHA-256 verification remain available offline.
