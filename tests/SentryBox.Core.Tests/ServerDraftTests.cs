using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class ServerDraftTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-" + Guid.NewGuid());
    public ServerDraftTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static ServerDraft LinuxDraft() => new()
    {
        Name = " app-prod ", Group = " Oficina ", Host = " 192.0.2.5 ",
        UseSsh = true, SshUser = " deployer ", AuthKind = SshAuthKind.Password, SshPassword = "s3creta",
    };

    private static string Error(ServerDraft d) => Assert.Throws<ServerFormException>(() => d.Build()).Message;

    [Fact]
    public void BuildsATrimmedLinuxServer()
    {
        var s = LinuxDraft().Build();
        Assert.Equal("app-prod", s.Name);
        Assert.Equal("Oficina", s.Group);
        Assert.Equal("192.0.2.5", s.Host);
        Assert.Equal(new SshAccess(22, "deployer", new SshAuth.Password()), s.Ssh);
        Assert.Null(s.Vnc);
        Assert.Null(s.Rdp);
    }

    [Fact]
    public void Ipv6InBracketsIsNormalized()
    {
        var d = LinuxDraft();
        d.Host = "[2001:db8::5]";
        Assert.Equal("2001:db8::5", d.Build().Host);
    }

    [Theory]
    [InlineData("", "192.0.2.5", "Falta el nombre.")]
    [InlineData("x", "  ", "Falta el host o la IP.")]
    [InlineData("x", "-oProxyCommand=x", "«-oProxyCommand=x» no es un host válido: usa un nombre (letras, números, . - _), una IPv4 o una IPv6.")]
    public void NameAndHostAreChecked(string name, string host, string message)
    {
        var d = LinuxDraft();
        d.Name = name;
        d.Host = host;
        Assert.Equal(message, Error(d));
    }

    [Fact]
    public void NeedsAtLeastOneAccess()
    {
        var d = LinuxDraft();
        d.UseSsh = false;
        Assert.Equal("Activa al menos un acceso: SSH, VNC o RDP.", Error(d));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("abc")]
    [InlineData("")]
    public void InvalidPortsAreRejected(string port)
    {
        var d = LinuxDraft();
        d.SshPort = port;
        Assert.Equal("El puerto de SSH no es válido.", Error(d));
        d = new ServerDraft { Name = "w", Host = "192.0.2.9", UseRdp = true, RdpPort = port };
        Assert.Equal("El puerto de RDP no es válido.", Error(d));
        d = new ServerDraft { Name = "w", Host = "192.0.2.9", UseVnc = true, VncPort = port };
        Assert.Equal("El puerto de VNC no es válido.", Error(d));
    }

    [Fact]
    public void SshUserAndPasswordAreRequired()
    {
        var d = LinuxDraft();
        d.SshUser = " ";
        Assert.Equal("Falta el usuario SSH.", Error(d));
        d = LinuxDraft();
        d.SshPassword = "";
        Assert.Equal("Escribe la contraseña SSH.", Error(d));
    }

    [Fact]
    public void EditingKeepsTheSavedPasswordWhenLeftBlank()
    {
        var original = LinuxDraft().Build();
        var d = ServerDraft.From(original);
        Assert.Equal("", d.SshPassword);
        Assert.Equal(original, d.Build());
        Assert.Equal(original.Id, d.Build().Id);
    }

    [Fact]
    public void KeyFileIsChecked()
    {
        var d = LinuxDraft();
        d.AuthKind = SshAuthKind.Key;
        d.KeyPath = Path.Combine(_dir, "no-existe");
        Assert.Equal("No se encuentra la clave privada.", Error(d));
        var pub = Path.Combine(_dir, "id_ed25519.pub");
        File.WriteAllText(pub, "ssh-ed25519 AAAA demo");
        d.KeyPath = pub;
        Assert.Equal("Elegiste la clave pública; usa el archivo sin .pub.", Error(d));
        var key = Path.Combine(_dir, "id_ed25519");
        File.WriteAllText(key, "-----BEGIN OPENSSH PRIVATE KEY-----\n");
        d.KeyPath = key;
        Assert.Equal(new SshAuth.Key(key), d.Build().Ssh!.Auth);
    }

    [Fact]
    public void ProxyJumpIsOptional()
    {
        var d = LinuxDraft();
        d.ProxyJump = "  ";
        Assert.Null(d.Build().Ssh!.ProxyJump);
        d.ProxyJump = " bastion ";
        Assert.Equal("bastion", d.Build().Ssh!.ProxyJump);
    }

    [Fact]
    public void WatchOnlyWithSsh()
    {
        var d = new ServerDraft { Name = "w", Host = "192.0.2.9", UseRdp = true, Watch = true };
        Assert.False(d.Build().Watch);
        var l = LinuxDraft();
        l.Watch = true;
        Assert.True(l.Build().Watch);
    }

    [Fact]
    public void VncAndRdpOptions()
    {
        var d = new ServerDraft
        {
            Name = "w", Host = "192.0.2.9", Os = ServerOS.Windows,
            UseVnc = true, VncPassword = "x", VncUser = " admin ",
            UseRdp = true, RdpUser = " ", RdpSize = RdpSize.Hd1080, RdpShareDrives = true,
        };
        var s = d.Build();
        Assert.Equal(new VncAccess(5900, true, null, "admin"), s.Vnc);
        Assert.Equal(new RdpAccess(3389, null, 1920, 1080, true), s.Rdp);
        Assert.Equal(RdpSize.Hd1080, ServerDraft.From(s).RdpSize);
    }

    [Fact]
    public void Presets()
    {
        var vnc = ServerDraft.New(NewServerKind.WindowsVnc);
        Assert.True(vnc is { Os: ServerOS.Windows, UseVnc: true, UseSsh: false, UseRdp: false });
        var rdp = ServerDraft.New(NewServerKind.WindowsRdp);
        Assert.True(rdp is { Os: ServerOS.Windows, UseRdp: true, UseSsh: false, UseVnc: false });
        var ssh = ServerDraft.New(NewServerKind.LinuxSsh);
        Assert.True(ssh is { Os: ServerOS.Linux, UseSsh: true, SshPort: "22" });
    }
}
