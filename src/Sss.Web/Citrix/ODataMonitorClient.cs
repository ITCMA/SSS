using Sss.Web.Services;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sss.Web.Models;
using Sss.Web.Providers;

namespace Sss.Web.Citrix;

public sealed record MonitorSession(
    string SessionKey,
    string? Machine,
    string? DesktopGroup,
    bool IsDesktop,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    int? LogonSeconds,
    string? ClientName,
    string? ClientAddress,
    int? IcaRttMs,
    int? BandwidthKbps = null,
    DateTimeOffset? MeasuredAt = null,
    string? ClientVersion = null,
    string? ClientPlatform = null,
    long? UserId = null,
    string? ClientCountry = null,
    string? ClientCity = null,
    string? ClientNetwork = null,
    string? MachineId = null,
    int? LoadIndex = null,
    int? ConnectionState = null,
    DateTimeOffset? StateChanged = null,
    string? ConnectedVia = null);

/// <summary>One locally started application as the Monitor counts it (uberAgent data): launches, peak and users per day over the last days.</summary>
public sealed record AppUsage(string Name, int Launches, int PeakConcurrent, int UsersPerDay, int Machines, string? Process = null);

/// <summary>VDA machines with the same agent version and operating system.</summary>
public sealed record MachineGroup(string AgentVersion, string Os, int Machines, int InMaintenance, int Unregistered, int PoweredOff = 0, string DeliveryGroup = "");

/// <summary>One VDA machine as the Monitor sees it. The registration and power states are Citrix' own codes (registration 1 = registered).</summary>
public sealed record MachineInfo(string Name, string Group, string AgentVersion, string Os, int? Registration, int? Power, bool Maintenance, int? Sessions,
    DateTimeOffset? RegistrationChanged, string? Fault, string? Id = null, DateTimeOffset? PoweredOn = null)
{
    /// <summary>A record the Monitor kept for a machine that most likely does not exist any more: in no delivery group, without a session, and not registered for more than 30 days.
    /// A machine in a delivery group is never left out, however long it has been off.</summary>
    public bool IsLeftover(DateTimeOffset now) => Group.Length == 0 && Registration != 1 && Sessions is null or 0 && !(RegistrationChanged is { } at && at > now.AddDays(-30));
}

/// <summary>A time in which a machine had lost its registration or had another fault (end null = still going on). Comes from the failure log of the Monitor, so no history of our own is kept.</summary>
public sealed record MachineOutage(string MachineId, DateTimeOffset Start, DateTimeOffset? End, int? FaultState);

/// <summary>How one connection reached the VDA: the "connected via" host (gateway) and the client name, at the time the connection was made.</summary>
public sealed record PathSample(DateTimeOffset At, string? Via, string? Client);

/// <summary>One connection of a session: when, from which device and address, and what Citrix knows about the place and the way in.</summary>
public sealed record ConnectionRecord(string SessionKey, DateTimeOffset At, DateTimeOffset? End, string? Client, string? Address, string? Country, string? City, string? Platform, string? Via);

/// <summary>Connections, newest first. Truncated = there are more than were read (the oldest ones are missing).</summary>
public sealed record ConnectionList(IReadOnlyList<ConnectionRecord> Rows, bool Truncated);

/// <summary>One application crash (process name and machine id) or one connection failure (reason as the Monitor reports it and machine id).</summary>
public sealed record FaultRecord(string Name, string? MachineId, DateTimeOffset? At = null, string? SessionKey = null, long? UserId = null, IReadOnlyList<DetailItem>? Items = null, int? Code = null);

public sealed record MonitorUser(string Name, string Sid);

/// <summary>One utilisation sample of a machine (a row of ResourceUtilizationSummary): CPU and memory in percent.</summary>
public sealed record UsageSample(string MachineId, double? Cpu, double? PeakCpu, double? Memory, double? PeakMemory, int? Granularity, DateTimeOffset? At = null);

/// <summary>One start of an application as the Monitor measured it (HistoricalApplicationLaunches); the user is deliberately not read.</summary>
public sealed record AppLaunch(string Name, string? MachineId, int StartupMs);

/// <summary>Who ran a program on a machine and when (HistoricalApplicationLaunches), to find the user of a crash that has no usable session.</summary>
public sealed record LaunchUser(string Process, string? MachineId, DateTimeOffset? Start, DateTimeOffset? End, string User, string? SessionKey);

/// <summary>One cost sample of a machine (MachineCostAllocationSummaries).</summary>
public sealed record CostSample(string MachineId, string Currency, double Compute, double Storage, double Savings, int? Granularity);

/// <summary>History and quality metrics from the Citrix Monitor Service (the data source of Director).</summary>
public interface IMonitorClient
{
    /// <summary>Sessions of the user that have not ended yet, including their latest metrics.</summary>
    Task<IReadOnlyList<MonitorSession>> GetLiveAsync(string userSid, CancellationToken ct);

    /// <summary>Sessions of the user that ended at or after <paramref name="since"/>, newest first.</summary>
    Task<IReadOnlyList<MonitorSession>> GetEndedAsync(string userSid, DateTimeOffset since, CancellationToken ct);

    /// <summary>Most used locally started applications of the site over the last days (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<AppUsage>> GetAppUsageAsync(int days, int top, CancellationToken ct) => Task.FromResult<IReadOnlyList<AppUsage>>([]);

    /// <summary>The VDA machines of the site (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<MachineInfo>> GetMachinesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MachineInfo>>([]);

    /// <summary>The Local Host Cache report of the site's controllers as rows of properties (empty when the site does not deliver it).</summary>
    Task<IReadOnlyList<IReadOnlyList<DetailItem>>> GetLhcAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<IReadOnlyList<DetailItem>>>([]);

    /// <summary>All sessions that have not ended yet, with their latest metrics and load index (Insights).</summary>
    Task<IReadOnlyList<MonitorSession>> GetFarmLiveAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>([]);

    /// <summary>Sessions of all users that started at or after <paramref name="since"/>, with logon duration, machine and delivery group.</summary>
    Task<IReadOnlyList<MonitorSession>> GetRecentAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>([]);

