using System.Net.Http;
using System.Text.Json;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class PackageCatalogService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(12)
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
        bool fromRemote = false;
        string sourceMessage;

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
                    fromRemote = true;
                    sourceMessage = $"Synced live catalog ({manifest.Packages.Count} packages) from GitHub Pages.";
                    MarkInstalledPackages(manifest.Packages, packagesDirectory);
                    return (manifest, fromRemote, sourceMessage);
                }
            }
            catch
            {
                // Fall back to local bundled catalog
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
        sourceMessage = $"Loaded bundled catalog ({manifest.Packages.Count} packages). Set your GitHub Pages URL in Settings for auto-updates.";
        return (manifest, false, sourceMessage);
    }

    public static void MarkInstalledPackages(IEnumerable<CatalogPackage> packages, string packagesDirectory)
    {
        foreach (var pkg in packages)
        {
            string targetDir = Path.Combine(packagesDirectory, pkg.Id, pkg.Version);
            string exePath = string.IsNullOrWhiteSpace(pkg.ExecutableRelativePath)
                ? targetDir
                : Path.Combine(targetDir, pkg.ExecutableRelativePath);

            pkg.InstalledDirectory = targetDir;
            pkg.IsInstalled = Directory.Exists(targetDir) &&
                              (File.Exists(exePath) || Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories).Any());
        }
    }
}
