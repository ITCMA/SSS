namespace Sss.Web.Services;

/// <summary>Takes the names of people out of the evaluations when the configuration says so (Sss:Privacy). A person becomes "••• 1", "••• 2" and so on: rows of the same
/// person can still be told to belong together within one view, but not who it is. Without the account there is also no way from the row to the user.</summary>
public sealed class Mask
{
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    private string? Name(string? name) => string.IsNullOrEmpty(name) ? name : _names.TryGetValue(name, out var m) ? m : _names[name] = $"••• {_names.Count + 1}";

    public static InsightsView Of(InsightsView v)
    {
        var m = new Mask();
        return v with
        {
            Findings = v.Findings.Select(f => f.UserName is null ? f : f with { Subject = m.Name(f.UserName)!, UserName = null, UserSid = null }).ToList(),
            Disconnected = v.Disconnected?.Select(d => d with { User = m.Name(d.User)!, UserSid = "" }).ToList(),
        };
    }

    public static MoreView Of(MoreView v)
    {
        var m = new Mask();
        return v with { Overlaps = v.Overlaps?.Select(o => o with { Name = m.Name(o.Name)!, Sid = null }).ToList() };
    }

    public static RecordsView Of(RecordsView v)
    {
        var m = new Mask();
        return v with { Rows = v.Rows.Select(m.Row).ToList(), Summary = v.Summary.Select(s => s with { TopUser = m.Name(s.TopUser) }).ToList() };
    }

    public static MachineDetail Of(MachineDetail v)
    {
        var m = new Mask();
        return v with { Faults = v.Faults.Select(m.Row).ToList(), Failures = v.Failures.Select(m.Row).ToList() };
    }

    // the device and the further fields of a record can name the person as well (paths below C:\Users, account and client fields)
    private RecordRow Row(RecordRow r) => r with
    {
        User = Name(r.User), UserSid = null, Client = null,
        Items = r.Items.Where(i => !new[] { "user", "client", "account", "sid", "upn" }.Any(w => i.Key.Contains(w, StringComparison.OrdinalIgnoreCase)) && !i.Value.Contains(@"\Users\", StringComparison.OrdinalIgnoreCase)).ToList(),
    };

    public static TrendView Of(TrendView v)
    {
        var m = new Mask();
        return v with { People = v.People?.Select(p => p with { Name = m.Name(p.Name)!, Sid = "" }).ToList() };
    }

    public static MapView Of(MapView v)
    {
        var m = new Mask();
        return v with { Points = v.Points.Select(p => p with { User = m.Name(p.User)!, Sid = null, Device = null }).ToList() };
    }
}