    /// <summary>Users by the numeric id Monitor uses (name and SID).</summary>
    Task<IReadOnlyDictionary<long, MonitorUser>> GetUsersByIdAsync(IEnumerable<long> ids, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<long, MonitorUser>>(new Dictionary<long, MonitorUser>());

    /// <summary>Application crashes reported since <paramref name="since"/> (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<FaultRecord>> GetFaultsAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<FaultRecord>>([]);

    /// <summary>Connection failures since <paramref name="since"/> with the reason as the site reports it (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<FaultRecord>> GetFailuresAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<FaultRecord>>([]);

    /// <summary>The sessions with these session keys (user id, machine, delivery group, client, logon time).</summary>
    Task<IReadOnlyList<MonitorSession>> GetSessionsByKeyAsync(IEnumerable<string> sessionKeys, CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>([]);

    /// <summary>Launches of the given programs since the given time with the user who started them (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<LaunchUser>> GetLaunchUsersAsync(IEnumerable<string> processNames, DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<LaunchUser>>([]);

    /// <summary>Utilisation samples of the machines since the given time (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<UsageSample>> GetUsageAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<UsageSample>>([]);

    /// <summary>The hourly utilisation samples since the given time, with their time (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<UsageSample>> GetHourlyUsageAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<UsageSample>>([]);

    /// <summary>Application starts with their start-up time since the given time (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<AppLaunch>> GetAppLaunchesAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<AppLaunch>>([]);

    /// <summary>Times in which machines had lost their registration (or another fault) since the given time, from the failure log of the Monitor (empty when the site does not deliver it).</summary>
    Task<IReadOnlyList<MachineOutage>> GetMachineOutagesAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<MachineOutage>>([]);

    /// <summary>The path of the connections made since the given time (empty when the site does not deliver the "connected via" host).</summary>
    Task<IReadOnlyList<PathSample>> GetPathSamplesAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<PathSample>>([]);

    /// <summary>The connections of all users that were made or ended since the given time (for the map).</summary>
    Task<ConnectionList> GetConnectionsAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult(new ConnectionList([], false));

    /// <summary>The connections of one user's sessions since the given time, newest first.</summary>
    Task<IReadOnlyList<ConnectionRecord>> GetUserConnectionsAsync(string userSid, DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectionRecord>>([]);

    /// <summary>Whether this site has fields for the place of a client (null = not known). Citrix fills them for few on-premises sites.</summary>
    Task<bool?> HasClientLocationAsync(CancellationToken ct) => Task.FromResult<bool?>(null);

    /// <summary>The sessions that started in this time (for the daily figures). Unlike the lists above, these four reads throw when the Monitor does not answer,
    /// and give null when the site does not record such data.</summary>
    async Task<IReadOnlyList<MonitorSession>> GetSessionsStartedAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => (await GetRecentAsync(from, ct)).Where(s => s.Start >= from && s.Start < to).ToList();
    Task<IReadOnlyList<FaultRecord>?> GetFailuresBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => Task.FromResult<IReadOnlyList<FaultRecord>?>(null);
    /// <summary>The connections that came about in that time; null when the site does not list them.</summary>
    Task<IReadOnlyList<ConnectionRecord>?> GetConnectionsBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectionRecord>?>(null);
    Task<IReadOnlyList<MachineOutage>?> GetMachineOutagesBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => Task.FromResult<IReadOnlyList<MachineOutage>?>(null);
    Task<IReadOnlyList<UsageSample>?> GetDailyUsageAsync(DateOnly day, CancellationToken ct) => Task.FromResult<IReadOnlyList<UsageSample>?>(null);

    /// <summary>Kinds of data whose last query failed. Such a list is empty because nobody answered, not because there is nothing.</summary>
    IReadOnlyCollection<string> Failing => [];

    /// <summary>Cost and savings samples of the machines since the given time (empty when the site does not deliver them).</summary>
    Task<IReadOnlyList<CostSample>> GetCostsAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<CostSample>>([]);

    /// <summary>The newest load index (0-10000) of each machine id.</summary>
    Task<IReadOnlyDictionary<string, int>> GetLoadIndexesAsync(IEnumerable<string> machineIds, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

    /// <summary>How many rows of a record set (for example ConnectionFailureLogs) exist for each session key.</summary>
    Task<IReadOnlyDictionary<string, int>> CountBySessionAsync(string recordSet, IEnumerable<string> sessionKeys, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

    /// <summary>All sessions that have not ended yet, without metrics (Environment view: client versions and addresses).</summary>
    Task<IReadOnlyList<MonitorSession>> GetAllLiveAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>([]);

    /// <summary>Users known to Monitor whose name or UPN contains <paramref name="query"/> (helpdesk search).</summary>
    Task<IReadOnlyList<MonitorUser>> FindUsersAsync(string query, int max, CancellationToken ct);

    /// <summary>Everything Monitor collected about one session of the user (null if it is not the user's).</summary>
    Task<SessionDetails?> GetDetailsAsync(string userSid, string sessionKey, bool full, CancellationToken ct);

    /// <summary>Cheap round trip for the status page. Throws <see cref="ProviderUnavailableException"/> when Monitor fails.</summary>
    Task PingAsync(CancellationToken ct);
}

public sealed partial class ODataMonitorClient(HttpClient http, CitrixOptions options, ControllerDirectory? directory = null, CitrixRequestMetrics? requests = null) : IMonitorClient
{
    [GeneratedRegex(@"^S-1-\d+(-\d+)+$")] private static partial Regex SidRegex();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,63}$")] private static partial Regex FieldRegex();
    [GeneratedRegex(@"^(?=.{2,64}$)([\p{L}\p{N} ._@-]*\\)?[\p{L}\p{N} ._@-]*$")] private static partial Regex SearchRegex();

    // The OData service refuses a query whose filter has too many parts ("node count limit", 400): a farm answered 20 "Id eq" terms and refused 30.
    // Every filter that lists values therefore asks in groups of this size.
    internal const int FilterTerms = 15;

    // Lists of the whole site (live sessions, logons and connections of the last days) are read further than the history of one user: 100 rows come per page.
    private const int FarmPageLimit = 30;
    private int FarmPages => Math.Max(options.Monitor.MaxPages, FarmPageLimit);

    // What could not be read the last time. Every list below stays usable without its data, but an empty list must not look like "nothing there".
    private readonly ConcurrentDictionary<string, bool> _failing = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> Failing => _failing.Keys.Order(StringComparer.Ordinal).ToList();

    private async Task<T> ReadAsync<T>(string kind, T none, Func<Task<T>> read)
    {
        try { var result = await read(); _failing.TryRemove(kind, out _); return result; }
        catch (ProviderUnavailableException) { _failing[kind] = true; return none; }
    }

    // Field names from the configuration are placed into the query ($orderby), so they must be plain identifiers.
    private readonly bool _configChecked = CheckConfig(options);

    private static bool CheckConfig(CitrixOptions o)
    {
        foreach (var f in new[] { o.Monitor.MetricsDateField, o.Monitor.IcaRttField, o.Monitor.BandwidthField, o.Monitor.ClientVersionField, o.Monitor.ClientPlatformField })
            if (!FieldRegex().IsMatch(f))
                throw new InvalidOperationException($"Sss:Citrix:Monitor field name '{f}' is not a valid OData property name.");
        foreach (var url in BuildBaseAddresses(o))
            if (url.Scheme is not ("http" or "https"))
                throw new InvalidOperationException("Sss:Citrix:Monitor:BaseUrl(s) must be http:// or https:// addresses.");
        return true;
    }

    // $metadata is read once (and again after a few hours): which optional properties and record sets this site has, and their types.
    private Dictionary<string, Dictionary<string, string>>? _meta;
    private DateTimeOffset _metaFailedUntil;
    private DateTimeOffset _metaUntil;

    private async Task<Dictionary<string, Dictionary<string, string>>> MetaAsync(CancellationToken ct)
    {
        if (_meta is not null && DateTimeOffset.UtcNow < _metaUntil) return _meta;
        if (_metaFailedUntil > DateTimeOffset.UtcNow) return _meta ?? new(StringComparer.OrdinalIgnoreCase);   // failed a moment ago: not asked again at once
        try
        {
            var xml = await http.GetStringAsync(new Uri(Candidates()[0].Uri, "$metadata"), ct);
            var meta = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var et in System.Xml.Linq.XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "EntityType"))
                meta[(string?)et.Attribute("Name") ?? ""] = et.Elements().Where(p => p.Name.LocalName == "Property")
                    .ToDictionary(p => (string?)p.Attribute("Name") ?? "", p => (string?)p.Attribute("Type") ?? "", StringComparer.OrdinalIgnoreCase);
            _metaUntil = DateTimeOffset.UtcNow.AddHours(6);
            return _meta = meta;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Xml.XmlException or TaskCanceledException or ProviderUnavailableException)
        {
            // without it the rest keeps working but the optional fields (client version, location, gateway) are missing from the answers, so it is asked again soon
            _metaFailedUntil = DateTimeOffset.UtcNow.AddSeconds(15);
            return _meta ?? new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private async Task<string?> PropTypeAsync(string prop, CancellationToken ct) =>
        (await MetaAsync(ct)).Values.FirstOrDefault(e => e.ContainsKey(prop))?[prop];

    /// <summary>A GUID as a filter literal: bare for Edm.Guid, quoted for text properties.</summary>
    private async Task<string> GuidLiteralAsync(string prop, string guid, CancellationToken ct) =>
        await PropTypeAsync(prop, ct) is "Edm.String" ? $"'{guid}'" : guid;

    // Optional properties of the connection (version, platform, location, network type), asked for only when this site lists them: an unknown property would fail the whole query.
    private async Task<string> ClientFieldsAsync(CancellationToken ct)
    {
        var meta = await MetaAsync(ct);
        if (!meta.TryGetValue("Connection", out var props)) return "";
        string[] wanted = [options.Monitor.ClientVersionField, options.Monitor.ClientPlatformField, "ClientLocationCountry", "ClientLocationCity", "ClientNetworkInterfaceType", "ConnectedViaHostName"];
        return string.Concat(wanted.Distinct().Where(props.ContainsKey).Select(n => "," + n));
    }

    private async Task<string> ExpandAsync(CancellationToken ct) =>
        $"Machine($select=DnsName;$expand=DesktopGroup($select=Name)),CurrentConnection($select=ClientName,ClientAddress{await ClientFieldsAsync(ct)})";

    private readonly ConcurrentDictionary<string, (long? Id, DateTimeOffset Expires)> _userIds = new();

    /// <summary>One address per Delivery Controller (or the explicit BaseUrl / BaseUrls). The first is tried first.</summary>
    public static IReadOnlyList<Uri> BuildBaseAddresses(CitrixOptions o)
    {
        var scheme = o.Monitor.UseHttps ? "https" : "http";
        IEnumerable<string> urls = o.Monitor.BaseUrls is { Length: > 0 } list ? list
            : o.Monitor.BaseUrl is { } one ? [one]
            : (o.Controllers.Length > 0 ? o.Controllers : ["localhost"]).Select(c => $"{scheme}://{c}/Citrix/Monitor/OData/v4/Data/");
        return urls.Select(u => new Uri(u.EndsWith('/') ? u : u + "/")).DistinctBy(u => u.AbsoluteUri).ToArray();
    }

    public static Uri BuildBaseAddress(CitrixOptions o) => BuildBaseAddresses(o)[0];

    public async Task<IReadOnlyList<MonitorSession>> GetLiveAsync(string userSid, CancellationToken ct)
    {
        if (await ResolveUserIdAsync(userSid, ct) is not { } uid) return [];
        var dateField = options.Monitor.MetricsDateField;
        var query = $"Sessions?$filter={Esc($"UserId eq {uid.ToString(CultureInfo.InvariantCulture)} and EndDate eq null")}" +
                    $"&$expand={Esc($"{await ExpandAsync(ct)},SessionMetrics($orderby={dateField} desc;$top={MetricSamples})")}";
        return await WithLoadIndexAsync(await WithLatestMetricsAsync(await PagedAsync(query, ct), ct), ct);
    }

    // Some sites keep no usable rows in SessionMetrics but a current record per session in SessionMetricsLatest. It fills only what is still
    // missing; as everywhere, 0 means "not measured". Best effort.
    private async Task<IReadOnlyList<MonitorSession>> WithLatestMetricsAsync(IReadOnlyList<MonitorSession> sessions, CancellationToken ct)
    {
        var keys = sessions.Where(m => (m.IcaRttMs is null || m.BandwidthKbps is null) && Guid.TryParse(m.SessionKey, out _))
            .Select(m => Guid.Parse(m.SessionKey).ToString("D")).Distinct().Take(100).ToList();
        if (keys.Count == 0) return sessions;
        try
        {
            var rtt = options.Monitor.IcaRttField;
            var bandwidth = options.Monitor.BandwidthField;
            var fields = new List<string>();
            foreach (var f in new[] { rtt, bandwidth, "ModifiedDate" })
                if (await HasAsync("SessionMetricsLatest", f, ct)) fields.Add(f);
            if (!fields.Contains(rtt) && !fields.Contains(bandwidth)) return sessions;
            var latest = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var batch in keys.Chunk(10))
            {
                var literals = new List<string>();
                foreach (var k in batch) literals.Add($"SessionKey eq {await GuidLiteralAsync("SessionKey", k, ct)}");
                using var doc = await GetJsonAsync($"SessionMetricsLatest?$filter={Esc(string.Join(" or ", literals))}&$select=SessionKey,{string.Join(',', fields)}&$top={batch.Length}", ct);
                if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var r in arr.EnumerateArray())
                        if (Str(r, "SessionKey") is { } key) latest[key] = r.Clone();
            }
            double? Positive(JsonElement r, string field) => TryGet(r, field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && d > 0 ? d : null;
            return sessions.Select(m =>
            {
                if (!latest.TryGetValue(m.SessionKey, out var r)) return m;
                var ms = m.IcaRttMs ?? (Positive(r, rtt) is { } x ? (int)Math.Round(x) : null);
                var kbps = m.BandwidthKbps ?? (Positive(r, bandwidth) is { } y ? (int)Math.Min(int.MaxValue, y / Math.Max(1, options.Monitor.BandwidthDivisor)) : null);
                return ms == m.IcaRttMs && kbps == m.BandwidthKbps ? m : m with { IcaRttMs = ms, BandwidthKbps = kbps, MeasuredAt = m.MeasuredAt ?? Date(r, "ModifiedDate") };
            }).ToList();
        }
        catch (ProviderUnavailableException) { return sessions; }
    }

    // Monitor writes several kinds of rows; the newest one does not always carry every metric, so a few samples are read.
    private const int MetricSamples = 10;

    // The load index of the machine (0-10000, like Director's) from the newest LoadIndexes row of each machine the live sessions run on. Best effort.
    private async Task<IReadOnlyList<MonitorSession>> WithLoadIndexAsync(IReadOnlyList<MonitorSession> sessions, CancellationToken ct)
    {
        var latest = await GetLoadIndexesAsync(sessions.Select(m => m.MachineId).OfType<string>(), ct);
        return latest.Count == 0 ? sessions : sessions.Select(m => m.MachineId is not null && latest.TryGetValue(m.MachineId, out var idx) ? m with { LoadIndex = idx } : m).ToList();
    }

    public async Task<IReadOnlyDictionary<string, int>> GetLoadIndexesAsync(IEnumerable<string> machineIds, CancellationToken ct)
    {
        var ids = machineIds.Where(i => Guid.TryParse(i, out _)).Select(i => Guid.Parse(i).ToString("D")).Distinct().Take(300).ToList();
        var latest = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var batch in ids.Chunk(10))
            {
                using var doc = await GetJsonAsync($"LoadIndexes?$filter={Esc(string.Join(" or ", batch.Select(i => $"MachineId eq {i}")))}&$orderby=CreatedDate%20desc&$top={batch.Length * 6}&$select=MachineId,EffectiveLoadIndex", ct);
                if (!doc.RootElement.TryGetProperty("value", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var r in arr.EnumerateArray())
                    if (Str(r, "MachineId") is { } mid && !latest.ContainsKey(mid) && TryGet(r, "EffectiveLoadIndex", out var li) && li.TryGetInt32(out var idx)) latest[mid] = idx;
            }
        }
        catch (ProviderUnavailableException) { /* best effort */ }
        return latest;
    }

    public async Task<IReadOnlyList<FaultRecord>> GetFaultsAsync(DateTimeOffset since, CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<FaultRecord>>("faults", [], async () =>
        {
            if ((await MetaAsync(ct)).FirstOrDefault(e => e.Key.StartsWith("ApplicationFault", StringComparison.OrdinalIgnoreCase)).Value is not { } props || !props.ContainsKey("FaultReportedDate")) return [];
            return (await PagedJsonAsync($"ApplicationFaults?$filter={Esc($"FaultReportedDate ge {Iso(since)}")}&$orderby=FaultReportedDate%20desc&$top=500", ct))
                .Select(r => ToRecord(r, "FaultReportedDate", Short(Str(r, "ProcessName") ?? Str(r, "FaultingApplicationPath")?.Split('\\', '/').Last()) ?? "?")).ToList();
        });
    }

    // The failure records differ between Citrix versions: the date and reason are taken from whichever of the usual properties the site lists.
    public async Task<IReadOnlyList<FaultRecord>> GetFailuresAsync(DateTimeOffset since, CancellationToken ct)
    {
        var iso = Iso(since);
        return await ReadAsync<IReadOnlyList<FaultRecord>>("failures", [], async () =>
        {
            if ((await MetaAsync(ct)).FirstOrDefault(e => e.Key.StartsWith("ConnectionFailureLog", StringComparison.OrdinalIgnoreCase)).Value is not { } props) return [];
            var date = new[] { "FailureDate", "CreatedDate" }.FirstOrDefault(props.ContainsKey);
            if (date is null) return [];
            // the text of the failure (ConnectionFailureText) when the site has it, else the code under one of the usual names
            var textProp = new[] { "ConnectionFailureText", "FailureReason" }.FirstOrDefault(props.ContainsKey);
            var codeProp = new[] { "ConnectionFailureEnumValue", "FailureId", "FailureCategory" }.FirstOrDefault(props.ContainsKey);
            string Name(JsonElement r)
            {
                if (textProp is not null && Str(r, textProp) is { Length: > 0 } text) return Short(text)!;
                if (textProp is not null && TryGet(r, textProp, out var tv) && tv.ValueKind == JsonValueKind.Number) return $"Code {tv.GetRawText()}";
                return codeProp is not null && TryGet(r, codeProp, out var cv) ? $"Code {cv.GetRawText()}" : "?";
            }
            return (await PagedJsonAsync($"ConnectionFailureLogs?$filter={Esc($"{date} ge {iso}")}&$orderby={date}%20desc&$top=500", ct)).Select(r => ToRecord(r, date, Name(r))).ToList();
        });
    }

    // One record with everything the site delivers about it (shown as a detail table), plus the fields that link it to a session, user and machine.
    private FaultRecord ToRecord(JsonElement r, string dateProp, string name) => new(name, Str(r, "MachineId"), Date(r, dateProp), Str(r, "SessionKey"),
        TryGet(r, "UserId", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out var uid) ? uid : null,
        Props(r).Where(p => !p.Name.EndsWith("Key", StringComparison.Ordinal) && p.Name is not ("Id" or "MachineId" or "UserId" or "CreatedDate" or "ModifiedDate"))
            .Select(p => Format(p.Name, p.Value)).OfType<DetailItem>().Take(14).ToList(), Int32(r, "ConnectionFailureEnumValue"));

    public async Task<IReadOnlyList<MonitorSession>> GetSessionsByKeyAsync(IEnumerable<string> sessionKeys, CancellationToken ct)
    {
        var keys = sessionKeys.Where(k => Guid.TryParse(k, out _)).Select(k => Guid.Parse(k).ToString("D")).Distinct().Take(600).ToList();
        var result = new List<MonitorSession>();
        foreach (var batch in keys.Chunk(FilterTerms))
        {
            try { result.AddRange(await PagedAsync($"Sessions?$filter={Esc(string.Join(" or ", batch.Select(k => $"SessionKey eq {k}")))}&$expand={Esc(await ExpandAsync(ct))}", ct)); }
            catch (ProviderUnavailableException) { /* names are optional */ }
        }
        return result;
    }

    public async Task<IReadOnlyList<MonitorSession>> GetFarmLiveAsync(CancellationToken ct)
    {
        var dateField = options.Monitor.MetricsDateField;
        var query = $"Sessions?$filter={Esc("EndDate eq null")}&$expand={Esc($"{await ExpandAsync(ct)},SessionMetrics($orderby={dateField} desc;$top=3)")}";
        return await WithLoadIndexAsync(await PagedAsync(query, ct, FarmPages), ct);
    }

    public async Task<IReadOnlyList<MonitorSession>> GetRecentAsync(DateTimeOffset since, CancellationToken ct)
    {
        var iso = since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var expand = "Machine($select=DnsName;$expand=DesktopGroup($select=Name))";
        return await PagedAsync($"Sessions?$filter={Esc($"StartDate ge {iso}")}&$select=SessionKey,SessionType,StartDate,EndDate,LogOnDuration,UserId,MachineId&$expand={Esc(expand)}&$orderby=StartDate%20desc", ct, FarmPages);
    }

    // ---- one day at a time, for the daily figures: up to 10 000 logons a day
    private const int DayPages = 100;

    public async Task<IReadOnlyList<MonitorSession>> GetSessionsStartedAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await PagedAsync($"Sessions?$filter={Esc($"StartDate ge {Iso(from)} and StartDate lt {Iso(to)}")}&$select=SessionKey,SessionType,StartDate,EndDate,LogOnDuration,UserId,MachineId&$expand={Esc("Machine($select=DnsName;$expand=DesktopGroup($select=Name))")}&$orderby=StartDate%20desc", ct, DayPages);

    public async Task<IReadOnlyList<FaultRecord>?> GetFailuresBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if ((await MetaAsync(ct)).FirstOrDefault(e => e.Key.StartsWith("ConnectionFailureLog", StringComparison.OrdinalIgnoreCase)).Value is not { } props
            || new[] { "FailureDate", "CreatedDate" }.FirstOrDefault(props.ContainsKey) is not { } date) return null;
        return (await PagedJsonAsync($"ConnectionFailureLogs?$filter={Esc($"{date} ge {Iso(from)} and {date} lt {Iso(to)}")}", ct, DayPages)).Select(r => ToRecord(r, date, "") with { Items = null }).ToList();
    }

    public async Task<IReadOnlyList<ConnectionRecord>?> GetConnectionsBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (await ConnectionFieldsAsync(ct) is not { } f) return null;
        return (await PagedJsonAsync($"Connections?$filter={Esc($"EstablishmentDate ge {Iso(from)} and EstablishmentDate lt {Iso(to)}")}&$select={f.Select}", ct, DayPages)).Select(ToConnection).OfType<ConnectionRecord>().ToList();
    }

