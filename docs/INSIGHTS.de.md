# Insights, Karten und Benutzer-Verlauf

[English](INSIGHTS.md)

![Reiter Insights](img/insights-light.png)

## Reiter Insights (alle Helpdesk-Stufen)

Der Reiter **Insights** beantwortet „Was ist gerade auffällig?“, ohne eine Sitzung zu öffnen. Er liest den Citrix Monitor und braucht keine zusätzliche Einrichtung. Das Ergebnis wird eine Minute zwischengespeichert.

### Aufbau des Reiters

| Teil | Beantwortet |
|---|---|
| **Was ist heute anders als sonst?** | Sätze statt Diagramme: Anmeldezeit, Zahl der Anmeldungen, Abstürze und Fehler im Vergleich mit den Tagen davor, und woher die Abweichung kommt |
| **Was braucht jetzt Aufmerksamkeit?** | Probleme mit Knopf zum Benutzer oder zu den Sitzungen; nicht dringende Hinweise (lange getrennt, läuft lange, Wartung) sind eingeklappt |
| **Gesamtblick und Tendenz** | wie es der Umgebung über 7, 30 oder 90 Tage ging, bewertet und mit der Zeit davor verglichen |
| **Die letzten 24 Stunden** | sechs Kennzahlen und drei Streifen auf einer Zeitachse: Anmeldungen je Stunde, durchschnittliche Anmeldezeit mit Grenze, Abstürze und Fehler |
| **Wie geht es den Bereitstellungsgruppen?** | eine Tabelle, die schlechteste zuerst: Status mit Grund, Anmeldezeit als Balken (Durchschnitt, 90-%-Marke, Grenze), Verlauf über 7 Tage, Maschinen, Abstürze, Fehler |
| **Wie geht es den Maschinen?** | Kacheln je Gruppe mit Suche; die ganze Tabelle und die Last über den Tag sind eingeklappt |
| **Welche Anwendungen stürzen ab? / Warum scheitern Verbindungen?** | Anzahl mit Details, für 1 bis 24 Stunden |
| **Weitere Auswertungen** | eingeklappt: getrennte und parallele Sitzungen, wann sich Benutzer anmelden, Auslastung, Startzeiten, Kosten, Änderungen |

Beantwortet der Monitor eine Frage nicht, nennt eine Zeile oben, was fehlt. Eine leere Liste heißt dann nicht, dass nichts passiert ist. **Aktualisieren** fragt den Monitor sofort neu (höchstens alle zehn Sekunden), statt die eine Minute lang gehaltenen Daten zu nehmen; daneben steht, wie alt die Ansicht ist.

**Was ist heute anders als sonst?** vergleicht heute mit den früheren Tagen der letzten Woche: immer bis zur gleichen Uhrzeit, Werktage nur mit Werktagen (am Wochenende mit dem Wochenende) und mit Medianen, damit eine einzelne sehr lange Anmeldung nicht entscheidet. Gemeldet werden

- Anmeldungen, die typisch mindestens 25 % und 5 Sekunden länger dauern (ab 5 Anmeldungen heute) oder mindestens 20 % und 5 Sekunden schneller sind. Ist nur eine Bereitstellungsgruppe langsamer, wird sie genannt; liegt es an einer einzelnen Maschine, dann diese,
- mindestens 30 % und 5 Anmeldungen mehr oder weniger als sonst,
- mindestens doppelt so viele und 3 mehr Abstürze oder Verbindungsfehler, mit der Anwendung oder dem Grund hinter den meisten.

Nötig sind mindestens zwei vergleichbare Tage, am Wochenende und in den ersten Tagen fehlt der Vergleich deshalb oft; die Zeile darunter sagt, was verglichen wurde. Der Vergleich wird alle zehn Minuten erneuert. Abstürze werden verglichen, sobald SSS sie an zwei vergleichbaren Tagen selbst gezählt hat, denn der Monitor löscht sie standardmäßig nach einem Tag. „Heute“ beginnt um Mitternacht in der Zeitzone des SSS-Servers. Eine Abweichung ist ein Hinweis, kein Beweis für eine Ursache.

### Gesamtblick und Tendenz

Vergleicht die letzten 7, 30 oder 90 ganzen Tage mit ebenso vielen Tagen davor. Ein Satz fasst es zusammen, die Tabelle zeigt je Bereich Zustand, beide Werte, Veränderung und Verlauf je Tag, darunter stehen die Maschinen und Bereitstellungsgruppen mit der größten Veränderung.

