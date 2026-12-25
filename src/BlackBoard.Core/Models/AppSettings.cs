namespace BlackBoard.Core.Models;

public sealed class AppSettings
{
    public string ThemeMode { get; set; } = "Dark";
    public string AccentHex { get; set; } = "#2B88B8";
    public string CatalogUrl { get; set; } = "https://blackhatlk.github.io/BlackBoard/catalog.json";
    public string PackagesDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ElevantTech", "BlackBoard", "packages");
    public string DefaultWwwRoot { get; set; } = @"C:\www";
    public List<ServerItem> Servers { get; set; } = [];
    public List<LocalSite> Sites { get; set; } = [];
    public List<SshProfile> SshProfiles { get; set; } = [];
}
