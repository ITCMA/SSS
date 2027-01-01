# Changelog

All notable changes to SSS. The project follows [Semantic Versioning](docs/COMPATIBILITY.md); versions below 1.0.0 could change configuration keys between minor versions, and every such change is listed here.

## 1.0.7 - 2027-01-02

- SEC03–04. Added optional managed configuration with a startup allowlist, plus a security view for configuration access, backup ACLs and recent local audit-chain checks.
- SEC05–07. Added weekly NuGet and published runtime monitoring, narrowed the support export to an explicit data set and prepared Authenticode signing for Windows distributions.
- PROD05 and PROD07. Added dashboard counts for controller availability and pending report delivery, cleanup results and separate latency statistics for regular Broker and Monitor requests.
- PROD08. Added an opt-in, on-demand stable release check in the portal. Installation continues through the Windows installer.

## 1.0.6 - 2027-01-01

### Fixed

- Installed release notes are embedded in the application and available from the Status page after IIS installation.
- F10. IIS updates require a verified backup. Copy, configuration and smoke-test failures trigger rollback. The previous installation is reported as restored only after its smoke test passes.
- F11, SEC02. Configuration edits and report closes check local audit availability before writing. Audit intent and outcome share an operation ID. The portal reports a completed write even if the outcome entry fails. Text and list values are masked in audit details.
- F12–F14, SEC01. Farm comparisons preserve value case and JSON types. Rollout stages and validates the reference with the target overrides, verifies the health probe using the effective data directory and keeps protected, encrypted backups with configurable retention.
- F15–F16. The editor reports file, backup, key and audit readiness. It distinguishes pending portal changes from external edits and invalid configuration.
- F17. Reports keep delivery outcomes for successful, retrying, removed and cancelled destinations. Removed recipients are never replaced with new ones on existing reports.

### Added

- PROD01–02. A dedicated configuration editor with grouped controls, source and default values, row add and delete actions, and protected history with comparison and restore.
- PROD03–04. Local IP and site diagnostics, map coverage statistics and an optional offline City MMDB import with server validation and a previous database backup.
- PROD05–07. Status summary and Citrix probe timing, plus a previewable local diagnostics export containing aggregated, allowlisted values.
- PROD08. Installed release notes and local SHA-256 verification against an administrator-supplied digest. IIS updates still run through the installer.

## 1.0.5 - 2026-12-25

Includes the fixes from the internal 1.0.4 builds. Upgrade directly from 1.0.3. Update all servers sharing a reports folder together. Existing reports remain readable and are not resent. No configuration change is required. See [upgrade and rollback](docs/OPERATIONS.md).

### Security
- Configuration writes use an explicit field list, a cross-process file lock, revision checks and protected backups. The editor rejects redirected configuration files. A failed replacement retains the preceding backup.

### Fixed
- Setup distinguishes Reports and Trend retention checks.
- The Monitor HTTP startup warning no longer enters the ops stream shown in Audit or its forwarding destinations. Standard application logs, Status and setup checks retain the warning.
- The map no longer scatters points or pins unknown cities to a country centre. Ambiguous names stay unresolved. Private home subnets behind gateways no longer identify offices. VPN networks do not identify physical locations.

- F01. Masked Insights omit audit events even for helpdesk members with the Auditor role. The audit view still shows the original entries.
- F02–F03. Report and trend retention run at startup and hourly, independently of user activity and Monitor collection. Status shows cleanup results.
- F04 and F09. Helpdesk shows the full open count, pages through all reports, sorts by age or category and finds reports by the number given to the user. Open reports aged 24 hours or more are marked.
- F05. Web workers coordinate report limits, closing and delivery through shared file locks and unique temporary files.
- F06. Reports keep pending notification destinations across restarts. The worker retries failed destinations and the helpdesk sees pending delivery.
- F07. Closing a report now respects `Sss:Helpdesk:ReasonRequired` and records the reason in the audit trail.
- F08. Invalid session list entries and empty selections return HTTP 400 for helpdesk messages and selected logoffs.

### Added
- CI and release checks cover offline map and editor JavaScript. Windows packages carry runtime licences and third-party notices.
- MMDB startup status, database type, UTC build time and per-process hit and lookup counters. Setup checks distinguish role groups from the legacy helpdesk group.
- Offline GeoNames cities500 index with 237,976 places, zoom-dependent clusters, per-row sources, precision and administrator diagnostics.
- Optional site latitude and longitude for live sessions and history. Optional local City MMDB lookup with configurable priority and browser-side file preparation for isolated networks. No online lookups.
- The configuration editor (CFG01–12) adds schema-guided editing for existing administrators, validation, change preview, optional single-file saves with revision checks, protected rollback, audit and controlled restart. Enable writes with `install.ps1 -ConfigEditor`. JSON export remains a merge fragment.
- Geo status shows the resolved server path. Installation creates the default private geo directory. The portal distinguishes City MMDB files from public map assets.

