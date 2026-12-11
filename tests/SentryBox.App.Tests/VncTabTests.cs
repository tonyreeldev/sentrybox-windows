using Avalonia.Input;
using SentryBox.App.ViewModels;
using SentryBox.App.Views;
using SentryBox.Core;
using SentryBox.Core.Vnc;

namespace SentryBox.App.Tests;

public sealed class VncTabTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-vnc-" + Guid.NewGuid());
    private readonly MemorySecretStore _secrets = new();
    private readonly List<VncCredentials> _dialed = [];

    private static readonly Server Desk = new(Guid.NewGuid(), "Servidor 30", "Clientes", "192.0.2.30", ServerOS.Windows,
        Vnc: new VncAccess(5900, false), Rdp: new RdpAccess());

    public VncTabTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class FakePrompts : IVncPrompts
    {
        public bool Trust;
        public VncCredentialsAnswer? Answer;
        public int HostKeyAsked, CredentialsAsked;

        public Task<bool> ConfirmVncHostKey(Server server, string address, string display, bool changed)
        {
            HostKeyAsked++;
            return Task.FromResult(Trust);
        }

        public Task<VncCredentialsAnswer?> AskVncCredentials(Server server, bool userRequired, string initialUser, bool retry)
        {
            CredentialsAsked++;
            return Task.FromResult(Answer);
        }
    }

    private (MainViewModel Vm, ServerCatalog Catalog, FakePrompts Prompts, VncKnownHosts Known) Make(params Server[] servers)
    {
        var file = Path.Combine(_dir, "servers.json");
        new ServerStore(file).Save(servers);
        var catalog = new ServerCatalog(new ServerStore(file), _secrets);
        var prompts = new FakePrompts();
        var known = new VncKnownHosts(Path.Combine(_dir, "vnc_known_hosts"));
        var vm = new MainViewModel(catalog, probe: (_, _) => Task.FromResult(false))
        {
            VncPrompts = prompts,
            VncKnownHosts = known,
            // Nunca sale a la red: el «servidor» falla al conectar.
            VncClientFactory = (s, c, k) =>
            {
                _dialed.Add(c);
                return new RfbClient(s.Host, s.Vnc!.Port, c, QualityMode.Automatic, verifier: k,
                    dial: (_, _) => Task.FromException<IRfbStream>(new IOException("sin red en las pruebas")));
            },
            RdpLauncher = _ => throw new InvalidOperationException("no debería abrir RDP"),
        };
        vm.Load();
        vm.SelectByName(servers[0].Name);
        return (vm, catalog, prompts, known);
    }

    [Fact]
    public void DoubleClickPrefersVncOverRdp()
    {
        var (vm, _, _, _) = Make(Desk);
        Assert.True(vm.CanOpenVnc);
        vm.OpenDefault();
        var tab = Assert.IsType<VncTabViewModel>(Assert.Single(vm.Tabs));
        Assert.Equal("VNC", tab.Badge);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("192.0.2.30:5900", tab.Address);
        Assert.Equal(TabState.Connecting, tab.State);
        Assert.Null(Assert.Single(_dialed).Password);   // sin contraseña guardada
    }

    [Fact]
    public void UsesSavedPassword()
    {
        var withPassword = Desk with { Vnc = new VncAccess(5900, HasPassword: true) };
        _secrets.Set("s3creta", SecretAccounts.Account(withPassword.Id, SecretKind.Vnc));
        var (vm, _, _, _) = Make(withPassword);
        vm.OpenVnc();
        Assert.Equal("s3creta", Assert.Single(_dialed).Password);
    }

    [Fact]
    public void ConnectedAndEncryptedStrips()
    {
        var (vm, _, _, _) = Make(Desk);
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.Connected(new ServerInit(1920, 1080, PixelFormat.Bgra32, "SERVER30"), SecurityType.Ra2_256));
        Assert.Equal(TabState.Connected, tab.State);
        Assert.True(tab.Encrypted);
        Assert.Equal("Cifrado", tab.StatusText);
        Assert.Equal("VNC — 192.0.2.30:5900 · SERVER30", tab.HeaderText);
        Assert.False(tab.ShowOverlay);

        tab.Handle(new VncEvent.Connected(new ServerInit(800, 600, PixelFormat.Bgra32, ""), SecurityType.VncAuth));
        Assert.False(tab.Encrypted);
        Assert.StartsWith("La pantalla viaja sin cifrar", tab.FooterText);
    }

    [Fact]
    public void WrongPasswordOffersToRetype()
    {
        var (vm, _, _, _) = Make(Desk);
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.Disconnected(new VncDisconnectReason(RfbErrorKind.AuthFailed, "Authentication failed")));
        Assert.Equal(TabState.Ended, tab.State);
        Assert.Equal("Contraseña VNC incorrecta", tab.Message);
        Assert.True(tab.WrongPassword);
        Assert.True(tab.CanReconnect);
    }

    [Fact]
    public void CredentialsAreSavedAndUsed()
    {
        var (vm, catalog, prompts, _) = Make(Desk);
        prompts.Answer = new VncCredentialsAnswer("clave1", null, Save: true);
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.NeedsCredentials(false));
        Assert.Equal(1, prompts.CredentialsAsked);
        Assert.Equal("clave1", _dialed[^1].Password);
        Assert.Equal("clave1", _secrets.Get(SecretAccounts.Account(Desk.Id, SecretKind.Vnc)));
        Assert.True(catalog.Find(Desk.Id)!.Vnc!.HasPassword);
    }

    [Fact]
    public void CancelledCredentialsEndTheSession()
    {
        var (vm, _, prompts, _) = Make(Desk);
        prompts.Answer = null;
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.NeedsCredentials(false));
        Assert.Equal(TabState.Ended, tab.State);
        Assert.Equal("Conexión cancelada", tab.Message);
    }

    [Fact]
    public void TrustedHostKeyIsSavedAndReconnects()
    {
        var (vm, _, prompts, known) = Make(Desk);
        prompts.Trust = true;
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.HostKey("ab12", "9a-da", Changed: false));
        Assert.Equal(HostKeyCheck.Trusted, known.Check("192.0.2.30", 5900, "ab12"));
        Assert.Equal(2, _dialed.Count);
        Assert.Equal(TabState.Connecting, tab.State);
    }

    [Fact]
    public void RejectedHostKeyEndsWithoutSaving()
    {
        var (vm, _, prompts, known) = Make(Desk);
        prompts.Trust = false;
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.Handle(new VncEvent.HostKey("ab12", "9a-da", Changed: true));
        Assert.Equal(HostKeyCheck.Unknown, known.Check("192.0.2.30", 5900, "ab12"));
        Assert.Equal("Conexión cancelada: huella del servidor sin confirmar", tab.Message);
    }

    [Fact]
    public void SelectingServerGoesToItsVncTab()
    {
        var (vm, _, _, _) = Make(Desk);
        vm.OpenVnc();
        var tab = vm.Tabs[0];
        vm.SelectedTab = null;
        vm.SelectByName("Servidor 30");
        Assert.Same(tab, vm.SelectedTab);
    }

    [Fact]
    public void KeyMapping()
    {
        Assert.Equal(0xFF0Du, KeyMap.Special(Key.Enter));
        Assert.Equal(0xFFBEu, KeyMap.Special(Key.F1));
        Assert.Equal(0xFFC9u, KeyMap.Special(Key.F12));
        Assert.Equal(0xFFB5u, KeyMap.Special(Key.NumPad5));
        Assert.Equal(0xFFEAu, KeyMap.Special(Key.RightAlt));
        Assert.Null(KeyMap.Special(Key.A));
        Assert.Equal('c', KeyMap.Letter(Key.C));
        Assert.Equal('7', KeyMap.Letter(Key.D7));
        Assert.True(KeyMap.IsCtrlOrAlt(0xFFE3));
        Assert.False(KeyMap.IsCtrlOrAlt(0xFFE1));
    }

    [Fact]
    public void TypedTextUsesKeysyms()
    {
        Assert.Equal(0x40u, Keysym.ForCharacter('@'));
        Assert.Equal(0xE9u, Keysym.ForCharacter('é'));
        Assert.Equal(0x010020ACu, Keysym.ForCharacter('€'));
    }

    [Fact]
    public void DetachAndBringBack()
    {
        var (vm, _, _, _) = Make(Desk);
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        tab.PopOutCommand.Execute(null);
        Assert.True(tab.Detached);
        tab.BringBackCommand.Execute(null);
        Assert.False(tab.Detached);

        // Cerrar la pestaña con la pantalla en su ventana: la ventana se va (Detached vuelve a false).
        tab.Detached = true;
        vm.CloseTab(tab);
        Assert.False(tab.Detached);
        Assert.Empty(vm.Tabs);
    }

    [Fact]
    public void UnsupportedSecurityOffersExternalViewer()
    {
        var (vm, _, _, _) = Make(Desk);
        vm.OpenVnc();
        var tab = (VncTabViewModel)vm.Tabs[0];
        var launched = new List<(string File, IReadOnlyList<string> Args)>();
        tab.Launch = (f, a) => launched.Add((f, a));
        tab.FindViewer = () => null;

        tab.Handle(new VncEvent.Disconnected(new VncDisconnectReason(RfbErrorKind.AuthFailed)));
        Assert.False(tab.ShowExternal);

        tab.Handle(new VncEvent.Disconnected(new VncDisconnectReason(RfbErrorKind.UnsupportedSecurity, Offered: [13])));
        Assert.True(tab.ShowExternal);
        Assert.Equal("Descargar TigerVNC", tab.ExternalLabel);
        tab.OpenExternalCommand.Execute(null);
        Assert.Equal("https://tigervnc.org", launched[^1].File);

        tab.FindViewer = () => (ExternalVncViewer.TigerVnc, @"C:\TigerVNC\vncviewer.exe");
        Assert.Equal("Abrir con TigerVNC", tab.ExternalLabel);
        tab.OpenExternalCommand.Execute(null);
        Assert.Equal(@"C:\TigerVNC\vncviewer.exe", launched[^1].File);
        Assert.Equal(["-AlwaysCursor=1", "-CursorType=System", "192.0.2.30::5900"], launched[^1].Args);

        tab.ReconnectCommand.Execute(null);
        Assert.False(tab.ShowExternal);
    }
}
