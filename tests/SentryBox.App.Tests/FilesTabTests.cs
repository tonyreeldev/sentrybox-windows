using SentryBox.App.ViewModels;
using SentryBox.Core;
using SentryBox.Core.Files;
using SentryBox.Core.Tests;

namespace SentryBox.App.Tests;

public sealed class FilesTabTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-files-" + Guid.NewGuid());
    private readonly MemoryRemoteFiles _files = new();

    private static readonly Server Prod = new(Guid.NewGuid(), "app-prod", "", "192.0.2.5", ServerOS.Linux,
        Ssh: new SshAccess(22, "deployer", new SshAuth.Agent()));

    public FilesTabTests()
    {
        Directory.CreateDirectory(_dir);
        _files.MakeDirectory("/home/u");
        _files.MakeDirectory("/home/u/app");
        _files.Put("/home/u/app/.env", "A=1\n", 0b110_000_000);
        _files.Put("/home/u/notas.txt", "hola\n");
        _files.Put("/home/u/logo.png", "x");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private FilesTabViewModel Make()
    {
        var store = new ServerStore(Path.Combine(_dir, "servers.json"));
        store.Save([Prod]);
        var main = new MainViewModel(new ServerCatalog(store, new MemorySecretStore()));
        return new FilesTabViewModel(main, Prod, _ => Task.FromResult<IRemoteFiles>(_files)) { DownloadsDir = _dir };
    }

    [Fact]
    public async Task StartsAtHomeFoldersFirstAndNavigates()
    {
        var tab = Make();
        await tab.Start();
        Assert.Equal("/home/u", tab.Path);
        Assert.Equal(["app", "logo.png", "notas.txt"], tab.Rows.Select(r => r.Name));
        Assert.Equal("Editar", tab.Rows[2].ActionText);
        Assert.Equal("Descargar", tab.Rows[1].ActionText);

        await tab.Open(tab.Rows[0]);
        Assert.Equal("/home/u/app", tab.Path);
        Assert.True(tab.CanGoBack);
        await tab.BackCommand.ExecuteAsync(null);
        Assert.Equal("/home/u", tab.Path);
        Assert.True(tab.CanGoForward);

        await tab.GoTo("/no/existe");
        Assert.Equal("/home/u", tab.Path);
        Assert.NotNull(tab.Error);
    }

    [Fact]
    public async Task EditAndSaveKeepsBackup()
    {
        var tab = Make();
        await tab.Start();
        await tab.GoTo("/home/u/app");
        await tab.Open(tab.Rows.Single(r => r.Name == ".env"));
        var editor = Assert.IsType<EditorViewModel>(tab.Editor);
        Assert.True(editor.IsEditing);
        Assert.Equal("A=1\n", editor.Text);
        Assert.Contains("LF · UTF-8", editor.StatusLine);

        editor.Text = "A=2\n";
        Assert.True(editor.IsDirty);
        Assert.Equal("1 línea modificada", editor.ChangesLine);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(editor.IsDirty);
        Assert.Equal("Guardado · respaldo en .env.bak", editor.Message);
        Assert.Equal("A=2\n", _files.Text("/home/u/app/.env"));
        Assert.Equal("A=1\n", _files.Text("/home/u/app/.env.bak"));
        Assert.Equal(0b110_000_000, _files.File("/home/u/app/.env.bak")!.Mode);
        Assert.Single(editor.Backups);

        await editor.Restore(editor.Backups[0]);
        Assert.Equal("A=1\n", editor.Text);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task ConflictAsksBeforeOverwriting()
    {
        var tab = Make();
        await tab.Start();
        await tab.Edit("/home/u/notas.txt");
        var editor = tab.Editor!;
        _files.Put("/home/u/notas.txt", "otro\n");
        editor.Text = "mío\n";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(editor.Prompt);
        Assert.Contains("cambió en el servidor", editor.Prompt!.Title);
        Assert.Equal("otro\n", _files.Text("/home/u/notas.txt"));

        editor.Prompt.Buttons.Single(b => b.Primary).Command.Execute(null);
        await Task.Delay(50);
        Assert.Equal("mío\n", _files.Text("/home/u/notas.txt"));
        Assert.Equal("otro\n", _files.Text("/home/u/notas.txt.bak"));
    }

    [Fact]
    public void DownloadsWithUniqueName()
    {
        File.WriteAllText(Path.Combine(_dir, "notas.txt"), "local");
        Assert.Equal(Path.Combine(_dir, "notas (2).txt"), FilesTabViewModel.UniqueLocalPath("notas.txt", _dir));
        File.WriteAllText(Path.Combine(_dir, ".env"), "local");
        Assert.Equal(Path.Combine(_dir, ".env (2)"), FilesTabViewModel.UniqueLocalPath(".env", _dir));
    }

    [Fact]
    public async Task NewFolderAndDeleteAskFirst()
    {
        var tab = Make();
        await tab.Start();
        tab.NewFolderCommand.Execute(null);
        tab.Prompt!.Input = "datos";
        tab.Prompt.Buttons.Single(b => b.Primary).Command.Execute(null);
        await Task.Delay(50);
        Assert.Contains(tab.Rows, r => r.Name == "datos" && r.IsDirectory);

        tab.DeleteCommand.Execute(tab.Rows.Single(r => r.Name == "notas.txt"));
        Assert.Equal("¿Borrar «notas.txt»?", tab.Prompt!.Title);
        Assert.NotNull(_files.File("/home/u/notas.txt"));
        tab.Prompt.Buttons.Single(b => b.Danger).Command.Execute(null);
        await Task.Delay(50);
        Assert.Null(_files.File("/home/u/notas.txt"));
    }

    [Fact]
    public void SyntaxDetection()
    {
        Assert.Equal(("YAML", ".yaml"), SyntaxNames.Detect("docker-compose.yml"));
        Assert.Equal("Variables (.env)", SyntaxNames.DisplayName(".env.local"));
        Assert.Equal("Dockerfile", SyntaxNames.DisplayName("Dockerfile"));
        Assert.Equal(("Texto", null), SyntaxNames.Detect("x.yml.bak"));
        Assert.Equal("PowerShell", SyntaxNames.DisplayName("run.ps1"));
    }
}

public class ServerFormTestTests
{
    [Fact]
    public async Task TestShowsLinesAndDetectsOs()
    {
        (string, SshAccess?, int?, int?)? asked = null;
        var form = new ServerFormViewModel(ServerDraft.New(NewServerKind.LinuxSsh), "Nuevo", (_, _, _) => { })
        {
            Tester = (h, s, v, r) =>
            {
                asked = (h, s, v, r);
                return Task.FromResult(new ConnectionReport([DiagnosisLine.Ok("SSH: el puerto 22 responde.")], ServerOS.Windows));
            },
        };
        form.Host = "10.0.0.9";
        Assert.True(form.CanTest);
        await form.TestCommand.ExecuteAsync(null);
        Assert.Equal("10.0.0.9", asked!.Value.Item1);
        Assert.Equal(22, asked.Value.Item2!.Port);
        Assert.Equal(ServerOS.Windows, form.Os);
        Assert.Equal([DiagnosisLevel.Warning, DiagnosisLevel.Ok], form.TestLines.Select(l => l.Line.Level));
        Assert.StartsWith("Sin usuario SSH", form.TestLines[0].Text);
        Assert.False(form.IsTesting);

        form.SshPort = "x";
        await form.TestCommand.ExecuteAsync(null);
        Assert.Equal("El puerto de SSH no es válido.", form.TestLines.Single().Text);
        Assert.False(new ServerFormViewModel(ServerDraft.New(NewServerKind.LinuxSsh), "Nuevo", (_, _, _) => { }).CanTest);
    }
}

public sealed class QuickSwitcherViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-qs-" + Guid.NewGuid());
    public QuickSwitcherViewModelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void FiltersMovesAndGoesEvenWhenListFilterHidesIt()
    {
        var a = new Server(Guid.NewGuid(), "app-prod", "Oficina", "192.0.2.5", ServerOS.Linux, Ssh: new SshAccess(22, "u", new SshAuth.Agent()));
        var b = new Server(Guid.NewGuid(), "backup", "", "192.0.2.6", ServerOS.Linux, Rdp: new RdpAccess());
        var store = new ServerStore(Path.Combine(_dir, "servers.json"));
        store.Save([a, b]);
        var main = new MainViewModel(new ServerCatalog(store, new MemorySecretStore()));
        main.Load();
        main.Search = "app";
        Assert.DoesNotContain(main.Entries.OfType<ServerItemViewModel>(), i => i.Name == "backup");

        var sw = main.CreateSwitcher();
        Assert.Equal(2, sw.Results.Count);
        sw.Query = "back";
        Assert.Equal("backup", sw.Current!.Name);
        sw.Query = "zzz";
        Assert.True(sw.IsEmpty);
        sw.Query = "";
        sw.Move(1);
        Assert.Equal("backup", sw.Current!.Name);
        sw.Move(1);
        Assert.Equal("app-prod", sw.Current!.Name);
        sw.Move(-1);

        var done = false;
        sw.Done += (_, _) => done = true;
        sw.Go(connect: false);
        Assert.True(done);
        Assert.Equal("", main.Search);
        Assert.Equal("backup", main.Selected!.Name);
        Assert.True(main.ShowingDetail);
    }
}

