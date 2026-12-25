using System.Net.Http;
using System.Text.Json;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class PackageCatalogService
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AllowAutoRedirect = true
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestVersion = System.Net.HttpVersion.Version11,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
    };

    static PackageCatalogService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ElevantTech-BlackBoard/0.1");
    }

    public async Task<(CatalogManifest Manifest, bool FromRemote, string SourceMessage)> LoadCatalogAsync(
        string catalogUrl,
        string packagesDirectory,
        CancellationToken ct = default)
    {
        CatalogManifest? manifest = null;

        if (!string.IsNullOrWhiteSpace(catalogUrl) &&
            (catalogUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             catalogUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                string json = await Http.GetStringAsync(catalogUrl, ct);
                manifest = JsonSerializer.Deserialize<CatalogManifest>(json);
                if (manifest is not null && manifest.Packages.Count > 0)
                {
                    MarkInstalledPackages(manifest.Packages, packagesDirectory);
                    return (manifest, true, $"Synced live catalog ({manifest.Packages.Count} packages) from GitHub Pages.");
                }
            }
            catch
            {
                // Fall back to bundled catalog
            }
        }

        string localPath = Path.Combine(AppContext.BaseDirectory, "catalog.json");
        if (File.Exists(localPath))
        {
            string localJson = await File.ReadAllTextAsync(localPath, ct);
            manifest = JsonSerializer.Deserialize<CatalogManifest>(localJson);
        }

        manifest ??= new CatalogManifest();
        MarkInstalledPackages(manifest.Packages, packagesDirectory);
        return (manifest, false, $"Loaded bundled catalog ({manifest.Packages.Count} packages).");
    }

    public static void MarkInstalledPackages(IEnumerable<CatalogPackage> packages, string packagesDirectory)
    {
        foreach (var pkg in packages)
        {
            if (pkg.ConfiguredPort <= 0)
                pkg.ConfiguredPort = pkg.DefaultPort;

            string pkgBaseDir = Path.Combine(packagesDirectory, pkg.Id);
            string exactDir = Path.Combine(pkgBaseDir, pkg.Version);

            if (Directory.Exists(exactDir) && Directory.EnumerateFiles(exactDir, "*", SearchOption.AllDirectories).Any())
            {
                pkg.IsInstalled = true;
                pkg.InstalledVersion = pkg.Version;
                pkg.InstalledDirectory = exactDir;
                pkg.ResolvedExecutablePath = ResolveExecutable(exactDir, pkg.ExecutableRelativePath);
                continue;
            }

            // Check if any older version is installed under packages/<id>/<version>
            if (Directory.Exists(pkgBaseDir))
            {
                var versionDirs = Directory.GetDirectories(pkgBaseDir)
                    .Where(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any())
                    .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                    .ToList();

                if (versionDirs.Count > 0)
                {
                    string latestInstalledDir = versionDirs[0];
                    pkg.IsInstalled = true;
                    pkg.InstalledVersion = Path.GetFileName(latestInstalledDir);
                    pkg.InstalledDirectory = latestInstalledDir;
                    pkg.ResolvedExecutablePath = ResolveExecutable(latestInstalledDir, pkg.ExecutableRelativePath);
                    continue;
                }
            }

            pkg.IsInstalled = false;
            pkg.InstalledVersion = string.Empty;
            pkg.InstalledDirectory = exactDir;
            pkg.ResolvedExecutablePath = string.Empty;
        }
    }

    private static string ResolveExecutable(string installDir, string relativePath)
    {
        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            string direct = Path.Combine(installDir, relativePath);
            if (File.Exists(direct)) return direct;

            string exeName = Path.GetFileName(relativePath);
            var found = Directory.EnumerateFiles(installDir, exeName, SearchOption.AllDirectories).FirstOrDefault();
            if (found is not null) return found;
        }

        return Directory.EnumerateFiles(installDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault() ?? string.Empty;
    }
}
