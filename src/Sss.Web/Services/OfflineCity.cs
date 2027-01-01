using System.Net;
using MaxMind.Db;

namespace Sss.Web.Services;

public sealed record CityEstimate(string Country, string City, double Latitude, double Longitude);

/// <summary>One read-only local database per process. No network client or address logging.</summary>
public sealed class OfflineCity : IDisposable
{
    public const int ImportLimit = 256 * 1024 * 1024;
    private readonly object gate = new();
    private readonly SemaphoreSlim importing = new(1, 1);
    private Reader? reader;
    private readonly ILogger<OfflineCity> log;
    private readonly string path;
    private readonly bool enabled;
    private DateTime loadedWriteTime;
    private long lookups, hits;
    public long Lookups => Interlocked.Read(ref lookups);
    public long Hits => Interlocked.Read(ref hits);
    public string? DatabaseType { get; private set; }
    public string? BuiltUtc { get; private set; }
    public bool FileFound => File.Exists(path);
    public string Status { get; private set; } = "off";

    public Sss.Web.Models.StatusCheck Check() => new("geoip", Status is "ready" or "off",
        $"MMDB {Status} · file={(FileFound ? "yes" : "no")} · {DatabaseType ?? "-"} · UTC {BuiltUtc ?? "-"} · hits/lookups={Hits}/{Lookups}");

    public OfflineCity(bool enabled, string data, ILogger<OfflineCity> log)
    {
        this.log = log;
        this.enabled = enabled;
        path = Path.Combine(data, "geo", "city.mmdb");
        Reload();
    }

    private void Reload()
    {
        if (!enabled) return;
        try
        {
            loadedWriteTime = File.GetLastWriteTimeUtc(path);
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var next = new Reader(input);
            if (!IsCity(next))
            {
                next.Dispose();
                Status = "invalid";
                return;
            }
            reader?.Dispose();
            reader = next;
            DatabaseType = next.Metadata.DatabaseType;
            BuiltUtc = BuildDate(next);
            Status = "ready";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDatabaseException or ArgumentException)
        {
            Status = "unavailable";
            log.LogWarning("Offline city database unavailable ({Type})", ex.GetType().Name);
        }
    }

    private static bool IsCity(Reader db) => db.Metadata.DatabaseType.Contains("city", StringComparison.OrdinalIgnoreCase);
    private static string BuildDate(Reader db) =>
        db.Metadata.BuildDate.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public async Task<object> ImportAsync(Stream input, bool install, string? revision, CancellationToken ct)
    {
        if (!await importing.WaitAsync(0, ct)) throw new EditFailure("conflict");
        var folder = Path.GetDirectoryName(path)!;
        var stage = Path.Combine(folder, ".city-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(folder);
            var backup = Path.Combine(folder, "city.previous.mmdb");
            var lockPath = Path.Combine(folder, ".city.lock");
            foreach (var file in new[] { folder, path, backup, lockPath })
                if (new FileInfo(file).LinkTarget is not null) throw new EditFailure("readonly");
            using var lease = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            await using (var output = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[65536];
                long total = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += count;
                    if (total > ImportLimit) throw new EditFailure("size");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                }
                output.Flush(true);
            }
            var info = new FileInfo(path);
            var current = info.Exists ? $"{info.Length}-{info.LastWriteTimeUtc.Ticks}" : "none";
            string? existingBuild = null;
            if (info.Exists)
            {
                try { using var existing = new Reader(path, FileAccessMode.MemoryMapped); existingBuild = BuildDate(existing); }
                catch (Exception ex) when (ex is InvalidDatabaseException or ArgumentException or IOException) { }
            }
            string build, type;
            using (var next = new Reader(stage, FileAccessMode.MemoryMapped))
            {
                if (!IsCity(next) || next.Metadata.BuildDate > DateTime.UtcNow.AddDays(1)) throw new EditFailure("invalid");
                build = BuildDate(next);
                type = next.Metadata.DatabaseType;
                // Exercise both address families supported by City databases before installing.
                _ = next.Find<Dictionary<string, object>>(IPAddress.Parse("8.8.8.8"));
                if (next.Metadata.IPVersion == 6) _ = next.Find<Dictionary<string, object>>(IPAddress.Parse("2001:4860:4860::8888"));
            }
            if (install)
            {
                if (revision != current) throw new EditFailure("conflict");
                lock (gate)
                {
                    if (info.Exists) File.Replace(stage, path, backup);
                    else File.Move(stage, path);
                    Reload();
                }
            }
            return new { current, existingBuild, build, type, status = Status };
        }
        finally
        {
            try { if (File.Exists(stage)) File.Delete(stage); } finally { importing.Release(); }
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

    public CityEstimate? Find(string? address) => Find(address, true);

    public CityEstimate? Find(string? address, bool count)
    {
        if (!enabled || !IPAddress.TryParse(address, out var ip) || !Public(ip)) return null;
        lock (gate)
        {
            if (File.GetLastWriteTimeUtc(path) != loadedWriteTime) Reload();
            if (reader is null) return null;
            try
            {
                if (count) Interlocked.Increment(ref lookups);
                var estimate = Decode(reader.Find<Dictionary<string, object>>(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));
                if (estimate is not null && count) Interlocked.Increment(ref hits);
                return estimate;
            }
            catch (Exception ex) when (ex is InvalidDatabaseException or ArgumentException or IOException)
            {
                if (Status != "invalid") log.LogWarning("Offline city lookup failed ({Type})", ex.GetType().Name);
                Status = "invalid";
                return null;
            }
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

    public void Dispose() => reader?.Dispose();
}
