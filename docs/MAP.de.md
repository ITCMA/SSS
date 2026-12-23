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

Bei einer Verbindung über ein Gateway gewinnt der Ort, den Citrix meldet, weil private Adressen von Heimroutern wie die eines Büros aussehen können. SSS fragt nie einen Geolokalisierungsdienst im Internet; ein Gerät zu Hause bleibt deshalb ohne Ort, wenn Citrix keinen meldet.

**Fehlen Punkte**, sagt ein Kasten unter der Karte, wie viele Geräte betroffen sind und warum. Oft nennt Citrix einfach keinen Ort, gerade bei neuen Verbindungen; ein längerer Zeitraum kann dann mehr zeigen. **Administratoren** können den Kasten aufklappen: Er nennt die privaten Netze, aus denen Geräte direkt kamen und die noch keinen Namen haben (als /24 mit Zahl der Geräte), und ein Beispiel zum Kopieren in die `sss.config.json`. *Wie kommen sie herein?* neben der Karte funktioniert in jedem Fall: eigenes Netz, von außen über das Gateway, VPN, direkt oder nicht bekannt.

## Letzte Standorte eines Benutzers

*Letzte Standorte* in einer Liste der Karte oder die Kachel in der Benutzeransicht des Helpdesks zeigt, von wo sich ein Benutzer in den letzten Tagen verbunden hat: Ort oder Netz, Gateway oder direkt, an wie vielen Tagen, mit welchen Geräten und wann zuletzt. Ein Netz mit `Kind` erscheint als Büro, Homeoffice oder VPN. Ohne diese Angabe vergleicht SSS die Tage: der **übliche** Ort, ein **regelmäßiger** (ab drei Tagen; über das Gateway vermutlich das Homeoffice) und ein **anderer Ort als üblich**. Das sind Schlüsse aus Verbindungen, kein Beweis, wo jemand war.

## Bedienung

- **Zoomen und verschieben**: Mausrad, die Knöpfe + und −, oder die Tasten + − und die Pfeiltasten bei fokussierter Karte; zum Verschieben ziehen. *Ganze Welt* (oder Esc, oder das × der Orts-Box) fliegt zurück auf die ganze Welt und hebt Auswahl und Suche auf.
- **Orte**: ein Kreis je Ort mit der Zahl der Geräte und dem Namen des Orts (Stadt, sonst Land); viele Geräte hinter einer Provider-Adresse sind ein Ort. Ein Klick auf eine Geräte-Wolke fliegt hinein (etwa eine Sekunde, bei langen Strecken erst etwas heraus) bis jedes Gerät ein eigener Punkt ist. Der Mauszeiger auf einem Punkt zeigt eine Info-Box mit Ort, Zahl der Sitzungen und den Benutzern dort. Ein Klick listet die Sitzungen (Benutzer, Gerät, Ort, Maschine, Bereitstellungsgruppe) mit *Auf Karte zeigen*, *Letzte Standorte* und *Benutzer öffnen*.
- **Länder** mit Geräten sind eingefärbt, je mehr Geräte, desto kräftiger. Zeitraum, Ort, Benutzer und Zoom bleiben beim Aktualisieren erhalten.
- **Suche** (Live-Filter, reagiert ab dem ersten Buchstaben): Benutzer, Gerät, Maschine, Bereitstellungsgruppe oder Ort. Treffer werden rot, die übrigen Orte verblassen, und beide Listen unter der Karte werden gefiltert; *Zeigen* fliegt zum ersten Treffer.
- **Listen**: Unter der Karte stehen, standardmäßig eingeklappt, alle Sitzungen mit bekanntem Standort und alle ohne verwertbaren Standort (bei einer Suche öffnen sie sich und zeigen nur die Treffer).
- **Ungefähre Positionen**: Die Position einer Stadt stammt aus einer mitgelieferten Liste mit rund 40.000 Städten. Eine Stadt, die nicht in der Liste steht, bekommt einen eigenen Punkt mit ihrem Namen in der Mitte ihres Landes (orange, als ungefähr gekennzeichnet). Sitzungen ohne Land (interne Adressen, ältere Clients) lassen sich nicht platzieren und stehen unter der Karte.
- **Benutzernamen** kommen aus dem Monitor und, wo er keinen kennt, aus der Sitzungsliste des Brokers. Eine Zeile unter der Karte sagt, bei wie vielen Sitzungen noch ein Name fehlt.

## Datenschutz

Umrisse und Ortsliste sind in SSS enthalten (`wwwroot/geo/world.json`, abgeleitet von [Natural Earth](https://www.naturalearthdata.com/), gemeinfrei, und der Städteliste von [GeoNames](https://www.geonames.org/), Lizenz [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): rund 40.000 Städte ab 15.000 Einwohnern). Den Ort bestimmt der Browser selbst, daher **geht keine Adresse, kein Name und kein Standort an einen Kartendienst**, und die Karte funktioniert ohne Internetzugang. Die Client-Adresse gehört nicht zu den Daten der Karte; nur Administratoren sehen unbenannte private Netze als /24 mit Zahl der Geräte. Die Daten werden wie die übrigen Insights aus dem Monitor gelesen (eine Minute zwischengespeichert) und enthalten Namen, deshalb sind sie auf die Helpdesk-Rollen beschränkt.

Zeiträume und letzte Standorte zeigen, wo Menschen waren. SSS speichert davon nichts (die Verbindungen hält der Monitor), das Öffnen der Karte und der Standorte eines Benutzers steht im Audit-Protokoll, und `Sss:Environment:LocationHistoryDays` begrenzt, wie weit sie zurückreichen; `0` lässt nur die Live-Sitzungen übrig. Stimme das **vor** der Nutzung mit dem Datenschutzbeauftragten und, wo vorhanden, dem Betriebsrat ab.
