using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

/// <summary>
/// Built-in lightweight HTTP/1.1 + full CGI/1.1 PHP router so local domains (.local)
/// and full PHP apps (WordPress, MyBB, Joomla, phpBB, OpenCart, Drupal, Adminer) work immediately
/// with POST forms, cookies, sessions, redirects, and clean PHP 8.4 deprecation handling.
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
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 30000;

            await using var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream);
            if (request is null) return;

            string rawHostHeader = request.Headers.TryGetValue("Host", out var h) ? h : string.Empty;
            string hostName = rawHostHeader;
            int colonIdx = hostName.IndexOf(':');
            if (colonIdx > 0) hostName = hostName[..colonIdx];

            var site = ResolveSite(hostName, port);
            if (site is null || !Directory.Exists(site.DocumentRoot))
            {
                await WriteHtmlResponseAsync(stream, 404, "Not Found",
                    $"<h2>BlackBoard — Site Not Found</h2><p>No local site configured for host <b>{WebUtility.HtmlEncode(hostName)}</b> on port {port}.</p>");
                return;
            }

            string pathPart = request.Target;
            string queryPart = string.Empty;
            int qIdx = request.Target.IndexOf('?');
            if (qIdx >= 0)
            {
                pathPart = request.Target[..qIdx];
                queryPart = request.Target[(qIdx + 1)..];
            }

            string decodedPath = Uri.UnescapeDataString(pathPart);
            string relativePath = decodedPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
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

            // Redirect bare directory URLs (e.g. /install -> /install/) so relative CSS/JS assets resolve properly
            if (Directory.Exists(filePath))
            {
                if (!pathPart.EndsWith('/'))
                {
                    string redirectTo = string.IsNullOrEmpty(queryPart) ? $"{pathPart}/" : $"{pathPart}/?{queryPart}";
                    await WriteRedirectAsync(stream, 301, "Moved Permanently", redirectTo);
                    return;
                }
                filePath = ResolveDefaultIndex(filePath);
            }

            if (!File.Exists(filePath))
            {
                // Front-controller fallback for WordPress / Laravel / CodeIgniter pretty permalinks
                string rootIndexPhp = Path.Combine(fullRoot, "index.php");
                if (File.Exists(rootIndexPhp) && string.IsNullOrEmpty(Path.GetExtension(filePath)))
                {
                    filePath = rootIndexPhp;
                }
                else
                {
                    await WriteHtmlResponseAsync(stream, 404, "Not Found",
                        $"<h2>404 — File Not Found</h2><p><code>{WebUtility.HtmlEncode(pathPart)}</code> was not found in <code>{WebUtility.HtmlEncode(fullRoot)}</code>.</p>");
                    return;
                }
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".php")
            {
                string scriptName = "/" + Path.GetRelativePath(fullRoot, filePath).Replace('\\', '/');
                await ServePhpFileAsync(stream, site, fullRoot, filePath, scriptName, request, hostName, port, queryPart);
                return;
            }

            byte[] fileBytes = await File.ReadAllBytesAsync(filePath);
            string mime = GetMimeType(ext);
            await WriteRawResponseAsync(stream, 200, "OK", mime, fileBytes);
        }
    }

    private sealed record ParsedHttpRequest(
        string Method,
        string Target,
        Dictionary<string, string> Headers,
        byte[] Body);

    private static async Task<ParsedHttpRequest?> ReadHttpRequestAsync(NetworkStream stream)
    {
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int headerEndIdx = -1;

        while (headerEndIdx < 0)
        {
            int read = await stream.ReadAsync(buf);
            if (read <= 0) return null;
            ms.Write(buf, 0, read);
            headerEndIdx = FindHeaderTerminator(ms.GetBuffer(), (int)ms.Length);
            if (ms.Length > 128 * 1024 && headerEndIdx < 0) return null;
        }

        byte[] raw = ms.GetBuffer();
        int totalRead = (int)ms.Length;
        string headerBlock = Encoding.ASCII.GetString(raw, 0, headerEndIdx);
        string[] lines = headerBlock.Split("\r\n");
        if (lines.Length == 0) return null;

        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;

        string method = requestLine[0];
        string target = requestLine[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string name = lines[i][..colon].Trim();
            string val = lines[i][(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var existing) ? $"{existing}, {val}" : val;
        }

        int bodyStart = headerEndIdx + 4;
        int contentLength = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out int len) && len > 0
            ? Math.Min(len, 64 * 1024 * 1024)
            : 0;

        byte[] body = [];
        if (contentLength > 0)
        {
            body = new byte[contentLength];
            int alreadyHave = Math.Min(contentLength, totalRead - bodyStart);
            if (alreadyHave > 0)
                Buffer.BlockCopy(raw, bodyStart, body, 0, alreadyHave);

            int received = alreadyHave;
            while (received < contentLength)
            {
                int r = await stream.ReadAsync(body.AsMemory(received, contentLength - received));
                if (r <= 0) break;
                received += r;
            }
        }

        return new ParsedHttpRequest(method, target, headers, body);
    }

    private static int FindHeaderTerminator(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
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

    private async Task ServePhpFileAsync(
        NetworkStream stream,
        LocalSite site,
        string documentRoot,
        string filePath,
        string scriptName,
        ParsedHttpRequest request,
        string hostName,
        int port,
        string query)
    {
        string? phpExe = FindInstalledPhpExe(site.Runtime);
        if (phpExe is not null)
        {
            try
            {
                // Numeric 8191 = E_ALL & ~E_DEPRECATED & ~E_USER_DEPRECATED (silences PHP 8.4 E_STRICT / nullable deprecations
                // in MyBB, WordPress plugins, phpBB, etc. while keeping real errors visible).
                var psi = new ProcessStartInfo
                {
                    FileName = phpExe,
                    Arguments = $"-d error_reporting=8191 -d display_startup_errors=Off \"{filePath}\"",
                    WorkingDirectory = Path.GetDirectoryName(filePath) ?? documentRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                psi.Environment["GATEWAY_INTERFACE"] = "CGI/1.1";
                psi.Environment["SERVER_PROTOCOL"] = "HTTP/1.1";
                psi.Environment["SERVER_SOFTWARE"] = "BlackBoard/1.0";
                psi.Environment["REQUEST_METHOD"] = request.Method;
                psi.Environment["REQUEST_URI"] = request.Target;
                psi.Environment["QUERY_STRING"] = query;
                psi.Environment["DOCUMENT_ROOT"] = documentRoot;
                psi.Environment["SCRIPT_FILENAME"] = filePath;
                psi.Environment["SCRIPT_NAME"] = scriptName;
                psi.Environment["PHP_SELF"] = scriptName;
                psi.Environment["SERVER_NAME"] = string.IsNullOrEmpty(hostName) ? site.Domain : hostName;
                psi.Environment["SERVER_PORT"] = port.ToString();
                psi.Environment["REMOTE_ADDR"] = "127.0.0.1";
                psi.Environment["REDIRECT_STATUS"] = "200";

                if (request.Headers.TryGetValue("Content-Type", out var ct))
                    psi.Environment["CONTENT_TYPE"] = ct;
                if (request.Body.Length > 0)
                    psi.Environment["CONTENT_LENGTH"] = request.Body.Length.ToString();

                foreach (var kv in request.Headers)
                {
                    string cgiKey = "HTTP_" + kv.Key.ToUpperInvariant().Replace('-', '_');
                    psi.Environment[cgiKey] = kv.Value;
                }

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    if (request.Body.Length > 0)
                    {
                        await proc.StandardInput.BaseStream.WriteAsync(request.Body);
                        await proc.StandardInput.BaseStream.FlushAsync();
                    }
                    proc.StandardInput.Close();

                    using var outMs = new MemoryStream();
                    var copyOut = proc.StandardOutput.BaseStream.CopyToAsync(outMs);
                    var errTask = proc.StandardError.ReadToEndAsync();
                    await Task.WhenAll(copyOut, errTask);
                    await proc.WaitForExitAsync();

                    byte[] rawOut = outMs.ToArray();
                    await WriteCgiResponseAsync(stream, rawOut);
                    return;
                }
            }
            catch
            {
                // Fall back to static render below
            }
        }

        // Graceful fallback if PHP hasn't been downloaded yet
        string raw = await File.ReadAllTextAsync(filePath);
        string rendered = Regex.Replace(raw, @"<\?php[\s\S]*?\?>", "(Install PHP in Server Catalog to execute PHP)");
        await WriteRawResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(rendered));
    }

    private static async Task WriteCgiResponseAsync(NetworkStream stream, byte[] rawCgiOutput)
    {
        int splitIdx = FindHeaderTerminator(rawCgiOutput, rawCgiOutput.Length);
        int sepLen = 4;

        if (splitIdx < 0)
        {
            // Some PHP CLI outputs use LF-only header separator
            for (int i = 0; i <= rawCgiOutput.Length - 2; i++)
            {
                if (rawCgiOutput[i] == '\n' && rawCgiOutput[i + 1] == '\n')
                {
                    splitIdx = i;
                    sepLen = 2;
                    break;
                }
            }
        }

        int statusCode = 200;
        string statusReason = "OK";
        var responseHeaders = new List<(string Name, string Value)>();
        bool hasContentType = false;
        byte[] body;

        if (splitIdx >= 0)
        {
            string headerText = Encoding.ASCII.GetString(rawCgiOutput, 0, splitIdx);
            body = new byte[rawCgiOutput.Length - (splitIdx + sepLen)];
            Buffer.BlockCopy(rawCgiOutput, splitIdx + sepLen, body, 0, body.Length);

            foreach (var rawLine in headerText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.TrimEnd('\r');
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string name = line[..colon].Trim();
                string value = line[(colon + 1)..].Trim();

                if (name.Equals("Status", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = value.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && int.TryParse(parts[0], out int parsedCode))
                    {
                        statusCode = parsedCode;
                        statusReason = parts.Length > 1 ? parts[1] : "OK";
                    }
                    continue;
                }

                if (name.Equals("Location", StringComparison.OrdinalIgnoreCase) && statusCode == 200)
                {
                    statusCode = 302;
                    statusReason = "Found";
                }

                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    hasContentType = true;

                responseHeaders.Add((name, value));
            }
        }
        else
        {
            body = rawCgiOutput;
        }

        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {statusReason}\r\n");
        if (!hasContentType)
            sb.Append("Content-Type: text/html; charset=utf-8\r\n");
        foreach (var (name, value) in responseHeaders)
            sb.Append($"{name}: {value}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append("X-Powered-By: BlackBoard-ElevantTech\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()));
        if (body.Length > 0)
            await stream.WriteAsync(body);
        await stream.FlushAsync();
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

    private static async Task WriteRedirectAsync(NetworkStream stream, int code, string reason, string location)
    {
        string header = $"HTTP/1.1 {code} {reason}\r\n" +
                        $"Location: {location}\r\n" +
                        "Content-Length: 0\r\n" +
                        "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
        await stream.FlushAsync();
    }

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
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        _ => "application/octet-stream"
    };
}
