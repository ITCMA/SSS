using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Sss.Web.Audit;

namespace Sss.Web.Services;

/// <summary>One message to the people in charge: a title, a few lines and facts. Topic is "alerts" or "reports".</summary>
public sealed record Notice(string Topic, string Severity, string Title, IReadOnlyList<string> Lines, IReadOnlyList<KeyValuePair<string, string>> Facts);

/// <summary>Sends messages to the configured webhooks (Teams, Slack, Mattermost ...) and by e-mail. A destination that does not answer never stops the others;
/// it is tried three times and then reported in the operations log and on the status page.</summary>
public sealed class Notifier(NotifyOptions options, ILogger<Notifier> log, HttpMessageHandler? handler = null)
{
    // no redirects: the address of a webhook is a secret and only for the configured host
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Dictionary<string, string?> _states = [];

    /// <summary>Pause before the second attempt, doubled before the third (shorter in tests).</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The destinations used so far and their last error (null = fine).</summary>
    public IReadOnlyDictionary<string, string?> States { get { lock (_states) return new Dictionary<string, string?>(_states); } }

    private IEnumerable<WebhookOptions> Webhooks(string topic) => options.Webhooks.Where(w => w.Url.Length > 0 && Wants(w.Topics, topic));
    private bool Mail(string topic) => options.Mail.Host.Length > 0 && options.Mail.To.Length > 0 && Wants(options.Mail.Topics, topic);
    private static bool Wants(string[] topics, string topic) => topics.Length == 0 || topics.Contains(topic, StringComparer.OrdinalIgnoreCase);

    public bool Has(string topic) => Webhooks(topic).Any() || Mail(topic);

    // Persist only opaque destination IDs. A replacement webhook or recipient must never inherit old reports.
    private sealed record Destination(string Id, string Name, Func<Task> Send);
    private IEnumerable<Destination> Destinations(Notice n, CancellationToken ct)
    {
        static string Id(string key) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        foreach (var w in Webhooks(n.Topic))
            yield return new(Id("webhook:" + w.Url), $"webhook {(w.Name.Length > 0 ? w.Name : HttpSink.PublicAddress(w.Url))}", () => PostAsync(w, n, ct));
        if (Mail(n.Topic))
            yield return new(Id($"mail:{options.Mail.Host}:{options.Mail.Port}:{JsonSerializer.Serialize(options.Mail.To)}"), $"mail {options.Mail.Host}", () => MailAsync(n, ct));
    }

    public string[] ReportTargets() => Destinations(new("reports", "", "", [], []), default).Select(d => d.Id).Distinct().ToArray();

    public async Task<IReadOnlyDictionary<string, string>> RetryReportsAsync(Notice n, string[] pending, CancellationToken ct)
    {
        var targets = Destinations(n, ct).DistinctBy(d => d.Id).ToDictionary(d => d.Id);
        var results = await Task.WhenAll(pending.Distinct().Select(async id => (id,
            Status: !targets.TryGetValue(id, out var target) ? "removed" :
                await TryAsync(target.Name, target.Send, ct) ? "delivered" : "failed")));
        return results.ToDictionary(x => x.id, x => x.Status);
    }

    /// <summary>True when at least one destination took the message.</summary>
    public async Task<bool> SendAsync(Notice n, CancellationToken ct) =>
        (await Task.WhenAll(Destinations(n, ct).Select(d => TryAsync(d.Name, d.Send, ct)))).Any(ok => ok);

    private async Task<bool> TryAsync(string name, Func<Task> send, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await send();
                lock (_states) _states[name] = null;
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or SmtpException or OperationCanceledException or InvalidOperationException or FormatException or UnauthorizedAccessException)
            {
                if (ct.IsCancellationRequested) throw;
                if (attempt < 3) { await Task.Delay(RetryAfter * attempt, ct); continue; }
                lock (_states) _states[name] = ex.Message;
                log.LogWarning("A message could not be delivered to {Destination}: {Error}", name, ex.Message);
                return false;
            }
        }
    }

    private async Task PostAsync(WebhookOptions w, Notice n, CancellationToken ct)
    {
        using var content = new StringContent(Body(w.Format, n), new UTF8Encoding(false), "application/json");
        using var resp = await _http.PostAsync(w.Url, content, ct);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"{HttpSink.PublicAddress(w.Url)} answered {(int)resp.StatusCode}.");
    }

    /// <summary>"Teams": the adaptive card a Teams workflow expects. "Text": {"text": "..."} for Slack, Mattermost and most others.</summary>
    public static string Body(string format, Notice n)
    {
        if (format.Equals("Text", StringComparison.OrdinalIgnoreCase)) return JsonSerializer.Serialize(new { text = Plain(n) });
        var body = new List<object> { new { type = "TextBlock", text = Escape(n.Title), weight = "Bolder", size = "Medium", wrap = true, color = n.Severity switch { "crit" => "Attention", "warn" => "Warning", "ok" => "Good", _ => "Default" } } };
        body.AddRange(n.Lines.Select(l => (object)new { type = "TextBlock", text = Escape(l), wrap = true, spacing = "Small" }));
        if (n.Facts.Count > 0) body.Add(new { type = "FactSet", facts = n.Facts.Select(f => new { title = f.Key, value = Escape(f.Value) }) });
        return JsonSerializer.Serialize(new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    contentUrl = (string?)null,
                    content = new Dictionary<string, object> { ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json", ["type"] = "AdaptiveCard", ["version"] = "1.4", ["body"] = body },
                },
            },
        });
    }

    // Cards understand Markdown: a text a user typed must not turn into a link or a heading.
    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            if (c is '[' or ']' or '*' or '_' or '#' or '`' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Plain(Notice n) => string.Join("\n", new[] { n.Title }.Concat(n.Lines).Concat(n.Facts.Select(f => $"{f.Key}: {f.Value}")));

    private async Task MailAsync(Notice n, CancellationToken ct)
    {
        var m = options.Mail;
        using var mail = new MailMessage { From = new MailAddress(m.From), Subject = OneLine(n.Title), Body = Plain(n), IsBodyHtml = false, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8 };
        foreach (var to in m.To) mail.To.Add(new MailAddress(to));
        using var smtp = new SmtpClient(m.Host, m.Port) { EnableSsl = m.StartTls };
        if (m.UserName.Length > 0) smtp.Credentials = new NetworkCredential(m.UserName, m.PasswordFile.Length > 0 ? (await File.ReadAllTextAsync(m.PasswordFile, ct)).Trim() : "");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));   // the Timeout property only counts for the synchronous call
        await smtp.SendMailAsync(mail, limit.Token);
    }

    private static string OneLine(string s) => new(s.Select(c => char.IsControl(c) ? ' ' : c).Take(200).ToArray());
}
