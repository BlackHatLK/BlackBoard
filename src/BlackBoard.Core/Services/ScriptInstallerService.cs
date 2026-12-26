using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class InstallableScript
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Category { get; init; } = "CMS / Blog";
    public string Icon { get; init; } = "🚀";
    public string BadgeColor { get; init; } = "#2B88B8";
    public string Description { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public bool IsSinglePhpFile { get; init; }
    public string SingleFileName { get; init; } = string.Empty;
    public string UnwrapSubfolder { get; init; } = string.Empty;
    public bool RequiresDatabase { get; init; } = true;
    public string PostInstallPath { get; init; } = "/";
    public string DbSuffix { get; init; } = "app";
}

public sealed record ScriptInstallProgress(double Percent, string Status, bool IsIndeterminate = false);

public sealed record ScriptInstallResult(
    bool Success,
    string Message,
    string InstalledDirectory,
    string LaunchUrl,
    string? CreatedDatabaseName);

/// <summary>
/// Softaculous-style one-click installer for WordPress, MyBB, phpBB, Joomla, Drupal, OpenCart,
/// PrestaShop, Laravel, CodeIgniter 4, and Adminer with automatic MariaDB DB creation and config setup.
/// </summary>
public sealed class ScriptInstallerService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(20),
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
            Timeout = TimeSpan.FromMinutes(10),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlackBoard-ElevantTech/1.0");
        return client;
    }

    public static List<InstallableScript> GetAvailableScripts() =>
    [
        new()
        {
            Id = "wordpress",
            Name = "WordPress",
            Version = "Latest",
            Category = "CMS / Blog",
            Icon = "W",
            BadgeColor = "#21759B",
            Description = "World's most popular CMS & blog engine. Auto-creates MariaDB database and pre-configures wp-config.php with fresh security salts.",
            DownloadUrl = "https://wordpress.org/latest.zip",
            UnwrapSubfolder = "wordpress",
            RequiresDatabase = true,
            PostInstallPath = "/wp-admin/install.php",
            DbSuffix = "wp"
        },
        new()
        {
            Id = "mybb",
            Name = "MyBB",
            Version = "1.8.38",
            Category = "Forums",
            Icon = "BB",
            BadgeColor = "#007FD0",
            Description = "Fast, lightweight PHP & MariaDB community forum software. Automatically unwraps Upload/ and prepares the web installer.",
            DownloadUrl = "https://github.com/mybb/mybb/releases/download/mybb_1838/mybb_1838.zip",
            UnwrapSubfolder = "Upload",
            RequiresDatabase = true,
            PostInstallPath = "/install/",
            DbSuffix = "mybb"
        },
        new()
        {
            Id = "phpbb",
            Name = "phpBB",
            Version = "3.3.14",
            Category = "Forums",
            Icon = "PB",
            BadgeColor = "#D31141",
            Description = "Classic open-source bulletin board & discussion forum powered by PHP and MariaDB.",
            DownloadUrl = "https://github.com/phpbb/phpbb/archive/refs/tags/release-3.3.14.zip",
            UnwrapSubfolder = "phpBB",
            RequiresDatabase = true,
            PostInstallPath = "/install/",
            DbSuffix = "phpbb"
        },
        new()
        {
            Id = "joomla",
            Name = "Joomla",
            Version = "5.2.3",
            Category = "CMS / Blog",
            Icon = "J!",
            BadgeColor = "#5091CD",
            Description = "Flexible open-source CMS for business sites, portals, and multilingual publishing.",
            DownloadUrl = "https://github.com/joomla/joomla-cms/releases/download/5.2.3/Joomla_5.2.3-Stable-Full_Package.zip",
            RequiresDatabase = true,
            PostInstallPath = "/installation/index.php",
            DbSuffix = "joomla"
        },
        new()
        {
            Id = "drupal",
            Name = "Drupal",
            Version = "10.4.0",
            Category = "CMS / Blog",
            Icon = "DR",
            BadgeColor = "#0678BE",
            Description = "Enterprise-grade open-source digital experience platform and content framework.",
            DownloadUrl = "https://ftp.drupal.org/files/projects/drupal-10.4.0.zip",
            RequiresDatabase = true,
            PostInstallPath = "/core/install.php",
            DbSuffix = "drupal"
        },
        new()
        {
            Id = "opencart",
            Name = "OpenCart",
            Version = "4.0.2.3",
            Category = "E-Commerce",
            Icon = "OC",
            BadgeColor = "#23A1D1",
            Description = "Complete PHP e-commerce storefront with product catalog, checkout, and admin dashboard.",
            DownloadUrl = "https://github.com/opencart/opencart/releases/download/4.0.2.3/opencart-4.0.2.3.zip",
            UnwrapSubfolder = "upload",
            RequiresDatabase = true,
            PostInstallPath = "/install/",
            DbSuffix = "opencart"
        },
        new()
        {
            Id = "prestashop",
            Name = "PrestaShop",
            Version = "8.2.0",
            Category = "E-Commerce",
            Icon = "PS",
            BadgeColor = "#DF0067",
            Description = "Feature-rich online store platform with built-in installer and modular themes.",
            DownloadUrl = "https://github.com/PrestaShop/PrestaShop/releases/download/8.2.0/prestashop_8.2.0.zip",
            RequiresDatabase = true,
            PostInstallPath = "/",
            DbSuffix = "presta"
        },
        new()
        {
            Id = "codeigniter4",
            Name = "CodeIgniter 4",
            Version = "4.5.5",
            Category = "Frameworks",
            Icon = "CI",
            BadgeColor = "#DD4814",
            Description = "Lightweight, high-speed PHP MVC starter skeleton ready for custom web apps.",
            DownloadUrl = "https://github.com/codeigniter4/appstarter/archive/refs/tags/v4.5.5.zip",
            RequiresDatabase = false,
            PostInstallPath = "/public/",
            DbSuffix = "ci4"
        },
        new()
        {
            Id = "laravel",
            Name = "Laravel 11 Skeleton",
            Version = "11.x",
            Category = "Frameworks",
            Icon = "LV",
            BadgeColor = "#FF2D20",
            Description = "Modern PHP web application skeleton with pre-configured .env MariaDB settings (run 'composer install' in terminal).",
            DownloadUrl = "https://github.com/laravel/laravel/archive/refs/heads/11.x.zip",
            RequiresDatabase = true,
            PostInstallPath = "/public/",
            DbSuffix = "laravel"
        },
        new()
        {
            Id = "adminer",
            Name = "Adminer",
            Version = "4.8.1",
            Category = "Tools",
            Icon = "AD",
            BadgeColor = "#10B981",
            Description = "Ultra-lightweight single-file PHP database management tool dropped directly into your site.",
            DownloadUrl = "https://github.com/vrana/adminer/releases/download/v4.8.1/adminer-4.8.1.php",
            IsSinglePhpFile = true,
            SingleFileName = "adminer.php",
            RequiresDatabase = false,
            PostInstallPath = "/adminer.php",
            DbSuffix = "db"
        }
    ];

    public static string SuggestDatabaseName(LocalSite site, InstallableScript script)
    {
        string prefix = Regex.Replace(site.Domain.Split('.')[0].ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (string.IsNullOrEmpty(prefix)) prefix = "site";
        return $"{prefix}_{script.DbSuffix}";
    }

    public async Task<ScriptInstallResult> InstallAsync(
        InstallableScript script,
        LocalSite targetSite,
        string? subFolder,
        bool clearTargetFirst,
        bool createDatabase,
        string? databaseName,
        string packagesDirectory,
        int mariaDbPort,
        MariaDbService mariaDbService,
        IProgress<ScriptInstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        string cleanSub = (subFolder ?? string.Empty).Trim().Trim('/', '\\');
        string installDir = string.IsNullOrEmpty(cleanSub)
            ? targetSite.DocumentRoot
            : Path.Combine(targetSite.DocumentRoot, cleanSub.Replace('/', Path.DirectorySeparatorChar));

        string tempFile = Path.Combine(Path.GetTempPath(), $"bb-script-{script.Id}-{Guid.NewGuid():N}" + (script.IsSinglePhpFile ? ".php" : ".zip"));
        string tempExtractDir = Path.Combine(Path.GetTempPath(), $"bb-script-extract-{script.Id}-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(installDir);

            // 1. Download official script package with 3 retries & live MB progress
            progress?.Report(new ScriptInstallProgress(0, $"Connecting to download {script.Name} {script.Version}..."));
            await DownloadWithRetryAsync(script.DownloadUrl, tempFile, (pct, mbDone, mbTotal) =>
            {
                string label = mbTotal > 0
                    ? $"Downloading {script.Name} ({mbDone:0.0} / {mbTotal:0.0} MB — {pct:0}%)"
                    : $"Downloading {script.Name} ({mbDone:0.0} MB)...";
                progress?.Report(new ScriptInstallProgress(pct * 0.65, label, mbTotal <= 0));
            }, ct);

            // 2. Optionally clear existing starter files (e.g. BlackBoard default index.php)
            if (clearTargetFirst && !script.IsSinglePhpFile)
            {
                progress?.Report(new ScriptInstallProgress(68, $"Clearing target directory {installDir}..."));
                await Task.Run(() => ClearDirectoryContents(installDir), ct);
            }

            // 3. Install single PHP file OR extract & unwrap ZIP archive
            if (script.IsSinglePhpFile)
            {
                string destFile = Path.Combine(installDir, string.IsNullOrWhiteSpace(script.SingleFileName) ? $"{script.Id}.php" : script.SingleFileName);
                File.Copy(tempFile, destFile, overwrite: true);
                progress?.Report(new ScriptInstallProgress(88, $"Installed {Path.GetFileName(destFile)} → {installDir}"));
            }
            else
            {
                progress?.Report(new ScriptInstallProgress(70, $"Extracting {script.Name} archive...", IsIndeterminate: true));
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(tempExtractDir);
                    ZipFile.ExtractToDirectory(tempFile, tempExtractDir, overwriteFiles: true);

                    string sourceRoot = ResolveUnwrappedRoot(tempExtractDir, script.UnwrapSubfolder);
                    CopyDirectoryOverwrite(sourceRoot, installDir, ct);
                }, ct);
                progress?.Report(new ScriptInstallProgress(88, $"Extracted {script.Name} into {installDir}"));
            }

            // 4. Auto-create MariaDB database if requested
            string? createdDb = null;
            string dbNote = string.Empty;
            if (createDatabase && !string.IsNullOrWhiteSpace(databaseName))
            {
                progress?.Report(new ScriptInstallProgress(92, $"Creating MariaDB database '{databaseName}'..."));
                var (dbOk, dbMsg) = await mariaDbService.CreateDatabaseAsync(packagesDirectory, databaseName.Trim(), mariaDbPort);
                if (dbOk)
                {
                    createdDb = databaseName.Trim();
                    dbNote = $" • Created DB '{createdDb}'";
                }
                else
                {
                    dbNote = $" • DB note: {dbMsg}";
                }
            }

            // 5. Post-install auto-configuration (WordPress wp-config.php, OpenCart config.php, Laravel .env, MyBB inc/config.php)
            progress?.Report(new ScriptInstallProgress(96, $"Configuring {script.Name}..."));
            string effectiveDb = createdDb ?? databaseName?.Trim() ?? SuggestDatabaseName(targetSite, script);
            ApplyPostInstallConfig(script, installDir, effectiveDb, mariaDbPort);

            string baseUrl = $"http://{targetSite.Domain}{(targetSite.Port is 80 or <= 0 ? "" : $":{targetSite.Port}")}";
            string subPrefix = string.IsNullOrEmpty(cleanSub) ? string.Empty : "/" + cleanSub.Replace('\\', '/');
            string postPath = script.PostInstallPath.StartsWith('/') ? script.PostInstallPath : "/" + script.PostInstallPath;
            string launchUrl = $"{baseUrl}{subPrefix}{postPath}";

            progress?.Report(new ScriptInstallProgress(100, $"Installed {script.Name} {script.Version} successfully!"));
            return new ScriptInstallResult(
                true,
                $"Installed {script.Name} {script.Version} into {targetSite.Domain}{subPrefix}{dbNote}",
                installDir,
                launchUrl,
                createdDb);
        }
        catch (OperationCanceledException)
        {
            return new ScriptInstallResult(false, "Installation cancelled.", installDir, string.Empty, null);
        }
        catch (Exception ex)
        {
            return new ScriptInstallResult(false, $"Install failed for {script.Name}: {ex.Message}", installDir, string.Empty, null);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            try { if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, recursive: true); } catch { }
        }
    }

    private static async Task DownloadWithRetryAsync(
        string url,
        string destPath,
        Action<double, double, double> onProgress,
        CancellationToken ct)
    {
        Exception? lastErr = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                long totalBytes = resp.Content.Headers.ContentLength ?? -1;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = File.Create(destPath);

                var buffer = new byte[65536];
                long downloaded = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    double pct = totalBytes > 0 ? Math.Min(100.0, downloaded * 100.0 / totalBytes) : 0;
                    onProgress(pct, downloaded / (1024.0 * 1024.0), totalBytes > 0 ? totalBytes / (1024.0 * 1024.0) : -1);
                }
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastErr = ex;
                if (attempt < 3) await Task.Delay(800 * attempt, ct);
            }
        }
        throw lastErr ?? new IOException($"Could not download {url}");
    }

    private static string ResolveUnwrappedRoot(string extractDir, string preferredSubfolder)
    {
        string current = extractDir;

        // First unwrap a single top-level wrapper folder (common in GitHub archives and WordPress/Drupal zips)
        for (int depth = 0; depth < 3; depth++)
        {
            var dirs = Directory.GetDirectories(current);
            var files = Directory.GetFiles(current);
            if (files.Length == 0 && dirs.Length == 1)
                current = dirs[0];
            else
                break;
        }

        // Then step into a named payload folder like MyBB's "Upload/", OpenCart's "upload/", or phpBB's "phpBB/"
        if (!string.IsNullOrWhiteSpace(preferredSubfolder))
        {
            var match = Directory.GetDirectories(current)
                .FirstOrDefault(d => Path.GetFileName(d).Equals(preferredSubfolder, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                current = match;
        }

        return current;
    }

    private static void ApplyPostInstallConfig(InstallableScript script, string installDir, string dbName, int mariaDbPort)
    {
        try
        {
            int port = mariaDbPort > 0 ? mariaDbPort : 3306;
            string dbHost = port == 3306 ? "127.0.0.1" : $"127.0.0.1:{port}";

            if (script.Id == "wordpress")
            {
                string wpConfig = Path.Combine(installDir, "wp-config.php");
                string wpSample = Path.Combine(installDir, "wp-config-sample.php");
                if (!File.Exists(wpConfig) && File.Exists(wpSample))
                {
                    string cfg = File.ReadAllText(wpSample);
                    cfg = cfg.Replace("database_name_here", dbName)
                             .Replace("username_here", "root")
                             .Replace("password_here", "")
                             .Replace("'localhost'", $"'{dbHost}'");

                    // Replace every placeholder salt with a fresh cryptographically random 64-char secret
                    while (cfg.Contains("put your unique phrase here", StringComparison.Ordinal))
                    {
                        int idx = cfg.IndexOf("put your unique phrase here", StringComparison.Ordinal);
                        cfg = cfg[..idx] + GenerateRandomSecret(64) + cfg[(idx + "put your unique phrase here".Length)..];
                    }

                    File.WriteAllText(wpConfig, cfg);
                }
            }
            else if (script.Id == "opencart")
            {
                CopyIfExists(Path.Combine(installDir, "config-dist.php"), Path.Combine(installDir, "config.php"));
                CopyIfExists(Path.Combine(installDir, "admin", "config-dist.php"), Path.Combine(installDir, "admin", "config.php"));
            }
            else if (script.Id == "mybb")
            {
                string incDir = Path.Combine(installDir, "inc");
                if (Directory.Exists(incDir))
                {
                    string cfg = Path.Combine(incDir, "config.php");
                    string cfgDefault = Path.Combine(incDir, "config.default.php");
                    if (!File.Exists(cfg) && File.Exists(cfgDefault))
                        File.Copy(cfgDefault, cfg, overwrite: false);
                }
            }
            else if (script.Id == "laravel")
            {
                string envExample = Path.Combine(installDir, ".env.example");
                string envFile = Path.Combine(installDir, ".env");
                if (!File.Exists(envFile) && File.Exists(envExample))
                {
                    string env = File.ReadAllText(envExample);
                    env = Regex.Replace(env, @"^#?\s*DB_CONNECTION=.*$", "DB_CONNECTION=mysql", RegexOptions.Multiline);
                    env = Regex.Replace(env, @"^#?\s*DB_HOST=.*$", "DB_HOST=127.0.0.1", RegexOptions.Multiline);
                    env = Regex.Replace(env, @"^#?\s*DB_PORT=.*$", $"DB_PORT={port}", RegexOptions.Multiline);
                    env = Regex.Replace(env, @"^#?\s*DB_DATABASE=.*$", $"DB_DATABASE={dbName}", RegexOptions.Multiline);
                    env = Regex.Replace(env, @"^#?\s*DB_USERNAME=.*$", "DB_USERNAME=root", RegexOptions.Multiline);
                    env = Regex.Replace(env, @"^#?\s*DB_PASSWORD=.*$", "DB_PASSWORD=", RegexOptions.Multiline);
                    File.WriteAllText(envFile, env);
                }
            }
        }
        catch
        {
            // Non-fatal: web installer will still walk user through setup
        }
    }

    private static void CopyIfExists(string src, string dest)
    {
        if (File.Exists(src) && !File.Exists(dest))
            File.Copy(src, dest, overwrite: false);
    }

    private static string GenerateRandomSecret(int length)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#$%^&*()-_=+[]{}";
        var bytes = RandomNumberGenerator.GetBytes(length);
        var result = new char[length];
        for (int i = 0; i < length; i++)
            result[i] = chars[bytes[i] % chars.Length];
        return new string(result);
    }

    private static void ClearDirectoryContents(string dir)
    {
        foreach (var file in Directory.GetFiles(dir))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); } catch { }
        }
        foreach (var sub in Directory.GetDirectories(dir))
        {
            try { Directory.Delete(sub, recursive: true); } catch { }
        }
    }

    private static void CopyDirectoryOverwrite(string sourceDir, string destDir, CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            CopyDirectoryOverwrite(sub, Path.Combine(destDir, Path.GetFileName(sub)), ct);
        }
    }
}
