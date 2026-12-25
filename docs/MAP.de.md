# Karte

[English](MAP.md)

![Karte](img/map-light.png)

Die **Karte** (alle Helpdesk-Stufen) zeigt, von wo sich Geräte verbinden: **live** oder über die letzte **Stunde, 12 Stunden, 24 Stunden, 7 Tage oder 30 Tage**. Live zählt Sitzungen; die Zeiträume zählen jedes Gerät einmal je Ort, mit seiner letzten Verbindung.

## Woher die Orte kommen

1. **Citrix**: `ClientLocationCountry` und `ClientLocationCity` der Verbindung im Monitor. Viele lokale Sites haben diese Felder nicht oder lassen sie leer; dann lässt sich daraus keine Sitzung einordnen.
2. **Deine eigenen Netze**: Gib den Netzen in `Sss:Environment:Locations` Land und Stadt, dann erscheinen Büros auch ohne Hilfe von Citrix auf der Karte:

```json
"Environment": {
  "Locations": [
    { "Name": "Zentrale", "Networks": [ "10.20.0.0/16" ], "Country": "Germany", "City": "Berlin", "Kind": "Office" },
    { "Name": "VPN",      "Networks": [ "10.99.0.0/16" ], "Kind": "Vpn" }
  ]
}
```

Pro Büro oder Niederlassung einen Eintrag anlegen. Das spezifischste Netz gewinnt. Optional setzen `Latitude` und `Longitude` als Zahlenpaar den Kartenpunkt direkt. Ohne Koordinaten sucht SSS den Ortsnamen in der mitgelieferten Liste. Ein Ortsmittelpunkt ist keine Geräteposition.

Bei Gateway-Zugriff ordnet SSS private Client-Adressen keinem Büro zu. Ein Heimnetz kann denselben Adressbereich verwenden. Ein als `Vpn` markiertes Netz erhält keinen Standortpunkt. Wenn der Verbindungsweg unbekannt ist, kann eine passende Netzregel greifen. Auch historische Verbindungen verwenden die heutigen Regeln.

Die Spalte **Herkunft** nennt Quelle und Genauigkeit. Administratoren sehen zusätzlich die ursprüngliche Citrix-Angabe und das zugeordnete Netz. Auch eine eindeutig gefundene Stadt kann falsch sein, wenn die Eingabe falsch ist.

**Fehlen Punkte**, sagt ein Kasten unter der Karte, wie viele Geräte betroffen sind und warum. Oft nennt Citrix einfach keinen Ort, gerade bei neuen Verbindungen; ein längerer Zeitraum kann dann mehr zeigen. **Administratoren** können den Kasten aufklappen: Er nennt die privaten Netze, aus denen Geräte direkt kamen und die noch keinen Namen haben (als /24 mit Zahl der Geräte), und ein Beispiel zum Kopieren in die `sss.config.json`. *Wie kommen sie herein?* neben der Karte funktioniert in jedem Fall: eigenes Netz, von außen über das Gateway, VPN, direkt oder nicht bekannt.

## Letzte Standorte eines Benutzers

*Letzte Standorte* in einer Liste der Karte oder die Kachel in der Benutzeransicht des Helpdesks zeigt, von wo sich ein Benutzer in den letzten Tagen verbunden hat: Ort oder Netz, Gateway oder direkt, an wie vielen Tagen, mit welchen Geräten und wann zuletzt. Ein Netz mit `Kind` erscheint als Büro, Homeoffice oder VPN. Ohne diese Angabe vergleicht SSS die Tage: der **übliche** Ort, ein **regelmäßiger** (ab drei Tagen; über das Gateway vermutlich das Homeoffice) und ein **anderer Ort als üblich**. Das sind Schlüsse aus Verbindungen, kein Beweis, wo jemand war.

## Bedienung

- **Zoomen und verschieben**: Mausrad, die Knöpfe + und −, oder die Tasten + − und die Pfeiltasten bei fokussierter Karte; zum Verschieben ziehen. *Ganze Welt* (oder Esc, oder das × der Orts-Box) fliegt zurück auf die ganze Welt und hebt Auswahl und Suche auf.
- **Orte** liegen auf ihren Koordinaten. Nahe Orte werden je Zoomstufe gruppiert. Ein Klick zeigt die Liste und zoomt in die Gruppe. Geräte am selben Ort behalten einen gemeinsamen Punkt.
- **Länder** mit Geräten sind eingefärbt, je mehr Geräte, desto kräftiger. Zeitraum, Ort, Benutzer und Zoom bleiben beim Aktualisieren erhalten.
- **Suche** (Live-Filter, reagiert ab dem ersten Buchstaben): Benutzer, Gerät, Maschine, Bereitstellungsgruppe oder Ort. Treffer werden rot, die übrigen Orte verblassen, und beide Listen unter der Karte werden gefiltert; *Zeigen* fliegt zum ersten Treffer.
- **Listen**: Unter der Karte stehen, standardmäßig eingeklappt, alle Sitzungen mit bekanntem Standort und alle ohne verwertbaren Standort (bei einer Suche öffnen sie sich und zeigen nur die Treffer).
- Fehlende oder mehrdeutige Städte und reine Länderangaben bleiben in der Liste ohne Kartenpunkt.
- **Benutzernamen** kommen aus dem Monitor und, wo er keinen kennt, aus der Sitzungsliste des Brokers. Eine Zeile unter der Karte sagt, bei wie vielen Sitzungen noch ein Name fehlt.

