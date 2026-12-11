using System.Collections.Concurrent;
using Renci.SshNet.Common;

namespace SentryBox.Core.Monitor;

/// <summary>Una lectura con el sistema que reportó el servidor en su saludo SSH (para corregir el guardado).</summary>
public sealed record MonitorReading(MonitorSample Sample, ServerOS? DetectedOs);

public interface IMonitorReader
{
    /// <summary>Lee CPU, RAM, discos y procesos. Sin conexión abierta (y sin <paramref name="watch"/>): NoConnection.</summary>
    Task<MonitorReading> Read(Server server, bool watch, CancellationToken ct);

    /// <summary>Suelta la conexión propia que abrió «Vigilar» para este servidor (si la hay).</summary>
    void Release(Guid serverId);
}

/// <summary>Falta confirmar la huella del servidor: «Vigilar» no pregunta, hay que abrir una terminal una vez.</summary>
public sealed class HostKeyUnconfirmedException() : Exception("Confirma la huella abriendo una terminal");

/// <summary>
/// Lee el monitor por la conexión SSH que ya abrió una terminal (la del pool, sin volver a autenticar).
/// Los servidores vigilados sin terminal abren su propia conexión, sin preguntar nada: si la huella no está
/// confirmada o falta la contraseña, no se conecta.
/// </summary>
public sealed class SshMonitorReader(SshSessionPool pool, TimeSpan? timeout = null) : IMonitorReader
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<Guid, SshLease> _watchLeases = new();

    public const string SessionRefusedMessage =
        "el servidor no acepta más sesiones por esta conexión (límite MaxSessions). Cierra sus pestañas y vuelve a conectar.";

    public static string RemoteCommand(ServerOS os) => os == ServerOS.Windows ? WindowsMonitor.RemoteCommand : MonitorScripts.Linux;

    public async Task<MonitorReading> Read(Server server, bool watch, CancellationToken ct)
    {
        var lease = pool.TryAcquireOpen(server.Id);
        if (lease is null && watch) lease = await WatchLease(server, ct);
        if (lease is null) throw new MonitorException(MonitorErrorKind.NoConnection);
        using (lease)
        {
            var session = lease.Session;
            // El saludo dice el sistema real: un Windows con el script de sh se queda colgado y agota las sesiones.
            var detected = session.ServerVersion is { } v ? SshBanner.OsFromBanner(v) : null;
            var os = detected ?? server.Os;
            string output;
            try
            {
                using var cmd = session.Client.CreateCommand(RemoteCommand(os));
                cmd.CommandTimeout = _timeout;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(_timeout);
                try { await cmd.ExecuteAsync(cts.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new MonitorException(MonitorErrorKind.TimedOut); }
                if (cmd.ExitStatus is { } code && code != 0)
                {
                    var last = cmd.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                    throw new MonitorException(MonitorErrorKind.Failed, last ?? $"código {code}");
                }
                output = cmd.Result;
            }
            catch (SshOperationTimeoutException) { throw new MonitorException(MonitorErrorKind.TimedOut); }
            catch (SshConnectionException) { throw new MonitorException(MonitorErrorKind.NoConnection); }
            catch (SshException e) when (e.Message.Contains("open", StringComparison.OrdinalIgnoreCase) &&
                                         e.Message.Contains("channel", StringComparison.OrdinalIgnoreCase))
            {
                throw new MonitorException(MonitorErrorKind.Failed, SessionRefusedMessage);
            }
            catch (ObjectDisposedException) { throw new MonitorException(MonitorErrorKind.NoConnection); }
            catch (InvalidOperationException) when (!session.IsConnected) { throw new MonitorException(MonitorErrorKind.NoConnection); }
            var sample = os == ServerOS.Windows ? WindowsMonitor.Parse(output, DateTimeOffset.Now) : LinuxMonitor.Parse(output, DateTimeOffset.Now);
            return new MonitorReading(sample, detected);
        }
    }

    /// <summary>Conexión propia de «Vigilar»: se guarda una cesión para que el pool la mantenga abierta.</summary>
    private async Task<SshLease?> WatchLease(Server server, CancellationToken ct)
    {
        if (_watchLeases.TryGetValue(server.Id, out var kept))
        {
            if (kept.Session.IsConnected) return pool.TryAcquireOpen(server.Id);
            Release(server.Id);
        }
        var prompts = new SilentPrompts();
        try
        {
            var lease = await pool.Acquire(server, prompts, ct);
            if (!_watchLeases.TryAdd(server.Id, lease)) lease.Dispose();
            return pool.TryAcquireOpen(server.Id);
        }
        catch (Exception) when (prompts.HostKeyAsked) { throw new HostKeyUnconfirmedException(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { throw new MonitorException(MonitorErrorKind.NoConnection); }
    }

    public void Release(Guid serverId)
    {
        if (_watchLeases.TryRemove(serverId, out var lease)) lease.Dispose();
    }

    /// <summary>Nunca pregunta: sin huella confirmada o sin contraseña guardada no se conecta.</summary>
    private sealed class SilentPrompts : ISshPrompts
    {
        public bool HostKeyAsked { get; private set; }

        public Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status)
        {
            HostKeyAsked = true;
            return Task.FromResult(false);
        }

        public Task<SecretAnswer?> AskSecret(SecretRequest request) => Task.FromResult<SecretAnswer?>(null);
    }
}
