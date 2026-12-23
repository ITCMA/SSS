# Bedrohungsanalyse

[English](THREAT-MODEL.md)

Was SSS schützt, wer es angreifen könnte, wie, und was ihn aufhält. Sie ist aus dem Quelltext und der dokumentierten Einrichtung geschrieben, vor 1.0.0 erneut geprüft und keine externe Prüfung. Probleme bitte vertraulich melden, siehe [SECURITY.md](../SECURITY.md).

## Was schützenswert ist

| Wert | Warum |
|---|---|
| Sitzungen anderer Benutzer | ein Benutzer darf nie in einer fremden Sitzung etwas sehen, abmelden, senden oder beenden |
| Das Dienstkonto des App-Pools | es hat Citrix-Rechte (Sitzungen lesen, abmelden, Nachrichten senden, Monitor-Daten lesen) und mit Prozesssteuerung einen Weg zu den VDAs |
| Sitzungs- und Profildaten | Namen, Client-Adressen, Rechnernamen, Prozessnamen und Pfade, Ordnernamen und Größen: personenbezogene Daten im Sinn des Datenschutzes |
| Audit-Protokoll | Nachweis, wer was getan hat |
| Verfügbarkeit | Helpdesk und Benutzer verlassen sich in Störungen darauf |

## Wer angreifen könnte

1. **Ein angemeldeter Benutzer**, der Daten oder Aktionen anderer Benutzer will.
2. **Ein böswilliges oder neugieriges Helpdesk-Mitglied**, das Helpdesk-Rechte missbraucht.
3. **Ein Angreifer von außen** ohne Konto, über das Netzwerk.
4. **Eine Webseite, die der Benutzer besucht** (seitenübergreifende Angriffe auf den angemeldeten Browser).
5. **Ein Angreifer, der einen VDA oder Server der Umgebung kontrolliert** und SSS oder das Dienstkonto erreichen will.
6. **Jemand, der das Dienstkonto stiehlt** (Kennwort oder Ticket).

## Vertrauensgrenzen

```
Browser ──HTTPS+Windows-Anmeldung──> IIS ──in-process──> SSS ──PowerShell-Worker──> Delivery Controller (Broker SDK)
                                                            ├──HTTP(S)+Windows-Anmeldung──> Monitor OData
                                                            └──WinRM (JEA, optional)──> VDA
Browser des Helpdesks ──sss-shadow://-Link──> Starter auf dem Helpdesk-PC ──mstsc /shadow──> VDA
```

Die Identität kommt immer aus der Windows-Authentifizierung des IIS. SSS übernimmt für die eigenen Ansichten des Benutzers nie einen Benutzer oder eine SID aus einer Anfrage. Das Helpdesk übergibt eine Ziel-SID, die nur für Mitglieder der Helpdesk-Gruppe akzeptiert wird und nur, wenn die Sitzung wirklich dieser SID gehört.

## Bedrohungen und Gegenmaßnahmen

