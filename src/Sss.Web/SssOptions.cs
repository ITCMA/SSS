namespace Sss.Web;

/// <summary>Bound from the "Sss" section of appsettings.json / sss.config.json.</summary>
public sealed class SssOptions
{
    /// <summary>"Citrix" for a real site, "Mock" for demo data (with a banner).</summary>
    public string Provider { get; set; } = "Mock";
    /// <summary>Automatic refresh interval of the web interface in seconds.</summary>
    public int RefreshSeconds { get; set; } = 30;

    /// <summary>Optional address of StoreFront; the UI then shows an "Open StoreFront" link (to start or reconnect sessions).</summary>
    public string StoreFrontUrl { get; set; } = "";
    /// <summary>Authentication mode (IIS Windows authentication, or a fixed demo user in development).</summary>
    public AuthOptions Auth { get; set; } = new();
    /// <summary>Audit trail: local files, retention and central destinations.</summary>
    public AuditOptions Audit { get; set; } = new();
    /// <summary>The anonymous health probe GET /healthz for load balancers.</summary>
    public HealthOptions Health { get; set; } = new();
    /// <summary>Shared key ring for several SSS servers.</summary>
    public DataProtectionOptions DataProtection { get; set; } = new();
    /// <summary>Request limits per user and minute.</summary>
    public RateLimitOptions RateLimit { get; set; } = new();
    /// <summary>Thresholds of the quality traffic lights.</summary>
    public QualityThresholds Quality { get; set; } = new();
    /// <summary>Connection to the Citrix site (used when Provider is Citrix).</summary>
    public global::Sss.Web.Citrix.CitrixOptions Citrix { get; set; } = new();
    /// <summary>Shadowing a session from the helpdesk (the "Remote support" button; needs the starter on the helpdesk PCs and the JEA endpoint).</summary>
    public ShadowOptions Shadow { get; set; } = new();
    /// <summary>The hint for parallel sessions of one user (they may write into the same profile).</summary>
    public OverlapOptions Overlap { get; set; } = new();
    /// <summary>Helpdesk behaviour: group, ticket requirement, limits.</summary>
    public HelpdeskOptions Helpdesk { get; set; } = new();
    /// <summary>AD groups for the helpdesk levels and the auditor and admin roles.</summary>
    public RolesOptions Roles { get; set; } = new();
    /// <summary>Server list for several SSS servers (shared folder).</summary>
    public InstancesOptions Instances { get; set; } = new();
    /// <summary>Prometheus metrics endpoint.</summary>
    public MetricsOptions Metrics { get; set; } = new();

    /// <summary>The Environment view (client versions, locations) and the outdated-client hint.</summary>
    public EnvironmentOptions Environment { get; set; } = new();

    /// <summary>Automatic messages when something goes wrong in the site.</summary>
    public AlertOptions Alerts { get; set; } = new();

    /// <summary>Destinations for alerts and problem reports (Teams, other webhooks, e-mail).</summary>
    public NotifyOptions Notify { get; set; } = new();

    /// <summary>Data protection: where user names appear in evaluations, and what is kept about single people.</summary>
    public PrivacyOptions Privacy { get; set; } = new();

    /// <summary>Daily figures for "Overall view and trend" in Insights.</summary>
    public TrendOptions Trend { get; set; } = new();

    /// <summary>"Report a problem" for users.</summary>
    public ReportOptions Reports { get; set; } = new();

    /// <summary>Allow the portal to edit only the protected managed configuration layer under DataDirectory.</summary>
    public bool ManagedConfigEditor { get; set; }

    /// <summary>Allow an administrator to compare the installed version with the latest stable GitHub release on request.</summary>
    public bool OnlineReleaseCheck { get; set; }

    /// <summary>Maximum number of protected configuration versions retained by the web editor (1–50).</summary>
    public int ConfigHistoryLimit { get; set; } = 10;

