using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed record DownloadProgressInfo(
    string Stage,
    double Percent,
    long BytesReceived,
    long? TotalBytes,
    double SpeedBytesPerSecond);

public sealed class PackageDownloaderService
{
    private static readonly HttpClient Http = CreateReliableClient();

    private static HttpClient CreateReliableClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            },
            ConnectCallback = async (context, ct) =>
            {
                // Prefer IPv4 to avoid broken IPv6 routes / TLS resets on some ISPs
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, ct);
                if (addresses.Length == 0)
                    addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);

                var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(15),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ElevantTech-BlackBoard/0.1");
        return client;
    }

    public async Task<string> DownloadAndInstallAsync(
        CatalogPackage package,
        string packagesRoot,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(package.DownloadUrl))
            throw new InvalidOperationException("Package does not have a valid download URL.");

        Directory.CreateDirectory(packagesRoot);
        string installDir = Path.Combine(packagesRoot, package.Id, package.Version);
        string tempFile = Path.Combine(Path.GetTempPath(), $"bb_{package.Id}_{Guid.NewGuid():N}.{package.ArchiveType}");

        try
        {
            HttpResponseMessage? response = null;
            Exception? lastError = null;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new DownloadProgressInfo(
                    attempt == 1 ? "Connecting to server..." : $"Retrying connection ({attempt}/3)...",
                    0, 0, null, 0));

                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, package.DownloadUrl)
                    {
                        Version = HttpVersion.Version11,
                        VersionPolicy = HttpVersionPolicy.RequestVersionExact
                    };

                    response = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();
                    break;
                }
                catch (Exception ex) when (attempt < 3 && !ct.IsCancellationRequested)
                {
                    lastError = ex;
                    response?.Dispose();
                    response = null;
                    await Task.Delay(800 * attempt, ct);
                }
            }

            if (response is null)
                throw lastError ?? new HttpRequestException("Could not connect to download server.");

            using (response)
            {
                long? totalBytes = response.Content.Headers.ContentLength;
                await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long totalRead = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                while (true)
                {
                    int read = await contentStream.ReadAsync(buffer, ct);
                    if (read == 0) break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    totalRead += read;

                    if (sw.ElapsedMilliseconds - lastReportMs >= 80)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        double seconds = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                        double speed = totalRead / seconds;
                        double pct = totalBytes.HasValue && totalBytes.Value > 0
                            ? Math.Clamp((double)totalRead / totalBytes.Value * 85.0, 0, 85)
                            : 40;

                        progress.Report(new DownloadProgressInfo("Downloading package...", pct, totalRead, totalBytes, speed));
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            progress.Report(new DownloadProgressInfo("Extracting files...", 90, 0, null, 0));

            if (Directory.Exists(installDir))
                Directory.Delete(installDir, recursive: true);
            Directory.CreateDirectory(installDir);

            if (string.Equals(package.ArchiveType, "zip", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(tempFile, installDir, overwriteFiles: true), ct);
            }
            else
            {
                string targetExe = Path.Combine(installDir,
                    string.IsNullOrWhiteSpace(package.ExecutableRelativePath)
                        ? $"{package.Id}.exe"
                        : Path.GetFileName(package.ExecutableRelativePath));
                File.Copy(tempFile, targetExe, overwrite: true);
            }

            package.IsInstalled = true;
            package.InstalledDirectory = installDir;

            progress.Report(new DownloadProgressInfo("Installed successfully!", 100, 0, null, 0));
            return installDir;
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
            catch
            {
                // Ignore temp cleanup failure
            }
        }
    }
}
