using System.Collections.Concurrent;
using System.Net;
using Sss.Web.Citrix;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>One device on the world map: who, from where, how it came in and where the session runs. Source says who named the place: "citrix" (reported by the
/// Monitor) or "network" (one of your own networks); null = no place known. Way is "gateway", "direct" or "unknown".</summary>
public sealed record MapPoint(string User, string? Sid, string? Device, string Country, string City, string? Machine, string? Group, string? Platform, bool Desktop,
    string? Network = null, string? Kind = null, string Way = "unknown", string? Source = null, DateTimeOffset? At = null, int Connections = 1, bool Internal = false,
    double? Latitude = null, double? Longitude = null, string? ReportedCountry = null, string? ReportedCity = null);

/// <summary>The devices of a period for the map. NoUserId = sessions for which the Monitor names no user; Unresolved = sessions whose user id the user table did
/// not return; CitrixFields = whether this site has location fields at all (null = not known); Networks = whether own networks have a place.</summary>
public sealed record MapView(DateTimeOffset At, IReadOnlyList<MapPoint> Points, bool Demo, int NoUserId = 0, int Unresolved = 0, string Period = "live", bool Truncated = false,
    bool? CitrixFields = null, bool Networks = false, IReadOnlyList<UnnamedNetwork>? Unnamed = null);

/// <summary>A private network (/24) devices came from without a gateway and that has no name in the configuration yet. Only administrators get this list.</summary>
public sealed record UnnamedNetwork(string Network, int Devices);

/// <summary>One place a user connected from. Kind: "office", "home", "vpn" or "other" as set for your own network; without a setting "usual" (most days), "regular" (again and again), "away"
/// (Citrix names another place than usual) or "" (cannot be told).</summary>
public sealed record UserPlace(string? Network, string Country, string City, string Way, string Kind, int Connections, int Days, DateTimeOffset First, DateTimeOffset Last, bool Current, IReadOnlyList<string> Devices, bool Internal, double? Latitude = null, double? Longitude = null, string? Source = null);

/// <summary>Where a user connected from in the last days, the latest place first.</summary>
public sealed record UserPlaces(int Days, IReadOnlyList<UserPlace> Places, bool? CitrixFields, bool Networks, bool Demo = false);

/// <summary>Assigns the address of a client to one of your own networks (Sss:Environment:Locations). The most specific network wins.</summary>
public sealed class NetworkPlaces
{
    private readonly List<(LocationOptions Location, IPNetwork Net)> _nets;

    public OfflineCity? Database { get; }
    public bool PreferOfflineGeoIp { get; init; }
    public NetworkPlaces(IEnumerable<LocationOptions> locations, OfflineCity? database = null)
    {
        Database = database;
        _nets = locations.Where(l => l.Name.Length > 0)
        .SelectMany(l => l.Networks.Select(n => (Location: l, Net: EnvironmentService.ParseNetwork(n)))).Where(x => x.Net is not null)
        .Select(x => (x.Location, Net: x.Net!.Value)).OrderByDescending(x => x.Net.PrefixLength).ToList();
    }

    public bool Any => _nets.Count > 0;
    public bool AnyPlace => _nets.Any(n => n.Location.Country.Length > 0 || n.Location.Latitude.HasValue);

    public LocationOptions? Match(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        foreach (var (location, net) in _nets) if (net.Contains(ip)) return location;
        return null;
    }

    public IReadOnlyList<LocationOptions> Matches(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return [];
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return _nets.Where(x => x.Net.Contains(ip)).Select(x => x.Location).Distinct().ToList();
    }

    /// <summary>An address of a private network (RFC 1918, link-local, unique local). It says nothing about the place: home routers use the same ranges as offices.</summary>
    public static bool IsPrivate(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        return b.Length == 4
            ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
            : ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
    }
}

/// <summary>Where the devices are: live and over a period for the world map, and the last places of one user. The place comes from Citrix when the site reports
/// one, otherwise from your own networks. Nothing is asked from the internet and nothing is stored; the Monitor keeps the connections.</summary>
public sealed class LocationService(SssOptions options, IMonitorClient? monitor, IHelpdeskProvider? helpdesk, TimeProvider clock, bool demo = false, OfflineCity? database = null)
{
    public static readonly IReadOnlyDictionary<string, TimeSpan> Periods = new Dictionary<string, TimeSpan>
    {
        ["live"] = TimeSpan.Zero, ["1h"] = TimeSpan.FromHours(1), ["12h"] = TimeSpan.FromHours(12), ["24h"] = TimeSpan.FromHours(24), ["7d"] = TimeSpan.FromDays(7), ["30d"] = TimeSpan.FromDays(30),
    };

    /// <summary>A refresh by hand never asks Citrix again for something younger than this.</summary>
    public static readonly TimeSpan MinimumAge = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, MapView View)> _maps = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly NetworkPlaces _own = new(demo && options.Environment.Locations.Length == 0 ? DemoLocations() : options.Environment.Locations, demo ? null : database) { PreferOfflineGeoIp = options.Environment.PreferOfflineGeoIp };

    /// <summary>How many days back places may be shown (0 = live only).</summary>
    public int HistoryDays => Math.Clamp(options.Environment.LocationHistoryDays, 0, 30);

    public bool Allowed(string period) => Periods.TryGetValue(period, out var span) && span <= TimeSpan.FromDays(HistoryDays);

    private static TimeSpan CacheFor(string period) => period switch { "live" or "1h" => TimeSpan.FromSeconds(60), "12h" or "24h" => TimeSpan.FromMinutes(5), _ => TimeSpan.FromMinutes(30) };

    private MapView? Cached(string period, bool fresh) =>
        _maps.TryGetValue(period, out var c) && clock.GetUtcNow() - c.At < (fresh ? MinimumAge : CacheFor(period)) ? c.View : null;

    public async Task<MapView> MapAsync(string period, bool fresh, CancellationToken ct)
    {
        if (!Allowed(period)) throw new ArgumentException("Unknown period.");
        if (Cached(period, fresh) is { } hit) return hit;
        await _gate.WaitAsync(ct);
        try
        {
            if (Cached(period, fresh) is { } hit2) return hit2;
            var now = clock.GetUtcNow();
            var view = demo ? new MapView(now, DemoPoints(period, now), true, Period: period, CitrixFields: true, Networks: true, Unnamed: [new("10.40.8.0/24", 3), new("10.40.9.0/24", 1)])
                : monitor is null ? new MapView(now, [], false, Period: period)
                : period == "live" ? await LiveAsync(monitor, now, ct) : await HistoryAsync(monitor, period, now, ct);
            _maps[period] = (now, view);
            return view;
        }
        finally { _gate.Release(); }
    }

    private async Task<MapView> LiveAsync(IMonitorClient m, DateTimeOffset now, CancellationToken ct)
    {
        var live = await m.GetFarmLiveAsync(ct);
        var users = await m.GetUsersByIdAsync(live.Select(x => x.UserId).OfType<long>().Distinct(), ct);
        var points = MapPoints(live, users, await NamesAsync(ct), _own);
        return new MapView(now, points, false, live.Count(x => x.UserId is null), live.Count(x => x.UserId is { } id && !users.ContainsKey(id)), "live", false, await m.HasClientLocationAsync(ct), _own.AnyPlace,
            UnnamedNetworks(live.Select(x => (x.ClientAddress, x.ClientName, EnvironmentService.WayOf(x.ConnectedVia, x.ClientName, x.Machine))), _own));
    }

    /// <summary>The private networks without a name, those with the most devices first. Connections through a gateway are left out: there the address is that of a home router.</summary>
    public static IReadOnlyList<UnnamedNetwork> UnnamedNetworks(IEnumerable<(string? Address, string? Device, string Way)> devices, NetworkPlaces own) => devices
        .Where(d => d.Way == "direct" && NetworkPlaces.IsPrivate(d.Address) && own.Match(d.Address) is null)
        .Select(d => (Ip: IPAddress.Parse(d.Address!), d.Device)).Select(d => (Ip: d.Ip.IsIPv4MappedToIPv6 ? d.Ip.MapToIPv4() : d.Ip, d.Device))
        .Where(d => d.Ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && d.Ip.GetAddressBytes()[0] != 169)
        .GroupBy(d => string.Join('.', d.Ip.GetAddressBytes().Take(3)) + ".0/24")
        .Select(g => new UnnamedNetwork(g.Key, g.Select(d => string.IsNullOrWhiteSpace(d.Device) ? d.Ip.ToString() : d.Device.ToLowerInvariant()).Distinct().Count()))
        .OrderByDescending(n => n.Devices).ThenBy(n => n.Network, StringComparer.Ordinal).Take(10).ToList();

    private async Task<MapView> HistoryAsync(IMonitorClient m, string period, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Periods[period];
        var connections = await m.GetConnectionsAsync(since, ct);
        // the session of a connection names the user and the machine; sessions that run longer than the period are among the live ones
        var sessions = new Dictionary<string, MonitorSession>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in await m.GetFarmLiveAsync(ct)) sessions[s.SessionKey] = s;
        foreach (var s in await m.GetRecentAsync(since.AddDays(-1), ct)) sessions.TryAdd(s.SessionKey, s);
        var users = await m.GetUsersByIdAsync(connections.Rows.Select(c => sessions.TryGetValue(c.SessionKey, out var s) ? s.UserId : null).OfType<long>().Distinct(), ct);
        return new MapView(now, Devices(connections.Rows, sessions, users, _own), false, 0, 0, period, connections.Truncated, await m.HasClientLocationAsync(ct), _own.AnyPlace,
            UnnamedNetworks(connections.Rows.Select(c => (c.Address, c.Client, EnvironmentService.WayOf(c.Via, c.Client, sessions.GetValueOrDefault(c.SessionKey)?.Machine))), _own));
    }

    // the Broker names the user of every session it knows (also when the user table of the Monitor does not): matched by the session key
    private async Task<IReadOnlyDictionary<string, (string Name, string Sid)>> NamesAsync(CancellationToken ct)
    {
        var byKey = new Dictionary<string, (string Name, string Sid)>(StringComparer.OrdinalIgnoreCase);
        if (helpdesk is null) return byKey;
        try
        {
            foreach (var h in (await helpdesk.ListLiveAsync(null, 3000, ct)).Sessions)
                if (h.Session.SessionKey is { Length: > 0 } key && !string.IsNullOrWhiteSpace(h.UserName)) byKey[key] = (h.UserName, h.UserSid);
        }
        catch (ProviderUnavailableException) { /* the Broker is optional here */ }
        return byKey;
    }

    public sealed record Place(string Country, string City, string? Network, string? Kind, string? Source, double? Latitude = null, double? Longitude = null);

    // Private client networks behind a gateway can overlap an office. A VPN identifies a tunnel, not the user's location.
    public static Place PlaceOf(NetworkPlaces? own, string? address, string? country, string? city, string way)
    {
        country = (country ?? "").Trim();
        city = (city ?? "").Trim();
        var target = own?.Match(address);
        if (way == "gateway" && NetworkPlaces.IsPrivate(address) && target?.Kind.ToLowerInvariant() != "vpn") target = null;
        var kind = target?.Kind.ToLowerInvariant();
        if (kind == "vpn") return new("", "", target!.Name, kind, null);
        if (target is not null && (target.Country.Length > 0 || target.Latitude.HasValue))
            return new(target.Country, target.City, target.Name, kind, "network", target.Latitude, target.Longitude);
        if ((city.Length == 0 || own?.PreferOfflineGeoIp == true) && own?.Database?.Find(address) is { } estimate)
            return new(estimate.Country, estimate.City, target?.Name, kind, "geoip", estimate.Latitude, estimate.Longitude);
        return new(country, city, target?.Name, kind, country.Length + city.Length > 0 ? "citrix" : null);
    }

    /// <summary>One point per live session (at most 3000), the sessions of one user next to each other.</summary>
    public static IReadOnlyList<MapPoint> MapPoints(IReadOnlyList<MonitorSession> live, IReadOnlyDictionary<long, MonitorUser> users,
        IReadOnlyDictionary<string, (string Name, string Sid)>? byKey = null, NetworkPlaces? own = null) => live
        .Select(s =>
        {
            var (name, sid) = s.UserId is { } id && users.TryGetValue(id, out var u) ? (u.Name, (string?)u.Sid) : byKey is not null && byKey.TryGetValue(s.SessionKey, out var b) ? (b.Name, b.Sid) : ("", null);
            var way = EnvironmentService.WayOf(s.ConnectedVia, s.ClientName, s.Machine);
            var p = PlaceOf(own, s.ClientAddress, s.ClientCountry, s.ClientCity, way);
            return new MapPoint(name, sid, s.ClientName, p.Country, p.City, s.Machine, s.DesktopGroup, s.ClientPlatform, s.IsDesktop, p.Network, p.Kind, way, p.Source, s.Start, 1, NetworkPlaces.IsPrivate(s.ClientAddress), p.Latitude, p.Longitude, s.ClientCountry, s.ClientCity);
        })
        .OrderBy(p => p.User, StringComparer.OrdinalIgnoreCase).Take(3000).ToList();

    /// <summary>The devices of a period: one point per user, device and place, with the latest connection there and how many there were (at most 3000).</summary>
    public static IReadOnlyList<MapPoint> Devices(IReadOnlyList<ConnectionRecord> connections, IReadOnlyDictionary<string, MonitorSession> sessions, IReadOnlyDictionary<long, MonitorUser> users, NetworkPlaces? own) => connections
        .Select(c =>
        {
            sessions.TryGetValue(c.SessionKey, out var s);
            var user = s?.UserId is { } id && users.TryGetValue(id, out var u) ? u : null;
            var way = EnvironmentService.WayOf(c.Via, c.Client, s?.Machine);
            var p = PlaceOf(own, c.Address, c.Country, c.City, way);
            return new MapPoint(user?.Name ?? "", user?.Sid, c.Client, p.Country, p.City, s?.Machine, s?.DesktopGroup, c.Platform, s?.IsDesktop ?? false, p.Network, p.Kind, way, p.Source, c.At, 1, NetworkPlaces.IsPrivate(c.Address), p.Latitude, p.Longitude, c.Country, c.City);
        })
        // a connection without a user and without a device name cannot be told apart from others: every one counts
        .GroupBy(p => (User: p.User.ToLowerInvariant(), Device: (p.Device ?? (p.User.Length > 0 ? "" : p.At?.ToString("O")) ?? "").ToLowerInvariant(), p.Country, p.City, p.Network, p.Way, p.Latitude, p.Longitude, p.Source))
        .Select(g => g.MaxBy(p => p.At)! with { Connections = g.Count() })
        .OrderBy(p => p.User, StringComparer.OrdinalIgnoreCase).ThenByDescending(p => p.At).Take(3000).ToList();

    // ---- the last places of one user ---------------------------------------------------------------

    /// <summary>Where the user connected from in the last days, or null when the history is switched off or there is no Monitor.</summary>
    public async Task<UserPlaces?> UserAsync(string sid, CancellationToken ct)
    {
        if (HistoryDays == 0) return null;
        var now = clock.GetUtcNow();
        if (demo) return new UserPlaces(HistoryDays, Places(DemoConnections(now), _own), true, true, true);
        if (monitor is null) return null;
        var rows = await monitor.GetUserConnectionsAsync(sid, now.AddDays(-HistoryDays), ct);
        return new UserPlaces(HistoryDays, Places(rows, _own), await monitor.HasClientLocationAsync(ct), _own.AnyPlace);
    }

    /// <summary>Sums the connections up by place. A place with a name is one entry however the user came in; without one, inside, outside and unknown are told apart.
    /// The place with the most different days is the usual one.</summary>
    public static IReadOnlyList<UserPlace> Places(IReadOnlyList<ConnectionRecord> rows, NetworkPlaces? own)
    {
        var groups = rows.Select(c =>
            {
                var way = EnvironmentService.WayOf(c.Via, c.Client, null);
                return (C: c, Way: way, P: PlaceOf(own, c.Address, c.Country, c.City, way), Internal: NetworkPlaces.IsPrivate(c.Address));
            })
            .GroupBy(x => (x.P.Network, x.P.Country, x.P.City, x.P.Kind, x.P.Latitude, x.P.Longitude, x.P.Source,
                Side: x.P.Network is not null || x.P.Country.Length + x.P.City.Length > 0 ? "" : x.Way == "gateway" ? "outside" : x.Internal ? "inside" : "unknown"))
            .Select(g => new UserPlace(g.Key.Network, g.Key.Country, g.Key.City, g.Any(x => x.Way == "gateway") ? "gateway" : g.Any(x => x.Way == "direct") ? "direct" : "unknown", g.Key.Kind ?? "", g.Count(), g.Select(x => x.C.At.UtcDateTime.Date).Distinct().Count(),
                g.Min(x => x.C.At), g.Max(x => x.C.At), g.Any(x => x.C.End is null), g.Select(x => x.C.Client).OfType<string>().Where(c => c.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList(), g.Any(x => x.Internal), g.Key.Latitude, g.Key.Longitude, g.Key.Source))
            .ToList();
        // where nothing at all is known, nothing can be called usual or regular
        static bool Known(UserPlace p) => p.Network is not null || p.Country.Length + p.City.Length > 0 || p.Way == "gateway" || p.Internal;
        var usual = groups.Where(Known).OrderByDescending(g => g.Days).ThenByDescending(g => g.Connections).FirstOrDefault();
        return groups.Select(g => g.Kind.Length > 0 || !Known(g) ? g : g with
            {
                Kind = ReferenceEquals(g, usual) && groups.Count > 1 ? "usual"
                    : usual is not null && g.Days >= Math.Max(3, usual.Days / 4) ? "regular"
                    : usual is not null && g.Country.Length > 0 && usual.Country.Length > 0 && (g.Country, g.City) != (usual.Country, usual.City) ? "away" : "",
            })
            .OrderByDescending(g => g.Current).ThenByDescending(g => g.Last).Take(20).ToList();
    }

    // ---- demo --------------------------------------------------------------------------------------

    public static LocationOptions[] DemoLocations() =>
    [
        new() { Name = "Berlin", Networks = ["10.20.0.0/16"], Country = "Germany", City = "Berlin", Kind = "Office" },
        new() { Name = "Munich", Networks = ["10.30.0.0/16"], Country = "Germany", City = "Munich", Kind = "Office" },
        new() { Name = "Home office (VPN)", Networks = ["10.99.0.0/16"], Kind = "Vpn" },
    ];

    private static List<ConnectionRecord> DemoConnections(DateTimeOffset now)
    {
        var list = new List<ConnectionRecord> { new("now", now.AddMinutes(-40), null, "THINCLIENT-07", "10.20.31.9", null, null, "Windows", "THINCLIENT-07") };
        for (var d = 1; d < 28; d++)
        {
            var day = new DateTimeOffset(now.UtcDateTime.Date.AddDays(-d).AddHours(7), TimeSpan.Zero);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            list.Add(d is >= 9 and <= 11 ? new($"t{d}", day, day.AddHours(6), "LAPTOP-M42", "192.168.4.20", "Switzerland", "Zurich", "Windows", "gw-01.demo.local")
                : d % 5 is 1 or 3 ? new($"h{d}", day, day.AddHours(8), "LAPTOP-M42", "192.168.4.21", "Germany", "Potsdam", "Windows", "gw-01.demo.local")
                : new($"o{d}", day, day.AddHours(9), "THINCLIENT-07", "10.20.31.9", null, null, "Windows", "THINCLIENT-07"));
        }
        return list;
    }

    private static IReadOnlyList<MapPoint> DemoPoints(string period, DateTimeOffset now)
    {
        (string Country, string City, int Count)[] spots =
        [
            ("Germany", "Berlin", 9), ("Germany", "Munich", 6), ("Germany", "Hamburg", 4), ("Germany", "Frankfurt", 5), ("United Kingdom", "London", 5), ("France", "Paris", 3),
            ("Poland", "Warsaw", 3), ("Spain", "Madrid", 2), ("United States", "New York", 4), ("United States", "Chicago", 2), ("United States", "San Francisco", 2),
            ("Brazil", "Sao Paulo", 2), ("India", "Mumbai", 3), ("India", "Bangalore", 2), ("China", "Shanghai", 2), ("Japan", "Tokyo", 2), ("Singapore", "Singapore", 2),
            ("Australia", "Sydney", 2), ("South Africa", "Johannesburg", 1), ("United Arab Emirates", "Dubai", 1), ("Canada", "Toronto", 1), ("Mexico", "", 1),
            ("Switzerland", "Zurich", 4), ("Switzerland", "Basel", 2), ("Netherlands", "Amsterdam", 4), ("United Kingdom", "Manchester", 2), ("France", "Lyon", 2), ("Austria", "Vienna", 2),
            ("", "", 7),
        ];
        // longer periods have more devices in the same places
        var factor = period switch { "live" => 1.0, "1h" => 1.1, "12h" => 1.6, "24h" => 1.9, "7d" => 3.0, _ => 4.0 };
        var span = Periods[period] == TimeSpan.Zero ? TimeSpan.FromHours(6) : Periods[period];
        string[] first = ["Alex", "Sam", "Robin", "Kim", "Jo", "Max", "Lee", "Chris", "Pat", "Mika", "Dana", "Eli"], last = ["Example", "Sample", "Demo", "Test", "Muster", "Probe"];
        var list = new List<MapPoint>();
        var n = 0;
        foreach (var (country, city, count) in spots)
            for (var i = 0; i < (int)Math.Round(count * factor); i++, n++)
            {
                var office = city is "Berlin" or "Munich" && i % 3 != 2;
                var way = office || (country.Length == 0 && i % 2 == 0) ? "direct" : "gateway";
                list.Add(new MapPoint($"{first[n % first.Length]} {last[n / first.Length % last.Length]}", $"S-1-5-21-0-0-0-{1000 + n}", $"DEMO-PC-{n:000}", country, city,
                    $"vdi-{1 + n % 4:00}.demo.local", n % 3 == 0 ? "DG-Apps" : "DG-Desktops", n % 9 == 0 ? "Mac" : "Windows", n % 3 != 0,
                    office ? city : null, office ? "office" : null, way, office ? "network" : country.Length > 0 ? "citrix" : null, now - span * ((n * 37 % 100) / 100.0), 1 + n % 4, country.Length == 0));
            }
        return list.OrderBy(p => p.User, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
