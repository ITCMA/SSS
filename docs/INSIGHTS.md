# Insights, cards and user history

[Deutsch](INSIGHTS.de.md)

![Insights tab](img/insights-light.png)

## Insights tab (all helpdesk levels)

The **Insights** tab answers "what is conspicuous right now?" without opening a single session. It reads the Citrix Monitor and needs no extra setup. The result is cached for a minute.

### Order of the tab

| Part | Answers |
|---|---|
| **What is different today than usual?** | sentences instead of charts: logon time, number of logons, crashes and failures compared with the days before, and where the difference comes from |
| **What needs attention now?** | problems with a button to the user or the sessions; notes that are not urgent (long disconnected, long running, maintenance) are folded |
| **Overall view and trend** | how the site did over 7, 30 or 90 days, rated and compared with the time before |
| **The last 24 hours** | six key figures and three strips on one time axis: logons per hour, average logon time with the limit, crashes and failures |
| **How are the delivery groups doing?** | one table, the worst first: state with its reason, logon time as a bar (average, 90 % mark, limit), course of 7 days, machines, crashes, failures |
| **How are the machines doing?** | tiles per group, with a search; the full table and the load over the day are folded |
| **Which applications crash? / Why do connections fail?** | counts with details, for 1 to 24 hours |
| **Further evaluations** | folded: disconnected and parallel sessions, when users log on, machine load, application start times, costs, changes |

When the Monitor does not answer a question, a line at the top names what is missing. An empty list then does not mean that nothing happened. **Refresh** asks the Monitor again at once (at most every ten seconds) instead of using the data kept for a minute; next to it you see how old the view is.

**What is different today than usual?** compares today with the earlier days of the last week: always up to the same time of day, working days with working days only (on weekends with the weekend), using medians so that one very long logon does not decide. It reports

- logons that typically take at least 25 % and 5 seconds longer (from 5 logons today), or are at least 20 % and 5 seconds faster. If only one delivery group is slower, that one is named; if it is due to a single machine, the machine is,
- at least 30 % and 5 logons more or fewer than usual,
- at least twice as many and 3 more crashes or connection failures, with the application or reason behind most of them.

At least two comparable days are needed, so on weekends and in the first days there is often no comparison; the line below says what was compared. The comparison is renewed every ten minutes. Crashes are compared once SSS has counted them for two comparable days, because the Monitor deletes them after a day by default. "Today" begins at midnight in the time zone of the SSS server. A difference is a pointer, not a proof of a cause.

### Overall view and trend

Compares the last 7, 30 or 90 complete days with the same number of days before. A sentence sums it up, the table shows each area with its state, both values, the change and the course per day, and below it are the machines and delivery groups that changed most.