public sealed class ServerFormFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-form-" + Guid.NewGuid());
    public ServerFormFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private ProfileSources None => new(Path.Combine(_dir, "x"), Path.Combine(_dir, "y"));
    private static ServerFormViewModel Form() => new(ServerDraft.New(NewServerKind.LinuxSsh), "Nuevo", (_, _, _) => { });

    [Fact]
    public void NoteFillsTheForm()
    {
        var note = Path.Combine(_dir, "nota.md");
        File.WriteAllText(note, "Nombre: Web\nHost: 10.0.0.9\nUsuario: root\nPuerto: 2200\n");
        var form = Form();
        form.LoadFromFile(note, None);
        Assert.Equal(("Web", "10.0.0.9", "root", "2200", SshAuthKind.Agent), (form.Name, form.Host, form.SshUser, form.SshPort, form.AuthKind));
        Assert.StartsWith("Desde ", form.LoadedFrom);
        Assert.Null(form.Error);
    }

    [Fact]
    public void SeveralHostsAskWhichUnlessTypedMatches()
    {
        var config = Path.Combine(_dir, "config");
        File.WriteAllText(config, "Host a\n  HostName 10.0.0.1\n  User u1\nHost b\n  HostName 10.0.0.2\n  User u2\n");
        var form = Form();
        form.LoadFromFile(config, None);
        Assert.True(form.HasFileHosts);
        form.ChooseFileHostCommand.Execute(form.FileHosts[1]);
        Assert.Equal(("10.0.0.2", "u2"), (form.Host, form.SshUser));
        Assert.False(form.HasFileHosts);

        var typed = Form();
        typed.Host = "10.0.0.1";
        typed.LoadFromFile(config, None);
        Assert.False(typed.HasFileHosts);
        Assert.Equal("u1", typed.SshUser);

        var empty = Form();
        File.WriteAllText(Path.Combine(_dir, "vacio.txt"), "nada");
        empty.LoadFromFile(Path.Combine(_dir, "vacio.txt"), None);
        Assert.StartsWith("No encontré datos", empty.Error);
    }

    [Fact]
    public void ChoosingKeyOnlyFillsEmptyFields()
    {
        var ppk = Path.Combine(_dir, "k.ppk");
        File.WriteAllText(ppk, "PuTTY-User-Key-File-3: ssh-ed25519\nComment: deployer@app-prod\n");
        var form = Form();
        form.Host = "192.0.2.5";
        form.KeyChosen(ppk, None);
        Assert.Equal("192.0.2.5", form.Host);
        Assert.Equal("deployer", form.SshUser);
        Assert.Equal(SshAuthKind.Key, form.AuthKind);
        Assert.Equal(SshPaths.Abbreviate(ppk), form.KeyPath);
    }
}