## 1.0.3 - 2026-12-23

Connection failures are rated by what they meant for the user. Only the SSS server needs the update; the days kept so far are read once more.

### Added
- Trend: the most frequent causes of connection failures, and machines on which connections fail far more often than elsewhere, even when the site as a whole is fine.
- `Sss:Trend:FailuresWarn`: from how many failures per 100 logons the trend calls for attention (default 5).
- Causes of connection failures in words in all languages, where the Monitor only has a number ("Code 4").
- Trend: says how many days still have to be read after an update, and when the Monitor did not deliver a part (the reason is in the log).
- Trend: names the day from which a period can be compared, instead of only saying that the earlier days are missing.

### Changed
- Trend: the list of users says how many there are and shows all of them on request (at most 50) instead of only ten.
- Trend: a connection failure counts only when the user did not get in within 15 minutes; maintenance mode is left out.

### Fixed
- Trend: connection failures and crashes were called "OK" although there was no earlier period to compare them with.

## 1.0.2 - 2026-12-23

Map over time, a tidied Insights tab, notifications and problem reports. All existing configuration keys stay as they are; everything that sends something is off by default. **New and on: SSS keeps daily figures for the trend, per user for 90 days. Agree on it before the update or switch it off in `Sss:Privacy`.** Only the SSS server needs the update.

