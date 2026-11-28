# SSS – Session Self Service

[Deutsche Version](README.de.md)

**Your users fix their own Citrix problems in seconds. Your helpdesk sees *why* a session is slow, in one click.**

SSS is a small, fast web portal for **Citrix Virtual Apps and Desktops (CVAD)**. Users sign in with their Windows account and see **only their own sessions**: how good each one is (traffic lights), what ran before (history), and a **Log off** button that works. The helpdesk gets the deep view on top: logon waterfall, performance graphs, profile analysis with advice, and control over processes. No agent, no database, no client software, one IIS application.

<p align="center">
  <img src="docs/img/overview-light.png" alt="Self-service overview with session quality traffic lights" width="49%">
  <img src="docs/img/map-light.png" alt="World map of the live sessions with search" width="49%">
</p>
<p align="center"><em>Demo data: the overview of a user and the world map of the helpdesk. <a href="docs/GALLERY.md">More pictures</a></em></p>

> **Status: stable (1.0).** Tested end to end on Citrix Virtual Apps and Desktops **2203, 2402, 2507 and 2607 (LTSR)** test sites (single Delivery Controller). **Preview**, implemented but not yet verified on a real site: [several Delivery Controllers and several web servers](docs/MULTI-SERVER.md), [Citrix Cloud](docs/CLOUD.md) and the detection of Citrix Profile Management. The interface is written in English and German; French, Spanish and Chinese are **machine-translated** (corrections welcome). Try it without Citrix: the built-in demo mode needs only the .NET SDK. What stays stable: [versioning and compatibility](docs/COMPATIBILITY.md).

## For your users: help themselves in one click

A frozen application, a slow desktop, a session left open on another machine: today that is a ticket. With SSS the user opens one page and sees what is going on.

- **All own sessions at a glance**: desktops and apps, active or disconnected, where they run, since when, from which device.
- **Session quality with traffic lights**, split into *Your device & network* (latency, bandwidth) and *Datacenter & VDA* (logon time, server load), with a plain-language tip ("High latency: check Wi-Fi, VPN or the distance to the datacenter"). Colours always come with a symbol and a word. Where the Monitor has no latency, SSS reads it **live on the VDA** (with the VDA connection set up).
- **History** of the last hour, day, week or month: what was running, how long, how good it was.
- **Log off** a frozen session, all disconnected ones, or everything, with a confirmation. There is deliberately no "disconnect" button.
- **Own sessions only**, guaranteed on the server (see Security). Filter, sort, CSV export, light and dark mode, phone friendly, keyboard and screen-reader friendly, in English, Deutsch, Français, Español and 中文.
- Optional link to StoreFront to start the desktop again.

## For your helpdesk: the diagnosis in one dialog

Members of the AD groups of the [roles](docs/ROLES.md) get a **Helpdesk** tab and an **Expert view** with everything Citrix knows, without opening Director and without a remote session.

<p align="center">
  <img src="docs/img/expert-light.png" alt="Expert view with logon waterfall and performance graphs" width="49%">
  <img src="docs/img/profile-light.png" alt="Profile analysis with findings and folder tree" width="49%">
</p>
<p align="center"><em>Logon waterfall and performance graphs; profile type, size, folder tree and findings</em></p>
<p align="center">
  <img src="docs/img/overtime-light.png" alt="Over time: latency, bandwidth, datacenter and load graphs of a session" width="49%">
</p>
<p align="center"><em>Over time: the performance graphs of a session</em></p>

