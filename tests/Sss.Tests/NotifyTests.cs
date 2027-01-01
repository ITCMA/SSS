using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sss.Web;
using Sss.Web.Citrix;
using Sss.Web.Models;
using Sss.Web.Providers;
using Sss.Web.Services;

namespace Sss.Tests;

/// <summary>Alerts, their delivery, and problems reported by users.</summary>
public sealed class NotifyTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Confirm = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> None = [];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sss-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static AlertCondition Lost(string machine = "vda-01") => new("registration", machine, "crit", $"{machine} is not registered.");

    [Fact]
    public void A_condition_is_reported_once_and_only_after_it_has_lasted()
    {
        var a = AlertService.Next([], [Lost()], None, T0, Confirm);
        Assert.Empty(a.Fired);
        var b = AlertService.Next(a.States, [Lost()], None, T0.AddMinutes(4), Confirm);
        Assert.Empty(b.Fired);
        var c = AlertService.Next(b.States, [Lost()], None, T0.AddMinutes(6), Confirm);
        Assert.Single(c.Fired);
        Assert.Empty(AlertService.Next(c.States, [Lost()], None, T0.AddMinutes(8), Confirm).Fired);
    }

    [Fact]
    public void A_short_disturbance_is_never_reported()
    {
        var a = AlertService.Next([], [Lost()], None, T0, Confirm);
        var b = AlertService.Next(a.States, [], None, T0.AddMinutes(2), Confirm);
        Assert.Empty(b.States);
        Assert.Empty(b.Fired);
        Assert.Empty(b.Gone);
    }

    [Fact]
    public void The_end_is_reported_when_it_has_lasted_and_a_return_in_between_is_no_new_alert()
    {
        AlertState[] sent = [new(Lost(), T0, true)];
        var gone = AlertService.Next(sent, [], None, T0.AddMinutes(10), Confirm);
        Assert.Empty(gone.Gone);
        var back = AlertService.Next(gone.States, [Lost()], None, T0.AddMinutes(12), Confirm);
        Assert.Empty(back.Fired);
        Assert.Null(Assert.Single(back.States).GoneSince);
        var over = AlertService.Next(gone.States, [], None, T0.AddMinutes(16), Confirm);
        Assert.Single(over.Gone);
        Assert.Empty(over.States);
    }

    [Fact]
    public void What_could_not_be_checked_is_not_solved()
    {
        AlertState[] sent = [new(Lost(), T0, true)];
        var r = AlertService.Next(sent, [], new HashSet<string> { "registration" }, T0.AddHours(1), Confirm);
        Assert.Empty(r.Gone);
        Assert.Equal(sent, r.States);
    }

    [Fact]
    public void Logons_are_slow_compared_with_the_limit_and_with_what_is_usual()
    {
        static MonitorSession S(string group, int seconds) => new(Guid.NewGuid().ToString(), "vda", group, true, T0, null, seconds, null, null, null);
        var rows = new[] { ("slow", 60), ("always slow", 60), ("few", 200), ("fine", 20), ("very slow", 120) }.SelectMany(g => Enumerable.Repeat(0, g.Item1 == "few" ? 2 : 5).Select(_ => S(g.Item1, g.Item2))).ToList();
        GroupLogon[] usual = [new("slow", 50, 30, 30, 40), new("always slow", 50, 58, 58, 70), new("very slow", 50, 115, 115, 130)];

        var slow = AlertService.SlowGroups(rows, usual, new QualityThresholds { LogonWarnSeconds = 45, LogonCritSeconds = 90 }, 5);

        Assert.Equal(["slow", "very slow"], slow.Select(s => s.Group).Order());
    }

    // ---- delivery ------------------------------------------------------------------------------------

    private sealed class Hook(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        public List<(string Host, string Body)> Seen { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            lock (Seen)
            {
                Seen.Add((request.RequestUri!.Host, body));
                return new HttpResponseMessage(answers[Math.Min(Seen.Count, answers.Length) - 1]);
            }
        }
    }

    private static readonly Notice Sample = new("alerts", "crit", "Title [x](http://evil)", ["line *bold*"], [new("Machine", "vda_01")]);
    private static NotifyOptions To(params WebhookOptions[] hooks) => new() { Webhooks = hooks };
    private static Notifier Make(NotifyOptions o, Hook h) => new(o, NullLogger<Notifier>.Instance, h) { RetryAfter = TimeSpan.FromMilliseconds(1) };

    [Fact]
    public void Teams_gets_an_adaptive_card_in_which_text_stays_text()
    {
        using var d = JsonDocument.Parse(Notifier.Body("Teams", Sample));
        var a = d.RootElement.GetProperty("attachments")[0];
        Assert.Equal("message", d.RootElement.GetProperty("type").GetString());
        Assert.Equal("application/vnd.microsoft.card.adaptive", a.GetProperty("contentType").GetString());
        var body = a.GetProperty("content").GetProperty("body");
        Assert.Equal(@"Title \[x\](http://evil)", body[0].GetProperty("text").GetString());
        Assert.Equal(@"line \*bold\*", body[1].GetProperty("text").GetString());
        Assert.Equal("Machine", body[2].GetProperty("facts")[0].GetProperty("title").GetString());
    }

    [Fact]
    public void Other_chats_get_plain_text()
    {
        using var d = JsonDocument.Parse(Notifier.Body("Text", Sample));
        Assert.Equal("Title [x](http://evil)\nline *bold*\nMachine: vda_01", d.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_failed_delivery_is_repeated_and_then_counts_as_delivered()
    {
        var h = new Hook(HttpStatusCode.InternalServerError, HttpStatusCode.Accepted);
        var n = Make(To(new WebhookOptions { Name = "ops", Url = "https://chat.demo.local/hook/key" }), h);
        Assert.True(await n.SendAsync(Sample, default));
        Assert.Equal(2, h.Seen.Count);
        Assert.Null(n.States["webhook ops"]);
    }

    [Fact]
    public async Task A_destination_that_stays_down_is_named_without_its_secret()
    {
        var n = Make(To(new WebhookOptions { Url = "https://chat.demo.local/hook/secret-key" }), new Hook(HttpStatusCode.Forbidden));
        Assert.False(await n.SendAsync(Sample, default));
        var (name, error) = Assert.Single(n.States);
        Assert.Contains("403", error);
        Assert.DoesNotContain("secret-key", name + error);
    }

    [Fact]
    public async Task Topics_choose_the_destination()
    {
        var h = new Hook(HttpStatusCode.OK);
        var n = Make(To(new WebhookOptions { Url = "https://a.demo.local/x", Topics = ["Reports"] }, new WebhookOptions { Url = "https://b.demo.local/x", Topics = ["Alerts"] }), h);
        await n.SendAsync(Sample, default);
        Assert.Equal("b.demo.local", Assert.Single(h.Seen).Host);
        Assert.True(n.Has("reports"));
        Assert.False(Make(new NotifyOptions(), h).Has("alerts"));
    }

    // ---- problem reports -------------------------------------------------------------------------------

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly UserIdentity Me = new(MockSessionProvider.DemoSid, "DEMO\\me");
    private static readonly UserIdentity Helper = new("S-1-5-21-1-1-1-9", "DEMO\\helper");

    private (ReportService Service, SessionService Sessions, Clock Clock) Reports(ReportOptions? r = null)
    {
        var o = new SssOptions { Reports = r ?? new ReportOptions { Enabled = true } };
        var clock = new Clock();
        var audit = new AuditLog(Path.Combine(_dir, "audit"), TimeProvider.System);
        var sessions = new SessionService(new MockSessionProvider(TimeProvider.System, new QualityEvaluator(new QualityThresholds())), audit, TimeProvider.System);
        return (new ReportService(o, sessions, new Notifier(o.Notify, NullLogger<Notifier>.Instance), audit, clock, _dir, NullLogger<ReportService>.Instance), sessions, clock);
    }

    [Fact]
    public async Task A_report_carries_the_data_of_the_own_session_and_can_be_closed()
    {
        var (s, sessions, _) = Reports();
        var live = (await sessions.GetAsync(Me, TimeSpan.Zero, default)).Live[0];

        var r = await s.CreateAsync(Me, live.Uid, "slow", "slow\nsince today\u0007", "10.0.0.1", default);

        Assert.Equal("slow since today", r!.Text);
        Assert.Contains(r.Facts, f => f.Key == "Machine" && f.Value == live.Machine);
        Assert.True(s.Close(r.Id, Helper, null));
        Assert.Equal("DEMO\\helper", Assert.Single(s.List()).DoneBy);
        Assert.False(s.Close(new string('0', 32), Helper, null));
        Assert.False(s.Close("../../sss.config", Helper, null));
    }

    [Fact]
    public async Task A_report_never_contains_data_of_a_session_of_someone_else()
    {
        var (s, sessions, _) = Reports();
        var foreign = (await sessions.GetAsync(new UserIdentity(MockSessionProvider.OtherSid, "DEMO\\other"), TimeSpan.Zero, default)).Live[0];
        var r = await s.CreateAsync(Me, foreign.Uid, "app", null, null, default);
        Assert.Equal(["Note"], r!.Facts.Select(f => f.Key));
    }

    [Fact]
    public async Task Reports_are_limited_per_user_and_removed_after_the_retention_time()
    {
        var (s, _, clock) = Reports(new ReportOptions { Enabled = true, MaxPerUserPerDay = 2, RetentionDays = 14 });
        Assert.NotNull(await s.CreateAsync(Me, null, "other", "1", null, default));
        Assert.NotNull(await s.CreateAsync(Me, null, "other", "2", null, default));
        Assert.Null(await s.CreateAsync(Me, null, "other", "3", null, default));
        Assert.Equal(2, s.List().Count);
        clock.Now = clock.Now.AddDays(15);
        Assert.Empty(s.List());
        var onlyFile = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "reports")));
        Assert.Equal(".reports.lock", Path.GetFileName(onlyFile));
        Assert.Equal(0, new FileInfo(onlyFile).Length);
    }

    [Fact]
    public async Task Shared_directory_serializes_limits_and_close_across_workers()
    {
        var config = new ReportOptions { Enabled = true, MaxPerUserPerDay = 1 };
        var first = Reports(config).Service;
        var second = Reports(config).Service;
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            (i % 2 == 0 ? first : second).CreateAsync(Me, null, "app", null, null, default))));
        var id = Assert.Single(results.OfType<ProblemReport>()).Id;
        await Task.WhenAll(Task.Run(() => first.Close(id, Helper, null)), Task.Run(() => second.Close(id, Helper, null)));
        Assert.NotNull(Assert.Single(first.List()).DoneAt);
        var audit = Directory.GetFiles(Path.Combine(_dir, "audit"), "*.jsonl").SelectMany(File.ReadLines).Where(l => l.Contains("problem-report:done")).ToArray();
        Assert.Equal(2, audit.Length);
        Assert.Contains(audit, l => l.Contains("\"result\":\"intent\""));
        Assert.Contains(audit, l => l.Contains("\"result\":\"success\""));
    }

    [Fact]
    public async Task Cleanup_runs_with_reports_disabled_and_without_a_reader()
    {
        var config = new ReportOptions { Enabled = true, RetentionDays = 1 };
        var (s, _, clock) = Reports(config);
        await s.CreateAsync(Me, null, "app", null, null, default);
        config.Enabled = false;
        clock.Now = clock.Now.AddDays(2);
        var trend = new TrendService(new SssOptions(), null, null, _dir, clock, NullLogger<TrendService>.Instance);
        var worker = new RetentionService(s, trend, clock, NullLogger<RetentionService>.Instance);
        worker.Sweep();
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "reports"), "*.json"));
        Assert.All(worker.Checks, c => Assert.True(c.Ok));
    }

    [Fact]
    public async Task Pending_delivery_survives_restart_and_retries_only_the_failed_destination()
    {
        var (_, sessions, clock) = Reports();
        var o = new SssOptions { Reports = new() { Enabled = true }, Notify = To(new() { Url = "https://a.demo.local/x" }, new() { Url = "https://b.demo.local/x" }) };
        ReportService Worker(Hook h) => new(o, sessions, Make(o.Notify, h), new AuditLog(Path.Combine(_dir, "audit"), clock), clock, _dir, NullLogger<ReportService>.Instance);
        var initial = new Hook(HttpStatusCode.OK, HttpStatusCode.BadGateway);
        var first = Worker(initial);
        var r = await first.CreateAsync(Me, null, "slow", "test", null, default);
        Assert.Empty(initial.Seen);
        await first.DeliverAsync(default);
        Assert.Single(Assert.Single(first.List()).Pending!);
        Assert.True(first.Close(r!.Id, Helper, null));
        var after = new Hook(HttpStatusCode.OK);
        var restarted = Worker(after);
        await restarted.DeliverAsync(default);
        await restarted.DeliverAsync(default);
        var sent = Assert.Single(after.Seen);
        Assert.Equal("b.demo.local", sent.Host);
        Assert.Contains(r.Id[..8], sent.Body);
        var saved = Assert.Single(restarted.List());
        Assert.False(saved.Queued);
        Assert.Equal(Helper.Name, saved.DoneBy);
    }
    [Fact]
    public async Task Removed_and_cancelled_targets_leave_terminal_delivery_states()
    {
        var (_, sessions, clock) = Reports();
        var o = new SssOptions { Reports = new() { Enabled = true }, Notify = To(new WebhookOptions { Url = "https://old.demo.local/x" }) };
        var audit = new AuditLog(Path.Combine(_dir, "audit"), clock);
        ReportService Worker(Hook hook) => new(o, sessions, Make(o.Notify, hook), audit, clock, _dir, NullLogger<ReportService>.Instance);
        var hook = new Hook(HttpStatusCode.OK);
        var old = await Worker(hook).CreateAsync(Me, null, "slow", "", null, default);
        o.Notify = To();
        await Worker(hook).DeliverAsync(default);
        Assert.Equal(1, Assert.Single(Worker(hook).List()).DeliverySummary["removed"]);
        Assert.Empty(hook.Seen);
        o.Notify = To(new WebhookOptions { Url = "https://new.demo.local/x" });
        var next = await Worker(hook).CreateAsync(Me, null, "slow", "", null, default);
        Assert.True(Worker(hook).CancelDelivery(next!.Id, Helper, null));
        await Worker(hook).DeliverAsync(default);
        Assert.Equal(1, Worker(hook).List().Single(x => x.Id == next.Id).DeliverySummary["cancelled"]);
        Assert.False(Worker(hook).List().Single(x => x.Id == old!.Id).Queued);
        Assert.Empty(hook.Seen);
    }

    [Fact]
    public async Task Closing_a_report_is_blocked_if_local_audit_cannot_record_intent()
    {
        var (service, _, _) = Reports();
        var report = await service.CreateAsync(Me, null, "slow", "", null, default);
        var folder = Path.Combine(_dir, "audit");
        Directory.Move(folder, folder + ".old");
        File.WriteAllText(folder, "file instead of directory");
        Assert.Throws<EditFailure>(() => service.Close(report!.Id, Helper, null));
        Assert.Null(Assert.Single(service.List()).DoneAt);
    }

}
