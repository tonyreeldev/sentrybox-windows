using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace SentryBox.Core.Files;

/// <summary>
/// Archivos por SFTP (SSH.NET). Abre su canal con los mismos datos de la conexión que ya autenticó la terminal
/// (sin volver a pedir contraseña) y solo acepta la misma clave de servidor que esa conexión ya verificó.
/// Mientras viva, mantiene abierta la conexión compartida (su <see cref="SshLease"/>).
/// </summary>
public sealed class SftpRemoteFiles : IRemoteFiles, IDisposable
{
    private readonly SftpClient _client;
    private readonly SshLease _lease;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private SftpRemoteFiles(SftpClient client, SshLease lease)
    {
        _client = client;
        _lease = lease;
    }

    public static async Task<SftpRemoteFiles> Open(SshLease lease, CancellationToken ct = default)
    {
        var session = lease.Session;
        var client = new SftpClient(session.Client.ConnectionInfo) { KeepAliveInterval = SshConnector.KeepAlive };
        client.HostKeyReceived += (_, e) =>
            e.CanTrust = session.HostKey is { } known && HostKey.FromBlob(e.HostKey) is { } got && got.Blob.AsSpan().SequenceEqual(known.Blob);
        try
        {
            await client.ConnectAsync(ct);
        }
        catch (SshException e) when (e.Message.Contains("subsystem", StringComparison.OrdinalIgnoreCase))
        {
            client.Dispose();
            throw new RemoteFilesException(RemoteFilesErrorKind.NoSftp, e.Message, e);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            client.Dispose();
            throw Map(e);
        }
        return new SftpRemoteFiles(client, lease);
    }

    public bool IsConnected => _client.IsConnected;

    private async Task<T> Run<T>(Func<Task<T>> op)
    {
        await _gate.WaitAsync();
        try { return await op(); }
        catch (RemoteFilesException) { throw; }
        catch (Exception e) { throw Map(e); }
        finally { _gate.Release(); }
    }

    private Task Run(Func<Task> op) => Run(async () => { await op(); return true; });

    private static RemoteFilesException Map(Exception e) => e switch
    {
        SftpPermissionDeniedException => new(RemoteFilesErrorKind.PermissionDenied, e.Message, e),
        SftpPathNotFoundException => new(RemoteFilesErrorKind.NotFound, e.Message, e),
        SshConnectionException or ObjectDisposedException or System.Net.Sockets.SocketException => new(RemoteFilesErrorKind.ConnectionLost, e.Message, e),
        SshException when !(e.InnerException is null) && e.InnerException is System.Net.Sockets.SocketException => new(RemoteFilesErrorKind.ConnectionLost, e.Message, e),
        InvalidOperationException when e.Message.Contains("not connected", StringComparison.OrdinalIgnoreCase) => new(RemoteFilesErrorKind.ConnectionLost, e.Message, e),
        _ => new(RemoteFilesErrorKind.Other, e.Message, e),
    };

    public Task<string> Home() => Run(() => Task.FromResult(_client.WorkingDirectory));

    public Task<IReadOnlyList<RemoteEntry>> List(string dir) => Run<IReadOnlyList<RemoteEntry>>(async () =>
    {
        var list = new List<RemoteEntry>();
        await foreach (var f in _client.ListDirectoryAsync(dir, CancellationToken.None))
            if (f.Name is not ("." or "..")) list.Add(Entry(f));
        return list;
    });

    public Task<RemoteEntry?> Stat(string path) => Run<RemoteEntry?>(async () =>
    {
        try { return Entry(await _client.GetAsync(path, CancellationToken.None)); }
        catch (SftpPathNotFoundException) { return null; }
    });

    public Task<byte[]> Download(string path) => Run(async () =>
    {
        using var ms = new MemoryStream();
        await _client.DownloadFileAsync(path, ms, CancellationToken.None);
        return ms.ToArray();
    });

