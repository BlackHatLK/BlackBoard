using System.Text.Json;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public enum ServerConfigFieldType
{
    Text,
    Number,
    Toggle,
    Select
}

public sealed class ServerConfigField
{
    public string Key { get; set; } = string.Empty;
    public string Section { get; set; } = "General";
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ServerConfigFieldType FieldType { get; set; } = ServerConfigFieldType.Text;
    public string Value { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public bool BoolValue { get; set; }
    public bool DefaultBoolValue { get; set; }
    public List<string> Options { get; set; } = [];
}

public sealed class ServerConfigDocument
{
    public string PackageId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string ConfigFilePath { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<ServerConfigField> Fields { get; set; } = [];
}

/// <summary>
/// Loads and saves structured visual form configurations for every BlackBoard server
/// (Nginx, PHP 8.4/8.3, MariaDB, phpMyAdmin, Mailpit, Node.js, Cloudflared, mkcert) instead of raw text editing.
/// </summary>
public sealed class ServerConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ServerConfigDocument LoadSchema(CatalogPackage pkg)
    {
        string id = pkg.Id.ToLowerInvariant();
        return id switch
        {
            "nginx" => LoadNginx(pkg),
            "php-84" or "php-83" => LoadPhp(pkg),
            "mariadb" => LoadMariaDb(pkg),
            "phpmyadmin" => LoadPhpMyAdmin(pkg),
            "mailpit" => LoadMailpit(pkg),
            _ => LoadGeneric(pkg)
        };
    }

    public (bool Success, string Message, int UpdatedPort) SaveSchema(CatalogPackage pkg, ServerConfigDocument doc)
    {
        try
        {
            string id = pkg.Id.ToLowerInvariant();
            int updatedPort = id switch
            {
                "nginx" => SaveNginx(pkg, doc),
                "php-84" or "php-83" => SavePhp(pkg, doc),
                "mariadb" => SaveMariaDb(pkg, doc),
                "phpmyadmin" => SavePhpMyAdmin(pkg, doc),
                "mailpit" => SaveMailpit(pkg, doc),
                _ => SaveGeneric(pkg, doc)
            };

            if (updatedPort > 0)
                pkg.ConfiguredPort = updatedPort;

            return (true, $"Saved {pkg.Name} configuration → {Path.GetFileName(doc.ConfigFilePath)}.", updatedPort);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to save {pkg.Name} config: {ex.Message}", pkg.ConfiguredPort);
        }
    }

    // ────────────────────────── NGINX (nginx.conf) ──────────────────────────

    private static ServerConfigDocument LoadNginx(CatalogPackage pkg)
    {
        string confPath = FindOrDefault(pkg.InstalledDirectory, "nginx.conf", Path.Combine("conf", "nginx.conf"));
        string text = File.Exists(confPath) ? File.ReadAllText(confPath) : string.Empty;

        string port = MatchGroup(text, @"listen\s+(\d+)\s*;", (pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : 80).ToString());
        string serverName = MatchGroup(text, @"server_name\s+([^;]+);", "localhost");
        string workers = MatchGroup(text, @"worker_processes\s+([^;]+);", "auto");
        string connections = MatchGroup(text, @"worker_connections\s+(\d+)\s*;", "1024");
        string bodySize = MatchGroup(text, @"client_max_body_size\s+([^;]+);", "64M");
        string keepalive = MatchGroup(text, @"keepalive_timeout\s+(\d+)\s*;", "65");
        bool gzip = Regex.IsMatch(text, @"^\s*gzip\s+on\s*;", RegexOptions.Multiline);
        bool autoindex = Regex.IsMatch(text, @"^\s*autoindex\s+on\s*;", RegexOptions.Multiline);

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = confPath,
            Summary = "Configure HTTP listener, worker tuning, upload size limits, and compression for Nginx.",
            Fields =
            [
                Num("port", "Network", "HTTP Listen Port", "Primary TCP port Nginx binds to (default 80).", port, "80"),
                Txt("server_name", "Network", "Default Server Name", "Hostname matched by the default server block.", serverName, "localhost"),
                Sel("worker_processes", "Performance", "Worker Processes", "Number of Nginx worker processes ('auto' matches CPU cores).", workers, "auto", ["auto", "1", "2", "4", "8"]),
                Num("worker_connections", "Performance", "Worker Connections", "Max simultaneous connections per worker.", connections, "1024"),
                Txt("client_max_body_size", "HTTP & Uploads", "Max Upload Body Size", "Maximum allowed client request body size (e.g. 64M, 128M).", bodySize, "64M"),
                Num("keepalive_timeout", "HTTP & Uploads", "Keepalive Timeout (sec)", "Idle connection keep-alive timeout in seconds.", keepalive, "65"),
                Tog("gzip", "Features", "Enable Gzip Compression", "Compress HTML, CSS, JS, and JSON responses.", gzip, true),
                Tog("autoindex", "Features", "Enable Directory Listing (autoindex)", "Show folder index when no index.html/index.php is found.", autoindex, false)
            ]
        };
    }

