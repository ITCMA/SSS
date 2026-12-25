# Geographic data and software notices

The SSS application licence does not replace the licences for third-party data.

- [GeoNames](https://www.geonames.org/), [cities500](https://download.geonames.org/export/dump/readme.txt), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). SSS selects names, ASCII variants, country codes, coordinates and population and converts them to JSON. Identical ASCII variants are omitted.
- [Natural Earth](https://www.naturalearthdata.com/about/terms-of-use/). The map uses adapted country shapes and names from public domain data.
- [IP Geolocation by DB-IP](https://db-ip.com/). The optional [IP to City Lite](https://db-ip.com/db/download/ip-to-city-lite) database is licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). SSS reads selected fields locally. The database is supplied separately by the operator. Keep the DB-IP link on pages using or displaying its results. Other databases have their own terms.
- [MaxMind.Db](https://www.nuget.org/packages/MaxMind.Db/5.3.0), MaxMind, Inc., Apache License 2.0. See the [licence text](../LICENSE). The reader licence does not grant rights to any GeoIP or GeoLite dataset.

Preserve attribution, licence links and change notices when redistributing. No endorsement by the data providers is implied.

## Windows runtime notices

The self-contained Windows package includes the .NET and ASP.NET Core runtime licence texts and third-party notices under `docs/licenses/`, grouped by the runtime versions in `app/Sss.Web.deps.json`. Keep these notices with redistributed packages. The City MMDB is excluded. No IP database licence is granted by the application package.
