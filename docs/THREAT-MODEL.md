# Threat model

[Deutsch](THREAT-MODEL.de.md)

What SSS protects, who could attack it, how, and what stops them. It is written from the code and the documented setup and was reviewed again before 1.0.0; it is not an external audit. Report problems privately, see [SECURITY.md](../SECURITY.md).

## What is worth protecting

| Asset | Why |
|---|---|
| Other users' sessions | a user must never see, log off, message or end processes in a session that is not theirs |
| The service account of the app pool | it holds Citrix rights (read sessions, log off, send messages, read Monitor data) and, with process control, a path to the VDAs |
| Session and profile data | names, client addresses, machine names, process names and paths, folder names and sizes: personal data in the sense of data protection law |
| Audit trail | evidence of who did what |
| Availability | helpdesk and users rely on it during incidents |

## Who could attack

1. **A signed-in user** who wants other users' data or actions.
2. **A malicious or curious helpdesk member** who abuses helpdesk rights.
3. **A remote attacker** without an account, over the network.
4. **A web page the user visits** (cross-site attacks against the signed-in browser).
5. **An attacker who controls a VDA or a server** in the environment and tries to reach SSS or the service account.
6. **Someone who steals the service account** (password or ticket).

## Trust boundaries

```
Browser ──HTTPS+Windows auth──> IIS ──in-process──> SSS ──PowerShell worker──> Delivery Controller (Broker SDK)
                                                        ├──HTTP(S)+Windows auth──> Monitor OData
                                                        └──WinRM (JEA, optional)──> VDA
Browser of the helpdesk ──sss-shadow:// link──> starter on the helpdesk PC ──mstsc /shadow──> VDA
```

Identity always comes from IIS Windows authentication. SSS never takes a user or SID from a request for the user's own views. The helpdesk passes a target SID, which is accepted only for members of the helpdesk group and only if the session really belongs to that SID.

## Threats and mitigations