    private static int SaveNginx(CatalogPackage pkg, ServerConfigDocument doc)
    {
        string confPath = doc.ConfigFilePath;
        EnsureDir(confPath);

        string portStr = GetVal(doc, "port", "80");
        string serverName = GetVal(doc, "server_name", "localhost");
        string workers = GetVal(doc, "worker_processes", "auto");
        string conns = GetVal(doc, "worker_connections", "1024");
        string bodySize = GetVal(doc, "client_max_body_size", "64M");
        string keepalive = GetVal(doc, "keepalive_timeout", "65");
        bool gzip = GetBool(doc, "gzip");
        bool autoindex = GetBool(doc, "autoindex");

        if (File.Exists(confPath))
        {
            string text = File.ReadAllText(confPath);
            text = ReplaceOrLeave(text, @"(worker_processes\s+)[^;]+(;)", $"${{1}}{workers}${{2}}");
            text = ReplaceOrLeave(text, @"(worker_connections\s+)\d+(\s*;)", $"${{1}}{conns}${{2}}");
            text = ReplaceOrLeave(text, @"(listen\s+)\d+(\s*;)", $"${{1}}{portStr}${{2}}");
            text = ReplaceOrLeave(text, @"(server_name\s+)[^;]+(;)", $"${{1}}{serverName}${{2}}");
            text = ReplaceOrLeave(text, @"(keepalive_timeout\s+)\d+(\s*;)", $"${{1}}{keepalive}${{2}}");

            text = Regex.IsMatch(text, @"client_max_body_size\s+[^;]+;")
                ? Regex.Replace(text, @"(client_max_body_size\s+)[^;]+(;)", $"${{1}}{bodySize}${{2}}")
                : Regex.Replace(text, @"(http\s*\{)", $"$1\r\n    client_max_body_size {bodySize};", RegexOptions.None);

            string gzipDirective = gzip ? "gzip on;" : "gzip off;";
            text = Regex.IsMatch(text, @"^\s*#?\s*gzip\s+(?:on|off)\s*;", RegexOptions.Multiline)
                ? Regex.Replace(text, @"^\s*#?\s*gzip\s+(?:on|off)\s*;", $"    {gzipDirective}", RegexOptions.Multiline)
                : Regex.Replace(text, @"(http\s*\{)", $"$1\r\n    {gzipDirective}");

            string autoDirective = autoindex ? "autoindex on;" : "autoindex off;";
            text = Regex.IsMatch(text, @"^\s*#?\s*autoindex\s+(?:on|off)\s*;", RegexOptions.Multiline)
                ? Regex.Replace(text, @"^\s*#?\s*autoindex\s+(?:on|off)\s*;", $"        {autoDirective}", RegexOptions.Multiline)
                : Regex.Replace(text, @"(server\s*\{)", $"$1\r\n        {autoDirective}");

            File.WriteAllText(confPath, text);
        }
        else
        {
            string fresh = $$"""
                worker_processes {{workers}};

                events {
                    worker_connections {{conns}};
                }

                http {
                    include       mime.types;
                    default_type  application/octet-stream;
                    sendfile      on;
                    keepalive_timeout {{keepalive}};
                    client_max_body_size {{bodySize}};
                    gzip {{(gzip ? "on" : "off")}};

                    server {
                        listen       {{portStr}};
                        server_name  {{serverName}};
                        autoindex    {{(autoindex ? "on" : "off")}};

                        location / {
                            root   html;
                            index  index.php index.html index.htm;
                        }
                    }
                }
                """;
            File.WriteAllText(confPath, fresh);
        }

        return int.TryParse(portStr, out int p) ? p : pkg.ConfiguredPort;
    }

