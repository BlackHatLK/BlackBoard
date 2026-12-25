using System.Diagnostics;
using System.Text;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class HostsFileService
{
    private const string BeginMarker = "# BEGIN BLACKBOARD MANAGED HOSTS";
    private const string EndMarker = "# END BLACKBOARD MANAGED HOSTS";
    private static readonly string HostsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        "drivers", "etc", "hosts");

    public bool AreDomainsMapped(IEnumerable<LocalSite> sites)
    {
        try
        {
            if (!File.Exists(HostsPath)) return false;
            string content = File.ReadAllText(HostsPath);
            return sites.All(s =>
                string.IsNullOrWhiteSpace(s.Domain) ||
                content.Contains(s.Domain, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) SyncHosts(IEnumerable<LocalSite> sites)
    {
        var domains = sites
            .Select(s => s.Domain.Trim().ToLowerInvariant())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct()
            .ToList();

        string existing = File.Exists(HostsPath) ? File.ReadAllText(HostsPath) : string.Empty;
        string updated = BuildUpdatedHostsContent(existing, domains);

        // 1. Try direct write first (works immediately if running as Administrator)
        try
        {
            File.WriteAllText(HostsPath, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            FlushDnsCache();
            return (true, $"Synced {domains.Count} local domain(s) to Windows hosts file.");
        }
        catch (UnauthorizedAccessException)
        {
            // 2. Elevate cleanly with a single UAC prompt to write the hosts file
            return WriteElevated(updated, domains.Count);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to update hosts file: {ex.Message}");
        }
    }

    private static (bool Success, string Message) WriteElevated(string updatedContent, int domainCount)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"bb_hosts_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempFile, updatedContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c copy /Y \"{tempFile}\" \"{HostsPath}\" >nul && ipconfig /flushdns >nul",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);

            if (proc is not null && proc.ExitCode == 0)
                return (true, $"Synced {domainCount} local domain(s) to Windows hosts file.");

            return (false, "Administrator permission was canceled — .local domains need Windows hosts access.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not elevate to update hosts file: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private static string BuildUpdatedHostsContent(string existing, List<string> domains)
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        var cleaned = new List<string>();
        bool insideBlock = false;

        foreach (var line in lines)
        {
            if (line.Trim().Equals(BeginMarker, StringComparison.Ordinal))
            {
                insideBlock = true;
                continue;
            }
            if (line.Trim().Equals(EndMarker, StringComparison.Ordinal))
            {
                insideBlock = false;
                continue;
            }
            if (!insideBlock)
                cleaned.Add(line);
        }

        // Trim trailing blank lines
        while (cleaned.Count > 0 && string.IsNullOrWhiteSpace(cleaned[^1]))
            cleaned.RemoveAt(cleaned.Count - 1);

        if (domains.Count > 0)
        {
            cleaned.Add(string.Empty);
            cleaned.Add(BeginMarker);
            foreach (var domain in domains)
            {
                cleaned.Add($"127.0.0.1 {domain}");
                cleaned.Add($"::1 {domain}");
            }
            cleaned.Add(EndMarker);
        }

        return string.Join(Environment.NewLine, cleaned) + Environment.NewLine;
    }

    private static void FlushDnsCache()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "ipconfig.exe",
                Arguments = "/flushdns",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(3000);
        }
        catch { }
    }
}
