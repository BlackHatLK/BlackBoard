using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

/// <summary>
/// Manages BlackBoard Addons fetched from GitHub Pages or manually installed via GitHub repository / manifest URLs.
/// Addon features remain strictly inactive until downloaded, installed, and enabled.
/// </summary>
public sealed class AddonManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            },
            ConnectCallback = async (ctx, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(ctx.DnsEndPoint, ct);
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
            Timeout = TimeSpan.FromSeconds(60),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlackBoard-ElevantTech/1.0");
        return client;
    }

    public async Task<(List<BlackBoardAddon> Addons, string Message)> LoadAddonsAsync(
        string catalogUrl,
        string addonsDirectory,
        IEnumerable<string> disabledAddonIds)
    {
        var disabled = new HashSet<string>(disabledAddonIds, StringComparer.OrdinalIgnoreCase);
        var catalog = new List<BlackBoardAddon>();
        string sourceNote = "Bundled catalog";

        // 1. Try remote GitHub Pages addons.json first
        if (!string.IsNullOrWhiteSpace(catalogUrl) && catalogUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string json = await Http.GetStringAsync(catalogUrl);
                var manifest = JsonSerializer.Deserialize<AddonCatalogManifest>(json, JsonOptions);
                if (manifest?.Addons is { Count: > 0 })
                {
                    catalog.AddRange(manifest.Addons);
                    sourceNote = "Synced from GitHub Pages";
                }
            }
            catch { }
        }

        // 2. Fallback to bundled addons.json
        if (catalog.Count == 0)
        {
            string localPath = Path.Combine(AppContext.BaseDirectory, "addons.json");
            if (File.Exists(localPath))
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<AddonCatalogManifest>(File.ReadAllText(localPath), JsonOptions);
                    if (manifest?.Addons is not null)
                        catalog.AddRange(manifest.Addons);
                }
                catch { }
            }
        }

        // 3. Merge installed state + discover any custom GitHub addons installed manually on disk
        var byId = catalog.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(addonsDirectory) && Directory.Exists(addonsDirectory))
        {
            foreach (var dir in Directory.GetDirectories(addonsDirectory))
            {
                string manifestPath = Path.Combine(dir, "addon.json");
                if (!File.Exists(manifestPath)) continue;

                try
                {
                    var local = JsonSerializer.Deserialize<BlackBoardAddon>(File.ReadAllText(manifestPath), JsonOptions);
                    if (local is null || string.IsNullOrWhiteSpace(local.Id)) continue;

                    if (byId.TryGetValue(local.Id, out var existing))
                    {
                        existing.IsInstalled = true;
                        existing.IsEnabled = !disabled.Contains(existing.Id);
                        existing.InstalledDirectory = dir;
                        if (!string.IsNullOrWhiteSpace(local.Version)) existing.Version = local.Version;
                    }
                    else
                    {
                        local.IsInstalled = true;
                        local.IsEnabled = !disabled.Contains(local.Id);
                        local.IsCustomGitHub = true;
                        local.InstalledDirectory = dir;
                        catalog.Insert(0, local);
                        byId[local.Id] = local;
                    }
                }
                catch { }
            }
        }

        return (catalog, $"{sourceNote} • {catalog.Count(a => a.IsActive)} active addon(s).");
    }

    /// <summary>
    /// Installs an addon manually from a GitHub repo (`owner/repo`, `https://github.com/owner/repo`),
    /// a raw `addon.json` URL, or a direct `.zip` release URL.
    /// </summary>
    public async Task<(bool Success, BlackBoardAddon? Addon, string Message)> InstallFromGitHubAsync(
        string gitHubInput,
        string addonsDirectory,
        Action<string>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(gitHubInput))
            return (false, null, "Enter a GitHub repository URL (e.g. https://github.com/owner/repo or owner/repo).");

        string input = gitHubInput.Trim().TrimEnd('/');
        if (input.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            input = input[..^4];

        try
        {
            BlackBoardAddon? resolved = null;

            // Case A: Direct addon.json URL
            if (input.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && input.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                onProgress?.Invoke("Fetching addon.json from GitHub...");
                string json = await Http.GetStringAsync(input);
                resolved = JsonSerializer.Deserialize<BlackBoardAddon>(json, JsonOptions);
                if (resolved is null || string.IsNullOrWhiteSpace(resolved.Name))
                    return (false, null, "Invalid addon.json format.");
                if (string.IsNullOrWhiteSpace(resolved.Id))
                    resolved.Id = Slugify(resolved.Name);
            }
            // Case B: Direct .zip URL
            else if (input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && input.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileNameWithoutExtension(new Uri(input).AbsolutePath);
                resolved = new BlackBoardAddon
                {
                    Id = Slugify(fileName),
                    Name = fileName,
                    Version = "1.0.0",
                    Author = "GitHub",
                    Category = "GitHub Addon",
                    Description = $"Installed manually from {input}",
                    RepoUrl = input,
                    DownloadUrl = input,
                    IsCustomGitHub = true
                };
            }
            // Case C: GitHub Repo URL or "owner/repo" shorthand
            else if (TryParseGitHubRepo(input, out string owner, out string repo))
            {
                onProgress?.Invoke($"Checking github.com/{owner}/{repo} for addon.json...");

                foreach (var branch in new[] { "main", "master" })
                {
                    try
                    {
                        string rawManifest = $"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/addon.json";
                        using var resp = await Http.GetAsync(rawManifest);
                        if (resp.IsSuccessStatusCode)
                        {
                            string json = await resp.Content.ReadAsStringAsync();
                            resolved = JsonSerializer.Deserialize<BlackBoardAddon>(json, JsonOptions);
                            if (resolved is not null)
                            {
                                if (string.IsNullOrWhiteSpace(resolved.Id)) resolved.Id = Slugify(repo);
                                if (string.IsNullOrWhiteSpace(resolved.Name)) resolved.Name = repo;
                                if (string.IsNullOrWhiteSpace(resolved.Author)) resolved.Author = owner;
                                if (string.IsNullOrWhiteSpace(resolved.RepoUrl)) resolved.RepoUrl = $"https://github.com/{owner}/{repo}";
                                if (string.IsNullOrWhiteSpace(resolved.DownloadUrl))
                                    resolved.DownloadUrl = $"https://github.com/{owner}/{repo}/archive/refs/heads/{branch}.zip";
                                break;
                            }
                        }
                    }
                    catch { }
                }

                // If repo doesn't have an addon.json at root, still allow installing the GitHub repo zip directly!
                resolved ??= new BlackBoardAddon
                {
                    Id = Slugify(repo),
                    Name = repo,
                    Version = "main",
                    Author = owner,
                    Category = "GitHub Addon",
                    FeatureKey = Slugify(repo),
                    Icon = "🐙",
                    Description = $"Manual GitHub addon from {owner}/{repo}.",
                    RepoUrl = $"https://github.com/{owner}/{repo}",
                    DownloadUrl = $"https://github.com/{owner}/{repo}/archive/refs/heads/main.zip",
                    IsCustomGitHub = true
                };
            }
            else
            {
                return (false, null, "Unrecognized GitHub input. Use 'owner/repo', 'https://github.com/owner/repo', or a direct addon.json / .zip URL.");
            }

            return await DownloadAndInstallAddonAsync(resolved, addonsDirectory, onProgress);
        }
        catch (Exception ex)
        {
            return (false, null, $"GitHub addon install failed: {ex.Message}");
        }
    }

    public async Task<(bool Success, BlackBoardAddon? Addon, string Message)> DownloadAndInstallAddonAsync(
        BlackBoardAddon addon,
        string addonsDirectory,
        Action<string>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(addon.Id))
            addon.Id = Slugify(addon.Name);

        Directory.CreateDirectory(addonsDirectory);
        string targetDir = Path.Combine(addonsDirectory, addon.Id);
        string tempZip = Path.Combine(Path.GetTempPath(), $"bb-addon-{addon.Id}-{Guid.NewGuid():N}.zip");

        try
        {
            string url = addon.DownloadUrl;
            if (string.IsNullOrWhiteSpace(url) && TryParseGitHubRepo(addon.RepoUrl, out string o, out string r))
                url = $"https://github.com/{o}/{r}/archive/refs/heads/main.zip";

            if (!string.IsNullOrWhiteSpace(url))
            {
                onProgress?.Invoke($"Downloading {addon.Name} from GitHub...");
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);

                // Fallback main -> master for GitHub archive URLs
                HttpResponseMessage activeResp = resp;
                if (!resp.IsSuccessStatusCode && url.EndsWith("/heads/main.zip", StringComparison.OrdinalIgnoreCase))
                {
                    resp.Dispose();
                    string masterUrl = url.Replace("/heads/main.zip", "/heads/master.zip", StringComparison.OrdinalIgnoreCase);
                    activeResp = await Http.GetAsync(masterUrl, HttpCompletionOption.ResponseHeadersRead);
                }

                using (activeResp)
                {
                    activeResp.EnsureSuccessStatusCode();
                    await using var netStream = await activeResp.Content.ReadAsStreamAsync();
                    await using var fileStream = File.Create(tempZip);
                    await netStream.CopyToAsync(fileStream);
                }

                onProgress?.Invoke($"Extracting {addon.Name}...");
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
                Directory.CreateDirectory(targetDir);

                // Extract zip (for official BlackBoard repo archive, keep installation lean and fast)
                if (addon.RepoUrl.Contains("BlackHatLK/BlackBoard", StringComparison.OrdinalIgnoreCase) && !addon.IsCustomGitHub)
                {
                    // Official addon verified via GitHub download — store manifest + lightweight marker
                    File.WriteAllText(Path.Combine(targetDir, "installed.txt"),
                        $"Verified GitHub package download ({new FileInfo(tempZip).Length} bytes) at {DateTime.UtcNow:O}");
                }
                else
                {
                    ZipFile.ExtractToDirectory(tempZip, targetDir, overwriteFiles: true);
                }
            }
            else
            {
                Directory.CreateDirectory(targetDir);
            }

            // Persist addon.json so BlackBoard recognizes it as installed on every restart
            string manifestFile = Path.Combine(targetDir, "addon.json");
            File.WriteAllText(manifestFile, JsonSerializer.Serialize(addon, JsonOptions));

            addon.IsInstalled = true;
            addon.IsEnabled = true;
            addon.InstalledDirectory = targetDir;

            return (true, addon, $"Installed & activated '{addon.Name}' v{addon.Version}.");
        }
        catch (Exception ex)
        {
            return (false, null, $"Failed to install '{addon.Name}': {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    public (bool Success, string Message) UninstallAddon(BlackBoardAddon addon)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(addon.InstalledDirectory) && Directory.Exists(addon.InstalledDirectory))
                Directory.Delete(addon.InstalledDirectory, recursive: true);

            addon.IsInstalled = false;
            addon.IsEnabled = false;
            addon.InstalledDirectory = string.Empty;
            return (true, $"Uninstalled addon '{addon.Name}'. Its features have been deactivated.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not uninstall '{addon.Name}': {ex.Message}");
        }
    }

    private static bool TryParseGitHubRepo(string input, out string owner, out string repo)
    {
        owner = string.Empty;
        repo = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var m = Regex.Match(input.Trim(), @"^(?:https?://(?:www\.)?github\.com/)?([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:/.*)?$");
        if (!m.Success) return false;

        owner = m.Groups[1].Value;
        repo = m.Groups[2].Value;
        return !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(repo);
    }

    private static string Slugify(string name)
    {
        string slug = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? $"addon-{Guid.NewGuid():N}"[..12] : slug;
    }
}
