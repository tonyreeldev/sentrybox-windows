using System.Diagnostics;

namespace SentryBox.Core;

/// <param name="Reachable">Responde el puerto principal.</param>
/// <param name="SshPortOpen">Responde SSH (el configurado, o 22 si no hay).</param>
/// <param name="LatencyMs">Tiempo en abrir la conexión TCP al puerto principal (solo si respondió).</param>
public sealed record ServerHealth(bool Reachable, bool SshPortOpen, int? LatencyMs = null);

public enum StatusKind { Checking, Online, Offline }

/// <summary>Lo que se muestra de cada servidor en la lista y en su detalle.</summary>
public sealed record ServerStatus
{
    private ServerStatus(StatusKind kind, int? latencyMs) { Kind = kind; LatencyMs = latencyMs; }

    public StatusKind Kind { get; }
    public int? LatencyMs { get; }

    public static readonly ServerStatus Checking = new(StatusKind.Checking, null);
    public static readonly ServerStatus Offline = new(StatusKind.Offline, null);
    public static ServerStatus Online(int? latencyMs) => new(StatusKind.Online, latencyMs);

    /// <summary>Una sesión SSH abierta cuenta como en línea aunque la última prueba fallara.</summary>
    public static ServerStatus From(ServerHealth? health, bool sessionOpen)
    {
        if (sessionOpen && health?.Reachable != true) return Online(null);
        if (health is null) return Checking;
        return health.Reachable ? Online(health.LatencyMs) : Offline;
    }

    public bool IsOnline => Kind == StatusKind.Online;

    public string Label => Kind switch
    {
        StatusKind.Checking => "Comprobando…",
        StatusKind.Online when LatencyMs is { } ms => $"En línea · {ms} ms",
        StatusKind.Online => "En línea",
        _ => "Sin respuesta",
    };
}

public static class HealthCheck
{
    public delegate Task<bool> Probe(string host, int port);

    private static readonly Probe RealProbe = async (h, p) => (await PortProbe.Probe(h, p)) == ProbeResult.Open;

    /// <summary>Prueba el puerto principal (mide la latencia) y, si es otro, también el de SSH.</summary>
    public static async Task<ServerHealth> Check(Server server, Probe? probe = null)
    {
        probe ??= RealProbe;
        var primary = server.PrimaryPort ?? 22;
        var sw = Stopwatch.StartNew();
        var reachable = await probe(server.Host, primary);
        int? latency = reachable ? (int)sw.ElapsedMilliseconds : null;
        var sshPort = server.Ssh?.Port ?? 22;
        var sshOpen = sshPort == primary ? reachable : await probe(server.Host, sshPort);
        return new ServerHealth(reachable, sshOpen, latency);
    }
}