    /// <summary>Retention in days for protected configuration versions (1–365).</summary>
    public int ConfigBackupRetentionDays { get; set; } = 30;

    /// <summary>Folder for state SSS keeps between restarts (forwarding positions, controller cache, drain flag).
    /// Relative paths are based on the app directory; the app pool identity needs write access.</summary>
    public string DataDirectory { get; set; } = "data";
}

/// <summary>The Environment tab shows which Workspace app versions and platforms connect and from which of your locations. Many
/// on-premises sites report no location for a client, so locations are the networks you assign to a name (and, for the map, to a city).</summary>
public sealed class EnvironmentOptions
{
    /// <summary>Use the local geo/city.mmdb in the data folder for public client addresses when a city is missing. No external requests.</summary>
    public bool OfflineGeoIp { get; set; }

    /// <summary>Prefer a successful offline public IP estimate over the city reported by Citrix. Requires OfflineGeoIp.</summary>
    public bool PreferOfflineGeoIp { get; set; }

    /// <summary>Your sites or offices, each with the networks (CIDR or single address) its clients connect from.</summary>
    public LocationOptions[] Locations { get; set; } = [];

    /// <summary>Oldest acceptable Workspace app version per platform, for example {"Windows": "26.3.0", "Mac": "26.3.0"}; "*" applies to every other platform.
    /// Clients below it are counted as outdated in the Environment tab and their users get a hint. Empty = no check.</summary>
    public Dictionary<string, string> MinClientVersion { get; set; } = [];

    /// <summary>Show the user a hint in the session list when the own Workspace app is below the minimum version.</summary>
    public bool HintOutdatedClient { get; set; } = true;

    /// <summary>How many days back the helpdesk may see from where devices and users connected (map periods and the last places of a user), 0 to 30.
    /// 0 = only live sessions. This shows where people were: agree on it with your data protection officer and, where there is one, the works council.</summary>
    public int LocationHistoryDays { get; set; } = 30;
}

public sealed class LocationOptions
{
    /// <summary>Optional site latitude in decimal degrees, together with Longitude.</summary>
    public double? Latitude { get; set; }

    /// <summary>Optional site longitude in decimal degrees, together with Latitude.</summary>
    public double? Longitude { get; set; }

    /// <summary>Name shown in the Environment tab, for example the office or data center.</summary>
    public string Name { get; set; } = "";

    /// <summary>Networks of this location, for example 10.20.0.0/16. The most specific match wins.</summary>
    public string[] Networks { get; set; } = [];

    /// <summary>Country for the world map, in English or as a two-letter code (for example "Germany" or "DE"). Needed when Citrix reports no location. Empty = not on the map.</summary>
    public string Country { get; set; } = "";

    /// <summary>City for the world map, for example "Berlin". Empty or unknown = the middle of the country.</summary>
    public string City { get; set; } = "";

    /// <summary>What this network is: Office, Home, Vpn or Other. Shown with the last places of a user. Empty = SSS names the place used on most days "usual".</summary>
    public string Kind { get; set; } = "";
}

/// <summary>Watches the site in the background and reports problems, and that they are over, to the destinations in "Notify". Off by default.</summary>
public sealed class AlertOptions
{
    /// <summary>Check the site regularly and report problems.</summary>
    public bool Enabled { get; set; }

    /// <summary>Seconds between two checks (60 to 3600).</summary>
    public int CheckSeconds { get; set; } = 120;

    /// <summary>A problem is reported when it has lasted this many minutes, and as solved when it has been gone as long. 0 = at once.</summary>
    public int ConfirmMinutes { get; set; } = 5;

    /// <summary>What is reported: Registration (a machine is switched on but not registered), Logon (slow logons in a delivery group), Load (a machine is overloaded),
    /// Failures (many connection failures) and Citrix (Broker or Monitor does not answer). Empty = everything.</summary>
    public string[] Kinds { get; set; } = [];

