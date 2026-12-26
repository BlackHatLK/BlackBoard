using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackBoard.App.ViewModels;

public sealed partial class SshWorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly SshSessionService _ssh = new();
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly Action<string> _setStatus;
    private readonly Func<string> _getTheme;
    private readonly Func<string> _getAccent;

    private CancellationTokenSource? _remoteListCts;
    private CancellationTokenSource? _connectCts;
    private uint _termCols = 120;
    private uint _termRows = 36;
    private bool _syncingChmod;

    // Login Bar
    [ObservableProperty] private SshProfile? _selectedProfile;
    [ObservableProperty] private string _profileName = "My Server";
    [ObservableProperty] private string _host = string.Empty;
    [ObservableProperty] private int _port = 22;
    [ObservableProperty] private string _username = "root";
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _privateKeyPath = string.Empty;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private string _connectionStatus = "Disconnected";

    // Local Explorer
    [ObservableProperty] private string _localPath = @"C:\www";
    [ObservableProperty] private RemoteFileItem? _selectedLocalItem;
    [ObservableProperty] private LocalSite? _selectedJumpSite;
    [ObservableProperty] private string _localInlineMode = string.Empty; // "", "NewFile", "NewFolder", "Rename"
    [ObservableProperty] private string _localInlineInput = string.Empty;
    public bool IsLocalInlineVisible => !string.IsNullOrEmpty(LocalInlineMode);

    // Remote SFTP Explorer + Directory Cache
    [ObservableProperty] private string _remotePath = "/";
    [ObservableProperty] private RemoteFileItem? _selectedRemoteItem;
    [ObservableProperty] private bool _isRemoteLoading;
    [ObservableProperty] private string _remoteCacheStatus = string.Empty;
    [ObservableProperty] private string _remoteInlineMode = string.Empty; // "", "NewFile", "NewFolder", "Rename"
    [ObservableProperty] private string _remoteInlineInput = string.Empty;
    public bool IsRemoteInlineVisible => !string.IsNullOrEmpty(RemoteInlineMode);

    // Visual Chmod Permissions Panel
    [ObservableProperty] private bool _isChmodVisible;
    [ObservableProperty] private string _chmodTargetName = string.Empty;
    [ObservableProperty] private string _chmodTargetPath = string.Empty;
    [ObservableProperty] private bool _chmodTargetIsDirectory;
    [ObservableProperty] private bool _chmodRecursive;
    [ObservableProperty] private string _chmodOctal = "755";
    [ObservableProperty] private bool _ownerRead = true;
    [ObservableProperty] private bool _ownerWrite = true;
    [ObservableProperty] private bool _ownerExec = true;
    [ObservableProperty] private bool _groupRead = true;
    [ObservableProperty] private bool _groupWrite;
    [ObservableProperty] private bool _groupExec = true;
    [ObservableProperty] private bool _otherRead = true;
    [ObservableProperty] private bool _otherWrite;
    [ObservableProperty] private bool _otherExec = true;

    // Transfer Progress
    [ObservableProperty] private bool _isTransferring;
    [ObservableProperty] private string _transferStatus = string.Empty;

    public ObservableCollection<SshProfile> SavedProfiles { get; } = [];
    public ObservableCollection<LocalSite> Sites { get; }
    public ObservableCollection<RemoteFileItem> LocalItems { get; } = [];
    public ObservableCollection<RemoteFileItem> RemoteItems { get; } = [];

    public string ConnectButtonText => IsConnected ? "Disconnect" : (IsConnecting ? "Cancel..." : "Connect");

    // Events bridged to real-time xterm.js WebView2 in SshWorkspaceControl
    public event Action<string>? TerminalOutputChunk;
    public event Action? TerminalClearRequested;
    public event Action? TerminalFocusRequested;
    public event Action<string, string>? TerminalThemeChanged;

    public SshWorkspaceViewModel(
        AppSettings settings,
        SettingsService settingsService,
        ObservableCollection<LocalSite> sites,
        Action<string> setStatus,
        Func<string> getTheme,
        Func<string> getAccent)
    {
        _settings = settings;
        _settingsService = settingsService;
        Sites = sites;
        _setStatus = setStatus;
        _getTheme = getTheme;
        _getAccent = getAccent;

        foreach (var p in settings.SshProfiles) SavedProfiles.Add(p);

        string initialLocal = sites.FirstOrDefault()?.DocumentRoot ?? settings.DefaultWwwRoot;
        if (!string.IsNullOrWhiteSpace(initialLocal))
            LocalPath = initialLocal;

        _ssh.RawTerminalOutputReceived += chunk => TerminalOutputChunk?.Invoke(chunk);

        _ssh.ConnectionStateChanged += (connected, msg) =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                IsConnected = connected;
                ConnectionStatus = msg;
                OnPropertyChanged(nameof(ConnectButtonText));
            });

        RefreshLocal();
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));
    partial void OnIsConnectingChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));
    partial void OnLocalInlineModeChanged(string value) => OnPropertyChanged(nameof(IsLocalInlineVisible));
    partial void OnRemoteInlineModeChanged(string value) => OnPropertyChanged(nameof(IsRemoteInlineVisible));

    partial void OnOwnerReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOwnerWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOwnerExecChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupExecChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherExecChanged(bool value) => SyncOctalFromCheckboxes();

    partial void OnChmodOctalChanged(string value)
    {
        if (_syncingChmod) return;
        string digits = (value ?? string.Empty).Trim();
        if (digits.Length == 4 && digits[0] == '0') digits = digits[1..];
        if (digits.Length != 3 || digits.Any(c => c < '0' || c > '7')) return;

        _syncingChmod = true;
        try
        {
            int o = digits[0] - '0';
            int g = digits[1] - '0';
            int t = digits[2] - '0';

            OwnerRead = (o & 4) != 0;
            OwnerWrite = (o & 2) != 0;
            OwnerExec = (o & 1) != 0;

            GroupRead = (g & 4) != 0;
            GroupWrite = (g & 2) != 0;
            GroupExec = (g & 1) != 0;

            OtherRead = (t & 4) != 0;
            OtherWrite = (t & 2) != 0;
            OtherExec = (t & 1) != 0;
        }
        finally
        {
            _syncingChmod = false;
        }
    }

    private void SyncOctalFromCheckboxes()
    {
        if (_syncingChmod) return;
        _syncingChmod = true;
        try
        {
            int o = (OwnerRead ? 4 : 0) + (OwnerWrite ? 2 : 0) + (OwnerExec ? 1 : 0);
            int g = (GroupRead ? 4 : 0) + (GroupWrite ? 2 : 0) + (GroupExec ? 1 : 0);
            int t = (OtherRead ? 4 : 0) + (OtherWrite ? 2 : 0) + (OtherExec ? 1 : 0);
            ChmodOctal = $"{o}{g}{t}";
        }
        finally
        {
            _syncingChmod = false;
        }
    }

    public void NotifyThemeChanged() => TerminalThemeChanged?.Invoke(_getTheme(), _getAccent());

    partial void OnSelectedProfileChanged(SshProfile? value)
    {
        if (value is null) return;
        ProfileName = value.Name;
        Host = value.Host;
        Port = value.Port > 0 ? value.Port : 22;
        Username = value.Username;
        PrivateKeyPath = value.PrivateKeyPath;
        if (!string.IsNullOrWhiteSpace(value.RemoteInitialPath)) RemotePath = value.RemoteInitialPath;
        if (!string.IsNullOrWhiteSpace(value.LocalInitialPath) && Directory.Exists(value.LocalInitialPath))
        {
            LocalPath = value.LocalInitialPath;
            RefreshLocal();
        }
    }

    partial void OnSelectedJumpSiteChanged(LocalSite? value)
    {
        if (value is null || string.IsNullOrWhiteSpace(value.DocumentRoot)) return;
        Directory.CreateDirectory(value.DocumentRoot);
        LocalPath = value.DocumentRoot;
        RefreshLocal();
    }

    // ────────────────────────── CONNECTION & PROFILES ──────────────────────────

    [RelayCommand]
    private async Task ToggleConnectAsync()
    {
        if (IsConnected)
        {
            _remoteListCts?.Cancel();
            _ssh.Disconnect();
            RemoteItems.Clear();
            RemoteCacheStatus = string.Empty;
            IsChmodVisible = false;
            TerminalOutputChunk?.Invoke("\r\n\x1b[33m[Disconnected]\x1b[0m\r\n");
            _setStatus("SSH session disconnected.");
            return;
        }

        if (IsConnecting)
        {
            _connectCts?.Cancel();
            return;
        }

        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = new CancellationTokenSource();

        IsConnecting = true;
        ConnectionStatus = $"Connecting to {Username}@{Host}:{Port}...";
        TerminalOutputChunk?.Invoke($"\r\n\x1b[36mConnecting to {Username}@{Host}:{Port}...\x1b[0m\r\n");

        var (ok, msg, initialRemote) = await _ssh.ConnectAsync(
            Host, Port, Username, Password, PrivateKeyPath, null, _termCols, _termRows, _connectCts.Token);

        IsConnecting = false;
        ConnectionStatus = msg;
        _setStatus(msg);

        if (ok)
        {
            IsConnected = true;
            RemotePath = initialRemote;
            TerminalFocusRequested?.Invoke();
            await LoadRemoteDirectoryAsync(forceRefresh: true);
        }
        else
        {
            TerminalOutputChunk?.Invoke($"\x1b[31m[Error] {msg}\x1b[0m\r\n");
        }
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            _setStatus("Enter a Host / IP before saving the SSH profile.");
            return;
        }

        string name = string.IsNullOrWhiteSpace(ProfileName) ? $"{Username}@{Host}" : ProfileName.Trim();
        var existing = SavedProfiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.Host = Host.Trim();
            existing.Port = Port > 0 ? Port : 22;
            existing.Username = Username.Trim();
            existing.PrivateKeyPath = PrivateKeyPath.Trim();
            existing.RemoteInitialPath = RemotePath;
            existing.LocalInitialPath = LocalPath;
        }
        else
        {
            var profile = new SshProfile
            {
                Name = name,
                Host = Host.Trim(),
                Port = Port > 0 ? Port : 22,
                Username = Username.Trim(),
                PrivateKeyPath = PrivateKeyPath.Trim(),
                RemoteInitialPath = RemotePath,
                LocalInitialPath = LocalPath
            };
            SavedProfiles.Add(profile);
            _settings.SshProfiles.Add(profile);
            SelectedProfile = profile;
        }

        _settingsService.Save(_settings);
        _setStatus($"Saved SSH profile '{name}'.");
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (SelectedProfile is null) return;
        string name = SelectedProfile.Name;
        _settings.SshProfiles.Remove(SelectedProfile);
        SavedProfiles.Remove(SelectedProfile);
        SelectedProfile = null;
        _settingsService.Save(_settings);
        _setStatus($"Deleted SSH profile '{name}'.");
    }

    // ────────────────────────── REAL-TIME SSH TERMINAL BRIDGE ──────────────────────────

    public void SendRawTerminalInput(string data)
    {
        if (!IsConnected) return;
        _ssh.SendRaw(data);
    }

    public void ResizeTerminal(int cols, int rows)
    {
        if (cols < 20 || rows < 5) return;
        _termCols = (uint)cols;
        _termRows = (uint)rows;
        _ssh.ResizeTerminal(_termCols, _termRows);
    }

    [RelayCommand]
    private void PasteToTerminal()
    {
        if (!IsConnected) return;
        try
        {
            string text = Clipboard.GetText();
            if (!string.IsNullOrEmpty(text))
            {
                _ssh.SendRaw(text.Replace("\r\n", "\r"));
                TerminalFocusRequested?.Invoke();
            }
        }
        catch { }
    }

    [RelayCommand]
    private void SendCtrlC()
    {
        _ssh.SendControlC();
        TerminalFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearTerminal()
    {
        TerminalClearRequested?.Invoke();
        TerminalFocusRequested?.Invoke();
    }

    // ────────────────────────── LOCAL FILE EXPLORER ──────────────────────────

    [RelayCommand]
    private void RefreshLocal()
    {
        LocalItems.Clear();
        try
        {
            if (string.IsNullOrWhiteSpace(LocalPath) || !Directory.Exists(LocalPath))
                LocalPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var dirInfo = new DirectoryInfo(LocalPath);
            if (dirInfo.Parent is not null)
            {
                LocalItems.Add(new RemoteFileItem
                {
                    Name = "..",
                    FullPath = dirInfo.Parent.FullName,
                    IsDirectory = true,
                    IsParentLink = true
                });
            }

            foreach (var sub in dirInfo.GetDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                LocalItems.Add(new RemoteFileItem
                {
                    Name = sub.Name,
                    FullPath = sub.FullName,
                    IsDirectory = true,
                    ModifiedUtc = sub.LastWriteTimeUtc
                });
            }

            foreach (var file in dirInfo.GetFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                LocalItems.Add(new RemoteFileItem
                {
                    Name = file.Name,
                    FullPath = file.FullName,
                    IsDirectory = false,
                    SizeBytes = file.Length,
                    ModifiedUtc = file.LastWriteTimeUtc
                });
            }
        }
        catch (Exception ex)
        {
            _setStatus($"Local directory error: {ex.Message}");
        }
    }

    [RelayCommand]
    private void NavigateLocalUp()
    {
        var parent = Directory.GetParent(LocalPath);
        if (parent is not null)
        {
            LocalPath = parent.FullName;
            RefreshLocal();
        }
    }

    public void ActivateLocalItem(RemoteFileItem? item)
    {
        if (item is null) return;
        if (item.IsDirectory)
        {
            LocalPath = item.FullPath;
            RefreshLocal();
        }
        else if (IsConnected)
        {
            _ = UploadSelectedAsync();
        }
    }

    [RelayCommand]
    private void BeginLocalInline(string mode)
    {
        if (mode == "Rename" && (SelectedLocalItem is null || SelectedLocalItem.IsParentLink))
        {
            _setStatus("Select a local file or folder to rename.");
            return;
        }
        LocalInlineMode = mode;
        LocalInlineInput = mode == "Rename" ? (SelectedLocalItem?.Name ?? string.Empty) : string.Empty;
    }

    [RelayCommand]
    private void CancelLocalInline()
    {
        LocalInlineMode = string.Empty;
        LocalInlineInput = string.Empty;
    }

    [RelayCommand]
    private void CommitLocalInline()
    {
        string name = LocalInlineInput.Trim();
        string mode = LocalInlineMode;
        CancelLocalInline();
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            if (mode == "NewFolder")
                Directory.CreateDirectory(Path.Combine(LocalPath, name));
            else if (mode == "NewFile")
                File.WriteAllText(Path.Combine(LocalPath, name), string.Empty);
            else if (mode == "Rename" && SelectedLocalItem is { IsParentLink: false })
            {
                string dest = Path.Combine(LocalPath, name);
                if (SelectedLocalItem.IsDirectory) Directory.Move(SelectedLocalItem.FullPath, dest);
                else File.Move(SelectedLocalItem.FullPath, dest);
            }

            RefreshLocal();
            _setStatus($"Local {mode}: {name}");
        }
        catch (Exception ex)
        {
            _setStatus($"Local operation failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void DeleteLocalSelected()
    {
        if (SelectedLocalItem is null || SelectedLocalItem.IsParentLink) return;
        string name = SelectedLocalItem.Name;
        string path = SelectedLocalItem.FullPath;
        bool isDir = SelectedLocalItem.IsDirectory;

        try
        {
            if (isDir)
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                Directory.Delete(path, recursive: true);
            }
            else
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            RefreshLocal();
            _setStatus($"Deleted local '{name}'.");
        }
        catch (Exception ex)
        {
            _setStatus($"Delete failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void RevealLocalSelected()
    {
        string target = SelectedLocalItem is { IsParentLink: false } ? SelectedLocalItem.FullPath : LocalPath;
        try
        {
            string arg = File.Exists(target) ? $"/select,\"{target}\"" : $"\"{target}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true });
        }
        catch { }
    }

    [RelayCommand]
    private void CopyLocalPath()
    {
        string target = SelectedLocalItem is { IsParentLink: false } ? SelectedLocalItem.FullPath : LocalPath;
        Clipboard.SetText(target);
        _setStatus($"Copied local path: {target}");
    }

    // ────────────────────────── CACHED REMOTE SFTP EXPLORER ──────────────────────────

    [RelayCommand]
    private Task RefreshRemoteAsync() => LoadRemoteDirectoryAsync(forceRefresh: true);

    public Task NavigateRemotePathAsync() => LoadRemoteDirectoryAsync(forceRefresh: false);

    private async Task LoadRemoteDirectoryAsync(bool forceRefresh)
    {
        if (!IsConnected)
        {
            RemoteItems.Clear();
            RemoteCacheStatus = string.Empty;
            return;
        }

        _remoteListCts?.Cancel();
        _remoteListCts = new CancellationTokenSource();
        var ct = _remoteListCts.Token;

        string targetPath = SshSessionService.NormalizeRemotePath(RemotePath);
        RemotePath = targetPath;

        // Instant 0ms render from directory cache if available!
        if (!forceRefresh && _ssh.TryGetCachedDirectory(targetPath, out var cachedItems, out var age))
        {
            PopulateRemoteItems(cachedItems);
            int count = cachedItems.Count(i => !i.IsParentLink);
            RemoteCacheStatus = $"Cached • {count} item(s)";

            // Silent stale-while-revalidate if cached entry is older than 45 seconds
            if (age.TotalSeconds > 45)
                _ = RevalidateRemoteInBackgroundAsync(targetPath, ct);
            return;
        }

        IsRemoteLoading = true;
        RemoteCacheStatus = "Loading...";
        try
        {
            var (list, fromCache) = await _ssh.ListRemoteDirectoryAsync(targetPath, forceRefresh, ct);
            if (ct.IsCancellationRequested) return;

            PopulateRemoteItems(list);
            int count = list.Count(i => !i.IsParentLink);
            RemoteCacheStatus = fromCache ? $"Cached • {count} item(s)" : $"Live • {count} item(s)";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            RemoteCacheStatus = "Error";
            _setStatus($"SFTP list error: {ex.Message}");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsRemoteLoading = false;
        }
    }

    private async Task RevalidateRemoteInBackgroundAsync(string targetPath, CancellationToken ct)
    {
        try
        {
            var (fresh, _) = await _ssh.ListRemoteDirectoryAsync(targetPath, forceRefresh: true, ct);
            if (ct.IsCancellationRequested || RemotePath != targetPath) return;

            Application.Current?.Dispatcher.Invoke(() =>
            {
                if (RemotePath != targetPath) return;
                PopulateRemoteItems(fresh);
                int count = fresh.Count(i => !i.IsParentLink);
                RemoteCacheStatus = $"Live • {count} item(s)";
            });
        }
        catch { }
    }

    private void PopulateRemoteItems(List<RemoteFileItem> list)
    {
        RemoteItems.Clear();
        foreach (var item in list) RemoteItems.Add(item);
    }

    [RelayCommand]
    private async Task NavigateRemoteUpAsync()
    {
        if (!IsConnected) return;
        RemotePath = SshSessionService.GetRemoteParent(RemotePath);
        await LoadRemoteDirectoryAsync(forceRefresh: false);
    }

    public async Task ActivateRemoteItemAsync(RemoteFileItem? item)
    {
        if (item is null || !IsConnected) return;
        if (item.IsDirectory)
        {
            RemotePath = item.FullPath;
            await LoadRemoteDirectoryAsync(forceRefresh: false);
        }
        else
        {
            await DownloadSelectedAsync();
        }
    }

    [RelayCommand]
    private void BeginRemoteInline(string mode)
    {
        if (!IsConnected) { _setStatus("Connect to SSH first."); return; }
        IsChmodVisible = false;

        if (mode == "Rename" && (SelectedRemoteItem is null || SelectedRemoteItem.IsParentLink))
        {
            _setStatus("Select a remote file or folder to rename.");
            return;
        }

        RemoteInlineMode = mode;
        RemoteInlineInput = mode == "Rename" ? (SelectedRemoteItem?.Name ?? string.Empty) : string.Empty;
    }

    [RelayCommand]
    private void CancelRemoteInline()
    {
        RemoteInlineMode = string.Empty;
        RemoteInlineInput = string.Empty;
    }

    [RelayCommand]
    private async Task CommitRemoteInlineAsync()
    {
        if (!IsConnected) return;
        string val = RemoteInlineInput.Trim();
        string mode = RemoteInlineMode;
        CancelRemoteInline();
        if (string.IsNullOrWhiteSpace(val)) return;

        try
        {
            if (mode == "NewFolder")
                await _ssh.CreateRemoteDirectoryAsync(SshSessionService.CombineRemote(RemotePath, val));
            else if (mode == "NewFile")
                await _ssh.CreateRemoteFileAsync(SshSessionService.CombineRemote(RemotePath, val));
            else if (mode == "Rename" && SelectedRemoteItem is { IsParentLink: false })
                await _ssh.RenameRemoteAsync(SelectedRemoteItem.FullPath, SshSessionService.CombineRemote(RemotePath, val));

            await LoadRemoteDirectoryAsync(forceRefresh: true);
            _setStatus($"Remote {mode} completed ({val}).");
        }
        catch (Exception ex)
        {
            _setStatus($"Remote {mode} failed: {ex.Message}");
        }
    }

    // ────────────────────────── VISUAL PERMISSIONS (CHMOD) PANEL ──────────────────────────

    [RelayCommand]
    private void OpenChmodPanel()
    {
        if (!IsConnected) { _setStatus("Connect to SSH first."); return; }
        if (SelectedRemoteItem is null || SelectedRemoteItem.IsParentLink)
        {
            _setStatus("Select a remote file or folder to change permissions.");
            return;
        }

        CancelRemoteInline();
        ChmodTargetName = SelectedRemoteItem.Name;
        ChmodTargetPath = SelectedRemoteItem.FullPath;
        ChmodTargetIsDirectory = SelectedRemoteItem.IsDirectory;
        ChmodRecursive = false;
        ChmodOctal = !string.IsNullOrWhiteSpace(SelectedRemoteItem.OctalPermissions)
            ? SelectedRemoteItem.OctalPermissions
            : (SelectedRemoteItem.IsDirectory ? "755" : "644");
        // Ensure checkboxes reflect current mode even if octal matched previous value
        OnChmodOctalChanged(ChmodOctal);
        IsChmodVisible = true;
    }

    [RelayCommand]
    private void ApplyChmodPreset(string octal)
    {
        if (!string.IsNullOrWhiteSpace(octal))
            ChmodOctal = octal.Trim();
    }

    [RelayCommand]
    private void CancelChmod() => IsChmodVisible = false;

    [RelayCommand]
    private async Task CommitChmodAsync()
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(ChmodTargetPath)) return;

        string digits = (ChmodOctal ?? string.Empty).Trim();
        if (digits.Length == 4 && digits[0] == '0') digits = digits[1..];
        if (digits.Length != 3 || digits.Any(c => c < '0' || c > '7') || !short.TryParse(digits, out short mode))
        {
            _setStatus($"Invalid permission mode '{ChmodOctal}'. Use 3 octal digits like 644 or 755.");
            return;
        }

        string path = ChmodTargetPath;
        string name = ChmodTargetName;
        bool recursive = ChmodRecursive && ChmodTargetIsDirectory;
        bool isDir = ChmodTargetIsDirectory;
        IsChmodVisible = false;

        try
        {
            IsRemoteLoading = true;
            await _ssh.ChangePermissionsAsync(path, mode, recursive, isDir);
            await LoadRemoteDirectoryAsync(forceRefresh: true);
            _setStatus($"Updated permissions on '{name}' → {digits}{(recursive ? " (recursive)" : "")}.");
        }
        catch (Exception ex)
        {
            IsRemoteLoading = false;
            _setStatus($"chmod failed on '{name}': {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteRemoteSelectedAsync()
    {
        if (!IsConnected || SelectedRemoteItem is null || SelectedRemoteItem.IsParentLink) return;
        try
        {
            var item = SelectedRemoteItem;
            IsRemoteLoading = true;
            await _ssh.DeleteRemoteAsync(item);
            await LoadRemoteDirectoryAsync(forceRefresh: true);
            _setStatus($"Deleted remote '{item.Name}'.");
        }
        catch (Exception ex)
        {
            IsRemoteLoading = false;
            _setStatus($"Remote delete failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenRemoteFolderInTerminal()
    {
        if (!IsConnected) return;
        string target = SelectedRemoteItem is { IsDirectory: true, IsParentLink: false }
            ? SelectedRemoteItem.FullPath
            : RemotePath;
        _ssh.SendCommand($"cd \"{target}\" && ls -la");
        TerminalFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void CopyRemotePath()
    {
        string target = SelectedRemoteItem is { IsParentLink: false } ? SelectedRemoteItem.FullPath : RemotePath;
        Clipboard.SetText(target);
        _setStatus($"Copied remote path: {target}");
    }

    // ────────────────────────── UPLOAD / DOWNLOAD TRANSFERS ──────────────────────────

    [RelayCommand]
    private async Task UploadSelectedAsync()
    {
        if (!IsConnected) { _setStatus("Connect to SSH first before uploading."); return; }
        if (SelectedLocalItem is null || SelectedLocalItem.IsParentLink)
        {
            _setStatus("Select a local file or folder to upload.");
            return;
        }

        IsTransferring = true;
        TransferStatus = $"Uploading {SelectedLocalItem.Name}...";
        try
        {
            await _ssh.UploadAsync(SelectedLocalItem.FullPath, RemotePath, msg =>
                Application.Current?.Dispatcher.Invoke(() => TransferStatus = msg));
            await LoadRemoteDirectoryAsync(forceRefresh: true);
            TransferStatus = $"Uploaded '{SelectedLocalItem.Name}' → {RemotePath}";
            _setStatus(TransferStatus);
        }
        catch (Exception ex)
        {
            TransferStatus = $"Upload failed: {ex.Message}";
            _setStatus(TransferStatus);
        }
        finally
        {
            IsTransferring = false;
        }
    }

    [RelayCommand]
    private async Task DownloadSelectedAsync()
    {
        if (!IsConnected) { _setStatus("Connect to SSH first before downloading."); return; }
        if (SelectedRemoteItem is null || SelectedRemoteItem.IsParentLink)
        {
            _setStatus("Select a remote file or folder to download.");
            return;
        }

        IsTransferring = true;
        TransferStatus = $"Downloading {SelectedRemoteItem.Name}...";
        try
        {
            await _ssh.DownloadAsync(SelectedRemoteItem, LocalPath, msg =>
                Application.Current?.Dispatcher.Invoke(() => TransferStatus = msg));
            RefreshLocal();
            TransferStatus = $"Downloaded '{SelectedRemoteItem.Name}' → {LocalPath}";
            _setStatus(TransferStatus);
        }
        catch (Exception ex)
        {
            TransferStatus = $"Download failed: {ex.Message}";
            _setStatus(TransferStatus);
        }
        finally
        {
            IsTransferring = false;
        }
    }

    public void Dispose()
    {
        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _remoteListCts?.Cancel();
        _remoteListCts?.Dispose();
        _ssh.Dispose();
    }
}
