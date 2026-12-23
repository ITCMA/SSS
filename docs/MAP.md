# Map tab

[Deutsch](MAP.de.md)

![Map tab](img/map-light.png)

The **Map** tab (every helpdesk level) shows from where devices connect: **live**, or over the last **hour, 12 hours, 24 hours, 7 days or 30 days**. Live counts sessions; the periods count each device once per place, with its latest connection.

## Where the places come from

1. **Citrix**: `ClientLocationCountry` and `ClientLocationCity` of the connection in the Monitor. Many on-premises sites do not have these fields or leave them empty; then no session can be placed from them.
2. **Your own networks**: give the networks in `Sss:Environment:Locations` a country and a city, and offices appear on the map without any help from Citrix:

```json
"Environment": {
  "Locations": [
    { "Name": "Head office", "Networks": [ "10.20.0.0/16" ], "Country": "Germany", "City": "Berlin", "Kind": "Office" },
    { "Name": "VPN",         "Networks": [ "10.99.0.0/16" ], "Kind": "Vpn" }
  ]
}
```

For a connection through a gateway the place Citrix reports wins, because private addresses of home routers can look like those of an office. SSS never asks a geolocation service on the internet, so a device at home stays without a place when Citrix reports none.

**When dots are missing**, a box under the map says how many devices are affected and why. Often Citrix simply names no place, for recent connections in particular; a longer period can then show more. For **administrators** the box can be opened: it lists the private networks devices came from directly and that have no name yet (as /24 with the number of devices), and an example to copy into `sss.config.json`. *How do they come in?* beside the map works in every case: own network, from outside through the gateway, VPN, direct, or not known.

## Last places of a user

*Last places* in a list of the map, or the card in the user's view on the Helpdesk tab, shows from where a user connected in the last days: place or network, gateway or direct, on how many days, with which devices, and when last. A network with a `Kind` is shown as office, home office or VPN. Without it SSS compares the days: the **usual** place, a **regular** one (at least three days, several entries are possible; through the gateway it is probably the home office) and **elsewhere than usual**. These are conclusions from connections, not proof of where somebody was.

## Using the map

- **Zoom and move**: mouse wheel, the + and − buttons, or the keys + − and the arrow keys with the map focused; drag to move. *Whole world* (or Esc, or the × of the place box) flies back to the whole world and clears the selection and the search.
- **Places**: a circle per place with the number of devices and the name of the place (city, otherwise country); many devices behind one provider address are one place. A click on a cloud of devices flies in (about a second, zooming out a little on long trips) until every device is its own dot. Hovering a dot shows an info box with the place, the number of sessions and the users there. A click lists the sessions (user, device, place, machine, delivery group) with *Show on map*, *Last places* and *Open user*.
- **Countries** with devices are coloured, the more devices the stronger. Period, place, user and zoom stay as they are when the data is refreshed.
- **Search** (live filter, it reacts from the first letter): user, device, machine, delivery group or city. The matches turn red, the other places fade, and both lists under the map are filtered; *Show* flies to the first match.
- **Lists**: under the map, closed by default, are all sessions with a known location and all sessions without a usable one (while you search they open and show only the matches).
- **Approximate positions**: the position of a city is looked up in a bundled list of about 40,000 cities. A city that is not in the list gets its own dot named after the city, in the middle of its country (orange, marked as approximate). Sessions without a country (internal addresses, older clients) cannot be placed and are listed under the map.
- **User names** come from the Monitor and, where it has none, from the Broker session list. A line under the map says how many sessions still have no name.

## Privacy

The outlines and the place list are bundled with SSS (`wwwroot/geo/world.json`, derived from [Natural Earth](https://www.naturalearthdata.com/), public domain, and the city list of [GeoNames](https://www.geonames.org/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): about 40,000 cities from 15,000 inhabitants). The browser finds the position itself, so **no address, name or location is sent to a map service**, and the map works without internet access. The client address is not part of the data the map receives; only administrators see private networks without a name, as /24 with the number of devices. The data is read from the Monitor like the other Insights (cached for a minute) and shows names, so it is limited to the helpdesk roles.

Periods and last places show where people were. SSS stores none of it (the Monitor keeps the connections), opening the map and the places of a user is written to the audit trail, and `Sss:Environment:LocationHistoryDays` limits how far back they go; `0` leaves only the live sessions. Agree on it with your data protection officer and, where one exists, the works council **before** you use it.