    /// <summary>Slow logons are reported only when a delivery group had at least this many logons in the last hour.</summary>
    public int MinLogons { get; set; } = 5;

    /// <summary>Connection failures within one hour from which they are reported. 0 = never.</summary>
    public int FailuresPerHour { get; set; } = 10;
}

/// <summary>Where alerts and problem reports are sent. Without a destination they only appear in SSS and in the log.</summary>
public sealed class NotifyOptions
{
    /// <summary>Language of the messages: en or de.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Chat destinations such as a Teams channel.</summary>
    public WebhookOptions[] Webhooks { get; set; } = [];

    /// <summary>E-mail through your own mail server.</summary>
    public MailOptions Mail { get; set; } = new();
}

public sealed class WebhookOptions
{
    /// <summary>Name shown on the status page and in the log.</summary>
    public string Name { get; set; } = "";

    /// <summary>Address of the webhook (https). It is a secret: whoever knows it can post there. Best kept in sss.local.json.</summary>
    public string Url { get; set; } = "";

    /// <summary>Teams (adaptive card for a Teams workflow) or Text ({"text": "..."} for Slack, Mattermost and others).</summary>
    public string Format { get; set; } = "Teams";

    /// <summary>What is sent here: Alerts, Reports. Empty = both.</summary>
    public string[] Topics { get; set; } = [];
}

public sealed class MailOptions
{
    /// <summary>Mail server (SMTP). Empty = no e-mail.</summary>
    public string Host { get; set; } = "";

    /// <summary>Port of the mail server, usually 25 or 587.</summary>
    public int Port { get; set; } = 25;

    /// <summary>Encrypt the connection with STARTTLS. The server certificate must be valid. Port 465 (TLS from the first byte) is not supported.</summary>
    public bool StartTls { get; set; } = true;

    /// <summary>Sender address.</summary>
    public string From { get; set; } = "";

    /// <summary>Recipients.</summary>
    public string[] To { get; set; } = [];

    /// <summary>User name when the mail server asks for a login. Empty = without a login.</summary>
    public string UserName { get; set; } = "";

    /// <summary>File with the password (only readable for the app pool identity).</summary>
    public string PasswordFile { get; set; } = "";

    /// <summary>What is sent by e-mail: Alerts, Reports. Empty = both.</summary>
    public string[] Topics { get; set; } = [];
}

/// <summary>Data protection in the evaluations for the helpdesk. By default everything is shown; every option makes it stricter. The session list, the helpdesk search and
/// the audit trail always work with names. How far back places go is set in Sss:Environment:LocationHistoryDays.</summary>
public sealed class PrivacyOptions
{
    /// <summary>User names in Insights (findings, crashes, failures, disconnected and parallel sessions, machine page, trend). Off = "••• 1" instead of the name.</summary>
    public bool UserNamesInInsights { get; set; } = true;

    /// <summary>User and device names on the map. Off = "••• 1" instead of the name.</summary>
    public bool UserNamesOnMap { get; set; } = true;

    /// <summary>Keep daily figures per user and show in the trend who has problems again and again. Off = nothing is kept about users, and what was kept is deleted.</summary>
    public bool UserNamesInTrend { get; set; } = true;

    /// <summary>The daily figures of users are deleted after this many days (7 to 400).</summary>
    public int TrendUserDays { get; set; } = 90;

    /// <summary>The trend lists a machine or delivery group on its own only when at least this many people used it on a day (1 to 100). 1 = all. With 3 a personal PC
    /// does not show when its owner worked.</summary>
    public int TrendMinPeople { get; set; } = 1;
}

/// <summary>"Overall view and trend" in Insights. SSS keeps a few numbers per day, because the Citrix Monitor deletes its data after a while.
/// What is kept about single people is set in Sss:Privacy.</summary>
public sealed class TrendOptions
{
    /// <summary>Collect the daily figures and show the overall view.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The daily figures are deleted after this many days (30 to 1100).</summary>
    public int RetentionDays { get; set; } = 400;

