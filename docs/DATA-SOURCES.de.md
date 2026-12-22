# Datenquellen und Qualitätsbewertung

[English version](DATA-SOURCES.md)

SSS hat keine eigene Datenbank. Es fragt zwei Citrix-Quellen auf dem Delivery Controller ab und führt die Antworten zusammen.

```
Browser → IIS (Windows-Authentifizierung) → SSS
                                             ├─ Broker-SDK     → Live-Sitzungen, Abmelden, Nachrichten
                                             └─ Monitor-OData  → Verlauf, Qualitätswerte, Experten-Details
                                                (immer als Dienstkonto, nie als Benutzer)
```

## Live-Sitzungen, Abmelden, Nachrichten: Broker-SDK

- Dieselbe Quelle wie `Get-BrokerSession`: aktuell, direkt vom Broker Service.
- Das Broker-SDK gibt es nur als Windows-PowerShell-5.1-Snap-in. SSS hält **zwei vorgewärmte Worker-Prozesse** (`Citrix:Workers`), die das Snap-in einmal laden und über stdin/stdout ein kleines JSON-Protokoll sprechen. Operationen: `ping`, `list`, `listall`, `logoff`, `message`.
- Der Benutzer wird **in der Broker-Abfrage** gefiltert (`-UserSID`), nie nachträglich. Felder: Status (aktiv/getrennt), App oder Desktop, Delivery Group, Maschine, Startzeit, Leerlaufzeit, Client-Name und -Adresse, geöffnete Anwendungen.
- Abmelden ist `Stop-BrokerSession` (asynchron: „abgemeldet“ heißt „Abmeldung gestartet“). Nachrichten sind `Send-BrokerSessionMessage`. Beide prüfen den Besitzer der Sitzung im Worker erneut.

## Verlauf, Qualität, Experten-Ansicht: Monitor-OData v4

Dieselben Daten wie im Director (`/Citrix/Monitor/OData/v4/Data/`), gelesen mit dem Dienstkonto.

Netzwerkwerte einer laufenden Sitzung stammen aus `SessionMetrics` des Monitors; tragen diese keine verwertbare Latenz oder Bandbreite, nimmt SSS sie aus dem aktuellen Eintrag der Sitzung in `SessionMetricsLatest`. Der Wert 0 gilt als nicht gemessen. Ist beides leer, erfasst die Citrix-Umgebung den Wert nicht: Die Ampel bleibt *unbekannt*, und die Kurve sagt das.

| Bedarf | Abfrage |
|---|---|
| numerische Benutzer-ID | `Users?$filter=Sid eq '<sid>'` (30 Minuten gemerkt) |
| Live-Sitzungen + letzte Messung | `Sessions?$filter=UserId eq <id> and EndDate eq null` mit `Machine`, `DesktopGroup`, `CurrentConnection`, den letzten 10 `SessionMetrics`-Einträgen |
| Verlauf | `Sessions?$filter=UserId eq <id> and EndDate ge <Beginn>` (seitenweise, bis `MaxPages`) |
| Experten-Ansicht | genau die eine Sitzung über `UserId` **und** `SessionKey`, mit Maschine, Verbindung und bis zu 240 `SessionMetrics`-Einträgen; dazu `Connections`, `ConnectionFailureLogs`, `ApplicationInstances` dieser Sitzung |
| Helpdesk-Suche | `Users?$filter=contains(...)` |

Broker- und Monitor-Sitzungen werden über den **SessionKey** verbunden. Fällt Monitor aus, laufen die Live-Sitzungen weiter und die Oberfläche zeigt einen Hinweis; fällt der Broker aus, zeigt die Seite „Dienst vorübergehend nicht verfügbar“.

Die drei optionalen Datensätze der Experten-Ansicht gibt es nicht auf jeder Umgebung. SSS meldet einen fehlenden Satz als „von dieser Umgebung nicht geliefert“ und zeigt den Rest. `Test-SssCitrix.ps1` zeigt, welche deine Umgebung hat.

### Verbindungs-, Endpunkt- und VDA-Daten in der Experten-Ansicht

