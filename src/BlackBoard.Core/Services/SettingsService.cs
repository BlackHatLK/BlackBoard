using System.Text.Json;
using BlackBoard.Core.Models;

namespace BlackBoard.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }

    public SettingsService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        SettingsDirectory = Path.Combine(appData, "ElevantTech", "BlackBoard");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // Fall back to defaults if file is unreadable
        }

        var defaults = CreateDefaults();
        Save(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(SettingsDirectory);
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }

    private static AppSettings CreateDefaults() => new()
    {
        ThemeMode = "Dark",
        AccentHex = "#2B88B8",
        Servers =
        [
            new ServerItem { Name = "Nginx", Version = "1.26.2", Category = "Web", Port = 80, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "Apache", Version = "2.4.62", Category = "Web", Port = 8080, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "MySQL", Version = "8.4.3", Category = "Database", Port = 3306, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "Redis", Version = "7.4.1", Category = "Database", Port = 6379, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "PHP", Version = "8.3.14", Category = "Runtime", Port = 9000, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "Node.js", Version = "22.12 LTS", Category = "Runtime", Port = 3000, IsInstalled = false, Status = "Stopped" }
        ],
        Sites =
        [
            new LocalSite { Domain = "myapp.local", DocumentRoot = @"C:\www\myapp", WebServer = "Nginx", Runtime = "PHP 8.4 (NTS)", Database = "MariaDB", Port = 80, SslEnabled = true },
            new LocalSite { Domain = "api.local", DocumentRoot = @"C:\www\api", WebServer = "Reverse Proxy", Runtime = "Node.js LTS", Database = "Redis", Port = 3000, SslEnabled = false }
        ]
    };
}