- **Find a user** or list **all live sessions of the farm**; open any user's sessions and history.
- **Roles**: level 1 looks, level 2 also logs off and sends messages, level 3 also reads processes and profiles of other users; **auditor** and **admin** are separate roles. A **ticket number or reason** can be entered (and made mandatory) for every action that changes something.
- **Log off** sessions and **send a message** to a session ("please save your work, the server restarts").
- **Performance data and graphs** over time: ICA round-trip time, available bandwidth, datacenter latency, with values on hover, plus connection history and failure or disconnect reasons.
- **Logon waterfall**: where the logon time goes (brokering, HDX connection, authentication, group policies, logon scripts, profile load, shell). The slowest step is highlighted, time Citrix does not itemize is shown as such.
- **Profile analysis, read on the VDA**: local, roaming, Citrix Profile Management or **FSLogix**; container and folder size; a TreeSize-like **folder tree** and the **largest files**; folder redirection; FSLogix and UPM settings and exclusions; and **findings with advice** (container nearly full, Outlook or Teams caches, personal data in the profile, missing exclusions, leftover local profiles, ...).
- **End applications and processes** of a session through a restricted endpoint on the VDAs (off by default).
- **"Copy support info"** puts the key facts of a session into the clipboard for a ticket.
- **Insights tab**: what is conspicuous right now (slow connections and logons, machines not registered or busy), Director-style charts (key figures with trend, health gauge, heat map of the week, logon time per group, utilisation, start times, costs), a machine overview, and the last 30 days of a user at a glance ([docs/INSIGHTS.md](docs/INSIGHTS.md)). Users see their own sessions as clear cards.
- **Map tab**: all live sessions on a world map with zoom down to the single session and a live search for users, devices and cities, place names, a flight into clouds of devices and an info box on hover; the map data is bundled, nothing goes to a map service ([docs/MAP.md](docs/MAP.md)).
- **Environment tab** for admins, with charts and tables: Workspace app versions and platforms of all live sessions, sessions per location, VDA machines by state and agent version, the most started applications, plus a hint for users with an outdated client.
- **Citrix Cloud (DaaS)**: a read-only mode that reads the cloud Monitor service instead of a Delivery Controller ([docs/CLOUD.md](docs/CLOUD.md)), not yet tested against a real tenant.
- **Status page** with live health checks instead of digging through event logs; **audit trail** of every search, view, log-off, message and process action: who did what to whom, with a hash chain, an **Audit tab** for the auditor and copies to a **central place** (UNC folder, Syslog/CEF, HTTP/SIEM, SNMP).

<p align="center">
  <img src="docs/img/insights-light.png" alt="Insights tab with conspicuous findings, logon time per group and disconnected sessions" width="49%">
  <img src="docs/img/environment-light.png" alt="Environment tab with charts for platforms, locations, VDA machines and applications" width="49%">
</p>
<p align="center"><em>Insights: what is conspicuous right now; and the Environment tab</em></p>

## Why SSS

| | |
|---|---|
| **Light and fast** | ASP.NET Core running inside IIS. No database, no agent, nothing to install on clients, no cloud. Warm PowerShell workers keep the Citrix SDK loaded. Runs next to Web Studio on the same server. |
| **Secure by design** | The identity comes only from IIS Windows authentication. Every action is checked again on the server and again in the worker, so a user cannot touch a session that is not theirs. CSRF protection, strict content security policy, rate limits, **no third-party packages**. [Threat model](docs/THREAT-MODEL.md). |
| **Simple to run** | One service account (gMSA), one script: `install.ps1`. `Test-SssSetup.ps1` checks the wiring and prints the fix for every finding. Updates roll back by themselves if the new version does not answer. |
| **Ready for bigger sites** | Delivery Controllers found automatically and load balanced, several web servers behind a load balancer (health probe, draining, shared key ring) with a **server list and configuration drift check**, central audit trail, roles, Prometheus metrics, versioning policy, English and German documentation. |
| **Easy to configure** | A JSON schema for editor completion, ready-made examples, `Test-SssConfig.ps1` to check a configuration before it goes live, and a read-only view of the effective configuration with the source of each value. |

## Get started

**Try the demo (about two minutes, no Citrix needed):**

```bash
git clone https://github.com/ITCMA/SSS.git && cd SSS
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 dotnet run --project src/Sss.Web
```

Open <http://localhost:5080> and add `?shot=profile` or `?shot=processes` to the address to see the expert dialogs. Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