## Datenschutz

Umrisse und Ortsliste sind in SSS enthalten (`wwwroot/geo/world.json`, abgeleitet von [Natural Earth](https://www.naturalearthdata.com/), gemeinfrei, und der Städteliste von [GeoNames](https://www.geonames.org/), Lizenz [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): 237.976 Orte aus cities500, ausgewählte Felder). Den Ort bestimmt der Browser selbst, daher **geht keine Adresse, kein Name und kein Standort an einen Kartendienst**, und die Karte funktioniert ohne Internetzugang. Die Client-Adresse gehört nicht zu den Daten der Karte; nur Administratoren sehen unbenannte private Netze als /24 mit Zahl der Geräte. Die Daten werden wie die übrigen Insights aus dem Monitor gelesen (eine Minute zwischengespeichert) und enthalten Namen, deshalb sind sie auf die Helpdesk-Rollen beschränkt.

Zeiträume und letzte Standorte zeigen, wo Menschen waren. SSS speichert davon nichts (die Verbindungen hält der Monitor), das Öffnen der Karte und der Standorte eines Benutzers steht im Audit-Protokoll, und `Sss:Environment:LocationHistoryDays` begrenzt, wie weit sie zurückreichen; `0` lässt nur die Live-Sitzungen übrig. Stimme das **vor** der Nutzung mit dem Datenschutzbeauftragten und, wo vorhanden, dem Betriebsrat ab.

## Offline-Datenbanken aktualisieren

Die Ortsliste ist im Paket enthalten. Zur Aktualisierung auf einem Build-Rechner [cities500.zip](https://download.geonames.org/export/dump/cities500.zip) separat beziehen, im Projekt `python3 scripts/Update-Places.py cities500.zip` ausführen und neu bauen. Die Ortsliste enthält keine IP-Zuordnungen.

Für optionale IP-Schätzungen auf einem Rechner mit Internetzugang die Lizenz von [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite) prüfen und **MMDB** wählen. Nur die Datei ins abgeschottete Netz übertragen. Im Adminbereich **Status → Wirksame Konfiguration → Offline-IP-Datenbank** die MMDB oder MMDB.GZ wählen. Der Browser entpackt lokal, prüft die Formatkennung und bietet `city.mmdb` zum Speichern an (maximal 512 MiB entpackt). Die Kennung belegt keine Echtheit. Der externe Link ist optional. Alternativ die Datei außerhalb von SSS entpacken.

Den Pool stoppen, die bisherige Datei sichern und die neue auf jedem Server unter `<Sss:DataDirectory>\geo\city.mmdb` ablegen. Leserechte sicherstellen, `Sss:Environment:OfflineGeoIp` aktivieren und den Pool starten. Den angezeigten MMDB-Status prüfen. Zum Zurücksetzen die Sicherung bei gestopptem Pool wiederherstellen. Keine externe Abfrage und kein automatischer Download.

Standardmäßig greift die Schätzung bei fehlender Citrix-Stadt. `PreferOfflineGeoIp` bevorzugt einen Treffer auch bei vorhandener Stadt. Eigene Standortregeln haben Vorrang. Die Adresse muss eine geeignete öffentliche Client-IP sein. Provider, NAT und Gateway können den Austrittspunkt statt des Benutzers zeigen. Bei fehlender Datenbank bleiben andere Quellen verfügbar.

[IP Geolocation by DB-IP](https://db-ip.com/) · [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Die MMDB ist nicht Teil des Pakets. Der lokale Leser MaxMind.Db steht unter Apache 2.0.

### Datenbankstatus prüfen

Unter **Status** und **Wirksame Konfiguration** steht, ob SSS beim Prozessstart eine Datei gefunden und geladen hat. Der Datenstand in UTC stammt aus dem MMDB-Kopf. Er ist unabhängig vom Kopierdatum. Nach dem Austausch den Pool neu starten. SSS prüft nicht online, ob es eine neuere Ausgabe gibt.

- `off` bedeutet deaktiviert, auch wenn eine Datei vorhanden ist.
- `ready` bedeutet erfolgreich geöffnet. Die Zähler zeigen Treffer und Abfragen seit dem Start dieses Prozesses. Eine interne Netzregel, eine bereits bekannte Stadt oder ein Cachetreffer kann eine Abfrage vermeiden. Ein Treffer ist kein Beweis für den tatsächlichen Aufenthaltsort.
- `unavailable` oder `invalid` bedeutet Datei, Leserechte, Entpacken und Datenbanktyp prüfen.

[Quellen und Lizenzhinweise](GEO-LICENSES.md)

**Standardpfad auf dem IIS-Server** ist `C:\inetpub\sss\data\geo\city.mmdb`. Bei eigener Konfiguration gilt der im Status angezeigte absolute Pfad. Fehlende Ordner anlegen. `wwwroot\geo\world.json` ist öffentliches Kartenmaterial. Dort keine MMDB ablegen. **Bereit** bestätigt eine geöffnete Datenbank. Das UTC-Datum stammt aus der Datenbank. 0/0 bedeutet keine Abfrage seit Prozessstart. Eigene Netze, private Adressen und bereits von Citrix gelieferte Städte können Abfragen vermeiden. Mit `PreferOfflineGeoIp` wird bei öffentlichen IPs eine erfolgreiche lokale Schätzung bevorzugt.