    /// <summary>The trend calls for attention from this many connection failures per 100 logons (0.5 to 100, 0 = no limit). Counted are failures after which the user did not get in within 15 minutes.</summary>
    public double FailuresWarn { get; set; } = 5;
}

/// <summary>"Report a problem" in the session list of every user. The helpdesk sees the reports with the diagnosis data of the session. Off by default.</summary>
public sealed class ReportOptions
{
    /// <summary>Show the button "Report a problem" to users.</summary>
    public bool Enabled { get; set; }

    /// <summary>Folder for the reports. Empty = the folder "reports" in the data folder. Several servers need a shared folder.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Reports are deleted after this many days (1 to 365).</summary>
    public int RetentionDays { get; set; } = 14;

    /// <summary>How many problems one user can report within 24 hours.</summary>
    public int MaxPerUserPerDay { get; set; } = 10;
}

/// <summary>GET /metrics in the Prometheus text format (counters and states, no personal data). IIS must allow anonymous access
/// to that path (scripts/install.ps1 -MetricsEndpoint); the addresses below are the protection.</summary>
public sealed class MetricsOptions
{
    /// <summary>Serve GET /metrics (Prometheus text format, no personal data).</summary>
    public bool Enabled { get; set; }

    /// <summary>Addresses or networks (for example 10.0.5.0/24) that may read the metrics. Empty = only the server itself.</summary>
    public string[] AllowedIps { get; set; } = [];
}

/// <summary>The SSS servers know each other through a shared folder: every server writes a small status file there and reads the
/// others, so the list of servers, differences in version or configuration and silent servers become visible.</summary>
public sealed class InstancesOptions
{
    /// <summary>Shared folder (for example \\fs01\sss-state) that every SSS server can write. Empty = single server, feature off.</summary>
    public string Directory { get; set; } = "";

    /// <summary>The names of all SSS servers (computer names). A listed server that does not report is shown as missing, a reporting
    /// server that is not listed as unexpected. Empty = no completeness check, the servers that report are the list.</summary>
    public string[] Expected { get; set; } = [];

    /// <summary>How often this server reports to the shared folder, in seconds.</summary>
    public int HeartbeatSeconds { get; set; } = 60;

    /// <summary>A server that has not reported for this long counts as not running.</summary>
    public int StaleSeconds { get; set; } = 180;
}

/// <summary>AD groups for the roles beyond the normal user. A member of a higher level has the lower levels too.
/// Auditor and Admin are separate: a helpdesk member sees neither the audit trail nor the system pages unless granted.</summary>
public sealed class RolesOptions
{
    /// <summary>Looks at users, sessions and the expert view; changes nothing.</summary>
    public string Level1Group { get; set; } = "";

    /// <summary>Level 1 plus: log off sessions and send messages.</summary>
    public string Level2Group { get; set; } = "";

    /// <summary>Level 2 plus: processes and profile of other users, end processes.</summary>
    public string Level3Group { get; set; } = "";

    /// <summary>Reads the audit trail and its evaluation. Not part of any helpdesk level.</summary>
    public string AuditorGroup { get; set; } = "";

    /// <summary>Status, controllers and the list of SSS servers. Empty = every helpdesk member (as before roles existed).</summary>
    public string AdminGroup { get; set; } = "";
}

public sealed class AuthOptions
{
    /// <summary>"Iis" = Windows authentication of IIS (production). "Dev" = fixed demo user,
    /// only accepted when ASPNETCORE_ENVIRONMENT=Development.</summary>
    public string Mode { get; set; } = "Iis";
    /// <summary>Development mode only: name of the fixed demo user.</summary>
    public string DevUserName { get; set; } = "DEMO\\demo.user";
    /// <summary>Development mode only: SID of the fixed demo user.</summary>
    public string DevUserSid { get; set; } = "S-1-5-21-1000-1000-1000-1001";