Neben der Sitzung und ihren Messwerten liest die Experten-Ansicht, wo die Site sie liefert (Prüfung im `$metadata`, sonst fehlt der Teil einfach):

- die **Verbindung** (Reiter Übersicht, „Verbindung“): Endpunktname, Adresse, Plattform und Workspace-App-Version, Standort, Netzwerktyp, Gateway (`ConnectedViaHostName`), Protokoll und Verschlüsselung, mit den Latenzen dazwischen (WAN, Rechenzentrum, Netzwerk, ICARTT) wie Directors Sitzungstopologie;
- **EndpointMetrics** (CPU, Speicher, GPU, WLAN-Signal und Durchsatz des Endgeräts) und **ResourceUtilization** der VDA-Maschine (CPU, Speicher in Prozent, Sitzungszahl) als Diagramme unter „Verlauf“;
- die **Insights** ([INSIGHTS.de.md](INSIGHTS.de.md)): alle Live-Sitzungen mit ihren neuesten Messwerten, die Sitzungen der letzten 7 Tage mit Anmeldedauer und Bereitstellungsgruppe, die Maschinen mit ihrem neuesten Lastindex und die Zahl der `ConnectionFailureLogs` und `SessionAutoReconnects` je Sitzung;
- die **Anmeldedetails**, die der Monitor getrennt führt: Benutzerinitialisierung und AppX-Schritte als weitere Schritte der Anmeldung, Profiltyp und -größe, die Zahl großer Dateien, die langsamsten Gruppenrichtlinien-Erweiterungen sowie das HDX-Protokoll mit MTU und der Gateway-Standort;
- den **Lastindex** der VDA-Maschine (0-10000), der wie die Anmeldedauer die zweite Ampel („Rechenzentrum & VDA“) speist;
- die **in der Sitzung gestarteten Anwendungen** (`ActiveApplicationLaunches`, `HistoricalApplicationLaunches`) mit Startdauer sowie **Anwendungsabstürze** (`ApplicationFaults`).

### Anmelde-Wasserfall

Die Expertenansicht zeichnet die Anmeldung als Balken auf einer gemeinsamen Zeitachse, damit der Schritt auffällt, der die Zeit frisst. Die Schritte stammen aus den Eigenschaften der `Connection`-Datensätze, die der Monitor zur Sitzung führt (bevorzugt die ursprüngliche Anmeldung, nicht ein späteres Wiederverbinden):

- jedes Paar `<Schritt>StartDate` / `<Schritt>EndDate` wird ein Balken mit gemessener Lage, zum Beispiel `Hdx`, `Gpo` (Gruppenrichtlinien), `LogOnScripts`, `ProfileLoad`, `Interactive` (Shell und Desktop);
- jede `<Schritt>Duration` ohne solches Paar (etwa `BrokeringDuration`, `AuthenticationDuration`) wird ein Balken mit bekannter Länge, aber **geschätzter Lage** (gestrichelt): Brokering endet dort, wo die Anmeldung beginnt, andere Schritte folgen der HDX-Verbindung;
- Zeit innerhalb der Anmeldung, die kein Schritt erklärt (Verbindungsaufbau, Authentifizierung, Sitzungsstart ...), erscheint als grauer Balken „Vom Monitor nicht aufgeschlüsselt“, damit eine Pause im Diagramm als fehlende Daten und nicht als Leerlauf erkennbar ist. Alle Positionen sind die Zeitstempel, die der Monitor liefert, bezogen auf `LogOnStartDate`; Schritte können sich überlappen, etwa Gruppenrichtlinien und Shellstart;
- das Gesamtfenster `LogOnStartDate`/`LogOnEndDate` und die `LogOnDuration` der Sitzung sind der Rahmen, keine Schritte.

