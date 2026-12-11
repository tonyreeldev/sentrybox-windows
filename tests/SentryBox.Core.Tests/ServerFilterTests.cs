using SentryBox.Core;

namespace SentryBox.Core.Tests;

public class ServerFilterTests
{
    private static readonly Server SshOnly = new(Guid.NewGuid(), "ssh", "Oficina", "192.0.2.1", ServerOS.Linux,
        Ssh: new SshAccess(22, "u", new SshAuth.Agent()));
    private static readonly Server VncOnly = new(Guid.NewGuid(), "vnc", "", "192.0.2.2", ServerOS.Windows,
        Vnc: new VncAccess(5900, false));
    private static readonly Server Both = new(Guid.NewGuid(), "both", "Clientes", "192.0.2.3", ServerOS.Windows,
        Ssh: new SshAccess(22, "u", new SshAuth.Agent()), Rdp: new RdpAccess());
    private static readonly Server[] All = [SshOnly, VncOnly, Both];

    private static HashSet<string> Names(IEnumerable<ServerGroup> groups) =>
        groups.SelectMany(g => g.Servers).Select(s => s.Name).ToHashSet();

    private static ServerStatus Unknown(Server _) => ServerStatus.Checking;

    [Fact]
    public void FiltersByConnectionType()
    {
        Assert.Equal(["ssh", "both"], Names(ServerFilter.Apply(All, "", ProtocolFilter.Ssh, StatusFilter.All, Unknown)));
        Assert.Equal(["vnc"], Names(ServerFilter.Apply(All, "", ProtocolFilter.Vnc, StatusFilter.All, Unknown)));
        Assert.Equal(["both"], Names(ServerFilter.Apply(All, "", ProtocolFilter.Rdp, StatusFilter.All, Unknown)));
        Assert.Equal(3, Names(ServerFilter.Apply(All, "", ProtocolFilter.All, StatusFilter.All, Unknown)).Count);
    }

    [Fact]
    public void CountsPerType()
    {
        Assert.Equal(2, ServerFilter.Count(All, ProtocolFilter.Ssh));
        Assert.Equal(1, ServerFilter.Count(All, ProtocolFilter.Vnc));
        Assert.Equal(1, ServerFilter.Count(All, ProtocolFilter.Rdp));
        Assert.Equal(3, ServerFilter.Count(All, ProtocolFilter.All));
    }

    [Theory]
    [InlineData("SSH", new[] { "ssh" })]          // nombre, sin mayúsculas
    [InlineData(" 192.0.2.2 ", new[] { "vnc" })]  // host, con espacios alrededor
    [InlineData("clien", new[] { "both" })]       // grupo
    [InlineData("nada", new string[0])]
    public void SearchByNameHostOrGroup(string query, string[] expected)
    {
        Assert.Equal(expected.ToHashSet(), Names(ServerFilter.Apply(All, query, ProtocolFilter.All, StatusFilter.All, Unknown)));
    }

    [Fact]
    public void FiltersByStatus()
    {
        ServerStatus Status(Server s) => s == SshOnly ? ServerStatus.Online(5) : s == VncOnly ? ServerStatus.Offline : ServerStatus.Checking;
        Assert.Equal(["ssh"], Names(ServerFilter.Apply(All, "", ProtocolFilter.All, StatusFilter.Online, Status)));
        // «Sin conexión» no incluye los que se están comprobando.
        Assert.Equal(["vnc"], Names(ServerFilter.Apply(All, "", ProtocolFilter.All, StatusFilter.Offline, Status)));
    }

    [Fact]
    public void ResultIsGrouped()
    {
        var groups = ServerFilter.Apply(All, "", ProtocolFilter.All, StatusFilter.All, Unknown);
        Assert.Equal(["Clientes", "Oficina", "Sin grupo"], groups.Select(g => g.Group));
    }

    [Fact]
    public void ExistingGroupsAreDistinctAndSorted()
    {
        var more = All.Append(SshOnly with { Id = Guid.NewGuid(), Group = "Oficina" });
        Assert.Equal(["Clientes", "Oficina"], ServerFilter.ExistingGroups(more));
    }
}
