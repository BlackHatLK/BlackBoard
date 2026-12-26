using System.Collections.Concurrent;
using System.Diagnostics;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class ServerProcessManager
{
    private readonly ConcurrentDictionary<string, Process> _running = new(StringComparer.OrdinalIgnoreCase);

    public int AutoStartRequiredServers(IEnumerable<CatalogPackage> packages, IEnumerable<LocalSite> sites)
    {
        var requiredDbs = sites
            .Select(s => s.Database.ToLowerInvariant())
            .Where(d => !string.IsNullOrWhiteSpace(d) && d != "none")
            .ToHashSet();

        int started = 0;
        foreach (var pkg in packages.Where(p => p.IsInstalled && p.IsBackgroundService))
        {
            bool neededBySite = requiredDbs.Any(db =>
                pkg.Id.Contains(db, StringComparison.OrdinalIgnoreCase) ||
                pkg.Name.Contains(db, StringComparison.OrdinalIgnoreCase));

            // Auto-start databases needed by sites and local mail servers automatically
            bool isMail = pkg.Category.Contains("Mail", StringComparison.OrdinalIgnoreCase);
            if ((neededBySite || isMail) && !IsRunning(pkg.Id, out _))
            {
                var (ok, _) = Start(pkg);
                if (ok) started++;
            }
        }

        return started;
    }

    public HashSet<int> GetManagedPids()
    {
        var pids = new HashSet<int>();
        foreach (var kv in _running)
        {
            try
            {
                if (!kv.Value.HasExited)
                    pids.Add(kv.Value.Id);
            }
            catch { }
        }
        return pids;
    }

    public bool IsRunning(string packageId, out int pid)
    {
        if (_running.TryGetValue(packageId, out var proc))
        {
            try
            {
                if (!proc.HasExited)
                {
                    pid = proc.Id;
                    return true;
                }
            }
            catch { }

            _running.TryRemove(packageId, out _);
        }

        pid = 0;
        return false;
    }

    public (bool Success, string Message) Start(CatalogPackage pkg)
    {
        if (IsRunning(pkg.Id, out int existingPid))
            return (true, $"{pkg.Name} is already running (PID {existingPid}).");

        if (string.IsNullOrWhiteSpace(pkg.ResolvedExecutablePath) || !File.Exists(pkg.ResolvedExecutablePath))
            return (false, $"Executable not found for {pkg.Name}. Try reinstalling it.");

        int port = pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : pkg.DefaultPort;
        string workDir = Path.GetDirectoryName(pkg.ResolvedExecutablePath) ?? pkg.InstalledDirectory;
        string args = BuildDefaultArguments(pkg.Id, port, pkg.ResolvedExecutablePath, pkg.InstalledDirectory);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pkg.ResolvedExecutablePath,
                Arguments = args,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = Process.Start(psi);
            if (proc is null)
                return (false, $"Failed to start {pkg.Name}.");

            proc.EnableRaisingEvents = true;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            _running[pkg.Id] = proc;
            pkg.IsRunning = true;
            pkg.RunningPid = proc.Id;

            string portNote = port > 0 ? $" on port {port}" : string.Empty;
            return (true, $"Started {pkg.Name}{portNote} (PID {proc.Id}).");
        }
        catch (Exception ex)
        {
            return (false, $"Could not start {pkg.Name}: {ex.Message}");
        }
    }

    public (bool Success, string Message) Stop(CatalogPackage pkg)
    {
        if (!_running.TryRemove(pkg.Id, out var proc))
        {
            pkg.IsRunning = false;
            pkg.RunningPid = 0;
            return (true, $"{pkg.Name} is already stopped.");
        }

        try
        {
            if (pkg.Id.Equals("nginx", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(pkg.ResolvedExecutablePath))
            {
                string workDir = Path.GetDirectoryName(pkg.ResolvedExecutablePath) ?? pkg.InstalledDirectory;
                using var stopProc = Process.Start(new ProcessStartInfo
                {
                    FileName = pkg.ResolvedExecutablePath,
                    Arguments = "-s stop",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                stopProc?.WaitForExit(2000);
            }

            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
            proc.Dispose();

            pkg.IsRunning = false;
            pkg.RunningPid = 0;
            return (true, $"Stopped {pkg.Name}.");
        }
        catch (Exception ex)
        {
            pkg.IsRunning = false;
            pkg.RunningPid = 0;
            return (false, $"Error stopping {pkg.Name}: {ex.Message}");
        }
    }

    public void StopAll()
    {
        foreach (var kv in _running.ToArray())
        {
            if (_running.TryRemove(kv.Key, out var proc))
            {
                try
                {
                    if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                    proc.Dispose();
                }
                catch { }
            }
        }
    }

    public string? FindConfigFile(CatalogPackage pkg)
    {
        if (string.IsNullOrWhiteSpace(pkg.InstalledDirectory) || !Directory.Exists(pkg.InstalledDirectory))
            return null;

        string[] candidates =
        [
            "nginx.conf",
            "php.ini",
            "php.ini-development",
            "my.ini",
            "redis.windows.conf",
            "Caddyfile",
            "httpd.conf"
        ];

        foreach (var name in candidates)
        {
            var match = Directory.EnumerateFiles(pkg.InstalledDirectory, name, SearchOption.AllDirectories).FirstOrDefault();
            if (match is not null) return match;
        }

        return null;
    }

    private static string BuildDefaultArguments(string id, int port, string exePath, string installedDir)
    {
        if (id.Equals("mariadb", StringComparison.OrdinalIgnoreCase))
        {
            string? dataDir = MariaDbService.EnsurePortableDataDirInitialized(exePath);
            string baseDir = Directory.GetParent(Path.GetDirectoryName(exePath) ?? installedDir)?.FullName ?? installedDir;
            string myIni = Path.Combine(baseDir, "my.ini");
            int p = port > 0 ? port : 3306;

            if (File.Exists(myIni))
                return $"--defaults-file=\"{myIni}\" --port={p} --console";

            return !string.IsNullOrEmpty(dataDir)
                ? $"--datadir=\"{dataDir}\" --port={p} --console"
                : $"--port={p} --console";
        }

        if (id.Equals("mailpit", StringComparison.OrdinalIgnoreCase))
        {
            var cfg = ServerConfigService.ReadMailpitConfig(installedDir, port > 0 ? port : 8025);
            string authFlag = cfg.SmtpAuthAcceptAny ? " --smtp-auth-accept-any --smtp-auth-allow-insecure" : string.Empty;
            return $"--listen {cfg.BindHost}:{cfg.WebPort} --smtp {cfg.BindHost}:{cfg.SmtpPort} --max {cfg.MaxMessages}{authFlag}";
        }

        return id.ToLowerInvariant() switch
        {
            "php-84" or "php-83" => $"-b 127.0.0.1:{(port > 0 ? port : 9000)}",
            _ => string.Empty
        };
    }
}
