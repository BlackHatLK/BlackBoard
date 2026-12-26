namespace BlackBoard.Core.Models;

public sealed class AppSettings
{
    public string ThemeMode { get; set; } = "Dark";
    public string AccentHex { get; set; } = "#2B88B8";
    public bool AutoHideSidebarInBrowser { get; set; } = true;
    public bool AutoStartRequiredServers { get; set; } = true;
    public bool EnableSftpDirectoryCache { get; set; } = true;
    public bool EditorWordWrapDefault { get; set; }
    public bool EditorMinimapDefault { get; set; } = true;
    public int DefaultMariaDbPort { get; set; } = 3306;
    public int DefaultPhpMyAdminPort { get; set; } = 8088;

    public string CatalogUrl { get; set; } = "https://blackhatlk.github.io/BlackBoard/catalog.json";
    public string AddonsCatalogUrl { get; set; } = "https://blackhatlk.github.io/BlackBoard/addons.json";
    public string PackagesDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ElevantTech", "BlackBoard", "packages");
    public string AddonsDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ElevantTech", "BlackBoard", "addons");
    public string DefaultWwwRoot { get; set; } = @"C:\www";

    public List<string> DisabledAddonIds { get; set; } = [];
    public List<ServerItem> Servers { get; set; } = [];
    public List<LocalSite> Sites { get; set; } = [];
    public List<SshProfile> SshProfiles { get; set; } = [];
}
