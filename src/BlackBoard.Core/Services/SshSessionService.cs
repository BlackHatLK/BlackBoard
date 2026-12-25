using System.Text;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace BlackBoard.Core.Services;

public sealed class SshSessionService : IDisposable
{
    // Strips ANSI CSI / OSC / control escape sequences so WPF terminal output stays crisp
    private static readonly Regex AnsiRegex = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.Compiled);

    private SshClient? _sshClient;
    private SftpClient? _sftpClient;
    private ShellStream? _shellStream;
    private CancellationTokenSource? _readCts;

    public bool IsConnected => _sshClient?.IsConnected == true && _sftpClient?.IsConnected == true;
    public string ConnectedHostLabel { get; private set; } = string.Empty;

    public event Action<string>? TerminalOutputReceived;
    public event Action<bool, string>? ConnectionStateChanged;

    public async Task<(bool Success, string Message, string InitialRemotePath)> ConnectAsync(
        string host,
        int port,
        string username,
        string? password,
        string? privateKeyPath,
        string? keyPassphrase,
        CancellationToken ct = default)
    {
        Disconnect();

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username))
            return (false, "Host and Username are required.", "/");

        port = port is > 0 and <= 65535 ? port : 22;

        try
        {
            var authMethods = new List<AuthenticationMethod>();

            if (!string.IsNullOrWhiteSpace(privateKeyPath) && File.Exists(privateKeyPath))
            {
                var keyFile = string.IsNullOrEmpty(keyPassphrase)
                    ? new PrivateKeyFile(privateKeyPath)
                    : new PrivateKeyFile(privateKeyPath, keyPassphrase);
                authMethods.Add(new PrivateKeyAuthenticationMethod(username, keyFile));
            }

            if (!string.IsNullOrEmpty(password))
            {
                authMethods.Add(new PasswordAuthenticationMethod(username, password));
                var kbAuth = new KeyboardInteractiveAuthenticationMethod(username);
                kbAuth.AuthenticationPrompt += (_, e) =>
                {
                    foreach (var prompt in e.Prompts)
                        prompt.Response = password;
                };
                authMethods.Add(kbAuth);
            }

            if (authMethods.Count == 0)
                return (false, "Provide either a Password or a Private Key file.", "/");

            var connInfo = new ConnectionInfo(host.Trim(), port, username.Trim(), authMethods.ToArray())
            {
                Timeout = TimeSpan.FromSeconds(15)
            };

            string initialPath = "/";

            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                var ssh = new SshClient(connInfo);
                var sftp = new SftpClient(connInfo);

                try
                {
                    ssh.Connect();
                    sftp.Connect();
                    initialPath = string.IsNullOrWhiteSpace(sftp.WorkingDirectory) ? "/" : sftp.WorkingDirectory;

                    var shell = ssh.CreateShellStream("xterm", 120, 36, 800, 600, 4096);

                    _sshClient = ssh;
                    _sftpClient = sftp;
                    _shellStream = shell;
                }
                catch
                {
                    try { ssh.Dispose(); } catch { }
                    try { sftp.Dispose(); } catch { }
                    throw;
                }
            }, ct);

            ConnectedHostLabel = $"{username.Trim()}@{host.Trim()}:{port}";
            StartShellReader();
            ConnectionStateChanged?.Invoke(true, $"Connected to {ConnectedHostLabel}");
            return (true, $"Connected to {ConnectedHostLabel}", initialPath);
        }
        catch (Exception ex)
        {
            Disconnect();
            return (false, $"SSH connection failed: {ex.Message}", "/");
        }
    }

    public void SendCommand(string command)
    {
        if (_shellStream is null || !IsConnected) return;
        try
        {
            _shellStream.WriteLine(command);
            _shellStream.Flush();
        }
        catch (Exception ex)
        {
            TerminalOutputReceived?.Invoke($"\n[Write error: {ex.Message}]\n");
        }
    }

    public void SendControlC()
    {
        if (_shellStream is null || !IsConnected) return;
        try
        {
            _shellStream.WriteByte(3); // ETX (Ctrl+C)
            _shellStream.Flush();
        }
        catch { }
    }

    public async Task<List<RemoteFileItem>> ListRemoteDirectoryAsync(string remotePath)
    {
        var items = new List<RemoteFileItem>();
        if (_sftpClient is null || !_sftpClient.IsConnected) return items;

        return await Task.Run(() =>
        {
            string normalized = NormalizeRemotePath(remotePath);
            if (normalized != "/")
            {
                items.Add(new RemoteFileItem
                {
                    Name = "..",
                    FullPath = GetRemoteParent(normalized),
                    IsDirectory = true,
                    IsParentLink = true
                });
            }

            var entries = _sftpClient.ListDirectory(normalized)
                .Where(e => e.Name is not "." and not "..")
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

            foreach (ISftpFile entry in entries)
            {
                items.Add(new RemoteFileItem
                {
                    Name = entry.Name,
                    FullPath = entry.FullName,
                    IsDirectory = entry.IsDirectory,
                    SizeBytes = entry.Length,
                    ModifiedUtc = entry.LastWriteTimeUtc,
                    Permissions = FormatPermissions(entry.Attributes)
                });
            }

            return items;
        });
    }

    public async Task UploadAsync(string localPath, string remoteDirectory, Action<string>? progress = null)
    {
        if (_sftpClient is null || !_sftpClient.IsConnected)
            throw new InvalidOperationException("Not connected to SFTP.");

        await Task.Run(() =>
        {
            if (Directory.Exists(localPath))
            {
                string folderName = Path.GetFileName(localPath.TrimEnd(Path.DirectorySeparatorChar));
                string targetRemoteDir = CombineRemote(remoteDirectory, folderName);
                UploadDirectoryRecursive(_sftpClient, localPath, targetRemoteDir, progress);
            }
            else if (File.Exists(localPath))
            {
                string remoteFile = CombineRemote(remoteDirectory, Path.GetFileName(localPath));
                progress?.Invoke($"Uploading {Path.GetFileName(localPath)} → {remoteFile}");
                using var fs = File.OpenRead(localPath);
                _sftpClient.UploadFile(fs, remoteFile, canOverride: true);
            }
        });
    }

    public async Task DownloadAsync(RemoteFileItem remoteItem, string localDirectory, Action<string>? progress = null)
    {
        if (_sftpClient is null || !_sftpClient.IsConnected)
            throw new InvalidOperationException("Not connected to SFTP.");

        await Task.Run(() =>
        {
            Directory.CreateDirectory(localDirectory);
            if (remoteItem.IsDirectory)
            {
                string localTarget = Path.Combine(localDirectory, remoteItem.Name);
                DownloadDirectoryRecursive(_sftpClient, remoteItem.FullPath, localTarget, progress);
            }
            else
            {
                string localFile = Path.Combine(localDirectory, remoteItem.Name);
                progress?.Invoke($"Downloading {remoteItem.Name} → {localFile}");
                using var fs = File.Create(localFile);
                _sftpClient.DownloadFile(remoteItem.FullPath, fs);
            }
        });
    }

    public Task CreateRemoteDirectoryAsync(string remotePath) =>
        Task.Run(() => _sftpClient?.CreateDirectory(remotePath));

    public Task CreateRemoteFileAsync(string remotePath) =>
        Task.Run(() =>
        {
            if (_sftpClient is null) return;
            using var ms = new MemoryStream();
            _sftpClient.UploadFile(ms, remotePath, canOverride: false);
        });

    public Task RenameRemoteAsync(string oldPath, string newPath) =>
        Task.Run(() => _sftpClient?.RenameFile(oldPath, newPath));

    public Task DeleteRemoteAsync(RemoteFileItem item) =>
        Task.Run(() =>
        {
            if (_sftpClient is null) return;
            if (item.IsDirectory) DeleteRemoteDirectoryRecursive(_sftpClient, item.FullPath);
            else _sftpClient.DeleteFile(item.FullPath);
        });

    public Task ChangePermissionsAsync(string remotePath, short octalMode) =>
        Task.Run(() => _sftpClient?.ChangePermissions(remotePath, octalMode));

    public void Disconnect()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;

        try { _shellStream?.Dispose(); } catch { }
        _shellStream = null;

        try
        {
            if (_sftpClient?.IsConnected == true) _sftpClient.Disconnect();
            _sftpClient?.Dispose();
        }
        catch { }
        _sftpClient = null;

        try
        {
            if (_sshClient?.IsConnected == true) _sshClient.Disconnect();
            _sshClient?.Dispose();
        }
        catch { }
        _sshClient = null;

        bool wasConnected = !string.IsNullOrEmpty(ConnectedHostLabel);
        ConnectedHostLabel = string.Empty;
        if (wasConnected)
            ConnectionStateChanged?.Invoke(false, "Disconnected");
    }

    public void Dispose() => Disconnect();

    private void StartShellReader()
    {
        _readCts = new CancellationTokenSource();
        var ct = _readCts.Token;
        var stream = _shellStream;
        if (stream is null) return;

        _ = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            while (!ct.IsCancellationRequested && _sshClient?.IsConnected == true)
            {
                try
                {
                    if (stream.DataAvailable)
                    {
                        int read = await stream.ReadAsync(buffer, ct);
                        if (read > 0)
                        {
                            string raw = Encoding.UTF8.GetString(buffer, 0, read);
                            string cleaned = AnsiRegex.Replace(raw, string.Empty).Replace("\r\n", "\n").Replace("\r", "");
                            if (!string.IsNullOrEmpty(cleaned))
                                TerminalOutputReceived?.Invoke(cleaned);
                        }
                    }
                    else
                    {
                        await Task.Delay(35, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    private static void UploadDirectoryRecursive(SftpClient sftp, string localDir, string remoteDir, Action<string>? progress)
    {
        if (!sftp.Exists(remoteDir)) sftp.CreateDirectory(remoteDir);

        foreach (var file in Directory.GetFiles(localDir))
        {
            string remoteFile = CombineRemote(remoteDir, Path.GetFileName(file));
            progress?.Invoke($"Uploading {Path.GetFileName(file)}...");
            using var fs = File.OpenRead(file);
            sftp.UploadFile(fs, remoteFile, canOverride: true);
        }

        foreach (var dir in Directory.GetDirectories(localDir))
        {
            string name = Path.GetFileName(dir);
            if (WorkspaceFileService.IsIgnoredDirectory(name)) continue;
            UploadDirectoryRecursive(sftp, dir, CombineRemote(remoteDir, name), progress);
        }
    }

    private static void DownloadDirectoryRecursive(SftpClient sftp, string remoteDir, string localDir, Action<string>? progress)
    {
        Directory.CreateDirectory(localDir);
        foreach (var entry in sftp.ListDirectory(remoteDir))
        {
            if (entry.Name is "." or "..") continue;
            if (entry.IsDirectory)
            {
                DownloadDirectoryRecursive(sftp, entry.FullName, Path.Combine(localDir, entry.Name), progress);
            }
            else
            {
                progress?.Invoke($"Downloading {entry.Name}...");
                using var fs = File.Create(Path.Combine(localDir, entry.Name));
                sftp.DownloadFile(entry.FullName, fs);
            }
        }
    }

    private static void DeleteRemoteDirectoryRecursive(SftpClient sftp, string remoteDir)
    {
        foreach (var entry in sftp.ListDirectory(remoteDir))
        {
            if (entry.Name is "." or "..") continue;
            if (entry.IsDirectory) DeleteRemoteDirectoryRecursive(sftp, entry.FullName);
            else sftp.DeleteFile(entry.FullName);
        }
        sftp.DeleteDirectory(remoteDir);
    }

    public static string NormalizeRemotePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        string p = path.Trim().Replace('\\', '/');
        if (!p.StartsWith('/')) p = "/" + p;
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    public static string CombineRemote(string dir, string child)
    {
        string d = NormalizeRemotePath(dir);
        return d == "/" ? "/" + child : $"{d}/{child}";
    }

    public static string GetRemoteParent(string path)
    {
        string p = NormalizeRemotePath(path);
        if (p == "/") return "/";
        int idx = p.LastIndexOf('/');
        return idx <= 0 ? "/" : p[..idx];
    }

    private static string FormatPermissions(SftpFileAttributes a)
    {
        return new string(
        [
            a.OwnerCanRead ? 'r' : '-', a.OwnerCanWrite ? 'w' : '-', a.OwnerCanExecute ? 'x' : '-',
            a.GroupCanRead ? 'r' : '-', a.GroupCanWrite ? 'w' : '-', a.GroupCanExecute ? 'x' : '-',
            a.OthersCanRead ? 'r' : '-', a.OthersCanWrite ? 'w' : '-', a.OthersCanExecute ? 'x' : '-'
        ]);
    }
}
