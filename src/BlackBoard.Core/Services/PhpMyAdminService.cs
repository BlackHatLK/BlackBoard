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
            // Prefer PHP 8.3 for phpMyAdmin 5.2.x if installed, otherwise PHP 8.4 works cleanly with pma-php.ini
            foreach (var id in new[] { "php-83", "php-84", "php" })
            {
                string dir = Path.Combine(packagesDirectory, id);
                if (!Directory.Exists(dir)) continue;

                var found = Directory.EnumerateFiles(dir, "php.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found is not null) return found;
            }
        }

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
            string pmaIniPath = WriteDedicatedPmaIni(phpExe, pmaRoot);

            // If port is already occupied by a stale old PHP server we don't own, pick a fresh free port or restart cleanly
            if (!IsRunning && await CanConnectTcpAsync(Port))
            {
                Port = FindFreePort(Port + 1);
            }

            if (!IsRunning)
            {
                var psi = new ProcessStartInfo
                {
                    FileName = phpExe,
                    Arguments = $"-c \"{pmaIniPath}\" -S 127.0.0.1:{Port} -t \"{pmaRoot}\"",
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

                for (int i = 0; i < 25; i++)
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

    private static string WriteDedicatedPmaIni(string phpExePath, string pmaRoot)
    {
        string phpDir = Path.GetDirectoryName(phpExePath) ?? pmaRoot;
        string extDir = Path.Combine(phpDir, "ext").Replace("\\", "/");
        string tmpDir = Path.Combine(pmaRoot, "tmp");
        Directory.CreateDirectory(tmpDir);
        string safeTmp = tmpDir.Replace("\\", "/");

        // Auto-prepend script ensures clean buffering & silences PHP 8.4 vendor E_DEPRECATED before session_start()
        string bootstrapPath = Path.Combine(tmpDir, "bb_pma_bootstrap.php");
        File.WriteAllText(bootstrapPath,
            """
            <?php
            @ini_set('display_errors', '0');
            @ini_set('display_startup_errors', '0');
            error_reporting(E_ERROR | E_PARSE);
            if (ob_get_level() === 0) {
                ob_start();
            }
            """);

        string safeBootstrap = bootstrapPath.Replace("\\", "/");
        string pmaIniPath = Path.Combine(tmpDir, "pma-php.ini");
        string ini = $"""
            [PHP]
            extension_dir = "{extDir}"
            extension=mysqli
            extension=mbstring
            extension=pdo_mysql
            extension=openssl
            extension=curl
            extension=fileinfo

            display_errors = Off
            display_startup_errors = Off
            log_errors = On
            error_log = "{safeTmp}/pma_php_error.log"
            error_reporting = E_ERROR | E_PARSE
            output_buffering = 65536
            auto_prepend_file = "{safeBootstrap}"
            memory_limit = 256M
            upload_max_filesize = 128M
            post_max_size = 128M
            max_execution_time = 120

            [Session]
            session.save_handler = files
            session.save_path = "{safeTmp}"
            """;

        File.WriteAllText(pmaIniPath, ini);
        return pmaIniPath;
    }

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

        updated = Regex.Replace(updated, @"^\s*;\s*extension_dir\s*=\s*""ext""", "extension_dir = \"ext\"", RegexOptions.Multiline);
        if (!Regex.IsMatch(updated, @"^\s*extension_dir\s*=", RegexOptions.Multiline))
            updated += "\r\nextension_dir = \"ext\"\r\n";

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

    private static int FindFreePort(int startPort)
    {
        for (int p = startPort; p < startPort + 50; p++)
        {
            try
            {
                var l = new TcpListener(System.Net.IPAddress.Loopback, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch { }
        }
        return startPort;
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
