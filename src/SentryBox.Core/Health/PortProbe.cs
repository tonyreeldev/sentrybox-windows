using System.Net.Sockets;

namespace SentryBox.Core;

public enum ProbeOutcome { Open, Refused, Timeout, Unreachable }

public sealed record ProbeResult(ProbeOutcome Outcome, string? Detail = null)
{
    public static readonly ProbeResult Open = new(ProbeOutcome.Open);
    public static readonly ProbeResult Refused = new(ProbeOutcome.Refused);
    public static readonly ProbeResult Timeout = new(ProbeOutcome.Timeout);
    public static ProbeResult Unreachable(string detail) => new(ProbeOutcome.Unreachable, detail);
}

public static class PortProbe
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Intenta abrir una conexión TCP antes del plazo (3 s por defecto) y la cierra.</summary>
    public static async Task<ProbeResult> Probe(string host, int port, TimeSpan? timeout = null)
    {
        if (port is < 1 or > 65535) return ProbeResult.Unreachable("puerto inválido");
        using var cts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return ProbeResult.Open;
        }
        catch (OperationCanceledException) { return ProbeResult.Timeout; }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { return ProbeResult.Refused; }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut) { return ProbeResult.Timeout; }
        catch (SocketException e) { return ProbeResult.Unreachable(e.Message); }
    }
}
