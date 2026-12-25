using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using BlackBoard.App.Services;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackBoard.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly PortScanner _portScanner;
    private readonly PackageCatalogService _catalogService;
    private readonly PackageDownloaderService _downloaderService;
    private readonly AppSettings _settings;
    private List<PortInfo> _allPorts;

    [ObservableProperty] private string _activeSection = "Servers";
    [ObservableProperty] private string _activeSettingsTab = "Appearance";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _statusBanner = "Ready — ElevantTech BlackBoard";
    [ObservableProperty] private string _currentTheme = "Dark";
    [ObservableProperty] private string _accentHex = "#2B88B8";
    [ObservableProperty] private string _catalogUrl = string.Empty;
    [ObservableProperty] private string _packagesDirectory = string.Empty;
    [ObservableProperty] private string _defaultWwwRoot = string.Empty;
    [ObservableProperty] private string _catalogUpdatedAt = string.Empty;
    [ObservableProperty] private string _browserUrl = "https://example.com";
    [ObservableProperty] private int _activePortCount;

    // New Local Site inputs
    [ObservableProperty] private string _newSiteDomain = string.Empty;
    [ObservableProperty] private string _newSiteRoot = @"C:\www\new-project";
    [ObservableProperty] private int _newSitePort = 80;
    [ObservableProperty] private bool _newSiteSsl = true;

    public ObservableCollection<PortInfo> Ports { get; } = [];
    public ObservableCollection<CatalogPackage> CatalogPackages { get; } = [];
    public ObservableCollection<ServerItem> Servers { get; } = [];
    public ObservableCollection<LocalSite> Sites { get; } = [];

    public string[] AccentPresets { get; } =
    [
        "#2B88B8", // Ocean Blue
        "#22C55E", // Emerald
        "#8B5CF6", // Electric Violet
        "#F59E0B", // Amber
        "#EF4444", // Coral Red
        "#EC4899"  // Rose
    ];

    public event Action<string>? NavigateBrowserRequested;
    public event Action<CatalogPackage, string, PackageDownloaderService>? DownloadPackageRequested;

    public MainViewModel(
        SettingsService settingsService,
        PortScanner portScanner,
        PackageCatalogService catalogService,
        PackageDownloaderService downloaderService,
        AppSettings settings,
        List<PortInfo> initialPorts,
        CatalogManifest initialManifest,
        string catalogMessage)
    {
        _settingsService = settingsService;
        _portScanner = portScanner;
        _catalogService = catalogService;
        _downloaderService = downloaderService;
        _settings = settings;
        _allPorts = initialPorts;

        CurrentTheme = settings.ThemeMode;
        AccentHex = settings.AccentHex;
        CatalogUrl = settings.CatalogUrl;
        PackagesDirectory = settings.PackagesDirectory;
        DefaultWwwRoot = settings.DefaultWwwRoot;
        NewSiteRoot = Path.Combine(settings.DefaultWwwRoot, "new-project");
        StatusBanner = catalogMessage;

        foreach (var s in settings.Servers) Servers.Add(s);
        foreach (var site in settings.Sites) Sites.Add(site);

        LoadManifestIntoCollection(initialManifest);
        ApplyPortFilter();
    }

    partial void OnSearchQueryChanged(string value) => ApplyPortFilter();

    [RelayCommand]
    private void SelectSection(string section) => ActiveSection = section;

    [RelayCommand]
    private void SelectSettingsTab(string tab)
    {
        ActiveSection = "Settings";
        ActiveSettingsTab = tab;
    }

    [RelayCommand]
    private async Task SyncCatalogAsync()
    {
        StatusBanner = "Syncing package catalog from GitHub Pages...";
        _settings.CatalogUrl = CatalogUrl.Trim();
        _settings.PackagesDirectory = PackagesDirectory.Trim();
        _settingsService.Save(_settings);

        var (manifest, _, msg) = await _catalogService.LoadCatalogAsync(_settings.CatalogUrl, _settings.PackagesDirectory);
        LoadManifestIntoCollection(manifest);
        StatusBanner = msg;
    }

    [RelayCommand]
    private void DownloadCatalogPackage(CatalogPackage? package)
    {
        if (package is null) return;
        DownloadPackageRequested?.Invoke(package, PackagesDirectory, _downloaderService);
    }

    public void NotifyPackageInstalled(CatalogPackage package, string installedPath)
    {
        PackageCatalogService.MarkInstalledPackages(CatalogPackages, PackagesDirectory);

        // Refresh UI bindings
        int idx = CatalogPackages.IndexOf(package);
        if (idx >= 0)
        {
            CatalogPackages.RemoveAt(idx);
            CatalogPackages.Insert(idx, package);
        }

        // Also register in Servers list if not already present
        if (!Servers.Any(s => s.Name.Equals(package.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var server = new ServerItem
            {
                Name = package.Name,
                Version = package.Version,
                Category = package.Category,
                Port = package.DefaultPort,
                ExecutablePath = Path.Combine(installedPath, package.ExecutableRelativePath),
                IsInstalled = true,
                Status = "Installed"
            };
            Servers.Add(server);
            _settings.Servers.Add(server);
            _settingsService.Save(_settings);
        }

        StatusBanner = $"Installed {package.Name} v{package.Version} → {installedPath}";
    }

    [RelayCommand]
    private async Task RefreshPortsAsync()
    {
        StatusBanner = "Scanning active Windows TCP ports...";
        _allPorts = await Task.Run(() => _portScanner.GetListeningPorts());
        ApplyPortFilter();
        StatusBanner = $"Port scan complete — {_allPorts.Count} active listening ports detected.";
    }

    [RelayCommand]
    private async Task KillPortProcessAsync(PortInfo? portInfo)
    {
        if (portInfo is null) return;
        var (success, message) = _portScanner.KillProcess(portInfo.Pid);
        StatusBanner = message;
        if (success) await RefreshPortsAsync();
    }

    [RelayCommand]
    private void ToggleTheme() => SetTheme(CurrentTheme == "Dark" ? "Light" : "Dark");

    [RelayCommand]
    private void SetTheme(string mode)
    {
        ThemeManager.ApplyTheme(mode);
        CurrentTheme = ThemeManager.CurrentTheme;
        _settings.ThemeMode = CurrentTheme;
        _settingsService.Save(_settings);
        StatusBanner = $"Switched to {CurrentTheme} theme.";
    }

    [RelayCommand]
    private void SetAccent(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        string normalized = hex.StartsWith('#') ? hex.Trim() : $"#{hex.Trim()}";
        if (ThemeManager.ApplyAccent(normalized))
        {
            AccentHex = normalized;
            _settings.AccentHex = normalized;
            _settingsService.Save(_settings);
            StatusBanner = $"Accent color updated to {normalized}.";
        }
        else
        {
            StatusBanner = $"Invalid hex color: {hex}";
        }
    }

    [RelayCommand]
    private void SaveGeneralSettings()
    {
        _settings.CatalogUrl = CatalogUrl.Trim();
        _settings.PackagesDirectory = PackagesDirectory.Trim();
        _settings.DefaultWwwRoot = DefaultWwwRoot.Trim();
        _settingsService.Save(_settings);
        StatusBanner = "Settings saved.";
    }

    [RelayCommand]
    private void AddLocalSite()
    {
        string domain = NewSiteDomain.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(domain))
        {
            StatusBanner = "Enter a local domain name (e.g. shop.test).";
            return;
        }

        var site = new LocalSite
        {
            Domain = domain,
            DocumentRoot = string.IsNullOrWhiteSpace(NewSiteRoot)
                ? Path.Combine(DefaultWwwRoot, domain)
                : NewSiteRoot.Trim(),
            Port = NewSitePort > 0 ? NewSitePort : 80,
            SslEnabled = NewSiteSsl,
            Mode = "Static / PHP"
        };

        Sites.Insert(0, site);
        _settings.Sites.Insert(0, site);
        _settingsService.Save(_settings);

        NewSiteDomain = string.Empty;
        StatusBanner = $"Added local site {site.Domain} → {site.DocumentRoot}";
    }

    [RelayCommand]
    private void RemoveLocalSite(LocalSite? site)
    {
        if (site is null) return;
        Sites.Remove(site);
        _settings.Sites.Remove(site);
        _settingsService.Save(_settings);
        StatusBanner = $"Removed site {site.Domain}.";
    }

    [RelayCommand]
    private void ToggleSiteSsl(LocalSite? site)
    {
        if (site is null) return;
        site.SslEnabled = !site.SslEnabled;
        _settingsService.Save(_settings);
        StatusBanner = $"{site.Domain}: Local SSL {(site.SslEnabled ? "enabled (HTTPS)" : "disabled (HTTP)")}.";
    }

    [RelayCommand]
    private void OpenSiteInBrowser(LocalSite? site)
    {
        if (site is null) return;
        BrowserUrl = site.PreviewUrl;
        ActiveSection = "Browser";
        NavigateBrowserRequested?.Invoke(BrowserUrl);
        StatusBanner = $"Opened {BrowserUrl} in BlackBoard Browser (F12 for DevTools).";
    }

    [RelayCommand]
    private void OpenSiteFolder(LocalSite? site)
    {
        if (site is null) return;
        try
        {
            if (!Directory.Exists(site.DocumentRoot))
                Directory.CreateDirectory(site.DocumentRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", site.DocumentRoot) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusBanner = $"Could not open folder: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ImportManualPackage(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string name = Path.GetFileNameWithoutExtension(filePath);
        var server = new ServerItem
        {
            Name = name,
            Version = "Manual",
            Category = "Custom",
            Port = 8081,
            ExecutablePath = filePath,
            IsInstalled = true,
            Status = "Installed"
        };
        Servers.Add(server);
        _settings.Servers.Add(server);
        _settingsService.Save(_settings);
        StatusBanner = $"Imported manual package: {name}";
    }

    private void LoadManifestIntoCollection(CatalogManifest manifest)
    {
        CatalogPackages.Clear();
        foreach (var pkg in manifest.Packages)
            CatalogPackages.Add(pkg);
        CatalogUpdatedAt = string.IsNullOrWhiteSpace(manifest.UpdatedAt) ? "Bundled" : manifest.UpdatedAt;
    }

    private void ApplyPortFilter()
    {
        Ports.Clear();
        string q = SearchQuery.Trim();
        IEnumerable<PortInfo> filtered = _allPorts;
        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(p =>
                p.Port.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var item in filtered) Ports.Add(item);
        ActivePortCount = _allPorts.Count;
    }
}
