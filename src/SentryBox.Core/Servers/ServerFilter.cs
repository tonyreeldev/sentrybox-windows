namespace SentryBox.Core;

public enum ProtocolFilter { All, Ssh, Vnc, Rdp }

public enum StatusFilter { All, Online, Offline }

public static class ServerFilter
{
    public static string Label(this ProtocolFilter f) => f switch
    {
        ProtocolFilter.Ssh => "SSH",
        ProtocolFilter.Vnc => "VNC",
        ProtocolFilter.Rdp => "RDP",
        _ => "Todos",
    };

    public static string Label(this StatusFilter f) => f switch
    {
        StatusFilter.Online => "En línea",
        StatusFilter.Offline => "Sin conexión",
        _ => "Todos",
    };

    public static bool Matches(this ProtocolFilter f, Server s) => f switch
    {
        ProtocolFilter.Ssh => s.Ssh is not null,
        ProtocolFilter.Vnc => s.Vnc is not null,
        ProtocolFilter.Rdp => s.Rdp is not null,
        _ => true,
    };

    /// <summary>Busca en nombre, host y grupo; filtra por tipo y estado; agrupa como la barra lateral.</summary>
    public static IReadOnlyList<ServerGroup> Apply(IEnumerable<Server> servers, string search,
        ProtocolFilter protocol, StatusFilter status, Func<Server, ServerStatus> statusOf)
    {
        var q = search.Trim();
        var list = servers.Where(s =>
            (q.Length == 0
             || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
             || s.Host.Contains(q, StringComparison.OrdinalIgnoreCase)
             || s.Group.Contains(q, StringComparison.OrdinalIgnoreCase))
            && protocol.Matches(s)
            && status switch
            {
                StatusFilter.Online => statusOf(s).IsOnline,
                StatusFilter.Offline => statusOf(s) == ServerStatus.Offline,
                _ => true,
            });
        return ServerStore.Grouped(list);
    }

    /// <summary>Servidores con ese tipo de conexión (para las fichas del filtro).</summary>
    public static int Count(IEnumerable<Server> servers, ProtocolFilter f) => servers.Count(s => f.Matches(s));

    public static IReadOnlyList<string> ExistingGroups(IEnumerable<Server> servers) =>
        servers.Select(s => s.Group).Where(g => g.Length > 0).Distinct().Order(NaturalComparer.Instance).ToList();
}
