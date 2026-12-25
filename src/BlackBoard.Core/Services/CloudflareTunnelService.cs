using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class CloudflareTunnelService : IDisposable
{
    private static readonly Regex TunnelUrlRegex = new(
        @"https://[a-zA-Z0-9\-]+\.trycloudflare\.com",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private Process? _process;

    public bool IsRunning => _process is not null && !_process.HasExited;
    public string ActivePublicUrl { get; private set; } = string.Empty;
    public string ActiveSiteDomain { get; private set; } = string.Empty;

    public event Action<string>? PublicUrlReady;
    public event Action<string>? StageChanged;
    public event Action<string>? LogReceived;
    public event Action? TunnelStopped;

    public string? FindCloudflaredExe(string packagesDirectory)
    {
        if (!string.IsNullOrWhiteSpace(packagesDirectory) && Directory.Exists(packagesDirectory))
        {
            string cfDir = Path.Combine(packagesDirectory, "cloudflared");
            if (Directory.Exists(cfDir))
            {
                var found = Directory.EnumerateFiles(cfDir, "cloudflared*.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found is not null) return found;
            }
        }

        // Also check system PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "cloudflared.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public (bool Success, string Message) StartTunnel(LocalSite site, string packagesDirectory)
    {
        Stop();

        string? exe = FindCloudflaredExe(packagesDirectory);
        if (exe is null)
            return (false, "Cloudflare Tunnel (cloudflared) is not installed yet. Click 'Install Cloudflare Tunnel' first.");

        int port = site.Port > 0 ? site.Port : 80;
        string targetUrl = $"http://127.0.0.1:{port}";
        string args = $"tunnel --url {targetUrl} --http-host-header {site.Domain} --no-autoupdate";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Failed to start cloudflared process.");

            _process = proc;
            ActivePublicUrl = string.Empty;
            ActiveSiteDomain = site.Domain;

            proc.EnableRaisingEvents = true;
            proc.OutputDataReceived += (_, e) => HandleOutputLine(e.Data);
            proc.ErrorDataReceived += (_, e) => HandleOutputLine(e.Data);
            proc.Exited += (_, _) =>
            {
                ActivePublicUrl = string.Empty;
                ActiveSiteDomain = string.Empty;
                TunnelStopped?.Invoke();
            };

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            return (true, $"Starting Cloudflare Tunnel for {site.Domain} ({targetUrl})...");
        }
        catch (Exception ex)
        {
            return (false, $"Could not start Cloudflare Tunnel: {ex.Message}");
        }
    }

    public void Stop()
    {
        var proc = _process;
        _process = null;
        ActivePublicUrl = string.Empty;
        ActiveSiteDomain = string.Empty;

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
                proc.Dispose();
            }
            catch { }
        }

        TunnelStopped?.Invoke();
    }

    public void Dispose() => Stop();

    private void HandleOutputLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        LogReceived?.Invoke(line);

        if (string.IsNullOrEmpty(ActivePublicUrl))
        {
            foreach (Match match in TunnelUrlRegex.Matches(line))
            {
                string candidate = match.Value;
                // Skip Cloudflare's internal API endpoint (which returns HTTP 405 Method Not Allowed)
                if (candidate.Equals("https://api.trycloudflare.com", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Equals("https://update.trycloudflare.com", StringComparison.OrdinalIgnoreCase))
                    continue;

                ActivePublicUrl = candidate;
                _ = WaitForDnsAndNotifyAsync(candidate);
                break;
            }
        }
    }

    private async Task WaitForDnsAndNotifyAsync(string url)
    {
        StageChanged?.Invoke("Tunnel created — waiting for Cloudflare DNS propagation...");

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            // Poll DNS for up to ~15 seconds until Cloudflare's new subdomain resolves
            for (int attempt = 0; attempt < 25; attempt++)
            {
                if (!IsRunning) return;
                try
                {
                    var addrs = await Dns.GetHostAddressesAsync(uri.Host);
                    if (addrs.Length > 0)
                    {
                        // Brief extra settle so edge TLS cert is ready
                        await Task.Delay(1200);
                        break;
                    }
                }
                catch
                {
                    await Task.Delay(600);
                }
            }
        }

        if (IsRunning)
            PublicUrlReady?.Invoke(url);
    }
}
