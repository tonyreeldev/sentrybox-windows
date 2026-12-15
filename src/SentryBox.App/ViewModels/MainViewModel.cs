using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;
using SentryBox.Core.Files;

namespace SentryBox.App.ViewModels;

/// <summary>Estado de la ventana principal: lista, filtros, selección, estado en línea. Equivale a AppModel en Mac.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ServerCatalog _catalog;
    private readonly HealthCheck.Probe? _probe;
    private readonly SshSessionPool? _pool;
    private readonly Dictionary<Guid, ServerHealth> _health = [];
    private readonly Dictionary<Guid, ServerMonitorViewModel> _monitors = [];
    /// <summary>Contraseñas a la vista en «Accesos»: sobrevive a los refrescos de la lista; se oculta al cambiar de servidor.</summary>
    private readonly SecretReveal _reveal = new();

    /// <summary>Avisos de los servidores vigilados (disco, CPU, RAM, «no responde»).</summary>
    public Core.Monitor.AlertCenter? Alerts { get; }

    /// <summary>Cambió algo que muestra el ícono de la bandeja: servidores vigilados, sus lecturas o sus avisos.</summary>
    public event Action? WatchChanged;

    /// <summary>Servidores con «Vigilar» (con SSH).</summary>
    public IReadOnlyList<Server> WatchedServers => [.. _catalog.Servers.Where(s => s.Watch && s.Ssh is not null)];
    public bool HasWatched => _catalog.Servers.Any(s => s.Watch && s.Ssh is not null);

    /// <summary>Muestra el detalle de un servidor (clic en una notificación o en el menú de la bandeja).</summary>
    public void Reveal(Guid id)
    {
        if (Entries.OfType<ServerItemViewModel>().FirstOrDefault(i => i.Server.Id == id) is { } item) ShowDetails(item);
        else if (_catalog.Find(id) is { } s)
        {
            Search = "";
            ProtocolFilter = ProtocolFilter.All;
            StatusFilter = StatusFilter.All;
            if (Entries.OfType<ServerItemViewModel>().FirstOrDefault(i => i.Server.Id == id) is { } again) ShowDetails(again);
        }
    }

    /// <summary>Lecturas del monitor (CPU, RAM, discos, procesos) por la conexión SSH abierta, y de los vigilados.</summary>
    public Core.Monitor.MonitorCenter? Monitor { get; }
    private Guid? _selectedId;

    public MainViewModel(ServerCatalog catalog, bool secretsAreTemporary = false, HealthCheck.Probe? probe = null,
        SshSessionPool? pool = null, Core.Monitor.INotifier? notifier = null, Core.Monitor.IMonitorReader? monitorReader = null)
    {
        if (notifier is not null)
        {
            Alerts = new Core.Monitor.AlertCenter(notifier);
            Alerts.Changed += () => { foreach (var id in _monitors.Keys) RefreshMonitor(id); RefreshHome(); WatchChanged?.Invoke(); };
        }
        _catalog = catalog;
        _probe = probe;
        _pool = pool;
        if (pool is not null)
        {
            Monitor = new Core.Monitor.MonitorCenter(monitorReader ?? new Core.Monitor.SshMonitorReader(pool));
            Monitor.Changed += id => Avalonia.Threading.Dispatcher.UIThread.Post(() => { RefreshMonitor(id); WatchChanged?.Invoke(); });
            // Cada lectura alimenta las alertas (solo cuentan los servidores con «Vigilar»), con el servidor actual.
            Monitor.Observed += (server, o, now) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_catalog.Find(server.Id) is { } current) Alerts?.Handle(current, o, now);
            });
            // Monitor sin terminal encendido o apagado (también cuando se apaga solo por no poder conectar).
            Monitor.PeekChanged += id => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Monitor?.IsPeeking(id) != true) _homePeeks.Remove(id);
                RefreshMonitor(id);
                RefreshHome();
            });
            // El saludo SSH dice otro sistema: se corrige lo guardado (como en la Mac).
            Monitor.OsMismatch += (server, os) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_catalog.Find(server.Id) is { } current && current.Os != os)
                    try { _catalog.Save(current with { Os = os }, null, null); Rebuild(); } catch { /* se reintenta en la próxima lectura */ }
            });
        }
        SecretsNotice = secretsAreTemporary ? "Modo desarrollo: las contraseñas se guardan solo en memoria." : null;
        Chips = [.. Enum.GetValues<ProtocolFilter>().Select(f => new FilterChipViewModel(f, this))];
        Chips[0].IsSelected = true;
    }

    public ObservableCollection<object> Entries { get; } = [];
    public ObservableCollection<TabViewModel> Tabs { get; } = [];

    /// <summary>Quien responde a las preguntas de la conexión (huellas, contraseñas): la ventana.</summary>
    public ISshPrompts? Prompts { get; set; }

    /// <summary>Pestaña a la vista; null = el detalle del servidor elegido.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingDetail), nameof(IsHome))]
    public partial TabViewModel? SelectedTab { get; set; }

    public bool ShowingDetail => SelectedTab is null;

    /// <summary>A la vista está Inicio (ni pestaña ni servidor elegido): el botón Inicio se resalta.</summary>
    public bool IsHome => SelectedTab is null && Selected is null;
    public bool HasTabs => Tabs.Count > 0;

    partial void OnSelectedTabChanged(TabViewModel? value)
    {
        foreach (var t in Tabs) t.IsSelected = t == value;
        OnPropertyChanged(nameof(CanOpenFiles));
        UpdateHomeVisibility();
    }

    public IReadOnlyList<FilterChipViewModel> Chips { get; }
    public IReadOnlyList<StatusFilter> StatusOptions { get; } = Enum.GetValues<StatusFilter>();
    public string? SecretsNotice { get; }

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial ProtocolFilter ProtocolFilter { get; set; }
    [ObservableProperty] public partial StatusFilter StatusFilter { get; set; }
    [ObservableProperty] public partial ServerItemViewModel? Selected { get; private set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? EmptyMessage { get; private set; }
    [ObservableProperty] public partial bool ConfirmingDelete { get; private set; }

    partial void OnSearchChanged(string value) => Rebuild();
    partial void OnStatusFilterChanged(StatusFilter value) => Rebuild();
    partial void OnProtocolFilterChanged(ProtocolFilter value)
    {
        foreach (var c in Chips) c.IsSelected = c.Filter == value;
        Rebuild();
        OnPropertyChanged(nameof(ProtocolMenuLabel));
    }

    /// <summary>Lo elegido en la lista; los encabezados de grupo no se pueden elegir.</summary>
    public object? SelectedEntry
    {
        get => Selected;
        set
        {
            if (value is not ServerItemViewModel item) { OnPropertyChanged(); return; }
            _selectedId = item.Server.Id;
            Selected = item;
            ConfirmingDelete = false;
            // Como en el diseño: si el servidor ya tiene una terminal abierta, se va a ella.
            SelectedTab = Tabs.LastOrDefault(t => ServerOf(t) == item.Server.Id);
            OnPropertyChanged();
        }
    }

    public void SelectByName(string name)
    {
        if (Entries.OfType<ServerItemViewModel>().FirstOrDefault(i => i.Name == name) is { } item) SelectedEntry = item;
    }

    public void Load()
    {
        try { _catalog.Load(); Error = null; }
        catch (Exception e) { Error = $"No se pudo leer la lista de servidores: {e.Message}"; }
        Rebuild();
    }

    /// <summary>Al abrir la ventana: lee la lista y comprueba el estado ahora y cada 30 s.</summary>
    public void Start()
    {
        Load();
        UpdateHomeVisibility();
        _ = RefreshHealthAsync();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += async (_, _) => await RefreshHealthAsync();
        timer.Start();
        if (Monitor is null) return;
        var monitorTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        monitorTimer.Tick += (_, _) => MonitorTick();
        monitorTimer.Start();
    }

    /// <summary>Servidores con una terminal SSH conectada: su monitor se lee cada 5 s por esa conexión.</summary>
    private HashSet<Guid> LiveSshServers() =>
        [.. Tabs.OfType<SshTerminalTabViewModel>().Where(t => t.IsLive).Select(t => t.Server.Id), .. DemoLive];

    /// <summary>Modo demostración: servidores que se muestran como con terminal abierta (monitor cada 5 s).</summary>
    public IReadOnlySet<Guid> DemoLive { get; set; } = new HashSet<Guid>();

    private int _homeTicks;

    private void MonitorTick()
    {
        if (Monitor is null) return;
        var live = LiveSshServers();
        Monitor.Tick(_catalog.Servers, live, DateTimeOffset.Now);
        UpdateBadges();
        // Inicio a la vista: cifras, orden y «hace X s» cada 5 s.
        if (_homeVisible && ++_homeTicks % 5 == 0) RefreshHome();
        Alerts?.Prune(WatchedServers.Select(s => s.Id).ToHashSet());
        var now = DateTimeOffset.Now;
        foreach (var (id, vm) in _monitors)
            if (_catalog.Find(id) is { } server) RefreshOne(vm, server, live.Contains(id), now);
    }

    private void RefreshMonitor(Guid id)
    {
        if (Monitor is null || !_monitors.TryGetValue(id, out var vm) || _catalog.Find(id) is not { } server) return;
        RefreshOne(vm, server, LiveSshServers().Contains(id), DateTimeOffset.Now);
    }

    private void RefreshOne(ServerMonitorViewModel vm, Server server, bool live, DateTimeOffset now)
    {
        vm.Refresh(Monitor!, server, live, now, AlertsOf(server.Id, now));
        vm.ManualPeek = IsManualPeek(server.Id);
    }

    private IReadOnlyList<string> AlertsOf(Guid id, DateTimeOffset now) =>
        Alerts?.Active.TryGetValue(id, out var a) == true
            ? [.. a.Values.OrderBy(x => x.Kind.ToString(), StringComparer.Ordinal).Select(x => "Aviso: " + Core.Monitor.AlertText.MenuLine(x, now))]
            : [];

    /// <summary>El monitor de un servidor con SSH (el mismo objeto siempre); null sin SSH o sin conexión posible.</summary>
    public ServerMonitorViewModel? MonitorOf(Server s)
    {
        if (Monitor is null || s.Ssh is null) return null;
        if (!_monitors.TryGetValue(s.Id, out var vm))
        {
            vm = new ServerMonitorViewModel(s.Id);
            _monitors[s.Id] = vm;
            RefreshOne(vm, s, LiveSshServers().Contains(s.Id), DateTimeOffset.Now);
        }
        return vm;
    }

    /// <summary>Al cerrar la app: suelta las conexiones de «Vigilar» y del monitor sin terminal.</summary>
    public void StopMonitor() => Monitor?.Stop();

    /// <summary>Actualizaciones automáticas (null en las pruebas).</summary>
    public Update.UpdatesViewModel? Updates { get; set; }

    /// <summary>Modo demostración: el monitor sin terminal se enciende sin comprobar huellas.</summary>
    public bool IsDemo { get; init; }

    /// <summary>Aviso suelto (p. ej. «no se pudo contactar»), en una franja que se cierra.</summary>
    [ObservableProperty] public partial string? Notice { get; set; }

    [RelayCommand] private void DismissNotice() => Notice = null;

    /// <summary>Comprueba la huella sin conectar (pruebas: reemplazable). null = no responde.</summary>
    public Func<Server, Task<HostKeyStatus?>>? HostKeyProbe { get; set; }
    /// <summary>Guarda en known_hosts una huella aceptada (pruebas: reemplazable).</summary>
    public Action<Server, HostKeyStatus>? HostKeyTrust { get; set; }

    private Task<HostKeyStatus?> ProbeHostKey(Server s) =>
        HostKeyProbe?.Invoke(s) ?? _pool?.Connector.ProbeHostKey(s) ?? Task.FromResult<HostKeyStatus?>(null);

    private void TrustHostKey(Server s, HostKeyStatus status)
    {
        if (HostKeyTrust is { } trust) trust(s, status);
        else _pool?.Connector.TrustHostKey(s, status);
        _hostKeyKnown.Remove(s.Id);
    }

    /// <summary>
    /// Botón 〰: enciende o apaga el monitor sin abrir la terminal (conexión de fondo, lectura cada 5 s).
    /// Con huella nueva o cambiada pregunta como al abrir la terminal, pero al aceptar enciende el monitor.
    /// </summary>
    [RelayCommand]
    public async Task ToggleQuickMonitor(Server? server)
    {
        if (server is null || Monitor is null || server.Ssh is not { } ssh) return;
        if (Monitor.IsPeeking(server.Id))
        {
            Monitor.SetPeek(server.Id, false);
            _homePeeks.Remove(server.Id);
            RefreshMonitor(server.Id);
            return;
        }
        if (IsDemo) { PeekOn(server.Id); return; }
        if (!SshConnector.CanProbeHostKey(server))
        {
            Notice = $"{server.Name} se conecta por un bastión: abre la terminal para ver su monitor.";
            return;
        }
        var status = await ProbeHostKey(server);
        switch (status)
        {
            case null:
                Notice = $"No se pudo contactar al servidor {server.Name} ({server.Host}:{ssh.Port}).";
                break;
            case HostKeyStatus.Known:
                _hostKeyKnown[server.Id] = true;
                PeekOn(server.Id);
                break;
            default:
                if (Prompts is null || !await Prompts.ConfirmHostKey(server, Server.NormalizeHost(server.Host), ssh.Port, status)) return;
                try { TrustHostKey(server, status); }
                catch (Exception e) { Notice = $"No se pudo guardar la clave del servidor: {e.Message}"; return; }
                PeekOn(server.Id);
                break;
        }
    }

    private void PeekOn(Guid id)
    {
        Monitor?.SetPeek(id, true);
        MonitorTick(); // la primera lectura sale ya, sin esperar al siguiente segundo
        RefreshMonitor(id);
    }

    /// <summary>Servidores con el monitor sin terminal encendido (a mano o por Inicio).</summary>
    public bool IsPeeking(Guid id) => Monitor?.IsPeeking(id) == true;

    /// <summary>Encendido a mano con 〰 (no por Inicio): lleva el icono verde en la lista.</summary>
    public bool IsManualPeek(Guid id) => IsPeeking(id) && !_homePeeks.Contains(id);

    // ═══ Monitor de Inicio: solo mientras Inicio está a la vista ═══

    /// <summary>Servidores que Inicio encendió solo (al salir de Inicio se apagan; los encendidos a mano se quedan).</summary>
    private readonly HashSet<Guid> _homePeeks = [];
    /// <summary>Huellas ya comprobadas en esta sesión (para no volver a preguntar cada vez que se vuelve a Inicio).</summary>
    private readonly Dictionary<Guid, bool> _hostKeyKnown = [];
    private bool _homeVisible;
    private bool _windowVisible = true;
    private int _homeGeneration;

    public IReadOnlySet<Guid> HomePeeks => _homePeeks;

    /// <summary>Servidores que Inicio no pudo vigilar por no tener la huella confirmada (o por bastión).</summary>
    public IReadOnlySet<Guid> HomeSkipped { get; private set; } = new HashSet<Guid>();

    /// <summary>«Pausar monitoreo» de Inicio (dura lo que la sesión de la app).</summary>
    [ObservableProperty] public partial bool HomeMonitorPaused { get; private set; }

    /// <summary>La ventana está a la vista (oculta en la bandeja = Inicio no se ve).</summary>
    public bool WindowVisible
    {
        get => _windowVisible;
        set { _windowVisible = value; UpdateHomeVisibility(); }
    }

    /// <summary>
    /// Cuánto sigue el monitor de Inicio encendido después de salir de Inicio: si se vuelve antes (cambiar a una terminal
    /// y regresar), las tarjetas siguen con sus datos y no se reconecta todo.
    /// </summary>
    public TimeSpan HomeGrace { get; set; } = TimeSpan.FromMinutes(2);
    private CancellationTokenSource? _pendingStop;

    private void UpdateHomeVisibility()
    {
        var visible = IsHome && _windowVisible;
        if (visible == _homeVisible) return;
        _homeVisible = visible;
        _pendingStop?.Cancel();
        _pendingStop = null;
        if (visible && _homeDirty) RefreshHome();
        if (visible) _ = StartHomeMonitor();
        else if (HomeGrace <= TimeSpan.Zero) StopHomeMonitor();
        else _ = StopHomeMonitorLater(_pendingStop = new CancellationTokenSource());
    }

    private async Task StopHomeMonitorLater(CancellationTokenSource cts)
    {
        try { await Task.Delay(HomeGrace, cts.Token); }
        catch (OperationCanceledException) { return; }
        if (_pendingStop != cts || _homeVisible) return;
        _pendingStop = null;
        StopHomeMonitor();
    }

    /// <summary>Inicio a la vista: enciende el monitor de los servidores SSH en línea con huella confirmada.</summary>
    public async Task StartHomeMonitor()
    {
        if (Monitor is null || HomeMonitorPaused || !_homeVisible) return;
        var generation = _homeGeneration;
        var live = LiveSshServers();
        var candidates = _catalog.Servers.Where(s => s.Ssh is not null && StatusOf(s).IsOnline &&
                                                     !Monitor.IsPeeking(s.Id) && !live.Contains(s.Id)).ToList();
        if (candidates.Count == 0) return;
        List<Server> known;
        if (IsDemo) known = candidates;
        else
        {
            var unchecked_ = candidates.Where(s => !_hostKeyKnown.ContainsKey(s.Id) && SshConnector.CanProbeHostKey(s)).ToList();
            var results = await Task.WhenAll(unchecked_.Select(async s => (s.Id, Known: await ProbeHostKey(s) is HostKeyStatus.Known)));
            foreach (var (id, ok) in results) _hostKeyKnown[id] = ok;
            known = [.. candidates.Where(s => _hostKeyKnown.GetValueOrDefault(s.Id))];
        }
        // Pudo pausarse o salir de Inicio mientras se comprobaban las huellas.
        if (HomeMonitorPaused || !_homeVisible || generation != _homeGeneration) return;
        foreach (var s in known)
        {
            if (Monitor.IsPeeking(s.Id)) continue;
            Monitor.SetPeek(s.Id, true);
            _homePeeks.Add(s.Id);
        }
        HomeSkipped = candidates.Select(s => s.Id).Except(known.Select(s => s.Id)).ToHashSet();
        if (known.Count > 0) MonitorTick();
        RefreshHome();
    }

    /// <summary>Inicio dejó de verse (o se pausó): apaga solo lo que encendió Inicio.</summary>
    public void StopHomeMonitor()
    {
        _pendingStop?.Cancel();
        _pendingStop = null;
        _homeGeneration++;
        foreach (var id in _homePeeks.ToList())
            if (Monitor?.IsPeeking(id) == true) Monitor.SetPeek(id, false);
        _homePeeks.Clear();
        RefreshHome();
    }

    [RelayCommand]
    public void ToggleHomeMonitorPause()
    {
        HomeMonitorPaused = !HomeMonitorPaused;
        if (HomeMonitorPaused) StopHomeMonitor();
        else _ = StartHomeMonitor();
    }

    /// <summary>Última vez que cada servidor respondió (desde que se abrió la app).</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> LastSeen => _lastSeen;
    private readonly Dictionary<Guid, DateTimeOffset> _lastSeen = [];

    /// <summary>Última comprobación de todos los servidores («Actualizado hace X s»).</summary>
    public DateTimeOffset? LastHealthCheck { get; private set; }

    /// <summary>Muestra fresca del monitor (solo si está en vivo).</summary>
    public Core.Monitor.MonitorSample? FreshSample(Server s) =>
        Monitor is { } m && m.State(s.Id).Kind == Core.Monitor.MonitorStateKind.Live ? m.History(s.Id)?.Latest : null;

    /// <summary>Cuánto vale la última lectura para mostrarla en Inicio mientras llega una nueva.</summary>
    public static readonly TimeSpan ShownSampleAge = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Lo que muestran las tarjetas de Inicio: la lectura en vivo o, si el monitor se apagó hace poco, la última que hubo
    /// (así al volver a Inicio no quedan vacías mientras se reconecta).
    /// </summary>
    public Core.Monitor.MonitorSample? ShownSample(Server s) =>
        FreshSample(s) ?? (StatusOf(s).IsOnline && Monitor?.History(s.Id)?.Latest is { } last &&
                           DateTimeOffset.Now - last.Date < ShownSampleAge ? last : null);

    /// <summary>Avisos de un servidor en línea (latencia, disco, RAM, CPU).</summary>
    public IReadOnlyList<Core.Monitor.FleetIssue> IssuesOf(Server s) =>
        StatusOf(s).IsOnline ? Core.Monitor.Fleet.Issues(FreshSample(s), StatusOf(s).LatencyMs) : [];

    public ServerStatus Status(Server s) => StatusOf(s);

    private ServerStatus StatusOf(Server s) => ServerStatus.From(_health.GetValueOrDefault(s.Id),
        sessionOpen: Tabs.Any(t => ServerOf(t) == s.Id && t switch
        {
            SshTerminalTabViewModel ssh => ssh.IsLive,
            VncTabViewModel vnc => vnc.IsLive,
            _ => false,
        }));

    private static Guid? ServerOf(TabViewModel t) => t switch
    {
        SshTerminalTabViewModel ssh => ssh.Server.Id,
        VncTabViewModel vnc => vnc.Server.Id,
        FilesTabViewModel files => files.Server.Id,
        _ => null,
    };

    public Server? CurrentServer(Guid id) => _catalog.Find(id);

    /// <summary>Latencia de la última comprobación (para la franja de la terminal).</summary>
    public int? LatencyOf(Guid id) => _health.GetValueOrDefault(id)?.LatencyMs;

    public string SavedLabel => _catalog.Servers.Count == 1 ? "1 guardado" : $"{_catalog.Servers.Count} guardados";

    /// <summary>Hay algún filtro puesto (el botón de filtros se resalta).</summary>
    public bool FilterActive => ProtocolFilter != ProtocolFilter.All || StatusFilter != StatusFilter.All;

    /// <summary>Ver el detalle de un servidor aunque tenga una terminal abierta (menú de la tarjeta).</summary>
    public void ShowDetails(ServerItemViewModel item)
    {
        SelectedEntry = item;
        SelectedTab = null;
    }

    /// <summary>Ctrl+K: el selector rápido sobre todos los servidores (sin los filtros de la lista).</summary>
    public QuickSwitcherViewModel CreateSwitcher() => new(_catalog.Servers, StatusOf, GoToServer);

    /// <summary>
    /// Ir: a su última pestaña abierta, o a su ficha. Conectar: terminal SSH, o pantalla VNC, o escritorio remoto.
    /// Si la búsqueda o los filtros de la lista lo ocultan, se quitan.
    /// </summary>
    public void GoToServer(Server server, bool connect)
    {
        ServerItemViewModel? Find() => Entries.OfType<ServerItemViewModel>().FirstOrDefault(i => i.Server.Id == server.Id);
        var item = Find();
        if (item is null)
        {
            Search = "";
            ProtocolFilter = ProtocolFilter.All;
            StatusFilter = StatusFilter.All;
            item = Find();
        }
        if (item is null) return;
        SelectedEntry = item;
        if (connect) OpenDefault();
    }

    public void OpenTerminalFor(ServerItemViewModel item)
    {
        SelectedEntry = item;
        OpenTerminal();
    }

    /// <summary>Una terminal se conectó o se cerró: el punto de estado lo refleja.</summary>
    public void SessionsChanged() => Rebuild();

    public bool CanOpenTerminal => Selected?.HasSsh == true && _pool is not null;

    public bool CanOpenRdp => Selected?.HasRdp == true;
    public bool CanOpenVnc => Selected?.HasVnc == true;

    partial void OnSelectedChanged(ServerItemViewModel? value)
    {
        _reveal.Keep(value?.Server.Id);
        value?.SyncReveal();
        OnPropertyChanged(nameof(IsHome));
        UpdateHomeVisibility();
        OnPropertyChanged(nameof(CanOpenFiles));
        OnPropertyChanged(nameof(CanOpenTerminal));
        OnPropertyChanged(nameof(CanOpenRdp));
        OnPropertyChanged(nameof(CanOpenVnc));
    }

    /// <summary>Quien responde a las preguntas de VNC (huella RealVNC, contraseña): la ventana.</summary>
    public IVncPrompts? VncPrompts { get; set; }

    /// <summary>Pruebas: cliente RFB falso.</summary>
    public Func<Server, Core.Vnc.VncCredentials, Core.Vnc.VncKnownHosts, Core.Vnc.RfbClient>? VncClientFactory { get; set; }
    public Core.Vnc.VncKnownHosts? VncKnownHosts { get; set; }

    /// <summary>Abre la pantalla remota (VNC integrado) del servidor elegido en una pestaña nueva.</summary>
    [RelayCommand]
    public void OpenVnc()
    {
        if (Selected?.Server is not { Vnc: not null } server || VncPrompts is null) return;
        var tab = new VncTabViewModel(this, server, _catalog.Secrets, VncPrompts, VncKnownHosts, VncClientFactory);
        AddTab(tab);
        tab.Start();
    }

    /// <summary>«Guardar contraseña» en la pregunta de VNC: al Administrador de credenciales y marcada en el servidor.</summary>
    public void SaveVncPassword(Guid id, string password, string? user)
    {
        if (_catalog.Find(id) is not { Vnc: { } vnc } server) return;
        try
        {
            _catalog.Save(server with { Vnc = vnc with { HasPassword = true, User = string.IsNullOrEmpty(user) ? vnc.User : user } },
                sshPassword: null, vncPassword: password);
            Rebuild();
        }
        catch (Exception e) { Error = $"No se pudo guardar la contraseña VNC: {e.Message}"; }
    }

    /// <summary>Quién abre el .rdp (en las pruebas, uno falso que no lanza mstsc).</summary>
    public Func<Server, string> RdpLauncher { get; set; } = s => RemoteDesktop.Open(s);

    /// <summary>Abre Conexión a Escritorio remoto (mstsc) con el .rdp del servidor elegido.</summary>
    [RelayCommand]
    public void OpenRdp()
    {
        if (Selected?.Server is not { Rdp: not null } server) return;
        try { RdpLauncher(server); Error = null; }
        catch (Exception e) { Error = $"No se pudo abrir el escritorio remoto: {e.Message}"; }
    }

    /// <summary>Doble clic en una tarjeta: terminal si tiene SSH; si no, pantalla VNC; si no, escritorio remoto.</summary>
    public void OpenDefault()
    {
        if (CanOpenTerminal) OpenTerminal();
        else if (CanOpenVnc) OpenVnc();
        else if (CanOpenRdp) OpenRdp();
    }

    /// <summary>Abre una terminal SSH del servidor elegido en una pestaña nueva.</summary>
    [RelayCommand]
    public void OpenTerminal()
    {
        if (Selected?.Server is not { Ssh: not null } server || _pool is null || Prompts is null) return;
        var tab = new SshTerminalTabViewModel(this, server, _pool, Prompts);
        AddTab(tab);
    }

    /// <summary>Servidor del botón SFTP: el de la terminal SSH a la vista o, si no, el elegido en la lista.</summary>
    private Server? FilesTarget => SelectedTab switch
    {
        SshTerminalTabViewModel ssh => ssh.Server,
        FilesTabViewModel files => files.Server,
        _ => Selected?.Server is { Ssh: not null } s ? s : null,
    };

    public bool CanOpenFiles => FilesTarget is { Ssh: not null } && _pool is not null && Prompts is not null;

    /// <summary>Abre el explorador de archivos (SFTP) del servidor en una pestaña nueva; usa la conexión SSH compartida.</summary>
    [RelayCommand]
    public void OpenFiles()
    {
        if (FilesTarget is not { Ssh: not null } target || _pool is null || Prompts is null) return;
        var server = _catalog.Find(target.Id) ?? target;
        var pool = _pool;
        var prompts = Prompts;
        var tab = new FilesTabViewModel(this, server, async ct =>
        {
            // SSH.NET hace parte del saludo de forma síncrona: fuera del hilo de la interfaz.
            var lease = await Task.Run(() => pool.Acquire(_catalog.Find(server.Id) ?? server, prompts, ct), ct);
            try { return await Task.Run(() => SftpRemoteFiles.Open(lease, ct), ct); }
            catch { lease.Dispose(); throw; }
        });
        AddTab(tab);
        _ = tab.Start();
    }

    [RelayCommand]
    public void NewLocalTerminal() =>
        AddTab(new LocalTerminalTabViewModel(this, Tabs.OfType<LocalTerminalTabViewModel>().Count() + 1, Settings.LocalCommand(TerminalProfiles())));

    /// <summary>Perfiles de Windows Terminal (se leen cada vez: un perfil nuevo aparece sin reiniciar). Pruebas: reemplazable.</summary>
    public Func<WtProfiles> TerminalProfiles { get; set; } = () => OperatingSystem.IsWindows() ? WindowsTerminalSettings.LoadProfiles() : WtProfiles.None;

    /// <summary>Apariencia para una terminal nueva: la del perfil elegido en Ajustes (o la de SentryBox sin Windows Terminal).</summary>
    public TerminalAppearance TerminalLook() => OperatingSystem.IsWindows()
        ? WindowsTerminalSettings.Load(profileId: Settings.TerminalProfile) : TerminalAppearance.Default;

    /// <summary>Preferencias (bienvenida vista, shell local). Sin almacén (pruebas): en memoria.</summary>
    public SettingsStore? SettingsStore { get; init; }

    private AppSettings? _settings;

    public AppSettings Settings
    {
        get => _settings ??= SettingsStore?.Load() ?? new AppSettings();
        set
        {
            _settings = value;
            try { SettingsStore?.Save(value); }
            catch (Exception e) { Error = $"No se pudieron guardar los ajustes: {e.Message}"; }
            OnPropertyChanged();
        }
    }

    [RelayCommand] private void ShowDetail() => SelectedTab = null;

    private void AddTab(TabViewModel tab)
    {
        Tabs.Add(tab);
        RefreshHome();
        OnPropertyChanged(nameof(HasTabs));
        SelectedTab = tab;
    }

    public void CloseTab(TabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        tab.Shutdown();
        Tabs.RemoveAt(index);
        OnPropertyChanged(nameof(HasTabs));
        if (SelectedTab == tab) SelectedTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        Rebuild();
    }

    /// <summary>Al cerrar la ventana: corta todas las sesiones.</summary>
    public void Shutdown()
    {
        foreach (var t in Tabs) t.Shutdown();
        StopMonitor();
        _pool?.CloseAll();
    }

    public ImportViewModel CreateImport(string? path = null) =>
        new(_catalog, path ?? SshConfigLoader.DefaultPath, imported =>
        {
            Rebuild();
            _ = RefreshHealthAsync();
        });

    /// <summary>Inicio: lo que se ve sin servidor ni pestaña elegidos.</summary>
    public HomeViewModel Home
    {
        get
        {
            if (_home is null)
            {
                _home = new HomeViewModel(this);
                _home.Refresh();
            }
            return _home;
        }
    }
    private HomeViewModel? _home;

    public IReadOnlyList<Server> ServersForHome => _catalog.Servers;

    /// <summary>Avisos activos de los vigilados, con su texto para Inicio.</summary>
    public IEnumerable<(Server Server, string Text)> AlertRows(DateTimeOffset now) =>
        Alerts is null ? [] : Alerts.Rows(_catalog.Servers).Select(r => (r.Server, Core.Monitor.AlertText.MenuLine(r.Alert, now)));

    private bool _homeRefreshQueued, _homeDirty;

    /// <summary>La app real agrupa los recálculos de Inicio en el bucle de la interfaz (las pruebas lo hacen al momento).</summary>
    public bool DeferHomeRefresh { get; init; }

    /// <summary>
    /// Recalcula Inicio una sola vez aunque se pida varias veces seguidas (cada monitor que se enciende, cada aviso…),
    /// y solo si Inicio está a la vista; al volver a Inicio se recalcula.
    /// </summary>
    private void RefreshHome()
    {
        if (_home is null) return;
        if (!DeferHomeRefresh) { _home.Refresh(); return; } // pruebas: sin bucle de la interfaz
        if (!_homeVisible) { _homeDirty = true; return; }
        if (_homeRefreshQueued) return;
        _homeRefreshQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _homeRefreshQueued = false;
            _homeDirty = false;
            Home.Refresh();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Botón «Archivos» de una tarjeta de Inicio.</summary>
    public void OpenFilesFor(Server server)
    {
        GoToServer(server, connect: false);
        SelectedTab = null;
        OpenFiles();
    }

    /// <summary>Botón «Terminal» de una tarjeta de Inicio.</summary>
    public void OpenTerminalFor(Server server)
    {
        GoToServer(server, connect: false);
        OpenTerminal();
    }

    /// <summary>Volver a Inicio: sin servidor elegido y sin pestaña a la vista (las pestañas siguen abiertas).</summary>
    [RelayCommand]
    public void GoHome()
    {
        _selectedId = null;
        Selected = null;
        ConfirmingDelete = false;
        SelectedTab = null;
        OnPropertyChanged(nameof(SelectedEntry));
        RefreshHome();
    }

    /// <summary>Grupos plegados de la lista lateral (dura la sesión).</summary>
    private readonly HashSet<string> _collapsed = [];

    public const string OfflineGroup = "SIN CONEXIÓN";

    public void ToggleGroup(string key)
    {
        if (!_collapsed.Remove(key)) _collapsed.Add(key);
        Rebuild();
    }

    /// <summary>«23/24»: en línea / registrados.</summary>
    [ObservableProperty] public partial string SidebarCount { get; private set; } = "0/0";

    /// <summary>Texto del menú de protocolo: «Proto: Todos» o «SSH (24)».</summary>
    public string ProtocolMenuLabel => ProtocolFilter == ProtocolFilter.All
        ? "Proto: Todos" : $"{ProtocolFilter.Label()} ({ServerFilter.Count(_catalog.Servers, ProtocolFilter)})";

    private void Rebuild()
    {
        var all = _catalog.Servers;
        var groups = ServerFilter.Apply(all, Search, ProtocolFilter, StatusFilter, StatusOf);
        Entries.Clear();
        ServerItemViewModel? selected = null;
        void AddServers(IEnumerable<Server> servers)
        {
            foreach (var s in servers)
            {
                var item = Item(s);
                if (s.Id == _selectedId) selected = item;
                Entries.Add(item);
            }
        }
        // Primero «SIN CONEXIÓN» (los que no responden, sacados de su grupo); con el filtro «En línea» no sale.
        var offline = groups.SelectMany(g => g.Servers).Where(s => StatusOf(s) == ServerStatus.Offline)
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (offline.Count > 0)
        {
            var collapsed = _collapsed.Contains(OfflineGroup);
            Entries.Add(new GroupHeaderViewModel(OfflineGroup, $"{offline.Count}", OfflineGroup, priority: true, collapsed, this));
            if (!collapsed) AddServers(offline);
        }
        var offlineIds = offline.Select(s => s.Id).ToHashSet();
        foreach (var g in groups)
        {
            var rest = g.Servers.Where(s => !offlineIds.Contains(s.Id)).ToList();
            if (rest.Count == 0) continue;
            var key = "g:" + g.Group;
            var collapsed = _collapsed.Contains(key);
            Entries.Add(new GroupHeaderViewModel(g.Group.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
                $"{rest.Count(s => StatusOf(s).IsOnline)}/{rest.Count}", key, priority: false, collapsed, this));
            if (!collapsed) AddServers(rest);
        }
        // La selección se mantiene aunque el filtro la oculte; desaparece si se borró el servidor.
        var stillThere = _selectedId is { } id ? _catalog.Find(id) : null;
        Selected = selected ?? (stillThere is null ? null : Item(stillThere));
        if (stillThere is null) _selectedId = null;
        OnPropertyChanged(nameof(SelectedEntry));

        foreach (var c in Chips) c.Count = ServerFilter.Count(all, c.Filter);
        OnPropertyChanged(nameof(SavedLabel));
        OnPropertyChanged(nameof(FilterActive));
        OnPropertyChanged(nameof(ProtocolMenuLabel));
        var online = all.Count(s => StatusOf(s).IsOnline);
        SidebarCount = $"{online}/{all.Count}";
        Summary = (all.Count == 1 ? "1 servidor" : $"{all.Count} servidores") + (online > 0 ? $" · {online} en línea" : "");
        EmptyMessage = Entries.Count > 0 ? null
            : all.Count == 0 ? "Todavía no hay servidores. Agrega uno con «+»."
            : "Ningún servidor coincide con la búsqueda o los filtros.";
        RefreshHome();
    }

    private ServerItemViewModel Item(Server s)
    {
        var item = new ServerItemViewModel(s, StatusOf(s), MonitorOf(s), _catalog.Secrets, _reveal);
        UpdateBadge(item);
        return item;
    }

    /// <summary>Etiqueta de la fila: «Sin señal», el aviso más grave, «Sin monitor» o la latencia.</summary>
    private void UpdateBadge(ServerItemViewModel item)
    {
        var s = _catalog.Find(item.Server.Id) ?? item.Server;
        var failed = s.Ssh is not null && Monitor?.State(s.Id).Kind == Core.Monitor.MonitorStateKind.Error;
        item.SetBadge(Core.Monitor.SidebarBadge.Of(StatusOf(s), IssuesOf(s), failed), IsManualPeek(s.Id), StatusOf(s).IsOnline);
    }

    /// <summary>Cada segundo (con el monitor): las etiquetas siguen a las lecturas sin rehacer la lista.</summary>
    private void UpdateBadges()
    {
        foreach (var item in Entries.OfType<ServerItemViewModel>()) UpdateBadge(item);
    }

    /// <summary>Prueba todos los servidores a la vez (cada 30 s desde la ventana).</summary>
    public async Task RefreshHealthAsync()
    {
        var servers = _catalog.Servers.ToList();
        var results = await Task.WhenAll(servers.Select(s => HealthCheck.Check(s, _probe)));
        for (var i = 0; i < servers.Count; i++) Record(servers[i].Id, results[i]);
        LastHealthCheck = DateTimeOffset.Now;
        Rebuild();
        if (_homeVisible) await StartHomeMonitor(); // los que pasaron a responder con Inicio a la vista
    }

    /// <summary>«Reintentar» de Inicio y «Comprobar estado» de un servidor.</summary>
    public async Task RefreshHealthAsync(Server server)
    {
        Record(server.Id, await HealthCheck.Check(server, _probe));
        Rebuild();
        if (_homeVisible) await StartHomeMonitor();
    }

    private void Record(Guid id, ServerHealth health)
    {
        _health[id] = health;
        if (health.Reachable) _lastSeen[id] = DateTimeOffset.Now;
    }

    public ServerFormViewModel CreateForm(NewServerKind kind) =>
        new(ServerDraft.New(kind), kind switch
        {
            NewServerKind.WindowsVnc => "Nuevo servidor · Windows (VNC)",
            NewServerKind.WindowsRdp => "Nuevo servidor · Windows (RDP)",
            _ => "Nuevo servidor · Linux (SSH)",
        }, Save) { Tester = Tester, GroupOptions = GroupNames() };

    public ServerFormViewModel? CreateEditForm() =>
        Selected is { } item
            ? new ServerFormViewModel(ServerDraft.From(item.Server), "Editar servidor", Save) { Tester = Tester, GroupOptions = GroupNames() }
            : null;

    /// <summary>Los grupos que ya existen (sin repetir, sin vacíos), en orden alfabético.</summary>
    public IReadOnlyList<string> GroupNames() =>
    [
        .. _catalog.Servers.Select(s => s.Group?.Trim() ?? "")
            .Where(g => g.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>«Probar conexión» del formulario (null sin conexiones SSH, como en las pruebas).</summary>
    private Func<string, SshAccess?, int?, int?, Task<ConnectionReport>>? Tester => _pool is { } pool
        ? (host, ssh, vnc, rdp) => ConnectionTest.Run(host, ssh, vnc, rdp, pool.Connector)
        : null;

    private void Save(Server server, string? sshPassword, string? vncPassword)
    {
        _catalog.Save(server, sshPassword, vncPassword);
        _selectedId = server.Id;
        _health.Remove(server.Id);
        Rebuild();
        _ = RefreshHealthAsync(server);
    }

    [RelayCommand] private void RequestDelete() => ConfirmingDelete = Selected is not null;
    [RelayCommand] private void CancelDelete() => ConfirmingDelete = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        ConfirmingDelete = false;
        if (Selected is not { } item) return;
        try
        {
            _catalog.Delete(item.Server.Id);
            _health.Remove(item.Server.Id);
            Error = null;
        }
        catch (Exception e) { Error = $"No se pudo borrar: {e.Message}"; }
        Rebuild();
    }

    [RelayCommand] private Task Refresh() => RefreshHealthAsync();
}

public sealed partial class FilterChipViewModel(ProtocolFilter filter, MainViewModel owner) : ObservableObject
{
    public ProtocolFilter Filter { get; } = filter;
    public string Label { get; } = filter.Label();
    [ObservableProperty] public partial int Count { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    [RelayCommand]
    public void Select()
    {
        owner.ProtocolFilter = Filter;
        IsSelected = true; // un clic en la ficha ya elegida no la apaga
    }
}

/// <summary>Encabezado de grupo de la lista lateral (franja plegable); «SIN CONEXIÓN» en rojo.</summary>
public sealed class GroupHeaderViewModel(string title, string detail, string key, bool priority, bool collapsed, MainViewModel owner)
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public bool Priority { get; } = priority;
    public bool Collapsed { get; } = collapsed;
    public string Chevron => Collapsed ? Icons.ChevronRight : Icons.ExpandMore;
    public IRelayCommand ToggleCommand { get; } = new RelayCommand(() => owner.ToggleGroup(key));
}

public sealed partial class ServerItemViewModel(Server server, ServerStatus status, ServerMonitorViewModel? monitor = null,
    ISecretStore? secrets = null, SecretReveal? reveal = null) : ObservableObject
{
    /// <summary>Etiqueta de la derecha («24 ms», «Disco 94%», «Sin señal», «Sin monitor», «…»).</summary>
    [ObservableProperty] public partial string Badge { get; private set; } = "…";
    [ObservableProperty] public partial bool BadgeDanger { get; private set; }
    [ObservableProperty] public partial bool BadgeWarning { get; private set; }
    [ObservableProperty] public partial bool BadgeMuted { get; private set; }
    [ObservableProperty] public partial Avalonia.Media.IBrush DotBrush { get; private set; } = Gray;
    /// <summary>Monitor encendido a mano con 〰: icono verde junto a la etiqueta.</summary>
    [ObservableProperty] public partial bool ManualPeek { get; private set; }

    private static readonly Avalonia.Media.IBrush Gray = Avalonia.Media.Brush.Parse("#5A6175");
    private static readonly Avalonia.Media.IBrush Green = Avalonia.Media.Brush.Parse("#22C55E");

    /// <param name="online">Responde: punto verde aunque la etiqueta avise (latencia alta, disco lleno…).</param>
    public void SetBadge(Core.Monitor.SidebarBadge badge, bool manualPeek, bool online = false)
    {
        Badge = badge.Text;
        BadgeDanger = badge.Tone == Core.Monitor.BadgeTone.Danger;
        BadgeWarning = badge.Tone == Core.Monitor.BadgeTone.Warning;
        BadgeMuted = badge.Tone == Core.Monitor.BadgeTone.Muted;
        DotBrush = online ? Green : badge.Tone switch
        {
            Core.Monitor.BadgeTone.Danger => MonitorColors.Critical,
            Core.Monitor.BadgeTone.Warning => MonitorColors.Warning,
            Core.Monitor.BadgeTone.Muted => Gray,
            _ => Green,
        };
        ManualPeek = manualPeek;
    }

    public string PeekMenuLabel => Monitor?.IsPeeking == true ? "Dejar de ver el monitor" : "Ver el monitor";

    /// <summary>Al pasar el ratón por la fila: acceso y estado.</summary>
    public string RowTip => $"{AccessLine} · {StatusLabel}";

    public string ConnectTip => HasSsh ? "Abrir terminal SSH" : HasVnc ? "Abrir pantalla remota" : "Abrir escritorio remoto";

    public Server Server { get; } = server;
    /// <summary>Monitor del servidor (solo con SSH).</summary>
    public ServerMonitorViewModel? Monitor { get; } = monitor;
    public bool HasMonitor => Monitor is not null;
    public string Name => Server.Name;
    public string Host => Server.Host;
    public string OsLabel => Server.Os == ServerOS.Windows ? "Windows" : "Linux";
    public bool HasSsh => Server.Ssh is not null;
    public bool HasVnc => Server.Vnc is not null;
    public bool HasRdp => Server.Rdp is not null;
    public bool Watch => Server.Watch;
    public bool IsOnline => status.IsOnline;
    public bool IsOffline => status == ServerStatus.Offline;
    public string StatusLabel => status.Label;
    public bool IsLinux => Server.Os == ServerOS.Linux;

    /// <summary>Segunda línea de la tarjeta: usuario@host:puerto si hay SSH; si no, la dirección.</summary>
    public string AccessLine => Server.Ssh is { } ssh ? $"{ssh.User}@{Server.Host}:{ssh.Port}" : Server.Host;

    /// <summary>Ícono de cómo entra por SSH: llave (clave o agente) o candado (contraseña).</summary>
    public string? AuthIcon => Server.Ssh?.Auth switch
    {
        SshAuth.Password => Icons.Lock,
        null => null,
        _ => Icons.Key,
    };

    public bool HasAuthIcon => AuthIcon is not null;

    public string AuthTip => Server.Ssh?.Auth switch
    {
        SshAuth.Password => "Contraseña en el Administrador de credenciales",
        SshAuth.Key k => $"Clave {Path.GetFileName(k.Path)}",
        SshAuth.Agent => "Agente SSH",
        _ => "",
    };

    /// <summary>Líneas del detalle: un acceso por línea; las que tienen contraseña guardada llevan el botón de ojo.</summary>
    public IReadOnlyList<AccessLineViewModel> Accesses => _accesses ??= [
        .. Server.Ssh is { } ssh
            ? [Line($"SSH  {ssh.User}@{Server.Host}:{ssh.Port}  ·  {AuthLabel(ssh.Auth)}" + (ssh.ProxyJump is { } j ? $"  ·  vía {j}" : ""),
                ssh.Auth is SshAuth.Password ? SecretKind.Ssh : null)]
            : Array.Empty<AccessLineViewModel>(),
        .. Server.Vnc is { } vnc
            ? [Line($"VNC  {Server.Host}:{vnc.Port}" + (vnc.HasPassword ? "  ·  con contraseña" : ""),
                vnc.HasPassword ? SecretKind.Vnc : null)]
            : Array.Empty<AccessLineViewModel>(),
        .. Server.Rdp is { } rdp
            ? [Line($"RDP  {(rdp.User is { } u ? u + "@" : "")}{Server.Host}:{rdp.Port}" +
               (rdp.Width is { } w ? $"  ·  {w}×{rdp.Height}" : "") + (rdp.ShareDrives ? "  ·  comparte unidades" : ""), null)]
            : Array.Empty<AccessLineViewModel>(),
    ];

    private IReadOnlyList<AccessLineViewModel>? _accesses;

    /// <summary>Al volver a este servidor, cada línea muestra u oculta según lo que quedó guardado.</summary>
    public void SyncReveal()
    {
        if (_accesses is null) return;
        foreach (var line in _accesses) line.Sync();
    }

    private AccessLineViewModel Line(string text, SecretKind? kind) =>
        new(text, kind is { } k && secrets is not null ? Server.Id : null, kind, secrets, reveal);

    private static string AuthLabel(SshAuth auth) => auth switch
    {
        SshAuth.Password => "contraseña",
        SshAuth.Key k => $"clave {Path.GetFileName(k.Path)}",
        _ => "agente SSH",
    };
}

/// <summary>Qué contraseñas están a la vista en «Accesos» (solo del servidor elegido).</summary>
public sealed class SecretReveal
{
    private Guid? _server;
    private readonly HashSet<SecretKind> _shown = [];

    /// <summary>Al cambiar de servidor se ocultan todas.</summary>
    public void Keep(Guid? server)
    {
        if (server == _server) return;
        _server = server;
        _shown.Clear();
    }

    public bool IsShown(Guid server, SecretKind kind) => _server == server && _shown.Contains(kind);

    public void Set(Guid server, SecretKind kind, bool shown)
    {
        Keep(server);
        if (shown) _shown.Add(kind); else _shown.Remove(kind);
    }
}

/// <summary>Una línea de «Accesos»; si tiene contraseña guardada, se puede ver con el botón de ojo.</summary>
public sealed partial class AccessLineViewModel : ObservableObject
{
    private readonly Guid? _server;
    private readonly SecretKind? _kind;
    private readonly ISecretStore? _secrets;
    private readonly SecretReveal? _reveal;

    public AccessLineViewModel(string text, Guid? server = null, SecretKind? kind = null,
        ISecretStore? secrets = null, SecretReveal? reveal = null)
    {
        Text = text;
        _server = server;
        _kind = kind;
        _secrets = secrets;
        _reveal = reveal;
        Sync();
    }

    public void Sync()
    {
        if (CanReveal) Show(_reveal?.IsShown(_server!.Value, _kind!.Value) == true);
    }

    public string Text { get; }
    public bool CanReveal => _server is not null && _kind is not null && _secrets is not null;

    [ObservableProperty] public partial bool IsRevealed { get; set; }
    [ObservableProperty] public partial string Secret { get; private set; } = "";

    public string RevealTip => IsRevealed ? "Ocultar la contraseña" : "Mostrar la contraseña";

    partial void OnIsRevealedChanged(bool value)
    {
        Show(value);
        OnPropertyChanged(nameof(RevealTip));
    }

    private void Show(bool value)
    {
        if (!CanReveal) return;
        Secret = value
            ? _secrets!.Get(SecretAccounts.Account(_server!.Value, _kind!.Value)) is { Length: > 0 } secret ? secret : "(no hay contraseña guardada)"
            : "";
        if (IsRevealed != value) IsRevealed = value;
        _reveal?.Set(_server!.Value, _kind!.Value, value);
    }
}
