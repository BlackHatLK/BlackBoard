using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class MariaDbService
{
    private static readonly Regex ValidDbNameRegex = new(@"^[a-zA-Z0-9_]+$", RegexOptions.Compiled);
    private static readonly HashSet<string> SystemSchemas = new(StringComparer.OrdinalIgnoreCase)
    {
        "information_schema", "mysql", "performance_schema", "sys"
    };

    public (string? ClientExe, string? DaemonExe, string? InstallDbExe, string? DataDir) LocateBinaries(string packagesDirectory)
    {
        if (string.IsNullOrWhiteSpace(packagesDirectory))
            return (null, null, null, null);

        string mariaRoot = Path.Combine(packagesDirectory, "mariadb");
        if (!Directory.Exists(mariaRoot))
            return (null, null, null, null);

        string? daemon = Directory.EnumerateFiles(mariaRoot, "mariadbd.exe", SearchOption.AllDirectories).FirstOrDefault()
                         ?? Directory.EnumerateFiles(mariaRoot, "mysqld.exe", SearchOption.AllDirectories).FirstOrDefault();

        string? client = Directory.EnumerateFiles(mariaRoot, "mariadb.exe", SearchOption.AllDirectories).FirstOrDefault()
                         ?? Directory.EnumerateFiles(mariaRoot, "mysql.exe", SearchOption.AllDirectories).FirstOrDefault();

        string? installDb = Directory.EnumerateFiles(mariaRoot, "mariadb-install-db.exe", SearchOption.AllDirectories).FirstOrDefault()
                            ?? Directory.EnumerateFiles(mariaRoot, "mysql_install_db.exe", SearchOption.AllDirectories).FirstOrDefault();

        string? dataDir = null;
        if (daemon is not null)
        {
            string? binDir = Path.GetDirectoryName(daemon);
            string? baseDir = binDir is not null ? Directory.GetParent(binDir)?.FullName : null;
            if (!string.IsNullOrEmpty(baseDir))
                dataDir = Path.Combine(baseDir, "data");
        }

        return (client, daemon, installDb, dataDir);
    }

    public bool IsInstalled(string packagesDirectory) => LocateBinaries(packagesDirectory).DaemonExe is not null;

    public static string? EnsurePortableDataDirInitialized(string daemonExePath)
    {
        string? binDir = Path.GetDirectoryName(daemonExePath);
        string? baseDir = binDir is not null ? Directory.GetParent(binDir)?.FullName : null;
        if (string.IsNullOrEmpty(baseDir)) return null;

        string dataDir = Path.Combine(baseDir, "data");
        if (Directory.Exists(Path.Combine(dataDir, "mysql")))
            return dataDir;

        Directory.CreateDirectory(dataDir);
        string? installDb = Path.Combine(binDir!, "mariadb-install-db.exe");
        if (!File.Exists(installDb))
            installDb = Path.Combine(binDir!, "mysql_install_db.exe");

        if (File.Exists(installDb))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = installDb,
                    Arguments = $"--datadir=\"{dataDir}\"",
                    WorkingDirectory = binDir!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                proc?.WaitForExit(25000);
            }
            catch { }
        }

        return dataDir;
    }

    public async Task<(bool Success, List<MariaDatabaseInfo> Databases, string Message)> ListDatabasesAsync(
        string packagesDirectory, int port = 3306)
    {
        var (clientExe, _, _, _) = LocateBinaries(packagesDirectory);
        if (clientExe is null)
            return (false, [], "MariaDB is not installed yet.");

        const string sql =
            "SELECT s.SCHEMA_NAME, COUNT(t.TABLE_NAME), COALESCE(SUM(t.DATA_LENGTH + t.INDEX_LENGTH), 0) " +
            "FROM information_schema.SCHEMATA s " +
            "LEFT JOIN information_schema.TABLES t ON t.TABLE_SCHEMA = s.SCHEMA_NAME " +
            "GROUP BY s.SCHEMA_NAME ORDER BY s.SCHEMA_NAME;";

        var (ok, output, err) = await RunCliQueryAsync(clientExe, port, null, sql, batchMode: true);
        if (!ok)
            return (false, [], string.IsNullOrWhiteSpace(err) ? "MariaDB server is not reachable on port " + port : err.Trim());

        var list = new List<MariaDatabaseInfo>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            string[] parts = line.Split('\t');
            if (parts.Length == 0) continue;

            string name = parts[0].Trim();
            if (SystemSchemas.Contains(name)) continue;

            int tables = parts.Length > 1 && int.TryParse(parts[1], out int tc) ? tc : 0;
            double bytes = parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out double b) ? b : 0;

            list.Add(new MariaDatabaseInfo
            {
                Name = name,
                TableCount = tables,
                SizeDisplay = FormatBytes(bytes),
                Port = port
            });
        }

        return (true, list, $"Loaded {list.Count} MariaDB database(s) on port {port}.");
    }

    public async Task<(bool Success, string Message)> CreateDatabaseAsync(string packagesDirectory, string dbName, int port = 3306)
    {
        string clean = dbName.Trim();
        if (!ValidDbNameRegex.IsMatch(clean))
            return (false, "Database name must contain only letters, numbers, and underscores (e.g. myproject_db).");

        var (clientExe, _, _, _) = LocateBinaries(packagesDirectory);
        if (clientExe is null)
            return (false, "MariaDB is not installed yet.");

        string sql = $"CREATE DATABASE `{clean}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
        var (ok, _, err) = await RunCliQueryAsync(clientExe, port, null, sql, batchMode: true);
        return ok
            ? (true, $"Created MariaDB database '{clean}'.")
            : (false, $"Could not create database '{clean}': {err.Trim()}");
    }

    public async Task<(bool Success, string Message)> DropDatabaseAsync(string packagesDirectory, string dbName, int port = 3306)
    {
        string clean = dbName.Trim();
        if (!ValidDbNameRegex.IsMatch(clean) || SystemSchemas.Contains(clean))
            return (false, "Invalid or protected database name.");

        var (clientExe, _, _, _) = LocateBinaries(packagesDirectory);
        if (clientExe is null)
            return (false, "MariaDB is not installed yet.");

        string sql = $"DROP DATABASE `{clean}`;";
        var (ok, _, err) = await RunCliQueryAsync(clientExe, port, null, sql, batchMode: true);
        return ok
            ? (true, $"Dropped database '{clean}'.")
            : (false, $"Could not drop database '{clean}': {err.Trim()}");
    }

    public async Task<(bool Success, List<string> Tables, string Message)> ListTablesAsync(string packagesDirectory, string dbName, int port = 3306)
    {
        var (clientExe, _, _, _) = LocateBinaries(packagesDirectory);
        if (clientExe is null) return (false, [], "MariaDB is not installed.");

        var (ok, output, err) = await RunCliQueryAsync(clientExe, port, dbName, "SHOW TABLES;", batchMode: true);
        if (!ok) return (false, [], err.Trim());

        var tables = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l))
            .ToList();

        return (true, tables, $"{tables.Count} table(s) in {dbName}");
    }

    public async Task<(bool Success, string Output)> ExecuteSqlAsync(string packagesDirectory, string? dbName, string sql, int port = 3306)
    {
        var (clientExe, _, _, _) = LocateBinaries(packagesDirectory);
        if (clientExe is null) return (false, "MariaDB is not installed.");

        var (ok, output, err) = await RunCliQueryAsync(clientExe, port, dbName, sql, batchMode: false);
        return ok
            ? (true, string.IsNullOrWhiteSpace(output) ? "Query OK (0 rows returned)." : output)
            : (false, err.Trim());
    }

    public async Task<(bool Success, string FilePathOrError)> ExportDatabaseSqlAsync(
        string packagesDirectory, string dbName, string outputDirectory, int port = 3306)
    {
        string clean = dbName.Trim();
        if (!ValidDbNameRegex.IsMatch(clean))
            return (false, "Invalid database name.");

        string mariaRoot = Path.Combine(packagesDirectory, "mariadb");
        if (!Directory.Exists(mariaRoot))
            return (false, "MariaDB is not installed.");

        string? dumpExe = Directory.EnumerateFiles(mariaRoot, "mariadb-dump.exe", SearchOption.AllDirectories).FirstOrDefault()
                          ?? Directory.EnumerateFiles(mariaRoot, "mysqldump.exe", SearchOption.AllDirectories).FirstOrDefault();

        if (dumpExe is null)
            return (false, "mariadb-dump.exe was not found in the MariaDB package.");

        try
        {
            Directory.CreateDirectory(outputDirectory);
            string filePath = Path.Combine(outputDirectory, $"{clean}_{DateTime.Now:yyyyMMdd_HHmmss}.sql");

            var psi = new ProcessStartInfo
            {
                FileName = dumpExe,
                Arguments = $"-h 127.0.0.1 -P {port} -u root --routines --triggers --single-transaction \"{clean}\"",
                WorkingDirectory = Path.GetDirectoryName(dumpExe) ?? outputDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return (false, "Could not launch mariadb-dump.exe.");

            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            string dumpSql = await outTask;
            string err = await errTask;

            if (proc.ExitCode != 0)
                return (false, $"Backup failed: {err.Trim()}");

            await File.WriteAllTextAsync(filePath, dumpSql);
            return (true, filePath);
        }
        catch (Exception ex)
        {
            return (false, $"Backup failed: {ex.Message}");
        }
    }

    private static async Task<(bool Success, string StdOut, string StdErr)> RunCliQueryAsync(
        string clientExe, int port, string? dbName, string sql, bool batchMode)
    {
        try
        {
            string dbArg = string.IsNullOrWhiteSpace(dbName) ? string.Empty : $"\"{dbName}\" ";
            string modeFlags = batchMode ? "-N -B " : "-t ";
            string escapedSql = sql.Replace("\"", "\\\"");

            var psi = new ProcessStartInfo
            {
                FileName = clientExe,
                Arguments = $"-h 127.0.0.1 -P {port} -u root --connect-timeout=4 {modeFlags}{dbArg}-e \"{escapedSql}\"",
                WorkingDirectory = Path.GetDirectoryName(clientExe) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return (false, string.Empty, "Could not launch mariadb.exe.");

            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            return (proc.ExitCode == 0, await outTask, await errTask);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    private static string FormatBytes(double bytes)
    {
        if (bytes < 1024) return $"{bytes:0} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.00} MB";
    }
}
