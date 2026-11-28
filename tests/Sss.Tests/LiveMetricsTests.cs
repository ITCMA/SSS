using Sss.Web;
using Sss.Web.Models;
using Sss.Web.Providers;
using Sss.Web.Services;

namespace Sss.Tests;

public class LiveMetricsTests : IDisposable
{
    private static readonly UserIdentity Alice = new("S-1-5-21-1-1-1-1001", @"DEMO\alice");
    private static readonly UserIdentity Helper = new("S-1-5-21-1-1-1-1009", @"DEMO\helper");

    private readonly string _dir = Directory.CreateTempSubdirectory("sss-live").FullName;
    private readonly Clock _clock = new();
    private readonly Vda _vda = new();
    private readonly SssOptions _options = new();
    private readonly LiveMetricsService _svc;

    public LiveMetricsTests()
    {
        _options.Provider = "Citrix";
        _options.Citrix.Processes.Enabled = true;
        var audit = new AuditLog(_dir, _clock);
        var sessions = new SessionService(_vda, audit, _clock, _options);
        _svc = new LiveMetricsService(_vda, sessions, new ProcessService(_vda, sessions, audit, _options), audit, _options, _clock) { Patience = TimeSpan.FromMilliseconds(50) };
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private Task<LiveResult?> Read(string uid = "101", UserIdentity? actor = null) => _svc.ReadAsync(Alice, uid, actor, null, null, default);
    private int Audited() => Directory.GetFiles(_dir, "*.jsonl").SelectMany(File.ReadAllLines).Count(l => l.Contains("\"live-info\""));

    private static HdxLive Session(int id, DateTimeOffset? started, params HdxCounter[] counters) => new(id, "ica", counters, [], [], [], started);

    [Fact]
    public void Latency_bandwidth_and_line_speed_are_taken_from_the_session_counters()
    {
        var at = DateTimeOffset.UnixEpoch;
        var s = LiveMetricsService.Sample(
            [new("Latency - Session Average", 40), new("Latency - Last Recorded", 29), new("Output Session Bandwidth", 3650400), new("Input Session Bandwidth", 0),
             new("Output Session Line Speed", 36200000), new("Output Audio Bandwidth", 999999)], at);
        Assert.Equal(new LiveSample(at, 29, 3650, 0, 36200), s);
        // no recorded latency: the average; 0 means "not measured"; an unused line speed is no value
        Assert.Equal(new LiveSample(at, 40, null, null, null), LiveMetricsService.Sample([new("Latency - Last Recorded", 0), new("Latency - Session Average", 40), new("Output Session Line Speed", 0)], at));
        Assert.Null(LiveMetricsService.Sample([new("Latency - Last Recorded", 0)], at));
    }

    [Fact]
    public async Task Within_the_interval_the_vda_is_read_once()
    {
        var first = await Read();
        Assert.Equal("ok", first!.State);
        Assert.Equal(29, first.Sample!.RttMs);
        _clock.Add(TimeSpan.FromSeconds(10));
        Assert.Equal(first, await Read(actor: Helper));
        Assert.Equal(1, _vda.Reads);
        Assert.True(_vda.LiveOnly);
        _clock.Add(TimeSpan.FromSeconds(5));
        await Read();
        Assert.Equal(2, _vda.Reads);
    }

    [Fact]
    public async Task Looking_is_audited_once_per_viewer_and_ten_minutes()
    {
        await Read(); await Read(); await Read(actor: Helper);
        Assert.Equal(2, Audited());
        _clock.Add(TimeSpan.FromMinutes(11));
        await Read();
        Assert.Equal(3, Audited());
    }

    [Theory]
    [InlineData("102")]   // disconnected: nothing to measure
    [InlineData("999")]   // not a session of the user
    [InlineData("1 01")]
    public async Task Only_active_sessions_of_the_user_are_measured(string uid)
    {
        Assert.Null(await Read(uid));
        Assert.Equal(0, _vda.Reads);
        Assert.Equal(0, Audited());
    }

    [Fact]
    public async Task A_failure_is_remembered_for_a_minute()
    {
        _vda.Fail = true;
        Assert.Equal("unavailable", (await Read())!.State);
        _clock.Add(TimeSpan.FromSeconds(30));
        await Read();
        Assert.Equal(1, _vda.Reads);
        _vda.Fail = false;
        _clock.Add(TimeSpan.FromSeconds(30));
        Assert.Equal("ok", (await Read())!.State);
    }

    [Fact]
    public async Task Several_sessions_are_told_apart_by_their_start_or_not_measured_at_all()
    {
        _vda.Sessions = [Session(2, Vda.Start.AddHours(-3), new HdxCounter("Latency - Last Recorded", 90)), Session(3, Vda.Start.AddSeconds(20), new HdxCounter("Latency - Last Recorded", 12))];
        Assert.Equal(12, (await Read())!.Sample!.RttMs);
        _clock.Add(TimeSpan.FromMinutes(1));
        _vda.Sessions = [Session(2, null), Session(3, Vda.Start)];
        Assert.Equal("ambiguous", (await Read())!.State);
        _clock.Add(TimeSpan.FromMinutes(1));
        _vda.Sessions = [Session(2, Vda.Start)];
        Assert.Equal("nocounters", (await Read())!.State);
    }

    [Fact]
    public async Task A_second_session_waits_for_a_free_slot_and_then_gives_up()
    {
        _vda.Hold = new TaskCompletionSource();
        var slow = Read();
        Assert.Equal("busy", (await Read("103"))!.State);   // two workers: one read at a time, the other worker stays free
        _vda.Hold.SetResult();
        Assert.Equal("ok", (await slow)!.State);
        Assert.Equal(1, _vda.Reads);
    }

    [Fact]
    public void The_measurement_needs_the_endpoint_and_can_be_switched_off()
    {
        Assert.True(_svc.Available(false));
        _options.Citrix.Processes.LiveMetrics = false;
        Assert.False(_svc.Available(true));
        _options.Citrix.Processes.LiveMetrics = true;
        _options.Citrix.Processes.Audience = "Helpdesk";
        Assert.False(_svc.Available(false));
        Assert.True(_svc.Available(true));
        _options.Citrix.Processes.Enabled = false;
        Assert.False(_svc.Available(true));
        _options.Citrix.Processes.LiveSeconds = 1;
        Assert.Equal(10, _svc.IntervalSeconds);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = Vda.Start.AddHours(1);
        public void Add(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Vda : ISessionProvider, IProcessProvider
    {
        public static readonly DateTimeOffset Start = new(2026, 1, 5, 8, 0, 0, TimeSpan.Zero);
        public int Reads;
        public bool Fail, LiveOnly;
        public TaskCompletionSource? Hold;
        public IReadOnlyList<HdxLive> Sessions = [Session(2, Start, new HdxCounter("Latency - Last Recorded", 29))];

        private static SessionInfo Info(string uid, SessionState state) => new(uid, "Desktop", "Desktop", "Group", "vda-01.demo.local", Start, null, state, null, null, null,
            new SessionQuality(null, null, null, null, Health.Unknown, Health.Unknown));

        public Task<SessionQueryResult> GetSessionsAsync(UserIdentity user, TimeSpan historyWindow, CancellationToken ct) =>
            Task.FromResult(new SessionQueryResult([Info("101", SessionState.Active), Info("102", SessionState.Disconnected), Info("103", SessionState.Active)], []));

        public async Task<BrokerHdx> GetHdxAsync(string userSid, string uid, CancellationToken ct, bool idsOnly = false, bool liveOnly = false)
        {
            Interlocked.Increment(ref Reads);
            LiveOnly = liveOnly;
            if (Hold is { } h) await h.Task;
            return Fail ? throw new InvalidOperationException("no endpoint") : new BrokerHdx("vda-01.demo.local", Sessions);
        }

        public Task<IReadOnlyList<string>> LogoffAsync(UserIdentity user, IReadOnlyCollection<string> uids, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProcessListResult> ListProcessesAsync(string userSid, string uid, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProfileInfo> GetProfileAsync(string userSid, string uid, int scanSeconds, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> EndProcessAsync(string userSid, string uid, int processId, bool force, CancellationToken ct) => throw new NotSupportedException();
    }
}