| Bedrohung | Gegenmaßnahme | Rest |
|---|---|---|
| Ein Benutzer liest oder ändert fremde Sitzungen durch Raten von IDs | Identität vom IIS; jede Aktion prüft erneut, dass die Sitzung dem Aufrufer gehört (Weboberfläche **und** PowerShell-Worker, unabhängig voneinander); fremde IDs ergeben „nicht gefunden“ oder werden abgelehnt und protokolliert | keiner bekannt |
| Missbrauch durch das Helpdesk | [Rollen](ROLES.de.md): Stufe 1 sieht nur an, Stufe 2 darf abmelden und Nachrichten senden, Stufe 3 darf Prozesse und Profile lesen; Audit-Protokoll und Statusseiten sind eigene Rollen; für jede ändernde Aktion ist eine Ticketnummer oder ein Grund Pflicht; jede Suche, Ansicht, Nachricht, Abmeldung und Prozessaktion wird mit Handelndem, Rolle, Ziel und Zeit protokolliert | ein Helpdesk-Mitglied sieht rechtmäßig die Sitzungen, die seine Stufe erlaubt: Gruppen klein halten, das Protokoll auswerten |
| Einschleusen in Citrix-Abfragen oder PowerShell | jeder Wert, der ein Cmdlet oder eine OData-Abfrage erreicht, wird gegen ein strenges Muster geprüft (SIDs, numerische IDs, GUIDs, Hostnamen); Feldnamen aus der Konfiguration müssen einfache Bezeichner sein; kein Freitext erreicht eine Befehlszeile | keiner bekannt |
| Seitenübergreifende Anfragefälschung | Anti-Forgery-Token im Header plus Cookie mit `SameSite=Strict`, `HttpOnly`, `Secure` bei jeder ändernden Anfrage; die API lehnt jede Anfrage ab, die der Browser als von einer anderen Seite ausgelöst kennzeichnet (`Sec-Fetch-Site`), eine fremde Seite kann also auch keine protokollierten Abfragen auslösen | über HTTPS keine bekannt |
| Seitenübergreifendes Skripting | die Oberfläche schreibt Text nur mit `textContent`; strenge Content-Security-Policy (keine Inline-Skripte oder -Stile, keine externen Quellen); keine Bibliotheken von Dritten | keiner bekannt |
| Clickjacking, Sniffing, Referrer-Lecks | `frame-ancestors 'none'` (dazu `X-Frame-Options: DENY` in `web.config` für alte Browser), `X-Content-Type-Options`, kein Referrer, Same-Origin-Richtlinien, HSTS | keiner |
| Überlastung durch einen Benutzer | Ratenbegrenzung pro Benutzer (Abmelden, Lesen, Helpdesk), begrenzter Worker-Pool, begrenzte Antwortgrößen | ein entschlossener Angreifer mit vielen Konten kann den Controller trotzdem belasten |
| Details in Fehlermeldungen | der Browser bekommt nur Statuscodes (503 für die Citrix-Seite, 500 für Fehler); Details gehen ins Serverprotokoll | Protokolle enthalten Details: schützen |
| Anonymer Zugriff | Windows-Authentifizierung an, anonym aus für die ganze Anwendung. Einzige Ausnahmen, jeweils nur auf Wunsch geöffnet: `GET /healthz` mit den Antworten `ok`, `degraded` oder `unavailable` und sonst nichts, und `GET /metrics` (Zähler, Antwort nur an die Adressen in `Sss:Metrics:AllowedIps`). Beide sind je Aufruferadresse begrenzt | keiner |
| Monitor-Verkehr im Netz | Windows-Authentifizierung (signiert, keine Klartext-Anmeldedaten); HTTPS, wo der Controller es kann | mit `UseHttps = false` sind die Daten selbst nicht verschlüsselt: im Verwaltungsnetz halten |
| Gestohlenes Dienstkonto | gMSA empfohlen (langes zufälliges Kennwort, vom AD gewechselt); das Konto hat nur die Citrix-Rolle, die du vergibst, und die JEA-Rechte | mit *Help Desk Administrator* ist die Rolle weiter als SSS braucht ([eigene Rolle](PERMISSIONS.de.md)); mit Prozesssteuerung kann ein Angreifer die Prozesse jedes Benutzers auf VDAs mit dem Endpunkt beenden und Prozess- und Ordnernamen lesen (keine Dateiinhalte, keine Codeausführung) |
| Ein VDA greift SSS an | SSS ruft den VDA nur an und führt die Befehle des Endpunkts über die PowerShell-API aus: Nichts, was der VDA sendet, wird auf dem SSS-Server zu Code (kein implizites Remoting); Antworten werden als Daten gelesen und vom Endpunkt begrenzt | ein kompromittierter VDA kann der Oberfläche falsche Prozess-, Profil- und HDX-Daten liefern |
| Ein Benutzer eines Mehrbenutzer-VDA bereitet Ordner vor, um Code in den Endpunkt zu bringen | `Install-SssJea.ps1` baut den Endpunkt nur unterhalb von `C:\Program Files`; es übernimmt `C:\ProgramData\SSS` und den Protokollordner (Besitzer Administratoren, Zugriff für Administratoren und System) und verweigert dort Verknüpfungen | auf VDAs mit älterer Einrichtung das aktuelle Skript erneut ausführen |
| Ein Benutzer verändert sein Profil während der Analyse | der Lauf startet nur auf Wunsch, folgt keinen Verknüpfungen, prüft unmittelbar vor dem Lesen eines Ordners erneut und liefert Namen und Größen, nie Inhalte | ein Wettlauf in den Millisekunden dazwischen könnte einem Benutzer Namen und Größen eines anderen Ordners zeigen |
| HDX-Daten zeigen zu viel | Lesen nur auf Wunsch und protokolliert; nur eigene Sitzungen des Ziels; Drucker und Endgerät-Laufwerke je Sitzung; Geräte eines VDA mit mehreren Sitzungen werden zurückgehalten; Benutzer erhalten keine Richtliniennamen und keine technischen Hinweise | Laufwerksbuchstaben und Pfade aus der Registry des Benutzers gehören dem Benutzer, nicht einer Sitzung |
| Live-Messung belastet VDAs und Citrix-Worker oder füllt das Audit-Protokoll | nur aktive Sitzungen des Ziels, vor jedem Lesen geprüft; ein Messwert je Sitzung und Intervall für alle Betrachter; mindestens ein Worker bleibt frei; Fehler werden eine Minute gemerkt; die Messung endet mit dem Fenster und pausiert nach 15 Minuten; abschaltbar | protokolliert wird die erste Messung je Betrachter und zehn Minuten, nicht jede |
| Fernunterstützung (Spiegeln) wird missbraucht | nur Rollen mit erlaubter Stufe, nur eine laufende Sitzung des gewählten Benutzers, Grund und Audit-Eintrag; Windows entscheidet, wer spiegeln darf, und der Benutzer muss zustimmen; der Starter nimmt nur Hostname und Zahlen an und standardmäßig nur Hosts der Domäne des PCs | standardmäßig sind alle Stufen erlaubt, auch Stufe 1: mit `Sss:Shadow:AllowLevel1` einschränken, wenn Stufe 1 nur ansehen soll; mit `-AllowAnyHost` kann jede Webseite den Starter auf jeden Rechner lenken, der dann einen Anmeldeversuch erhält |
| Lokale Benutzer des SSS-Servers lesen Audit-Protokoll oder Schlüssel | das Installationsskript nimmt gewöhnlichen Benutzern das Leserecht auf Konfiguration, `logs` und `data` und lässt die Konfiguration aus der Sicherung der Vorversion weg | von Hand geänderte Installationen: Rechte prüfen |
| Tageswerte der Tendenz könnten zeigen, wann jemand gearbeitet hat | nur Helpdesk-Rollen; Benutzer werden nach 90 Tagen gelöscht (`Sss:Privacy:TrendUserDays`); `UserNamesInTrend` schaltet sie ab und löscht sie, `TrendMinPeople` lässt persönliche PCs weg | standardmäßig an: Helpdesk-Mitglieder und wer den Datenordner lesen darf, sehen es. Mit dem Betriebsrat klären, ob das passt |
| Zeiträume der Karte und letzte Standorte zeigen, wo Menschen waren | nur Helpdesk-Rollen; jeder Blick auf die Standorte eines Benutzers wird protokolliert; SSS speichert nichts davon; `LocationHistoryDays` begrenzt den Verlauf oder schaltet ihn ab | Helpdesk-Mitglieder können Reisen und Homeoffice-Tage erkennen: klärt mit dem Betriebsrat, ob das gewollt ist |
| Problemmeldungen werden missbraucht oder verraten Daten | standardmäßig aus; Daten nur aus den eigenen Sitzungen des Aufrufers; 3 je Minute und 10 je Tag; Text höchstens 500 Zeichen, als Text angezeigt und in Chat-Karten maskiert; Dateien werden nach der Aufbewahrungszeit gelöscht | was ein Benutzer schreibt, geht an das eingerichtete Chat- oder Mailsystem |
| Webhook-Adressen und Mail-Kennwörter | die Adresse wird überall gekürzt angezeigt und protokolliert; Weiterleitungen werden nicht verfolgt; Mail nutzt STARTTLS und liest das Kennwort aus einer Datei; Fehler nennen nur den Host | wer die Konfiguration lesen darf, kann in den Kanal schreiben: die Adresse gehört in `sss.local.json` |
| Übersichten mit vielen Benutzernamen (Insights, Karte, Maschinenansicht) | nur Helpdesk-Rollen; das Öffnen wird protokolliert (einmal in fünf Minuten je Ansicht) | Zahlen und Bilder bleiben sichtbar, solange die Seite offen ist |
| Manipulation des Audit-Protokolls | aus Sicht der Anwendung nur anfügbar; jede Zeile ist per Hash mit der vorherigen verkettet, eine geänderte, entfernte oder eingefügte Zeile in der Mitte einer Datei wird erkannt ([Integritätsprüfung](AUDIT.de.md#integrität)); eine Kopie geht an zentrale Ziele (UNC mit Nur-Anfügen-Recht, SIEM), die der Webserver nicht ändern kann; die Zustellung wartet in der lokalen Datei, solange ein Ziel ausfällt; im Audit-Reiter kann eine Kopie von anderswo keinen lokalen Eintrag ersetzen | ein Administrator auf dem Server kann die letzten Zeilen oder eine ganze Datei vor der Weiterleitung löschen, und die Kette hat keinen geheimen Schlüssel, er kann sie also auch neu schreiben; wer in den gemeinsamen Ordner schreiben darf, kann dort Einträge hinzufügen: ein Ziel nutzen, das der Server und andere nicht ändern können |
| Zugangsdaten für Audit-Ziele | das HTTP-Token wird aus einer Datei gelesen, nicht aus der Konfiguration, und lässt sich ohne Neustart rotieren; Webhook-Adressen werden ohne Pfad und Abfrageteil angezeigt und protokolliert; Weiterleitungen werden nicht befolgt; Syslog über TLS und HTTPS prüfen das Serverzertifikat | SNMP v2c sendet die Community im Klartext: nur Management-Netz; Header und Schlüssel in der Konfiguration kann lesen, wer die Datei lesen kann |
| Manipulierte Controller-Liste | erkannte Namen werden nur innerhalb der erlaubten Domänen-Suffixe und nur als einfache Hostnamen akzeptiert; eine leere Antwort ersetzt die Liste nie | wer den Broker der Site kontrolliert, könnte weiterhin einen Controller innerhalb der Domäne eintragen |
| Unbefugtes Lesen der Metriken | standardmäßig aus; nur für gelistete Adressen; enthält keine personenbezogenen Daten | einer gelisteten Adresse wird vertraut |
| Verwundbare Abhängigkeiten | keine Pakete von Dritten in der Webanwendung; Build-Aktionen auf Commit-Hashes festgelegt; Dependabot; CodeQL | .NET selbst und Windows: aktuell halten |
| Lieferkette der Releases | Releases entstehen in einem festgelegten GitHub-Actions-Ablauf aus einem Tag; jedes Zip hat eine SHA-256-Datei | die Prüfsumme kommt vom selben Ort wie das Zip: bei hohem Schutzbedarf über einen zweiten Weg vergleichen |
| Grund und Benutzer in Webserver-Protokollen | Gründe und die SID des gewählten Benutzers stehen in der Adresse mancher Helpdesk-Anfragen | sie erscheinen in den IIS-Protokollen: wie das Audit-Protokoll behandeln |
| Metriken hinter einem Proxy | die Adresse des Aufrufers entscheidet | hinter einem Reverse-Proxy auf demselben Server wirkt jeder Aufrufer lokal: `/metrics` aus lassen oder am Proxy schützen |

## Datenschutz

SSS zeigt Benutzern nur eigene Daten und Helpdesk-Mitgliedern die Daten der Benutzer, die sie ansehen. Es speichert nichts außer dem Audit-Protokoll, der Konfiguration und, wenn eingeschaltet, Problemmeldungen bis zum Ende ihrer Aufbewahrungszeit; es gibt keine Datenbank und keine Telemetrie. Das Audit-Protokoll enthält Benutzernamen, SIDs, Client-Adressen, Suchtexte, Helpdesk-Tickets oder -Gründe und Nachrichtentexte. Legt eine Aufbewahrungsfrist fest und wer es lesen darf. Experten-Ansicht, Profilanalyse und HDX-Reiter zeigen Rechnernamen, Prozessnamen, Pfade, Ordnernamen, Laufwerkspfade und Drucker; Karte und Umgebungs-Reiter zeigen, wo Geräte stehen (aus den Standortdaten von Citrix und den von euch benannten Netzen); der Hinweis zu parallelen Sitzungen und die Insights-Liste zeigen, wann jemand gearbeitet hat. Daraus lässt sich ablesen, woran, wo und wann jemand arbeitet: entscheidet, welche Gruppen das sehen dürfen, und bezieht wo nötig Betriebsrat oder Datenschutzbeauftragte ein.

## Nicht Teil dieser Analyse

Der Schutz der Citrix-Umgebung selbst, der Domäne, von Windows auf SSS-Server und VDAs und des Browsers des Benutzers. SSS verlässt sich darauf.
