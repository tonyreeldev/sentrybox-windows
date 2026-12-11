using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Tests;

public sealed class TabsAndImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-tabs-" + Guid.NewGuid());
    private readonly MemorySecretStore _secrets = new();

    private static readonly Server Prod = new(Guid.NewGuid(), "app-prod", "Oficina", "192.0.2.5", ServerOS.Linux,
        Ssh: new SshAccess(22, "deployer", new SshAuth.Agent()));
    private static readonly Server Desk = new(Guid.NewGuid(), "Servidor 30", "Clientes", "192.0.2.30", ServerOS.Windows,
        Vnc: new VncAccess(5900, false));

    public TabsAndImportTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private string File => Path.Combine(_dir, "servers.json");

    private sealed class NoPrompts : ISshPrompts
    {
        public Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status) => Task.FromResult(false);
        public Task<SecretAnswer?> AskSecret(SecretRequest request) => Task.FromResult<SecretAnswer?>(null);
    }

    private (MainViewModel Vm, ServerCatalog Catalog) Make(params Server[] servers)
    {
        new ServerStore(File).Save(servers);
        var catalog = new ServerCatalog(new ServerStore(File), _secrets);
        var connector = new SshConnector(new KnownHosts(Path.Combine(_dir, "known_hosts")), _secrets, () => catalog.Servers, () => []);
        var vm = new MainViewModel(catalog, probe: (_, _) => Task.FromResult(false), pool: new SshSessionPool(connector))
        {
            Prompts = new NoPrompts(),
        };
        vm.Load();
        return (vm, catalog);
    }

    private static void Select(MainViewModel vm, string name) => vm.SelectByName(name);

    [Fact]
    public void TerminalOnlyForServersWithSsh()
    {
        var (vm, _) = Make(Prod, Desk);
        Select(vm, "Servidor 30");
        Assert.False(vm.CanOpenTerminal);
        vm.OpenTerminal();
        Assert.Empty(vm.Tabs);
        Select(vm, "app-prod");
        Assert.True(vm.CanOpenTerminal);
    }

    [Fact]
    public void OpeningTabsSelectsThemAndListGoesBackToDetail()
    {
        var (vm, _) = Make(Prod, Desk);
        Select(vm, "app-prod");
        vm.OpenTerminal();
        var ssh = Assert.IsType<SshTerminalTabViewModel>(Assert.Single(vm.Tabs));
        Assert.Same(ssh, vm.SelectedTab);
        Assert.True(ssh.IsSelected);
        Assert.False(vm.ShowingDetail);
        Assert.Equal(("app-prod", "SSH", "deployer@192.0.2.5:22"), (ssh.Title, ssh.Badge, ssh.Target));

        Select(vm, "Servidor 30");
        Assert.True(vm.ShowingDetail);
        Assert.False(ssh.IsSelected);
    }

    [Fact]
    public void LocalTerminalsAreNumbered()
    {
        var (vm, _) = Make();
        vm.NewLocalTerminal();
        vm.NewLocalTerminal();
        Assert.Equal(["Terminal local", "Terminal local 2"], vm.Tabs.Select(t => t.Title));
        Assert.All(vm.Tabs, t => Assert.Equal("LOCAL", t.Badge));
    }

    [Fact]
    public void ClosingSelectsNeighbourThenDetail()
    {
        var (vm, _) = Make(Prod);
        vm.NewLocalTerminal();
        vm.NewLocalTerminal();
        vm.NewLocalTerminal();
        var middle = vm.Tabs[1];
        vm.SelectedTab = middle;
        vm.CloseTab(middle);
        Assert.Equal("Terminal local 3", vm.SelectedTab?.Title);
        foreach (var t in vm.Tabs.ToList()) vm.CloseTab(t);
        Assert.Null(vm.SelectedTab);
        Assert.False(vm.HasTabs);
    }

    [Fact]
    public async Task ImportAddsSshToExistingAndCreatesNew()
    {
        var (vm, catalog) = Make(Desk);
        var config = Path.Combine(_dir, "config");
        System.IO.File.WriteAllText(config,
            "Host server30\n  HostName 192.0.2.30\n  User Administrador\n  IdentityFile ~/.ssh/work_ed25519\n" +
            "Host app\n  HostName 192.0.2.5\n  User deployer\n");
        var imported = -1;
        var import = new ImportViewModel(catalog, config, n => imported = n,
            detectOs: (host, _) => Task.FromResult<ServerOS?>(host == "192.0.2.5" ? ServerOS.Windows : null));

        Assert.Equal(["Añadir SSH a «Servidor 30»", "Nuevo"], import.Rows.Select(r => r.Action));
        Assert.True(import.AllSelected);
        Assert.Equal("2 hosts seleccionados para importar", import.Summary);

        await import.DetectSystems();
        Assert.Equal("Windows", import.Rows[1].OsLabel);
        import.Group = "Nuevos";
        Assert.True(import.TryImport());
        Assert.Equal(2, imported);

        var desk = catalog.Find(Desk.Id)!;
        Assert.Equal(Desk.Vnc, desk.Vnc);
        Assert.Equal(new SshAccess(22, "Administrador", new SshAuth.Key("~/.ssh/work_ed25519")), desk.Ssh);
        var app = catalog.Servers.Single(s => s.Name == "app");
        Assert.Equal((ServerOS.Windows, "Nuevos"), (app.Os, app.Group));
        Assert.Equal(2, new ServerStore(File).Load().Count);
    }

    [Fact]
    public void ImportOnlySelectedAndMissingFile()
    {
        var (_, catalog) = Make();
        var config = Path.Combine(_dir, "config");
        System.IO.File.WriteAllText(config, "Host a\n  HostName 192.0.2.1\nHost b\n  HostName 192.0.2.2\n");
        var import = new ImportViewModel(catalog, config, _ => { }, detectOs: (_, _) => Task.FromResult<ServerOS?>(null));
        import.Rows[0].IsSelected = false;
        Assert.False(import.AllSelected);
        Assert.Equal("1 host seleccionado para importar", import.Summary);
        Assert.True(import.TryImport());
        Assert.Equal(["b"], catalog.Servers.Select(s => s.Name));

        var missing = new ImportViewModel(catalog, Path.Combine(_dir, "no-existe"), _ => { });
        Assert.True(missing.Missing);
        Assert.False(missing.CanImport);
    }
}

public sealed class RdpLaunchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-rdp-" + Guid.NewGuid());
    public RdpLaunchTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void DoubleClickOpensRdpWhenNoSsh()
    {
        var file = Path.Combine(_dir, "servers.json");
        var desk = new Server(Guid.NewGuid(), "Escritorio", "", "192.0.2.40", ServerOS.Windows, Rdp: new RdpAccess());
        new ServerStore(file).Save([desk]);
        var vm = new MainViewModel(new ServerCatalog(new ServerStore(file), new MemorySecretStore()), probe: (_, _) => Task.FromResult(false));
        var opened = new List<string>();
        vm.RdpLauncher = s => { opened.Add(s.Name); return "x.rdp"; };
        vm.Load();
        vm.SelectByName("Escritorio");
        Assert.True(vm.CanOpenRdp);
        Assert.False(vm.CanOpenTerminal);
        vm.OpenDefault();
        Assert.Equal(["Escritorio"], opened);

        vm.RdpLauncher = _ => throw new IOException("sin permiso");
        vm.OpenRdp();
        Assert.Equal("No se pudo abrir el escritorio remoto: sin permiso", vm.Error);
    }
}
