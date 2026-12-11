namespace SentryBox.Core;

public sealed class ServerFormException(string message) : Exception(message);

public enum SshAuthKind { Password, Key, Agent }

public enum NewServerKind { LinuxSsh, WindowsVnc, WindowsRdp }

/// <summary>Tamaño de la ventana RDP; <see cref="Default"/> = el de mstsc.</summary>
public enum RdpSize { Default, Hd1080, Hd900, Wxga }

/// <summary>
/// Lo que se escribe en el formulario de servidor (todo como texto), y cómo se convierte en un
/// <see cref="Server"/> válido. Mismas reglas y mensajes que la versión de Mac.
/// </summary>
public sealed class ServerDraft
{
    public Server? Original { get; init; }
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Host { get; set; } = "";
    public ServerOS Os { get; set; } = ServerOS.Linux;
    public bool Watch { get; set; }

    public bool UseSsh { get; set; }
    public string SshPort { get; set; } = "22";
    public string SshUser { get; set; } = "";
    public SshAuthKind AuthKind { get; set; } = SshAuthKind.Password;
    public string KeyPath { get; set; } = "";
    /// <summary>Vacía al editar = se mantiene la guardada.</summary>
    public string SshPassword { get; set; } = "";
    public string ProxyJump { get; set; } = "";

    public bool UseVnc { get; set; }
    public string VncPort { get; set; } = "5900";
    public string VncPassword { get; set; } = "";
    public bool VncHasPassword { get; set; }
    public string? VncViewer { get; set; }
    public string VncUser { get; set; } = "";

    public bool UseRdp { get; set; }
    public string RdpPort { get; set; } = "3389";
    public string RdpUser { get; set; } = "";
    public RdpSize RdpSize { get; set; }
    public bool RdpShareDrives { get; set; }

    private static readonly Dictionary<RdpSize, (int W, int H)> Sizes = new()
    {
        [RdpSize.Hd1080] = (1920, 1080),
        [RdpSize.Hd900] = (1600, 900),
        [RdpSize.Wxga] = (1280, 800),
    };

    public static ServerDraft New(NewServerKind kind) => kind switch
    {
        NewServerKind.WindowsVnc => new ServerDraft { Os = ServerOS.Windows, UseVnc = true },
        NewServerKind.WindowsRdp => new ServerDraft { Os = ServerOS.Windows, UseRdp = true },
        _ => new ServerDraft { Os = ServerOS.Linux, UseSsh = true },
    };

    public static ServerDraft From(Server s) => new()
    {
        Original = s,
        Name = s.Name,
        Group = s.Group,
        Host = s.Host,
        Os = s.Os,
        Watch = s.Watch,
        UseSsh = s.Ssh is not null,
        SshPort = (s.Ssh?.Port ?? 22).ToString(),
        SshUser = s.Ssh?.User ?? "",
        AuthKind = s.Ssh?.Auth switch
        {
            SshAuth.Key => SshAuthKind.Key,
            SshAuth.Agent => SshAuthKind.Agent,
            _ => SshAuthKind.Password,
        },
        KeyPath = s.Ssh?.Auth is SshAuth.Key k ? k.Path : "",
        ProxyJump = s.Ssh?.ProxyJump ?? "",
        UseVnc = s.Vnc is not null,
        VncPort = (s.Vnc?.Port ?? 5900).ToString(),
        VncHasPassword = s.Vnc?.HasPassword ?? false,
        VncViewer = s.Vnc?.Viewer,
        VncUser = s.Vnc?.User ?? "",
        UseRdp = s.Rdp is not null,
        RdpPort = (s.Rdp?.Port ?? 3389).ToString(),
        RdpUser = s.Rdp?.User ?? "",
        RdpSize = Sizes.FirstOrDefault(p => p.Value == (s.Rdp?.Width ?? 0, s.Rdp?.Height ?? 0)).Key,
        RdpShareDrives = s.Rdp?.ShareDrives ?? false,
    };

