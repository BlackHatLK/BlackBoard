using System.Collections.Concurrent;
using System.Text;
using BlackBoard.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace BlackBoard.Core.Services;

public sealed class SshSessionService : IDisposable
{
    private sealed record CachedRemoteDir(List<RemoteFileItem> Items, DateTime CachedAtUtc);

    private readonly ConcurrentDictionary<string, CachedRemoteDir> _dirCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sftpLock = new(1, 1);
    private readonly object _writeLock = new();

    private SshClient? _sshClient;
    private SftpClient? _sftpClient;
    private ShellStream? _shellStream;
    private CancellationTokenSource? _readCts;

    private uint _termCols = 120;
    private uint _termRows = 36;

    public bool IsConnected => _sshClient?.IsConnected == true && _sftpClient?.IsConnected == true;
    public string ConnectedHostLabel { get; private set; } = string.Empty;

    /// <summary>
    /// Raw UTF-8 terminal stream including full ANSI/VT100 escape sequences (0ms real-time).
    /// </summary>
    public event Action<string>? RawTerminalOutputReceived;
    public event Action<bool, string>? ConnectionStateChanged;

    public async Task<(bool Success, string Message, string InitialRemotePath)> ConnectAsync(
        string host,
        int port,
        string username,
        string? password,
        string? privateKeyPath,
        string? keyPassphrase,
        uint cols = 120,
        uint rows = 36,
        CancellationToken ct = default)
    {
        Disconnect();

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username))
            return (false, "Host and Username are required.", "/");

        port = port is > 0 and <= 65535 ? port : 22;
        _termCols = Math.Max(20u, cols);
        _termRows = Math.Max(5u, rows);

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

                var ssh = new SshClient(connInfo)
                {
                    KeepAliveInterval = TimeSpan.FromSeconds(15)
                };
                var sftp = new SftpClient(connInfo)
                {
                    KeepAliveInterval = TimeSpan.FromSeconds(15),
                    BufferSize = 64 * 1024
                };

                try
                {
                    ssh.Connect();
                    sftp.Connect();
                    initialPath = string.IsNullOrWhiteSpace(sftp.WorkingDirectory) ? "/" : sftp.WorkingDirectory;

                    // Real xterm-256color PTY matching current terminal viewport dimensions
                    var shell = ssh.CreateShellStream("xterm-256color", _termCols, _termRows, 0, 0, 8192);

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
            StartRealTimeShellReader();
            ConnectionStateChanged?.Invoke(true, $"Connected to {ConnectedHostLabel}");
            return (true, $"Connected to {ConnectedHostLabel}", initialPath);
        }
        catch (Exception ex)
        {
            Disconnect();
            return (false, $"SSH connection failed: {ex.Message}", "/");
        }
    }

    /// <summary>
    /// Streams raw keystrokes/escape sequences directly to the remote PTY with zero buffering delay.
    /// </summary>
    public void SendRaw(string data)
    {
        var stream = _shellStream;
        if (stream is null || !IsConnected || string.IsNullOrEmpty(data)) return;

        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(data);
            lock (_writeLock)
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
        }
        catch (Exception ex)
        {
            RawTerminalOutputReceived?.Invoke($"\r\n\x1b[31m[Write error: {ex.Message}]\x1b[0m\r\n");
        }
    }

    public void SendCommand(string command) => SendRaw(command + "\r");

    public void SendControlC() => SendRaw("\x03");

    public void ResizeTerminal(uint cols, uint rows)
    {
        _termCols = Math.Max(20u, cols);
        _termRows = Math.Max(5u, rows);

        var stream = _shellStream;
        if (stream is null || !IsConnected) return;

        try
        {
            lock (_writeLock)
            {
                stream.ChangeWindowSize(_termCols, _termRows, 0, 0);
            }
        }
        catch { }
    }

    // ────────────────────────── CACHED SFTP EXPLORER ──────────────────────────

    public bool TryGetCachedDirectory(string remotePath, out List<RemoteFileItem> items, out TimeSpan age)
    {
        string normalized = NormalizeRemotePath(remotePath);
        if (_dirCache.TryGetValue(normalized, out var cached))
        {
            items = cached.Items;
            age = DateTime.UtcNow - cached.CachedAtUtc;
            return true;
        }
        items = [];
        age = TimeSpan.Zero;
        return false;
    }

    public void InvalidateCache(string? remotePath = null)
    {
        if (string.IsNullOrWhiteSpace(remotePath))
        {
            _dirCache.Clear();
            return;
        }

        string normalized = NormalizeRemotePath(remotePath);
        _dirCache.TryRemove(normalized, out _);

        string prefix = normalized == "/" ? "/" : normalized + "/";
        foreach (var key in _dirCache.Keys.ToList())
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                _dirCache.TryRemove(key, out _);
        }
    }

    public async Task<(List<RemoteFileItem> Items, bool FromCache)> ListRemoteDirectoryAsync(
        string remotePath,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (_sftpClient is null || !_sftpClient.IsConnected)
            return ([], false);

        string normalized = NormalizeRemotePath(remotePath);

        if (!forceRefresh && _dirCache.TryGetValue(normalized, out var cached))
            return (cached.Items, true);

        await _sftpLock.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var items = new List<RemoteFileItem>();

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
                        Permissions = FormatPermissions(entry.Attributes),
                        OctalPermissions = FormatOctalPermissions(entry.Attributes)
                    });
                }

                _dirCache[normalized] = new CachedRemoteDir(items, DateTime.UtcNow);
                return (items, false);
            }, ct);
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task UploadAsync(string localPath, string remoteDirectory, Action<string>? progress = null)
    {
        if (_sftpClient is null || !_sftpClient.IsConnected)
            throw new InvalidOperationException("Not connected to SFTP.");

        await _sftpLock.WaitAsync();
        try
        {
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
            InvalidateCache(remoteDirectory);
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task DownloadAsync(RemoteFileItem remoteItem, string localDirectory, Action<string>? progress = null)
    {
        if (_sftpClient is null || !_sftpClient.IsConnected)
            throw new InvalidOperationException("Not connected to SFTP.");

        await _sftpLock.WaitAsync();
        try
        {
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
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task CreateRemoteDirectoryAsync(string remotePath)
    {
        if (_sftpClient is null) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() => _sftpClient.CreateDirectory(remotePath));
            InvalidateCache(GetRemoteParent(remotePath));
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task CreateRemoteFileAsync(string remotePath)
    {
        if (_sftpClient is null) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                using var ms = new MemoryStream();
                _sftpClient.UploadFile(ms, remotePath, canOverride: false);
            });
            InvalidateCache(GetRemoteParent(remotePath));
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task RenameRemoteAsync(string oldPath, string newPath)
    {
        if (_sftpClient is null) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() => _sftpClient.RenameFile(oldPath, newPath));
            InvalidateCache(GetRemoteParent(oldPath));
            InvalidateCache(GetRemoteParent(newPath));
            InvalidateCache(oldPath);
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task DeleteRemoteAsync(RemoteFileItem item)
    {
        if (_sftpClient is null) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (item.IsDirectory) DeleteRemoteDirectoryRecursive(_sftpClient, item.FullPath);
                else _sftpClient.DeleteFile(item.FullPath);
            });
            InvalidateCache(GetRemoteParent(item.FullPath));
            InvalidateCache(item.FullPath);
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    /// <summary>
    /// Applies POSIX permissions via SSH.NET decimal-encoded octal mode (e.g. 755, 644, 600).
    /// </summary>
    public async Task ChangePermissionsAsync(string remotePath, short decimalOctalMode, bool recursive = false, bool isDirectory = false)
    {
        if (_sftpClient is null) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (recursive && isDirectory)
                    ChangePermissionsRecursive(_sftpClient, remotePath, decimalOctalMode);
                else
                    _sftpClient.ChangePermissions(remotePath, decimalOctalMode);
            });
            InvalidateCache(GetRemoteParent(remotePath));
            if (recursive && isDirectory) InvalidateCache(remotePath);
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public void Disconnect()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;

        _dirCache.Clear();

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

    public void Dispose()
    {
        Disconnect();
        _sftpLock.Dispose();
    }

    /// <summary>
    /// True event-driven blocking ReadAsync loop with zero polling delay for instant real-time terminal output.
    /// </summary>
    private void StartRealTimeShellReader()
    {
        _readCts = new CancellationTokenSource();
        var ct = _readCts.Token;
        var stream = _shellStream;
        if (stream is null) return;

        _ = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            var decoder = Encoding.UTF8.GetDecoder();
            var charBuf = new char[8192];

            try
            {
                while (!ct.IsCancellationRequested && _sshClient?.IsConnected == true)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                    if (read <= 0) break;

                    int charCount = decoder.GetChars(buffer, 0, read, charBuf, 0, flush: false);
                    if (charCount > 0)
                        RawTerminalOutputReceived?.Invoke(new string(charBuf, 0, charCount));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    RawTerminalOutputReceived?.Invoke($"\r\n\x1b[33m[Session ended: {ex.Message}]\x1b[0m\r\n");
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

    private static void ChangePermissionsRecursive(SftpClient sftp, string remoteDir, short decimalOctalMode)
    {
        sftp.ChangePermissions(remoteDir, decimalOctalMode);
        foreach (var entry in sftp.ListDirectory(remoteDir))
        {
            if (entry.Name is "." or "..") continue;
            if (entry.IsDirectory)
                ChangePermissionsRecursive(sftp, entry.FullName, decimalOctalMode);
            else
                sftp.ChangePermissions(entry.FullName, decimalOctalMode);
        }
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

    private static string FormatPermissions(SftpFileAttributes a) => new(
    [
        a.OwnerCanRead ? 'r' : '-', a.OwnerCanWrite ? 'w' : '-', a.OwnerCanExecute ? 'x' : '-',
        a.GroupCanRead ? 'r' : '-', a.GroupCanWrite ? 'w' : '-', a.GroupCanExecute ? 'x' : '-',
        a.OthersCanRead ? 'r' : '-', a.OthersCanWrite ? 'w' : '-', a.OthersCanExecute ? 'x' : '-'
    ]);

    private static string FormatOctalPermissions(SftpFileAttributes a)
    {
        int owner = (a.OwnerCanRead ? 4 : 0) + (a.OwnerCanWrite ? 2 : 0) + (a.OwnerCanExecute ? 1 : 0);
        int group = (a.GroupCanRead ? 4 : 0) + (a.GroupCanWrite ? 2 : 0) + (a.GroupCanExecute ? 1 : 0);
        int other = (a.OthersCanRead ? 4 : 0) + (a.OthersCanWrite ? 2 : 0) + (a.OthersCanExecute ? 1 : 0);
        return $"{owner}{group}{other}";
    }
}
