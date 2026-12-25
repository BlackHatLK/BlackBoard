using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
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
    private readonly ServerProcessManager _processManager;
    private readonly HostsFileService _hostsService;
    private readonly LocalSiteHostService _localSiteHost;
    private readonly CloudflareTunnelService _tunnelService;
    private readonly MariaDbService _mariaDbService = new();
    private readonly PhpMyAdminService _phpMyAdminService = new();
    private readonly AppSettings _settings;
    private List<PortInfo> _allPorts;
    private List<CatalogPackage> _allCatalogPackages = [];

    [ObservableProperty] private string _activeSection = "Dashboard";
    [ObservableProperty] private string _activeSidebarMode = "Dashboard";
    [ObservableProperty] private string _activeCatalogTab = "Available";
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
    [ObservableProperty] private bool _showAllPorts;
    [ObservableProperty] private string _portFilterButtonText = "Show All Windows Ports";
    [ObservableProperty] private int _installedCount;
    [ObservableProperty] private int _availableCount;
    [ObservableProperty] private int _updateCount;

    // Customer Live Share (Cloudflare Tunnel)
    [ObservableProperty] private LocalSite? _selectedShareSite;
    [ObservableProperty] private bool _isTunnelRunning;
    [ObservableProperty] private bool _isTunnelStarting;
    [ObservableProperty] private bool _hasTunnelUrl;
    [ObservableProperty] private bool _isCloudflaredInstalled;
    [ObservableProperty] private string _tunnelPublicUrl = string.Empty;
    [ObservableProperty] private string _tunnelStatusText = "Not sharing — select a local site and click Start Live Share.";
    [ObservableProperty] private string _tunnelLogText = string.Empty;

    // New Local Site inputs
    [ObservableProperty] private string _newSiteDomain = string.Empty;
    [ObservableProperty] private string _newSiteRoot = @"C:\www\new-project";
    [ObservableProperty] private int _newSitePort = 80;
    [ObservableProperty] private bool _newSiteSsl = true;

    // VS Code IDE Workspace (Multi-Tab Monaco Editor, Explorer, Search in Files, Quick Open & Terminal)
    public IdeWorkspaceViewModel Ide { get; }

    // SSH Terminal + Dual Local/Remote SFTP Workspace
    public SshWorkspaceViewModel Ssh { get; }

    private LocalSite? _pendingSilentShareSite;
    private bool _pendingOpenPhpMyAdmin;
    private string? _pendingPhpMyAdminDbName;
    private string _lastNonBrowserSection = "Dashboard";
    private string _lastNonBrowserSidebarMode = "Dashboard";
    [ObservableProperty] private string _browserBackTooltip = "Back to Dashboard";

    // MariaDB Database Manager
    [ObservableProperty] private bool _isMariaDbInstalled;
    [ObservableProperty] private bool _isMariaDbRunning;
    [ObservableProperty] private string _mariaDbStatusText = "MariaDB not installed";
    [ObservableProperty] private bool _isAddingDatabase;
    [ObservableProperty] private string _newDatabaseName = string.Empty;
    [ObservableProperty] private MariaDatabaseInfo? _selectedDatabase;
    [ObservableProperty] private string _sqlQueryText = "SHOW TABLES;";
    [ObservableProperty] private string _sqlResultOutput = string.Empty;

    public ObservableCollection<PortInfo> Ports { get; } = [];
    public ObservableCollection<MariaDatabaseInfo> MariaDatabases { get; } = [];
    public ObservableCollection<string> SelectedDatabaseTables { get; } = [];
    public ObservableCollection<CatalogPackage> InstalledPackages { get; } = [];
    public ObservableCollection<CatalogPackage> AvailablePackages { get; } = [];
    public ObservableCollection<CatalogPackage> UpdatePackages { get; } = [];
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
    public event Action<string>? OpenAddSiteDialogRequested;

    public MainViewModel(
        SettingsService settingsService,
        PortScanner portScanner,
        PackageCatalogService catalogService,
        PackageDownloaderService downloaderService,
        ServerProcessManager processManager,
        HostsFileService hostsService,
        LocalSiteHostService localSiteHost,
        CloudflareTunnelService tunnelService,
        AppSettings settings,
        List<PortInfo> initialPorts,
        CatalogManifest initialManifest,
        string catalogMessage)
    {
        _settingsService = settingsService;
        _portScanner = portScanner;
        _catalogService = catalogService;
        _downloaderService = downloaderService;
        _processManager = processManager;
        _hostsService = hostsService;
        _localSiteHost = localSiteHost;
        _tunnelService = tunnelService;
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
        SelectedShareSite = Sites.FirstOrDefault();

        Ide = new IdeWorkspaceViewModel(
            Sites,
            msg => StatusBanner = msg,
            site => OpenSiteInBrowser(site),
            () => CurrentTheme,
            () => AccentHex);
        Ide.RequestFocusEditor += () => ActiveSection = "Code";

        Ssh = new SshWorkspaceViewModel(
            settings,
            settingsService,
            Sites,
            msg => StatusBanner = msg);

        _tunnelService.StageChanged += stage =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsTunnelStarting = true;
                TunnelStatusText = stage;
                StatusBanner = stage;
            });

        _tunnelService.PublicUrlReady += url =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsTunnelStarting = false;
                HasTunnelUrl = true;
                TunnelPublicUrl = url;
                TunnelStatusText = $"Live! Anyone with this link can view {SelectedShareSite?.Domain} in real time:";
                try { Clipboard.SetText(url); } catch { }
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
                StatusBanner = $"Live Share ready & opened (copied): {url}";
            });

        _tunnelService.LogReceived += line =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                TunnelLogText = string.IsNullOrEmpty(TunnelLogText)
                    ? line
                    : $"{TunnelLogText}{Environment.NewLine}{line}";
                if (TunnelLogText.Length > 4000)
                    TunnelLogText = TunnelLogText[^3500..];
            });

        _tunnelService.TunnelStopped += () =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsTunnelRunning = false;
                IsTunnelStarting = false;
                HasTunnelUrl = false;
                TunnelPublicUrl = string.Empty;
                TunnelStatusText = "Live sharing stopped.";
            });

        LoadManifestIntoCollections(initialManifest);
        RefreshCloudflaredStatus();
        ActiveCatalogTab = InstalledCount > 0 ? "Installed" : "Available";
        ApplyPortFilter();
        Ide.EnsureSiteLoaded();
        _ = RefreshDatabasesAsync();
    }

    partial void OnActiveSectionChanging(string? oldValue, string newValue)
    {
        if (newValue == "Browser" && !string.IsNullOrWhiteSpace(oldValue) && oldValue != "Browser")
        {
            _lastNonBrowserSection = oldValue;
            _lastNonBrowserSidebarMode = ActiveSidebarMode;
            BrowserBackTooltip = $"Back to {oldValue}";
        }
    }

    partial void OnSelectedDatabaseChanged(MariaDatabaseInfo? value)
    {
        _ = LoadSelectedDatabaseTablesAsync();
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplyPortFilter();
        RebuildCatalogTabs();
    }

    [RelayCommand]
    private void SelectSection(string section)
    {
        ActiveSection = section;
        ActiveSidebarMode = section == "Code" ? "Explorer" : "Dashboard";
        if (section == "Code")
            Ide.EnsureSiteLoaded();
    }

    [RelayCommand]
    private void NavigateBackFromBrowser()
    {
        string targetSection = string.IsNullOrWhiteSpace(_lastNonBrowserSection) || _lastNonBrowserSection == "Browser"
            ? "Dashboard"
            : _lastNonBrowserSection;

        ActiveSidebarMode = targetSection == "Code"
            ? "Explorer"
            : (string.IsNullOrWhiteSpace(_lastNonBrowserSidebarMode) ? "Dashboard" : _lastNonBrowserSidebarMode);
        ActiveSection = targetSection;

        if (targetSection == "Code")
            Ide.EnsureSiteLoaded();
    }

    [RelayCommand]
    private void OpenCodeExplorer()
    {
        ActiveSidebarMode = "Explorer";
        ActiveSection = "Code";
        Ide.EnsureSiteLoaded();
    }

    [RelayCommand]
    private void OpenSiteInCodeEditor(LocalSite? site)
    {
        ActiveSidebarMode = "Explorer";
        ActiveSection = "Code";
        Ide.OpenSite(site);
    }

    [RelayCommand]
    private void SelectCatalogTab(string tab)
    {
        ActiveSection = "Servers";
        ActiveCatalogTab = tab;
    }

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
        LoadManifestIntoCollections(manifest);
        StatusBanner = msg;
    }

    [RelayCommand]
    private void DownloadCatalogPackage(CatalogPackage? package)
    {
        if (package is null) return;
        if (package.IsRunning)
            _processManager.Stop(package);

        DownloadPackageRequested?.Invoke(package, PackagesDirectory, _downloaderService);
    }

    public void NotifyPackageInstalled(CatalogPackage package, string installedPath)
    {
        PackageCatalogService.MarkInstalledPackages(_allCatalogPackages, PackagesDirectory);
        _processManager.AutoStartRequiredServers(_allCatalogPackages, Sites);
        RebuildCatalogTabs();
        RefreshCloudflaredStatus();

        if (package.Id.Equals("cloudflared", StringComparison.OrdinalIgnoreCase) && _pendingSilentShareSite is not null)
        {
            var siteToShare = _pendingSilentShareSite;
            _pendingSilentShareSite = null;
            OpenSiteLiveShare(siteToShare);
            return;
        }

        if (package.Id.Equals("mariadb", StringComparison.OrdinalIgnoreCase))
            _ = RefreshDatabasesAsync();

        if (_pendingOpenPhpMyAdmin &&
            (package.Id.Equals("phpmyadmin", StringComparison.OrdinalIgnoreCase) ||
             package.Id.StartsWith("php", StringComparison.OrdinalIgnoreCase)))
        {
            string? targetDb = _pendingPhpMyAdminDbName;
            _pendingOpenPhpMyAdmin = false;
            _pendingPhpMyAdminDbName = null;
            _ = OpenPhpMyAdminByNameAsync(targetDb);
            return;
        }

        ActiveCatalogTab = "Installed";
        StatusBanner = $"Installed {package.Name} v{package.Version} → {installedPath}";
    }

    [RelayCommand]
    private async Task ToggleServerRunAsync(CatalogPackage? package)
    {
        if (package is null) return;

        var (_, message) = package.IsRunning
            ? _processManager.Stop(package)
            : _processManager.Start(package);

        StatusBanner = message;
        RebuildCatalogTabs();
        await RefreshPortsAsync();
    }

    [RelayCommand]
    private void OpenServerConfig(CatalogPackage? package)
    {
        if (package is null) return;

        string? configFile = _processManager.FindConfigFile(package);
        if (configFile is not null)
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{configFile}\"") { UseShellExecute = true });
            StatusBanner = $"Opened config: {Path.GetFileName(configFile)}";
        }
        else
        {
            OpenServerFolder(package);
            StatusBanner = $"No default config file found for {package.Name} — opened install folder.";
        }
    }

    [RelayCommand]
    private void OpenServerFolder(CatalogPackage? package)
    {
        if (package is null || string.IsNullOrWhiteSpace(package.InstalledDirectory)) return;
        try
        {
            if (Directory.Exists(package.InstalledDirectory))
                Process.Start(new ProcessStartInfo("explorer.exe", package.InstalledDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusBanner = $"Could not open folder: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task UninstallPackageAsync(CatalogPackage? package)
    {
        if (package is null) return;

        if (package.IsRunning)
            _processManager.Stop(package);

        try
        {
            string pkgBase = Path.Combine(PackagesDirectory, package.Id);
            if (Directory.Exists(pkgBase))
                Directory.Delete(pkgBase, recursive: true);

            PackageCatalogService.MarkInstalledPackages(_allCatalogPackages, PackagesDirectory);
            RebuildCatalogTabs();
            await RefreshPortsAsync();
            StatusBanner = $"Uninstalled {package.Name}.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Failed to uninstall {package.Name}: {ex.Message}";
        }
    }

    public void ShutdownServers()
    {
        Ssh.Dispose();
        Ide.Dispose();
        _phpMyAdminService.Dispose();
        _tunnelService.Stop();
        _processManager.StopAll();
        _localSiteHost.StopAll();
    }

    [RelayCommand]
    private void ToggleShowAllPorts()
    {
        ShowAllPorts = !ShowAllPorts;
        PortFilterButtonText = ShowAllPorts
            ? "Showing All Ports (Filter: BlackBoard Only)"
            : "Show All Windows Ports";
        ApplyPortFilter();
        StatusBanner = ShowAllPorts
            ? $"Showing all {_allPorts.Count} Windows listening ports."
            : $"Showing {Ports.Count} BlackBoard-managed port(s).";
    }

    [RelayCommand]
    private void InstallCloudflared()
    {
        var cfPkg = _allCatalogPackages.FirstOrDefault(p => p.Id.Equals("cloudflared", StringComparison.OrdinalIgnoreCase));
        if (cfPkg is null)
        {
            StatusBanner = "Cloudflare Tunnel package not found in catalog. Click Sync Catalog first.";
            return;
        }
        DownloadCatalogPackage(cfPkg);
    }

    [RelayCommand]
    private void OpenSiteLiveShare(LocalSite? site)
    {
        var target = site ?? SelectedShareSite ?? Sites.FirstOrDefault();
        if (target is null)
        {
            StatusBanner = "Create a local site first before sharing.";
            return;
        }

        SelectedShareSite = target;
        RefreshCloudflaredStatus();

        if (!IsCloudflaredInstalled)
        {
            _pendingSilentShareSite = target;
            StatusBanner = "Installing Cloudflare Tunnel for silent live share...";
            InstallCloudflared();
            return;
        }

        // Run silently in background without changing the current view;
        // once Cloudflare returns the HTTPS URL, it auto-copies & opens in browser!
        StartCustomerShare();
    }

    [RelayCommand]
    private void StartCustomerShare()
    {
        RefreshCloudflaredStatus();
        var site = SelectedShareSite ?? Sites.FirstOrDefault();
        if (site is null)
        {
            StatusBanner = "Create a local site first before sharing with a customer.";
            return;
        }

        SelectedShareSite = site;
        try { SiteScaffoldService.EnsureStarterPage(site); } catch { }
        _localSiteHost.SyncAndStart(Sites, PackagesDirectory);

        TunnelLogText = string.Empty;
        TunnelPublicUrl = string.Empty;

        var (ok, msg) = _tunnelService.StartTunnel(site, PackagesDirectory);
        IsTunnelRunning = ok;
        IsTunnelStarting = ok;
        HasTunnelUrl = false;
        TunnelStatusText = ok ? $"Starting tunnel for {site.Domain} — waiting for Cloudflare HTTPS URL..." : msg;
        StatusBanner = msg;
    }

    [RelayCommand]
    private void StopCustomerShare()
    {
        _tunnelService.Stop();
        IsTunnelRunning = false;
        TunnelPublicUrl = string.Empty;
        TunnelStatusText = "Live sharing stopped.";
        StatusBanner = "Stopped Cloudflare Tunnel.";
    }

    [RelayCommand]
    private void CopyTunnelUrl()
    {
        if (string.IsNullOrWhiteSpace(TunnelPublicUrl)) return;
        Clipboard.SetText(TunnelPublicUrl);
        StatusBanner = $"Copied live link to clipboard: {TunnelPublicUrl}";
    }

    [RelayCommand]
    private void OpenTunnelUrl()
    {
        if (string.IsNullOrWhiteSpace(TunnelPublicUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(TunnelPublicUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusBanner = $"Could not open link: {ex.Message}";
        }
    }

    private void RefreshCloudflaredStatus()
    {
        IsCloudflaredInstalled = _tunnelService.FindCloudflaredExe(PackagesDirectory) is not null;
    }

    // ────────────────────────── MARIADB DATABASE MANAGER ──────────────────────────

    private int GetMariaDbPort()
    {
        var pkg = _allCatalogPackages.FirstOrDefault(p => p.Id.Equals("mariadb", StringComparison.OrdinalIgnoreCase));
        return pkg is { ConfiguredPort: > 0 } ? pkg.ConfiguredPort : 3306;
    }

    [RelayCommand]
    private void ToggleAddDatabase()
    {
        IsAddingDatabase = !IsAddingDatabase;
        if (IsAddingDatabase) NewDatabaseName = string.Empty;
    }

    [RelayCommand]
    private void InstallMariaDb()
    {
        var mariaPkg = _allCatalogPackages.FirstOrDefault(p => p.Id.Equals("mariadb", StringComparison.OrdinalIgnoreCase));
        if (mariaPkg is null)
        {
            StatusBanner = "MariaDB package not found in catalog. Click Sync Catalog first.";
            return;
        }
        DownloadCatalogPackage(mariaPkg);
    }

    [RelayCommand]
    private async Task StartMariaDbAsync()
    {
        var mariaPkg = _allCatalogPackages.FirstOrDefault(p => p.Id.Equals("mariadb", StringComparison.OrdinalIgnoreCase));
        if (mariaPkg is null || !mariaPkg.IsInstalled)
        {
            InstallMariaDb();
            return;
        }

        MariaDbStatusText = "Starting MariaDB...";
        StatusBanner = "Initializing & starting MariaDB...";
        var (ok, msg) = await Task.Run(() => _processManager.Start(mariaPkg));
        StatusBanner = msg;

        if (ok)
        {
            // Wait briefly for mariadbd to accept connections on TCP port
            await Task.Delay(1500);
            RebuildCatalogTabs();
            await RefreshPortsAsync();
            await RefreshDatabasesAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshDatabasesAsync()
    {
        IsMariaDbInstalled = _mariaDbService.IsInstalled(PackagesDirectory);
        if (!IsMariaDbInstalled)
        {
            IsMariaDbRunning = false;
            MariaDatabases.Clear();
            MariaDbStatusText = "MariaDB is not installed — click Install MariaDB to get started.";
            return;
        }

        int port = GetMariaDbPort();
        var (ok, dbs, msg) = await _mariaDbService.ListDatabasesAsync(PackagesDirectory, port);
        IsMariaDbRunning = ok;

        MariaDatabases.Clear();
        foreach (var db in dbs) MariaDatabases.Add(db);

        MariaDbStatusText = ok
            ? $"Running on 127.0.0.1:{port} (user: root) • {dbs.Count} database(s)"
            : $"MariaDB installed (port {port}) — stopped or initializing. Click Start MariaDB.";

        if (SelectedDatabase is not null)
            SelectedDatabase = MariaDatabases.FirstOrDefault(d => d.Name.Equals(SelectedDatabase.Name, StringComparison.OrdinalIgnoreCase));
        else if (MariaDatabases.Count > 0)
            SelectedDatabase = MariaDatabases[0];
    }

    [RelayCommand]
    private async Task CreateDatabaseAsync()
    {
        string name = NewDatabaseName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusBanner = "Enter a database name (e.g. myproject_db).";
            return;
        }

        if (!IsMariaDbInstalled)
        {
            InstallMariaDb();
            return;
        }

        if (!IsMariaDbRunning)
            await StartMariaDbAsync();

        var (ok, msg) = await _mariaDbService.CreateDatabaseAsync(PackagesDirectory, name, GetMariaDbPort());
        StatusBanner = msg;
        if (ok)
        {
            NewDatabaseName = string.Empty;
            IsAddingDatabase = false;
            await RefreshDatabasesAsync();
            SelectedDatabase = MariaDatabases.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    [RelayCommand]
    private async Task DropDatabaseAsync(MariaDatabaseInfo? db)
    {
        if (db is null) return;
        var (ok, msg) = await _mariaDbService.DropDatabaseAsync(PackagesDirectory, db.Name, GetMariaDbPort());
        StatusBanner = msg;
        if (ok) await RefreshDatabasesAsync();
    }

    [RelayCommand]
    private void CopyDatabaseConnection(MariaDatabaseInfo? db)
    {
        if (db is null) return;
        Clipboard.SetText(db.ConnectionString);
        StatusBanner = $"Copied connection URL: {db.ConnectionString}";
    }

    [RelayCommand]
    private void InspectDatabase(MariaDatabaseInfo? db)
    {
        if (db is not null) SelectedDatabase = db;
        ActiveSection = "Databases";
        ActiveSidebarMode = "Dashboard";
    }

    [RelayCommand]
    private async Task RunSqlQueryAsync()
    {
        if (string.IsNullOrWhiteSpace(SqlQueryText)) return;
        var (_, output) = await _mariaDbService.ExecuteSqlAsync(
            PackagesDirectory,
            SelectedDatabase?.Name,
            SqlQueryText.Trim(),
            GetMariaDbPort());
        SqlResultOutput = output;
        await RefreshDatabasesAsync();
    }

    [RelayCommand]
    private Task OpenPhpMyAdminAsync(MariaDatabaseInfo? db) => OpenPhpMyAdminByNameAsync(db?.Name);

    private async Task OpenPhpMyAdminByNameAsync(string? dbName)
    {
        // Auto-start MariaDB if installed but currently stopped
        if (IsMariaDbInstalled && !IsMariaDbRunning)
            await StartMariaDbAsync();

        StatusBanner = "Starting phpMyAdmin...";
        var (ok, urlOrError, missingPkgId) = await _phpMyAdminService.EnsureRunningAsync(
            PackagesDirectory,
            GetMariaDbPort(),
            dbName);

        if (!ok && !string.IsNullOrEmpty(missingPkgId))
        {
            var pkg = _allCatalogPackages.FirstOrDefault(p => p.Id.Equals(missingPkgId, StringComparison.OrdinalIgnoreCase));
            if (pkg is not null)
            {
                _pendingOpenPhpMyAdmin = true;
                _pendingPhpMyAdminDbName = dbName;
                StatusBanner = $"Installing {pkg.Name} to open phpMyAdmin...";
                DownloadCatalogPackage(pkg);
                return;
            }
        }

        if (!ok)
        {
            StatusBanner = urlOrError;
            return;
        }

        BrowserUrl = urlOrError;
        ActiveSection = "Browser";
        NavigateBrowserRequested?.Invoke(BrowserUrl);
        await RefreshPortsAsync();
        StatusBanner = string.IsNullOrWhiteSpace(dbName)
            ? $"Opened phpMyAdmin in BlackBoard Browser ({urlOrError})."
            : $"Opened phpMyAdmin for '{dbName}' in BlackBoard Browser.";
    }

    private async Task LoadSelectedDatabaseTablesAsync()
    {
        SelectedDatabaseTables.Clear();
        if (SelectedDatabase is null || !IsMariaDbRunning) return;
        var (ok, tables, _) = await _mariaDbService.ListTablesAsync(PackagesDirectory, SelectedDatabase.Name, GetMariaDbPort());
        if (ok)
        {
            foreach (var t in tables) SelectedDatabaseTables.Add(t);
        }
    }

    [RelayCommand]
    private async Task RefreshPortsAsync()
    {
        _allPorts = await Task.Run(() => _portScanner.GetListeningPorts());
        ApplyPortFilter();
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
        Ide.NotifyThemeChanged();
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
            Ide.NotifyThemeChanged();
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
    private void OpenAddSiteDialog()
    {
        OpenAddSiteDialogRequested?.Invoke(DefaultWwwRoot);
    }

    [RelayCommand]
    private void SyncWindowsHosts()
    {
        var (_, hostMsg) = _hostsService.SyncHosts(Sites);
        var (_, routerMsg) = _localSiteHost.SyncAndStart(Sites, PackagesDirectory);
        StatusBanner = $"{hostMsg} {routerMsg}";
    }

    public void AddCreatedSite(LocalSite site)
    {
        Sites.Insert(0, site);
        _settings.Sites.Insert(0, site);
        _settingsService.Save(_settings);

        string scaffoldNote = string.Empty;
        try
        {
            var (created, filePath) = SiteScaffoldService.EnsureStarterPage(site);
            if (created)
                scaffoldNote = $" • Created {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            scaffoldNote = $" • Could not create index.php ({ex.Message})";
        }

        var (hostsOk, hostsMsg) = _hostsService.SyncHosts(Sites);
        _localSiteHost.SyncAndStart(Sites, PackagesDirectory);

        ActiveSection = "Sites";
        StatusBanner = hostsOk
            ? $"Created {site.Domain} ({site.WebServer} • {site.Runtime}){scaffoldNote} • Live!"
            : $"Created {site.Domain}{scaffoldNote} • {hostsMsg}";
    }

    [RelayCommand]
    private void RemoveLocalSite(LocalSite? site)
    {
        if (site is null) return;
        Sites.Remove(site);
        _settings.Sites.Remove(site);
        _settingsService.Save(_settings);
        _localSiteHost.SyncAndStart(Sites, PackagesDirectory);
        StatusBanner = $"Removed site {site.Domain}.";
    }

    [RelayCommand]
    private void ToggleSiteSsl(LocalSite? site)
    {
        if (site is null) return;
        site.SslEnabled = !site.SslEnabled;
        _settingsService.Save(_settings);

        int idx = Sites.IndexOf(site);
        if (idx >= 0)
        {
            Sites.RemoveAt(idx);
            Sites.Insert(idx, site);
        }

        StatusBanner = $"{site.Domain}: Local SSL {(site.SslEnabled ? "enabled (HTTPS)" : "disabled (HTTP)")}.";
    }

    [RelayCommand]
    private void OpenSiteInBrowser(LocalSite? site)
    {
        if (site is null) return;

        // Ensure starter index.php exists, hosts is mapped, and local HTTP router is listening
        try { SiteScaffoldService.EnsureStarterPage(site); } catch { }
        if (!_hostsService.AreDomainsMapped([site]))
            _hostsService.SyncHosts(Sites);

        _localSiteHost.SyncAndStart(Sites, PackagesDirectory);

        // Built-in router serves HTTP cleanly on the configured port
        string url = $"http://{site.Domain}{(site.Port is 80 or <= 0 ? "" : $":{site.Port}")}";
        BrowserUrl = url;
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
        var manualPkg = new CatalogPackage
        {
            Id = $"custom-{Guid.NewGuid():N}"[..12],
            Name = name,
            Version = "Manual",
            Category = "Custom",
            Description = $"Manually imported package from {filePath}",
            DefaultPort = 8081,
            ConfiguredPort = 8081,
            IsInstalled = true,
            InstalledVersion = "Manual",
            InstalledDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
            ResolvedExecutablePath = filePath
        };
        _allCatalogPackages.Insert(0, manualPkg);
        RebuildCatalogTabs();
        ActiveCatalogTab = "Installed";
        StatusBanner = $"Imported manual package: {name}";
    }

    private void LoadManifestIntoCollections(CatalogManifest manifest)
    {
        _allCatalogPackages = manifest.Packages.ToList();
        CatalogUpdatedAt = string.IsNullOrWhiteSpace(manifest.UpdatedAt) ? "Bundled" : manifest.UpdatedAt;
        RebuildCatalogTabs();
    }

    private void RebuildCatalogTabs()
    {
        InstalledPackages.Clear();
        AvailablePackages.Clear();
        UpdatePackages.Clear();

        string q = SearchQuery.Trim();

        foreach (var pkg in _allCatalogPackages)
        {
            pkg.IsRunning = _processManager.IsRunning(pkg.Id, out int pid);
            pkg.RunningPid = pid;

            bool matches = string.IsNullOrEmpty(q) ||
                           pkg.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           pkg.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           pkg.Description.Contains(q, StringComparison.OrdinalIgnoreCase);

            if (!matches) continue;

            if (pkg.IsInstalled)
            {
                InstalledPackages.Add(pkg);
                if (pkg.HasUpdate)
                    UpdatePackages.Add(pkg);
            }
            else
            {
                AvailablePackages.Add(pkg);
            }
        }

        InstalledCount = _allCatalogPackages.Count(p => p.IsInstalled);
        AvailableCount = _allCatalogPackages.Count(p => !p.IsInstalled);
        UpdateCount = _allCatalogPackages.Count(p => p.HasUpdate);
    }

    private void ApplyPortFilter()
    {
        Ports.Clear();
        string q = SearchQuery.Trim();
        int selfPid = Environment.ProcessId;
        var managedPids = _processManager.GetManagedPids();
        if (_phpMyAdminService.RunningPid is int pmaPid)
            managedPids.Add(pmaPid);

        foreach (var p in _allPorts)
            p.IsBlackBoard = p.Pid == selfPid || managedPids.Contains(p.Pid);

        IEnumerable<PortInfo> filtered = ShowAllPorts
            ? _allPorts
            : _allPorts.Where(p => p.IsBlackBoard);

        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(p =>
                p.Port.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in filtered) Ports.Add(item);
        ActivePortCount = ShowAllPorts ? _allPorts.Count : _allPorts.Count(p => p.IsBlackBoard);
    }
}