    /// <summary>Dev mode only: treat the demo user as a member of the helpdesk group.</summary>
    public bool DevIsHelpdesk { get; set; }

    /// <summary>Dev mode only: roles of the demo user, a list of L1, L2, L3, Auditor, Admin.</summary>
    public string DevRoles { get; set; } = "";
}

public sealed class AuditOptions
{
    /// <summary>Directory for audit-YYYYMMDD.jsonl files; relative paths are based on the app directory.</summary>
    public string Directory { get; set; } = "logs";

    /// <summary>Name the files audit-YYYYMMDD-SERVER.jsonl so several servers can write into one shared folder.</summary>
    public bool PerServerFiles { get; set; }

    /// <summary>Delete local audit and ops files older than this many days once every sink has passed them. 0 = keep.</summary>
    public int RetentionDays { get; set; }

    /// <summary>Operational messages (warnings and errors of SSS itself) go into a second stream "ops" next to the audit trail.</summary>
    public bool OpsStream { get; set; } = true;

    /// <summary>Central destinations. The local file is always written first; every sink gets a copy and catches up after an outage.</summary>
    public AuditSinks Sinks { get; set; } = new();
}

public sealed class AuditSinks
{
    /// <summary>Destinations that copy the events to a shared folder.</summary>
    public UncSinkOptions[] Unc { get; set; } = [];
    /// <summary>Syslog destinations (RFC 5424, JSON or CEF).</summary>
    public SyslogSinkOptions[] Syslog { get; set; } = [];
    /// <summary>HTTP(S) destinations (SIEM, log platforms, chat webhooks).</summary>
    public HttpSinkOptions[] Http { get; set; } = [];
    /// <summary>SNMP v2c trap destinations.</summary>
    public SnmpSinkOptions[] Snmp { get; set; } = [];
}

/// <summary>Settings every sink shares.</summary>
public abstract class SinkOptionsBase
{
    /// <summary>Set to false to switch this destination off without removing it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Name in the status page and for the position file; defaults to the sink type and number.</summary>
    public string Name { get; set; } = "";

    /// <summary>"audit", "ops" or both. Not set or empty = both.</summary>
    public string[] Streams { get; set; } = [];   // no default entries: the configuration binder would append to them

    /// <summary>The streams this destination receives.</summary>
    public IReadOnlyList<string> ActiveStreams() => Streams.Length > 0 ? Streams : ["audit", "ops"];

    /// <summary>Only events whose action starts with one of these (for example "helpdesk", "alert:"). Empty = all.</summary>
    public string[] Include { get; set; } = [];

    /// <summary>Only failures, rejections, alerts and operational problems (for a notification channel).</summary>
    public bool OnlyProblems { get; set; }

    /// <summary>Maximum number of events sent in one batch.</summary>
    public int BatchSize { get; set; } = 200;
}

/// <summary>Copies the events into a (shared) folder, one file per day and server, for example \\fs01\sss-audit.</summary>
public sealed class UncSinkOptions : SinkOptionsBase
{
    /// <summary>Shared folder (UNC path) the events are copied to: one file per day, server and stream.</summary>
    public string Path { get; set; } = "";
}

/// <summary>Syslog (RFC 5424) over UDP, TCP or TLS. Format "Json" sends the event as JSON, "Cef" as Common Event Format.</summary>
public sealed class SyslogSinkOptions : SinkOptionsBase
{
    /// <summary>Syslog server name or address.</summary>
    public string Host { get; set; } = "";
    /// <summary>Port; 0 = the default of the protocol (514, or 6514 for TLS).</summary>
    public int Port { get; set; }
    /// <summary>Udp, Tcp or Tls.</summary>
    public string Protocol { get; set; } = "Udp";
    /// <summary>Json (the record as it is) or Cef (Common Event Format).</summary>
    public string Format { get; set; } = "Json";
    /// <summary>Syslog facility number (13 = log audit).</summary>
    public int Facility { get; set; } = 13;
    /// <summary>Application name in the syslog header.</summary>
    public string AppName { get; set; } = "sss";

