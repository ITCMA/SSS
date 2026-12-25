using System.Net;
using MaxMind.Db;

namespace Sss.Web.Services;

public sealed record CityEstimate(string Country, string City, double Latitude, double Longitude);

/// <summary>One read-only local database per process. No network client or address logging.</summary>
public sealed class OfflineCity : IDisposable
{
    private readonly Reader? _reader;
    private readonly ILogger<OfflineCity> _log;
    private long _lookups, _hits;
    public long Lookups => Interlocked.Read(ref _lookups);
    public long Hits => Interlocked.Read(ref _hits);
    public string? DatabaseType { get; }
    public string? BuiltUtc { get; }
    public bool FileFound { get; }
    public Sss.Web.Models.StatusCheck Check() => new("geoip", Status is "ready" or "off",
        $"MMDB {Status} · file={(FileFound ? "yes" : "no")} · {DatabaseType ?? "-"} · UTC {BuiltUtc ?? "-"} · hits/lookups={Hits}/{Lookups}");

    public string Status { get; private set; } = "off";

    public OfflineCity(bool enabled, string data, ILogger<OfflineCity> log)
    {
        _log = log;
        var path = Path.Combine(data, "geo", "city.mmdb");
        FileFound = File.Exists(path);
        if (!enabled) return;
        try
        {
            var reader = new Reader(path);
            if (!reader.Metadata.DatabaseType.Contains("city", StringComparison.OrdinalIgnoreCase))
            {
                reader.Dispose();
                Status = "invalid";
                return;
            }
            DatabaseType = reader.Metadata.DatabaseType;
            BuiltUtc = reader.Metadata.BuildDate.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            _reader = reader;
            Status = "ready";
        }
        catch (Exception ex)
        {
            Status = "unavailable";
            log.LogWarning("Offline city database unavailable ({Type})", ex.GetType().Name);
        }
    }

    public static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (b.Length == 16) return (b[0] & 0xe0) == 0x20 && !(b[0] == 32 && b[1] == 1 && b[2] == 13 && b[3] == 184);
        return b[0] is > 0 and < 224 and not 127 && !NetworkPlaces.IsPrivate(ip.ToString())
            && !(b[0] == 100 && b[1] is >= 64 and <= 127)
            && !(b[0] == 198 && b[1] is 18 or 19)
            && !(b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
            && !(b[0] == 198 && b[1] == 51 && b[2] == 100)
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    public CityEstimate? Find(string? address)
    {
        if (_reader is null || !IPAddress.TryParse(address, out var ip) || !Public(ip)) return null;
        try
        {
            Interlocked.Increment(ref _lookups);
            var row = _reader.Find<Dictionary<string, object>>(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
            var estimate = Decode(row);
            if (estimate is not null) Interlocked.Increment(ref _hits);
            return estimate;
        }
        catch (Exception ex)
        {
            if (Status != "invalid") _log.LogWarning("Offline city lookup failed ({Type})", ex.GetType().Name);
            Status = "invalid";
            return null;
        }
    }

    public static CityEstimate? Decode(Dictionary<string, object>? row)
    {
        static object? Get(object? obj, string key) => (obj as IDictionary<string, object>)?.TryGetValue(key, out var v) == true ? v : null;
        var loc = Get(row, "location");
        if (Get(loc, "latitude") is not double lat || Get(loc, "longitude") is not double lon ||
            lat is not (>= -90 and <= 90) || lon is not (>= -180 and <= 180) ||
            Get(Get(row, "country"), "iso_code") is not string { Length: 2 } cc ||
            Get(Get(Get(row, "city"), "names"), "en") is not string { Length: > 0 } city) return null;
        return new(cc, city, lat, lon);
    }

    public void Dispose() => _reader?.Dispose();
}