    public Task DownloadTo(string path, string localPath) => Run(async () =>
    {
        var temp = localPath + ".part";
        try
        {
            await using (var fs = File.Create(temp)) await _client.DownloadFileAsync(path, fs, CancellationToken.None);
            File.Move(temp, localPath, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    });

    public Task Upload(byte[] data, string path) => Run(async () =>
    {
        using var ms = new MemoryStream(data);
        await _client.UploadFileAsync(ms, path, CancellationToken.None);
    });

    public Task UploadFrom(string localPath, string path) => Run(async () =>
    {
        if (Directory.Exists(localPath))
        {
            await UploadDirectory(localPath, path);
            return;
        }
        await using var fs = File.OpenRead(localPath);
        await _client.UploadFileAsync(fs, path, CancellationToken.None);
    });

    private async Task UploadDirectory(string local, string remote)
    {
        if (!await _client.ExistsAsync(remote, CancellationToken.None)) await _client.CreateDirectoryAsync(remote, CancellationToken.None);
        foreach (var dir in Directory.EnumerateDirectories(local))
            await UploadDirectory(dir, RemotePath.Join(remote, Path.GetFileName(dir)));
        foreach (var file in Directory.EnumerateFiles(local))
        {
            await using var fs = File.OpenRead(file);
            await _client.UploadFileAsync(fs, RemotePath.Join(remote, Path.GetFileName(file)), CancellationToken.None);
        }
    }

    public Task Rename(string from, string to) => Run(() => _client.RenameFileAsync(from, to, CancellationToken.None));

    public Task Remove(string path) => Run(() => _client.DeleteFileAsync(path, CancellationToken.None));

    public Task RemoveRecursively(string path) => Run(() => RemoveTree(path));

    private async Task RemoveTree(string path)
    {
        var entry = await _client.GetAsync(path, CancellationToken.None);
        if (!entry.IsDirectory || entry.IsSymbolicLink)
        {
            await _client.DeleteFileAsync(path, CancellationToken.None);
            return;
        }
        var children = new List<ISftpFile>();
        await foreach (var f in _client.ListDirectoryAsync(path, CancellationToken.None))
            if (f.Name is not ("." or "..")) children.Add(f);
        foreach (var c in children)
        {
            if (c.IsDirectory && !c.IsSymbolicLink) await RemoveTree(c.FullName);
            else await _client.DeleteFileAsync(c.FullName, CancellationToken.None);
        }
        await _client.DeleteDirectoryAsync(path, CancellationToken.None);
    }

    public Task MakeDirectory(string path) => Run(() => _client.CreateDirectoryAsync(path, CancellationToken.None));

    public Task Chmod(string path, int mode) => Run(() =>
    {
        // ChangePermissions espera los dígitos octales escritos en decimal (600 = rw-------).
        _client.ChangePermissions(path, short.Parse(Convert.ToString(mode & 0x1FF, 8)));
        return Task.CompletedTask;
    });

    public Task<bool> IsDirectory(string path) => Run(async () =>
    {
        var status = await _client.GetAsync(path, CancellationToken.None);
        if (status.IsDirectory) return true;
        if (!status.IsSymbolicLink) return false;
        // Un enlace: se entra si su destino se puede listar.
        try
        {
            await foreach (var _ in _client.ListDirectoryAsync(path, CancellationToken.None)) break;
            return true;
        }
        catch (SftpPathNotFoundException) { return false; }
        catch (SshException) { return false; }
    });

    private static RemoteEntry Entry(ISftpFile f)
    {
        var a = f.Attributes;
        var kind = f.IsSymbolicLink ? 'l' : f.IsDirectory ? 'd' : '-';
        var mode = (a.OwnerCanRead ? 0x100 : 0) | (a.OwnerCanWrite ? 0x80 : 0) | (a.OwnerCanExecute ? 0x40 : 0) |
                   (a.GroupCanRead ? 0x20 : 0) | (a.GroupCanWrite ? 0x10 : 0) | (a.GroupCanExecute ? 0x8 : 0) |
                   (a.OthersCanRead ? 0x4 : 0) | (a.OthersCanWrite ? 0x2 : 0) | (a.OthersCanExecute ? 0x1 : 0);
        return new RemoteEntry(f.Name, f.IsDirectory, f.IsSymbolicLink, f.Length, Permissions.String(mode, kind),
            new DateTimeOffset(DateTime.SpecifyKind(f.LastWriteTimeUtc, DateTimeKind.Utc)));
    }

    public void Dispose()
    {
        try { _client.Dispose(); } catch { /* ya cerrado */ }
        _lease.Dispose();
    }
}
