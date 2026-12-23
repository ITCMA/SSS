# Benachrichtigungen und Problemmeldungen

[English](NOTIFICATIONS.md)

Zwei Funktionen, die **standardmäßig aus** sind und dieselben Ziele nutzen (Teams, andere Chats, E-Mail):

- **Benachrichtigungen**: SSS beobachtet die Umgebung und meldet sich, wenn etwas schiefläuft, und wenn es wieder in Ordnung ist.
- **Problemmeldungen**: Ein Benutzer meldet ein Problem aus der eigenen Sitzungsliste, der Helpdesk bekommt es mit den Diagnosedaten der Sitzung.

## Schnellstart

In `sss.config.json`; die Adresse des Webhooks ist ein Geheimnis und gehört am besten in `sss.local.json`:

```json
"Sss": {
  "Alerts":  { "Enabled": true },
  "Reports": { "Enabled": true },
  "Notify": {
    "Language": "de",
    "Webhooks": [ { "Name": "Citrix-Team", "Url": "https://...", "Format": "Teams" } ],
    "Mail": { "Host": "mail.example.com", "Port": 25, "From": "sss@example.com", "To": [ "citrix-team@example.com" ] }
  }
}
```

Alle Schlüssel: [Konfiguration](CONFIGURATION.de.md#benachrichtigungen-sssalerts).

## Benachrichtigungen

SSS prüft alle zwei Minuten. Ein Problem wird **einmal** gemeldet, sobald es fünf Minuten anhält, und als behoben gemeldet, wenn es ebenso lange weg ist. Kurze Störungen bleiben still.

| Art | Gemeldet, wenn |
|---|---|
| `Registration` | eine Maschine eingeschaltet, aber nicht registriert ist (nicht in Wartung) |
| `Logon` | die durchschnittliche Anmeldezeit einer Bereitstellungsgruppe in der letzten Stunde über `LogonWarnSeconds` liegt und mindestens das 1,5-Fache des Üblichen beträgt, oder über `LogonCritSeconds` liegt; ab 5 Anmeldungen |
| `Load` | der Lastindex einer Maschine `LoadCrit` erreicht |
| `Failures` | 10 oder mehr Verbindungsfehler in einer Stunde auftreten |
| `Citrix` | Broker oder Monitor nicht antworten |

Was nicht geprüft werden konnte, etwa weil der Monitor steht, wird nie als behoben gemeldet. Jede Benachrichtigung steht außerdem im Betriebsprotokoll und erreicht damit die [zentralen Protokollziele](AUDIT.de.md#ziele). Bei [mehreren Servern](MULTI-SERVER.de.md) mit `Sss:Instances` sendet nur einer.

SSS läuft im IIS und prüft nur, solange es läuft. `install.ps1` stellt den Anwendungspool auf *AlwaysRunning* ohne Leerlauf-Timeout und schaltet das Vorladen ein, die Prüfung startet also mit dem Server.

## Problemmeldungen

Mit `Sss:Reports:Enabled` sehen Benutzer über ihren Sitzungen **Problem melden**. Sie wählen die Sitzung und die Art des Problems (langsam, Verbindung bricht ab, Anwendung, Drucken, Ton oder Kamera, Sonstiges) und können einen Satz ergänzen. Was mitgeschickt wird, steht vorher im Dialog.

Die Meldung enthält: Benutzer, Sitzung, Maschine, Bereitstellungsgruppe, Zustand, Start, Client-Gerät mit Plattform und Version sowie die gemessene Qualität in diesem Moment. Sie stammt ausschließlich aus den **eigenen** Sitzungen des Benutzers. Der Helpdesk findet offene Meldungen oben im Reiter **Helpdesk**, mit *Benutzer öffnen* und *Erledigt* (Letzteres ab Stufe 2). Jede Meldung geht außerdem an die Ziele.

Ein Benutzer kann 3 Meldungen je Minute und 10 je Tag senden. Meldungen sind kleine Dateien im Datenordner (`data\reports`) und werden nach 14 Tagen gelöscht. Mehrere Server brauchen einen gemeinsamen Ordner (`Sss:Reports:Directory`).

## Ziele

- **Teams**: Im Kanal *Workflows* wählen, dort eine Vorlage, die bei einer Webhook-Anforderung in den Kanal schreibt, und die Adresse kopieren. Die älteren Office-365-Connectors hat Microsoft eingestellt. `Format`: `Teams`.
- **Slack, Mattermost und andere**, die `{"text": "..."}` annehmen: `Format`: `Text`.
- **E-Mail**: über den eigenen Mailserver, mit STARTTLS (nur in einem geschützten Netz abschalten). Port 465 wird nicht unterstützt. Eine Anmeldung liest ihr Kennwort aus einer Datei (`PasswordFile`), die nur die Identität des Anwendungspools lesen darf.

`Topics` (`Alerts`, `Reports`) schickt jedes Thema an ein eigenes Ziel. Eine Zustellung wird dreimal versucht; der letzte Fehler jedes Ziels steht auf der Seite **Status**. Webhook-Adressen werden nie vollständig angezeigt oder protokolliert.

## Datenschutz

Benachrichtigungen nennen Maschinen und Bereitstellungsgruppen, keine Benutzer. Problemmeldungen nennen den Benutzer, das Gerät und den eingegebenen Text, und sie **verlassen SSS** in Richtung des eingerichteten Chat- oder Mailsystems. Informiere die Benutzer, wähle einen Kanal mit kleinem Kreis und stimme die Aufbewahrung mit dem Datenschutzbeauftragten ab.