SSS legt über dieses Muster hinaus keine Feldnamen fest, neue Citrix-Versionen erscheinen also von selbst. Liefert eine Site keine Schrittdaten, erscheint kein Wasserfall; `Test-SssCitrix.ps1` listet die `Connection`-Eigenschaften und nennt, welche Schritte deine Site liefert. Der längste gemessene Schritt wird mit seinem Anteil an der Anmeldung hervorgehoben. Schritte, die ganz innerhalb eines längeren Schritts liegen, stehen darunter (Gruppenrichtlinien und Anmeldeskripte innerhalb der interaktiven Sitzung; Einschalten und Hochfahren unter dem Maschinenstart), der Tooltip nennt Start und Ende auf die Millisekunde, und neben jedem Schritt steht der **Durchschnitt der Anmeldungen desselben Benutzers der letzten sieben Tage** (▲ deutlich langsamer, ▼ schneller, ≈ ähnlich), sobald es mindestens zwei frühere Anmeldungen gibt.

### Profiltyp und Größe

Der Monitor weiß nicht, welche Art Profil ein Benutzer hat und wie groß es ist. SSS liest das deshalb **auf dem VDA**, auf Anforderung, mit dem lesenden Befehl `Get-SssProfile` des JEA-Endpunkts (derselbe Endpunkt wie für [Prozesse](PROCESSES.de.md); `Install-SssJea.ps1` auf den VDAs einmal erneut ausführen, um ihn zu ergänzen). Der VDA meldet:

| Erkannt | Woran |
|---|---|
| Microsoft FSLogix | ein Sitzungseintrag unter `HKLM\SOFTWARE\FSLogix\Profiles\Sessions\<SID>` oder das eingehängte Container-Volume mit der Bezeichnung `Profile-<Benutzer>`, dessen belegter und gesamter Platz als Containergröße erscheint |
| Citrix Profile Management (UPM), **Preview**: noch nicht an einer echten Installation geprüft | der Dienst `ctxProfile` läuft; der Benutzerspeicher aus der Richtlinie `PathToUserStore` |
| Servergespeichertes Profil (Windows) | `Win32_UserProfile` meldet ein konfiguriertes Roaming; der Roaming-Pfad |
| Lokales Profil | nichts davon; temporäre und verbindliche Profile werden gekennzeichnet |

Neben Typ und Größe liest SSS, nur lesend: den Ordnerbaum (vier Ebenen, die 80 größten Ordner), die 10 größten Dateien, die **umgeleiteten** Ordner (User Shell Folders des angemeldeten Benutzers), die **FSLogix**-Einstellungen (`Profiles` und `ODFC`, lokal und per Richtlinie), die Ausschlüsse aus der `redirections.xml`, wenn die Freigabe lesbar ist, die Richtlinienwerte des **Citrix Profile Managements** samt Ausschlusslisten und die Zahl der lokalen Profile auf dem Rechner. Ein Regelwerk macht daraus Befunde (volles oder aufgeblähtes Container, temporäres Profil, großes oder nicht umgeleitetes servergespeichertes Profil, Outlook-/Teams-/Browser-/OneDrive-/Temp-Caches, nicht umgeleitete persönliche Daten, fehlende Ausschlüsse, abgeschaltetes Profil-Streaming, viele übrig gebliebene lokale Profile). Befunde sind Hinweise, keine Beweise.

Die Größe des Profilordners wird mit Zeitlimit gezählt (`Processes:ProfileScanSeconds`, Standard 20 s; das Ergebnis sagt dann „Teilergebnis“), Reparse-Punkte werden nicht verfolgt, die größten Ordner werden aufgelistet. Alles geschieht nur lesend. Welche Technik erkannt wird, ist eine Näherung anhand der üblichen Merkmale; eine ungewöhnliche Einrichtung kann bei einem Container-Profil „Lokales Profil“ anzeigen.

## Live-Messung auf dem VDA

Der Monitor speichert nicht für jede Sitzung Netzwerkwerte, und manche Umgebungen speichern sie nur zeitweise. Ist der VDA-Zugriff eingerichtet ([Prozesse](PROCESSES.de.md)), liest SSS deshalb **Latenz, genutzte Bandbreite und Leitungsgeschwindigkeit einer aktiven Sitzung live auf ihrem VDA** (Zähler des Satzes *ICA Session*):

