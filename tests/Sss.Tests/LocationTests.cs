using System.Net;
using System.Text;
using Sss.Web;
using Sss.Web.Citrix;
using Sss.Web.Services;

namespace Sss.Tests;

/// <summary>Where devices are: own networks, the place Citrix reports, the periods of the map and the last places of a user.</summary>
public class LocationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly NetworkPlaces Own = new(
    [
        new LocationOptions { Name = "HQ", Networks = ["10.20.0.0/16"], Country = "Germany", City = "Berlin", Kind = "Office" },
        new LocationOptions { Name = "HQ guests", Networks = ["10.20.99.0/24"], Country = "Germany", City = "Potsdam" },
        new LocationOptions { Name = "VPN", Networks = ["10.99.0.0/16"], Kind = "Vpn" },
    ]);

    private static ConnectionRecord Connection(int daysAgo, string address, string? via, string? country = null, string? city = null, string client = "PC-1", bool open = false) =>
        new(Guid.NewGuid().ToString(), Now.AddDays(-daysAgo), open ? null : Now.AddDays(-daysAgo).AddHours(1), client, address, country, city, "Windows", via);

    [Fact]
    public void The_most_specific_own_network_wins()
    {
        Assert.Equal("HQ", Own.Match("10.20.1.5")?.Name);
        Assert.Equal("HQ guests", Own.Match("10.20.99.5")?.Name);
        Assert.Equal("HQ", Own.Match("::ffff:10.20.1.5")?.Name);
        Assert.Null(Own.Match("10.21.1.5"));
        Assert.Null(Own.Match("not an address"));
        Assert.Null(Own.Match(null));
    }

    [Fact]
    public void A_place_from_citrix_through_a_gateway_wins_over_a_private_address_that_looks_like_the_office()
    {
        var home = LocationService.PlaceOf(Own, "10.20.1.5", "France", "Lyon", "gateway");
        Assert.Equal(("France", "Lyon", "citrix"), (home.Country, home.City, home.Source));
        Assert.Null(home.Network);

        var office = LocationService.PlaceOf(Own, "10.20.1.5", "", "", "direct");
        Assert.Equal(("Germany", "Berlin", "HQ", "office", "network"), (office.Country, office.City, office.Network, office.Kind, office.Source));
    }

    [Fact]
    public void A_network_without_a_place_still_gives_its_name()
    {
        var vpn = LocationService.PlaceOf(Own, "10.99.4.4", null, null, "direct");
        Assert.Equal(("", "VPN", "vpn"), (vpn.Country, vpn.Network, vpn.Kind));
        Assert.Null(vpn.Source);
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("203.0.113.7", false)]
    [InlineData("fd00::1", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("", false)]
    public void Private_addresses_are_recognised(string address, bool expected) => Assert.Equal(expected, NetworkPlaces.IsPrivate(address));

    [Fact]
    public void Several_connections_of_one_device_at_one_place_are_one_device()
    {
        ConnectionRecord[] rows = [new("s1", Now.AddHours(-3), null, "PC-1", "10.20.1.1", null, null, "Windows", "PC-1"), new("s1", Now.AddHours(-1), null, "PC-1", "10.20.1.2", null, null, "Windows", "PC-1"),
            new("s2", Now.AddHours(-2), null, "PC-1", "192.168.0.9", "France", "Lyon", "Windows", "gw.demo.local")];
        var sessions = new Dictionary<string, MonitorSession>
        {
            ["s1"] = new("s1", "vda-01", "DG", true, Now, null, null, "PC-1", null, null, UserId: 7),
            ["s2"] = new("s2", "vda-01", "DG", true, Now, null, null, "PC-1", null, null, UserId: 7),
        };

        var devices = LocationService.Devices(rows, sessions, new Dictionary<long, MonitorUser> { [7] = new(@"DEMO\anna", "S-1-5-21-1-1-1-7") }, Own);

        Assert.Equal(2, devices.Count);
        var office = devices.Single(d => d.City == "Berlin");
        Assert.Equal((2, Now.AddHours(-1), @"DEMO\anna", "direct"), (office.Connections, office.At, office.User, office.Way));
        Assert.Equal("gateway", devices.Single(d => d.City == "Lyon").Way);
    }

    [Fact]
    public void Places_of_a_user_name_office_regular_and_unusual_places()
    {
        var rows = new List<ConnectionRecord> { Connection(0, "10.20.1.1", "PC-1", open: true) };
        for (var d = 1; d <= 10; d++) rows.Add(Connection(d, "10.20.1.1", "PC-1"));
        for (var d = 11; d <= 15; d++) rows.Add(Connection(d, "192.168.1.5", "gw.demo.local", "Germany", "Potsdam", "LAPTOP"));
        rows.Add(Connection(16, "192.168.1.5", "gw.demo.local", "Spain", "Madrid", "LAPTOP"));

        var places = LocationService.Places(rows, Own);

        Assert.Equal(["office", "regular", "away"], places.Select(p => p.Kind));
        Assert.True(places[0].Current);
        Assert.Equal((11, 11), (places[0].Days, places[0].Connections));
        Assert.Equal(["LAPTOP"], places[1].Devices);
    }

    [Fact]
    public void Without_any_place_data_inside_and_outside_are_still_told_apart()
    {
        var rows = Enumerable.Range(0, 6).Select(d => Connection(d, "10.5.1.1", "PC-1")).Concat(Enumerable.Range(6, 4).Select(d => Connection(d, "192.168.1.5", "gw.demo.local"))).ToList();

        var places = LocationService.Places(rows, null);

        Assert.Equal([("direct", "usual"), ("gateway", "regular")], places.Select(p => (p.Way, p.Kind)));
    }

    [Fact]
    public void One_place_is_one_entry_however_the_user_came_in_and_an_unknown_place_is_not_called_regular()
    {
        var rows = new List<ConnectionRecord> { Connection(1, "192.168.1.5", "gw.demo.local", "Germany", "Potsdam", "LAPTOP"), Connection(2, "192.168.1.5", null, "Germany", "Potsdam", ""), Connection(3, "203.0.113.9", null, "Germany", "Potsdam", "LAPTOP") };
        for (var d = 4; d < 14; d++) rows.Add(Connection(d, "10.5.1.1", d % 2 == 0 ? "PC-1" : null));
        for (var d = 1; d < 12; d++) rows.Add(Connection(d, "", null, client: " "));

        var places = LocationService.Places(rows, null);

        Assert.Equal(3, places.Count);
        var potsdam = places.Single(p => p.City == "Potsdam");
        Assert.Equal((3, "gateway"), (potsdam.Days, potsdam.Way));
        Assert.Equal(["LAPTOP"], potsdam.Devices);
        Assert.Equal(("direct", "usual", 10), places.Where(p => p.Internal && p.City == "").Select(p => (p.Way, p.Kind, p.Days)).Single());
        var unknown = places.Single(p => p is { Internal: false, City: "" });
        Assert.Equal(("unknown", "", 0), (unknown.Way, unknown.Kind, unknown.Devices.Count));
    }

    [Fact]
    public void Networks_without_a_name_are_listed_by_devices_and_home_routers_are_left_out()
    {
        (string?, string?, string)[] devices = [("10.5.1.1", "A", "direct"), ("10.5.1.2", "B", "direct"), ("10.5.1.9", "a", "direct"), ("10.5.2.1", "C", "direct"),
            ("192.168.1.5", "D", "gateway"), ("10.20.1.1", "E", "direct"), ("203.0.113.7", "F", "direct"), ("169.254.1.1", "G", "direct"), (null, "H", "direct")];

        Assert.Equal([new UnnamedNetwork("10.5.1.0/24", 2), new UnnamedNetwork("10.5.2.0/24", 1)], LocationService.UnnamedNetworks(devices, Own));
    }

    [Theory]
    [InlineData("", 0, 0, 400, true)]        // in no delivery group, away for long: only the record is left
    [InlineData("", 0, null, null, true)]
    [InlineData("", 0, 0, 5, false)]         // away for a few days
    [InlineData("", 1, 0, 400, false)]       // registered
    [InlineData("", 0, 2, 400, false)]       // has sessions
    [InlineData("DG", 0, 0, 400, false)]     // belongs to a delivery group: switched off, but wanted
    public void Records_of_machines_that_are_gone_are_recognised(string group, int registration, int? sessions, int? daysAway, bool leftover) =>
        Assert.Equal(leftover, new MachineInfo("old.demo.local", group, "?", "Windows", registration, 2, false, sessions, daysAway is { } d ? Now.AddDays(-d) : null, null).IsLeftover(Now));

    [Theory]
    [InlineData(30, new[] { "live", "1h", "12h", "24h", "7d", "30d" })]
    [InlineData(7, new[] { "live", "1h", "12h", "24h", "7d" })]
    [InlineData(0, new[] { "live" })]
    public void The_history_setting_limits_the_periods(int days, string[] expected)
    {
        var s = new LocationService(new SssOptions { Environment = { LocationHistoryDays = days } }, null, null, TimeProvider.System, demo: true);
        Assert.Equal(expected, LocationService.Periods.Keys.Where(s.Allowed));
        Assert.False(s.Allowed("1y"));
    }

    [Fact]
    public async Task A_period_that_is_not_allowed_is_refused_and_without_history_there_are_no_places_of_users()
    {
        var s = new LocationService(new SssOptions { Environment = { LocationHistoryDays = 0 } }, null, null, TimeProvider.System, demo: true);
        await Assert.ThrowsAsync<ArgumentException>(() => s.MapAsync("7d", false, default));
        Assert.Null(await s.UserAsync("S-1-5-21-1-1-1-1", default));
        Assert.NotEmpty((await s.MapAsync("live", false, default)).Points);
    }

    // ---- reading the Monitor -------------------------------------------------------------------------

    /// <summary>Pages of 100 rows like the real service, each with the address of the next one.</summary>
    private sealed class Paged(int total, List<string> seen) : HttpMessageHandler
    {
        private const string Metadata = """
            <edmx:Edmx xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx" Version="4.0"><edmx:DataServices><Schema xmlns="http://docs.oasis-open.org/odata/ns/edm" Namespace="M">
            <EntityType Name="Connection"><Property Name="Id" Type="Edm.Int64"/><Property Name="SessionKey" Type="Edm.Guid"/><Property Name="ClientName" Type="Edm.String"/><Property Name="ClientAddress" Type="Edm.String"/>
            <Property Name="ConnectedViaIPAddress" Type="Edm.String"/><Property Name="EstablishmentDate" Type="Edm.DateTimeOffset"/><Property Name="DisconnectDate" Type="Edm.DateTimeOffset"/></EntityType>
            </Schema></edmx:DataServices></edmx:Edmx>
            """;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            string body;
            if (uri.AbsolutePath.EndsWith("$metadata")) body = Metadata;
            else
            {
                var query = Uri.UnescapeDataString(uri.Query);
                seen.Add(uri.AbsolutePath.Split('/')[^1] + query);
                var m = System.Text.RegularExpressions.Regex.Match(query, @"\$skip=(\d+)");
                var skip = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                var rows = Enumerable.Range(skip, Math.Clamp(total - skip, 0, 100)).Select(i =>
                    $$"""{"SessionKey":"{{new Guid(i, 0, 0, new byte[8])}}","ClientName":"PC-{{i}}","ClientAddress":"10.20.1.1","EstablishmentDate":"2026-12-23T10:00:00Z"}""");
                var next = skip + 100 < total ? $",\"@odata.nextLink\":\"{uri.GetLeftPart(UriPartial.Path)}?$skip={skip + 100}\"" : "";
                body = $$"""{"value":[{{string.Join(',', rows)}}]{{next}}}""";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static ODataMonitorClient Client(HttpMessageHandler h)
    {
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        return new ODataMonitorClient(new HttpClient(h) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);
    }

    [Theory]
    [InlineData(250, 250, false)]
    [InlineData(5000, 3000, true)]
    public async Task Connections_are_read_over_all_pages_up_to_a_limit_that_is_reported(int there, int read, bool truncated)
    {
        var list = await Client(new Paged(there, [])).GetConnectionsAsync(Now.AddDays(-1), default);
        Assert.Equal((read, truncated), (list.Rows.Count, list.Truncated));
    }

    [Fact]
    public async Task A_search_with_domain_and_name_asks_for_both()
    {
        var seen = new List<string>();
        await Client(new Paged(0, seen)).FindUsersAsync(@"DEMO\ann", 20, default);
        var q = Assert.Single(seen, s => s.StartsWith("Users"));
        Assert.Contains("startswith(tolower(Domain),'demo')", q);
        Assert.Contains("contains(tolower(UserName),'ann')", q);
    }
}

public class OfflineTests
{
    [Fact]
    public void Site_coordinates_override_wrong_city_and_survive_history()
    {
        var own = new NetworkPlaces([new LocationOptions { Name = "Branch", Networks = ["10.1.0.0/16"], Latitude = 0, Longitude = -10 }]);
        var p = LocationService.PlaceOf(own, "10.1.1.2", "FR", "Paris", "direct");
        Assert.Equal("network", p.Source);
        Assert.Equal(0d, p.Latitude);
        Assert.Equal(-10d, p.Longitude);
        var c = new ConnectionRecord("k", DateTimeOffset.UtcNow, null, "client", "10.1.1.2", "FR", "Paris", null, "client");
        Assert.Equal(-10d, Assert.Single(LocationService.Places([c], own)).Longitude);
        var gateway = LocationService.PlaceOf(own, c.Address, null, null, "gateway");
        Assert.Null(gateway.Latitude);
        Assert.Null(gateway.Network);
    }

    [Fact]
    public void Vpn_does_not_pin_the_user_at_the_tunnel_exit()
    {
        var own = new NetworkPlaces([new LocationOptions { Name = "Tunnel", Networks = ["10.0.0.0/8"], Kind = "Vpn", Country = "DE", City = "Berlin" }]);
        var p = LocationService.PlaceOf(own, "10.0.0.2", "FR", "Paris", "direct");
        Assert.Equal("vpn", p.Kind);
        Assert.Empty(p.City);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("::ffff:10.1.2.3", false)]
    [InlineData("100.64.1.2", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Only_public_addresses_are_candidates(string ip, bool expected) =>
        Assert.Equal(expected, OfflineCity.Public(IPAddress.Parse(ip)));

    [Fact]
    public void Missing_database_is_optional()
    {
        using var db = new OfflineCity(true, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), Microsoft.Extensions.Logging.Abstractions.NullLogger<OfflineCity>.Instance);
        Assert.Equal("unavailable", db.Status);
        Assert.False(db.FileFound);
        Assert.False(db.Check().Ok);
        Assert.Null(db.BuiltUtc);
        Assert.Equal(0, db.Lookups);
        Assert.Null(db.Find("8.8.8.8"));
    }

    [Fact]
    public void Disabled_file_is_distinct_from_a_loaded_database()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = dir.CreateSubdirectory("geo");
            File.WriteAllText(Path.Combine(path.FullName, "city.mmdb"), "invalid");
            using var db = new OfflineCity(false, dir.FullName, Microsoft.Extensions.Logging.Abstractions.NullLogger<OfflineCity>.Instance);
            Assert.True(db.FileFound);
            Assert.Equal("off", db.Status);
            Assert.Null(db.BuiltUtc);
            Assert.Equal(0, db.Hits);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Invalid_database_import_leaves_the_existing_file_in_place()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.CreateSubdirectory("geo").FullName, "city.mmdb");
            await File.WriteAllTextAsync(path, "old");
            using var db = new OfflineCity(false, dir.FullName, Microsoft.Extensions.Logging.Abstractions.NullLogger<OfflineCity>.Instance);
            using var candidate = new MemoryStream("invalid database"u8.ToArray());
            await Assert.ThrowsAsync<MaxMind.Db.InvalidDatabaseException>(() => db.ImportAsync(candidate, true, "none", default));
            Assert.Equal("old", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Diagnostic_network_matches_are_ordered_by_specificity()
    {
        var sites = new NetworkPlaces([
            new LocationOptions { Name = "General", Networks = ["10.0.0.0/8"] },
            new LocationOptions { Name = "Specific", Networks = ["10.20.30.0/24", "10.20.0.0/16"] }
        ]);
        Assert.Equal(["Specific", "General"], sites.Matches("::ffff:10.20.30.40").Select(site => site.Name));
        Assert.Empty(sites.Matches("garbage"));
    }

    [Fact]
    public void City_database_needs_complete_records()
    {
        var row = new Dictionary<string, object>
        {
            ["country"] = new Dictionary<string, object> { ["iso_code"] = "GB" },
            ["city"] = new Dictionary<string, object> { ["names"] = new Dictionary<string, object> { ["en"] = "London" } },
            ["location"] = new Dictionary<string, object> { ["latitude"] = 51.5, ["longitude"] = -0.1 }
        };
        Assert.Equal("London", OfflineCity.Decode(row)?.City);
        row.Remove("city");
        Assert.Null(OfflineCity.Decode(row));
    }
}