| Area | Value | Counts as a change from | Needs attention |
|---|---|---|---|
| Logon time | typical (medians of the days, busy days count more) | 10 % and 3 seconds | from `Quality:LogonWarnSeconds` |
| Connection failures | failures after which the user did not get in, per 100 logons | 25 % and 5 events | from [`Sss:Trend:FailuresWarn`](CONFIGURATION.md#overall-view-and-trend-ssstrend) (5) |
| Application crashes | per 100 logons, so quiet days do not look better | 25 % and 5 events | when it got worse; not rated while there is no earlier period |
| Machines available | share of the time without an entry in the failure log | 0.5 points | below 95 % |
| CPU load, memory | average on working days | 5 points | from 65 % CPU, 85 % memory |
| Logons | per working day | 20 % and 5 logons | never: more or fewer is neither good nor bad |

An area that got worse always needs attention, even when its value is still fine. The 90 days can be compared only once SSS has collected older days itself, about four weeks after the first start with a Monitor that keeps 90 days; the page names the day. At first the earlier period then has fewer days, the line below the table says how many. There is no overall score: a number like "82 of 100" does not say what to do.

**Where the days come from.** The Monitor deletes its data after a while (sessions often after 90 days, application crashes after one). SSS therefore keeps a few figures per day in the folder `trend` of its data folder. Two minutes after the start it reads back what the Monitor still has, one day at a time with a pause, up to 89 days; that takes about 5 to 15 minutes. After an update that needs more figures the days are read again, and the page says how many are left. Crashes cannot be read back: SSS counts them every hour from now on, so that row appears after a few days, and a day on which SSS was not running for longer has no value. `Get-MonitorConfiguration` on a Delivery Controller shows how long your site keeps what.

**Which connection failures count.** Somebody who clicks again and is in after a minute was hardly held up. The trend therefore counts a failure only when the user had no other connection from 4 minutes before the record (a timeout is recorded late) until 15 minutes after it. Failures in maintenance mode are left out. Whether somebody gave up or did not want to get in any more cannot be told. All other places in Insights (the last 24 hours, today's comparison, the lists) show every failure. Below the table are the most frequent causes in words and the **machines with noticeably many failures**: at least 5 in the period, and at least twice the rate of the whole site and the limit. That names a single broken machine even when the site is fine.

**Users with problems on several days** lists everybody who had a slow logon, a failed connection or a crash on at least two days of the period (at most 50), those with the most days first. Ten are shown, the rest on request. Over a longer period others can come first, because more days count. The name opens the user.

**What is stored.** Figures per day for the site, its delivery groups and machines, and for each user the logons, the logon time, failures with their cause and crashes. Users are deleted after 90 days, the rest after `Sss:Trend:RetentionDays`. [`Sss:Privacy`](CONFIGURATION.md#data-protection-sssprivacy) switches the users off, shortens the time or leaves out machines only one or two people use; `Sss:Trend:Enabled` switches everything off (then delete the folder `trend` yourself). PCs that are switched off at night can lower the availability: watch the change rather than the value there.

**What needs attention now?** lists, most severe first (each with a symbol and text, not only a colour):

| Finding | When | Button |
|---|---|---|
| Slow connection | a live session has an ICA round-trip time or available bandwidth beyond the limits of `Sss:Quality` | Open user |
| Slow logon | a session of the last 24 hours logged on slower than `LogonWarnSeconds` **and** at least 1.5 times slower than its delivery group's average | Open user |
| Slow delivery group | the group's average logon time of the last 7 days is beyond the limit | Show sessions |
| Machine not registered | a machine is switched on but not registered with the Delivery Controller (not in maintenance) | Show sessions |
| Machine busy | the load index of a registered machine is beyond `LoadWarn` or `LoadCrit` | Show sessions |
| Long disconnected | a session has been disconnected for 4 hours or more (it still holds a licence and memory), from the Broker's idle time | Open user |
| Long running | a registered machine has run 14 days or more without a restart | Show sessions |
| Maintenance | number of machines in maintenance mode (information) | |

*Open user* opens the user's sessions, where log off, message and the expert view are. *Show sessions* opens the helpdesk list filtered to that machine or delivery group.

**Logon time per delivery group** shows count, average, median and the time 90 % of the logons stay under (sessions of the last 7 days that have a logon duration). It is computed from the Monitor's session records, so it works even where the Monitor's own summary tables are empty.

The table also shows the **average of each of the last 7 days** as a small curve, so a slow deterioration is visible and not only the average. A group with fewer than 5 sessions is shown in grey and is not rated.

**Disconnected sessions** lists every disconnected session with user, application, machine, delivery group and since when (from the Broker's state change time), the longest first. Sessions disconnected for 4 hours or more are also named under *What needs attention now?*.

**Application crashes** and **connection failures** can be switched between the last **1, 3, 6, 12 and 24 hours**. Each row counts one application (or failure reason) with the number of users, the machines (and the machine with most), the first and last time. **Details** opens every single record: when, which user (a button to open the user's sessions), machine, delivery group, client device and everything else the Monitor delivers about it (for a crash the version, program path and error description). Above the records a hint names the pattern: one user on one machine, mostly one machine (look at the machine: patches, updates, disk), one user on several machines (look at the user: profile, settings) or widespread (look for a recent change). The failure reason is the text the Monitor records (`ConnectionFailureText`; the code if there is none); a site that does not deliver these records leaves the table out.

**Machines** lists every VDA with a state (problem, busy, OK, maintenance, off), its load index, the number of sessions and how long it has been running. Citrix keeps records of machines that are long gone: those in no delivery group, without a session and not registered for more than 30 days are left out and named in one line below the tiles.

## Logon time against the delivery group

In the expert view of a session the helpdesk sees a line such as "Logon 38 s ▲ delivery group DG-Desktops: average 31 s, median 28 s, 90 % under 49 s". It tells whether this session (or user) is slow or the whole group is.

## History of a user

Above the sessions of the user the helpdesk sees the last 30 days in one line: number of sessions, average logon time (and the group's), connection failures and automatic reconnects. A frame in yellow or red marks users with many problems (five or more failures and reconnects, or a logon time clearly above the group's). The line uses the same permission as viewing the user's sessions and is cached for five minutes.

## Cards for users

A normal user (expert view off) sees the own sessions as **cards**: first one sentence on whether everything is fine, then per session its name, state, the two quality lights and the log-off button. The technical columns (delivery group, machine, start, duration, idle, client) are behind **Details**. The helpdesk and the expert view keep the dense table. The history period and CSV export now sit with the history.

## Data sources and limits

`Sessions`, `Users`, `Machines`, `LoadIndexes`, `ConnectionFailureLogs` and `SessionAutoReconnects` of the Monitor (see [DATA-SOURCES](DATA-SOURCES.md)). Nothing is stored by SSS. A farm with very many sessions is read up to `Sss:Citrix:Monitor:MaxPages` pages. A record set the site does not have simply leaves its part out.


## Health score, load, start times, costs and timeline

The lower part of the Insights tab reads more of the Monitor's own tables. Every part says so when your site delivers no data for it.

| Part | Source | What it shows |
|---|---|---|
| **Health** (machines) | registration, load index, running time | 0-100 per machine: not registered while switched on -60, load above the critical limit -40, above the warning limit -20, running 14 days or more -10. Machines in maintenance or switched off have no score. |
| **Health score** (user) | the user history card | 0-100: connection failures (10 each, at most 40), automatic reconnects (3 each, at most 15), logon time 1.5 times (-20) or twice (-30) the group's average. |
| **Machine load, last 7 days** | `ResourceUtilizationSummary` | CPU and memory, average and peak. Critical from 85 % CPU or 95 % memory peak, warning from 65 % CPU or 85 % average memory. |
| **Application start times** | `HistoricalApplicationLaunches` | per application average and 90 % under; if one machine takes 1.5 times longer than the average, it is named. Applications with fewer than 3 starts are left out. User names are not read. |
| **Costs, last 30 days** | `MachineCostAllocationSummaries` | compute, storage and savings per delivery group in the currency the Monitor reports. |
| **What changed, last 7 days** | machines, audit trail | machine registered, lost its registration, switched on; for the **auditor** also log-offs, messages and ended processes with who did them. |

Where the Monitor keeps the same figures in several granularities (minute, hour, day), the most common one is used, so nothing is counted twice. The result is cached for 10 minutes.


## Machines, tiles and charts

- **Machines**: the search field filters tiles and table together while you type; every word must be part of the machine name, the delivery group or the state ("rds busy"). "only conspicuous" keeps machines that are busy or have a problem. The tiles are grouped per delivery group (groups with a problem open on their own) and can be hidden with one button; on a site with more than 40 machines they start hidden, and the choice is remembered in the browser. A click on a tile or on "Show sessions" in the table opens the helpdesk list filtered to that machine.
- **The last 24 hours**: six key figures with their course and the change against the 24 hours before (red from 10 % worse), and three strips on one time axis: logons per hour, average logon time (orange above the dashed warning limit), and below them crashes (triangles) and connection failures (dots). You see at once whether crashes or failures coincide with a logon peak or a slow hour.
- **Charts** have an info box on hover, tap or keyboard, and the tables with the exact numbers are next to them. On narrow screens they scroll sideways to keep the text readable.
- **User of a crash**: taken from the session of the record; without one, from the launch record of the program (same program on the same machine, running at the time), as a last resort from the one session that ran on that machine then. If several users shared the machine and nothing identifies one, the user stays empty.


## Delivery groups, load strips and the machine page

- **Delivery groups**: the state is the worst of four values: average logon time against the limits, machines that are busy or have a problem, crashes and connection failures of the last 24 hours (attention from the first, problem from 5). The reason is written below it; a click on the group filters the machine list.
- **Load of the machines over the day**: one row per machine and one cell per hour of the last 24 hours (the hourly utilisation of the Monitor): the darker, the more CPU (orange from 65 %, red from 85 %). A red cross marks an hour in which the machine lost its registration. Sixty busiest machines are shown. A click on a name opens the machine page.
- **Machine page**: state and health score, sessions, load index, running time, agent version and operating system, CPU and memory of the last 7 days, the load strip, the **availability of the last 7 days** (a band: green while registered, red where the failure log of the Monitor shows it had lost the registration or since when a machine that is away now has not been registered, with the share registered; no database of our own is needed), crashes and connection failures on this machine in the last 24 hours, what changed, and the sessions running on it (each with *Open user*).
- **Hover**: pointing at an hour of the day chart (or tapping it) shows that hour with its logons, average logon time and every crash and failure with machine and user.
