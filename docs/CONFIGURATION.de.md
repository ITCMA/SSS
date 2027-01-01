# Konfigurationsreferenz

[English](CONFIGURATION.md)

SSS liest `appsettings.json` (Standardwerte, mit der Anwendung geliefert) und danach `sss.config.json` daneben (deine Einstellungen, bleibt bei `install.ps1 -Update` erhalten). Alles steht im Abschnitt `Sss`. Schreibe nur, was du änderst:

```json
{
  "Sss": {
    "Provider": "Citrix",
    "Citrix": { "Controllers": [ "ddc01.corp.local", "ddc02.corp.local" ] },
    "Helpdesk": { "Group": "CORP\\SSS-Helpdesk" }
  }
}
```

- Schlüssel unterscheiden nicht zwischen Groß- und Kleinschreibung. Ein Schlüssel, den SSS nicht kennt, wird ignoriert, aber gemeldet: Der Reiter **Status** zeigt ihn unter „Konfigurationsschlüssel“, `Test-SssSetup.ps1` warnt, und das Anwendungsprotokoll nennt ihn (meist falsche Verschachtelung, etwa `Sss:UseHttps` statt `Sss:Citrix:Monitor:UseHttps`).
- Umgebungsvariablen funktionieren ebenfalls, mit `__` als Trenner: `Sss__Citrix__Workers=4`. Sie überschreiben die Dateien.
- `sss.local.json` (optional, daneben) wird nach `sss.config.json` gelesen und überschreibt sie. Halte `sss.config.json` auf allen Servern eines [Mehrserver-Setups](MULTI-SERVER.de.md#serverliste-und-konfiguration) identisch und lege Einstellungen, die nur zu einem Server gehören (Pfade, ein lokaler Bootstrap-Controller), hier ab. `install.ps1 -Update` behält beide Dateien.
- Eine Änderung wirkt nach dem Recycling des App-Pools (`Restart-WebAppPool SSS`).
- Werte werden beim Start geprüft. Ein falscher Wert stoppt die Anwendung mit einer klaren Meldung im Windows-Ereignisprotokoll (Quelle *IIS AspNetCore Module V2*), statt in einem unsicheren Zustand zu laufen.

## Konfiguration bearbeiten und prüfen

SSS hat absichtlich keine Konfigurations-GUI: Eine Webseite, die ihre eigene Konfiguration schreibt, gäbe jedem, der die Anwendung erreicht, die Möglichkeit, Rollen und Audit-Einstellungen zu ändern, und sie würde Abweichungen zwischen Servern erzeugen. Stattdessen helfen diese Werkzeuge:

| Werkzeug | Was es tut |
|---|---|
| **Beispiele** in `docs\examples` | vollständige Ausgangspunkte: `sss.config.single-server.json`, `sss.config.enterprise.json` (Rollen, Erkennung, Lastverteilung, Audit-Ziele, Metriken), `sss.config.multi-server.json` (Serverliste, gemeinsamer Schlüsselring) und `sss.local.example.json` (Einstellungen nur eines Servers). Eine kopieren, die Namen ersetzen. |
| **Schema** `docs\sss.config.schema.json` | beschreibt jede Einstellung mit Typ, Standardwert, erlaubten Werten und Beschreibung. In Visual Studio Code als ersten Schlüssel `"$schema": "<Pfad>/sss.config.schema.json"` eintragen (die Beispiele tun es), dann gibt es Vervollständigung, die Beschreibung jeder Einstellung und eine Warnung bei unbekanntem oder falsch getyptem Schlüssel. Die Datei wird aus dem Programm erzeugt und von den Tests geprüft, passt also immer zur Version. |
| **`Test-SssConfig.ps1`** | prüft eine Konfiguration, ohne SSS zu starten: die Fehler, die es stoppen würden, und Warnungen (zum Beispiel keine Auditor-Gruppe, Monitor nur per HTTP, mehrere Server ohne gemeinsamen Schlüsselring, unbekannte Schlüssel). `.\Test-SssConfig.ps1` prüft das Installierte, `.\Test-SssConfig.ps1 -Path .\neu.json` eine Datei, bevor du sie auf einen Server kopierst. Exitcode 0 = keine Fehler. `install.ps1` führt dieselbe Prüfung nach jeder Installation und jedem Update aus. |
| **Status-Reiter, „Wirksame Konfiguration“** (Admin) | jede Einstellung, mit der SSS läuft, und woher der Wert kommt: `sss.config.json`, `sss.local.json`, eine Umgebungsvariable oder der Standard. Editor für ausgewählte Einstellungen, Geheimnisse maskiert. Der schnellste Weg zu sehen, warum sich ein Server anders verhält als ein anderer. |

`install.ps1 -Interactive` fragt außerdem nach Auditor- und Admin-Gruppe, einem zentralen Audit-Ordner und der Controller-Erkennung und schreibt sie in die erste `sss.config.json` (dasselbe wie `-AuditorGroup`, `-AdminGroup`, `-AuditShare`, `-Discovery`).

## Allgemein

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Provider` | `Mock` | `Citrix` für eine echte Umgebung. `Mock` liefert Demodaten und zeigt einen Hinweis. |
| `RefreshSeconds` | `30` | Intervall der automatischen Aktualisierung der Oberfläche. |
| `StoreFrontUrl` | `""` | Optionale absolute `http(s)`-Adresse; die Oberfläche zeigt dann einen Link „StoreFront öffnen“ (zum Starten oder Wiederverbinden von Sitzungen). |
| `Shadow:Enabled` | `true` | Der Knopf **Fernunterstützung** für den Helpdesk: SSS prüft Rechte, Grund und Besitzer, protokolliert (`shadow`) und übergibt den Link an den Starter auf dem Helpdesk-PC, der `mstsc /shadow` ausführt. Er erscheint nur, wenn auch `Citrix:Processes:Enabled` an ist (die Windows-Sitzungsnummer wird auf dem VDA gelesen). Siehe [SHADOW.de.md](SHADOW.de.md). |
| `Shadow:AllowLevel1`, `AllowLevel2`, `AllowLevel3` | `true` | Welche Helpdesk-Stufe ihn nutzen darf; mit `false` schaltest du ihn für diese Stufe ab. |
| `Shadow:Control` | `true` | `true`: Der Helpdesk darf Maus und Tastatur übernehmen (der Benutzer wird immer vorher gefragt); `false`: nur ansehen. |
| `Overlap:Enabled` | `true` | Der Hinweis auf **parallele Sitzungen** eines Benutzers (Tipp-Karte in der Benutzer- und der Helpdesk-Ansicht, Liste in Insights). Siehe [PARALLEL.de.md](PARALLEL.de.md). |
| `Overlap:Days` | `7` | Wie viele Tage zurück Sitzungen verglichen werden (1 bis 30). |
| `Overlap:MinMinutes` | `0` | Kürzere Überschneidungen werden ignoriert; `0` zeigt jede Überschneidung. |
| `Overlap:SameDeliveryGroupOnly` | `false` | `true`: nur Sitzungen derselben Delivery Group zählen; `false`: andere werden ebenfalls gezeigt, als Hinweis formuliert. |
| `Overlap:IgnoreDeliveryGroups` | `[]` | Delivery Groups, in denen Parallelnutzung unschädlich ist; Überschneidungen mit einer davon werden ignoriert. |
| `PathBase` | keiner | Anwendungspfad für lokale Läufe hinter einem Präfix. Hinter dem IIS setzt ihn das ASP.NET Core Module; leer lassen. |

## Authentifizierung (`Sss:Auth`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Mode` | `Iis` | `Iis` = die Windows-Authentifizierung des IIS erkennt den Benutzer (Produktion). `Dev` = fester Demo-Benutzer, nur erlaubt bei `ASPNETCORE_ENVIRONMENT=Development`. |
| `DevUserName`, `DevUserSid`, `DevIsHelpdesk`, `DevRoles` | Demowerte | Nur im Entwicklungsmodus. `DevRoles` ist eine Liste wie `"L2,Auditor"` (`L1`, `L2`, `L3`, `Auditor`, `Admin`). |

## Helpdesk (`Sss:Helpdesk`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Group` | `""` | AD-Gruppe (`DOMÄNE\Gruppe`), deren Mitglieder alle Helpdesk-Rechte haben (Stufe 3: Benutzer suchen, Sitzungen sehen und abmelden, Nachrichten senden, Prozesse, Profil, Expertenansicht, Status). Bleibt für bestehende Installationen; feinere Stufen stehen in `Sss:Roles`. Wird beim Start in eine SID aufgelöst; gelingt das nicht, gibt die Gruppe nichts frei. |
| `ReasonRequired` | `false` | Mit `true` für jedes Abmelden, jede Nachricht, Prozessliste, jedes Profil, Prozess-Beenden und Abschließen einer Problemmeldung durch den Helpdesk eine Ticketnummer oder einen Grund verlangen (beliebiger Text, wird nicht geprüft); er steht im Audit-Protokoll. Siehe [Rollen](ROLES.de.md#ticketnummer-oder-grund-optional-auf-wunsch-pflicht). |
| `BulkAlertThreshold` | `5` | Eine Helpdesk-Anfrage, die so viele Sitzungen oder mehr abmeldet, schreibt zusätzlich das Ereignis `alert:bulk-logoff`. 0 = aus. |
| `MaxSessions` | `1000` | Obergrenze der farmweiten Sitzungsübersicht. |
| `MessageTitle` | `IT Helpdesk` | Titel der Nachrichten, die an eine Sitzung gesendet werden. |

## Rollen (`Sss:Roles`)

AD-Gruppen (`DOMÄNE\Gruppe`) für `Level1Group`, `Level2Group`, `Level3Group`, `AuditorGroup` und `AdminGroup`; standardmäßig alle leer. Was jede Rolle darf: [Rollen](ROLES.de.md).

## Citrix (`Sss:Citrix`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Controllers` | `[]` | Hostnamen der Delivery Controller, der Reihe nach probiert (Failover). Pflicht bei `Provider = Citrix`. Nur Buchstaben, Ziffern, `.`, `_`, `-`. |
| `Discovery` | aus | Findet alle Controller der Site von einem aus: `Enabled`, `Bootstrap`, `RefreshMinutes` (15), `AllowedSuffixes`, `IncludeInactive`. Siehe [Controller](CONTROLLERS.de.md#erkennung). |
| `Balancing` | `Failover` | `Strategy` (`Failover`, `RoundRobin`, `LeastLatency`), `Preferred` (Controller oder Zonen), `FailureThreshold` (3), `OpenSeconds` (30). Siehe [Controller](CONTROLLERS.de.md#anfragen-verteilen). |
| `Workers` | `2` | Vorgewärmte PowerShell-Worker (1-16). Jeder hält das geladene Citrix-Snap-in (etwa 60-100 MB). |
| `RequestTimeoutSeconds` | `20` | Zeitlimit einer Broker- oder Monitor-Anfrage. |
| `PowerShellPath` | `powershell.exe` | Windows-PowerShell-5.1-Host mit den Citrix-Snap-ins. |
| `WorkerScript` | neben der App | Pfad zu `sss-broker-worker.ps1`. Nur für Tests ändern. |
| `SnapinOverride` | keiner | Testhaken (Attrappen-Cmdlets). Außerhalb der Entwicklungsumgebung abgelehnt. |

### Monitor (`Sss:Citrix:Monitor`)

Verlauf, Qualitätsdaten und Expertenansicht kommen vom Monitor-OData-Dienst (der Datenquelle von Director).

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `true` | `false` = nur Live-Sitzungen und Abmelden, kein Verlauf, keine Qualität, keine Expertenansicht. |
| `UseHttps` | `true` | Schema der abgeleiteten Adressen. `false`, wenn der Monitor-Dienst nur über `http://` antwortet (siehe [Monitor über HTTPS](MULTI-SERVER.de.md#monitor-über-https)). |
| `BaseUrl` | abgeleitet | Eine feste Adresse, z. B. `https://ddc01.corp.local/Citrix/Monitor/OData/v4/Data/`. Hat Vorrang vor der abgeleiteten. |
| `BaseUrls` | abgeleitet | Eine Adresse pro Controller, der Reihe nach probiert. Standard: `{Schema}://{Controller}/Citrix/Monitor/OData/v4/Data/` für jeden Eintrag von `Controllers`. |
| `MetricsDateField` | `CollectedDate` | Eigenschaft von `SessionMetrics`, die die neueste Messung bestimmt. |
| `IcaRttField` | `IcaRttMS` | Eigenschaft mit der ICA-Laufzeit in ms. |
| `BandwidthField` | `OutputBandwidthAvailable` | Eigenschaft mit der Bandbreite zum Client (bit/s bei CVAD 2507). |
| `BandwidthDivisor` | `1000` | Rechnet das Bandbreitenfeld in kbit/s um. |
| `MaxPages` | `5` | Obergrenze der OData-Seiten, denen pro Abfrage gefolgt wird. |

Die Feldnamen sind auf CVAD 2203, 2402, 2507 und 2607 mit `Test-SssCitrix.ps1` geprüft. Feldnamen müssen einfache Bezeichner sein (sie landen in einer Abfrage).

### Prozesse (`Sss:Citrix:Processes`)

Anwendungen und Prozesse einer Sitzung anzeigen und beenden sowie Profiltyp und Größe lesen. Standardmäßig aus. Braucht den JEA-Endpunkt auf den VDAs; siehe [Anwendungen und Prozesse beenden](PROCESSES.de.md).

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `false` | Schaltet die Funktion ein (der Knopf „Prozesse“ erscheint in der Expertenansicht). |
| `Configuration` | `SSS.Processes` | Name der JEA-Sitzungskonfiguration auf den VDAs (`Install-SssJea.ps1 -ConfigurationName`). |
| `Audience` | `All` | `All` = Benutzer für die eigenen Sitzungen und das Helpdesk; `Helpdesk` = nur Helpdesk. |
| `TimeoutSeconds` | `60` | Zeitlimit einer Prozessanfrage (die Verbindung zum VDA ist langsamer als ein Broker-Aufruf). |
| `ProfileInfo` | `true` | Zeigt Profiltyp und Größe in der Expertenansicht (Knopf „Profiltyp und Größe ermitteln“). Nutzt denselben JEA-Endpunkt, braucht also `Enabled = true`. |
| `ProfileScanSeconds` | `20` | Zeitlimit des Profilordner-Scans auf dem VDA; `0` = nur Typ, keine Größe. |
| `LiveMetrics` | `true` | Liest Latenz und Bandbreite einer aktiven Sitzung live auf ihrem VDA und zeigt sie dort, wo der Citrix Monitor keinen Wert hat. Nutzt denselben JEA-Endpunkt, braucht also `Enabled = true`. |
| `LiveSeconds` | `15` | Sekunden zwischen zwei Live-Messungen derselben Sitzung (10 bis 300). Innerhalb dieser Zeit bekommen alle denselben Messwert. |

## Qualitätsschwellen (`Sss:Quality`)

Ampeln in der Sitzungsliste. Werte ab *Warn* werden gelb, ab *Crit* rot (Bandbreite: ab und darunter).

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `RttWarnMs` / `RttCritMs` | `80` / `150` | ICA-Laufzeit, „Ihr Gerät & Netzwerk“. |
| `BandwidthWarnKbps` / `BandwidthCritKbps` | `1500` / `400` | Verfügbare Bandbreite (niedriger ist schlechter). |
| `LogonWarnSeconds` / `LogonCritSeconds` | `45` / `90` | Anmeldedauer, „Rechenzentrum & VDA“. |
| `LoadWarn` / `LoadCrit` | `7000` / `9000` | Lastindex der Maschine (0-10000). |

## Ratenbegrenzung (`Sss:RateLimit`)

Pro Benutzer (pro IP, wenn kein Benutzer bekannt ist), pro Server.

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `LogoffRequestsPerMinute` | `10` | Abmelden und Prozess-beenden-Anfragen. |
| `ReadRequestsPerMinute` | `120` | Sitzungen auflisten, Details, Prozesslisten, CSV-Export. |
| `HelpdeskRequestsPerMinute` | `60` | Alle Helpdesk-Aufrufe pro Helpdesk-Benutzer. |

## Audit (`Sss:Audit`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Directory` | `logs` | Ordner des Audit-Protokolls; relative Pfade beziehen sich auf den Anwendungsordner. Die App-Pool-Identität braucht dort *Ändern*. |
| `PerServerFiles` | `false` | `true` = `audit-YYYYMMDD-SERVER.jsonl`, damit mehrere Server in einen gemeinsamen Ordner schreiben können. |
| `OpsStream` | `true` | Warnungen und Fehler von SSS selbst kommen in einen zweiten Strom `ops-YYYYMMDD.jsonl` und über dieselben Ziele. |
| `RetentionDays` | `0` | Lokale Dateien löschen, die älter sind, sobald jedes Ziel sie passiert hat. 0 = behalten. |
| `Sinks` | keine | Zentrale Ziele: `Unc`, `Syslog`, `Http`, `Snmp` (jeweils eine Liste). Jedes Ziel hat `Enabled`, `Name`, `Streams`, `Include`, `OnlyProblems`, `BatchSize` und eigene Schlüssel. Alles steht in [Audit-Protokoll und zentrales Logging](AUDIT.de.md#ziele). |

Format und Felder: [Audit-Protokoll](AUDIT.de.md#der-eintrag).

## Datenschutz (`Sss:Privacy`)

Standardmäßig sieht der Helpdesk alles. Jede Option macht es strenger; welche ihr braucht, klärt ihr mit dem Datenschutzbeauftragten und, falls vorhanden, dem Betriebsrat.

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `UserNamesInInsights` | `true` | Benutzernamen in Insights: Auffälligkeiten, Abstürze, Fehler, getrennte und parallele Sitzungen, Maschinenseite, Tendenz. `false` = „••• 1“ statt des Namens, ohne Knopf zum Benutzer und ohne Gerätenamen. |
| `UserNamesOnMap` | `true` | Benutzer- und Gerätenamen auf der Karte. `false` = stattdessen „••• 1“. |
| `UserNamesInTrend` | `true` | Tageswerte je Benutzer speichern (Anmeldungen, Anmeldezeit, Fehler, Abstürze) und zeigen, wer immer wieder Probleme hat. `false` = über Benutzer wird nichts gespeichert, Vorhandenes wird gelöscht. |
| `TrendUserDays` | `90` | Die Tageswerte der Benutzer werden nach so vielen Tagen gelöscht (7 bis 400). |
| `TrendMinPeople` | `1` | Die Tendenz speichert eine Maschine oder Bereitstellungsgruppe nur einzeln, wenn mindestens so viele Personen sie an einem Tag benutzt haben (1 bis 100). `1` = alle. Mit `3` verrät ein persönlicher PC nicht, wann sein Besitzer gearbeitet hat. |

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

Bei `UserNamesInInsights: false` blendet SSS die Audit-Ereignisse aus der Insights-Zeitleiste aus. Auditoren können die Originaleinträge weiterhin im Audit-Protokoll lesen.

SSS prüft die Aufbewahrung von Meldungen und Trenddaten beim Start und danach stündlich, solange die Anwendung läuft. Das gilt auch bei deaktivierter Funktion und ohne Monitor-Verbindung. Der Reiter **Status** zeigt pro zuständigem Server den Zeitpunkt der Bereinigung in UTC oder einen Fehler. Im Demomodus erzeugt SSS die Trenddaten im Speicher.

Änderungen gelten nach einem Neustart des App-Pools. Strengere Werte entfernen auch, was die Tendenz schon gespeichert hat, bei der nächsten Bereinigung; gelockerte lesen es nach, soweit der Monitor es noch hat. Sitzungsliste, Helpdesk-Suche, die Seite eines Benutzers, Problemmeldungen und Audit-Protokoll arbeiten immer mit Namen. Verwandt: `Sss:Environment:LocationHistoryDays` (wie weit Standorte zurückreichen, `0` = nur live), `Sss:Audit:RetentionDays`, `Sss:Reports:RetentionDays`, `Sss:Trend:RetentionDays`.

## Datenordner (`Sss:DataDirectory`)

Standard `data` neben der Anwendung. Enthält, was SSS zwischen Neustarts behält: die Weiterleitungs-Positionen der Audit-Ziele, die zwischengespeicherte Controller-Liste, die Ausleit-Markierung und die Tageswerte der Tendenz. Die App-Pool-Identität braucht *Ändern* (`install.ps1` setzt es). Bleibt bei Updates erhalten.

## SSS-Server (`Sss:Instances`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Directory` | `""` | Gemeinsamer Ordner, den jeder SSS-Server beschreiben kann; jeder Server meldet sich dort und liest die anderen. Leer = einzelner Server. |
| `Expected` | `[]` | Computernamen aller SSS-Server. Ein genannter Server, der sich nicht meldet, ist `missing`, ein meldender, der nicht genannt ist, `unexpected`. |
| `HeartbeatSeconds` | `60` | Wie oft sich ein Server meldet. |
| `StaleSeconds` | `180` | Ein Server, der so lange nicht gemeldet hat, gilt als nicht laufend. |

Siehe [Serverliste und Konfiguration](MULTI-SERVER.de.md#serverliste-und-konfiguration).

## Umgebung (`Sss:Environment`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Locations` | `[]` | Ihre Standorte: eine Liste aus `{ "Name": "...", "Networks": [ "10.20.0.0/16", ... ] }`. Der Reiter Umgebung zählt Sitzungen je Standort; das genaueste Netz gewinnt. Drei weitere Schlüssel bringen ein Netz auf die [Karte](MAP.de.md): `Country` (englischer Name oder zweistelliger Code), `City` und `Kind` (`Office`, `Home`, `Vpn` oder `Other`), angezeigt bei den letzten Standorten eines Benutzers. |
| `Locations[].Latitude`, `Locations[].Longitude` | – | Optionale Standortkoordinaten als Zahlenpaar in Dezimalgrad (−90 bis 90, −180 bis 180). |
| `OfflineGeoIp` | `false` | Lokale IP-Schätzung mit `geo/city.mmdb` im Datenordner. [Installation und Grenzen](MAP.de.md). |
| `PreferOfflineGeoIp` | `false` | Bei aktivem `OfflineGeoIp` einen Treffer der öffentlichen Client-IP vor dem Citrix-Ort verwenden. |
| `LocationHistoryDays` | `30` | Wie viele Tage Karte und letzte Standorte eines Benutzers zurückreichen (0 bis 30). 0 = nur Live-Sitzungen. Das zeigt, wo Menschen waren: mit dem Datenschutzbeauftragten abstimmen. |
| `MinClientVersion` | `{}` | Älteste akzeptierte Workspace-App-Version je Plattform (`"*"` = jede andere Plattform). Ältere Clients werden im Reiter Umgebung markiert, ihre Benutzer bekommen einen Hinweis. Leer = keine Prüfung. |
| `HintOutdatedClient` | `true` | Dem Benutzer den Hinweis zeigen, wenn die eigene Workspace-App unter dem Minimum liegt. |

Details und Datenschutzhinweise: [Umgebung](ENVIRONMENT.de.md). Die Feldnamen von Client-Version und Plattform im Monitor sind `Sss:Citrix:Monitor:ClientVersionField` und `ClientPlatformField`.

## Benachrichtigungen (`Sss:Alerts`)

Beschreibung und Beispiele zu diesem und den nächsten beiden Abschnitten: [Benachrichtigungen und Problemmeldungen](NOTIFICATIONS.de.md).

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `false` | Die Umgebung beobachten und Probleme an die Ziele aus `Sss:Notify` melden. |
| `CheckSeconds` | `120` | Sekunden zwischen zwei Prüfungen (60 bis 3600). |
| `ConfirmMinutes` | `5` | Ein Problem wird gemeldet, wenn es so lange anhält, und als behoben, wenn es ebenso lange weg ist. 0 = sofort. |
| `Kinds` | `[]` | `Registration`, `Logon`, `Load`, `Failures`, `Citrix`. Leer = alle. |
| `MinLogons` | `5` | Langsame Anmeldungen zählen erst ab so vielen Anmeldungen einer Bereitstellungsgruppe in der letzten Stunde. |
| `FailuresPerHour` | `10` | Ab so vielen Verbindungsfehlern in einer Stunde wird gemeldet. 0 = nie. |

## Ziele der Nachrichten (`Sss:Notify`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Language` | `en` | Sprache der Nachrichten: `en` oder `de`. |
| `Webhooks` | `[]` | Liste aus `Name`, `Url` (geheim, am besten in `sss.local.json`), `Format` (`Teams` = adaptive Karte für einen Teams-Workflow, `Text` = `{"text": "..."}` für Slack, Mattermost und andere) und `Topics` (`Alerts`, `Reports`; leer = beides). |
| `Mail:Host`, `Mail:Port` | `""`, `25` | Mailserver. Leer = keine E-Mail. |
| `Mail:StartTls` | `true` | Mit STARTTLS verschlüsseln. Port 465 wird nicht unterstützt. |
| `Mail:From`, `Mail:To` | `""`, `[]` | Absender und Liste der Empfänger. |
| `Mail:UserName`, `Mail:PasswordFile` | `""` | Anmeldung, falls der Mailserver eine verlangt. Das Kennwort wird aus der Datei gelesen. |
| `Mail:Topics` | `[]` | `Alerts`, `Reports`; leer = beides. |

## Gesamtblick und Tendenz (`Sss:Trend`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `true` | Wenige Zahlen je Tag sammeln und in Insights „Gesamtblick und Tendenz“ zeigen. |
| `RetentionDays` | `400` | Die Tageswerte werden nach so vielen Tagen gelöscht (30 bis 1100). |
| `FailuresWarn` | `5` | Ab so vielen Verbindungsfehlern je 100 Anmeldungen verlangt die Tendenz Aufmerksamkeit (0,5 bis 100, `0` = keine Grenze). Es zählen nur Fehler, nach denen der Benutzer nicht innerhalb von 15 Minuten hineinkam. |

Die Zahlen liegen im Ordner `trend` des Datenordners, bei mehreren Servern in dem von `Sss:Instances:Directory`; dort schreibt sie ein Server. Was über einzelne Personen gespeichert wird: [Datenschutz](#datenschutz-sssprivacy). Details: [Insights](INSIGHTS.de.md#gesamtblick-und-tendenz).

## Problemmeldungen (`Sss:Reports`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `false` | Benutzer sehen den Knopf *Problem melden*. |
| `Directory` | `""` | Ordner der Meldungen. Leer = `reports` im Datenordner. Mehrere Server brauchen einen gemeinsamen Ordner. |
| `RetentionDays` | `14` | Meldungen werden nach so vielen Tagen gelöscht (1 bis 365). |
| `MaxPerUserPerDay` | `10` | Meldungen, die ein Benutzer in 24 Stunden senden kann. |

## Metriken (`Sss:Metrics`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `false` | Stellt `GET /metrics` bereit (Prometheus-Textformat, keine personenbezogenen Daten). Der IIS muss für den Pfad anonymen Zugriff erlauben (`install.ps1 -MetricsEndpoint`). |
| `AllowedIps` | `[]` | Adressen oder Netze (`10.0.5.0/24`), die es lesen dürfen. Der Server selbst darf immer. |

## Health-Probe (`Sss:Health`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Enabled` | `true` | Stellt `GET /healthz` für Load Balancer bereit. Der IIS muss für genau diesen Pfad anonymen Zugriff erlauben (`install.ps1 -HealthEndpoint`). Details: [Betrieb](OPERATIONS.de.md#health-probe-für-load-balancer). |

## Mehrere Server (`Sss:DataProtection`)

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `KeyDirectory` | `""` | Gemeinsamer Ordner für den Schlüsselring, damit CSRF-Tokens eines Servers von den anderen akzeptiert werden. Leer = Schlüssel bleiben auf dem Server. |
| `ProtectToSid` | `""` | Optionale SID (z. B. der gMSA), für die die Schlüssel mit DPAPI-NG verschlüsselt werden. Nur Windows. Ohne `KeyDirectory` liegen die Schlüssel in `data\keys` und werden automatisch mit DPAPI (Computerbereich) verschlüsselt. |

Mehr zu Setups mit mehreren Servern: [Mehrere Controller und Server](MULTI-SERVER.de.md).

## Protokollierung

Standard-Protokollierung von ASP.NET Core, konfiguriert in `appsettings.json` unter `Logging`. Die Standardstufe ist `Warning`; unbekannte Konfigurationsschlüssel, HTTP-Zugriff auf den Monitor und Worker-Probleme werden dort protokolliert. Im IIS landet die Ausgabe nur bei Startfehlern im Windows-Ereignisprotokoll (ASP.NET Core Module); für die volle Konsolenausgabe `stdoutLogEnabled` in `web.config` vorübergehend aktivieren.

Die HTTP-Warnung beim Start bleibt im Anwendungsprotokoll, im Status und in den Prüfskripten sichtbar. Sie wird nicht mehr in den Ops-Stream der Audit-Ansicht und damit auch nicht an dessen Ziele weitergeleitet. Bestehende Einträge bleiben erhalten.

## Konfiguration im Portal bearbeiten

1. Setze `Sss:Roles:AdminGroup` in der Serverkonfiguration, starte den IIS-App-Pool neu und öffne **Status → Wirksame Konfiguration → Konfiguration bearbeiten** als Mitglied der Gruppe. Die Expertenansicht zeigt die aktuell geladenen Werte und ihre Quelle.
2. Öffne eine Gruppe, etwa **Standorte und Netzwerke**. Ändere einen Wert oder wähle **Zeile hinzufügen** bzw. **Zeile löschen** für unter anderem Controller, Netze und Standorte. **Eintrag aus Datei entfernen** löscht die Option aus ihrer Zieldatei. Danach kann ein Wert aus einer anderen Quelle oder der Standard greifen. **Standard** setzt den eingebauten Wert als Entwurf. Die Vorschau zeigt den Entwurf pro Zieldatei. Berechtigungen, Zugangsdaten, Webhook-Adressen, umgebungsverwaltete Werte und aus mehreren Quellen zusammengesetzte Listen pflegst du auf dem Server.
3. Bearbeite pro Speichervorgang eine Datei. Beim Speichern wird JSON neu formatiert und Kommentare werden entfernt. Wähle **Prüfen**, prüfe die Vorschau und wähle **Speichern** mit Begründung, sofern konfiguriert. Wähle **Aktivieren** für den Neustart. Bei einer externen Änderung kannst du den Dateistand prüfen und den IIS-App-Pool manuell neu starten. Ungültige Dateien zuerst auf dem Server korrigieren.
4. Mit **Änderungen als JSON** exportierst du nur die geänderten Optionen. Übernimm sie in die angezeigte Zieldatei. `null` markiert eine zu entfernende Option. Sichere die Originaldatei, prüfe sie mit `Test-SssConfig.ps1` und starte den App-Pool neu. Ersetze die Datei nie durch das Fragment.

Vor dem Aktivieren der Schreibrechte Konfiguration und Schlüssel separat sichern. Führe `.\install.ps1 -Update -ConfigEditor` mit deinen IIS-Parametern als Administrator aus. Das gewährt der Pool-Identität Änderungsrechte auf die **gesamten vorhandenen Dateien** `sss.config.json` und `sss.local.json`. Gibt es keine lokale Datei, leg sie bei Bedarf als Administrator an, bevor du den Schalter ausführst. Der Installer schützt `<DataDirectory>\config-editor` für Administratoren, SYSTEM und die Pool-Identität. Bei einem Datenverzeichnis auf einem anderen Laufwerk richtet er zusätzlich das geschützte Verzeichnis `<Installationsordner>.editor-stage` für die atomare Dateierneuerung ein. Das Portal zeigt je Datei und für Sicherung, Schlüssel und Audit den ermittelten Zugriff an.

Die **Konfigurationshistorie** zeigt Zeitpunkt, Person, Vorgangs-ID und veränderte Felder. Vergleiche einen Stand mit dem Dateistand oder mit einer anderen Sicherung derselben Datei. Die Wiederherstellung setzt die betroffenen Felder zurück. Für den unmittelbar passenden Vorgänger kann SSS die ursprüngliche Datei bytegenau zurückspielen. `Sss:ConfigHistoryLimit` begrenzt die Anzahl geschützter Stände (Standard 10, 1–50). `Sss:ConfigBackupRetentionDays` begrenzt die Aufbewahrung älterer Sicherungen (Standard 30 Tage, 1–365). Die unmittelbar zum Dateistand gehörige Rückfallsicherung bleibt bis zur Ablösung verfügbar. Dateibackups sind mit ASP.NET Data Protection geschützt. Halte den Schlüsselordner und eine unabhängige Sicherung für Startfehler vor. Halte Zugangsdaten aus Audit-Begründungen heraus.

### Verwaltete Konfiguration und Online-Versionsprüfung

Für den optionalen Modus setze `Sss:ManagedConfigEditor` in der administrativ gepflegten Konfiguration auf `true`. Führe für eine bestehende IIS-Installation `.\install.ps1 -Update -ManagedConfigEditor` aus. Der Installer schützt `<DataDirectory>\config` und `<DataDirectory>\config-editor-managed`. Er setzt die direkten Rechte des Pools an den vorhandenen Haupt- und lokalen Konfigurationsdateien auf Lesen. Prüfe im Sicherheitsstatus, ob über weitere Gruppen oder geerbte ACLs Schreibzugriff besteht. Die Admin-Gruppe bleibt für den Editor erforderlich.

`<DataDirectory>\config\sss.managed.json` hat Vorrang für die dort ausdrücklich erlaubten betrieblichen Skalare. Dazu gehören das Aktualisierungsintervall, Helpdesk-Anzeigegrenzen, Qualitätsgrenzwerte, der Client-Hinweis und ausgewählte Einstellungen zu parallelen Sitzungen. Rollen, Zugangsdaten, Controller, Netzwerklisten, Datenschutz-, Audit- und Online-Optionen bleiben in der administrativ gepflegten Konfiguration. SSS prüft die verwaltete Datei bei jedem Start und bei der Rollout-Validierung. Ungültige Inhalte blockieren den Start. Sichere die Datei separat und korrigiere sie als Administrator bei gestopptem Pool. Die bisherige Sicherungshistorie bleibt im ursprünglichen Sicherungsordner. Der verwaltete Modus hat seine eigene Historie. Auf einer Farm gilt die verwaltete Datei je Knoten.

`Sss:OnlineReleaseCheck` ist standardmäßig `false`. Bei `true` kann ein Administrator unter **Status → Diagnose und Updates** per Klick die neueste stabile GitHub-Version prüfen. Der Server benötigt ausgehendes HTTPS zu `api.github.com`. Bei deaktivierter Option funktionieren Versionshinweise und die lokale SHA-256-Prüfung weiterhin offline.
