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

Create one entry per office or branch. The longest prefix wins. Optional numeric `Latitude` and `Longitude` set the pin directly. Otherwise SSS resolves the city name locally. A city centre is not a device position.

Private addresses behind a gateway do not identify an office. A home network may use the same subnet. Networks marked `Vpn` have no device pin. When the connection path is unknown a matching network rule may apply. Historical connections use today's rules.

**Source** shows origin and precision. Administrators also see the original Citrix location and assigned network. An unambiguous city can still be wrong if the input was wrong.

**When dots are missing**, a box under the map says how many devices are affected and why. Often Citrix simply names no place, for recent connections in particular; a longer period can then show more. For **administrators** the box can be opened: it lists the private networks devices came from directly and that have no name yet (as /24 with the number of devices), and an example to copy into `sss.config.json`. *How do they come in?* beside the map works in every case: own network, from outside through the gateway, VPN, direct, or not known.

## Last places of a user

*Last places* in a list of the map, or the card in the user's view on the Helpdesk tab, shows from where a user connected in the last days: place or network, gateway or direct, on how many days, with which devices, and when last. A network with a `Kind` is shown as office, home office or VPN. Without it SSS compares the days: the **usual** place, a **regular** one (at least three days, several entries are possible; through the gateway it is probably the home office) and **elsewhere than usual**. These are conclusions from connections, not proof of where somebody was.

## Using the map

- **Zoom and move**: mouse wheel, the + and − buttons, or the keys + − and the arrow keys with the map focused; drag to move. *Whole world* (or Esc, or the × of the place box) flies back to the whole world and clears the selection and the search.
- **Places** keep their coordinates. Nearby places cluster at each zoom level. Click to see the list and zoom in. Devices at identical coordinates share one pin.
- **Countries** with devices are coloured, the more devices the stronger. Period, place, user and zoom stay as they are when the data is refreshed.
- **Search** (live filter, it reacts from the first letter): user, device, machine, delivery group or city. The matches turn red, the other places fade, and both lists under the map are filtered; *Show* flies to the first match.
- **Lists**: under the map, closed by default, are all sessions with a known location and all sessions without a usable one (while you search they open and show only the matches).
- Missing or ambiguous cities and country-only records stay in the list without a pin.
- **User names** come from the Monitor and, where it has none, from the Broker session list. A line under the map says how many sessions still have no name.

## Privacy

The outlines and the place list are bundled with SSS (`wwwroot/geo/world.json`, derived from [Natural Earth](https://www.naturalearthdata.com/), public domain, and the city list of [GeoNames](https://www.geonames.org/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): 237,976 places from cities500, selected fields). The browser finds the position itself, so **no address, name or location is sent to a map service**, and the map works without internet access. The client address is not part of the data the map receives; only administrators see private networks without a name, as /24 with the number of devices. The data is read from the Monitor like the other Insights (cached for a minute) and shows names, so it is limited to the helpdesk roles.

Periods and last places show where people were. SSS stores none of it (the Monitor keeps the connections), opening the map and the places of a user is written to the audit trail, and `Sss:Environment:LocationHistoryDays` limits how far back they go; `0` leaves only the live sessions. Agree on it with your data protection officer and, where one exists, the works council **before** you use it.

## Updating offline data

The place list ships with SSS. To refresh it, separately obtain [cities500.zip](https://download.geonames.org/export/dump/cities500.zip) on a build machine, run `python3 scripts/Update-Places.py cities500.zip` in the project and rebuild. The place list has no IP ranges.

For optional IP estimates review the [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite) licence on a connected machine and select **MMDB**. Transfer only the file into the isolated network. In **Status → Effective configuration → Offline IP database** choose MMDB or MMDB.GZ. The browser unpacks locally, checks the format marker and offers `city.mmdb` for saving (512 MiB unpacked limit). This does not verify authenticity. The external link is optional. Alternatively decompress outside SSS.

Stop the pool, back up the previous file and install the new one on each server at `<Sss:DataDirectory>\geo\city.mmdb`. Grant read access, enable `Sss:Environment:OfflineGeoIp`, start the pool and check the MMDB status. Restore the backup with the pool stopped to roll back. No external lookup or automatic download.

By default IP estimates fill missing Citrix cities. `PreferOfflineGeoIp` prefers successful estimates even when Citrix provides a city. Configured sites take priority. A suitable public client IP is required. NAT, providers and gateways can locate the exit point instead. Other sources remain available without a database.

[IP Geolocation by DB-IP](https://db-ip.com/) · [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The MMDB is separate. The local MaxMind.Db reader uses Apache 2.0.

### Checking database status

Status and Effective configuration show whether the file was visible and loaded at process startup. UTC build time comes from MMDB metadata, independent of file timestamps. Restart the pool after replacement. SSS never checks for updates online.

- `off` means disabled even when the file exists.
- `ready` means the reader opened it. Hits and lookups count successful estimates and attempts since process startup. Internal rules, known cities and cached results can avoid a lookup. A hit does not prove a physical location.
- For `unavailable` or `invalid`, check the file, permissions, decompression and database type.

[Data and licence notices](GEO-LICENSES.md)

**Default IIS path** is `C:\inetpub\sss\data\geo\city.mmdb`. Follow the absolute path in Status for custom installations. Create missing directories. `wwwroot\geo\world.json` is public map data. Never put MMDB files there. Ready confirms an open database. UTC indicates its build date. 0/0 means no lookup since startup. Site matches, private addresses and existing Citrix cities can bypass lookup. Enable `PreferOfflineGeoIp` to prefer successful offline public IP estimates.