- in der **Sitzungsliste** für bis zu sechs laufende Sitzungen ohne Latenz im Monitor, höchstens einmal pro Minute;
- in der **Expertenansicht** in der Diagnose und als Kurven unter *Zeitverlauf*, alle `LiveSeconds` (15) Sekunden, solange einer dieser beiden Reiter offen ist; nach 15 Minuten pausiert die Messung, bis man sie fortsetzt.

Jeder solche Wert ist mit *live* gekennzeichnet. Ein Wert des Monitors wird nie ersetzt; nur eine fehlende Latenz wird ergänzt und mit denselben Grenzen bewertet. Leitungsgeschwindigkeit und genutzte Bandbreite werden angezeigt, aber nicht bewertet, weil sie nicht die „verfügbare Bandbreite“ der Ampel sind. Die Kurven gibt es nur in der offenen Seite: SSS speichert keine Messwerte, also gibt es keinen Rückblick.

**Last:** Jede Messung ist ein Aufruf des VDA über einen Citrix-Worker. Dieselbe Sitzung wird je Intervall höchstens einmal für alle Betrachter gelesen, höchstens `Workers - 1` (mindestens eine) Messungen laufen gleichzeitig, damit für Listen und Abmeldungen ein Worker frei bleibt, und ein VDA, der nicht antwortet, wird erst nach einer Minute wieder gefragt. Nutzen viele gleichzeitig die Expertenansicht, `Sss:Citrix:Workers` erhöhen. Abschalten lässt sich die Messung mit `Sss:Citrix:Processes:LiveMetrics = false`. Die erste Messung eines Betrachters wird protokolliert (`live-info`), weitere innerhalb von zehn Minuten nicht.

Für die Kurzform der Abfrage das aktuelle `Install-SssJea.ps1` auf den VDAs ausführen; ein früher eingerichteter Endpunkt antwortet mit der vollen, langsameren Form.

## Keine Latenz im Monitor

Die ICA-Round-Trip-Zeit misst auf dem VDA der Dienst **Citrix End User Experience Monitoring** (`Citrix EUEM`) und gibt sie an den Monitor weiter. Hat der Monitor für eine Gruppe von Maschinen keine Werte, auf einer davon in einer PowerShell mit Administratorrechten prüfen, während eine Sitzung **über Citrix verbunden** ist und seit einigen Minuten benutzt wird:

```powershell
'Citrix_Euem_ClientConnect','Citrix_Euem_RoundTrip' | ForEach-Object { '{0}: {1}' -f $_, @(Get-WmiObject -Namespace 'root\citrix\euem' -Class $_).Count }
```

