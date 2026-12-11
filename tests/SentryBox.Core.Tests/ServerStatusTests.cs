using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SentryBox.Core;

namespace SentryBox.Core.Tests;

public class ServerStatusTests
{
    [Fact]
    public void StatusFromHealth()
    {
        Assert.Equal(ServerStatus.Checking, ServerStatus.From(null, sessionOpen: false));
        Assert.Equal(ServerStatus.Online(12), ServerStatus.From(new ServerHealth(true, true, 12), false));
        Assert.Equal(ServerStatus.Offline, ServerStatus.From(new ServerHealth(false, false), false));
        // Una sesión SSH abierta cuenta como en línea aunque la última prueba fallara.
        Assert.Equal(ServerStatus.Online(null), ServerStatus.From(new ServerHealth(false, false), true));
    }

    [Fact]
    public void Labels()
    {
        Assert.Equal("Comprobando…", ServerStatus.Checking.Label);
        Assert.Equal("En línea · 12 ms", ServerStatus.Online(12).Label);
        Assert.Equal("En línea", ServerStatus.Online(null).Label);
        Assert.Equal("Sin respuesta", ServerStatus.Offline.Label);
        Assert.True(ServerStatus.Online(3).IsOnline);
        Assert.False(ServerStatus.Offline.IsOnline);
        Assert.False(ServerStatus.Checking.IsOnline);
    }
}

public class HealthCheckTests
{
    private static Server Ssh(int port = 22) =>
        new(Guid.NewGuid(), "x", "", "h", ServerOS.Linux, Ssh: new SshAccess(port, "u", new SshAuth.Agent()));

    private static Server Vnc() =>
        new(Guid.NewGuid(), "w", "", "h", ServerOS.Windows, Vnc: new VncAccess(5900, false));

    [Fact]
    public async Task MeasuresLatencyOnlyWhenReachable()
    {
        var up = await HealthCheck.Check(Ssh(), async (_, _) => { await Task.Delay(20); return true; });
        Assert.True(up.Reachable);
        Assert.True(up.LatencyMs >= 15);
        var down = await HealthCheck.Check(Ssh(), (_, _) => Task.FromResult(false));
        Assert.False(down.Reachable);
        Assert.Null(down.LatencyMs);
    }

    [Fact]
    public async Task WindowsVncWithSshPortOpen()
    {
        var h = await HealthCheck.Check(Vnc(), (_, port) => Task.FromResult(port is 5900 or 22));
        Assert.True(h.Reachable && h.SshPortOpen);
    }

    [Fact]
    public async Task AllClosed()
    {
        var h = await HealthCheck.Check(Vnc(), (_, _) => Task.FromResult(false));
        Assert.False(h.Reachable || h.SshPortOpen);
    }

    [Fact]
    public async Task SshServerDoesNotProbe22()
    {
        var ports = new List<int>();
        var h = await HealthCheck.Check(Ssh(2222), (_, port) => { lock (ports) ports.Add(port); return Task.FromResult(true); });
        Assert.True(h.Reachable && h.SshPortOpen);
        Assert.Equal([2222], ports);
    }

    [Fact]
    public async Task ServerWithoutPortsProbes22()
    {
        var s = new Server(Guid.NewGuid(), "n", "", "h", ServerOS.Linux);
        var ports = new List<int>();
        await HealthCheck.Check(s, (_, port) => { lock (ports) ports.Add(port); return Task.FromResult(false); });
        Assert.Equal([22], ports);
    }
}

public class PortProbeTests
{
    [Fact]
    public async Task OpenAndClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.Equal(ProbeResult.Open, await PortProbe.Probe("127.0.0.1", port));
        listener.Stop();
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        Assert.Equal(ProbeResult.Refused, await PortProbe.Probe("127.0.0.1", port));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task TimeoutIsRespected()
    {
        // 192.0.2.0/24 es de documentación: no se enruta, así que no responde.
        var sw = Stopwatch.StartNew();
        var r = await PortProbe.Probe("192.0.2.1", 22, TimeSpan.FromMilliseconds(300));
        Assert.NotEqual(ProbeResult.Open, r);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public async Task InvalidPortIsUnreachable(int port)
    {
        var r = await PortProbe.Probe("127.0.0.1", port);
        Assert.Equal(ProbeOutcome.Unreachable, r.Outcome);
        Assert.Equal("puerto inválido", r.Detail);
    }
}