    /// <summary>TCP/TLS framing: "Newline" (default of most collectors) or "OctetCount" (RFC 6587).</summary>
    public string Framing { get; set; } = "Newline";
}

/// <summary>HTTP(S) POST of JSON. Format: "Ndjson" (one JSON object per line), "JsonArray", "SplunkHec", "ElasticBulk" or "Text"
/// (one short sentence per event as {"text": ...}, for chat webhooks such as Teams, Slack or Mattermost).</summary>
public sealed class HttpSinkOptions : SinkOptionsBase
{
    /// <summary>Address that receives the events by POST; must be https:// unless AllowHttp is set.</summary>
    public string Url { get; set; } = "";
    /// <summary>Ndjson, JsonArray, SplunkHec, ElasticBulk or Text (short sentences for chat webhooks).</summary>
    public string Format { get; set; } = "Ndjson";

    /// <summary>Elasticsearch/OpenSearch index for the bulk format.</summary>
    public string Index { get; set; } = "sss-audit";

    /// <summary>Extra headers without secrets.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>File whose content is the complete Authorization header value (for example "Splunk 1234-..." or "Bearer ..."),
    /// read for every request so the secret never sits in the configuration and can be rotated.</summary>
    public string AuthorizationFile { get; set; } = "";

    /// <summary>Time limit of one request in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>Allow plain http:// (otherwise the address must be https://).</summary>
    public bool AllowHttp { get; set; }
}

/// <summary>SNMP v2c trap per event (UDP). The community is sent in clear text: use it inside the management network only.</summary>
public sealed class SnmpSinkOptions : SinkOptionsBase
{
    /// <summary>Trap receiver name or address.</summary>
    public string Host { get; set; } = "";
    /// <summary>UDP port of the trap receiver.</summary>
    public int Port { get; set; } = 162;
    /// <summary>SNMP community string (sent in clear text: management network only).</summary>
    public string Community { get; set; } = "";

    /// <summary>Your own enterprise OID, for example 1.3.6.1.4.1.NNNNN.1 (no default: pick the number your organisation owns).</summary>
    public string EnterpriseOid { get; set; } = "";

    public SnmpSinkOptions() => OnlyProblems = true;
}

public sealed class HealthOptions
{
    /// <summary>Serves GET /healthz (no details, 200 or 503) for load balancers. IIS must allow anonymous access to that
    /// path; scripts/install.ps1 -HealthEndpoint does that.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class DataProtectionOptions
{
    /// <summary>Shared folder for the key ring when SSS runs on several servers (CSRF tokens then work on every server).
    /// Empty = keys stay on this server (single server, or a load balancer with sticky sessions).</summary>
    public string KeyDirectory { get; set; } = "";

    /// <summary>Optional: encrypt the keys for this account or group SID (DPAPI-NG), e.g. the SID of the gMSA. Windows only.</summary>
    public string ProtectToSid { get; set; } = "";
}

public sealed class RateLimitOptions
{
    /// <summary>Log-off and end-process requests per user and minute.</summary>
    public int LogoffRequestsPerMinute { get; set; } = 10;

    /// <summary>Listing sessions and CSV export; each call queries Citrix, so it is limited as well.</summary>
    public int ReadRequestsPerMinute { get; set; } = 120;