Stehen beide auf 0, zeichnet der VDA nichts auf: Dienst und Richtlinie *End User Monitoring* ansehen, dann den Citrix-Support fragen. Werte auf dem VDA, aber keine im Monitor deuten auf die Übertragung zum Delivery Controller. Die [Live-Messung](#live-messung-auf-dem-vda) nutzt andere Zähler und hängt nicht von diesem Dienst ab.

## Ampeln

| Ampel | Messwert | Quelle | Grün / Gelb / Rot (Standard) |
|---|---|---|---|
| Ihr Gerät & Netzwerk | ICA-Round-Trip-Zeit | `SessionMetrics.IcaRttMS` | unter 80 ms / ab 80 / ab 150 |
| Ihr Gerät & Netzwerk | verfügbare Bandbreite | `SessionMetrics.OutputBandwidthAvailable` (bit/s, als kbit/s angezeigt) | über 1500 / bis 1500 / bis 400 kbit/s |
| Rechenzentrum & VDA | Anmeldedauer | `Sessions.LogOnDuration` (ms) | unter 45 s / ab 45 / ab 90 |
| Rechenzentrum & VDA | Last-Index des Servers | `LoadIndexes.EffectiveLoadIndex` der Maschine (wenn die Site ihn liefert) | ab 7000 / ab 9000 |

- Der **schlechteste bekannte** Wert einer Ampel gewinnt. Ein fehlender Wert ist „unbekannt“ (?), nie rot.
- Ein Wert **0** bei ICA-Round-Trip-Zeit oder Bandbreite bedeutet im Monitor „nicht gemessen“ und gilt als fehlend. Der Monitor schreibt mehrere Arten von Messzeilen, und die neueste enthält nicht immer jeden Messwert; SSS liest deshalb die letzten 10 Messungen und nimmt je Messwert den **neuesten brauchbaren Wert**. Die Experten-Ansicht zeigt, wann diese Messung war.
- Die Schwellwerte stehen in `Sss:Quality`. Die Ampel hat immer Symbol und Text, nicht nur Farbe.
- Standard-Ansicht: die zwei Ampeln plus ein Hinweis in einer Zeile, wenn eine gelb oder rot ist, oder „noch nicht gemessen“, solange eine laufende Sitzung keinen Netzwerkwert hat.
- Experten-Ansicht, Reiter **Diagnose**: je Ampel die Messwerte mit Wert, Bewertung und Regel, die Ursache in einfachen Worten („ICA-Roundtrip-Zeit 210 ms (schlecht)“), der Grund, wenn eine Ampel unbekannt ist, und das Alter der neuesten Netzwerkmessung. Reiter **Zeitverlauf**: Diagramme der numerischen `SessionMetrics`-Spalten (Latenz mit Warn- und Kritisch-Grenze als Hilfslinien, Lücken, wo nichts gemessen wurde, Minimum/Durchschnitt/Maximum; selten nützliche Spalten stehen unter „Weitere Messwerte“). Reiter **Eigenschaften**: jeder Wert, den Citrix gesammelt hat.
- SSS bewertet nur, was der Monitor je Sitzung meldet. Director kann weitere oder anders zusammengefasste Werte zeigen (zum Beispiel für die Sitzungstopologie), die Zahlen können daher abweichen.

### Zeiten und Bewertung in der Experten-Ansicht

Zeiten werden sekundengenau angezeigt, Citrix-Zeitstempel millisekundengenau. Dauern haben eine sinnvolle Genauigkeit (46 ms, 2,08 s, 10,6 s, 1 min 12 s). Gehören zwei Werte zusammen (`<Schritt>StartDate` und `<Schritt>EndDate`), folgt der Endzeit die Differenz (`Δ 2,1 s`); Schrittdauern im Reiter *Eigenschaften* und die Balken des Wasserfalls sind eingefärbt: grün = gut, blau = normal, rot = langsam (zusätzlich mit Symbol und Text für Screenreader). Die Grenzen sind Faustwerte für eine typische Umgebung; die gesamte Anmeldung nutzt die Grenzen der Ampel.

| Schritt | gut unter | langsam ab |
|---|---|---|
| Vermittlung (Brokering) | 1 s | 3 s |
| HDX-Verbindung | 1,5 s | 4 s |
| Authentifizierung | 2 s | 6 s |
| Gruppenrichtlinien | 5 s | 15 s |
| Anmeldeskripte | 5 s | 15 s |
| Profil laden | 5 s | 15 s |
| Shell / Desktop (Interactive) | 8 s | 20 s |
| Maschinenstart | 30 s | 90 s |
| Gesamte Anmeldung | `Sss:Quality:LogonWarnSeconds` | `Sss:Quality:LogonCritSeconds` |

Andere Dauern werden ohne Bewertung angezeigt.

## Grenzen

- Die Einheit der Bandbreite (bit/s) wurde aus Messwerten abgeleitet und ist einstellbar (`Citrix:Monitor:BandwidthDivisor`).
- Eine frische Sitzung hat einige Minuten lang evtl. noch keine Messung.
- Beendete Sitzungen in der Verlaufsliste zeigen nur die Anmeldedauer; die Experten-Ansicht zeigt ihre Messwerte, solange Monitor sie noch nicht entfernt hat. Wie lange Monitor Daten aufbewahrt, bestimmen dessen Grooming-Einstellungen, nicht SSS.
- Die Farm-Übersicht des Helpdesks kommt nur vom Broker (ein Monitor-Aufruf pro Benutzer wäre zu teuer); die Qualität erscheint, sobald ein Benutzer geöffnet wird.
- Citrix-Eigenschaftsnamen werden unverändert angezeigt, damit die Experten-Ansicht zu dem passt, was Administratoren vom Director und von OData kennen.