### Added
- Map: live, 1, 12 and 24 hours, 7 and 30 days; own networks with country and city appear without location data from Citrix; how devices come in; a box that says in plain words why devices are missing, and shows administrators which networks still need a name.
- Last places of a user on the map and in the helpdesk view: office, home office, VPN, usual, regular or unusual place. `Sss:Environment:LocationHistoryDays` limits or switches off the history (default 30 days; **agree on it before the update** or set it to 0).
- [Alerts](docs/NOTIFICATIONS.md) to Teams, other chats or by e-mail: lost registration, slow logons, overload, connection failures, Citrix not answering.
- "Report a problem" for users, with the diagnosis data of the session, and a list for the helpdesk.
- Insights: "What is different today than usual?" says in whole sentences when logons take longer, more or fewer people log on, or crashes and failures pile up, and names the machine, group or application behind it.
- Insights: [overall view and trend](docs/INSIGHTS.md#overall-view-and-trend) compares the last 7, 30 or 90 days with the time before, rates logon time, crashes, failures, availability and load, and names the machines and groups that changed most and the users with problems on several days. SSS keeps a few figures per day for it (`Sss:Trend`).
- [Data protection options](docs/CONFIGURATION.md#data-protection-sssprivacy) in one place (`Sss:Privacy`): user names in Insights, on the map and in the trend, how long figures of users are kept, and from how many people on a machine is listed. By default everything is shown.
- An icon for the browser tab.
- One refresh button per view that fetches fresh data and shows its age; after a log-off the view updates by itself within seconds.
- Helpdesk search with `DOMAIN\name`.

### Changed
- Insights: ordered by importance; one table instead of three views of the delivery groups; logons and logon time as two strips instead of one chart with two scales; rarely needed parts are folded.
- German texts address the reader the same way everywhere.
- Session tables show the machine without its domain (the full name is the tooltip).

### Fixed
- Opened details (parallel sessions, cards, machine groups) no longer close when the page refreshes itself.
- Audit: a log-off or message is recorded even when Citrix does not answer or the browser was closed meanwhile.
- Quality: "unknown" is no longer shown where values exist.
- Monitor: lists longer than 100 rows are read completely; a query that failed is named instead of looking like "nothing happened".
- Insights reads crashes and failures only once per refresh.
- The helpdesk view no longer runs over the edge of the window.
- Insights and Environment leave out records of machines that are long gone (in no delivery group, no session, not registered for more than 30 days); Insights names them in one line.
- The availability of a machine that is not registered is no longer shown as "registered".
- Map: "Kempten" is found as "Kempten (Allgäu)"; such cities no longer end up in the middle of the country.
- `install.ps1 -Uninstall` also removes the anonymous access rule of `/metrics`.

## 1.0.1 - 2026-12-22

Fixes found on a real farm after 1.0.0 and in a review of the whole code. Only the SSS server needs the update; the VDA script is unchanged.

### Fixed
- Names of users: with more than about 25 users, Insights, map and lists showed `#` and a number instead of names. The Monitor refuses long filters; SSS now asks in small groups. The same applied to session details of the record lists, connection and reconnect counts and the logon comparison of a user.
- Session details, table of the published applications: it showed only times. The application is now read along with each start and named; the newest start comes first.
- Machines: records the Monitor keeps for machines that no longer exist (deleted, placeholders, without a name) are no longer listed; opening such an entry failed.
- Live curves of a few minutes show seconds on the time axis; no statistics line for a single sample.
- The diagnosis says that a missing latency is measured on the VDA. "Running since" reads correctly for less than two days.
- [Data sources](docs/DATA-SOURCES.md#no-latency-in-the-monitor): how to check why the Monitor has no latency.

### Security and robustness
- Audit: reading a log file (Audit tab, integrity check, forwarding) no longer makes writing fail; a long read could cost the record of an action.
- Requests to the API started by a foreign website are refused (they could not read anything, but showed up in the audit trail under the name of the person).
- `install.ps1` refuses an install folder that is not empty and holds no SSS installation; before, the files in it were deleted.
- Backups of the configuration (`sss.config.json.bak-…`) are no longer readable by every local user and are not copied to the previous version.
- `/healthz` and `/metrics`: the rate limit counts per caller address.
- A user name with an apostrophe no longer makes the crash list of Insights fail.
- A late answer no longer shows the sessions of the previously opened user.

## 1.0.0 - 2026-11-28

First stable release. What stays stable and what is preview or internal: [versioning and compatibility](docs/COMPATIBILITY.md). **After the update run `Install-SssJea.ps1` again on every VDA** and `Register-SssShadow.ps1` on helpdesk PCs.

### Security (review of the whole code before 1.0)
- VDA set-up: `Install-SssJea.ps1` built the endpoint below `C:\ProgramData`, where every user of a multi-user VDA may create files and folders; a prepared folder could have been used to add code to the endpoint at the next set-up. It now builds below `C:\Program Files`, takes over the transcript folder and refuses a link there.
- SSS server to VDA: the commands of the endpoint are called through the PowerShell API instead of implicit remoting (`Import-PSSession`), so a compromised VDA cannot get code run under the service account. `Test-SssCitrix.ps1 -Vda` does the same.
- SSS server: `install.ps1` removes the read access of ordinary local users from `sss.config.json`, `logs` and `data` and no longer copies the configuration into the backup of the previous version.
- Remote support: `Register-SssShadow.ps1` limits the starter to the domain of the PC when no `-AllowedHostSuffix` is given; the unrestricted form needs `-AllowAnyHost`.
- Audit: the helpdesk overviews that name users (Insights, map, machine page, crash and failure lists, user summary) are recorded; in the Audit tab a copy on a shared folder can no longer replace a local record.
- HTTP audit destinations: addresses are shown and logged without path and query (chat webhooks carry their key there), and redirects are not followed.
- HDX tab: users no longer receive the technical notes of the VDA.
- Profile analysis looks again for a swapped link right before it reads a folder; ending a process acts on the checked process.
- [Threat model](docs/THREAT-MODEL.md) and [security policy](SECURITY.md) updated.

### Added
- **Live measurement on the VDA**: latency, bandwidth in use and line speed of an active session, in the session list where the Monitor has no latency, in the diagnosis and as curves under *Over time*. Marked as *live*, nothing is stored; settings `Sss:Citrix:Processes:LiveMetrics` and `LiveSeconds`. Run the new `Install-SssJea.ps1` on the VDAs for the short form of the read.

### Changed
- Citrix Cloud, several Delivery Controllers and web servers and the detection of Citrix Profile Management are marked **preview**; French, Spanish and Chinese are marked machine-translated.

### Fixed
- Central logging: `Streams` of a destination now restricts it. Configured values were added to the default, so `["audit"]` or `["ops"]` still sent both streams. Without `Streams` a destination receives both, as before. If you set `Streams` to one stream, the destination now receives only that one.
- HDX tab: every network drive is listed once, with its letter (before up to three times, as drive letter and as bare path). Drives of the endpoint have their own list and, when SSS cannot read them from the VDA, the tab says so instead of showing nothing.
- HDX tab: drives of the endpoint (for example the disks of a Mac) are read from Citrix' own WMI data on the VDA and listed with label and type. Run the new `Install-SssJea.ps1` on the VDAs.
- HDX tab: live counters are found again. The counter instance is matched by the connection name instead of a number that is not the session id (which could also have picked the counters of another session). Run the new `Install-SssJea.ps1` on the VDAs.
- HDX tab: USB host controllers and root hubs with localized names are no longer listed as USB devices.
- Overview: the measured values (latency, bandwidth, logon time, server load) are written under the quality lights; a missing one is shown as such.
- Quality: when the Monitor has no usable samples for a running session, SSS takes latency and bandwidth from its current record (`SessionMetricsLatest`).
- Over time: every curve of a session has its place and says when the Monitor has no values for it. Sizes in profile findings use the decimal sign of the language.
- Over time: state codes such as the connection state are no longer drawn as a curve; when the Monitor has no latency or bandwidth for a session yet, the tab says so and the diagnosis points to the live value in the HDX tab; a single chart is no longer blown up to the full width; counts get whole grid lines.
- Machine page: every value stands under its own label again (labels and values had drifted apart).
- HDX tab and profile analysis: the word "null" no longer appears when a part is empty. The note about the bars is shown only when there are bars.
- HDX tab: switched-off sub-functions are named in words, tiles without visible policy values are no longer empty, a device that appears several times is one line with a count, and the client device is easier to read.
- Expert view: the logon group of the properties had the comparison sentence with its placeholders as title. States of session and machine are named next to their number, a field is listed once. A latency of 0 in the latest measurement reads as not measured.
- Connection path: SSS no longer claims a direct connection when Citrix reports no gateway; a connection through NetScaler Gateway is not recognised in every case.
- HDX tab: long policy values stay inside their tile; settings of the Universal Print Driver are listed under printing instead of graphics.
- Profile analysis: files directly in the profile folder are named in the language of the page.
- Configuration schema: `Sss:Overlap:IgnoreDeliveryGroups` is described as a list; editors flagged the correct form as an error.
- Documentation of keys: documented the remaining keys (`Facility`, `AppName` of Syslog destinations, `ApiBase` of Citrix Cloud). A test now checks every key of the schema: it arrives as written, is not reported as unknown and is documented in English and German.

## 0.4.9 - 2026-11-28 (beta)

### Fixed
- **Parallel sessions, details**: sessions that overlap are now drawn together, one row per session on one time axis, instead of one small picture per pair with the labels "A" and "B" (which changed from picture to picture and listed the starting device like a second machine). Very short overlaps are marked where they happened; before, the marking was widened to one side and appeared next to the session it belonged to. The text counts periods and the most sessions at once instead of pairs.

## 0.4.8 - 2026-11-18 (beta)

### Added
- **Parallel sessions**: a tip card for the user and the helpdesk (and a list in Insights) when sessions of one user overlapped in the last days, with a timeline of each overlap and an explanation of the risk to a shared profile (for example the Outlook cache). Uses only the session times, delivery group and machine from the Monitor, so no VDA is asked. Settings `Sss:Overlap:Enabled`, `Days` (7), `MinMinutes` (0), `SameDeliveryGroupOnly`, `IgnoreDeliveryGroups`. See [docs/PARALLEL.md](docs/PARALLEL.md).

## 0.4.7 - 2026-11-10 (beta)

### Added
- **HDX tab** in the expert view (for the user's own sessions and for the helpdesk, level 3): the channel groups drives, clipboard, printing, audio, USB, graphics and network as the policies in force set them (allowed, restricted, blocked, with a plain-language hint), the live use per channel and the line speed read from the performance counters of the VDA, the printers the client created in the session, the drives mapped in it, the devices of the VDA (graphics adapters, sound devices, USB devices, Citrix virtual devices), the client device, and the Monitor measurements (latency, bandwidth) of the session. See [docs/HDX.md](docs/HDX.md). The new read-only JEA command `Get-SssHdx` needs the updated `Install-SssJea.ps1` on the VDAs; without it the tab still shows the groups rated from the policies.
- **Remote support** button for the helpdesk, done in SSS (on by default for every helpdesk level; `Sss:Shadow:AllowLevel1/2/3` switch it off per level): it checks rights, reason and ownership, audits the request (`shadow`) and starts `mstsc /shadow` on the helpdesk PC through a small starter (`Register-SssShadow.ps1`, once per PC, no administrator rights). Windows decides who may shadow and asks the user. `Sss:Shadow:Enabled` switches it off. See [docs/SHADOW.md](docs/SHADOW.md).
- **[Quick start](docs/QUICKSTART.md)**: what to install where, with which parameters, and a solid basic configuration.

## 0.4.6 - 2026-11-05 (beta)

### Added
- **Insights: new charts in the style of Director**, each with an info box on hover and in light and dark mode: key figures with a trend line and the change against the 24 hours before; logon time per delivery group as bars (average, 90th percentile, limit); a health gauge of the site with a bar per group; sessions by state as a ring; a heat map of the logons of the last 7 days (weekday against hour); utilisation with peaks; application start times (average to 90th percentile); costs stacked (compute, storage, saving). The tables with the exact numbers stay below.

### Fixed
- Policies tab: the search field named the wrong columns; it now says it searches path, name and value.

## 0.4.5 - 2026-11-05 (beta)

### Added
- **Machine page: availability of the last 7 days** as a band (green = registered, red = lost registration, with the times as tooltip) and the share registered, read from the failure log of the Monitor. No database of our own is needed; the history reaches as far back as the Monitor keeps it.
- **Map: new look** (soft land colours with a grid, glowing place markers with a pulse, light and dark).
- **Map: place names, zoom flight and info box**: the city is shown once per place (also for many devices behind one provider address), in the table and at the dot; a city missing from the bundled list gets its own dot named after the city instead of being lumped into the country; a click on a dot or a result flies there in about a second (zooming out a little on long trips); a live filter over both lists (known and unusable location, closed by default, opened while searching); hovering a dot shows an info box with the place and the users there.
- **Map: more exact places**: the bundled list now holds about 40,000 cities from 15,000 inhabitants (GeoNames, CC BY 4.0, credited on the map and in docs/MAP.md), so smaller towns are placed exactly.
- **Map: user names** come from the Monitor user table and, where that has none, from the Broker session list (matched by session key); a line under the map says how many sessions still have no name and why. The user lookup now works in chunks and no longer drops names when one chunk fails.
- **Environment: connection path by day** for the last 7 days: bars of the connections through a gateway, direct and unknown, with the gateway share above each bar and the numbers on hover.

### Fixed
- The user lookup of the Monitor resolved at most 60 users; it now works in chunks (up to 600 users), keeps the names when one chunk fails and shows users without a usable SID by name.
- When the description of the Monitor ($metadata) could not be read, the optional fields (client version, location, gateway) were missing for 5 minutes; it is now asked again after 15 seconds.

## 0.4.4 - 2026-11-05 (beta)

### Added
- **Insights, more**: machine load of the last 7 days (CPU and memory, average and peak, from `ResourceUtilizationSummary`), start times of applications (average, 90th percentile and the machine where an application starts slowest, from `HistoricalApplicationLaunches`; user names are not read), costs and savings of the last 30 days per delivery group (`MachineCostAllocationSummaries`) and a timeline "What changed" (machine registered, lost its registration, switched on; for the auditor also log-offs, messages and ended processes from the audit trail). Each part says so when the site delivers no data.
- **Health score** from 0 to 100 per machine (Insights, machines table) and per user (user history card), as a number with symbol and word.
- **Director-like look**: the period of crashes and failures is a row of buttons (like Director's 24 hours / 7 days switch), bars have a light track and fade by rank, the Environment tab has a ring for the Workspace app versions and the applications by peak of concurrent instances, Insights says "as of" when the data was read. The "Over time" graphs are in the gallery.
- Insights: costs, load, start times and the timeline explain themselves (help text under each heading and tooltips on the columns); crashes and failures say "n of m machines"; the Status tab warns when processes are on but `Sss:Roles:Level3Group` is empty (nobody can then read processes).
- **Insights starts with the day**: five key figures (logons, average logon time, crashes, connection failures, conspicuous machines; a click jumps to the part) and one chart of the last 24 hours: bars for the logons per hour, a line for the average logon time with its own scale and the warning limit, and crashes (triangles) and connection failures (dots) on the same time axis, with machine and user in the tooltip. It replaces the separate bar strips under the tables.
- **Machine page**: a click on a machine (tile, table or load strip) opens everything on one page: state and health score, load and utilisation, the last 24 hours, crashes and connection failures there, what changed, and the sessions running on it with an Open user button. For this, `GET api/helpdesk/insights/machine?name=` (helpdesk).
- **Load of the machines over the day**: one row per machine, one cell per hour of the last 24 hours (darker = more CPU, a red cross where the registration was lost), from the hourly utilisation of the Monitor.
- **Delivery groups at a glance**: one card per group; the worst of logon time, machines, crashes and failures sets the light and each line names its reason; a click filters the machines to that group.
- **Connection path** on the Environment tab: how many sessions run through which gateway, directly, or unknown (from the "connected via" host the Monitor records).
- **Day chart with hover**: pointing at (or tapping) an hour shows a tip with its logons, average logon time and every crash and failure of that hour with machine and user.
- **Machines, for big sites**: a search field filters tiles and table while you type (each word must be part of the name, group or state), "only conspicuous", tiles grouped per delivery group and collapsible (hidden by default above 40 machines, the choice is remembered), the count "n of m machines", and a **Show sessions** button per table row.
- **Insights, more pictures**: the logon time of every delivery group as lines over 7 days with the warning limit.
- **Machine tiles** in Insights: one tile per VDA with a colour and symbol by health, load bar and sessions; a click lists the machine's sessions. The charts of the Environment tab are arranged in a calm grid (four cards in a row, two bar charts side by side).
- Helpdesk list: a **Processes** button per session for level 3 (opens the user's view and the process list); in the user's view the button no longer needs the expert view.

### Fixed
- Connection path and diagnosis: a "connected via" host of the machine itself (`127.0.0.1`, `::1`, `localhost`) counts as direct, not as a gateway.
- The day chart is more compact (smaller type, lower), the logon time per group uses the full width, and the Environment charts are in the grid of four cards, the connection path on its own row, the two bar charts side by side.
- Crashes without a session of the Monitor now name the user from the launch record of the program (same program, same machine, running at the time of the crash).
- Crash details without a session key (or with a session the Monitor no longer lists) take the user from the one session that ran on that machine at that time; on a machine with several sessions at once the user stays empty.
- Machine load listed only a few machines (one page of minute values): the daily values are asked for first. Crash and failure details find the user from the sessions of the last 7 days and the live sessions. Application start times also read the running launches and name the number of starts read when none is usable.

## 0.4.3 - 2026-11-04 (beta)

### Added
- **Citrix Cloud (DaaS), read-only** ([docs/CLOUD.md](docs/CLOUD.md)): `Sss:Citrix:Cloud` signs in with an API client and reads the cloud Monitor service instead of the Delivery Controller and the PowerShell Broker. Sessions, history, expert view, Insights, Map and Environment work; log-off, messages and processes are hidden and answered with 501. Not yet tested against a real tenant.
- **Map tab**: all live sessions on a world map (zoom with the wheel, buttons or keys, move by dragging). Each place shows its number of sessions; far zoomed in, every session is its own dot with the user name. Search by user, device, machine, delivery group or city highlights and zooms to the matches; a click on a place lists its sessions with an Open user button. The outlines and a list of about 5,700 places are bundled (Natural Earth, public domain) and the position is found in the browser, so no address or name goes to a map service. Cities missing from the list are shown in the middle of the country (marked as approximate); sessions without a country are listed below the map. For every helpdesk level.
- Insights: the Details of application crashes name the user in more cases (the session lookup covers up to 600 sessions instead of 200).
- **Insights: crashes and failures in depth**: period switch (1, 3, 6, 12, 24 hours), users, machines, first and last time per application or reason, and a Details dialog with every single record (when, user, machine, delivery group, client, version, path, description) and a hint on the pattern; a table of all disconnected sessions with the time since the disconnect (new `stateChange` from the Broker worker).
- **Insights, more depth**: application crashes and connection failures of the last 24 hours (by application or reason, machines affected, machine with most), sessions disconnected for hours, machines running 14 days or more, a 7-day curve of the logon time per delivery group (groups with fewer than 5 sessions are not rated), the machine's running time.
- **Insights tab** ([docs/INSIGHTS.md](docs/INSIGHTS.md)) for every helpdesk level: conspicuous slow connections and logons, machines not registered or busy, each with a button to open the user or the filtered session list; logon time per delivery group (average, median, 90 %); machine overview with load index.
- **Delivery group comparison**: the expert view shows the logon time of a session against its group's last 7 days.
- **History of a user** (a card with coloured tiles and a bar comparison with the group): sessions, logon time against the group, connection failures and automatic reconnects of the last 30 days above the user's sessions.
- **Cards for users**: the own sessions as cards (one sentence on whether all is fine, quality lights, log off, technical data under "Details"); the helpdesk and the expert view keep the table. History period and export moved to the history section.

### Changed
- **Event log**: on a single server the data protection keys (CSRF) now live in `data\keys` and are encrypted with DPAPI (machine scope). Before, ASP.NET Core wrote them in clear text and logged the warning "No XML encryptor configured" (event 1000, `XmlKeyManager`) at every start of the app pool. The first start after the update creates new keys, so an open page needs one reload. With a shared `KeyDirectory`, set `ProtectToSid` to avoid the warning.
- Citrix Cloud: one polite retry after HTTP 429; `scripts/Test-SssCloud.ps1` checks the sign-in and the reading of the Monitor service.
- Screenshots: light mode only, all recreated by `scripts/Make-Screenshots.sh`; new gallery ([docs/GALLERY.md](docs/GALLERY.md)).
- Expert view, Diagnosis: a connection counts as direct only when the "connected via" host is the client or the VDA itself (without a host name the address decides). Anything else, for example a NetScaler whose address Citrix also records as the client address, is shown as gateway. A direct connection shows only the arrow with "Direct", without a gateway box.
- `web.config` sends `X-Frame-Options: DENY` (the CSP `frame-ancestors 'none'` was already there); closes the code-scanning alert about missing clickjacking protection.
- Accessibility and feedback: the message field has a visible label, the area names "Views" and "Controls" are translated, a log-off says "Logging off the session …" and locks the row actions until it is done, an empty filter says "No sessions match the filter" with a button to reset it (instead of "no sessions"), and the keyboard focus stays on the same button when the tables refresh.

## 0.4.2 - 2026-11-04 (beta)

### Added
- **Environment tab charts**: sessions by platform and by location (donuts), VDA machines by state, most started applications; not registered machines are listed last.
- **Expert view**: a connection without a NetScaler Gateway says "No gateway in use: the connection goes directly to the VDA" instead of showing the client as gateway.
- **Environment tab**: sessions without a client version are listed as "unknown"; VDA machines without an agent version are summed per delivery group (with the number switched off) instead of one "?" row; the helpdesk session list keeps user names and the Open button on one line.
- **Expert view**: a "Stability of the session" card (connections, failures, automatic reconnects from `SessionAutoReconnects`); application records show the application name; sizes in GB, AppX durations from start and end, no negative Wi-Fi values.
- **Environment tab**: list of the VDA machines (delivery group, agent, registration, power, maintenance, sessions, last change) and the Local Host Cache report; sessions without a Citrix location form an "unknown" row, so the rows add up to all sessions; the own-networks table is explained as optional.
- **JEA endpoint: `Get-SssPolicy`** (read only) shows the Citrix policy values in force in a session (helpdesk level 3, new "Policies" tab in the expert view); `Get-SssProcess` also returns the product name of each program. Re-run `Install-SssJea.ps1` on the VDAs (or the master image) to get both; without it SSS keeps working and shows the short names.
- **Load index of the VDA** now feeds the "Datacenter & VDA" traffic light (it was "not connected yet").
- **Logon details**: user initialisation and AppX steps, profile type and size, number of large files, slowest group policy extensions, HDX protocol with MTU, gateway location (from the Monitor's `LogOnMetrics`, `SessionLogonMetrics`, `SessionMetricsLatest`, `GatewayPopInfo`).
- **Environment tab**: VDA machines by agent version and operating system; the program file behind each short application name.
- **Environment tab** (role Admin, [docs/ENVIRONMENT.md](docs/ENVIRONMENT.md)): Workspace app versions and platforms of all live sessions (devices, sessions, share), sessions per location, with locations defined by your own networks (`Sss:Environment:Locations`). Counts only, cached for a minute.
- **Outdated client hint**: with a minimum version per platform (`Sss:Environment:MinClientVersion`) outdated clients are marked, and the user sees a hint with the version in the own session list (switch off with `HintOutdatedClient`).
- **Environment tab**: the Citrix-reported country and city of the connections and the most used applications inside the sessions (names, launches, peak, users, machines), when the Monitor delivers them.
- **Expert view**: a "Connection" card (endpoint, gateway, VDA with WAN, datacenter and network latency, protocol, encryption), charts for the client device and the VDA machine (CPU, memory, sessions), the applications started in the session with their start duration, application crashes, sub-steps in the logon (group policies and scripts inside the interactive session, power-on and boot below the machine start), precise start and end times, and the user's seven-day average next to each logon step.
- `Test-SssCitrix.ps1` also prints the properties of record types that may carry logon details, scores or load data.
- `Test-SssCitrix.ps1` lists the entity sets and properties of the Monitor (client, platform, location, policy and score names) and whether candidate sets contain data, to show what else the site delivers.

### Changed
- The logon waterfall is drawn smaller and leaves room for the comparison with the user's average.
- **The ticket number is optional again** (`Sss:Helpdesk:ReasonRequired` defaults to `false`; the field stays available and is logged when filled in). Set it to `true` to require it.
- The expert view of a helpdesk member below level 3 no longer offers the Profile tab (it answered "something went wrong"); a missing right is now named.
- Layout: connection card next to the quality explanation, the waterfall below it at full width; property groups pack into columns; the Environment tables have even columns and spacing; table text wraps instead of pushing the action column out of view.
- The effective-configuration view masks the values of HTTP destination headers (they may carry keys); other key/value lists are shown in clear.

## 0.4.1 - 2026-11-03 (beta)

### Added
- **Configuration tooling** ([docs/CONFIGURATION.md](docs/CONFIGURATION.md#editing-and-checking-the-configuration)): a JSON schema `docs/sss.config.schema.json` generated from the option classes (completion, descriptions and warnings in editors), example configurations in `docs/examples`, `Test-SssConfig.ps1` / `Sss.Web.exe --check-config` to validate a configuration without starting SSS (errors and warnings, also run by `install.ps1` after install and update), a read-only "Effective configuration" view with the source of every value in the Status tab, and more questions in `install.ps1 -Interactive` (auditor and admin group, central audit folder, controller discovery).
- **Roles** ([docs/ROLES.md](docs/ROLES.md)): helpdesk levels 1 (look), 2 (log off, message) and 3 (processes, profiles), plus separate **Auditor** and **Admin** roles, each tied to an AD group (`Sss:Roles`). A helpdesk member no longer sees the audit trail or the system pages unless granted. `Sss:Helpdesk:Group` keeps meaning "everything of level 3".
- **Mandatory ticket number or reason** for helpdesk actions that change something or read processes and profiles (content not checked, written to the audit trail).
- **Central audit trail** ([docs/AUDIT.md](docs/AUDIT.md)): every line names who acted (also for own actions), the role, the affected user, time to the millisecond, address, server and request id, and is chained to the previous line by a hash. A forwarder with store-and-forward copies it to a UNC folder, Syslog (RFC 5424, JSON or CEF, UDP/TCP/TLS), HTTP (Ndjson, JSON array, Splunk HEC, Elastic bulk, chat webhook text) and SNMP v2c traps, with filters per destination. Operational warnings and errors travel in a second stream.
- **Audit tab** for the Auditor role: search and filter, evaluation (per day, most active people, actions, results, servers), CSV export, state of the destinations and an integrity check.
- **Bulk alert**: a helpdesk request that logs off five sessions or more writes `alert:bulk-logoff` (threshold configurable), which a chat or SNMP destination can pick up.
- **Delivery Controller discovery** and **load balancing** ([docs/CONTROLLERS.md](docs/CONTROLLERS.md)): the controllers of the site are read from one bootstrap controller, cached and refreshed; requests are spread by failover, round robin or the faster of two random healthy controllers, with preferred controllers or zones and a circuit breaker for failing ones. The status check and `/healthz` now really ask a controller.
- **Server list** for several SSS servers ([docs/MULTI-SERVER.md](docs/MULTI-SERVER.md#server-list-and-configuration)): every server reports to a shared folder; the Status tab shows missing, stale and unexpected servers, other versions and configuration drift with the sections that differ. `sss.local.json` holds settings of one server only.
- `Sync-SssConfig.ps1` compares and rolls out `sss.config.json` one server at a time (backup, drain, copy, recycle); `/healthz` answers 503 while `data\drain.flag` exists.
- `GET /metrics` in the Prometheus text format (off by default, restricted to listed addresses; `install.ps1 -MetricsEndpoint`).
- Release provenance attestation for the zip (GitHub Actions; a failing attestation does not block the release).
- **Architecture documentation** with diagrams of all components and communication paths, and a description of the optional component on the VDAs: what it is for and what works with and without it ([docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)).
- **Expert view in tabs** (Diagnosis, Over time, Properties, Profile). The dialog follows the window width (up to 1700 px) and keeps its header in place.
- **Diagnosis tab**: explains both traffic lights metric by metric (value, rating, rule), names the cause of a yellow or red light and says why a light is unknown. A live session without a network value shows "not measured yet" in the list.
- **Times to the second** in all tables, **timestamps to the millisecond** and durations in a sensible precision in the expert view. Start/end pairs show the difference; step durations and waterfall bars are rated good / normal / slow by color, symbol and text.
- Charts show the warning and critical limit of the latency, minimum/average/maximum, and gaps where nothing was measured.

### Changed
- All configuration checks moved into one validator that SSS runs at startup (messages unchanged) and `--check-config` runs with additional warnings. New checks: quality thresholds in the right order, rate limits and instance timings, audit destinations, metrics addresses, role group names without a domain.
- `Sss:Helpdesk:ReasonRequired` now defaults to `true`; set it to `false` to keep the ticket number optional.
- The audit field `reason` holds the ticket number or reason only; the search text, message text and process id moved to the new field `detail`. `actor` is now always filled (the person who clicked, also for own actions).
- New folder `data` (`Sss:DataDirectory`) for the controller cache, the forwarding positions of the audit destinations and the drain flag; `install.ps1` creates it, grants the app pool identity *modify* and keeps it on updates, as it does for `logs` and now also for `sss.local.json`.
- A value of 0 for ICA round-trip time is "not measured" (like bandwidth) and no longer rated as perfect. The newest usable value of the latest 10 metric samples is used per metric, so a newest sample without ICA values no longer turns a light to "unknown".
- Rarely useful metric charts moved under "More metrics".

## 0.4.0 - 2026-10-31 (beta)

### Added
- **Expert view**: everything Citrix Monitor collected about a session, grouped like Director's detail pages, with charts over time (hover values, time grid) and a "Copy support info" button.
- **Logon waterfall**: logon time by step (brokering, HDX, authentication, group policies, logon scripts, profile load, shell), built from the Monitor connection data; time that Monitor does not itemize is shown as a grey bar.
- **Profile analysis** read on the VDA: type (local, roaming, Citrix Profile Management, FSLogix), container and folder size, folder tree and largest files, folder redirection, FSLogix and UPM settings and exclusions, and findings with advice.
- **Applications and processes** of a session: list and end processes, for users (own sessions) and the helpdesk, through a restricted JEA endpoint on the VDAs (`scripts/Install-SssJea.ps1`). Off by default.
- **Helpdesk**: message to a session, status page, expert view of any session.
- **Several Delivery Controllers and web servers**: Monitor failover across controllers, shared key ring for CSRF tokens, per-server audit files, anonymous `GET /healthz` probe for load balancers (`install.ps1 -HealthEndpoint`).
- `Test-SssSetup.ps1`, `Test-SssCitrix.ps1` with `-Redact` and `-Vda`, `install.ps1 -Interactive/-Update` with rollback.
- Documentation: configuration reference, requirements, operations, processes, multi-server, data sources, permissions (English and German).

### Changed
- The Monitor is addressed over `https://` by default. Set `Sss:Citrix:Monitor:UseHttps` to `false` for a controller whose Monitor service answers on `http://` only (its OData service is not an IIS application).
- `web.config` no longer wraps the handler in `<location path=".">`, so sub paths such as `/healthz` inherit it.
- Unknown keys in `sss.config.json` are reported (status tab, setup check, log).

### Security
- The JEA endpoint offers three commands, accepts only the accounts given with `-Principal`, can be limited to the SSS servers with `-AllowedFrom`, and writes transcripts readable by administrators only. See [docs/PROCESSES.md](docs/PROCESSES.md#what-this-exposes-and-what-it-does-not).

## 0.3.x

First releases with the Citrix provider (Broker SDK workers, Monitor OData), helpdesk role, IIS installer and release builds.
