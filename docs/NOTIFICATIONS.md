# Alerts and problem reports

[Deutsch](NOTIFICATIONS.de.md)

Two functions that are **off by default** and share the same destinations (Teams, other chats, e-mail):

- **Alerts**: SSS watches the site and tells you when something goes wrong, and when it is fine again.
- **Problem reports**: a user reports a problem from the own session list, and the helpdesk gets it with the diagnosis data of the session.

## Quick start

In `sss.config.json`; the address of the webhook is a secret and is best kept in `sss.local.json`:

```json
"Sss": {
  "Alerts":  { "Enabled": true },
  "Reports": { "Enabled": true },
  "Notify": {
    "Language": "en",
    "Webhooks": [ { "Name": "Citrix team", "Url": "https://...", "Format": "Teams" } ],
    "Mail": { "Host": "mail.example.com", "Port": 25, "From": "sss@example.com", "To": [ "citrix-team@example.com" ] }
  }
}
```

All keys: [Configuration](CONFIGURATION.md#alerts-sssalerts).

## Alerts

SSS checks every two minutes. A problem is reported **once**, when it has lasted for five minutes, and reported as solved when it has been gone as long. Short disturbances stay quiet.

| Kind | Reported when |
|---|---|
| `Registration` | a machine is switched on but not registered (not in maintenance) |
| `Logon` | the average logon time of a delivery group in the last hour is above `LogonWarnSeconds` and at least 1.5 times as long as usual, or above `LogonCritSeconds`; from 5 logons |
| `Load` | the load index of a machine is at or above `LoadCrit` |
| `Failures` | 10 or more connection failures within an hour |
| `Citrix` | the Broker or the Monitor does not answer |

What could not be checked, for example because the Monitor is down, is never reported as solved. Every alert is also written to the operations log and reaches your [central log destinations](AUDIT.md#destinations). With [several servers](MULTI-SERVER.md) and `Sss:Instances` only one of them sends.

SSS runs inside IIS and only checks while it runs. `install.ps1` sets the application pool to *AlwaysRunning* without an idle timeout and enables preload, so the check starts with the server.

## Problem reports

With `Sss:Reports:Enabled` users see **Report a problem** above their sessions. They choose the session, the kind of problem (slow, connection drops, application, printing, sound or camera, other) and may add a sentence. They see beforehand what is sent.

The report contains: user, session, machine, delivery group, state, start, client device with platform and version, and the measured quality at that moment. It is taken from the user's **own** sessions only. The helpdesk finds open reports at the top of the **Helpdesk** tab, with *Open user* and *Done* (the latter from level 2). Every report also goes to the destinations.

A user can send 3 reports per minute and 10 per day. Reports are small files in the data folder (`data\reports`) and are deleted after 14 days. Several servers need a shared folder (`Sss:Reports:Directory`).

**Finding a report.** The eight-character number in the confirmation also appears on the report and in its notification. Search by number or prefix. The list shows 25 entries per page, open before closed. The heading counts all open reports even during a search. Sort each group by age or category. Reports open for at least 24 hours are marked. The [ticket requirement](ROLES.md) applies when closing a report.

**Delivery.** SSS saves pending destinations in the report file and resumes after restart. *Notification pending* stays visible while delivery fails. The worker retries outstanding destinations when it next wakes. A crash between delivery and saving the acknowledgement can cause a duplicate. New destinations do not receive old reports. Disabling reports pauses delivery. Expiry ends delivery.

**Multiple servers.** Use identical destinations and a shared directory supporting exclusive file locks and atomic renames. Leave the empty `.reports.lock` and `.sender.lock` files in place. Upgrade all servers together because earlier versions do not recognize the locks or pending deliveries.

## Destinations

- **Teams**: in the channel choose *Workflows* and a template that posts to the channel when a webhook request is received, then copy the address. The older Office 365 connectors have been retired by Microsoft. `Format`: `Teams`.
- **Slack, Mattermost and others** that accept `{"text": "..."}`: `Format`: `Text`.
- **E-mail**: through your own mail server, with STARTTLS (switch it off only inside a protected network). Port 465 is not supported. A login takes its password from a file (`PasswordFile`) that only the app pool identity can read.

`Topics` (`Alerts`, `Reports`) sends each topic to its own destination. Each delivery round makes up to three attempts. The last error of each destination is on the **Status** page. Webhook addresses are never shown or logged in full.

## Privacy

Alerts name machines and delivery groups, not users. Problem reports name the user, the device and what the user wrote, and they **leave SSS** towards the chat or mail system you configured. Tell your users, choose a channel with a small audience and agree the retention with your data protection officer.
