using System.Diagnostics;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace BlackBoard.Core.Services;

public sealed class PhpMyAdminService : IDisposable
{
    private Process? _serverProcess;
    public int Port { get; private set; } = 8088;
    public bool IsRunning => _serverProcess is not null && !_serverProcess.HasExited;
    public int? RunningPid => IsRunning ? _serverProcess?.Id : null;

    public string? FindPhpMyAdminRoot(string packagesDirectory)
    {
        if (string.IsNullOrWhiteSpace(packagesDirectory)) return null;
        string pmaBase = Path.Combine(packagesDirectory, "phpmyadmin");
        if (!Directory.Exists(pmaBase)) return null;

        string? indexPhp = Directory.EnumerateFiles(pmaBase, "index.php", SearchOption.AllDirectories)
            .OrderBy(p => p.Length)
            .FirstOrDefault();

        return indexPhp is not null ? Path.GetDirectoryName(indexPhp) : null;
    }

    public string? FindPhpExe(string packagesDirectory)
    {
        if (!string.IsNullOrWhiteSpace(packagesDirectory) && Directory.Exists(packagesDirectory))
        {
            foreach (var id in new[] { "php-84", "php-83", "php" })
            {
                string dir = Path.Combine(packagesDirectory, id);
                if (!Directory.Exists(dir)) continue;

                var found = Directory.EnumerateFiles(dir, "php.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found is not null) return found;
            }
        }

        // Fall back to system PATH if user has PHP installed globally
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "php.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public bool IsInstalled(string packagesDirectory) => FindPhpMyAdminRoot(packagesDirectory) is not null;

    public async Task<(bool Success, string UrlOrError, string? MissingPackageId)> EnsureRunningAsync(
        string packagesDirectory,
        int mariaDbPort = 3306,
        string? databaseName = null,
        int pmaPort = 8088)
    {
        string? pmaRoot = FindPhpMyAdminRoot(packagesDirectory);
        if (pmaRoot is null)
            return (false, "phpMyAdmin is not installed yet.", "phpmyadmin");

        string? phpExe = FindPhpExe(packagesDirectory);
        if (phpExe is null)
            return (false, "PHP is required to run phpMyAdmin.", "php-84");

        Port = pmaPort > 0 ? pmaPort : 8088;

        try
        {
            EnsurePhpIniConfigured(phpExe);
            EnsureConfigIncPhp(pmaRoot, mariaDbPort);

            if (!IsRunning)
            {
                string phpDir = Path.GetDirectoryName(phpExe) ?? pmaRoot;
                string tmpDir = Path.Combine(pmaRoot, "tmp");
                Directory.CreateDirectory(tmpDir);

                var psi = new ProcessStartInfo
                {
                    FileName = phpExe,
                    Arguments = $"-c \"{Path.Combine(phpDir, "php.ini")}\" " +
                                "-d display_errors=Off " +
                                "-d display_startup_errors=Off " +
                                "-d \"error_reporting=E_ALL & ~E_DEPRECATED & ~E_USER_DEPRECATED & ~E_NOTICE & ~E_WARNING\" " +
                                "-d output_buffering=4096 " +
                                $"-d \"session.save_path={tmpDir}\" " +
                                $"-S 127.0.0.1:{Port} -t \"{pmaRoot}\"",
                    WorkingDirectory = pmaRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var proc = Process.Start(psi);
                if (proc is null)
                    return (false, "Could not launch PHP built-in server for phpMyAdmin.", null);

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _serverProcess = proc;

                // Wait until php -S is accepting connections
                for (int i = 0; i < 20; i++)
                {
                    if (await CanConnectTcpAsync(Port)) break;
                    await Task.Delay(150);
                }
            }

            string url = string.IsNullOrWhiteSpace(databaseName)
                ? $"http://127.0.0.1:{Port}/"
                : $"http://127.0.0.1:{Port}/index.php?route=/database/structure&db={Uri.EscapeDataString(databaseName)}";

            return (true, url, null);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to launch phpMyAdmin: {ex.Message}", null);
        }
    }

    public void Stop()
    {
        var proc = _serverProcess;
        _serverProcess = null;
        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
                proc.Dispose();
            }
            catch { }
        }
    }

    public void Dispose() => Stop();

    private static void EnsurePhpIniConfigured(string phpExePath)
    {
        string? phpDir = Path.GetDirectoryName(phpExePath);
        if (string.IsNullOrEmpty(phpDir)) return;

        string iniPath = Path.Combine(phpDir, "php.ini");
        if (!File.Exists(iniPath))
        {
            string devIni = Path.Combine(phpDir, "php.ini-development");
            string prodIni = Path.Combine(phpDir, "php.ini-production");
            if (File.Exists(devIni)) File.Copy(devIni, iniPath);
            else if (File.Exists(prodIni)) File.Copy(prodIni, iniPath);
            else File.WriteAllText(iniPath, "extension_dir = \"ext\"\r\n");
        }

        string text = File.ReadAllText(iniPath);
        string updated = text;

        // Enable extension_dir = "ext"
        updated = Regex.Replace(updated, @"^\s*;\s*extension_dir\s*=\s*""ext""", "extension_dir = \"ext\"", RegexOptions.Multiline);
        if (!Regex.IsMatch(updated, @"^\s*extension_dir\s*=", RegexOptions.Multiline))
            updated += "\r\nextension_dir = \"ext\"\r\n";

        // Enable extensions required by phpMyAdmin & modern PHP web apps
        foreach (var ext in new[] { "mysqli", "mbstring", "pdo_mysql", "openssl", "curl", "fileinfo" })
        {
            string pattern = $@"^\s*;\s*extension\s*=\s*{ext}\b";
            updated = Regex.Replace(updated, pattern, $"extension={ext}", RegexOptions.Multiline);

            if (!Regex.IsMatch(updated, $@"^\s*extension\s*=\s*{ext}\b", RegexOptions.Multiline))
                updated += $"\r\nextension={ext}";
        }

        if (!string.Equals(text, updated, StringComparison.Ordinal))
            File.WriteAllText(iniPath, updated);
    }

    private static void EnsureConfigIncPhp(string pmaRoot, int mariaDbPort)
    {
        string tempDir = Path.Combine(pmaRoot, "tmp");
        Directory.CreateDirectory(tempDir);

        string configPath = Path.Combine(pmaRoot, "config.inc.php");
        string safeTemp = tempDir.Replace("\\", "/");
        int port = mariaDbPort > 0 ? mariaDbPort : 3306;

        string config = $$"""
            <?php
            declare(strict_types=1);

            $cfg['blowfish_secret'] = 'BlackBoardElevantTechLocal32Char!';
            $cfg['TempDir'] = '{{safeTemp}}';

            $i = 1;
            $cfg['Servers'][$i]['auth_type'] = 'config';
            $cfg['Servers'][$i]['host'] = '127.0.0.1';
            $cfg['Servers'][$i]['port'] = '{{port}}';
            $cfg['Servers'][$i]['connect_type'] = 'tcp';
            $cfg['Servers'][$i]['user'] = 'root';
            $cfg['Servers'][$i]['password'] = '';
            $cfg['Servers'][$i]['AllowNoPassword'] = true;
            $cfg['Servers'][$i]['compress'] = false;
            $cfg['CheckConfigurationPermissions'] = false;
            """;

        File.WriteAllText(configPath, config);
    }

    private static async Task<bool> CanConnectTcpAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", port);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