public sealed class HomeAndSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-home-" + Guid.NewGuid());
    public HomeAndSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly Server Up = new(Guid.NewGuid(), "app", "", "192.0.2.5", ServerOS.Linux,
        Ssh: new SshAccess(22, "u", new SshAuth.Agent()), Watch: true);
    private static readonly Server Down = new(Guid.NewGuid(), "caido", "", "192.0.2.9", ServerOS.Windows, Rdp: new RdpAccess());

    private MainViewModel Make(params Server[] servers)
    {
        var store = new ServerStore(Path.Combine(_dir, "servers.json"));
        store.Save(servers);
        var vm = new MainViewModel(new ServerCatalog(store, new MemorySecretStore()),
            probe: (host, _) => Task.FromResult(host == Up.Host))
        { SettingsStore = new SettingsStore(Path.Combine(_dir, "settings.json")), TerminalProfiles = () => WtProfiles.None };
        vm.Load();
        return vm;
    }

    [Fact]
    public async Task HomeSummarizesAndLeadsToServers()
    {
        var vm = Make(Up, Down);
        await vm.RefreshHealthAsync();
        var home = vm.Home;
        Assert.Equal((2, 1, 1, 1), (home.Total, home.Online, home.Offline, home.WatchedCount));
        Assert.Equal("caido", home.Attention.Single().Title);
        Assert.False(home.AllGood);
        Assert.Equal(["app"], home.Watched.Select(w => w.Name));

        home.Attention[0].OpenCommand.Execute(null);
        Assert.Equal("caido", vm.Selected!.Name);
        vm.GoHome();
        Assert.Null(vm.Selected);
        Assert.True(vm.ShowingDetail);
        Assert.True(vm.IsHome);

        vm.NewLocalTerminal();
        Assert.Equal("Terminal local", vm.Home.Sessions.Single().Title);
        Assert.False(vm.IsHome);
        vm.GoHome();
        Assert.Null(vm.SelectedTab);
        vm.Home.Sessions[0].OpenCommand.Execute(null);
        Assert.NotNull(vm.SelectedTab);
    }

    [Fact]
    public void EmptyHomeAndGreeting()
    {
        var vm = Make();
        Assert.False(vm.Home.HasServers);
        Assert.False(vm.Home.AllGood);
        Assert.Equal("Buenos días", HomeViewModel.GreetingFor(new DateTime(2026, 12, 11, 9, 0, 0)));
        Assert.Equal("Buenas tardes", HomeViewModel.GreetingFor(new DateTime(2026, 12, 11, 15, 0, 0)));
        Assert.Equal("Buenas noches", HomeViewModel.GreetingFor(new DateTime(2026, 12, 11, 22, 0, 0)));
    }

    [Fact]
    public void SettingsSaveShellAndLoginItem()
    {
        var vm = Make(Up);
        var login = false;
        var settings = new SettingsViewModel(vm, Path.Combine(_dir, "servers.json"), () => login, on => login = on);
        settings.Shell = settings.ShellOptions.Single(o => o.Kind == LocalShellKind.Cmd);
        Assert.Equal(LocalShellKind.Cmd, new SettingsStore(Path.Combine(_dir, "settings.json")).Load().LocalShell);
        vm.NewLocalTerminal();
        var tab = Assert.IsType<LocalTerminalTabViewModel>(vm.Tabs.Single());
        Assert.Equal("cmd.exe", tab.Command.App);
        Assert.StartsWith("Símbolo del sistema", tab.HeaderText);

        settings.OpenAtLogin = true;
        Assert.True(login);
        Assert.True(settings.OpenAtLogin);
        Assert.Equal(4, settings.DataPaths.Count);
    }
}
