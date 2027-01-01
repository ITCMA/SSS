using Sss.Web.Audit;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Sss.Web.Services;

public static class AdminSecurity
{
    internal static string ConfigurationAccess(string path, bool directory = false)
    {
        if (directory ? !Directory.Exists(path) : !File.Exists(path)) return "missing";
        if (!OperatingSystem.IsWindows()) return "unchecked";

        try
        {
            var sections = AccessControlSections.Access | AccessControlSections.Owner;
            FileSystemSecurity acl = directory ? new DirectoryInfo(path).GetAccessControl(sections) : new FileInfo(path).GetAccessControl(sections);
            using var identity = WindowsIdentity.GetCurrent();
            string[] trusted = ["S-1-5-18", "S-1-5-32-544", identity.User?.Value ?? ""];
            if (directory && !acl.AreAccessRulesProtected || acl.GetOwner(typeof(SecurityIdentifier)) is not { } owner ||
                !trusted.Contains(owner.Value)) return "review";
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !trusted.Contains(rule.IdentityReference.Value)) return "review";
            return "restricted";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return "unchecked"; }
    }

    public static object AuditIntegrity(JsonlStream stream, DateTimeOffset now)
    {
        // Bound synchronous audit I/O and expose counts rather than audit filenames or contents.
        const long maxBytes = 32 * 1024 * 1024;
        var checkedFiles = 0;
        var failed = 0;
        var skipped = 0;
        long remaining = maxBytes;
        for (var day = 0; day < 7; day++)
        {
            var file = new FileInfo(stream.PathFor(now.AddDays(-day)));
            try
            {
                if (!file.Exists) continue;
                if (file.Length > remaining || file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped++;
                    continue;
                }
                var length = file.Length;
                remaining -= length;
                var (lines, bad) = JsonlStream.Verify(file.FullName);
                file.Refresh();
                if (!file.Exists || file.Length != length)
                {
                    skipped++;
                    continue;
                }
                if (lines == 0) continue;
                checkedFiles++;
                if (bad != 0) failed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return new { checkedFiles, failed, skipped };
    }
}
