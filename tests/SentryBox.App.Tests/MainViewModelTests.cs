using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-app-" + Guid.NewGuid());
    private readonly MemorySecretStore _secrets = new();
    private readonly HashSet<string> _up = [];

    private static readonly Server Prod = new(Guid.NewGuid(), "app-prod", "Oficina", "192.0.2.5", ServerOS.Linux,
        Ssh: new SshAccess(22, "deployer", new SshAuth.Agent()));
    private static readonly Server Desk = new(Guid.NewGuid(), "Servidor 30", "Clientes", "192.0.2.20", ServerOS.Windows,
        Vnc: new VncAccess(5900, false), Rdp: new RdpAccess());
    private static readonly Server Nas = new(Guid.NewGuid(), "nas", "", "192.0.2.30", ServerOS.Linux,
        Ssh: new SshAccess(2222, "root", new SshAuth.Agent()));

    public MainViewModelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private string File => Path.Combine(_dir, "servers.json");

    private MainViewModel Make(params Server[] servers)
    {
        new ServerStore(File).Save(servers);
        var vm = new MainViewModel(new ServerCatalog(new ServerStore(File), _secrets),
            probe: (host, _) => Task.FromResult(_up.Contains(host)));
        vm.Load();
        return vm;
    }

    private static List<string> Names(MainViewModel vm) =>
        vm.Entries.OfType<ServerItemViewModel>().Select(i => i.Name).ToList();

    private static List<string> Headers(MainViewModel vm) =>
        vm.Entries.OfType<GroupHeaderViewModel>().Select(h => h.Title).ToList();

    [Fact]
    public void FormOffersExistingGroups()
    {
        var vm = Make(Prod, Desk, Nas, Prod with { Id = Guid.NewGuid(), Name = "app-dev", Group = "oficina" });
        Assert.Equal(["Clientes", "Oficina"], vm.CreateForm(NewServerKind.LinuxSsh).GroupOptions);
    }

    [Fact]
    public void AccessesRevealSavedPasswordUntilAnotherServer()
    {
        _secrets.Set("vnc-secreta", SecretAccounts.Account(Desk.Id, SecretKind.Vnc));
        var desk = Desk with { Vnc = new VncAccess(5900, true) };
        var vm = Make(Prod, desk);
        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "Servidor 30");

        var lines = vm.Selected!.Accesses;
        Assert.True(lines[0].CanReveal);                        // VNC con contraseña lleva ojo
        Assert.False(lines[1].CanReveal);                       // RDP no
        var vnc = lines.Single(l => l.CanReveal);
        Assert.Equal("", vnc.Secret);
        vnc.IsRevealed = true;
        Assert.Equal("vnc-secreta", vnc.Secret);

        vm.Load();                                              // refresco de la lista: sigue a la vista
        Assert.Equal("vnc-secreta", vm.Selected!.Accesses.Single(l => l.CanReveal).Secret);

        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "app-prod");
        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "Servidor 30");
        Assert.False(vm.Selected!.Accesses.Single(l => l.CanReveal).IsRevealed);
    }

    [Fact]
    public void LoadsGroupedWithCounts()
    {
        var vm = Make(Prod, Desk, Nas);
        Assert.Equal(["CLIENTES", "OFICINA", "SIN GRUPO"], Headers(vm));
        Assert.Equal("0/3", vm.SidebarCount);
        Assert.Equal("Proto: Todos", vm.ProtocolMenuLabel);
        Assert.Equal(["Servidor 30", "app-prod", "nas"], Names(vm));
        Assert.Equal([3, 2, 1, 1], vm.Chips.Select(c => c.Count));
        Assert.Equal(["Todos", "SSH", "VNC", "RDP"], vm.Chips.Select(c => c.Label));
        Assert.Equal("3 servidores", vm.Summary);
    }

    [Fact]
    public void GroupsCollapseAndProtocolMenuLabel()
    {
        var vm = Make(Prod, Desk, Nas);
        vm.Entries.OfType<GroupHeaderViewModel>().First(h => h.Title == "OFICINA").ToggleCommand.Execute(null);
        Assert.DoesNotContain("app-prod", Names(vm));
        Assert.True(vm.Entries.OfType<GroupHeaderViewModel>().First(h => h.Title == "OFICINA").Collapsed);
        vm.Entries.OfType<GroupHeaderViewModel>().First(h => h.Title == "OFICINA").ToggleCommand.Execute(null);
        Assert.Contains("app-prod", Names(vm));
        vm.ProtocolFilter = ProtocolFilter.Ssh;
        Assert.Equal("SSH (2)", vm.ProtocolMenuLabel);
    }

    [Fact]
    public void SearchAndChipsFilter()
    {
        var vm = Make(Prod, Desk, Nas);
        vm.Search = "192.0.2.3";
        Assert.Equal(["nas"], Names(vm));
        vm.Search = "";
        vm.Chips.Single(c => c.Filter == ProtocolFilter.Rdp).Select();
        Assert.Equal(["Servidor 30"], Names(vm));
        Assert.True(vm.Chips.Single(c => c.Filter == ProtocolFilter.Rdp).IsSelected);
        Assert.False(vm.Chips.Single(c => c.Filter == ProtocolFilter.All).IsSelected);
    }

    [Fact]
    public void EmptyResultExplainsWhy()
    {
        var vm = Make(Prod);
        vm.Search = "zzz";
        Assert.Empty(vm.Entries);
        Assert.Equal("Ningún servidor coincide con la búsqueda o los filtros.", vm.EmptyMessage);
        Assert.Equal("Todavía no hay servidores. Agrega uno con «+».", Make().EmptyMessage);
    }

    [Fact]
    public async Task HealthRefreshUpdatesStatusAndStatusFilter()
    {
        var vm = Make(Prod, Desk, Nas);
        Assert.All(vm.Entries.OfType<ServerItemViewModel>(), i => Assert.Equal("Comprobando…", i.StatusLabel));
        _up.Add("192.0.2.5");
        await vm.RefreshHealthAsync();
        var prod = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "app-prod");
        Assert.True(prod.IsOnline);
        Assert.StartsWith("En línea", prod.StatusLabel);
        // Los que no responden van primero en «SIN CONEXIÓN», sacados de su grupo, con la etiqueta «Sin señal».
        await vm.RefreshHealthAsync();
        Assert.Equal(["SIN CONEXIÓN", "OFICINA"], Headers(vm));
        Assert.Equal(["nas", "Servidor 30", "app-prod"], Names(vm));
        Assert.Equal("Sin señal", vm.Entries.OfType<ServerItemViewModel>().First().Badge);
        Assert.True(vm.Entries.OfType<ServerItemViewModel>().First().BadgeDanger);
        Assert.Equal("1/3", vm.SidebarCount);
        vm.StatusFilter = StatusFilter.Offline;
        Assert.Equal(["nas", "Servidor 30"], Names(vm));
        vm.StatusFilter = StatusFilter.Online;
        Assert.Equal(["app-prod"], Names(vm));
        Assert.Equal(["OFICINA"], Headers(vm)); // con «En línea» no hay grupo «SIN CONEXIÓN»
        Assert.Equal("3 servidores · 1 en línea", vm.Summary);
    }

    [Fact]
    public void SelectionSurvivesRebuildAndHeadersAreNotSelectable()
    {
        var vm = Make(Prod, Desk, Nas);
        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "nas");
        Assert.Equal(Nas.Id, vm.Selected?.Server.Id);
        vm.Search = "na";
        Assert.Equal(Nas.Id, vm.Selected?.Server.Id);
        vm.SelectedEntry = vm.Entries.OfType<GroupHeaderViewModel>().First();
        Assert.Equal(Nas.Id, vm.Selected?.Server.Id);
    }

    [Fact]
    public void NewServerThroughTheForm()
    {
        var vm = Make(Prod);
        var form = vm.CreateForm(NewServerKind.WindowsRdp);
        Assert.Equal("Nuevo servidor · Windows (RDP)", form.Title);
        form.Name = "Oficina-2";
        form.Host = "192.0.2.40";
        form.RdpUser = "admin";
        Assert.True(form.TrySave());
        Assert.Null(form.Error);
        Assert.Equal("Oficina-2", vm.Selected?.Name);
        Assert.Contains("Oficina-2", Names(vm));
        Assert.Equal(2, new ServerStore(File).Load().Count);
    }

    [Fact]
    public void FormErrorsAreShownAndNothingIsSaved()
    {
        var vm = Make(Prod);
        var form = vm.CreateForm(NewServerKind.LinuxSsh);
        form.Name = "x";
        form.Host = "192.0.2.41";
        Assert.False(form.TrySave());
        Assert.Equal("Falta el usuario SSH.", form.Error);
        Assert.Single(new ServerStore(File).Load());
    }

    [Fact]
    public void EditingKeepsIdAndPassword()
    {
        var withPassword = Prod with { Id = Guid.NewGuid(), Ssh = Prod.Ssh! with { Auth = new SshAuth.Password() } };
        var vm = Make(withPassword);
        _secrets.Set("guardada", SecretAccounts.Account(withPassword.Id, SecretKind.Ssh));
        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single();
        var form = vm.CreateEditForm()!;
        Assert.Equal("Editar servidor", form.Title);
        Assert.Equal("app-prod", form.Name);
        form.Name = "app-prod-2";
        Assert.True(form.TrySave());
        Assert.Equal(withPassword.Id, new ServerStore(File).Load().Single().Id);
        Assert.Equal("guardada", _secrets.Get(SecretAccounts.Account(withPassword.Id, SecretKind.Ssh)));
    }

    [Fact]
    public void DeleteAsksFirst()
    {
        var vm = Make(Prod, Nas);
        _secrets.Set("x", SecretAccounts.Account(Nas.Id, SecretKind.Ssh));
        vm.SelectedEntry = vm.Entries.OfType<ServerItemViewModel>().Single(i => i.Name == "nas");
        vm.RequestDeleteCommand.Execute(null);
        Assert.True(vm.ConfirmingDelete);
        vm.CancelDeleteCommand.Execute(null);
        Assert.Equal(2, Names(vm).Count);
        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.Equal(["app-prod"], Names(vm));
        Assert.Null(vm.Selected);
        Assert.False(vm.ConfirmingDelete);
        Assert.Null(_secrets.Get(SecretAccounts.Account(Nas.Id, SecretKind.Ssh)));
    }

    [Fact]
    public void UnreadableListShowsAnErrorAndBlocksSaving()
    {
        System.IO.Directory.CreateDirectory(File);
        var vm = new MainViewModel(new ServerCatalog(new ServerStore(File), _secrets));
        vm.Load();
        Assert.NotNull(vm.Error);
        var form = vm.CreateForm(NewServerKind.WindowsRdp);
        form.Name = "x";
        form.Host = "192.0.2.42";
        Assert.False(form.TrySave());
        Assert.Contains("no se guarda nada", form.Error);
    }

    [Fact]
    public void TemporarySecretsAreAnnounced()
    {
        var vm = new MainViewModel(new ServerCatalog(new ServerStore(File), _secrets), secretsAreTemporary: true);
        Assert.Equal("Modo desarrollo: las contraseñas se guardan solo en memoria.", vm.SecretsNotice);
        Assert.Null(Make().SecretsNotice);
    }
}
