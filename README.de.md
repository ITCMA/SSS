# SSS – Session Self Service

[![Release](https://img.shields.io/github/v/release/ITCMA/SSS)](https://github.com/ITCMA/SSS/releases/latest)
[![CI](https://github.com/ITCMA/SSS/actions/workflows/ci.yml/badge.svg)](https://github.com/ITCMA/SSS/actions/workflows/ci.yml)
[![CodeQL](https://github.com/ITCMA/SSS/actions/workflows/codeql.yml/badge.svg)](https://github.com/ITCMA/SSS/actions/workflows/codeql.yml)
[![Lizenz](https://img.shields.io/github/license/ITCMA/SSS)](LICENSE)

[Update von 1.0.3 auf 1.0.5 und Rückkehr zur vorherigen Version](docs/OPERATIONS.de.md) · [Konfigurationseditor](docs/CONFIGURATION.de.md) · [Offline-Karte](docs/MAP.de.md)

[English version](README.md) · [Schnellstart](docs/QUICKSTART.de.md) · [Einrichtung](docs/SETUP.de.md) · [Bilder](docs/GALLERY.de.md) · [Changelog](CHANGELOG.md)

**Deine Benutzer lösen ihre Citrix-Probleme selbst, in Sekunden. Dein Helpdesk sieht mit einem Klick, *warum* eine Sitzung langsam ist.**

SSS ist ein kleines, schnelles Web-Portal für **Citrix Virtual Apps and Desktops (CVAD)**. Benutzer melden sich mit ihrem Windows-Konto an und sehen **nur ihre eigenen Sitzungen**: wie gut jede ist (Ampeln), was vorher lief (Verlauf) und einen **Abmelden**-Knopf, der funktioniert. Der Helpdesk bekommt obendrauf die Tiefenansicht: Anmelde-Wasserfall, Leistungsdiagramme, Profilanalyse mit Empfehlungen und Zugriff auf Prozesse. Kein Agent, keine Datenbank, keine Software auf den Clients, eine einzige IIS-Anwendung.

<p align="center">
  <img src="docs/img/overview-light.png" alt="Selbstbedienung: Übersicht mit Qualitäts-Ampeln" width="49%">
  <img src="docs/img/map-light.png" alt="Weltkarte der Live-Sitzungen mit Suche" width="49%">
</p>
<p align="center"><em>Demodaten: die Übersicht eines Benutzers und die Weltkarte des Helpdesks. <a href="docs/GALLERY.de.md">Mehr Bilder</a></em></p>

> [!NOTE]
> **Status: stabil (1.0).** Durchgängig getestet auf Testfarmen mit Citrix Virtual Apps and Desktops **2203, 2402, 2507 und 2607 (LTSR)** (jeweils ein Delivery Controller). **Preview**, umgesetzt, aber noch nicht in einer echten Umgebung geprüft: [mehrere Delivery Controller und mehrere Webserver](docs/MULTI-SERVER.de.md), [Citrix Cloud](docs/CLOUD.de.md) und die Erkennung von Citrix Profile Management. Die Oberfläche ist auf Englisch und Deutsch verfasst; Französisch, Spanisch und Chinesisch sind **maschinell übersetzt** (Korrekturen willkommen). Ausprobieren geht ohne Citrix: Der eingebaute Demo-Modus braucht nur das .NET SDK. Was stabil bleibt: [Versionierung und Kompatibilität](docs/COMPATIBILITY.de.md).

## Für deine Benutzer: sich selbst helfen, mit einem Klick

Eine hängende Anwendung, ein zäher Desktop, eine Sitzung, die auf einem anderen Rechner offen blieb: Heute ist das ein Ticket. Mit SSS öffnet der Benutzer eine Seite und sieht, was los ist.

- **Alle eigenen Sitzungen auf einen Blick**: Desktops und Apps, aktiv oder getrennt, wo sie laufen, seit wann, von welchem Gerät.
- **Sitzungsqualität mit Ampeln**, getrennt nach *Ihr Gerät & Netzwerk* (Latenz, Bandbreite) und *Rechenzentrum & VDA* (Anmeldezeit, Serverlast), mit einem Tipp in einfacher Sprache („Hohe Latenz: WLAN, VPN oder Entfernung zum Rechenzentrum prüfen“). Farben haben immer ein Symbol und ein Wort dabei. Fehlt dem Monitor die Latenz, liest SSS sie **live auf dem VDA** (mit eingerichtetem VDA-Zugriff).
- **Verlauf** der letzten Stunde, des Tages, der Woche oder des Monats: was lief, wie lange, wie gut.
- **Abmelden** einer hängenden Sitzung, aller getrennten oder aller, jeweils mit Bestätigung. Einen „Trennen“-Knopf gibt es bewusst nicht.
- **Nur eigene Sitzungen**, auf dem Server abgesichert (siehe Sicherheit). Filter, Sortierung, CSV-Export, heller und dunkler Modus, handytauglich, per Tastatur und Screenreader bedienbar, auf Deutsch, English, Français, Español und 中文.
- Optionaler Link zu StoreFront, um den Desktop neu zu starten.

## Für deinen Helpdesk: die Diagnose in einem Dialog

Mitglieder der AD-Gruppen der [Rollen](docs/ROLES.de.md) bekommen einen **Helpdesk**-Reiter und eine **Experten-Ansicht** mit allem, was Citrix weiß, ohne Director und ohne Fernzugriff auf die Sitzung.

<p align="center">
  <img src="docs/img/expert-light.png" alt="Experten-Ansicht mit Anmelde-Wasserfall und Leistungsdiagrammen" width="49%">
  <img src="docs/img/profile-light.png" alt="Profilanalyse mit Befunden und Ordnerbaum" width="49%">
</p>
<p align="center"><em>Anmelde-Wasserfall und Leistungsdiagramme; Profiltyp, Größe, Ordnerbaum und Befunde</em></p>
<p align="center">
  <img src="docs/img/overtime-light.png" alt="Verlauf: Latenz-, Bandbreiten-, Rechenzentrums- und Lastdiagramme einer Sitzung" width="49%">
</p>
<p align="center"><em>Verlauf: die Leistungsdiagramme einer Sitzung</em></p>

- **Benutzer finden** oder **alle Live-Sitzungen der Farm** auflisten; Sitzungen und Verlauf jedes Benutzers öffnen.
- **Rollen**: Stufe 1 sieht an, Stufe 2 meldet auch ab und sendet Nachrichten, Stufe 3 liest zusätzlich Prozesse und Profile anderer Benutzer; **Auditor** und **Admin** sind eigene Rollen. Für jede ändernde Aktion lässt sich eine **Ticketnummer oder ein Grund** eintragen (auf Wunsch als Pflicht).
- Sitzungen **abmelden** und eine **Nachricht an eine Sitzung** senden („bitte Arbeit speichern, der Server startet neu“).
- **Leistungsdaten und Diagramme** im Zeitverlauf: ICA-Laufzeit, verfügbare Bandbreite, Rechenzentrums-Latenz, mit Werten beim Überfahren, dazu Verbindungsverlauf sowie Fehler- und Trennungsgründe.
- **Anmelde-Wasserfall**: wohin die Anmeldezeit geht (Vermittlung, HDX-Verbindung, Authentifizierung, Gruppenrichtlinien, Anmeldeskripte, Profil laden, Shell). Der langsamste Schritt ist hervorgehoben, Zeit, die Citrix nicht aufschlüsselt, wird als solche gezeigt.
- **Profilanalyse, auf dem VDA gelesen**: lokal, servergespeichert, Citrix Profile Management oder **FSLogix**; Container- und Ordnergröße; ein **Ordnerbaum** wie bei TreeSize und die **größten Dateien**; Ordnerumleitung; FSLogix- und UPM-Einstellungen samt Ausschlüssen; dazu **Befunde mit Empfehlung** (Container fast voll, Outlook- oder Teams-Caches, persönliche Daten im Profil, fehlende Ausschlüsse, alte lokale Profile, ...).
- **Anwendungen und Prozesse beenden** einer Sitzung über einen eingeschränkten Endpunkt auf den VDAs (standardmäßig aus).
- **„Support-Info kopieren“** legt die wichtigsten Fakten einer Sitzung für ein Ticket in die Zwischenablage.
- **Insights-Reiter**: was heute anders ist als sonst, was jetzt Aufmerksamkeit braucht, Gesamtblick und Tendenz über 7, 30 oder 90 Tage, die letzten 24 Stunden auf einer Zeitachse, Bereitstellungsgruppen und Maschinen mit dem Grund ihres Status, Abstürze und Verbindungsfehler, eingeklappt darunter Auslastung, Startzeiten, Kosten und Änderungen ([docs/INSIGHTS.de.md](docs/INSIGHTS.de.md)). Benutzer sehen ihre eigenen Sitzungen als übersichtliche Karten.
- **Karte**: von wo sich Geräte verbinden, live oder über bis zu 30 Tage, mit den letzten Standorten eines Benutzers (Büro, Homeoffice, unterwegs). Orte kommen von Citrix oder aus den eigenen Netzen; nichts geht an einen Kartendienst ([docs/MAP.de.md](docs/MAP.de.md)).
- **Benachrichtigungen und Problemmeldungen** (optional): Teams, Chat oder E-Mail, wenn eine Maschine die Registrierung verliert oder Anmeldungen langsam werden, und ein Knopf, mit dem Benutzer ein Problem samt Diagnosedaten melden ([docs/NOTIFICATIONS.de.md](docs/NOTIFICATIONS.de.md)).
- **Umgebungs-Reiter** für Admins, mit Diagrammen und Tabellen: Workspace-App-Versionen und Plattformen aller Live-Sitzungen, Sitzungen je Standort, VDA-Maschinen nach Zustand und Agent-Version, die am häufigsten gestarteten Anwendungen, dazu ein Hinweis für Benutzer mit veraltetem Client.
- **Citrix Cloud (DaaS)**: ein Nur-Lese-Modus, der statt eines Delivery Controllers den Monitor-Dienst der Cloud liest ([docs/CLOUD.de.md](docs/CLOUD.de.md)), noch nicht gegen einen echten Mandanten getestet.
- **Statusseite** mit Live-Prüfungen statt Suche in der Ereignisanzeige; **Audit-Protokoll** für jede Suche, Ansicht, Abmeldung, Nachricht und Prozessaktion: wer was an wem getan hat, mit Hash-Kette, einem **Audit-Reiter** für den Auditor und Kopien an einen **zentralen Ort** (UNC-Ordner, Syslog/CEF, HTTP/SIEM, SNMP).

<p align="center">
  <img src="docs/img/insights-light.png" alt="Insights-Reiter mit Auffälligkeiten, Anmeldezeit je Gruppe und getrennten Sitzungen" width="49%">
  <img src="docs/img/environment-light.png" alt="Reiter Umgebung mit Diagrammen zu Plattformen, Standorten, VDA-Maschinen und Anwendungen" width="49%">
</p>
<p align="center"><em>Insights: was gerade auffällt; und der Umgebungs-Reiter</em></p>

## So funktioniert es

```mermaid
flowchart LR
  U["Benutzer und Helpdesk<br/>Browser"] -- "HTTPS, Windows-Anmeldung" --> S["SSS<br/>eine IIS-Anwendung"]
  S -- "Broker SDK" --> D["Delivery Controller<br/>Live-Sitzungen, Aktionen"]
  S -- "Monitor OData" --> M["Citrix Monitor<br/>Verlauf, Qualität"]
  S -. "JEA, optional" .-> V["VDA<br/>Prozesse, Profil, HDX, Live-Werte"]
  S --> A["Audit-Protokoll<br/>lokal und zentral"]
```

## Warum SSS

| | |
|---|---|
| **Leicht und schnell** | ASP.NET Core direkt im IIS. Keine Datenbank, kein Agent, nichts auf den Clients zu installieren, keine Cloud. Vorgewärmte PowerShell-Worker halten das Citrix-SDK geladen. Läuft neben Web Studio auf demselben Server. |
| **Sicher gebaut** | Die Identität kommt nur aus der Windows-Authentifizierung des IIS. Jede Aktion wird auf dem Server und noch einmal im Worker geprüft, ein Benutzer kann also keine fremde Sitzung anfassen. CSRF-Schutz, strenge Content-Security-Policy, Ratenbegrenzung, **keine Pakete von Drittanbietern**. [Bedrohungsanalyse](docs/THREAT-MODEL.de.md). |
| **Einfach zu betreiben** | Ein Dienstkonto (gMSA), ein Skript: `install.ps1`. `Test-SssSetup.ps1` prüft die Verdrahtung und nennt zu jedem Befund die Abhilfe. Updates rollen von selbst zurück, wenn die neue Version nicht antwortet. |
| **Bereit für größere Umgebungen** | Delivery Controller werden automatisch gefunden und lastverteilt, mehrere Webserver hinter einem Load Balancer (Health-Probe, Ausleiten, gemeinsamer Schlüsselring) mit **Serverliste und Prüfung auf Konfigurationsabweichung**, zentrales Audit-Protokoll, Rollen, Prometheus-Metriken, Versionsregel, Dokumentation auf Deutsch und Englisch. |
| **Einfach zu konfigurieren** | Ein JSON-Schema für die Editor-Vervollständigung, fertige Beispiele, `Test-SssConfig.ps1` zum Prüfen vor dem Einsatz und eine schreibgeschützte Ansicht der wirksamen Konfiguration mit der Herkunft jedes Werts. |

## Loslegen

**Demo ausprobieren (etwa zwei Minuten, ohne Citrix):**

```bash
git clone https://github.com/ITCMA/SSS.git && cd SSS
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 dotnet run --project src/Sss.Web
```

<http://localhost:5080> öffnen und an die Adresse `?shot=profile` oder `?shot=processes` hängen, um die Experten-Dialoge zu sehen. Braucht das [.NET 10 SDK](https://dotnet.microsoft.com/download).

**In deiner Citrix-Umgebung installieren:** das Zip von den [Releases](https://github.com/ITCMA/SSS/releases) laden, mit dem **[Schnellstart](docs/QUICKSTART.de.md)** beginnen (was wohin; die Fernunterstützung braucht `Register-SssShadow.ps1 -AllowedHostSuffix` auf jedem Helpdesk-PC) und dann der **[Einrichtungsanleitung](docs/SETUP.de.md)** folgen: Dienstkonto vorbereiten, `install.ps1` ausführen, mit `Test-SssSetup.ps1` und `Test-SssCitrix.ps1` prüfen. Was der Server braucht, steht in den [Voraussetzungen](docs/REQUIREMENTS.de.md).

## Sicherheit in Kürze

- Die Benutzeridentität kommt **ausschließlich** aus der Windows-Authentifizierung des IIS, nie aus Anfrageparametern.
- Jede Abmeldung, Nachricht und Prozessaktion wird serverseitig noch einmal gegen die eigenen Live-Sitzungen des Aufrufers geprüft, bevor etwas an Citrix geht; fremde oder unbekannte IDs werden abgelehnt und protokolliert.
- Anti-Forgery-Token, Ratenbegrenzung pro Benutzer, strenge CSP und Sicherheits-Header, keine Inline-Skripte, kein `innerHTML`.
- Der Helpdesk sind getrennte Endpunkte hinter einer AD-Gruppe; alles, was er tut, wird protokolliert.
- Der **HDX-Reiter** zeigt, was die Richtlinien in einer Sitzung erlauben (Laufwerke, Zwischenablage, Drucken, Audio, USB, Grafik) und was sie live nutzt ([Doku](docs/HDX.de.md)); der Helpdesk kann eine Sitzung direkt aus SSS spiegeln ([docs/SHADOW.de.md](docs/SHADOW.de.md)).
- Die Prozesssteuerung nutzt einen eingeschränkten JEA-Endpunkt mit fünf Befehlen und zeigt genau, was er kann und was nicht ([Doku](docs/PROCESSES.de.md#was-das-freigibt-und-was-nicht)).
- Details und Meldeweg: [SECURITY.md](SECURITY.md), [Bedrohungsanalyse](docs/THREAT-MODEL.de.md).

## Dokumentation

### Einrichten

| Seite | Inhalt |
|---|---|
| [Schnellstart](docs/QUICKSTART.de.md) | was wohin, Parameter, solide Grundkonfiguration |
| [Einrichtungsanleitung](docs/SETUP.de.md) | von null zu einem laufenden SSS: Dienstkonto, Installation, Anbindung, Helpdesk |
| [Voraussetzungen](docs/REQUIREMENTS.de.md) | Software, Konten, Citrix, Ports |
| [Konfigurationsreferenz](docs/CONFIGURATION.de.md) | jede Option mit Standardwert und Bedeutung |
| [Berechtigungen auf einen Blick](docs/PERMISSIONS.de.md) | wer braucht welches Recht, wo und warum |

### Nutzen

| Seite | Inhalt |
|---|---|
| [Insights](docs/INSIGHTS.de.md) | Auffälligkeiten, Gruppenvergleich, Benutzer-Verlauf, Karten |
| [Karte](docs/MAP.de.md) | live und bis 30 Tage, letzte Standorte eines Benutzers, eigene Netze, Datenschutz |
| [Benachrichtigungen und Problemmeldungen](docs/NOTIFICATIONS.de.md) | Teams, Chat, E-Mail; „Problem melden“ für Benutzer |
| [HDX-Reiter](docs/HDX.de.md) | Kanäle aus den Richtlinien, Live-Werte des VDA, Director-Link |
| [Fernunterstützung](docs/SHADOW.de.md) | Sitzung spiegeln aus SSS, Starter auf dem Helpdesk-PC |
| [Parallele Sitzungen](docs/PARALLEL.de.md) | Hinweis, wenn sich Sitzungen eines Benutzers überschneiden (gemeinsames Profil) |
| [Umgebung](docs/ENVIRONMENT.de.md) | Client-Versionen und Standorte, Hinweis bei veraltetem Client |
| [Bildergalerie](docs/GALLERY.de.md) | alle Bilder, mit einem Skript neu erzeugt |

### Betreiben und erweitern

| Seite | Inhalt |
|---|---|
| [Betrieb](docs/OPERATIONS.de.md) | Update, Health-Probe, Statusseite, Audit-Protokoll, Fehlersuche |
| [Rollen](docs/ROLES.de.md) | Helpdesk-Stufen, Auditor, Admin, optionale Ticketnummer |
| [Audit-Protokoll und zentrales Logging](docs/AUDIT.de.md) | wer hat was getan, Ziele (UNC, Syslog/CEF, HTTP, SNMP), Integrität |
| [Anwendungen, Prozesse und Profile](docs/PROCESSES.de.md) | der JEA-Endpunkt auf den VDAs, Einrichtung, Sicherheit |
| [Delivery Controller](docs/CONTROLLERS.de.md) | Erkennung, Lastverteilung, virtuelle Adresse |
| [Mehrere Controller und Server](docs/MULTI-SERVER.de.md) | Serverliste, Konfigurationsabgleich, Ausleiten, Load Balancer, Kerberos-Alias, Monitor über HTTPS |
| [Citrix Cloud](docs/CLOUD.de.md) | DaaS, nur lesend: Einrichtung, Grenzen |

### Verstehen und mitwirken

| Seite | Inhalt |
|---|---|
| [Architektur](docs/ARCHITECTURE.de.md) | Bausteine und Abläufe |
| [Datenquellen](docs/DATA-SOURCES.de.md) | woher die Daten kommen und wie die Qualität bewertet wird |
| [Versionierung und Kompatibilität](docs/COMPATIBILITY.de.md), [Changelog](CHANGELOG.md) | was stabil ist, wie du aktualisierst |
| [Bedrohungsanalyse](docs/THREAT-MODEL.de.md), [Sicherheitsrichtlinie](SECURITY.md) | was SSS schützt und wie du Probleme meldest |
| [Mitwirken](CONTRIBUTING.md) | Entwicklung, Tests, Bildschirmfotos |

## Roadmap

- [ ] Die Preview-Funktionen (mehrere Controller und Webserver, Citrix Cloud, Profile Management) und die zentralen Audit-Ziele in echten Umgebungen prüfen
- [ ] Mehrere Citrix-Sites in einer Ansicht
- [ ] Freundliches „Schließen“ einer Anwendung (braucht einen Helfer in der Sitzung des Benutzers)
- [ ] Engere eigene Citrix-Rolle für das Dienstkonto ([so leitest du sie her](docs/PERMISSIONS.de.md#die-rolle-enger-fassen-offen-vor-10))
- [ ] Citrix Cloud: Abmelden und Nachrichten über die DaaS-REST-API
- [ ] Langzeitverlauf (Wochen und Monate) mit einer optionalen kleinen Datenbank (SQL) zusätzlich zur Variante nur mit Dateien

<details>
<summary>Schon erledigt (12)</summary>

- [x] Citrix-Provider: Live-Sitzungen und Abmelden über das Broker-SDK (vorgewärmte Windows-PowerShell-5.1-Worker), Verlauf über Monitor-OData
- [x] Getestet auf CVAD 2203, 2402, 2507 und 2607 (ein Delivery Controller)
- [x] Helpdesk-Rolle (AD-Gruppe): Suche, Farm-Übersicht, Abmelden mit Grund, Nachricht an eine Sitzung, Audit
- [x] Experten-Ansicht mit Diagrammen, Anmelde-Wasserfall, Profilanalyse, Support-Info, StoreFront-Link, Statusseite, Setup-Prüfung
- [x] Einzelne Prozesse einer Sitzung beenden (JEA-Endpunkt auf den VDAs)
- [x] IIS-Installer mit automatischem Rückfall, Release-Builds über GitHub Actions
- [x] Rollen (Helpdesk-Stufen, Auditor, Admin), optionale Ticketnummer
- [x] Zentrales Audit-Protokoll mit Hash-Kette, Ziele (UNC, Syslog/CEF, HTTP, SNMP) und Audit-Reiter
- [x] Controller-Erkennung und Lastverteilung, Serverliste mit Abweichungsprüfung, Konfigurations-Schema und -Prüfung
- [x] Citrix-Cloud-Backend (DaaS), nur lesend ([Beschreibung](docs/CLOUD.de.md)), noch nicht gegen einen echten Mandanten getestet
- [x] Insights: Zeitleiste „Was hat sich geändert“, Gesundheitswert je Benutzer und Maschine, Auslastung der Maschinen, Anwendungsstartzeiten, Kostenansicht
- [x] Verfügbarkeit der Maschinen (7 Tage) aus dem Ausfallprotokoll des Monitors und Verbindungsweg je Tag, ohne eigene Datenbank

</details>

## Lizenz

[Apache License 2.0](LICENSE)

*Citrix ist eine Marke der Cloud Software Group, Inc. Dieses Projekt ist unabhängig und weder mit ihr verbunden noch von ihr unterstützt.*