| Bereich | Wert | Gilt als Veränderung ab | Braucht Aufmerksamkeit |
|---|---|---|---|
| Anmeldezeit | typisch (Mediane der Tage, volle Tage zählen mehr) | 10 % und 3 Sekunden | ab `Quality:LogonWarnSeconds` |
| Verbindungsfehler | Fehler, nach denen der Benutzer nicht hineinkam, je 100 Anmeldungen | 25 % und 5 Ereignissen | ab [`Sss:Trend:FailuresWarn`](CONFIGURATION.de.md#gesamtblick-und-tendenz-ssstrend) (5) |
| Anwendungsabstürze | je 100 Anmeldungen, damit ruhige Tage nicht besser aussehen | 25 % und 5 Ereignissen | wenn es schlechter wurde; ohne früheren Zeitraum nicht bewertet |
| Maschinen verfügbar | Anteil der Zeit ohne Eintrag im Fehlerprotokoll | 0,5 Punkten | unter 95 % |
| CPU-Last, Arbeitsspeicher | Durchschnitt an Werktagen | 5 Punkten | ab 65 % CPU, 85 % Speicher |
| Anmeldungen | je Werktag | 20 % und 5 Anmeldungen | nie: mehr oder weniger ist weder gut noch schlecht |

Ein Bereich, der schlechter geworden ist, braucht immer Aufmerksamkeit, auch wenn sein Wert noch in Ordnung ist. Die 90 Tage lassen sich erst vergleichen, wenn SSS ältere Tage selbst gesammelt hat, etwa vier Wochen nach dem ersten Start bei einem Monitor, der 90 Tage aufhebt; die Seite nennt den Tag. Anfangs hat der frühere Zeitraum dann weniger Tage, wie viele, steht unter der Tabelle. Eine Gesamtnote gibt es bewusst nicht: „82 von 100“ sagt nicht, was zu tun ist.

**Woher die Tage kommen.** Der Monitor löscht seine Daten nach einer Weile (Sitzungen oft nach 90 Tagen, Anwendungsabstürze nach einem). SSS hält deshalb wenige Zahlen je Tag im Ordner `trend` seines Datenordners fest. Zwei Minuten nach dem Start liest es nach, was der Monitor noch hat, Tag für Tag mit Pause, bis zu 89 Tage; das dauert etwa 5 bis 15 Minuten. Nach einem Update, das weitere Werte braucht, werden die Tage neu gelesen, und die Seite sagt, wie viele noch fehlen. Abstürze lassen sich nicht nachlesen: SSS zählt sie ab jetzt stündlich, die Zeile erscheint also erst nach einigen Tagen, und ein Tag, an dem SSS länger nicht lief, hat keinen Wert. `Get-MonitorConfiguration` auf einem Delivery Controller zeigt, wie lange eure Umgebung was behält.

**Welche Verbindungsfehler zählen.** Wer noch einmal klickt und nach einer Minute drin ist, wurde kaum aufgehalten. Die Tendenz zählt einen Fehler deshalb nur, wenn der Benutzer von 4 Minuten vor dem Eintrag (eine Zeitüberschreitung wird spät eingetragen) bis 15 Minuten danach keine andere Verbindung hatte. Fehler im Wartungsmodus zählen nicht. Ob jemand aufgegeben hat oder gar nicht mehr hineinwollte, lässt sich nicht erkennen. Alle anderen Stellen in Insights (die letzten 24 Stunden, der Vergleich von heute, die Listen) zeigen jeden Fehler. Unter der Tabelle stehen die häufigsten Ursachen im Klartext und die **Maschinen mit auffällig vielen Fehlern**: mindestens 5 im Zeitraum und mindestens das Doppelte der Rate der ganzen Umgebung und die Grenze. So fällt eine einzelne gestörte Maschine auch dann auf, wenn die Umgebung insgesamt in Ordnung ist.

**Benutzer mit Problemen an mehreren Tagen** nennt alle, die an mindestens zwei Tagen des Zeitraums eine langsame Anmeldung, einen Verbindungsfehler oder einen Absturz hatten (höchstens 50), die mit den meisten Tagen zuerst. Zehn sind sichtbar, der Rest auf Wunsch. In einem längeren Zeitraum können andere vorn stehen, weil mehr Tage zählen. Der Name öffnet den Benutzer.

**Was gespeichert wird.** Tageswerte für die Umgebung, ihre Bereitstellungsgruppen und Maschinen und je Benutzer Anmeldungen, Anmeldezeit, Fehler mit Ursache und Abstürze. Benutzer werden nach 90 Tagen gelöscht, der Rest nach `Sss:Trend:RetentionDays`. [`Sss:Privacy`](CONFIGURATION.de.md#datenschutz-sssprivacy) schaltet die Benutzer ab, verkürzt die Frist oder lässt Maschinen weg, die nur ein oder zwei Personen nutzen; `Sss:Trend:Enabled` schaltet alles ab (den Ordner `trend` dann selbst löschen). PCs, die nachts aus sind, können die Verfügbarkeit senken: Dort zählt die Veränderung mehr als der Wert.

**Was braucht jetzt Aufmerksamkeit?** listet, das Schwerste zuerst (jeweils mit Symbol und Text, nicht nur mit Farbe):

| Befund | Wann | Knopf |
|---|---|---|
| Langsame Verbindung | eine Live-Sitzung hat ICA-Laufzeit oder verfügbare Bandbreite jenseits der Grenzen von `Sss:Quality` | Benutzer öffnen |
| Langsame Anmeldung | eine Sitzung der letzten 24 Stunden meldete sich langsamer an als `LogonWarnSeconds` **und** mindestens 1,5-mal langsamer als der Durchschnitt ihrer Bereitstellungsgruppe | Benutzer öffnen |
| Langsame Bereitstellungsgruppe | die durchschnittliche Anmeldezeit der Gruppe der letzten 7 Tage liegt jenseits der Grenze | Sitzungen zeigen |
| Maschine nicht registriert | eine Maschine ist eingeschaltet, aber nicht am Delivery Controller registriert (nicht im Wartungsmodus) | Sitzungen zeigen |
| Maschine ausgelastet | der Lastindex einer registrierten Maschine liegt über `LoadWarn` oder `LoadCrit` | Sitzungen zeigen |
| Lange getrennt | eine Sitzung ist seit 4 Stunden oder länger getrennt (sie belegt weiter Lizenz und Speicher), nach der Leerlaufzeit des Brokers | Benutzer öffnen |
| Läuft sehr lange | eine registrierte Maschine läuft seit 14 Tagen oder länger ohne Neustart | Sitzungen zeigen |
| Wartung | Anzahl der Maschinen im Wartungsmodus (Information) | |

*Benutzer öffnen* zeigt die Sitzungen des Benutzers, dort gibt es Abmelden, Nachricht und die Expertenansicht. *Sitzungen zeigen* öffnet die Helpdesk-Liste, gefiltert auf die Maschine oder Bereitstellungsgruppe.

**Anmeldezeit je Bereitstellungsgruppe** zeigt Anzahl, Durchschnitt, Median und die Zeit, unter der 90 % der Anmeldungen bleiben (Sitzungen der letzten 7 Tage mit Anmeldedauer). Sie wird aus den Sitzungsdatensätzen des Monitors berechnet und funktioniert deshalb auch dort, wo die Zusammenfassungstabellen des Monitors leer sind.

Die Tabelle zeigt außerdem den **Durchschnitt jedes der letzten 7 Tage** als kleine Kurve, damit eine schleichende Verschlechterung auffällt und nicht nur der Durchschnitt. Eine Gruppe mit weniger als 5 Sitzungen erscheint grau und wird nicht bewertet.

**Getrennte Sitzungen** listet jede getrennte Sitzung mit Benutzer, Anwendung, Maschine, Bereitstellungsgruppe und seit wann (nach der Zustandsänderung des Brokers), die längste zuerst. Sitzungen, die seit 4 Stunden oder länger getrennt sind, stehen zusätzlich unter *Was braucht jetzt Aufmerksamkeit?*.

**Anwendungsabstürze** und **Verbindungsfehler** lassen sich auf die letzten **1, 3, 6, 12 und 24 Stunden** umschalten. Jede Zeile zählt eine Anwendung (oder einen Fehlergrund) mit Zahl der Benutzer, den Maschinen (und der Maschine mit den meisten), erstem und letztem Zeitpunkt. **Details** öffnet jeden einzelnen Eintrag: wann, welcher Benutzer (mit Knopf zu dessen Sitzungen), Maschine, Bereitstellungsgruppe, Client-Gerät und alles, was der Monitor sonst dazu liefert (bei einem Absturz Version, Programmpfad und Fehlerbeschreibung). Über den Einträgen benennt ein Hinweis das Muster: ein Benutzer auf einer Maschine, überwiegend eine Maschine (Maschine ansehen: Patches, Updates, Datenträger), ein Benutzer auf mehreren Maschinen (Benutzer ansehen: Profil, Einstellungen) oder breit gestreut (nach einer jüngsten Änderung suchen). Der Fehlergrund ist der Text, den der Monitor aufzeichnet (`ConnectionFailureText`; ohne Text der Code); liefert die Site diese Datensätze nicht, entfällt die Tabelle.

**Maschinen** listet jeden VDA mit Zustand (Problem, ausgelastet, in Ordnung, Wartung, aus), Lastindex, Zahl der Sitzungen und Laufzeit. Citrix führt auch Einträge von Maschinen, die es lange nicht mehr gibt: Wer zu keiner Bereitstellungsgruppe gehört, keine Sitzung hat und seit über 30 Tagen nicht registriert war, wird weggelassen und unter den Kacheln in einer Zeile genannt.

## Anmeldezeit gegen die Bereitstellungsgruppe

In der Expertenansicht einer Sitzung sieht der Helpdesk eine Zeile wie „Anmeldung 38 s ▲ Bereitstellungsgruppe DG-Desktops: Ø 31 s, Median 28 s, 90 % unter 49 s“. Sie zeigt, ob diese Sitzung (oder dieser Benutzer) langsam ist oder die ganze Gruppe.

## Verlauf eines Benutzers

Über den Sitzungen des Benutzers sieht der Helpdesk die letzten 30 Tage in einer Zeile: Zahl der Sitzungen, durchschnittliche Anmeldezeit (und die der Gruppe), Verbindungsfehler und automatische Wiederverbindungen. Ein gelber oder roter Rahmen kennzeichnet Benutzer mit vielen Problemen (fünf oder mehr Fehler und Wiederverbindungen, oder eine Anmeldezeit deutlich über der der Gruppe). Die Zeile braucht dieselbe Berechtigung wie das Ansehen der Sitzungen des Benutzers und wird fünf Minuten zwischengespeichert.

## Karten für Benutzer

Ein normaler Benutzer (Expertenansicht aus) sieht die eigenen Sitzungen als **Karten**: zuerst ein Satz, ob alles in Ordnung ist, dann je Sitzung Name, Zustand, die beiden Qualitäts-Ampeln und den Abmelden-Knopf. Die technischen Spalten (Bereitstellungsgruppe, Maschine, Start, Dauer, Leerlauf, Client) stehen hinter **Details**. Der Helpdesk und die Expertenansicht behalten die dichte Tabelle. Zeitraum und CSV-Export stehen jetzt beim Verlauf.

## Datenquellen und Grenzen

`Sessions`, `Users`, `Machines`, `LoadIndexes`, `ConnectionFailureLogs` und `SessionAutoReconnects` des Monitors (siehe [DATA-SOURCES](DATA-SOURCES.de.md)). SSS speichert nichts davon. Bei einer Farm mit sehr vielen Sitzungen werden bis zu `Sss:Citrix:Monitor:MaxPages` Seiten gelesen. Fehlt der Site eine Datensatzart, entfällt nur der betreffende Teil.


## Gesundheitswert, Auslastung, Startzeiten, Kosten und Zeitleiste

Der untere Teil des Insights-Reiters liest weitere Tabellen des Monitors. Jeder Teil sagt es, wenn deine Umgebung dafür keine Daten liefert.

| Teil | Quelle | Was er zeigt |
|---|---|---|
| **Gesundheit** (Maschinen) | Registrierung, Lastindex, Laufzeit | 0-100 je Maschine: eingeschaltet, aber nicht registriert -60, Last über der kritischen Grenze -40, über der Warngrenze -20, Laufzeit ab 14 Tagen -10. Maschinen in Wartung oder ausgeschaltet haben keinen Wert. |
| **Gesundheitswert** (Benutzer) | Karte „Verlauf des Benutzers“ | 0-100: Verbindungsfehler (je 10, höchstens 40), automatische Wiederverbindungen (je 3, höchstens 15), Anmeldezeit das 1,5-Fache (-20) oder Doppelte (-30) des Gruppendurchschnitts. |
| **Auslastung, letzte 7 Tage** | `ResourceUtilizationSummary` | CPU und Speicher, Durchschnitt und Spitze. Kritisch ab 85 % CPU oder 95 % Speicher-Spitze, Warnung ab 65 % CPU oder 85 % Speicher im Durchschnitt. |
| **Startzeiten der Anwendungen** | `HistoricalApplicationLaunches` | je Anwendung Durchschnitt und „90 % unter“; braucht eine Maschine das 1,5-Fache des Durchschnitts, wird sie genannt. Anwendungen mit weniger als 3 Starts fehlen. Benutzernamen werden nicht gelesen. |
| **Kosten, letzte 30 Tage** | `MachineCostAllocationSummaries` | Rechenleistung, Speicher und Einsparung je Bereitstellungsgruppe in der Währung des Monitors. |
| **Was hat sich geändert, letzte 7 Tage** | Maschinen, Audit | Maschine registriert, Registrierung verloren, eingeschaltet; für den **Auditor** auch Abmeldungen, Nachrichten und beendete Prozesse mit dem Handelnden. |

Hält der Monitor dieselben Zahlen in mehreren Körnungen (Minute, Stunde, Tag), wird die häufigste genommen, damit nichts doppelt zählt. Das Ergebnis wird 10 Minuten zwischengespeichert.


## Maschinen, Kacheln und Diagramme

- **Maschinen**: Das Suchfeld filtert Kacheln und Tabelle zugleich beim Tippen; jedes Wort muss im Maschinennamen, in der Bereitstellungsgruppe oder im Zustand vorkommen („rds ausgelastet“). „nur Auffällige“ behält Maschinen, die ausgelastet sind oder ein Problem haben. Die Kacheln sind je Bereitstellungsgruppe gruppiert (Gruppen mit Problem öffnen sich von selbst) und lassen sich mit einem Knopf ausblenden; bei mehr als 40 Maschinen sind sie anfangs ausgeblendet, die Wahl merkt sich der Browser. Ein Klick auf eine Kachel oder auf „Sitzungen zeigen“ in der Tabelle öffnet die Helpdesk-Liste, gefiltert auf diese Maschine.
- **Die letzten 24 Stunden**: sechs Kennzahlen mit Verlauf und Veränderung gegenüber den 24 Stunden davor (rot ab 10 % schlechter), dazu drei Streifen auf einer Zeitachse: Anmeldungen je Stunde, durchschnittliche Anmeldezeit (orange über der gestrichelten Warngrenze) und darunter Abstürze (Dreiecke) und Verbindungsfehler (Punkte). So siehst du sofort, ob Abstürze oder Fehler mit einer Anmeldespitze oder einer langsamen Stunde zusammenfallen.
- **Diagramme** haben eine Info-Box beim Überfahren, Antippen oder per Tastatur, die Tabellen mit den genauen Zahlen stehen daneben. Auf schmalen Bildschirmen scrollen sie seitlich, damit die Schrift lesbar bleibt.
- **Benutzer eines Absturzes**: aus der Sitzung des Eintrags; ohne sie aus dem Startprotokoll des Programms (dasselbe Programm auf derselben Maschine, zur Absturzzeit laufend), zuletzt aus der einen Sitzung, die dann auf der Maschine lief. Teilten sich mehrere Benutzer die Maschine und nichts weist auf einen hin, bleibt der Benutzer leer.


## Bereitstellungsgruppen, Last-Streifen und Maschinenseite

- **Bereitstellungsgruppen**: Der Status ist der schlechteste von vier Werten: Anmeldezeit gegen die Grenzen, ausgelastete oder gestörte Maschinen, Abstürze und Verbindungsfehler der letzten 24 Stunden (Achtung ab dem ersten, Problem ab 5). Der Grund steht darunter; ein Klick auf die Gruppe filtert die Maschinenliste.
- **Last der Maschinen über den Tag**: eine Zeile je Maschine und eine Zelle je Stunde der letzten 24 Stunden (die stündliche Auslastung des Monitors): je dunkler, desto mehr CPU (orange ab 65 %, rot ab 85 %). Ein rotes Kreuz markiert eine Stunde, in der die Maschine die Registrierung verlor. Gezeigt werden die 60 am stärksten belasteten Maschinen. Ein Klick auf den Namen öffnet die Maschinenseite.
- **Maschinenseite**: Zustand und Gesundheitswert, Sitzungen, Lastindex, Laufzeit, Agent-Version und Betriebssystem, CPU und Speicher der letzten 7 Tage, der Last-Streifen, die **Verfügbarkeit der letzten 7 Tage** (ein Band: grün, solange registriert, rot, wo das Ausfallprotokoll des Monitors einen Verlust der Registrierung zeigt oder seit wann eine jetzt fehlende Maschine nicht registriert ist, dazu der registrierte Anteil; eine eigene Datenbank ist nicht nötig), Abstürze und Verbindungsfehler auf dieser Maschine in den letzten 24 Stunden, was sich geändert hat, und die darauf laufenden Sitzungen (jeweils mit *Benutzer öffnen*).
- **Hover**: Zeigt die Maus auf eine Stunde im Tagesdiagramm (oder tippst du darauf), erscheinen Anmeldungen, durchschnittliche Anmeldezeit und jeder Absturz und Fehler dieser Stunde mit Maschine und Benutzer.
