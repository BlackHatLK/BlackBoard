using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using BlackBoard.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace BlackBoard.Core.Services;

public sealed class SshSessionService : IDisposable
{
    private sealed record CachedRemoteDir(List<RemoteFileItem> Items, DateTime CachedAtUtc);

    private static readonly Regex LsLineRegex = new(
        @"^(?<type>[dl\-bcps])(?<perm>[rwxstST\-]{9})[\.@\+]?\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+(?<date>\S+\s+\S+\s+\S+)\s+(?<name>.+)$",
        RegexOptions.Compiled);

    private readonly ConcurrentDictionary<string, CachedRemoteDir> _dirCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sftpLock = new(1, 1);
    private readonly object _writeLock = new();

    private SshClient? _sshClient;
    private SftpClient? _sftpClient;
    private ShellStream? _shellStream;
    private CancellationTokenSource? _readCts;

    private uint _termCols = 120;
    private uint _termRows = 36;

    public bool IsConnected => _sshClient?.IsConnected == true;
    public bool IsSftpConnected => _sftpClient?.IsConnected == true;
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

        string cleanHost = host.Trim();
        string cleanUser = username.Trim();

        try
        {
            var sshConnInfo = BuildConnectionInfo(cleanHost, port, cleanUser, password, privateKeyPath, keyPassphrase);
            if (sshConnInfo is null)
                return (false, "Provide either a Password or a Private Key file.", "/");

            var (ok, errorMsg, initialPath, sftpReady) = await Task.Run<(bool Ok, string? Error, string InitialPath, bool SftpReady)>(() =>
            {
                if (ct.IsCancellationRequested)
                    return (false, "Connection cancelled.", "/", false);

                var ssh = new SshClient(sshConnInfo)
                {
                    KeepAliveInterval = TimeSpan.FromSeconds(15)
                };

                try
                {
                    ssh.Connect();

                    // Real xterm-256color PTY matching current terminal viewport dimensions
                    var shell = ssh.CreateShellStream("xterm-256color", _termCols, _termRows, 0, 0, 8192);

                    _sshClient = ssh;
                    _shellStream = shell;
                }
                catch (SshOperationTimeoutException)
                {
                    try { ssh.Dispose(); } catch { }
                    return (false,
                        $"SSH handshake timed out connecting to {cleanHost}:{port}. Verify the SSH port (not FTP port 21/HTTP), firewall rules, or if the server rate-limited/delayed the SSH banner.",
                        "/", false);
                }
                catch (SshAuthenticationException ex)
                {
                    try { ssh.Dispose(); } catch { }
                    return (false, $"SSH authentication failed for '{cleanUser}': {ex.Message}", "/", false);
                }
                catch (SocketException ex)
                {
                    try { ssh.Dispose(); } catch { }
                    return (false,
                        $"Network error connecting to {cleanHost}:{port}: {ex.Message} (Check host/port, firewall, or SSH service status.)",
                        "/", false);
                }
                catch (Exception ex)
                {
                    try { ssh.Dispose(); } catch { }
                    return (false, $"SSH connection failed: {ex.Message}", "/", false);
                }

                string path = "/";
                bool hasSftp = false;

                // Stagger SFTP connection slightly with retry so rate-limited servers (MaxStartups / ufw limit)
                // don't reset the 2nd TCP socket during ProtocolVersionExchange.
                // If the server only permits 1 concurrent SSH connection, stay connected via single-channel SSH fallback!
                SftpClient? sftp = TryConnectSftpWithRetry(cleanHost, port, cleanUser, password, privateKeyPath, keyPassphrase, ct);
                if (sftp is not null)
                {
                    _sftpClient = sftp;
                    hasSftp = true;
                    path = string.IsNullOrWhiteSpace(sftp.WorkingDirectory) ? "/" : sftp.WorkingDirectory;
                }
                else
                {
                    try
                    {
                        string pwd = RunSshCommandInternal(ssh, "pwd").Trim();
                        if (pwd.StartsWith('/')) path = pwd;
                    }
                    catch { }
                }

                return (true, null, path, hasSftp);
            }, ct);

            if (!ok)
            {
                Disconnect();
                return (false, errorMsg ?? "SSH connection failed.", "/");
            }

            ConnectedHostLabel = $"{cleanUser}@{cleanHost}:{port}";
            StartRealTimeShellReader();

            string statusMsg = sftpReady
                ? $"Connected to {ConnectedHostLabel}"
                : $"Connected to {ConnectedHostLabel} (SSH single-channel mode)";

            ConnectionStateChanged?.Invoke(true, statusMsg);
            return (true, statusMsg, initialPath);
        }
        catch (OperationCanceledException)
        {
            Disconnect();
            return (false, "SSH connection cancelled.", "/");
        }
        catch (Exception ex)
        {
            Disconnect();
            return (false, $"SSH connection failed: {ex.Message}", "/");
        }
    }

    private static ConnectionInfo? BuildConnectionInfo(
        string host,
        int port,
        string username,
        string? password,
        string? privateKeyPath,
        string? keyPassphrase)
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

        if (authMethods.Count == 0) return null;

        return new ConnectionInfo(host, port, username, authMethods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    private static SftpClient? TryConnectSftpWithRetry(
        string host,
        int port,
        string username,
        string? password,
        string? privateKeyPath,
        string? keyPassphrase,
        CancellationToken ct)
    {
        int[] delaysMs = [350, 900];
        for (int attempt = 0; attempt < delaysMs.Length; attempt++)
        {
            if (ct.IsCancellationRequested) return null;
            Thread.Sleep(delaysMs[attempt]);

            var sftpConnInfo = BuildConnectionInfo(host, port, username, password, privateKeyPath, keyPassphrase);
            if (sftpConnInfo is null) return null;

            var sftp = new SftpClient(sftpConnInfo)
            {
                KeepAliveInterval = TimeSpan.FromSeconds(15),
                BufferSize = 64 * 1024
            };

            try
            {
                sftp.Connect();
                return sftp;
            }
            catch (SocketException)
            {
                try { sftp.Dispose(); } catch { }
            }
            catch (SshConnectionException)
            {
                try { sftp.Dispose(); } catch { }
            }
            catch
            {
                try { sftp.Dispose(); } catch { }
                return null;
            }
        }

        return null;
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

    // ────────────────────────── CACHED SFTP + SSH FALLBACK EXPLORER ──────────────────────────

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
        if (!IsConnected)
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

                if (_sftpClient is { IsConnected: true })
                {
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
                }
                else if (_sshClient is { IsConnected: true })
                {
                    // Single-channel SSH fallback when server rejects a 2nd SFTP connection
                    string output = RunSshCommandInternal(_sshClient, $"LC_ALL=C ls -la -- {ShellQuote(normalized)}");
                    var parsed = ParseLsOutput(normalized, output)
                        .OrderByDescending(e => e.IsDirectory)
                        .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
                    items.AddRange(parsed);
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
        if (!IsConnected)
            throw new InvalidOperationException("Not connected to SSH.");

        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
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
                }
                else if (_sshClient is { IsConnected: true })
                {
                    if (Directory.Exists(localPath))
                    {
                        string folderName = Path.GetFileName(localPath.TrimEnd(Path.DirectorySeparatorChar));
                        UploadDirectoryOverSsh(_sshClient, localPath, CombineRemote(remoteDirectory, folderName), progress);
                    }
                    else if (File.Exists(localPath))
                    {
                        string remoteFile = CombineRemote(remoteDirectory, Path.GetFileName(localPath));
                        UploadFileOverSsh(_sshClient, localPath, remoteFile, progress);
                    }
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
        if (!IsConnected)
            throw new InvalidOperationException("Not connected to SSH.");

        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(localDirectory);
                if (_sftpClient is { IsConnected: true })
                {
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
                }
                else if (_sshClient is { IsConnected: true })
                {
                    if (remoteItem.IsDirectory)
                        throw new InvalidOperationException("Folder download requires SFTP subsystem; select a file or use tar over SSH terminal.");

                    string localFile = Path.Combine(localDirectory, remoteItem.Name);
                    progress?.Invoke($"Downloading {remoteItem.Name} → {localFile}");
                    string b64 = RunSshCommandInternal(_sshClient, $"base64 {ShellQuote(remoteItem.FullPath)}").Replace("\r", "").Replace("\n", "");
                    File.WriteAllBytes(localFile, Convert.FromBase64String(b64));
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
        if (!IsConnected) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
                    _sftpClient.CreateDirectory(remotePath);
                else if (_sshClient is { IsConnected: true })
                    RunSshCommandInternal(_sshClient, $"mkdir -p -- {ShellQuote(remotePath)}");
            });
            InvalidateCache(GetRemoteParent(remotePath));
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    public async Task CreateRemoteFileAsync(string remotePath)
    {
        if (!IsConnected) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
                {
                    using var ms = new MemoryStream();
                    _sftpClient.UploadFile(ms, remotePath, canOverride: false);
                }
                else if (_sshClient is { IsConnected: true })
                {
                    RunSshCommandInternal(_sshClient, $"touch -- {ShellQuote(remotePath)}");
                }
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
        if (!IsConnected) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
                    _sftpClient.RenameFile(oldPath, newPath);
                else if (_sshClient is { IsConnected: true })
                    RunSshCommandInternal(_sshClient, $"mv -- {ShellQuote(oldPath)} {ShellQuote(newPath)}");
            });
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
        if (!IsConnected) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
                {
                    if (item.IsDirectory) DeleteRemoteDirectoryRecursive(_sftpClient, item.FullPath);
                    else _sftpClient.DeleteFile(item.FullPath);
                }
                else if (_sshClient is { IsConnected: true })
                {
                    string cmd = item.IsDirectory
                        ? $"rm -rf -- {ShellQuote(item.FullPath)}"
                        : $"rm -f -- {ShellQuote(item.FullPath)}";
                    RunSshCommandInternal(_sshClient, cmd);
                }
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
        if (!IsConnected) return;
        await _sftpLock.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                if (_sftpClient is { IsConnected: true })
                {
                    if (recursive && isDirectory)
                        ChangePermissionsRecursive(_sftpClient, remotePath, decimalOctalMode);
                    else
                        _sftpClient.ChangePermissions(remotePath, decimalOctalMode);
                }
                else if (_sshClient is { IsConnected: true })
                {
                    string flag = recursive && isDirectory ? "-R " : string.Empty;
                    RunSshCommandInternal(_sshClient, $"chmod {flag}{decimalOctalMode:D3} -- {ShellQuote(remotePath)}");
                }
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

    private static string RunSshCommandInternal(SshClient ssh, string command)
    {
        using var cmd = ssh.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(20);
        string result = cmd.Execute();
        if (cmd.ExitStatus != 0 && !string.IsNullOrWhiteSpace(cmd.Error))
            throw new InvalidOperationException(cmd.Error.Trim());
        return result;
    }

    private static List<RemoteFileItem> ParseLsOutput(string baseDir, string output)
    {
        var items = new List<RemoteFileItem>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.TrimEnd('\r');
            var m = LsLineRegex.Match(line);
            if (!m.Success) continue;

            string rawName = m.Groups["name"].Value.Trim();
            string typeChar = m.Groups["type"].Value;
            if (typeChar == "l")
            {
                int arrow = rawName.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow > 0) rawName = rawName[..arrow];
            }

            if (rawName is "." or "..") continue;

            string perm = m.Groups["perm"].Value;
            long.TryParse(m.Groups["size"].Value, out long size);

            items.Add(new RemoteFileItem
            {
                Name = rawName,
                FullPath = CombineRemote(baseDir, rawName),
                IsDirectory = typeChar == "d",
                SizeBytes = size,
                Permissions = perm,
                OctalPermissions = SymbolicToOctal(perm)
            });
        }
        return items;
    }

    private static string SymbolicToOctal(string p)
    {
        if (p.Length < 9) return "644";
        int o = (p[0] != '-' ? 4 : 0) + (p[1] != '-' ? 2 : 0) + (p[2] is 'x' or 's' ? 1 : 0);
        int g = (p[3] != '-' ? 4 : 0) + (p[4] != '-' ? 2 : 0) + (p[5] is 'x' or 's' ? 1 : 0);
        int t = (p[6] != '-' ? 4 : 0) + (p[7] != '-' ? 2 : 0) + (p[8] is 'x' or 't' ? 1 : 0);
        return $"{o}{g}{t}";
    }

    private static void UploadFileOverSsh(SshClient ssh, string localFile, string remoteFile, Action<string>? progress)
    {
        progress?.Invoke($"Uploading {Path.GetFileName(localFile)} → {remoteFile}");
        string b64 = Convert.ToBase64String(File.ReadAllBytes(localFile));
        string quoted = ShellQuote(remoteFile);
        RunSshCommandInternal(ssh, $": > {quoted}");

        const int chunkSize = 16000;
        for (int offset = 0; offset < b64.Length; offset += chunkSize)
        {
            string chunk = b64.Substring(offset, Math.Min(chunkSize, b64.Length - offset));
            RunSshCommandInternal(ssh, $"printf '%s' '{chunk}' | base64 -d >> {quoted}");
        }
    }

    private static void UploadDirectoryOverSsh(SshClient ssh, string localDir, string remoteDir, Action<string>? progress)
    {
        RunSshCommandInternal(ssh, $"mkdir -p -- {ShellQuote(remoteDir)}");
        foreach (var file in Directory.GetFiles(localDir))
            UploadFileOverSsh(ssh, file, CombineRemote(remoteDir, Path.GetFileName(file)), progress);

        foreach (var dir in Directory.GetDirectories(localDir))
        {
            string name = Path.GetFileName(dir);
            if (WorkspaceFileService.IsIgnoredDirectory(name)) continue;
            UploadDirectoryOverSsh(ssh, dir, CombineRemote(remoteDir, name), progress);
        }
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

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