    public async Task<IReadOnlyList<MachineOutage>?> GetMachineOutagesBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (!await HasAsync("MachineFailureLog", "FailureStartDate", ct)) return null;
        return (await PagedJsonAsync($"MachineFailureLogs?$filter={Esc($"FailureStartDate lt {Iso(to)} and (FailureEndDate ge {Iso(from)} or FailureEndDate eq null)")}", ct, DayPages))
            .Select(r => (R: r, Id: Str(r, "MachineId"), Start: Date(r, "FailureStartDate"))).Where(x => x.Id is not null && x.Start is not null)
            .Select(x => new MachineOutage(x.Id!, x.Start!.Value, Date(x.R, "FailureEndDate"), Int32(x.R, "FaultState"))).ToList();
    }

    /// <summary>One row per machine: the daily summary, which the Monitor files under midnight UTC.</summary>
    public async Task<IReadOnlyList<UsageSample>?> GetDailyUsageAsync(DateOnly day, CancellationToken ct)
    {
        if (!await HasAsync("ResourceUtilizationSummary", "AvgPercentCpu", ct)) return null;
        var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return (await PagedJsonAsync($"ResourceUtilizationSummary?$filter={Esc($"SummaryDate ge {Iso(from)} and SummaryDate lt {Iso(from.AddDays(1))} and Granularity eq 1440")}", ct, DayPages))
            .Where(r => Str(r, "MachineId") is not null)
            .Select(r => new UsageSample(Str(r, "MachineId")!, Dbl(r, "AvgPercentCpu"), null, Dbl(r, "AvgUsedMemory") is { } u && Dbl(r, "AvgTotalMemory") is { } t && t > 0 ? Math.Round(u / t * 100, 1) : null, null, 1440, Date(r, "SummaryDate"))).ToList();
    }

    private readonly ConcurrentDictionary<long, (MonitorUser User, DateTimeOffset Expires)> _users = new();

    public async Task<IReadOnlyDictionary<long, MonitorUser>> GetUsersByIdAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var result = new Dictionary<long, MonitorUser>();
        // names hardly ever change: what was read in the last hour is not asked for again
        var now = DateTimeOffset.UtcNow;
        var list = new List<long>();
        foreach (var id in ids.Distinct())
            if (_users.TryGetValue(id, out var known) && known.Expires > now) result[id] = known.User; else list.Add(id);
        // in groups (see FilterTerms), and up to 2000 users are resolved (the map and the lists show every session)
        if (list.Count > 2000) list.RemoveRange(2000, list.Count - 2000);
        if (list.Count == 0) return result;
        try
        {
            foreach (var chunk in list.Chunk(FilterTerms))
            {
                IReadOnlyList<JsonElement> rows;
                try { rows = await PagedJsonAsync($"Users?$filter={Esc(string.Join(" or ", chunk.Select(i => $"Id eq {i.ToString(CultureInfo.InvariantCulture)}")))}&$select=Id,Sid,UserName,Upn,Domain&$top=60", ct); }
                catch (ProviderUnavailableException) { continue; }   // one failing chunk must not hide the names of the others
                foreach (var r in rows)
                {
                    if (!TryGet(r, "Id", out var idEl) || !idEl.TryGetInt64(out var id)) continue;
                    var sid = Str(r, "Sid"); var sam = Str(r, "UserName") ?? Str(r, "Upn");
                    if (sam is null) continue;
                    // a name without a usable SID is still shown (map, lists); it just cannot be opened as a user
                    var domain = Str(r, "Domain");
                    result[id] = new MonitorUser(string.IsNullOrEmpty(domain) ? sam : $"{domain}\\{sam}", sid is not null && SidRegex().IsMatch(sid) ? sid : "");
                    _users[id] = (result[id], now.AddHours(1));
                }
            }
        }
        catch (ProviderUnavailableException) { /* names are optional */ }
        return result;
    }

    public async Task<IReadOnlyDictionary<string, int>> CountBySessionAsync(string recordSet, IEnumerable<string> sessionKeys, CancellationToken ct)
    {
        // only a fixed list of record sets and GUIDs go into the query
        if (recordSet is not ("ConnectionFailureLogs" or "SessionAutoReconnects")) throw new ArgumentException("Unknown record set.", nameof(recordSet));
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var keys = sessionKeys.Where(k => Guid.TryParse(k, out _)).Select(k => Guid.Parse(k).ToString("D")).Distinct().Take(300).ToList();
        try
        {
            if (!(await MetaAsync(ct)).ContainsKey(recordSet)) return counts;
            foreach (var batch in keys.Chunk(FilterTerms))
                foreach (var r in await PagedJsonAsync($"{recordSet}?$filter={Esc(string.Join(" or ", batch.Select(k => $"SessionKey eq {k}")))}&$select=SessionKey&$top=500", ct))
                    if (Str(r, "SessionKey") is { } key) counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        catch (ProviderUnavailableException) { /* optional */ }
        return counts;
    }

    public async Task<IReadOnlyList<MachineInfo>> GetMachinesAsync(CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<MachineInfo>>("machines", [], async () =>
        {
            var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var g in await PagedJsonAsync("DesktopGroups?$select=Id,Name&$top=500", ct))
                    if (Str(g, "Id") is { } gid && Str(g, "Name") is { } gn) groups[gid] = Short(gn)!;
            }
            catch (ProviderUnavailableException) { /* the group is then shown by its id */ }

            static int? Int(JsonElement r, string n) => TryGet(r, n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : null;
            // the Monitor keeps records that stand for no machine any more: deleted ones (LifecycleState 1), placeholders (3) and records without any name
            static string? NameOf(JsonElement r) => Short(Str(r, "DnsName") ?? Str(r, "HostedMachineName") ?? Str(r, "Name"));
            return (await PagedJsonAsync("Machines", ct, FarmPages))
                .Where(r => Int(r, "LifecycleState") is not (1 or 3) && !string.IsNullOrWhiteSpace(NameOf(r)))
                .Select(r => new MachineInfo(NameOf(r)!, Str(r, "DesktopGroupId") is { } dg ? groups.GetValueOrDefault(dg) ?? dg : "",
                Short(Str(r, "AgentVersion")) ?? "?", Short(Str(r, "OSType")) ?? "?", Int(r, "CurrentRegistrationState"), Int(r, "CurrentPowerState"),
                TryGet(r, "IsInMaintenanceMode", out var m) && m.ValueKind == JsonValueKind.True, Int(r, "CurrentSessionCount"),
                Date(r, "RegistrationStateChangeDate"), TryGet(r, "FaultState", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetRawText() : null, Str(r, "Id"), Date(r, "PoweredOnDate"))).ToList();
        });
    }

    private static double? Dbl(JsonElement e, string n) => TryGet(e, n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;
    private static int? Int32(JsonElement e, string n) => Dbl(e, n) is { } d && d >= int.MinValue && d <= int.MaxValue ? (int)d : null;
    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private async Task<bool> HasAsync(string entity, string prop, CancellationToken ct) =>
        (await MetaAsync(ct)).FirstOrDefault(e => e.Key.StartsWith(entity, StringComparison.OrdinalIgnoreCase)).Value is { } props && props.ContainsKey(prop);

    public async Task<IReadOnlyList<UsageSample>> GetUsageAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (!await HasAsync("ResourceUtilizationSummary", "AvgPercentCpu", ct)) return [];
        // The table holds rows per minute, hour and day. One page would be filled by the finest rows of a few machines, so the daily rows (1440 minutes) are asked
        // for first, then the hourly ones, and only then anything.
        var answered = false;
        foreach (var filter in new[] { " and Granularity eq 1440", " and Granularity eq 60", "" })
        {
            try
            {
                var rows = (await PagedJsonAsync($"ResourceUtilizationSummary?$filter={Esc($"SummaryDate ge {Iso(since)}{filter}")}&$top=2000", ct))
                    .Select(r => (R: r, Id: Str(r, "MachineId"))).Where(x => x.Id is not null)
                    .Select(x =>
                    {
                        double? Pct(string used) => Dbl(x.R, used) is { } u && Dbl(x.R, "AvgTotalMemory") is { } t && t > 0 ? Math.Round(u / t * 100, 1) : null;
                        return new UsageSample(x.Id!, Dbl(x.R, "AvgPercentCpu"), Dbl(x.R, "PeakPercentCpu"), Pct("AvgUsedMemory"), Pct("PeakUsedMemory"), Int32(x.R, "Granularity"), Date(x.R, "SummaryDate"));
                    }).ToList();
                answered = true;
                if (rows.Count > 0) { Mark("usage", false); return rows; }
            }
            catch (ProviderUnavailableException) { /* the next, simpler query */ }
        }
        Mark("usage", !answered);
        return [];
    }

    public async Task<IReadOnlyList<LaunchUser>> GetLaunchUsersAsync(IEnumerable<string> processNames, DateTimeOffset since, CancellationToken ct)
    {
        var names = processNames.Where(n => n.Length is > 0 and <= 64 && n.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ')).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        if (names.Count == 0) return [];
        var result = new List<LaunchUser>();
        foreach (var set in new[] { "HistoricalApplicationLaunches", "ActiveApplicationLaunches" })
        {
            try
            {
                if (!await HasAsync(set.Replace("Launches", "Launch"), "UserName", ct)) continue;
                var filter = $"({string.Join(" or ", names.Select(n => $"ProcessName eq '{n}'"))}) and StartDate ge {Iso(since)}";
                result.AddRange((await PagedJsonAsync($"{set}?$filter={Esc(filter)}&$orderby=StartDate%20desc&$select=ProcessName,MachineId,StartDate,UserName,SessionGUID{(set.StartsWith("Hist") ? ",EndDate" : "")}&$top=1500", ct))
                    .Select(r => (R: r, P: Short(Str(r, "ProcessName")), U: Short(Str(r, "UserName"))))
                    .Where(x => x.P is not null && x.U is not null)
                    .Select(x => new LaunchUser(x.P!, Str(x.R, "MachineId"), Date(x.R, "StartDate"), Date(x.R, "EndDate"), x.U!, Str(x.R, "SessionGUID"))));
            }
            catch (ProviderUnavailableException) { /* the next set */ }
        }
        return result;
    }

    public async Task<IReadOnlyList<UsageSample>> GetHourlyUsageAsync(DateTimeOffset since, CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<UsageSample>>("hourly", [], async () =>
        {
            if (!await HasAsync("ResourceUtilizationSummary", "AvgPercentCpu", ct)) return [];
            return (await PagedJsonAsync($"ResourceUtilizationSummary?$filter={Esc($"SummaryDate ge {Iso(since)} and Granularity eq 60")}&$orderby=SummaryDate%20desc&$top=3000", ct, FarmPages))
                .Select(r => (R: r, Id: Str(r, "MachineId"), At: Date(r, "SummaryDate"))).Where(x => x.Id is not null && x.At is not null)
                .Select(x => new UsageSample(x.Id!, Dbl(x.R, "AvgPercentCpu"), Dbl(x.R, "PeakPercentCpu"), null, null, 60, x.At)).ToList();
        });
    }

    public async Task<IReadOnlyList<AppLaunch>> GetAppLaunchesAsync(DateTimeOffset since, CancellationToken ct)
    {
        // Historical launches and the ones still running; the date filter is left out in the second try in case the site does not accept it.
        var result = new List<AppLaunch>();
        bool asked = false, answered = false;
        foreach (var (set, hasDate) in new[] { ("HistoricalApplicationLaunches", true), ("ActiveApplicationLaunches", true), ("HistoricalApplicationLaunches", false) })
        {
            if (result.Count > 0 && !hasDate) break;
            try
            {
                if (!await HasAsync(set.Replace("Launches", "Launch"), "StartupTimeMs", ct)) continue;
                asked = true;
                var query = hasDate ? $"{set}?$filter={Esc($"StartDate ge {Iso(since)}")}&$select=ProcessName,StartupTimeMs,MachineId&$top=3000"
                    : $"{set}?$orderby=StartDate%20desc&$select=ProcessName,StartupTimeMs,MachineId&$top=1500";
                result.AddRange((await PagedJsonAsync(query, ct))
                    .Select(r => (Name: Short(Str(r, "ProcessName")), Ms: Int32(r, "StartupTimeMs"), M: Str(r, "MachineId")))
                    .Where(x => x.Name is not null && x.Ms is > 0).Select(x => new AppLaunch(x.Name!, x.M, x.Ms!.Value)));
                answered = true;
            }
            catch (ProviderUnavailableException) { /* the next try */ }
        }
        Mark("launches", asked && !answered);
        return result;
    }

    public async Task<IReadOnlyList<MachineOutage>> GetMachineOutagesAsync(DateTimeOffset since, CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<MachineOutage>>("outages", [], async () =>
        {
            if (!await HasAsync("MachineFailureLog", "FailureStartDate", ct)) return [];
            var filter = $"FailureStartDate ge {Iso(since)} or FailureEndDate eq null";
            return (await PagedJsonAsync($"MachineFailureLogs?$filter={Esc(filter)}&$orderby=FailureStartDate%20desc&$top=2000", ct))
                .Select(r => (R: r, Id: Str(r, "MachineId"), Start: Date(r, "FailureStartDate"))).Where(x => x.Id is not null && x.Start is not null)
                .Select(x => new MachineOutage(x.Id!, x.Start!.Value, Date(x.R, "FailureEndDate"), Int32(x.R, "FaultState"))).ToList();
        });
    }

    public async Task<IReadOnlyList<PathSample>> GetPathSamplesAsync(DateTimeOffset since, CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<PathSample>>("paths", [], async () =>
        {
            if (!await HasAsync("Connection", "ConnectedViaHostName", ct) || !await HasAsync("Connection", "EstablishmentDate", ct)) return [];
            return (await PagedJsonAsync($"Connections?$filter={Esc($"EstablishmentDate ge {Iso(since)}")}&$select=EstablishmentDate,ConnectedViaHostName,ClientName&$orderby=EstablishmentDate%20desc&$top=5000", ct, FarmPages))
                .Select(r => (At: Date(r, "EstablishmentDate"), Via: Short(Str(r, "ConnectedViaHostName")), Client: Short(Str(r, "ClientName"))))
                .Where(x => x.At is not null).Select(x => new PathSample(x.At!.Value, x.Via, x.Client)).ToList();
        });
    }

    // ---- where the clients are ------------------------------------------------------------------

    public async Task<bool?> HasClientLocationAsync(CancellationToken ct) =>
        (await MetaAsync(ct)).TryGetValue("Connection", out var props) ? props.ContainsKey("ClientLocationCountry") : null;

    // The columns of a connection this site really has; the exact name of the type matters ("Connection", not "ConnectionFailureLog").
    private async Task<(string Select, bool Ends)?> ConnectionFieldsAsync(CancellationToken ct)
    {
        if (!(await MetaAsync(ct)).TryGetValue("Connection", out var props) || !props.ContainsKey("EstablishmentDate") || !props.ContainsKey("SessionKey")) return null;
        string[] wanted = ["SessionKey", "EstablishmentDate", "DisconnectDate", "ClientName", "ClientAddress", "ClientLocationCountry", "ClientLocationCity", options.Monitor.ClientPlatformField, "ConnectedViaHostName"];
        return (string.Join(',', wanted.Distinct(StringComparer.OrdinalIgnoreCase).Where(props.ContainsKey)), props.ContainsKey("DisconnectDate"));
    }

    private ConnectionRecord? ToConnection(JsonElement r) => Str(r, "SessionKey") is { } key && Date(r, "EstablishmentDate") is { } at
        ? new ConnectionRecord(key, at, Date(r, "DisconnectDate"), Short(Str(r, "ClientName")), Short(Str(r, "ClientAddress")), Short(Str(r, "ClientLocationCountry")), Short(Str(r, "ClientLocationCity")),
            Short(Str(r, options.Monitor.ClientPlatformField)), Short(Str(r, "ConnectedViaHostName"))) : null;

    public async Task<ConnectionList> GetConnectionsAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (await ConnectionFieldsAsync(ct) is not { } f) return new ConnectionList([], false);
        var filter = $"EstablishmentDate ge {Iso(since)}" + (f.Ends ? $" or DisconnectDate ge {Iso(since)}" : "");
        var rows = await PagedJsonAsync($"Connections?$filter={Esc(filter)}&$select={f.Select}&$orderby=EstablishmentDate%20desc", ct, FarmPages);
        return new ConnectionList(rows.Select(ToConnection).OfType<ConnectionRecord>().ToList(), rows.Count >= FarmPages * 100);
    }

    public async Task<IReadOnlyList<ConnectionRecord>> GetUserConnectionsAsync(string userSid, DateTimeOffset since, CancellationToken ct)
    {
        if (await ConnectionFieldsAsync(ct) is not { } f || await ResolveUserIdAsync(userSid, ct) is not { } uid) return [];
        var filter = $"UserId eq {uid.ToString(CultureInfo.InvariantCulture)} and (EndDate ge {Iso(since)} or EndDate eq null)";
        var keys = (await PagedJsonAsync($"Sessions?$filter={Esc(filter)}&$select=SessionKey&$orderby=StartDate%20desc", ct))
            .Select(r => Str(r, "SessionKey")).Where(k => Guid.TryParse(k, out _)).Select(k => Guid.Parse(k!).ToString("D")).Distinct().Take(300).ToList();
        var rows = new List<ConnectionRecord>();
        foreach (var batch in keys.Chunk(FilterTerms))
            rows.AddRange((await PagedJsonAsync($"Connections?$filter={Esc(string.Join(" or ", batch.Select(k => $"SessionKey eq {k}")))}&$select={f.Select}", ct)).Select(ToConnection).OfType<ConnectionRecord>());
        return rows.Where(r => r.At >= since || r.End is null || r.End >= since).OrderByDescending(r => r.At).ToList();
    }

    public async Task<IReadOnlyList<CostSample>> GetCostsAsync(DateTimeOffset since, CancellationToken ct)
    {
        return await ReadAsync<IReadOnlyList<CostSample>>("costs", [], async () =>
        {
            if (!await HasAsync("MachineCostAllocationSummar", "TotalComputeCost", ct)) return [];
            return (await PagedJsonAsync($"MachineCostAllocationSummaries?$filter={Esc($"SummaryDate ge {Iso(since)}")}&$top=3000", ct))
                .Select(r => (R: r, Id: Str(r, "MachineId"))).Where(x => x.Id is not null)
                .Select(x => new CostSample(x.Id!, Short(Str(x.R, "Currency")) ?? "", Dbl(x.R, "TotalComputeCost") ?? 0, Dbl(x.R, "TotalStorageCost") ?? 0,
                    (Dbl(x.R, "TotalAutoscaleComputeSavings") ?? 0) + (Dbl(x.R, "TotalAutoscaleStorageSavings") ?? 0) + (Dbl(x.R, "TotalEndUserComputeSavings") ?? 0) + (Dbl(x.R, "TotalEndUserStorageSavings") ?? 0),
                    Int32(x.R, "Granularity"))).ToList();
        });
    }

    public async Task<IReadOnlyList<IReadOnlyList<DetailItem>>> GetLhcAsync(CancellationToken ct)
    {
        try
        {
            return (await PagedJsonAsync("LhcReport?$top=100", ct))
                .Select(r => (IReadOnlyList<DetailItem>)Props(r).Select(p => Format(p.Name, p.Value)).OfType<DetailItem>().ToList()).Where(r => r.Count > 0).ToList();
        }
        catch (ProviderUnavailableException) { return []; }
    }

    private void Mark(string kind, bool failed) { if (failed) _failing[kind] = true; else _failing.TryRemove(kind, out _); }

    // A few pages of plain records (no MonitorSession mapping).
    private async Task<List<JsonElement>> PagedJsonAsync(string firstRelative, CancellationToken ct, int? pages = null)
    {
        var limit = pages ?? options.Monitor.MaxPages;
        var result = new List<JsonElement>();
        Uri? next = null;
        var baseUri = http.BaseAddress!;
        for (var page = 0; page == 0 || (next is not null && page < limit); page++)
        {
            JsonDocument doc;
            if (next is null) (doc, baseUri) = await GetJsonWithBaseAsync(firstRelative, ct);
            else doc = await GetJsonAsync(next, ct);
            using var _doc = doc;
            if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array) result.AddRange(arr.EnumerateArray().Select(e => e.Clone()));
            next = NextOf(doc.RootElement, "@odata.nextLink", baseUri);
        }
        return result;
    }

    // The address of the next page. Links to other hosts are never followed; scheme and port stay those of the configured address (Monitor may advertise http://).
    private static Uri? NextOf(JsonElement e, string property, Uri baseUri) =>
        e.TryGetProperty(property, out var nl) && nl.ValueKind == JsonValueKind.String && nl.GetString() is { } link && Uri.TryCreate(baseUri, link, out var candidate)
        && string.Equals(candidate.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ? new Uri(baseUri, candidate.PathAndQuery) : null;

    public async Task<IReadOnlyList<MonitorSession>> GetEndedAsync(string userSid, DateTimeOffset since, CancellationToken ct)
    {
        if (await ResolveUserIdAsync(userSid, ct) is not { } uid) return [];
        var iso = since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var query = $"Sessions?$filter={Esc($"UserId eq {uid.ToString(CultureInfo.InvariantCulture)} and EndDate ge {iso}")}" +
                    $"&$expand={Esc(await ExpandAsync(ct))}&$orderby=EndDate%20desc";
        return await PagedAsync(query, ct);
    }

    public async Task<IReadOnlyList<MonitorSession>> GetAllLiveAsync(CancellationToken ct)
    {
        var connection = $"CurrentConnection($select=ClientName,ClientAddress{await ClientFieldsAsync(ct)})";
        return await PagedAsync($"Sessions?$filter={Esc("EndDate eq null")}&$select=SessionKey,SessionType,StartDate,UserId&$expand={Esc(connection)}", ct, FarmPages);
    }

    public async Task<IReadOnlyList<MonitorUser>> FindUsersAsync(string query, int max, CancellationToken ct)
    {
        // The text goes into an OData string literal: only plain characters are allowed (no quotes at all).
        if (!SearchRegex().IsMatch(query)) throw new ArgumentException("Invalid search text.", nameof(query));
        var q = query.ToLowerInvariant();
        // DOMAIN\name: the Monitor keeps both parts apart
        var cut = q.IndexOf('\\');
        var filter = cut < 0 ? $"contains(tolower(UserName),'{q}') or contains(tolower(Upn),'{q}')"
            : string.Join(" and ", new[] { cut > 0 ? $"startswith(tolower(Domain),'{q[..cut]}')" : null, cut < q.Length - 1 ? $"contains(tolower(UserName),'{q[(cut + 1)..]}')" : null }.OfType<string>());
        using var doc = await GetJsonAsync(
            $"Users?$filter={Esc(filter)}&$select=Sid,UserName,Upn,Domain&$top={Math.Clamp(max, 1, 100)}", ct);

        var users = new List<MonitorUser>();
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var u in arr.EnumerateArray())
            {
                var sid = Str(u, "Sid");
                var sam = Str(u, "UserName") ?? Str(u, "Upn");
                if (sid is null || sam is null || !SidRegex().IsMatch(sid)) continue;
                var domain = Str(u, "Domain");
                users.Add(new MonitorUser(string.IsNullOrEmpty(domain) ? sam : $"{domain}\\{sam}", sid));
            }
        return users;
    }

    private static string Esc(string s) => Uri.EscapeDataString(s);

    /// <summary>The Monitor database keys users by a numeric id; the SID is looked up once and cached.</summary>
    private async Task<long?> ResolveUserIdAsync(string sid, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(sid)) throw new ArgumentException("Invalid SID.", nameof(sid));
        if (_userIds.TryGetValue(sid, out var hit) && hit.Expires > DateTimeOffset.UtcNow) return hit.Id;

        using var doc = await GetJsonAsync($"Users?$filter={Esc($"Sid eq '{sid}'")}&$select=Id&$top=1", ct);
        long? id = null;
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0
            && TryGet(arr[0], "Id", out var idEl) && idEl.TryGetInt64(out var v))
            id = v;
        _userIds[sid] = (id, DateTimeOffset.UtcNow.AddMinutes(id is null ? 1 : 30));
        return id;
    }

    private async Task<IReadOnlyList<MonitorSession>> PagedAsync(string firstRelative, CancellationToken ct, int? pages = null)
    {
        var limit = pages ?? options.Monitor.MaxPages;
        var result = new List<MonitorSession>();
        Uri? next = null;
        Uri baseUri = http.BaseAddress!;
        for (var page = 0; page == 0 || (next is not null && page < limit); page++)
        {
            JsonDocument doc;
            if (next is null) (doc, baseUri) = await GetJsonWithBaseAsync(firstRelative, ct);
            else doc = await GetJsonAsync(next, ct);
            using var _doc = doc;
            if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
                result.AddRange(arr.EnumerateArray().Select(Parse).Where(s => s is not null)!);
            next = NextOf(doc.RootElement, "@odata.nextLink", baseUri);
        }
        return result;
    }

    private async Task<JsonDocument> GetJsonAsync(string relative, CancellationToken ct) => (await GetJsonWithBaseAsync(relative, ct)).Doc;

    // Delivery Controllers are tried in order. With a controller directory the order comes from the balancing strategy and the
    // answer times and failures feed its statistics; with explicit Monitor:BaseUrl(s) the fixed list is used, last answering one first.
    private Uri[]? _bases;
    private int _active;

    private Uri[] FixedBases => _bases ??= (http.BaseAddress is { } b && !BuildBaseAddresses(options).Any(u => u == b)
        ? [b, .. BuildBaseAddresses(options)]
        : BuildBaseAddresses(options).ToArray());

    private bool UsesDirectory => directory is not null && options.Monitor.BaseUrls.Length == 0 && options.Monitor.BaseUrl is null;

    private IReadOnlyList<(Uri Uri, string? Controller)> Candidates()
    {
        if (!UsesDirectory) return FixedBases.Select(u => (u, (string?)null)).ToList();
        var scheme = options.Monitor.UseHttps ? "https" : "http";
        return directory!.Order().Select(n => (new Uri($"{scheme}://{n}/Citrix/Monitor/OData/v4/Data/"), (string?)n)).ToList();
    }

    private async Task<(JsonDocument Doc, Uri Base)> GetJsonWithBaseAsync(string relative, CancellationToken ct, bool probe = false)
    {
        var bases = Candidates();
        ProviderUnavailableException? last = null;
        for (var n = 0; n < bases.Count; n++)
        {
            var i = UsesDirectory ? n : (Volatile.Read(ref _active) + n) % bases.Count;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var doc = await GetJsonAsync(new Uri(bases[i].Uri, relative), ct, probe);
                Volatile.Write(ref _active, i);
                if (bases[i].Controller is { } ok) directory!.RecordSuccess(ok, sw.Elapsed.TotalMilliseconds);
                return (doc, bases[i].Uri);
            }
            catch (ProviderUnavailableException ex)
            {
                last = ex;
                if (bases[i].Controller is { } bad) directory!.RecordFailure(bad);
            }
        }
        throw last!;
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, CancellationToken ct, bool probe = false)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                throw new ProviderUnavailableException($"Monitor OData returned {(int)resp.StatusCode} for {uri.AbsolutePath}.");
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!probe) requests?.Record("monitor", sw, true);
            return doc;
        }
        catch (HttpRequestException ex)
        {
            if (!probe && !ct.IsCancellationRequested) requests?.Record("monitor", sw, false);
            throw new ProviderUnavailableException("Monitor OData not reachable: " + ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            if (!probe) requests?.Record("monitor", sw, false, true);
            throw new ProviderUnavailableException("Monitor OData timed out.", ex);
        }
        catch (Exception ex) when (ex is ProviderUnavailableException or JsonException or IOException)
        {
            if (!probe && !ct.IsCancellationRequested) requests?.Record("monitor", sw, false);
            throw;
        }
    }

    // Version and platform end up in tables and counts; a few dozen characters are plenty.
    private static string? Short(string? v) => v is null ? null : v.Length > 40 ? v[..40] : v;

    private MonitorSession? Parse(JsonElement s)
    {
        var key = Str(s, "SessionKey");
        if (key is null) return null;

        string? machine = null, group = null, client = null, address = null, version = null, platform = null, country = null, city = null, network = null, via = null;
        if (TryGet(s, "Machine", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            machine = Str(m, "DnsName");
            if (TryGet(m, "DesktopGroup", out var dg) && dg.ValueKind == JsonValueKind.Object) group = Str(dg, "Name");
        }
        if (TryGet(s, "CurrentConnection", out var c) && c.ValueKind == JsonValueKind.Object)
        {
            client = Str(c, "ClientName");
            address = Str(c, "ClientAddress");
            version = Short(Str(c, options.Monitor.ClientVersionField));
            platform = Short(Str(c, options.Monitor.ClientPlatformField));
            country = Short(Str(c, "ClientLocationCountry"));
            city = Short(Str(c, "ClientLocationCity"));
            network = Short(Str(c, "ClientNetworkInterfaceType"));
            via = Short(Str(c, "ConnectedViaHostName"));
        }

        int? logon = TryGet(s, "LogOnDuration", out var ld) && ld.ValueKind == JsonValueKind.Number && ld.TryGetInt64(out var ms)
            ? (int)Math.Clamp(ms / 1000, 0, int.MaxValue) : null;
        var isDesktop = TryGet(s, "SessionType", out var st) && st.ValueKind == JsonValueKind.Number && st.TryGetInt32(out var t) && t == 0;

        var (rtt, bandwidth, at) = LatestMetrics(s);
        long? userId = TryGet(s, "UserId", out var uidEl) && uidEl.ValueKind == JsonValueKind.Number && uidEl.TryGetInt64(out var uidValue) ? uidValue : null;
        return new MonitorSession(key, machine, group, isDesktop, Date(s, "StartDate"), Date(s, "EndDate"),
            logon, client, address, rtt, bandwidth, at, version, platform, userId, country, city, network, Str(s, "MachineId"),
            ConnectionState: TryGet(s, "ConnectionState", out var cs) && cs.ValueKind == JsonValueKind.Number && cs.TryGetInt32(out var csv) ? csv : null,
            StateChanged: Date(s, "ConnectionStateChangeDate"), ConnectedVia: via);
    }

    /// <summary>Newest usable value per metric. 0 means "not measured" in Monitor, so it never counts as a (perfect or
    /// terrible) value; the sample time is that of the newest value used.</summary>
    private (int? RttMs, int? BandwidthKbps, DateTimeOffset? At) LatestMetrics(JsonElement session)
    {
        if (!TryGet(session, "SessionMetrics", out var metrics) || metrics.ValueKind != JsonValueKind.Array) return (null, null, null);
        var samples = metrics.EnumerateArray()
            .Select(m => (Date: Date(m, options.Monitor.MetricsDateField) ?? DateTimeOffset.MinValue, E: m))
            .OrderByDescending(x => x.Date).ToList();

        int? rtt = null, kbps = null;
        DateTimeOffset? at = null;
        foreach (var (date, m) in samples)
        {
            if (rtt is null && TryGet(m, options.Monitor.IcaRttField, out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var rv) && rv > 0)
            { rtt = (int)Math.Round(rv); at ??= date; }
            if (kbps is null && TryGet(m, options.Monitor.BandwidthField, out var bw) && bw.ValueKind == JsonValueKind.Number && bw.TryGetDouble(out var bv) && bv > 0)
            { kbps = (int)Math.Min(int.MaxValue, bv / Math.Max(1, options.Monitor.BandwidthDivisor)); at ??= date; }
        }
        return (rtt, kbps, at is { } a && a > DateTimeOffset.MinValue ? a : null);
    }

    // ---- expert view ----------------------------------------------------------------------------

    /// <summary>Optional record sets of a session. A site that lacks one (older versions, other schema) just reports it as unavailable.</summary>
    private static readonly (string Id, string Set)[] OptionalParts =
    [
        ("connections", "Connections"),
        ("failures", "ConnectionFailureLogs"),
        ("applications", "ApplicationInstances"),
        ("faults", "ApplicationFaults"),
        ("reconnects", "SessionAutoReconnects"),
    ];

    private static readonly string[] MachineBasics = ["DnsName", "OSType", "OSVersion", "AgentVersion", "RegistrationState"];
    private static readonly string[] GroupBasics = ["Name", "DeliveryType", "SessionSupport"];

    [GeneratedRegex(@"(Duration|Logon|Brokering|Authentication|Profile|Gpo|GroupPolicy|Script|Interactive)", RegexOptions.IgnoreCase)]
    private static partial Regex LogonRegex();

    public async Task PingAsync(CancellationToken ct)
    {
        using var _ = (await GetJsonWithBaseAsync("Users?$select=Id&$top=1", ct, probe: true)).Doc;
    }

    public async Task<SessionDetails?> GetDetailsAsync(string userSid, string sessionKey, bool full, CancellationToken ct)
    {
        // Only a GUID is ever placed into the query, and the session is looked up by the caller's own user id.
        if (!Guid.TryParse(sessionKey, out var guid)) throw new ArgumentException("Invalid session key.", nameof(sessionKey));
        if (await ResolveUserIdAsync(userSid, ct) is not { } uid) return null;
        var key = guid.ToString("D");
        var dateField = options.Monitor.MetricsDateField;

        var filter = Esc($"UserId eq {uid.ToString(CultureInfo.InvariantCulture)} and SessionKey eq {key}");
        var expand = Esc($"Machine($expand=DesktopGroup),CurrentConnection,SessionMetrics($orderby={dateField} desc;$top=240)");
        var (sessionDoc, baseUri) = await GetJsonWithBaseAsync($"Sessions?$filter={filter}&$expand={expand}&$top=1", ct);
        using var doc = sessionDoc;
        if (!doc.RootElement.TryGetProperty("value", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
            return null;
        var s = arr[0];

        var buckets = new Dictionary<string, List<DetailItem>>();
        void Add(string source, string name, JsonElement v, string? prefix = null)
        {
            if (Format(name, v) is not { } item) return;
            var id = Classify(source, name);
            if (!buckets.TryGetValue(id, out var list)) buckets[id] = list = [];
            list.Add(prefix is null ? item : item with { Key = prefix + item.Key });
        }

        foreach (var p in s.EnumerateObject())
            if (p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) Add("session", p.Name, p.Value);

        if (TryGet(s, "CurrentConnection", out var cc))
            foreach (var p in Props(cc)) Add("connection", p.Name, p.Value);

        if (TryGet(s, "Machine", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in Props(m)) if (full || MachineBasics.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) Add("machine", p.Name, p.Value);
            if (TryGet(m, "DesktopGroup", out var dg))
                foreach (var p in Props(dg)) if (full || GroupBasics.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) Add("machine", p.Name, p.Value, "DesktopGroup.");
        }

        var unavailable = new List<string>();
        // the service hands out at most 100 samples at once and a link to the rest
        var metricRows = TryGet(s, "SessionMetrics", out var firstMetrics) && firstMetrics.ValueKind == JsonValueKind.Array ? firstMetrics.EnumerateArray().ToList() : [];
        try
        {
            for (var next = NextOf(s, "SessionMetrics@odata.nextLink", baseUri); next is not null && metricRows.Count < SeriesSamples;)
            {
                using var more = await GetJsonAsync(next, ct);
                if (more.RootElement.TryGetProperty("value", out var mv) && mv.ValueKind == JsonValueKind.Array) metricRows.AddRange(mv.EnumerateArray().Select(e => e.Clone()));
                next = NextOf(more.RootElement, "@odata.nextLink", baseUri);
            }
        }
        catch (ProviderUnavailableException) { unavailable.Add("history"); }   // the newest samples are there, older ones are missing
        var series = BuildSeries(metricRows, out var latest);
        if (latest is { } l)
            foreach (var p in Props(l)) Add("metrics", p.Name, p.Value);

        var tables = new List<DetailTable>();
        var connectionRecords = new List<Dictionary<string, object?>>();
        if (TryGet(s, "CurrentConnection", out var curConn)) connectionRecords.Add(LogonWaterfallBuilder.Flatten(curConn));
        foreach (var (id, set) in OptionalParts)
        {
            try
            {
                if (id == "applications")
                {
                    if (await ApplicationRowsAsync(key, ct) is { Count: > 0 } apps) tables.Add(new DetailTable(id, apps));
                    continue;
                }
                using var part = await GetJsonAsync($"{set}?$filter={Esc($"SessionKey eq {key}")}&$top=50", ct);
                var rows = new List<IReadOnlyList<DetailItem>>();
                if (part.RootElement.TryGetProperty("value", out var pv) && pv.ValueKind == JsonValueKind.Array)
                    foreach (var r in pv.EnumerateArray())
                    {
                        if (id == "connections") connectionRecords.Add(LogonWaterfallBuilder.Flatten(r));
                        rows.Add(Props(r).Select(p => Format(p.Name, p.Value)).OfType<DetailItem>().ToList());
                    }
                if (rows.Count > 0) tables.Add(new DetailTable(id, rows));
            }
            catch (ProviderUnavailableException) { unavailable.Add(id); }
        }

        // Logon details the Monitor keeps apart from the connection: user initialisation and AppX steps (merged into the logon steps), profile and group
        // policy figures, the HDX protocol details of the latest sample and the gateway location.
        if (await FirstRowAsync("LogOnMetrics", $"SessionKey eq {key}", ct) is { } lom)
            foreach (var rec in connectionRecords)
                foreach (var (k, val) in LogonWaterfallBuilder.Flatten(lom)) rec.TryAdd(k, val);
        if (await FirstRowAsync("SessionLogonMetrics", $"SessionKey eq {key}", ct) is { } slm) AddLogonMetrics(slm, buckets, tables);
        if (await FirstRowAsync("SessionMetricsLatest", $"SessionKey eq {key}", ct) is { } sml)
        {
            foreach (var p in Props(sml).Where(p => !p.Name.EndsWith("Date", StringComparison.Ordinal) && !p.Name.EndsWith("Key", StringComparison.Ordinal) && !p.Name.EndsWith("Latency", StringComparison.Ordinal)))
                Add("metrics", p.Name, p.Value);
            if (Str(sml, "GatewayPopName") is { } pop && PopRegex().IsMatch(pop) && await FirstRowAsync("GatewayPopInfo", $"GatewayPopName eq '{pop}'", ct) is { } info)
                foreach (var p in Props(info).Where(p => p.Name != "GatewayPopName")) Add("metrics", p.Name, p.Value);
        }

        // Applications started inside the session (uberAgent data in the Monitor), the client device and the VDA over time
        try { if (await LaunchRowsAsync(key, ct) is { Count: > 0 } launches) tables.Add(new DetailTable("launches", launches)); }
        catch (ProviderUnavailableException) { if (await KnownAsync("ActiveApplicationLaunch", ct)) unavailable.Add("launches"); /* a site without them: no table */ }
        series = [.. series, .. await ExtraSeriesAsync("EndpointMetrics", $"SessionKey eq {key}", "Endpoint.", null, unavailable, ct),
            .. (Str(s, "MachineId") is { } mid && Guid.TryParse(mid, out var mg)
                ? await ExtraSeriesAsync("ResourceUtilization", $"MachineId eq {mg:D}", "Vda.", VdaMap, unavailable, ct) : [])];

        string[] order = ["session", "logon", "client", "network", "machine", "technical"];
        var groups = order.Where(buckets.ContainsKey).Select(id => new DetailGroup(id, buckets[id])).ToList();
        double? logOnMs = TryGet(s, "LogOnDuration", out var lod) && lod.ValueKind == JsonValueKind.Number ? lod.GetDouble() : null;
        var waterfall = LogonWaterfallBuilder.Build(connectionRecords, logOnMs);
        if (waterfall is not null && await UserLogonAveragesAsync(uid, key, ct) is { Count: > 0 } averages)
            waterfall = waterfall with { Steps = waterfall.Steps.Select(st => averages.TryGetValue(st.Id, out var avg) ? st with { AvgUserMs = avg } : st).ToList() };
        return new SessionDetails(key, groups, series, tables, unavailable, waterfall);
    }

    [GeneratedRegex(@"^[\p{L}\p{N} ._-]{1,80}$")] private static partial Regex PopRegex();

    // The published applications opened in the session, newest first. The record names its application only by an id, so the application is
    // read along with it; a site that refuses that still gets the times.
    private async Task<List<IReadOnlyList<DetailItem>>> ApplicationRowsAsync(string key, CancellationToken ct)
    {
        var plain = $"ApplicationInstances?$filter={Esc($"SessionKey eq {key}")}&$top=100";
        JsonDocument doc;
        try { doc = await GetJsonAsync($"{plain}&$expand=Application&$orderby=StartDate%20desc", ct); }
        catch (ProviderUnavailableException) { doc = await GetJsonAsync(plain, ct); }
        using var _doc = doc;
        var rows = new List<(DateTimeOffset? Start, IReadOnlyList<DetailItem> Row)>();
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var r in arr.EnumerateArray())
            {
                var row = new List<DetailItem>();
                if (TryGet(r, "Application", out var app) && app.ValueKind == JsonValueKind.Object && (Str(app, "PublishedName") ?? Str(app, "Name")) is { Length: > 0 } name)
                    row.Add(new DetailItem("Application", Short(name)!));
                foreach (var column in new[] { "StartDate", "EndDate" })
                    if (TryGet(r, column, out var v) && Format(column, v) is { } item) row.Add(item);
                if (row.Count > 0) rows.Add((Date(r, "StartDate"), row));
            }
        return rows.OrderByDescending(x => x.Start).Select(x => x.Row).ToList();
    }

    private async Task<JsonElement?> FirstRowAsync(string set, string filter, CancellationToken ct)
    {
        try
        {
            using var doc = await GetJsonAsync($"{set}?$filter={Esc(filter)}&$top=1", ct);
            return doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0 ? arr[0].Clone() : null;
        }
        catch (ProviderUnavailableException) { return null; }
    }

    // Profile and group-policy figures of the logon (what Director shows under "profile load" and "group policies").
    private void AddLogonMetrics(JsonElement row, Dictionary<string, List<DetailItem>> buckets, List<DetailTable> tables)
    {
        void AddItem(DetailItem item)
        {
            if (!buckets.TryGetValue("logon", out var list)) buckets["logon"] = list = [];
            list.Add(item);
        }
        foreach (var p in Props(row).Where(p => !p.Name.EndsWith("Date", StringComparison.Ordinal) && !p.Name.EndsWith("Key", StringComparison.Ordinal)
                     && p.Name is not ("GPORecords" or "AppxLoadPackages") && Format(p.Name, p.Value) is not null))
        {
            // sizes arrive in bytes
            if (p.Name is "ProfileSize" or "DiskCapacity" or "DiskSizeUsed" && p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var bytes))
                AddItem(new DetailItem(p.Name, Math.Round(bytes / 1073741824.0, 1).ToString(CultureInfo.InvariantCulture), "GB"));
            else AddItem(Format(p.Name, p.Value)!);
        }
        if (TryGet(row, "LargeFilesCount", out var large) && TryGet(row, "FilesCount", out var all) && large.TryGetInt64(out var l) && all.TryGetInt64(out var a))
            AddItem(new DetailItem("LargeFiles", $"{l} / {a}"));
        foreach (var name in new[] { "GPORecords", "AppxLoadPackages" })
        {
            if (Str(row, name) is not { Length: > 0 } text) continue;
            var slow = SlowRows(text);
            if (slow.Count > 0) tables.Add(new DetailTable(name == "GPORecords" ? "gpo" : "appx", slow));
            else AddItem(new DetailItem(name, text.Length > 300 ? text[..300] + "…" : text));
        }
    }

    // The text is a JSON list of records (name and a duration); the slowest ten become table rows. Anything else stays raw text.
    private static List<IReadOnlyList<DetailItem>> SlowRows(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            var rows = new List<(double Ms, IReadOnlyList<DetailItem> Row)>();
            foreach (var e in doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
            {
                var nameProp = e.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.String && Regex.IsMatch(p.Name, "name|cse|extension|package", RegexOptions.IgnoreCase));
                var durProp = e.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Number && Regex.IsMatch(p.Name, "dur|elapsed|ms$", RegexOptions.IgnoreCase));
                if (nameProp.Value.ValueKind != JsonValueKind.String) continue;
                double ms;
                if (durProp.Value.ValueKind == JsonValueKind.Number) ms = durProp.Value.GetDouble();
                else
                {
                    // no duration: the records carry a start and an end as milliseconds since 1970
                    var st = e.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Number && Regex.IsMatch(p.Name, "start", RegexOptions.IgnoreCase));
                    var en = e.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Number && Regex.IsMatch(p.Name, "end", RegexOptions.IgnoreCase));
                    if (st.Value.ValueKind != JsonValueKind.Number || en.Value.ValueKind != JsonValueKind.Number) continue;
                    ms = en.Value.GetDouble() - st.Value.GetDouble();
                    if (ms < 0) continue;
                }
                rows.Add((ms, [new DetailItem("Name", nameProp.Value.GetString() ?? ""), new DetailItem("Duration", ms.ToString(CultureInfo.InvariantCulture), "ms")]));
            }
            return rows.OrderByDescending(r => r.Ms).Take(10).Select(r => r.Row).ToList();
        }
        catch (JsonException) { return []; }
    }

    // Columns shown for an application start; the rest of the record (ids, user name) stays out of the table.
    private static readonly string[] LaunchColumns = ["ProcessName", "AppVersion", "ExecutablePath", "StartDate", "EndDate", "StartupTimeMs", "ProcessParentName", "IsPublishedApp"];

    private async Task<List<IReadOnlyList<DetailItem>>> LaunchRowsAsync(string key, CancellationToken ct)
    {
        var literal = await GuidLiteralAsync("SessionGUID", key, ct);
        var rows = new List<(DateTimeOffset? Start, IReadOnlyList<DetailItem> Row)>();
        var seen = new HashSet<string>();
        var failed = 0;
        foreach (var set in new[] { "ActiveApplicationLaunches", "HistoricalApplicationLaunches" })
        {
            try
            {
                foreach (var r in await PagedJsonAsync($"{set}?$filter={Esc($"SessionGUID eq {literal}")}&$top=200", ct))
                {
                    if (Str(r, "ProcessGUID") is { } pg && !seen.Add(pg)) continue;
                    var items = LaunchColumns.Select(c => TryGet(r, c, out var v) ? Format(c, v) : null).OfType<DetailItem>().ToList();
                    if (items.Count > 0) rows.Add((Date(r, "StartDate"), items));
                }
            }
            catch (ProviderUnavailableException) { failed++; }
        }
        if (failed == 2) throw new ProviderUnavailableException("Application launches are not delivered by this site.");
        return rows.OrderByDescending(x => x.Start).Select(x => x.Row).Take(200).ToList();
    }

    // Memory of the VDA in percent next to its CPU load and session count.
    private static IEnumerable<(string Name, double Value)> VdaMap(JsonElement r)
    {
        if (TryGet(r, "PercentCpu", out var cpu) && cpu.TryGetDouble(out var c)) yield return ("PercentCpu", c);
        if (TryGet(r, "UsedMemory", out var um) && um.TryGetDouble(out var u) && TryGet(r, "TotalMemory", out var tm) && tm.TryGetDouble(out var t) && t > 0) yield return ("MemoryPercent", Math.Round(u / t * 100, 1));
        if (TryGet(r, "SessionCount", out var sc) && sc.TryGetDouble(out var n)) yield return ("SessionCount", n);
    }

    /// <summary>Numeric columns of a record set as series, oldest first. <paramref name="map"/> overrides the columns; without it every numeric column
    /// except ids and keys is used. Series that are always 0 are left out. A site without the set simply gets no series.</summary>
    private async Task<List<DetailSeries>> ExtraSeriesAsync(string set, string filter, string prefix, Func<JsonElement, IEnumerable<(string Name, double Value)>>? map, List<string> unavailable, CancellationToken ct)
    {
        try
        {
            var samples = await PagedJsonAsync($"{set}?$filter={Esc(filter)}&$orderby={options.Monitor.MetricsDateField}%20desc&$top={SeriesSamples}", ct);
            var byName = new Dictionary<string, List<double[]>>();
            foreach (var r in samples.Select(e => (Date: Date(e, options.Monitor.MetricsDateField), E: e)).Where(x => x.Date is not null).OrderBy(x => x.Date))
            {
                var values = map is not null ? map(r.E)
                    : Props(r.E).Where(p => p.Value.ValueKind == JsonValueKind.Number && IsMeasurement(p.Name))
                        .Select(p => (p.Name, p.Value.GetDouble()));
                foreach (var (name, value) in values)
                {
                    if (!byName.TryGetValue(name, out var l)) byName[name] = l = [];
                    if (value < 0) continue;   // -1 means "not available" (for example the Wi-Fi signal of a wired device)
                    l.Add([r.Date!.Value.ToUnixTimeMilliseconds(), value]);
                }
            }
            return byName.Where(kv => kv.Value.Any(p => p[1] != 0)).Select(kv => new DetailSeries(prefix + kv.Key, UnitOf(kv.Key), kv.Value)).ToList();
        }
        catch (ProviderUnavailableException)
        {
            // a site without this record set has nothing to report; one that lists it and fails says so
            if (await KnownAsync(set.TrimEnd('s'), ct)) unavailable.Add(set);
            return [];
        }
    }

    // Samples per curve in the expert view (about two hours at one sample per 30 seconds, a day at one per five minutes).
    private const int SeriesSamples = 240;

    private async Task<bool> KnownAsync(string entity, CancellationToken ct) => (await MetaAsync(ct)).Keys.Any(k => k.StartsWith(entity, StringComparison.OrdinalIgnoreCase));

    private static string UnitOf(string name) => name.Contains("Percent", StringComparison.OrdinalIgnoreCase) ? "%" : name.StartsWith("Throughput", StringComparison.OrdinalIgnoreCase) ? "kbit/s" : "";

    // Earlier logons of the same user (a week): the average of each step is the comparison value next to the current one. Best effort.
    private readonly ConcurrentDictionary<long, (Dictionary<string, double> Averages, DateTimeOffset Until)> _logonAverages = new();

    private async Task<Dictionary<string, double>> UserLogonAveragesAsync(long uid, string excludeKey, CancellationToken ct)
    {
        if (_logonAverages.TryGetValue(uid, out var hit) && hit.Until > DateTimeOffset.UtcNow) return hit.Averages;
        var result = new Dictionary<string, double>();
        try
        {
            var since = DateTimeOffset.UtcNow.AddDays(-7).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            using var sessions = await GetJsonAsync($"Sessions?$filter={Esc($"UserId eq {uid.ToString(CultureInfo.InvariantCulture)} and StartDate ge {since}")}&$select=SessionKey,LogOnDuration&$orderby=StartDate%20desc&$top=30", ct);
            var rows = sessions.RootElement.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Select(e => (Key: Str(e, "SessionKey"), Logon: TryGet(e, "LogOnDuration", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : (double?)null))
                    .Where(x => x.Key is not null && Guid.TryParse(x.Key, out _) && !x.Key!.Equals(excludeKey, StringComparison.OrdinalIgnoreCase)).ToList()
                : [];
            if (rows.Count >= 2)
            {
                var connections = new List<JsonElement>();
                foreach (var batch in rows.Chunk(FilterTerms))
                    connections.AddRange(await PagedJsonAsync($"Connections?$filter={Esc(string.Join(" or ", batch.Select(x => $"SessionKey eq {Guid.Parse(x.Key!):D}")))}&$top=150", ct));
                var perSession = connections.Select(e => (Key: Str(e, "SessionKey") ?? "", Rec: LogonWaterfallBuilder.Flatten(e))).GroupBy(x => x.Key).ToList();
                var waterfalls = perSession.Select(g => LogonWaterfallBuilder.Build(g.Select(x => x.Rec), rows.FirstOrDefault(r => r.Key!.Equals(g.Key, StringComparison.OrdinalIgnoreCase)).Logon)).OfType<LogonWaterfall>().ToList();
                result = LogonWaterfallBuilder.AverageSteps(waterfalls);
            }
        }
        catch (ProviderUnavailableException) { /* no comparison values: the waterfall is shown without them */ }
        _logonAverages[uid] = (result, DateTimeOffset.UtcNow.AddMinutes(10));
        return result;
    }

    // ---- fleet: locally started applications ---------------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<AppUsage>> GetAppUsageAsync(int days, int top, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow.Date.AddDays(-Math.Clamp(days, 1, 30)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var usage = new Dictionary<string, (long Launches, int Peak, int Users, int Machines)>();
        try
        {
            using var doc = await GetJsonAsync($"ApplicationsUsageSummaryData?$filter={Esc($"SummaryDate ge {since}")}&$select=AppId,UniqueUserCount,TotalMachinesCount,PeakConcurrentLaunches,TotalLaunches&$top=2000", ct);
            if (!doc.RootElement.TryGetProperty("value", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
            foreach (var r in arr.EnumerateArray())
            {
                var id = TryGet(r, "AppId", out var a) ? a.ToString() : null;
                if (string.IsNullOrEmpty(id)) continue;
                int I(string n) => TryGet(r, n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : 0;
                var cur = usage.TryGetValue(id, out var u) ? u : default;
                usage[id] = (cur.Launches + I("TotalLaunches"), Math.Max(cur.Peak, I("PeakConcurrentLaunches")), Math.Max(cur.Users, I("UniqueUserCount")), Math.Max(cur.Machines, I("TotalMachinesCount")));
            }
        }
        catch (ProviderUnavailableException) { return []; }

        var names = new Dictionary<string, string>();
        try
        {
            using var doc = await GetJsonAsync("ApplicationNameIds?$select=AppId,AppName&$top=2000", ct);
            if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var r in arr.EnumerateArray())
                    if (TryGet(r, "AppId", out var a) && Str(r, "AppName") is { Length: > 0 } n) names[a.ToString()] = n;
        }
        catch (ProviderUnavailableException) { /* the ids are shown instead */ }

        var best = usage.OrderByDescending(kv => kv.Value.Launches).Take(Math.Clamp(top, 1, 50)).ToList();

        // the program behind each id (the names in the Monitor are shortened), from one launch of each
        var processes = new Dictionary<string, string>();
        try
        {
            string Literal(string id) => Guid.TryParse(id, out var g) ? g.ToString("D") : long.TryParse(id, out _) ? id : $"'{id.Replace("'", "''")}'";
            if (best.Count > 0 && best.All(kv => kv.Key.Length <= 80))
            {
                foreach (var batch in best.Chunk(FilterTerms))
                {
                    using var doc = await GetJsonAsync($"HistoricalApplicationLaunches?$filter={Esc(string.Join(" or ", batch.Select(kv => $"AppId eq {Literal(kv.Key)}")))}&$select=AppId,ProcessName&$top=400", ct);
                    if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var r in arr.EnumerateArray())
                            if (TryGet(r, "AppId", out var a) && Str(r, "ProcessName") is { Length: > 0 } pn) processes.TryAdd(a.ToString(), pn);
                }
            }
        }
        catch (ProviderUnavailableException) { /* the shortened names are shown alone */ }

        return best.Select(kv => new AppUsage(Short(names.GetValueOrDefault(kv.Key) ?? kv.Key)!, (int)Math.Min(int.MaxValue, kv.Value.Launches), kv.Value.Peak, kv.Value.Users,
            kv.Value.Machines, Short(processes.GetValueOrDefault(kv.Key)))).ToList();
    }

    private static IEnumerable<JsonProperty> Props(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object
            ? e.EnumerateObject().Where(p => p.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) && !p.Name.Contains('@'))
            : [];

    private static string Classify(string source, string name)
    {
        if (source == "machine") return "machine";
        if (name == "Id" || name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("Key", StringComparison.Ordinal)) return "technical";
        return source switch
        {
            "connection" => "client",
            "metrics" => "network",
            _ => LogonRegex().IsMatch(name) ? "logon" : "session",
        };
    }

    /// <summary>Turns one JSON value into a display item; nulls are skipped. Bandwidth fields are shown in kbit/s.</summary>
    private DetailItem? Format(string name, JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String: return v.GetString() is { Length: > 0 } str ? new DetailItem(name, str) : null;
            case JsonValueKind.True: return new DetailItem(name, "true");
            case JsonValueKind.False: return new DetailItem(name, "false");
            case JsonValueKind.Number:
                var d = v.GetDouble();
                if (name.Contains("Bandwidth", StringComparison.OrdinalIgnoreCase))
                    return new DetailItem(name, Math.Floor(d / Math.Max(1, options.Monitor.BandwidthDivisor)).ToString(CultureInfo.InvariantCulture), "kbit/s");
                return new DetailItem(name, v.GetRawText(), name.EndsWith("MS", StringComparison.OrdinalIgnoreCase) ? "ms" : null);
            default: return null;
        }
    }

    /// <summary>One series per numeric metric column (oldest first); columns that are always 0 are left out.</summary>
    private List<DetailSeries> BuildSeries(IReadOnlyList<JsonElement> metrics, out JsonElement? latest)
    {
        latest = null;
        var result = new List<DetailSeries>();
        var samples = metrics
            .Select(e => (Date: Date(e, options.Monitor.MetricsDateField), E: e))
            .Where(x => x.Date is not null)
            .OrderBy(x => x.Date).ToList();
        if (samples.Count == 0) return result;
        latest = samples[^1].E;

        var names = samples.SelectMany(x => Props(x.E)).Where(p => p.Value.ValueKind == JsonValueKind.Number)
            .Select(p => p.Name).Distinct()
            .Where(IsMeasurement);
        foreach (var name in names)
        {
            var bandwidth = name.Contains("Bandwidth", StringComparison.OrdinalIgnoreCase);
            // for these metrics 0 means "not measured": leave the sample out, so the chart shows a gap and not a dive to zero
            var zeroIsGap = bandwidth || Regex.IsMatch(name, "Rtt|Latency", RegexOptions.IgnoreCase);
            var points = new List<double[]>();
            foreach (var (date, e) in samples)
                if (TryGet(e, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var dv) && !(zeroIsGap && dv == 0))
                    points.Add([date!.Value.ToUnixTimeMilliseconds(), bandwidth ? Math.Floor(dv / Math.Max(1, options.Monitor.BandwidthDivisor)) : dv]);
            if (points.Any(p => p[1] != 0))
                result.Add(new DetailSeries(name, bandwidth ? "kbit/s" : name.EndsWith("MS", StringComparison.OrdinalIgnoreCase) ? "ms" : "", points));
        }
        return result;
    }

    // Numbers that name a record or a state (ids, keys, connection state) are not measurements and are never drawn over time.
    private static bool IsMeasurement(string name) => name != "Id" && !name.EndsWith("Id", StringComparison.Ordinal) && !name.EndsWith("Key", StringComparison.Ordinal)
        && !name.EndsWith("State", StringComparison.Ordinal);

    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        value = default;
        return false;
    }

    private static string? Str(JsonElement e, string name) =>
        TryGet(e, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
