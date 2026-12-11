using Porta.Pty;
using Renci.SshNet;
using SentryBox.Core;

namespace SentryBox.App.Terminal;

/// <summary>
/// Une un canal de shell de SSH.NET con el control de terminal (que espera una «pty»).
/// La lectura es bloqueante en un hilo propio del control; al cerrarse el canal devuelve 0 y el control
/// da la sesión por terminada. Al soltarla se cierra el canal y se libera la conexión compartida.
/// </summary>
public sealed class SshPtyConnection : IPtyConnection
{
    private readonly ShellStream _shell;
    private readonly SshLease _lease;
    private readonly ManualResetEventSlim _closed = new();

    public SshPtyConnection(ShellStream shell, SshLease lease)
    {
        _shell = shell;
        _lease = lease;
        _shell.Closed += (_, _) => MarkClosed();
        _shell.ErrorOccurred += (_, _) => MarkClosed();
        _lease.Session.Disconnected += (_, _) => { MarkClosed(); TryDisposeShell(); };
    }

    /// <summary>El canal se cerró (exit, desconexión o error).</summary>
    public event EventHandler? Ended;

    public Stream ReaderStream => _shell;
    public Stream WriterStream => _shell;
    public bool SupportsCancellableRead => false;
    public int Pid => 0;
    public int ExitCode => 0;
    public int ExitSignal => 0;
    public bool HasExited => _closed.IsSet;

    // El control también detecta el fin por la lectura (0 bytes) y pregunta WaitForExit: no hace falta este evento.
    public event EventHandler<PtyExitedEventArgs>? ProcessExited { add { } remove { } }

    public bool WaitForExit(int milliseconds) => _closed.Wait(milliseconds);

    public void Resize(int cols, int rows)
    {
        try { _shell.ChangeWindowSize((uint)Math.Max(cols, 1), (uint)Math.Max(rows, 1), 0, 0); }
        catch { /* canal ya cerrado */ }
    }

    public void Kill() => Dispose();

    public Task KillAsync(bool entireProcessTree, TimeSpan? grace)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private void MarkClosed()
    {
        if (_closed.IsSet) return;
        _closed.Set();
        Ended?.Invoke(this, EventArgs.Empty);
    }

    private void TryDisposeShell()
    {
        try { _shell.Dispose(); } catch { /* ya cerrado */ }
    }

    public void Dispose()
    {
        MarkClosed();
        TryDisposeShell();
        _lease.Dispose();
    }
}