| Threat | Mitigation | Left over |
|---|---|---|
| A user reads or changes someone else's sessions by guessing ids | identity from IIS; every action re-checks that the session belongs to the caller (web layer **and** PowerShell worker, independently); foreign ids answer "not found" or are rejected and audited | none known |
| Helpdesk abuse | [roles](ROLES.md): level 1 only looks, level 2 may log off and send messages, level 3 may read processes and profiles; the audit trail and the status pages are separate roles; a ticket number or reason is mandatory for every action that changes something; every search, view, message, log-off and process action is audited with actor, role, target and time | a helpdesk member legitimately sees the sessions their level allows: keep the groups small, review the trail |
| Injection into Citrix queries or PowerShell | every value that reaches a cmdlet or an OData query is validated against a strict pattern (SIDs, numeric ids, GUIDs, host names); field names from configuration must be plain identifiers; no free text reaches a command line | none known |
| Cross-site request forgery | anti-forgery token in a header plus `SameSite=Strict`, `HttpOnly`, `Secure` cookie on every state-changing request; the API refuses every request a browser marks as started by another site (`Sec-Fetch-Site`), so a foreign page cannot cause audited reads either | none known over HTTPS |
| Cross-site scripting | the interface writes text only with `textContent`; strict Content-Security-Policy (no inline scripts or styles, no external sources); no third-party libraries | none known |
| Clickjacking, sniffing, referrer leaks | `frame-ancestors 'none'` (plus `X-Frame-Options: DENY` in `web.config` for old browsers), `X-Content-Type-Options`, no referrer, same-origin policies, HSTS | none |
| Denial of service by a user | rate limits per user (log-off, read, helpdesk), bounded worker pool, bounded response sizes | a determined attacker with many accounts can still load the controller |
| Leaking details in errors | the browser gets only status codes (503 for Citrix side, 500 for bugs); details go to the server log | log files contain details: protect them |
| Anonymous access | Windows authentication on, anonymous off for the whole application. The only exceptions, each opened on request: `GET /healthz`, which returns `ok`, `degraded` or `unavailable` and nothing else, and `GET /metrics` (counters, answered only to the addresses in `Sss:Metrics:AllowedIps`). Both are rate limited per caller address | none |
| Monitor traffic on the wire | Windows authentication (signed, not plaintext credentials); HTTPS where the controller supports it | with `UseHttps = false` the data itself is not encrypted: keep it inside the management network |
| Stolen service account | gMSA recommended (long random password, rotated by AD); account holds only the Citrix role you give it and the JEA rights | with *Help Desk Administrator* the role is broader than SSS needs ([custom role](PERMISSIONS.md)); with process control an attacker can end any user's processes on VDAs that run the endpoint, and read process and folder names (not file contents, no code execution) |
| A VDA attacks SSS | SSS only calls out to the VDA and runs the commands of the endpoint through the PowerShell API: nothing the VDA sends is turned into code on the SSS server (no implicit remoting); answers are read as data and limited by the endpoint | a compromised VDA can feed false process, profile and HDX data to the interface |
| A user of a multi-user VDA prepares folders to get code into the endpoint | `Install-SssJea.ps1` builds the endpoint below `C:\Program Files` only; it takes over `C:\ProgramData\SSS` and the transcript folder (owner administrators, access for administrators and the system) and refuses a link there | run the current script again on VDAs set up with an older version |
| A user manipulates their profile while it is analysed | the scan runs only on request, does not follow links, looks again right before reading a folder and returns names and sizes, never contents | a race in the milliseconds between that look and the reading could show a user names and sizes of another folder |
| HDX data shows too much | read on demand and audited; only the own sessions of the target; printers and client drives by session; devices of a VDA with several sessions are withheld; users get no policy names and no technical notes | drive letters and paths from the user's registry belong to the user, not to one session |
| Live measurement loads VDAs and Citrix workers or fills the audit trail | only active sessions of the target, checked before every read; one reading per session and interval for all viewers; at least one worker stays free; failures are remembered for a minute; measuring stops with the window and pauses after 15 minutes; can be switched off | the first reading per viewer and ten minutes is audited, not every one |
| Remote support (shadowing) is abused | only roles whose level is allowed, only a live session of the chosen user, reason and audit entry; Windows decides who may shadow and the user must agree; the starter accepts only host name and numbers and by default only hosts of the PC's domain | every level is allowed by default, including level 1: narrow it with `Sss:Shadow:AllowLevel1` if level 1 shall only look; with `-AllowAnyHost` any web page can point the starter at any computer, which would receive a sign-in attempt |
| Local users of the SSS server read the audit trail or keys | the installer removes the read access of ordinary users from the configuration, `logs` and `data`, and keeps the configuration out of the backup of the previous version | installations changed by hand: check the permissions |
| Overviews that name many users (Insights, map, machine view) | helpdesk roles only; opening them is recorded (once in five minutes per view) | counts and pictures stay visible while the page is open |
| Daily figures of the trend could show when somebody worked | helpdesk roles only; users deleted after 90 days (`Sss:Privacy:TrendUserDays`); `UserNamesInTrend` switches them off and deletes them, `TrendMinPeople` leaves out personal PCs | on by default: helpdesk members and whoever can read the data folder see it. Decide with the works council whether that fits |
| Periods of the map and last places show where people were | helpdesk roles only; every look at a user's places is audited; nothing is stored by SSS; `LocationHistoryDays` limits or switches off the history | helpdesk members can see travel and home office days: decide with the works council whether that is wanted |
| Problem reports are abused or leak data | off by default; data comes only from the caller's own sessions; 3 per minute and 10 per day; text is limited to 500 characters, shown as text and escaped in chat cards; files are deleted after the retention time | what a user writes goes to the chat or mail system you configured |
| Webhook addresses and mail passwords | the address is shortened wherever it is shown or logged; redirects are not followed; mail uses STARTTLS and reads the password from a file; errors name only the host | whoever can read the configuration can post to the channel: keep the address in `sss.local.json` |
| Tampering with the audit trail | append-only from the application; every line is chained to the previous one by a hash, so a changed, removed or inserted line in the middle of a file is detected ([integrity check](AUDIT.md#integrity)); a copy goes to central destinations (UNC with append-only rights, SIEM) that the web server cannot change; delivery waits in the local file while a destination is down; in the Audit tab a copy elsewhere cannot replace a local record | an administrator on the server can delete the last lines or a whole file before it was forwarded, and the chain has no secret key, so such a person can also rewrite it; whoever may write to the shared folder can add records there: use a destination the server and others cannot modify |
| Credentials for audit destinations | the HTTP token is read from a file, not from the configuration, and can be rotated without a restart; webhook addresses are shown and logged without path and query; redirects are not followed; syslog over TLS and HTTPS check the server certificate | SNMP v2c sends its community in clear text: management network only; headers and keys written into the configuration are readable by whoever can read that file |
| A manipulated controller list | discovered names are accepted only inside the allowed domain suffixes and only as plain host names; an empty answer never replaces the list | an attacker who controls the Broker of the site could still list a controller inside the domain |
| Unauthorised reading of metrics | off by default; answered only to listed addresses; contains no personal data | a listed address is trusted |
| Vulnerable dependencies | no third-party packages in the web application; build actions pinned to commit hashes; Dependabot; CodeQL | .NET itself and Windows: patch them |
| Supply chain of releases | releases are built by a pinned GitHub Actions workflow from a tag; each zip has a SHA-256 file | the checksum comes from the same place as the zip: compare it over a second path if the stakes are high |
| Reason and user in web server logs | reasons and the chosen user's SID are part of the address of some helpdesk requests | they appear in the IIS logs: treat those like the audit trail |
| Metrics behind a proxy | the caller address decides | behind a reverse proxy on the same server every caller looks local: keep `/metrics` off or protect it at the proxy |

## Privacy

SSS shows users only their own data and helpdesk members the data of the users they look at. It stores nothing except the audit trail, the configuration and, when switched on, problem reports until their retention time ends; there is no database and no telemetry. The audit trail contains user names, SIDs, client addresses, search text, helpdesk tickets or reasons and message texts. Define a retention period and who may read it. The expert view, the profile analysis and the HDX tab show machine names, process names and paths, folder names, drive paths and printers; the map and the environment tab show where devices are (from Citrix location data and the networks you named); the hint about parallel sessions and the Insights list show when somebody worked. These can reveal what, where and when a person works: decide which groups may see them and involve your works council or data protection officer where required.

## Out of scope

Protecting the Citrix site itself, the domain, Windows on the SSS server and VDAs, and the browser of the user. SSS relies on them.