**Install on your Citrix site:** download the zip from the [releases](https://github.com/ITCMA/SSS/releases), start with the **[quick start](docs/QUICKSTART.md)** (what goes where, remote support needs `Register-SssShadow.ps1` on every helpdesk PC), then follow the **[set-up guide](docs/SETUP.md)**: prepare a service account, run `install.ps1`, check with `Test-SssSetup.ps1` and `Test-SssCitrix.ps1`. What the server needs is listed in the [requirements](docs/REQUIREMENTS.md).

## Security in short

- The user identity comes **only** from IIS Windows authentication, never from request parameters.
- Every log-off, message and process action is re-checked server-side against the caller's own live sessions before anything is sent to Citrix; foreign or unknown ids are rejected and audited.
- Anti-forgery token, per-user rate limits, strict CSP and security headers, no inline scripts, no `innerHTML`.
- The helpdesk is a separate set of endpoints behind an AD group; everything it does is audited.
- The **HDX tab** shows what the policies allow in a session (drives, clipboard, printing, audio, USB, graphics) and what it uses live ([docs/HDX.md](docs/HDX.md)); the helpdesk can shadow a session straight from SSS ([docs/SHADOW.md](docs/SHADOW.md)).
- Process control uses a restricted JEA endpoint with five commands and shows exactly what it can and cannot do ([docs](docs/PROCESSES.md#what-this-exposes-and-what-it-does-not)).
- Details and how to report a problem: [SECURITY.md](SECURITY.md), [threat model](docs/THREAT-MODEL.md).

## Documentation

| | |
|---|---|
| [Parallel sessions](docs/PARALLEL.md) | hint when a user's sessions overlap (shared profile) |
| [Quick start](docs/QUICKSTART.md) | what to install where, parameters, solid basic configuration |
| [Set-up guide](docs/SETUP.md) | from nothing to a working SSS: service account, installation, connection, helpdesk |
| [Requirements](docs/REQUIREMENTS.md) | software, accounts, Citrix, ports |
| [Configuration reference](docs/CONFIGURATION.md) | every option with default and meaning |
| [Permissions at a glance](docs/PERMISSIONS.md) | who needs which right, where and why |
| [Operations](docs/OPERATIONS.md) | update, health probe, status page, audit trail, troubleshooting |
| [Remote support](docs/SHADOW.md) | shadowing a session from SSS, starter on the helpdesk PC |
| [HDX tab](docs/HDX.md) | channels from the policies, live values of the VDA, Director link |
| [Applications, processes and profiles](docs/PROCESSES.md) | the JEA endpoint on the VDAs, setup, security |
| [Roles](docs/ROLES.md) | helpdesk levels, auditor, admin, optional ticket number |
| [Audit trail and central logging](docs/AUDIT.md) | who did what, destinations (UNC, Syslog/CEF, HTTP, SNMP), integrity |
| [Insights](docs/INSIGHTS.md) | what is conspicuous, delivery group comparison, user history, cards |
| [Map](docs/MAP.md) | live sessions on a world map, search, privacy |
| [Gallery](docs/GALLERY.md) | all pictures, recreated by one script |
| [Citrix Cloud](docs/CLOUD.md) | DaaS, read-only: setup, limits |
| [Environment](docs/ENVIRONMENT.md) | client versions and locations, outdated-client hint |
| [Delivery Controllers](docs/CONTROLLERS.md) | discovery, load balancing, virtual address |
| [Several controllers and servers](docs/MULTI-SERVER.md) | server list, configuration sync, draining, load balancer, Kerberos alias, Monitor over HTTPS |
| [Data sources](docs/DATA-SOURCES.md) | where the data comes from and how quality is rated |
| [Architecture](docs/ARCHITECTURE.md) | components and request flows |
| [Versioning and compatibility](docs/COMPATIBILITY.md), [Changelog](CHANGELOG.md) | what is stable, how to update |
| [Threat model](docs/THREAT-MODEL.md), [Security policy](SECURITY.md) | what SSS protects and how to report problems |
| [Contributing](CONTRIBUTING.md) | development, tests, screenshots |

## Roadmap

- [x] Citrix provider: live sessions and log-off via Broker SDK (warm Windows PowerShell 5.1 workers), history via Monitor OData
- [x] Tested on CVAD 2203, 2402, 2507 and 2607 (single Delivery Controller)
- [x] Helpdesk role (AD group): search, farm overview, log off with reason, message to a session, audit
- [x] Expert view with charts, logon waterfall, profile analysis, support info, StoreFront link, status page, setup check
- [x] End single processes of a session (JEA endpoint on the VDAs)
- [x] IIS installer with automatic rollback, release builds via GitHub Actions
- [x] Roles (helpdesk levels, auditor, admin), optional ticket number
- [x] Central audit trail with hash chain, destinations (UNC, Syslog/CEF, HTTP, SNMP) and Audit tab
- [x] Delivery Controller discovery and load balancing, server list with drift check, configuration schema and check
- [ ] Verify the preview features (several controllers and web servers, Citrix Cloud, Profile Management) and the central audit destinations on real sites
- [ ] Several Citrix sites in one view
- [ ] Polite "close" of an application (needs a helper inside the user's session)
- [ ] Stricter custom Citrix role for the service account ([how to derive it](docs/PERMISSIONS.md#narrowing-the-role-open-item-before-10))
- [x] Citrix Cloud (DaaS) backend, read-only ([description](docs/CLOUD.md)), not yet tested against a real tenant
- [ ] Citrix Cloud: log-off and messages through the DaaS REST API
- [x] Insights: timeline "what changed", health score per user and machine, machine load, application start times, cost view
- [x] Machine availability (7 days) from the Monitor failure log and connection path by day, without a database of our own
- [ ] Long-term history (weeks and months) with an optional small database (SQL) in addition to the file-only setup
- [x] 1.0

## License

[Apache License 2.0](LICENSE)

*Citrix is a trademark of Cloud Software Group, Inc. This project is independent and not affiliated with or endorsed by it.*
