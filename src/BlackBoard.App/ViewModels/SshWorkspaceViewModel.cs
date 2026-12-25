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
    private readonly List<string> _commandHistory = [];
    private int _historyIndex = -1;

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

    // Interactive SSH Terminal
    [ObservableProperty] private string _terminalOutput = "SSH Terminal ready — enter your server credentials above and click Connect.\n";
    [ObservableProperty] private string _terminalInput = string.Empty;

    // Local Explorer
    [ObservableProperty] private string _localPath = @"C:\www";
    [ObservableProperty] private RemoteFileItem? _selectedLocalItem;
    [ObservableProperty] private LocalSite? _selectedJumpSite;
    [ObservableProperty] private string _localInlineMode = string.Empty; // "", "NewFile", "NewFolder", "Rename"
    [ObservableProperty] private string _localInlineInput = string.Empty;
    public bool IsLocalInlineVisible => !string.IsNullOrEmpty(LocalInlineMode);

    // Remote SFTP Explorer
    [ObservableProperty] private string _remotePath = "/";
    [ObservableProperty] private RemoteFileItem? _selectedRemoteItem;
    [ObservableProperty] private string _remoteInlineMode = string.Empty; // "", "NewFile", "NewFolder", "Rename", "Chmod"
    [ObservableProperty] private string _remoteInlineInput = string.Empty;
    public bool IsRemoteInlineVisible => !string.IsNullOrEmpty(RemoteInlineMode);

    // Transfer Progress
    [ObservableProperty] private bool _isTransferring;
    [ObservableProperty] private string _transferStatus = string.Empty;

    public ObservableCollection<SshProfile> SavedProfiles { get; } = [];
    public ObservableCollection<LocalSite> Sites { get; }
    public ObservableCollection<RemoteFileItem> LocalItems { get; } = [];
    public ObservableCollection<RemoteFileItem> RemoteItems { get; } = [];

    public string ConnectButtonText => IsConnected ? "Disconnect" : (IsConnecting ? "Connecting..." : "Connect");

    public SshWorkspaceViewModel(
        AppSettings settings,
        SettingsService settingsService,
        ObservableCollection<LocalSite> sites,
        Action<string> setStatus)
    {
        _settings = settings;
        _settingsService = settingsService;
        Sites = sites;
        _setStatus = setStatus;

        foreach (var p in settings.SshProfiles) SavedProfiles.Add(p);

        string initialLocal = sites.FirstOrDefault()?.DocumentRoot ?? settings.DefaultWwwRoot;
        if (!string.IsNullOrWhiteSpace(initialLocal))
            LocalPath = initialLocal;

        _ssh.TerminalOutputReceived += text =>
            Application.Current?.Dispatcher.Invoke(() =>
            {
                TerminalOutput += text;
                if (TerminalOutput.Length > 30000)
                    TerminalOutput = TerminalOutput[^24000..];
            });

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
            _ssh.Disconnect();
            RemoteItems.Clear();
            TerminalOutput += "\n[Disconnected]\n";
            _setStatus("SSH session disconnected.");
            return;
        }

        if (IsConnecting) return;

        IsConnecting = true;
        ConnectionStatus = $"Connecting to {Username}@{Host}:{Port}...";
        TerminalOutput += $"\nConnecting to {Username}@{Host}:{Port}...\n";

        var (ok, msg, initialRemote) = await _ssh.ConnectAsync(Host, Port, Username, Password, PrivateKeyPath, null);
        IsConnecting = false;
        ConnectionStatus = msg;
        _setStatus(msg);

        if (ok)
        {
            IsConnected = true;
            RemotePath = initialRemote;
            await RefreshRemoteAsync();
        }
        else
        {
            TerminalOutput += $"[Error] {msg}\n";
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

    // ────────────────────────── INTERACTIVE SSH TERMINAL ──────────────────────────

    [RelayCommand]
    private void SendTerminalCommand()
    {
        if (!IsConnected)
        {
            _setStatus("Connect to an SSH server first.");
            return;
        }

        string cmd = TerminalInput;
        TerminalInput = string.Empty;

        if (!string.IsNullOrWhiteSpace(cmd))
        {
            _commandHistory.Add(cmd);
            _historyIndex = _commandHistory.Count;
        }

        _ssh.SendCommand(cmd);
    }

    public void RecallHistory(int delta)
    {
        if (_commandHistory.Count == 0) return;
        _historyIndex = Math.Clamp(_historyIndex + delta, 0, _commandHistory.Count);
        TerminalInput = _historyIndex < _commandHistory.Count ? _commandHistory[_historyIndex] : string.Empty;
    }

    [RelayCommand]
    private void SendCtrlC() => _ssh.SendControlC();

    [RelayCommand]
    private void ClearTerminal() => TerminalOutput = string.Empty;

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
        try
        {
            if (SelectedLocalItem.IsDirectory) Directory.Delete(SelectedLocalItem.FullPath, recursive: true);
            else File.Delete(SelectedLocalItem.FullPath);
            RefreshLocal();
            _setStatus($"Deleted local '{SelectedLocalItem.Name}'.");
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

    // ────────────────────────── REMOTE SFTP EXPLORER ──────────────────────────

    [RelayCommand]
    private async Task RefreshRemoteAsync()
    {
        RemoteItems.Clear();
        if (!IsConnected) return;

        try
        {
            RemotePath = SshSessionService.NormalizeRemotePath(RemotePath);
            var list = await _ssh.ListRemoteDirectoryAsync(RemotePath);
            foreach (var item in list) RemoteItems.Add(item);
        }
        catch (Exception ex)
        {
            _setStatus($"SFTP list error: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task NavigateRemoteUpAsync()
    {
        if (!IsConnected) return;
        RemotePath = SshSessionService.GetRemoteParent(RemotePath);
        await RefreshRemoteAsync();
    }

    public async Task ActivateRemoteItemAsync(RemoteFileItem? item)
    {
        if (item is null || !IsConnected) return;
        if (item.IsDirectory)
        {
            RemotePath = item.FullPath;
            await RefreshRemoteAsync();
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
        RemoteInlineMode = mode;
        RemoteInlineInput = mode switch
        {
            "Rename" => SelectedRemoteItem?.Name ?? string.Empty,
            "Chmod" => "755",
            _ => string.Empty
        };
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
            else if (mode == "Chmod" && SelectedRemoteItem is { IsParentLink: false })
            {
                short modeOctal = Convert.ToInt16(val, 8);
                await _ssh.ChangePermissionsAsync(SelectedRemoteItem.FullPath, modeOctal);
            }

            await RefreshRemoteAsync();
            _setStatus($"Remote {mode} completed ({val}).");
        }
        catch (Exception ex)
        {
            _setStatus($"Remote {mode} failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteRemoteSelectedAsync()
    {
        if (!IsConnected || SelectedRemoteItem is null || SelectedRemoteItem.IsParentLink) return;
        try
        {
            string name = SelectedRemoteItem.Name;
            await _ssh.DeleteRemoteAsync(SelectedRemoteItem);
            await RefreshRemoteAsync();
            _setStatus($"Deleted remote '{name}'.");
        }
        catch (Exception ex)
        {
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
            await RefreshRemoteAsync();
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

    public void Dispose() => _ssh.Dispose();
}
