using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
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
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    static PackageDownloaderService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ElevantTech-BlackBoard/0.1");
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
            progress.Report(new DownloadProgressInfo("Connecting to server...", 0, 0, null, 0));

            using var response = await Http.GetAsync(package.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using (var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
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
            progress.Report(new DownloadProgressInfo("Extracting files...", 90, 0, totalBytes, 0));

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

            progress.Report(new DownloadProgressInfo("Installed successfully!", 100, totalBytes ?? 0, totalBytes, 0));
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
