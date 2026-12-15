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

    private MainViewModel Make(HostKeyStatus? probe, Prompts? prompts = null, params Server[] servers) =>
        Make(_ => probe, _ => true, prompts, servers);

    private MainViewModel Make(Func<Server, HostKeyStatus?> keys, Func<string, bool> up, Prompts? prompts, params Server[] servers)
    {
        var file = Path.Combine(_dir, "servers.json");
        new ServerStore(file).Save(servers.Length == 0 ? [Web] : servers);
        var catalog = new ServerCatalog(new ServerStore(file), _secrets);
        var connector = new SshConnector(new KnownHosts(Path.Combine(_dir, "known_hosts")), _secrets, () => catalog.Servers, () => []);
        var vm = new MainViewModel(catalog, probe: (host, _) => Task.FromResult(up(host)), pool: new SshSessionPool(connector), monitorReader: new Reader())
        {
            HostKeyProbe = s => Task.FromResult(keys(s)),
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

    // ═══ Monitor automático de Inicio ═══

    private static readonly Server Api = new(Guid.NewGuid(), "api-02", "", "192.0.2.11", ServerOS.Linux,
        Ssh: new SshAccess(22, "root", new SshAuth.Agent()));
    private static readonly Server Nuevo = new(Guid.NewGuid(), "nuevo", "", "192.0.2.12", ServerOS.Linux,
        Ssh: new SshAccess(22, "root", new SshAuth.Agent()));
    private static readonly Server Caido = new(Guid.NewGuid(), "caido", "", "192.0.2.13", ServerOS.Linux,
        Ssh: new SshAccess(22, "root", new SshAuth.Agent()));

    private MainViewModel Fleet() => Make(
        s => s.Id == Nuevo.Id ? new HostKeyStatus.Unknown(Key) : new HostKeyStatus.Known(),
        host => host != Caido.Host, null, Web, Api, Nuevo, Caido, Bastioned);

    [Fact]
    public async Task HomeTurnsOnOnlyOnlineWithKnownKeyAndOffWhenLeaving()
    {
        var vm = Fleet();
        vm.HomeGrace = TimeSpan.Zero; // sin plazo: se apaga al salir
        await vm.RefreshHealthAsync();
        vm.WindowVisible = true; // Inicio a la vista
        await vm.StartHomeMonitor();
        Assert.Equal(new[] { Web.Id, Api.Id }.Order(), vm.Monitor!.Peeking.Order());
        Assert.Equal(new[] { Nuevo.Id, Bastioned.Id }.Order(), vm.HomeSkipped.Order());
        Assert.False(vm.IsManualPeek(Web.Id)); // los de Inicio no llevan el icono verde
        Assert.Equal("2 sin monitor: confirma su huella abriendo la terminal una vez.", vm.Home.SkippedText);

        vm.NewLocalTerminal(); // sale de Inicio
        Assert.Empty(vm.Monitor.Peeking);
    }

    [Fact]
    public async Task ManualPeekSurvivesLeavingHome()
    {
        var vm = Fleet();
        await vm.RefreshHealthAsync();
        await vm.ToggleQuickMonitor(Web); // a mano, antes de ver Inicio
        vm.WindowVisible = true;
        await vm.StartHomeMonitor();
        Assert.True(vm.IsManualPeek(Web.Id));
        Assert.Contains(Api.Id, vm.HomePeeks);
        vm.HomeGrace = TimeSpan.Zero;
        vm.WindowVisible = false; // ventana a la bandeja
        Assert.Equal([Web.Id], vm.Monitor!.Peeking);
    }

    [Fact]
    public async Task ComingBackSoonKeepsHomeMonitor()
    {
        var vm = Fleet();
        vm.HomeGrace = TimeSpan.FromMilliseconds(300);
        await vm.RefreshHealthAsync();
        vm.WindowVisible = true;
        await vm.StartHomeMonitor();
        var before = vm.Monitor!.Peeking.ToHashSet();
        Assert.NotEmpty(before);
        vm.WindowVisible = false; // sale de Inicio un momento
        Assert.Equal(before, vm.Monitor.Peeking.ToHashSet());
        vm.WindowVisible = true; // vuelve antes del plazo
        await Task.Delay(600);
        Assert.Equal(before, vm.Monitor.Peeking.ToHashSet());
        Assert.Equal(before, vm.HomePeeks.ToHashSet());
        vm.WindowVisible = false; // sale y no vuelve
        await Task.Delay(600);
        Assert.Empty(vm.Monitor.Peeking);
        Assert.Empty(vm.HomePeeks);
    }

    [Fact]
    public async Task PauseAndResume()
    {
        var vm = Fleet();
        await vm.RefreshHealthAsync();
        vm.WindowVisible = true;
        await vm.StartHomeMonitor();
        Assert.NotEmpty(vm.Monitor!.Peeking);
        vm.ToggleHomeMonitorPause();
        Assert.True(vm.HomeMonitorPaused);
        Assert.Empty(vm.Monitor.Peeking);
        Assert.Equal("Reanudar monitoreo", vm.Home.PauseLabel);
        await vm.StartHomeMonitor(); // en pausa no enciende nada
        Assert.Empty(vm.Monitor.Peeking);
        vm.ToggleHomeMonitorPause();
        await vm.StartHomeMonitor();
        Assert.Equal(2, vm.Monitor.Peeking.Count);
    }

    [Fact]
    public async Task TurningOffAHomePeekByHandRemovesItFromHome()
    {
        var vm = Fleet();
        await vm.RefreshHealthAsync();
        vm.WindowVisible = true;
        await vm.StartHomeMonitor();
        await vm.ToggleQuickMonitor(Api);
        Assert.DoesNotContain(Api.Id, vm.HomePeeks);
        Assert.False(vm.IsPeeking(Api.Id));
    }

    [Fact]
    public async Task HomeCardsAndLastSeen()
    {
        var vm = Fleet();
        await vm.RefreshHealthAsync();
        vm.Home.Refresh();
        Assert.Contains(Web.Id, vm.LastSeen.Keys);
        Assert.DoesNotContain(Caido.Id, vm.LastSeen.Keys);
        Assert.Equal("caido", vm.Home.OfflineCards.Single().Name);
        Assert.Equal(["api-02", "interno", "nuevo", "web-01"], vm.Home.Fleet.Select(c => c.Name));
        vm.Home.Filter = Core.Monitor.FleetFilter.Windows;
        Assert.True(vm.Home.FleetEmpty);
    }
}

public class ReorderTests
{
    [Fact]
    public void MovesInsteadOfRebuilding()
    {
        string a = "a", b = "b", c = "c", d = "d";
        var list = new System.Collections.ObjectModel.ObservableCollection<string>([a, b, c]);
        var resets = 0;
        var changes = 0;
        list.CollectionChanged += (_, e) =>
        {
            changes++;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        };
        SentryBox.App.ViewModels.HomeViewModel.Reorder(list, [c, a, d]);
        Assert.Equal([c, a, d], list);
        Assert.Equal(0, resets);
        Assert.Equal(3, changes); // quitar b, mover c, insertar d
        changes = 0;
        SentryBox.App.ViewModels.HomeViewModel.Reorder(list, [c, a, d]);
        Assert.Equal(0, changes);
    }
}

public class SidebarDotTests
{
    [Fact]
    public void RespondingServerKeepsGreenDotWithSlowLatency()
    {
        var server = new SentryBox.Core.Server(Guid.NewGuid(), "web-ejemplo", "", "192.0.2.10", SentryBox.Core.ServerOS.Linux, null, null, null, false);
        var slow = SentryBox.Core.ServerStatus.Online(150);
        var badge = SentryBox.Core.Monitor.SidebarBadge.Of(slow, SentryBox.Core.Monitor.Fleet.Issues(null, 150), false);
        var item = new SentryBox.App.ViewModels.ServerItemViewModel(server, slow);
        item.SetBadge(badge, false, online: true);
        Assert.True(item.BadgeDanger); // la cifra sigue en rojo
        Assert.Equal("#ff22c55e", item.DotBrush.ToString()!.ToLowerInvariant());
        var off = SentryBox.Core.ServerStatus.Offline;
        item.SetBadge(SentryBox.Core.Monitor.SidebarBadge.Of(off, [], false), false, online: false);
        Assert.NotEqual("#ff22c55e", item.DotBrush.ToString()!.ToLowerInvariant());
    }
}
