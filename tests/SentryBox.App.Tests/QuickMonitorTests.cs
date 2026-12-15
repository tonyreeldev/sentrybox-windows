using SentryBox.App.ViewModels;
using SentryBox.Core;
using SentryBox.Core.Monitor;

namespace SentryBox.App.Tests;

/// <summary>Botón 〰: monitor sin terminal (como QuickMonitorTests de la Mac).</summary>
public sealed class QuickMonitorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-qm-" + Guid.NewGuid());
    private readonly MemorySecretStore _secrets = new();

    public QuickMonitorTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly Server Web = new(Guid.NewGuid(), "web-01", "", "192.0.2.10", ServerOS.Linux,
        Ssh: new SshAccess(22, "root", new SshAuth.Agent()));
    private static readonly Server Bastioned = new(Guid.NewGuid(), "interno", "", "10.0.0.9", ServerOS.Linux,
        Ssh: new SshAccess(22, "root", new SshAuth.Agent(), ProxyJump: "salto.example.com"));

    private static readonly HostKey Key = new("ssh-ed25519", [1, 2, 3]);

    private sealed class Reader : IMonitorReader
    {
        public int Reads;
        public Task<MonitorReading> Read(Server server, bool watch, CancellationToken ct)
        {
            Interlocked.Increment(ref Reads);
            return Task.FromResult(new MonitorReading(new MonitorSample(DateTimeOffset.Now, 10, 2, 100, 50, null, [], null, 60, "Linux", [], false), null));
        }
        public void Release(Guid serverId) { }
    }

    private sealed class Prompts(bool accept) : ISshPrompts
    {
        public HostKeyStatus? Asked;
        public Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status) { Asked = status; return Task.FromResult(accept); }
        public Task<SecretAnswer?> AskSecret(SecretRequest request) => Task.FromResult<SecretAnswer?>(null);
    }

    private MainViewModel Make(HostKeyStatus? probe, Prompts? prompts = null, params Server[] servers)
    {
        var file = Path.Combine(_dir, "servers.json");
        new ServerStore(file).Save(servers.Length == 0 ? [Web] : servers);
        var catalog = new ServerCatalog(new ServerStore(file), _secrets);
        var connector = new SshConnector(new KnownHosts(Path.Combine(_dir, "known_hosts")), _secrets, () => catalog.Servers, () => []);
        var vm = new MainViewModel(catalog, probe: (_, _) => Task.FromResult(true), pool: new SshSessionPool(connector), monitorReader: new Reader())
        {
            HostKeyProbe = _ => Task.FromResult(probe),
            HostKeyTrust = (_, _) => Trusted++,
            Prompts = prompts,
        };
        vm.Load();
        return vm;
    }

    private int Trusted;

    [Fact]
    public async Task KnownHostKeyTurnsMonitorOnWithoutTab()
    {
        var vm = Make(new HostKeyStatus.Known());
        await vm.ToggleQuickMonitor(Web);
        Assert.True(vm.IsPeeking(Web.Id));
        Assert.True(vm.IsManualPeek(Web.Id));
        Assert.Empty(vm.Tabs);
        await vm.Monitor!.Drain();
        Assert.Equal(MonitorStateKind.Live, vm.Monitor.State(Web.Id).Kind);

        await vm.ToggleQuickMonitor(Web); // otra vez: se apaga
        Assert.False(vm.IsPeeking(Web.Id));
    }

    [Fact]
    public async Task UnknownHostKeyAsksAndThenTurnsMonitorOn()
    {
        var prompts = new Prompts(accept: true);
        var vm = Make(new HostKeyStatus.Unknown(Key), prompts);
        await vm.ToggleQuickMonitor(Web);
        Assert.IsType<HostKeyStatus.Unknown>(prompts.Asked);
        Assert.Equal(1, Trusted);
        Assert.True(vm.IsPeeking(Web.Id));
        Assert.Empty(vm.Tabs); // al aceptar enciende el monitor, no abre la terminal
    }

    [Fact]
    public async Task RejectedHostKeyLeavesMonitorOff()
    {
        var vm = Make(new HostKeyStatus.Changed(Key, Key), new Prompts(accept: false));
        await vm.ToggleQuickMonitor(Web);
        Assert.False(vm.IsPeeking(Web.Id));
        Assert.Equal(0, Trusted);
    }

    [Fact]
    public async Task UnreachableAndBastionShowNotice()
    {
        var vm = Make(null, null, Web, Bastioned);
        await vm.ToggleQuickMonitor(Web);
        Assert.False(vm.IsPeeking(Web.Id));
        Assert.Equal("No se pudo contactar al servidor web-01 (192.0.2.10:22).", vm.Notice);
        await vm.ToggleQuickMonitor(Bastioned);
        Assert.Equal("interno se conecta por un bastión: abre la terminal para ver su monitor.", vm.Notice);
        Assert.False(vm.IsPeeking(Bastioned.Id));
    }

    [Fact]
    public async Task ServerWithoutSshIsIgnored()
    {
        var rdp = new Server(Guid.NewGuid(), "escritorio", "", "192.0.2.40", ServerOS.Windows, Rdp: new RdpAccess());
        var vm = Make(new HostKeyStatus.Known(), null, rdp);
        await vm.ToggleQuickMonitor(rdp);
        Assert.False(vm.IsPeeking(rdp.Id));
        Assert.Null(vm.Notice);
    }
}