    /// <exception cref="ServerFormException">Con el mensaje para mostrar en el formulario.</exception>
    public Server Build()
    {
        var host = Server.NormalizeHost(Host);
        var name = Name.Trim();
        if (name.Length == 0) throw new ServerFormException("Falta el nombre.");
        if (host.Length == 0) throw new ServerFormException("Falta el host o la IP.");
        if (!Server.IsValidHost(host))
            throw new ServerFormException(
                $"«{host}» no es un host válido: usa un nombre (letras, números, . - _), una IPv4 o una IPv6.");
        if (!UseSsh && !UseVnc && !UseRdp) throw new ServerFormException("Activa al menos un acceso: SSH, VNC o RDP.");

        SshAccess? ssh = null;
        if (UseSsh)
        {
            var user = SshUser.Trim();
            if (user.Length == 0) throw new ServerFormException("Falta el usuario SSH.");
            SshAuth auth = AuthKind switch
            {
                SshAuthKind.Key => new SshAuth.Key(ValidKeyPath()),
                SshAuthKind.Agent => new SshAuth.Agent(),
                _ => new SshAuth.Password(),
            };
            if (auth is SshAuth.Password && SshPassword.Length == 0 && Original?.Ssh?.Auth is not SshAuth.Password)
                throw new ServerFormException("Escribe la contraseña SSH.");
            var jump = ProxyJump.Trim();
            ssh = new SshAccess(Port(SshPort, "SSH"), user, auth, jump.Length == 0 ? null : jump);
        }

        VncAccess? vnc = null;
        if (UseVnc)
        {
            var user = VncUser.Trim();
            vnc = new VncAccess(Port(VncPort, "VNC"), VncPassword.Length > 0 || VncHasPassword, VncViewer,
                user.Length == 0 ? null : user);
        }

        RdpAccess? rdp = null;
        if (UseRdp)
        {
            var user = RdpUser.Trim();
            (int W, int H)? size = Sizes.TryGetValue(RdpSize, out var wh) ? wh : null;
            rdp = new RdpAccess(Port(RdpPort, "RDP"), user.Length == 0 ? null : user, size?.W, size?.H, RdpShareDrives);
        }

        return new Server(Original?.Id ?? Guid.NewGuid(), name, Group.Trim(), host, Os, ssh, vnc, rdp,
            ssh is not null && Watch);
    }

    /// <summary>
    /// Lo que prueba «Probar conexión»: solo exige puertos válidos (no nombre ni contraseña). Sin usuario SSH se
    /// prueba con el de Windows, como ssh.
    /// </summary>
    /// <exception cref="ServerFormException">Un puerto no es válido.</exception>
    public (string Host, SshAccess? Ssh, int? VncPort, int? RdpPort, bool DefaultUser) TestTarget()
    {
        SshAccess? ssh = null;
        var user = SshUser.Trim();
        if (UseSsh)
        {
            SshAuth auth = AuthKind switch
            {
                SshAuthKind.Key => new SshAuth.Key(KeyPath.Trim()),
                SshAuthKind.Agent => new SshAuth.Agent(),
                _ => new SshAuth.Password(),
            };
            var jump = ProxyJump.Trim();
            ssh = new SshAccess(Port(SshPort, "SSH"), user.Length == 0 ? Environment.UserName : user, auth, jump.Length == 0 ? null : jump);
        }
        return (Host, ssh, UseVnc ? Port(VncPort, "VNC") : null, UseRdp ? Port(RdpPort, "RDP") : null, UseSsh && user.Length == 0);
    }

    private static int Port(string text, string label) =>
        int.TryParse(text.Trim(), out var p) && p is >= 1 and <= 65535
            ? p
            : throw new ServerFormException($"El puerto de {label} no es válido.");

    private string ValidKeyPath()
    {
        var path = KeyPath.Trim();
        var full = path.StartsWith('~')
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'))
            : path;
        if (path.Length == 0 || !File.Exists(full)) throw new ServerFormException("No se encuentra la clave privada.");
        if (full.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
            throw new ServerFormException("Elegiste la clave pública; usa el archivo sin .pub.");
        return path;
    }
}