    /// <summary>All helpdesk calls (search, overview, view, log-off) per helpdesk user.</summary>
    public int HelpdeskRequestsPerMinute { get; set; } = 60;
}

public sealed class QualityThresholds
{
    /// <summary>ICA round-trip time in ms from which the light is yellow.</summary>
    public int RttWarnMs { get; set; } = 80;
    /// <summary>ICA round-trip time in ms from which the light is red.</summary>
    public int RttCritMs { get; set; } = 150;
    /// <summary>Available bandwidth in kbit/s at or below which the light is yellow.</summary>
    public int BandwidthWarnKbps { get; set; } = 1500;
    /// <summary>Available bandwidth in kbit/s at or below which the light is red.</summary>
    public int BandwidthCritKbps { get; set; } = 400;
    /// <summary>Logon duration in seconds from which the light is yellow.</summary>
    public int LogonWarnSeconds { get; set; } = 45;
    /// <summary>Logon duration in seconds from which the light is red.</summary>
    public int LogonCritSeconds { get; set; } = 90;
    /// <summary>Server load index from which the light is yellow.</summary>
    public int LoadWarn { get; set; } = 7000;
    /// <summary>Server load index from which the light is red.</summary>
    public int LoadCrit { get; set; } = 9000;
}

/// <summary>Remote support by Windows session shadowing (mstsc /shadow). SSS checks rights, reason and ownership and audits the request; the
/// starter script on the helpdesk PC (scripts/Register-SssShadow.ps1) runs mstsc. Windows decides who may shadow and asks the user.</summary>
public sealed class ShadowOptions
{
    /// <summary>The "Remote support" button; on by default. It appears only when <c>Sss:Citrix:Processes:Enabled</c> is on as well, because the session id is read on the VDA.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Helpdesk level 1 may use it.</summary>
    public bool AllowLevel1 { get; set; } = true;

    /// <summary>Helpdesk level 2 may use it.</summary>
    public bool AllowLevel2 { get; set; } = true;

    /// <summary>Helpdesk level 3 may use it.</summary>
    public bool AllowLevel3 { get; set; } = true;

    /// <summary>true = the helpdesk may take over mouse and keyboard (the user is asked first); false = view only.</summary>
    public bool Control { get; set; } = true;
}

public sealed class HelpdeskOptions
{
    /// <summary>AD group whose members have all helpdesk rights (level 3), e.g. CORP\SSS-Helpdesk. Kept for existing
    /// installations; <c>Sss:Roles</c> allows finer levels. Empty = not used. Resolved to a SID at startup.</summary>
    public string Group { get; set; } = "";

    /// <summary>Require a ticket number or reason for every helpdesk action that changes something or reads processes or
    /// profiles (log-off, message, end process, close report). Free text; the content is not checked, it is written to the audit log. Off by default: the field stays
    /// available and is logged when filled in.</summary>
    public bool ReasonRequired { get; set; }

    /// <summary>A helpdesk request that logs off this many sessions or more is reported as an alert event (audit sinks can notify).</summary>
    public int BulkAlertThreshold { get; set; } = 5;

    /// <summary>Upper limit for the farm-wide session overview.</summary>
    public int MaxSessions { get; set; } = 1000;

    /// <summary>Title of messages the helpdesk sends to a session.</summary>
    public string MessageTitle { get; set; } = "IT Helpdesk";
}

/// <summary>Parallel sessions of one user. Two sessions that overlap in time may write into the same profile (for example the Outlook cache with
/// FSLogix), so SSS tells the user and the helpdesk. Detection uses only the session times, the delivery group and the machine that the Monitor
/// delivers anyway; it never asks a VDA.</summary>
public sealed class OverlapOptions
{
    /// <summary>The hint in the user's and the helpdesk's view and the list in Insights; on by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How many days back sessions are compared (1 to 30).</summary>
    public int Days { get; set; } = 7;

    /// <summary>Overlaps shorter than this many minutes are ignored; 0 (default) shows every overlap.</summary>
    public int MinMinutes { get; set; }

    /// <summary>true = only sessions of the same delivery group count (the same group is a good sign for the same profile); false (default) shows the others too, worded as a note.</summary>
    public bool SameDeliveryGroupOnly { get; set; }

    /// <summary>Delivery groups in which parallel use is harmless (for example a group without profile management). Overlaps with one of them are ignored.</summary>
    public List<string> IgnoreDeliveryGroups { get; set; } = [];
}
