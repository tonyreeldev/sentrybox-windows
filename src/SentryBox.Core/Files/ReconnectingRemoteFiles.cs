namespace SentryBox.Core.Files;

/// <summary>
/// Abre la conexión de archivos al primer uso y, si se pierde (se cerró la terminal y la conexión compartida,
/// o hubo un corte), la reabre una vez y repite la operación (como ReconnectingFiles de la Mac).
/// </summary>
public sealed class ReconnectingRemoteFiles(Func<CancellationToken, Task<IRemoteFiles>> open) : IRemoteFiles, IDisposable
{
    private readonly SemaphoreSlim _opening = new(1, 1);
    private IRemoteFiles? _inner;
    private bool _disposed;

    private async Task<IRemoteFiles> Inner(bool fresh)
    {
        await _opening.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (fresh && _inner is not null)
            {
                (_inner as IDisposable)?.Dispose();
                _inner = null;
            }
            return _inner ??= await open(CancellationToken.None);
        }
        finally { _opening.Release(); }
    }

    private async Task<T> Retrying<T>(Func<IRemoteFiles, Task<T>> op)
    {
        try
        {
            return await op(await Inner(false));
        }
        catch (RemoteFilesException e) when (e.Kind == RemoteFilesErrorKind.ConnectionLost && !_disposed)
        {
            return await op(await Inner(true));
        }
    }

    private Task Retrying(Func<IRemoteFiles, Task> op) => Retrying(async f => { await op(f); return true; });

    public Task<string> Home() => Retrying(f => f.Home());
    public Task<IReadOnlyList<RemoteEntry>> List(string dir) => Retrying(f => f.List(dir));
    public Task<RemoteEntry?> Stat(string path) => Retrying(f => f.Stat(path));
    public Task<byte[]> Download(string path) => Retrying(f => f.Download(path));
    public Task DownloadTo(string path, string localPath) => Retrying(f => f.DownloadTo(path, localPath));
    public Task Upload(byte[] data, string path) => Retrying(f => f.Upload(data, path));
    public Task UploadFrom(string localPath, string path) => Retrying(f => f.UploadFrom(localPath, path));
    public Task Rename(string from, string to) => Retrying(f => f.Rename(from, to));
    public Task Remove(string path) => Retrying(f => f.Remove(path));
    public Task RemoveRecursively(string path) => Retrying(f => f.RemoveRecursively(path));
    public Task MakeDirectory(string path) => Retrying(f => f.MakeDirectory(path));
    public Task Chmod(string path, int mode) => Retrying(f => f.Chmod(path, mode));
    public Task<bool> IsDirectory(string path) => Retrying(f => f.IsDirectory(path));

    public void Dispose()
    {
        _disposed = true;
        (_inner as IDisposable)?.Dispose();
        _inner = null;
    }
}