    // ────────────────────────── PHP 8.4 / 8.3 (php.ini) ──────────────────────────

    private static readonly (string Name, string Label)[] PhpExtensions =
    [
        ("mysqli", "MySQLi (MariaDB / MySQL)"),
        ("pdo_mysql", "PDO MySQL"),
        ("mbstring", "Multibyte String (mbstring)"),
        ("openssl", "OpenSSL (HTTPS / TLS)"),
        ("curl", "cURL HTTP Client"),
        ("fileinfo", "Fileinfo MIME Detection"),
        ("gd", "GD Image Processing"),
        ("zip", "Zip Archive"),
        ("intl", "Internationalization (intl)")
    ];

    private static ServerConfigDocument LoadPhp(CatalogPackage pkg)
    {
        string phpDir = !string.IsNullOrWhiteSpace(pkg.ResolvedExecutablePath)
            ? (Path.GetDirectoryName(pkg.ResolvedExecutablePath) ?? pkg.InstalledDirectory)
            : pkg.InstalledDirectory;
        string iniPath = Path.Combine(phpDir, "php.ini");
        if (!File.Exists(iniPath))
        {
            string dev = Path.Combine(phpDir, "php.ini-development");
            if (File.Exists(dev)) File.Copy(dev, iniPath);
        }

        string text = File.Exists(iniPath) ? File.ReadAllText(iniPath) : string.Empty;

        string memory = ReadIniValue(text, "memory_limit", "256M");
        string upload = ReadIniValue(text, "upload_max_filesize", "64M");
        string post = ReadIniValue(text, "post_max_size", "64M");
        string execTime = ReadIniValue(text, "max_execution_time", "120");
        string timezone = ReadIniValue(text, "date.timezone", "UTC").Trim('"');
        bool displayErr = ReadIniBool(text, "display_errors", true);
        bool displayStartup = ReadIniBool(text, "display_startup_errors", false);

        var fields = new List<ServerConfigField>
        {
            Num("port", "FastCGI", "FastCGI Port", "Port used when running php-cgi in FastCGI mode.", (pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : pkg.DefaultPort).ToString(), pkg.DefaultPort.ToString()),
            Txt("memory_limit", "Limits & Performance", "Memory Limit", "Maximum memory a PHP script may consume (e.g. 256M, 512M).", memory, "256M"),
            Txt("upload_max_filesize", "Limits & Performance", "Upload Max Filesize", "Largest single uploaded file size (e.g. 64M, 128M).", upload, "64M"),
            Txt("post_max_size", "Limits & Performance", "POST Max Size", "Maximum total POST payload size (should be >= upload_max_filesize).", post, "64M"),
            Num("max_execution_time", "Limits & Performance", "Max Execution Time (sec)", "Maximum time a script is allowed to run before terminating.", execTime, "120"),
            Sel("date.timezone", "Runtime & Errors", "Default Timezone", "PHP date.timezone setting.", timezone, "UTC",
                ["UTC", "Asia/Colombo", "Asia/Kolkata", "America/New_York", "America/Los_Angeles", "Europe/London", "Europe/Berlin", "Asia/Singapore", "Asia/Tokyo", "Australia/Sydney"]),
            Tog("display_errors", "Runtime & Errors", "Display Errors in Browser", "Show PHP runtime errors directly in the page output during local development.", displayErr, true),
            Tog("display_startup_errors", "Runtime & Errors", "Display Startup Errors", "Show PHP engine startup errors.", displayStartup, false)
        };

        foreach (var (ext, label) in PhpExtensions)
        {
            bool enabled = Regex.IsMatch(text, $@"^\s*extension\s*=\s*{Regex.Escape(ext)}\b", RegexOptions.Multiline);
            fields.Add(Tog($"ext_{ext}", "PHP Extensions", label, $"Enable extension={ext} in php.ini.", enabled, ext is "mysqli" or "pdo_mysql" or "mbstring" or "openssl" or "curl" or "fileinfo"));
        }

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = iniPath,
            Summary = "Adjust PHP memory/upload limits, error display, timezone, and extensions without editing php.ini manually.",
            Fields = fields
        };
    }

    private static int SavePhp(CatalogPackage pkg, ServerConfigDocument doc)
    {
        string iniPath = doc.ConfigFilePath;
        EnsureDir(iniPath);
        string text = File.Exists(iniPath) ? File.ReadAllText(iniPath) : "[PHP]\r\nextension_dir = \"ext\"\r\n";

        // Ensure extension_dir is enabled
        text = Regex.Replace(text, @"^\s*;\s*extension_dir\s*=\s*""ext""", "extension_dir = \"ext\"", RegexOptions.Multiline);
        if (!Regex.IsMatch(text, @"^\s*extension_dir\s*=", RegexOptions.Multiline))
            text += "\r\nextension_dir = \"ext\"\r\n";

        text = UpsertIniValue(text, "memory_limit", GetVal(doc, "memory_limit", "256M"));
        text = UpsertIniValue(text, "upload_max_filesize", GetVal(doc, "upload_max_filesize", "64M"));
        text = UpsertIniValue(text, "post_max_size", GetVal(doc, "post_max_size", "64M"));
        text = UpsertIniValue(text, "max_execution_time", GetVal(doc, "max_execution_time", "120"));
        text = UpsertIniValue(text, "date.timezone", $"\"{GetVal(doc, "date.timezone", "UTC")}\"");
        text = UpsertIniValue(text, "display_errors", GetBool(doc, "display_errors") ? "On" : "Off");
        text = UpsertIniValue(text, "display_startup_errors", GetBool(doc, "display_startup_errors") ? "On" : "Off");

        foreach (var (ext, _) in PhpExtensions)
        {
            bool enable = GetBool(doc, $"ext_{ext}");
            string uncommented = $@"^\s*extension\s*=\s*{Regex.Escape(ext)}\b.*$";
            string commented = $@"^\s*;\s*extension\s*=\s*{Regex.Escape(ext)}\b.*$";

            if (enable)
            {
                if (Regex.IsMatch(text, commented, RegexOptions.Multiline))
                    text = Regex.Replace(text, commented, $"extension={ext}", RegexOptions.Multiline);
                else if (!Regex.IsMatch(text, uncommented, RegexOptions.Multiline))
                    text += $"\r\nextension={ext}";
            }
            else if (Regex.IsMatch(text, uncommented, RegexOptions.Multiline))
            {
                text = Regex.Replace(text, uncommented, $";extension={ext}", RegexOptions.Multiline);
            }
        }

        File.WriteAllText(iniPath, text);
        return int.TryParse(GetVal(doc, "port", pkg.DefaultPort.ToString()), out int p) ? p : pkg.ConfiguredPort;
    }

    // ────────────────────────── MARIADB (my.ini) ──────────────────────────

    private static ServerConfigDocument LoadMariaDb(CatalogPackage pkg)
    {
        string baseDir = !string.IsNullOrWhiteSpace(pkg.ResolvedExecutablePath)
            ? (Directory.GetParent(Path.GetDirectoryName(pkg.ResolvedExecutablePath) ?? pkg.InstalledDirectory)?.FullName ?? pkg.InstalledDirectory)
            : pkg.InstalledDirectory;
        string iniPath = Path.Combine(baseDir, "my.ini");
        string text = File.Exists(iniPath) ? File.ReadAllText(iniPath) : string.Empty;

        string port = ReadIniValue(text, "port", (pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : 3306).ToString());
        string bind = ReadIniValue(text, "bind-address", "127.0.0.1");
        string maxConn = ReadIniValue(text, "max_connections", "150");
        string maxPacket = ReadIniValue(text, "max_allowed_packet", "64M");
        string bufferPool = ReadIniValue(text, "innodb_buffer_pool_size", "128M");
        string charset = ReadIniValue(text, "character-set-server", "utf8mb4");
        bool skipDns = Regex.IsMatch(text, @"^\s*skip-name-resolve\b", RegexOptions.Multiline);

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = iniPath,
            Summary = "Configure MariaDB port, bind address, InnoDB buffer memory, max connections, and UTF-8 charset.",
            Fields =
            [
                Num("port", "Network", "MariaDB TCP Port", "Listening port for local apps and phpMyAdmin (default 3306).", port, "3306"),
                Txt("bind-address", "Network", "Bind Address", "Use 127.0.0.1 for local-only access or 0.0.0.0 for LAN access.", bind, "127.0.0.1"),
                Num("max_connections", "Performance", "Max Connections", "Maximum concurrent database client connections.", maxConn, "150"),
                Txt("max_allowed_packet", "Performance", "Max Allowed Packet", "Largest SQL packet/dump import size (e.g. 64M, 256M).", maxPacket, "64M"),
                Txt("innodb_buffer_pool_size", "Performance", "InnoDB Buffer Pool Size", "RAM allocated to InnoDB caching (e.g. 128M, 512M).", bufferPool, "128M"),
                Sel("character-set-server", "Charset & Behavior", "Default Character Set", "Default character encoding for new databases and tables.", charset, "utf8mb4", ["utf8mb4", "utf8mb3", "latin1"]),
                Tog("skip-name-resolve", "Charset & Behavior", "Skip Reverse DNS Lookup", "Speeds up localhost TCP connections by skipping DNS resolution.", skipDns, true)
            ]
        };
    }

    private static int SaveMariaDb(CatalogPackage pkg, ServerConfigDocument doc)
    {
        string iniPath = doc.ConfigFilePath;
        EnsureDir(iniPath);

        string portStr = GetVal(doc, "port", "3306");
        string bind = GetVal(doc, "bind-address", "127.0.0.1");
        string maxConn = GetVal(doc, "max_connections", "150");
        string maxPacket = GetVal(doc, "max_allowed_packet", "64M");
        string bufferPool = GetVal(doc, "innodb_buffer_pool_size", "128M");
        string charset = GetVal(doc, "character-set-server", "utf8mb4");
        bool skipDns = GetBool(doc, "skip-name-resolve");

        string dataDir = Path.Combine(Path.GetDirectoryName(iniPath) ?? pkg.InstalledDirectory, "data").Replace("\\", "/");
        string content = $"""
            # Managed by BlackBoard — ElevantTech
            [mysqld]
            datadir={dataDir}
            port={portStr}
            bind-address={bind}
            max_connections={maxConn}
            max_allowed_packet={maxPacket}
            innodb_buffer_pool_size={bufferPool}
            character-set-server={charset}
            {(skipDns ? "skip-name-resolve" : "# skip-name-resolve")}

            [client]
            port={portStr}
            default-character-set={charset}
            """;

        File.WriteAllText(iniPath, content);
        return int.TryParse(portStr, out int p) ? p : pkg.ConfiguredPort;
    }

    // ────────────────────────── PHPMYADMIN (config.inc.php) ──────────────────────────

    private static ServerConfigDocument LoadPhpMyAdmin(CatalogPackage pkg)
    {
        string pmaRoot = !string.IsNullOrWhiteSpace(pkg.ResolvedExecutablePath)
            ? (Path.GetDirectoryName(pkg.ResolvedExecutablePath) ?? pkg.InstalledDirectory)
            : pkg.InstalledDirectory;
        string cfgPath = Path.Combine(pmaRoot, "config.inc.php");
        string text = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : string.Empty;

        string authType = MatchGroup(text, @"\['auth_type'\]\s*=\s*'([^']+)'", "config");
        string host = MatchGroup(text, @"\['host'\]\s*=\s*'([^']+)'", "127.0.0.1");
        string dbPort = MatchGroup(text, @"\['port'\]\s*=\s*'(\d+)'", "3306");
        string user = MatchGroup(text, @"\['user'\]\s*=\s*'([^']*)'", "root");
        bool allowNoPass = !text.Contains("'AllowNoPassword'] = false", StringComparison.OrdinalIgnoreCase);
        bool hideErrors = !text.Contains("'display'] = true", StringComparison.OrdinalIgnoreCase);

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = cfgPath,
            Summary = "Configure phpMyAdmin web port, MariaDB connection target, and auto-login authentication.",
            Fields =
            [
                Num("web_port", "Web Server", "phpMyAdmin Web Port", "Local HTTP port used to serve phpMyAdmin inside BlackBoard.", (pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : 8088).ToString(), "8088"),
                Txt("host", "MariaDB Target", "Database Host", "MariaDB hostname or IP (default 127.0.0.1).", host, "127.0.0.1"),
                Num("db_port", "MariaDB Target", "Database Port", "MariaDB TCP port (default 3306).", dbPort, "3306"),
                Sel("auth_type", "Authentication", "Authentication Mode", "'config' signs in automatically; 'cookie' shows the login screen.", authType, "config", ["config", "cookie"]),
                Txt("user", "Authentication", "Default Username", "MariaDB username used in config auto-login mode.", user, "root"),
                Tog("allow_no_password", "Authentication", "Allow Empty Password", "Allow connecting to local root account without a password.", allowNoPass, true),
                Tog("hide_errors", "Compatibility", "Hide PHP Deprecation Notices", "Keep PHP 8.4 vendor deprecation warnings hidden.", hideErrors, true)
            ]
        };
    }

    private static int SavePhpMyAdmin(CatalogPackage pkg, ServerConfigDocument doc)
    {
        string cfgPath = doc.ConfigFilePath;
        EnsureDir(cfgPath);
        string pmaRoot = Path.GetDirectoryName(cfgPath) ?? pkg.InstalledDirectory;
        string tempDir = Path.Combine(pmaRoot, "tmp");
        Directory.CreateDirectory(tempDir);

        string safeTemp = tempDir.Replace("\\", "/");
        string authType = GetVal(doc, "auth_type", "config");
        string host = GetVal(doc, "host", "127.0.0.1");
        string dbPort = GetVal(doc, "db_port", "3306");
        string user = GetVal(doc, "user", "root");
        bool allowNoPass = GetBool(doc, "allow_no_password");
        bool hideErrors = GetBool(doc, "hide_errors");

        string config = $$"""
            <?php
            declare(strict_types=1);

            $cfg['blowfish_secret'] = 'BlackBoardElevantTechLocal32Char!';
            $cfg['TempDir'] = '{{safeTemp}}';

            $i = 1;
            $cfg['Servers'][$i]['auth_type'] = '{{authType}}';
            $cfg['Servers'][$i]['host'] = '{{host}}';
            $cfg['Servers'][$i]['port'] = '{{dbPort}}';
            $cfg['Servers'][$i]['connect_type'] = 'tcp';
            $cfg['Servers'][$i]['user'] = '{{user}}';
            $cfg['Servers'][$i]['password'] = '';
            $cfg['Servers'][$i]['AllowNoPassword'] = {{(allowNoPass ? "true" : "false")}};
            $cfg['Servers'][$i]['compress'] = false;
            $cfg['CheckConfigurationPermissions'] = false;
            $cfg['Error_Handler']['display'] = {{(hideErrors ? "false" : "true")}};
            $cfg['SendErrorReports'] = 'never';
            """;

        File.WriteAllText(cfgPath, config);
        return int.TryParse(GetVal(doc, "web_port", "8088"), out int p) ? p : pkg.ConfiguredPort;
    }

    // ────────────────────────── MAILPIT (mailpit-config.json) ──────────────────────────

    public sealed class MailpitConfigData
    {
        public string BindHost { get; set; } = "127.0.0.1";
        public int WebPort { get; set; } = 8025;
        public int SmtpPort { get; set; } = 1025;
        public int MaxMessages { get; set; } = 500;
        public bool SmtpAuthAcceptAny { get; set; } = true;
    }

    public static MailpitConfigData ReadMailpitConfig(string packageDirectory, int fallbackWebPort = 8025)
    {
        string path = Path.Combine(packageDirectory, "mailpit-config.json");
        if (File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<MailpitConfigData>(File.ReadAllText(path));
                if (loaded is not null) return loaded;
            }
            catch { }
        }
        return new MailpitConfigData { WebPort = fallbackWebPort > 0 ? fallbackWebPort : 8025 };
    }

    private static ServerConfigDocument LoadMailpit(CatalogPackage pkg)
    {
        string cfgPath = Path.Combine(pkg.InstalledDirectory, "mailpit-config.json");
        var data = ReadMailpitConfig(pkg.InstalledDirectory, pkg.ConfiguredPort);

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = cfgPath,
            Summary = "Configure Mailpit local SMTP inbox capture ports and retention limits.",
            Fields =
            [
                Txt("bind_host", "Network", "Bind Address", "Interface address for Web UI and SMTP listener.", data.BindHost, "127.0.0.1"),
                Num("web_port", "Network", "Web UI Port", "Browser port to inspect captured test emails (default 8025).", data.WebPort.ToString(), "8025"),
                Num("smtp_port", "Network", "SMTP Port", "Local SMTP port your PHP/Laravel/Node app sends mail to (default 1025).", data.SmtpPort.ToString(), "1025"),
                Num("max_messages", "Inbox Storage", "Max Stored Messages", "Maximum number of captured emails kept in memory.", data.MaxMessages.ToString(), "500"),
                Tog("accept_any", "Authentication", "Accept Any SMTP Auth", "Allow any username/password for local SMTP testing.", data.SmtpAuthAcceptAny, true)
            ]
        };
    }

    private static int SaveMailpit(CatalogPackage pkg, ServerConfigDocument doc)
    {
        EnsureDir(doc.ConfigFilePath);
        var data = new MailpitConfigData
        {
            BindHost = GetVal(doc, "bind_host", "127.0.0.1"),
            WebPort = int.TryParse(GetVal(doc, "web_port", "8025"), out int wp) ? wp : 8025,
            SmtpPort = int.TryParse(GetVal(doc, "smtp_port", "1025"), out int sp) ? sp : 1025,
            MaxMessages = int.TryParse(GetVal(doc, "max_messages", "500"), out int mm) ? mm : 500,
            SmtpAuthAcceptAny = GetBool(doc, "accept_any")
        };
        File.WriteAllText(doc.ConfigFilePath, JsonSerializer.Serialize(data, JsonOptions));
        return data.WebPort;
    }

    // ────────────────────────── NODE.JS / CLOUDFLARED / MKCERT / CUSTOM ──────────────────────────

    public sealed class GenericServerConfigData
    {
        public int Port { get; set; }
        public string ExtraArguments { get; set; } = string.Empty;
        public string EnvironmentMode { get; set; } = "development";
    }

    private static ServerConfigDocument LoadGeneric(CatalogPackage pkg)
    {
        string cfgPath = Path.Combine(pkg.InstalledDirectory, "blackboard-server.json");
        var data = new GenericServerConfigData { Port = pkg.ConfiguredPort > 0 ? pkg.ConfiguredPort : pkg.DefaultPort };
        if (File.Exists(cfgPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<GenericServerConfigData>(File.ReadAllText(cfgPath));
                if (loaded is not null) data = loaded;
            }
            catch { }
        }

        return new ServerConfigDocument
        {
            PackageId = pkg.Id,
            ServerName = pkg.Name,
            Version = pkg.InstalledVersion,
            ConfigFilePath = cfgPath,
            Summary = $"Configure runtime options and default port for {pkg.Name}.",
            Fields =
            [
                Num("port", "Runtime", "Default Port", "Primary TCP port assigned to this package (0 if CLI-only).", data.Port.ToString(), pkg.DefaultPort.ToString()),
                Sel("env_mode", "Runtime", "Environment Mode", "Default environment profile passed to this runtime.", data.EnvironmentMode, "development", ["development", "staging", "production"]),
                Txt("extra_args", "Runtime", "Extra CLI Arguments", "Optional command-line flags appended when launching this tool.", data.ExtraArguments, string.Empty)
            ]
        };
    }

    private static int SaveGeneric(CatalogPackage pkg, ServerConfigDocument doc)
    {
        EnsureDir(doc.ConfigFilePath);
        var data = new GenericServerConfigData
        {
            Port = int.TryParse(GetVal(doc, "port", pkg.DefaultPort.ToString()), out int p) ? p : pkg.DefaultPort,
            EnvironmentMode = GetVal(doc, "env_mode", "development"),
            ExtraArguments = GetVal(doc, "extra_args", string.Empty)
        };
        File.WriteAllText(doc.ConfigFilePath, JsonSerializer.Serialize(data, JsonOptions));
        return data.Port;
    }

    // ────────────────────────── HELPERS ──────────────────────────

    private static ServerConfigField Txt(string key, string section, string label, string desc, string val, string def) =>
        new() { Key = key, Section = section, Label = label, Description = desc, FieldType = ServerConfigFieldType.Text, Value = val, DefaultValue = def };

    private static ServerConfigField Num(string key, string section, string label, string desc, string val, string def) =>
        new() { Key = key, Section = section, Label = label, Description = desc, FieldType = ServerConfigFieldType.Number, Value = val, DefaultValue = def };

    private static ServerConfigField Tog(string key, string section, string label, string desc, bool val, bool def) =>
        new() { Key = key, Section = section, Label = label, Description = desc, FieldType = ServerConfigFieldType.Toggle, BoolValue = val, DefaultBoolValue = def };

    private static ServerConfigField Sel(string key, string section, string label, string desc, string val, string def, List<string> options)
    {
        if (!string.IsNullOrWhiteSpace(val) && !options.Contains(val)) options.Insert(0, val);
        return new() { Key = key, Section = section, Label = label, Description = desc, FieldType = ServerConfigFieldType.Select, Value = val, DefaultValue = def, Options = options };
    }

    private static string GetVal(ServerConfigDocument doc, string key, string fallback) =>
        doc.Fields.FirstOrDefault(f => f.Key == key)?.Value?.Trim() is { Length: > 0 } v ? v : fallback;

    private static bool GetBool(ServerConfigDocument doc, string key) =>
        doc.Fields.FirstOrDefault(f => f.Key == key)?.BoolValue == true;

    private static string FindOrDefault(string root, string fileName, string fallbackRelative)
    {
        if (Directory.Exists(root))
        {
            var found = Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories).FirstOrDefault();
            if (found is not null) return found;
        }
        return Path.Combine(root, fallbackRelative);
    }

    private static void EnsureDir(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    private static string MatchGroup(string text, string pattern, string fallback)
    {
        var m = Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : fallback;
    }

    private static string ReplaceOrLeave(string text, string pattern, string replacement) =>
        Regex.IsMatch(text, pattern, RegexOptions.Multiline)
            ? Regex.Replace(text, pattern, replacement, RegexOptions.Multiline)
            : text;

    private static string ReadIniValue(string text, string key, string fallback)
    {
        var m = Regex.Match(text, $@"^\s*{Regex.Escape(key)}\s*=\s*([^\r\n;#]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : fallback;
    }

    private static bool ReadIniBool(string text, string key, bool fallback)
    {
        string raw = ReadIniValue(text, key, fallback ? "On" : "Off");
        return raw.Equals("On", StringComparison.OrdinalIgnoreCase) || raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static string UpsertIniValue(string text, string key, string value)
    {
        string activePattern = $@"^\s*{Regex.Escape(key)}\s*=.*$";
        if (Regex.IsMatch(text, activePattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
            return Regex.Replace(text, activePattern, $"{key} = {value}", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        string commentedPattern = $@"^\s*;\s*{Regex.Escape(key)}\s*=.*$";
        if (Regex.IsMatch(text, commentedPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
            return Regex.Replace(text, commentedPattern, $"{key} = {value}", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        return text + $"\r\n{key} = {value}";
    }
}
