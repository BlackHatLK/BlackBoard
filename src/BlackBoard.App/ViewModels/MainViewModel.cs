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

    // VS Code-style Site Code Explorer & Editor
    [ObservableProperty] private LocalSite? _selectedCodeSite;
    [ObservableProperty] private string _openFilePath = string.Empty;
    [ObservableProperty] private string _openFileName = "No file selected";
    [ObservableProperty] private string _openFileBreadcrumb = string.Empty;
    [ObservableProperty] private string _openFileLanguage = "PLAIN TEXT";
    [ObservableProperty] private string _editorCursorInfo = "Ln 1, Col 1";
    [ObservableProperty] private string _editorContent = string.Empty;
    [ObservableProperty] private string _editorLineNumbers = "1";
    [ObservableProperty] private bool _isEditorDirty;
    [ObservableProperty] private string _newCodeFileName = string.Empty;
    [ObservableProperty] private string _newItemMode = string.Empty; // "", "File", "Folder", "Rename"
    [ObservableProperty] private string _selectedExplorerFolder = string.Empty;
    [ObservableProperty] private FileTreeNode? _selectedExplorerNode;
    public bool IsCreatingExplorerItem => !string.IsNullOrEmpty(NewItemMode);
    public string NewItemPlaceholder => NewItemMode switch
    {
        "Folder" => "folder-name",
        "Rename" => "new-name",
        _ => "filename.php"
    };

    private bool _isLoadingEditorFile;
    private LocalSite? _pendingSilentShareSite;

    public event Action<string, string, string>? EditorFileLoaded;
    public event Action<string>? EditorThemeChanged;
    public event Action? RequestMonacoSave;
    public event Action<string>? RequestMonacoAction;

    public ObservableCollection<PortInfo> Ports { get; } = [];
    public ObservableCollection<FileTreeNode> SiteFileTree { get; } = [];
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
        SelectedCodeSite = Sites.FirstOrDefault();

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
        LoadCodeSiteTree();
    }

    partial void OnSelectedCodeSiteChanged(LocalSite? value) => LoadCodeSiteTree();

    partial void OnEditorContentChanged(string value)
    {
        UpdateEditorLineNumbers(value);
        if (!_isLoadingEditorFile && !string.IsNullOrEmpty(OpenFilePath))
            IsEditorDirty = true;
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
    }

    [RelayCommand]
    private void OpenCodeExplorer()
    {
        ActiveSidebarMode = "Explorer";
        ActiveSection = "Code";
        if (SelectedCodeSite is null)
            SelectedCodeSite = Sites.FirstOrDefault();
        LoadCodeSiteTree();
    }

    [RelayCommand]
    private void OpenSiteInCodeEditor(LocalSite? site)
    {
        if (site is not null)
            SelectedCodeSite = site;
        ActiveSidebarMode = "Explorer";
        ActiveSection = "Code";
        LoadCodeSiteTree();
    }

    [RelayCommand]
    private void RefreshCodeTree() => LoadCodeSiteTree();

    [RelayCommand]
    private void OpenCodeFile(FileTreeNode? node)
    {
        if (node is null || node.IsDirectory || !File.Exists(node.FullPath)) return;
        LoadFileIntoEditor(node.FullPath);
    }

    [RelayCommand]
    private void SaveOpenFile()
    {
        if (string.IsNullOrWhiteSpace(OpenFilePath)) return;
        RequestMonacoSave?.Invoke();
    }

    public void CommitEditorSave(string latestContent)
    {
        if (string.IsNullOrWhiteSpace(OpenFilePath)) return;
        try
        {
            EditorContent = latestContent;
            File.WriteAllText(OpenFilePath, latestContent);
            IsEditorDirty = false;
            StatusBanner = $"Saved {OpenFileName} ({OpenFilePath}).";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Failed to save {OpenFileName}: {ex.Message}";
        }
    }

    public void MoveExplorerItem(FileTreeNode sourceNode, string? targetDirectory)
    {
        if (SelectedCodeSite is null) return;
        string destDir = string.IsNullOrWhiteSpace(targetDirectory)
            ? SelectedCodeSite.DocumentRoot
            : targetDirectory;

        if (!Directory.Exists(destDir)) return;

        string sourcePath = Path.GetFullPath(sourceNode.FullPath);
        string destPath = Path.GetFullPath(Path.Combine(destDir, sourceNode.Name));

        if (sourcePath.Equals(destPath, StringComparison.OrdinalIgnoreCase))
            return;

        if (sourceNode.IsDirectory &&
            destPath.StartsWith(sourcePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            StatusBanner = "Cannot move a folder into itself.";
            return;
        }

        if (File.Exists(destPath) || Directory.Exists(destPath))
        {
            StatusBanner = $"An item named '{sourceNode.Name}' already exists in the destination folder.";
            return;
        }

        try
        {
            if (sourceNode.IsDirectory)
                Directory.Move(sourcePath, destPath);
            else
            {
                File.Move(sourcePath, destPath);
                if (OpenFilePath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
                    LoadFileIntoEditor(destPath);
            }

            LoadCodeSiteTree();
            string relDest = Path.GetRelativePath(SelectedCodeSite.DocumentRoot, destDir);
            StatusBanner = $"Moved '{sourceNode.Name}' → {(relDest == "." ? SelectedCodeSite.Domain : relDest)}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Move failed: {ex.Message}";
        }
    }

    public void UpdateCursorPosition(int line, int column)
    {
        EditorCursorInfo = $"Ln {line}, Col {column}";
    }

    public void MarkEditorDirty()
    {
        if (!string.IsNullOrEmpty(OpenFilePath))
            IsEditorDirty = true;
    }

    partial void OnNewItemModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsCreatingExplorerItem));
        OnPropertyChanged(nameof(NewItemPlaceholder));
    }

    [RelayCommand]
    private void BeginNewFile()
    {
        NewCodeFileName = string.Empty;
        NewItemMode = "File";
    }

    [RelayCommand]
    private void BeginNewFolder()
    {
        NewCodeFileName = string.Empty;
        NewItemMode = "Folder";
    }

    [RelayCommand]
    private void CancelNewExplorerItem()
    {
        NewCodeFileName = string.Empty;
        NewItemMode = string.Empty;
    }

    [RelayCommand]
    private void RunMonacoAction(string action)
    {
        RequestMonacoAction?.Invoke(action);
    }

    public void SelectExplorerNode(FileTreeNode? node)
    {
        SelectedExplorerNode = node;
        if (node is null) return;
        SelectedExplorerFolder = node.IsDirectory
            ? node.FullPath
            : (Path.GetDirectoryName(node.FullPath) ?? SelectedCodeSite?.DocumentRoot ?? string.Empty);

        if (!node.IsDirectory && File.Exists(node.FullPath))
            LoadFileIntoEditor(node.FullPath);
    }

    [RelayCommand]
    private void BeginRenameExplorerItem(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        if (target is null) return;
        SelectedExplorerNode = target;
        NewCodeFileName = target.Name;
        NewItemMode = "Rename";
    }

    [RelayCommand]
    private void DuplicateExplorerItem(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        if (target is null || target.IsDirectory || !File.Exists(target.FullPath)) return;

        try
        {
            string dir = Path.GetDirectoryName(target.FullPath) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(target.FullPath);
            string ext = Path.GetExtension(target.FullPath);
            string copyPath = Path.Combine(dir, $"{stem}-copy{ext}");
            int n = 2;
            while (File.Exists(copyPath))
                copyPath = Path.Combine(dir, $"{stem}-copy{n++}{ext}");

            File.Copy(target.FullPath, copyPath);
            LoadCodeSiteTree();
            LoadFileIntoEditor(copyPath);
            StatusBanner = $"Duplicated {target.Name} → {Path.GetFileName(copyPath)}";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Duplicate failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void DeleteExplorerItem(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        if (target is null) return;

        try
        {
            if (target.IsDirectory && Directory.Exists(target.FullPath))
                Directory.Delete(target.FullPath, recursive: true);
            else if (File.Exists(target.FullPath))
                File.Delete(target.FullPath);

            if (OpenFilePath.Equals(target.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                OpenFilePath = string.Empty;
                OpenFileName = "No file selected";
            }

            SelectedExplorerNode = null;
            LoadCodeSiteTree();
            StatusBanner = $"Deleted {target.Name}.";
        }
        catch (Exception ex)
        {
            StatusBanner = $"Delete failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RevealExplorerItem(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        string? path = target?.FullPath ?? SelectedCodeSite?.DocumentRoot;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            string arg = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusBanner = $"Could not reveal in Explorer: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyExplorerPath(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        if (target is null) return;
        Clipboard.SetText(target.FullPath);
        StatusBanner = $"Copied path: {target.FullPath}";
    }

    [RelayCommand]
    private void CopyExplorerRelativePath(FileTreeNode? node)
    {
        var target = node ?? SelectedExplorerNode;
        if (target is null || SelectedCodeSite is null) return;
        string rel = Path.GetRelativePath(SelectedCodeSite.DocumentRoot, target.FullPath);
        Clipboard.SetText(rel);
        StatusBanner = $"Copied relative path: {rel}";
    }

    [RelayCommand]
    private void CreateNewCodeFile()
    {
        if (SelectedCodeSite is null) return;
        string name = NewCodeFileName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusBanner = $"Enter a {(NewItemMode == "Folder" ? "folder" : "file")} name.";
            return;
        }

        string baseDir = !string.IsNullOrWhiteSpace(SelectedExplorerFolder) && Directory.Exists(SelectedExplorerFolder)
            ? SelectedExplorerFolder
            : SelectedCodeSite.DocumentRoot;

        try
        {
            if (NewItemMode == "Rename" && SelectedExplorerNode is not null)
            {
                string parentDir = Path.GetDirectoryName(SelectedExplorerNode.FullPath) ?? baseDir;
                string newPath = Path.Combine(parentDir, name);
                if (SelectedExplorerNode.IsDirectory)
                    Directory.Move(SelectedExplorerNode.FullPath, newPath);
                else
                {
                    File.Move(SelectedExplorerNode.FullPath, newPath);
                    if (OpenFilePath.Equals(SelectedExplorerNode.FullPath, StringComparison.OrdinalIgnoreCase))
                        LoadFileIntoEditor(newPath);
                }
                StatusBanner = $"Renamed to '{name}'.";
            }
            else if (NewItemMode == "Folder")
            {
                Directory.CreateDirectory(baseDir);
                string target = Path.Combine(baseDir, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(target);
                StatusBanner = $"Created folder '{name}' in {SelectedCodeSite.Domain}.";
            }
            else
            {
                Directory.CreateDirectory(baseDir);
                string target = Path.Combine(baseDir, name.Replace('/', Path.DirectorySeparatorChar));
                string? parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (!File.Exists(target)) File.WriteAllText(target, string.Empty);
                LoadFileIntoEditor(target);
                StatusBanner = $"Created file '{name}' in {SelectedCodeSite.Domain}.";
            }

            NewCodeFileName = string.Empty;
            NewItemMode = string.Empty;
            LoadCodeSiteTree();
        }
        catch (Exception ex)
        {
            StatusBanner = $"Operation failed: {ex.Message}";
        }
    }

    private void LoadCodeSiteTree()
    {
        SiteFileTree.Clear();
        if (SelectedCodeSite is null) return;

        try { SiteScaffoldService.EnsureStarterPage(SelectedCodeSite); } catch { }

        var nodes = WorkspaceFileService.LoadTree(SelectedCodeSite.DocumentRoot);
        foreach (var n in nodes) SiteFileTree.Add(n);

        // Auto-open index.php or index.html if nothing from this site is open yet
        if (string.IsNullOrEmpty(OpenFilePath) ||
            !OpenFilePath.StartsWith(SelectedCodeSite.DocumentRoot, StringComparison.OrdinalIgnoreCase))
        {
            var defaultFile = nodes.FirstOrDefault(n => !n.IsDirectory &&
                (n.Name.Equals("index.php", StringComparison.OrdinalIgnoreCase) ||
                 n.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase)))
                ?? nodes.FirstOrDefault(n => !n.IsDirectory);

            if (defaultFile is not null)
                LoadFileIntoEditor(defaultFile.FullPath);
            else
            {
                OpenFilePath = string.Empty;
                OpenFileName = "No file selected";
                _isLoadingEditorFile = true;
                EditorContent = string.Empty;
                _isLoadingEditorFile = false;
                IsEditorDirty = false;
            }
        }
    }

    private void LoadFileIntoEditor(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length > 1024 * 1024)
            {
                StatusBanner = $"File {info.Name} is too large to edit in-app (>1 MB).";
                return;
            }

            _isLoadingEditorFile = true;
            OpenFilePath = fullPath;
            OpenFileName = info.Name;
            string lang = DetectMonacoLanguage(info.Name);
            OpenFileLanguage = lang.ToUpperInvariant();
            OpenFileBreadcrumb = SelectedCodeSite is not null
                ? $"{SelectedCodeSite.Domain}  ›  {Path.GetRelativePath(SelectedCodeSite.DocumentRoot, fullPath).Replace("\\", "  ›  ")}"
                : info.Name;
            EditorContent = File.ReadAllText(fullPath);
            IsEditorDirty = false;
            _isLoadingEditorFile = false;
            EditorFileLoaded?.Invoke(EditorContent, lang, CurrentTheme);
            StatusBanner = $"Editing {info.Name}";
        }
        catch (Exception ex)
        {
            _isLoadingEditorFile = false;
            StatusBanner = $"Could not open file: {ex.Message}";
        }
    }

    private void UpdateEditorLineNumbers(string text)
    {
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') lines++;

        EditorLineNumbers = string.Join(Environment.NewLine, Enumerable.Range(1, Math.Max(1, lines)));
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
        EditorThemeChanged?.Invoke(CurrentTheme);
        StatusBanner = $"Switched to {CurrentTheme} theme.";
    }

    public static string DetectMonacoLanguage(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".php" => "php",
        ".html" or ".htm" => "html",
        ".css" => "css",
        ".scss" => "scss",
        ".js" or ".mjs" or ".jsx" => "javascript",
        ".ts" or ".tsx" => "typescript",
        ".json" => "json",
        ".sql" => "sql",
        ".md" => "markdown",
        ".xml" or ".xaml" or ".csproj" => "xml",
        ".cs" => "csharp",
        ".py" => "python",
        _ => "plaintext"
    };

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
