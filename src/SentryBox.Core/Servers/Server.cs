using System.Text.RegularExpressions;

namespace SentryBox.Core;

public enum ServerOS { Linux, Windows }

/// <summary>Cómo se autentica SSH: contraseña (guardada aparte), archivo de clave o el agente.</summary>
public abstract record SshAuth
{
    private SshAuth() { }
    public sealed record Password : SshAuth;
    public sealed record Key(string Path) : SshAuth;
    public sealed record Agent : SshAuth;
}

public sealed record SshAccess(int Port, string User, SshAuth Auth, string? ProxyJump = null);

/// <param name="Viewer">Visor para este servidor; null = el predeterminado de Ajustes.</param>
/// <param name="User">Usuario VNC (RealVNC con cuentas del sistema y otros); null = sin usuario.</param>
public sealed record VncAccess(int Port = 5900, bool HasPassword = false, string? Viewer = null, string? User = null);

public sealed record RdpAccess(int Port = 3389, string? User = null, int? Width = null, int? Height = null,
    bool ShareDrives = false);

/// <summary>Un servidor de la lista. Mismo formato JSON que la versión de Mac (ver <see cref="ServerJson"/>).</summary>
/// <param name="Watch">«Vigilar»: monitoreo en segundo plano y alertas.</param>
public sealed partial record Server(Guid Id, string Name, string Group, string Host, ServerOS Os,
    SshAccess? Ssh = null, VncAccess? Vnc = null, RdpAccess? Rdp = null, bool Watch = false)
{
    /// <summary>Puerto que indica si el servidor está vivo: SSH, si no VNC, si no RDP.</summary>
    public int? PrimaryPort => Ssh?.Port ?? Vnc?.Port ?? Rdp?.Port;

    /// <summary>Quita espacios y corchetes de un IPv6 escrito como "[fe80::1]".</summary>
    public static string NormalizeHost(string host)
    {
        var h = host.Trim();
        if (h.Length >= 2 && h[0] == '[' && h[^1] == ']') h = h[1..^1];
        return h;
    }

    /// <summary>Nombre de host, IPv4 o IPv6 (con zona opcional). No puede empezar por "-" (ssh lo tomaría como opción).</summary>
    public static bool IsValidHost(string host) =>
        host.Contains(':') ? Ipv6Regex().IsMatch(host) : HostRegex().IsMatch(host);

    [GeneratedRegex(@"\A[0-9A-Fa-f:.]+(%[A-Za-z0-9]+)?\z")]
    private static partial Regex Ipv6Regex();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._-]*\z")]
    private static partial Regex HostRegex();
}
