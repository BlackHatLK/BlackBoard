using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

/// <summary>
/// Built-in lightweight HTTP/1.1 + PHP router so local domains (.local) work immediately
/// without manual nginx.conf setup or Windows URLACL permissions.
/// </summary>
public sealed class LocalSiteHostService : IDisposable
{
    private readonly ConcurrentDictionary<int, (TcpListener Listener, CancellationTokenSource Cts)> _listeners = new();
    private volatile List<LocalSite> _sites = [];
    private string _packagesDirectory = string.Empty;

    public (bool Success, string Message) SyncAndStart(IEnumerable<LocalSite> sites, string packagesDirectory)
    {
        _packagesDirectory = packagesDirectory;
        var siteList = sites.ToList();
        _sites = siteList;

        var neededPorts = siteList
            .Select(s => s.Port > 0 ? s.Port : 80)
            .Distinct()
            .ToHashSet();

        // Stop listeners on ports no longer needed
        foreach (var existingPort in _listeners.Keys.ToList())
        {
            if (!neededPorts.Contains(existingPort))
                StopPort(existingPort);
        }

        var startedPorts = new List<int>();
        var failedPorts = new List<string>();

        foreach (int port in neededPorts)
        {
            if (_listeners.ContainsKey(port))
            {
                startedPorts.Add(port);
                continue;
            }

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                var cts = new CancellationTokenSource();
                _listeners[port] = (listener, cts);
                _ = Task.Run(() => AcceptLoopAsync(listener, port, cts.Token));
                startedPorts.Add(port);
            }
            catch (Exception ex)
            {
                failedPorts.Add($":{port} ({ex.Message})");
            }
        }

        if (failedPorts.Count > 0)
            return (startedPorts.Count > 0, $"Local router active on [{string.Join(", ", startedPorts)}]; busy/failed: {string.Join("; ", failedPorts)}");

