using SentryBox.Core;

namespace SentryBox.Core.Tests;

public class ServerTests
{
    private static Server WindowsVnc() =>
        new(Guid.NewGuid(), "Servidor 30", "Clientes", "192.0.2.20", ServerOS.Windows, Vnc: new VncAccess(5900, true));

    [Fact]
    public void PrimaryPortPrefersSshThenVncThenRdp()
    {
        var rdpOnly = WindowsVnc() with { Vnc = null, Rdp = new RdpAccess() };
        Assert.Equal(3389, rdpOnly.PrimaryPort);
        var both = WindowsVnc() with { Ssh = new SshAccess(2222, "admin", new SshAuth.Agent()) };
        Assert.Equal(2222, both.PrimaryPort);
        Assert.Equal(5900, WindowsVnc().PrimaryPort);
        Assert.Null((WindowsVnc() with { Vnc = null }).PrimaryPort);
    }

    [Theory]
    [InlineData("  servidor26 ", "servidor26")]
    [InlineData("[fe80::1]", "fe80::1")]
    [InlineData(" [2001:db8::5] ", "2001:db8::5")]
    public void NormalizeHost(string input, string expected) => Assert.Equal(expected, Server.NormalizeHost(input));

    [Theory]
    [InlineData("servidor26", true)]
    [InlineData("app-prod.example.com", true)]
    [InlineData("192.0.2.5", true)]
    [InlineData("_srv", true)]
    [InlineData("fe80::1%en0", true)]
    [InlineData("2001:db8::5", true)]
    [InlineData("-oProxyCommand=x", false)]
    [InlineData("host con espacio", false)]
    [InlineData("", false)]
    [InlineData("fe80::g", false)]
    [InlineData("a;b", false)]
    public void IsValidHost(string host, bool valid) => Assert.Equal(valid, Server.IsValidHost(host));

    [Fact]
    public void SecretAccountMatchesTheMac()
    {
        var id = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");
        Assert.Equal("6F9619FF-8B86-D011-B42D-00C04FC964FF-ssh", SecretAccounts.Account(id, SecretKind.Ssh));
        Assert.Equal("6F9619FF-8B86-D011-B42D-00C04FC964FF-vnc", SecretAccounts.Account(id, SecretKind.Vnc));
    }
}
