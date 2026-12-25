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
            new ServerItem { Name = "Nginx", Version = "1.26.2", Category = "Web Server", Port = 80, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "MariaDB", Version = "11.4.4", Category = "Database", Port = 3306, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "PHP 8.4 (NTS)", Version = "8.4.29", Category = "Runtime", Port = 9000, IsInstalled = false, Status = "Stopped" },
            new ServerItem { Name = "Node.js LTS", Version = "26.15.1", Category = "Runtime", Port = 3000, IsInstalled = false, Status = "Stopped" }
        ],
        Sites =
        [
            new LocalSite { Domain = "myapp.local", DocumentRoot = @"C:\www\myapp", WebServer = "Nginx", Runtime = "PHP 8.4 (NTS)", Database = "MariaDB", Port = 80, SslEnabled = false }
        ]
    };
}