        return (true, startedPorts.Count > 0
            ? $"Local site router active on port(s): {string.Join(", ", startedPorts)}."
            : "No local sites to route.");
    }

    public void StopAll()
    {
        foreach (var port in _listeners.Keys.ToList())
            StopPort(port);
    }

    public void Dispose() => StopAll();

    private void StopPort(int port)
    {
        if (_listeners.TryRemove(port, out var entry))
        {
            try { entry.Cts.Cancel(); } catch { }
            try { entry.Listener.Stop(); } catch { }
            entry.Cts.Dispose();
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, int port, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, port), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, int port)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 10000;

            await using var stream = client.GetStream();
            var headerBytes = new byte[8192];
            int read = await stream.ReadAsync(headerBytes);
            if (read <= 0) return;

            string requestText = Encoding.UTF8.GetString(headerBytes, 0, read);
            string[] lines = requestText.Split("\r\n");
            if (lines.Length == 0) return;

            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2) return;

            string method = requestLine[0];
            string rawTarget = requestLine[1];
            string hostHeader = string.Empty;

            foreach (var line in lines.Skip(1))
            {
                if (string.IsNullOrEmpty(line)) break;
                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                {
                    hostHeader = line[5..].Trim();
                    int colonIdx = hostHeader.IndexOf(':');
                    if (colonIdx > 0) hostHeader = hostHeader[..colonIdx];
                    break;
                }
            }

            var site = ResolveSite(hostHeader, port);
            if (site is null || !Directory.Exists(site.DocumentRoot))
            {
                await WriteHtmlResponseAsync(stream, 404, "Not Found",
                    $"<h2>BlackBoard — Site Not Found</h2><p>No local site configured for host <b>{WebUtility.HtmlEncode(hostHeader)}</b> on port {port}.</p>");
                return;
            }

            string pathPart = rawTarget;
            string queryPart = string.Empty;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                pathPart = rawTarget[..qIdx];
                queryPart = rawTarget[(qIdx + 1)..];
            }

            string relativePath = Uri.UnescapeDataString(pathPart).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullRoot = Path.GetFullPath(site.DocumentRoot);
            string filePath = string.IsNullOrEmpty(relativePath)
                ? ResolveDefaultIndex(fullRoot)
                : Path.GetFullPath(Path.Combine(fullRoot, relativePath));

            // Prevent directory traversal
            if (!filePath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                await WriteHtmlResponseAsync(stream, 403, "Forbidden", "<h2>403 Forbidden</h2>");
                return;
            }

            if (Directory.Exists(filePath))
                filePath = ResolveDefaultIndex(filePath);

            if (!File.Exists(filePath))
            {
                await WriteHtmlResponseAsync(stream, 404, "Not Found",
                    $"<h2>404 — File Not Found</h2><p><code>{WebUtility.HtmlEncode(pathPart)}</code> was not found in <code>{WebUtility.HtmlEncode(fullRoot)}</code>.</p>");
                return;
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".php")
            {
                await ServePhpFileAsync(stream, site, filePath, method, queryPart);
                return;
            }

            byte[] fileBytes = await File.ReadAllBytesAsync(filePath);
            string mime = GetMimeType(ext);
            await WriteRawResponseAsync(stream, 200, "OK", mime, fileBytes);
        }
    }

    private LocalSite? ResolveSite(string host, int port)
    {
        var list = _sites;
        var exact = list.FirstOrDefault(s =>
            s.Domain.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            (s.Port == port || (s.Port <= 0 && port == 80)));
        if (exact is not null) return exact;

        return list.FirstOrDefault(s => s.Port == port || (s.Port <= 0 && port == 80));
    }

    private static string ResolveDefaultIndex(string directory)
    {
        string php = Path.Combine(directory, "index.php");
        if (File.Exists(php)) return php;
        string html = Path.Combine(directory, "index.html");
        if (File.Exists(html)) return html;
        return php;
    }

    private async Task ServePhpFileAsync(NetworkStream stream, LocalSite site, string filePath, string method, string query)
    {
        string? phpExe = FindInstalledPhpExe(site.Runtime);
        if (phpExe is not null)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = phpExe,
                    Arguments = $"\"{filePath}\"",
                    WorkingDirectory = Path.GetDirectoryName(filePath) ?? site.DocumentRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.Environment["REQUEST_METHOD"] = method;
                psi.Environment["QUERY_STRING"] = query;
                psi.Environment["SCRIPT_FILENAME"] = filePath;
                psi.Environment["REDIRECT_STATUS"] = "200";

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string stdout = await proc.StandardOutput.ReadToEndAsync();
                    await proc.WaitForExitAsync();

                    // php-cgi outputs headers + blank line + body
                    int splitIdx = stdout.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    string body = splitIdx >= 0 ? stdout[(splitIdx + 4)..] : stdout;
                    await WriteRawResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(body));
                    return;
                }
            }
            catch
            {
                // Fall back to static render below
            }
        }

        // Graceful fallback if PHP hasn't been downloaded yet: render HTML cleanly with a helpful note
        string raw = await File.ReadAllTextAsync(filePath);
        string rendered = Regex.Replace(raw, @"<\?php[\s\S]*?\?>", "(Install PHP in Server Catalog to execute PHP)");
        await WriteRawResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(rendered));
    }

    private string? FindInstalledPhpExe(string preferredRuntime)
    {
        if (string.IsNullOrWhiteSpace(_packagesDirectory) || !Directory.Exists(_packagesDirectory))
            return null;

        string preferredId = preferredRuntime.Contains("8.3", StringComparison.OrdinalIgnoreCase) ? "php-83" : "php-84";
        string[] searchOrder = [preferredId, "php-84", "php-83", "php"];

        foreach (var id in searchOrder.Distinct())
        {
            string dir = Path.Combine(_packagesDirectory, id);
            if (!Directory.Exists(dir)) continue;

            var phpCgi = Directory.EnumerateFiles(dir, "php-cgi.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (phpCgi is not null) return phpCgi;

            var phpCli = Directory.EnumerateFiles(dir, "php.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (phpCli is not null) return phpCli;
        }

        return null;
    }

    private static Task WriteHtmlResponseAsync(NetworkStream stream, int code, string reason, string html)
        => WriteRawResponseAsync(stream, code, reason, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));

    private static async Task WriteRawResponseAsync(NetworkStream stream, int code, string reason, string contentType, byte[] body)
    {
        string header = $"HTTP/1.1 {code} {reason}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Connection: close\r\n" +
                        "X-Powered-By: BlackBoard-ElevantTech\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes);
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private static string GetMimeType(string ext) => ext switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" or ".mjs" => "application/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream"
    };
}
