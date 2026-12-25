"""Rebuild the public place list offline from GeoNames cities500.zip (CC BY 4.0)."""
import json
from pathlib import Path
import sys
import zipfile

world = Path(__file__).resolve().parents[1] / 'src/Sss.Web/wwwroot/geo/world.json'
geo = json.loads(world.read_text(encoding='utf-8'))
places = []
with zipfile.ZipFile(sys.argv[1]) as archive, archive.open('cities500.txt') as rows:
    for row in rows:
        f = row.decode('utf-8').split('\t')
        lat, lon = float(f[4]), float(f[5])
        if not (-90 <= lat <= 90 and -180 <= lon <= 180):
            raise ValueError('Invalid coordinates')
        places.append([f[1], f[2] if f[2] != f[1] else '', f[8], lat, lon, int(f[14])])
if len(places) < 100000:
    raise ValueError('Incomplete cities500 dataset')
geo['places'] = places
geo['source'] = 'GeoNames cities500, CC BY 4.0, https://www.geonames.org/ (selected fields)'
world.write_text(json.dumps(geo, ensure_ascii=False, separators=(',', ':'))+'\n', encoding='utf-8')
print(len(places), world.stat().st_size)
