using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;
using SentryBox.Core.Monitor;

namespace SentryBox.App.ViewModels;

/// <summary>Una fila de la pantalla de Inicio que lleva a un servidor o a una pestaña.</summary>
public sealed class HomeRow(string title, string detail, string icon, Action open, bool warning = false)
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public string Icon { get; } = icon;
    public bool Warning { get; } = warning;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(open);
}

/// <summary>Colores de nivel (punto de las tarjetas): rojo crítico, ámbar aviso, verde normal.</summary>
public static class LevelBrushes
{
    public static IBrush Of(MetricLevel level) => level switch
    {
        MetricLevel.Critical => MonitorColors.Critical,
        MetricLevel.Warning => MonitorColors.Warning,
        _ => MonitorColors.Uptime,
    };
}

/// <summary>Servidor que no responde: tarjeta roja de «Necesitan atención».</summary>
public sealed partial class OfflineCardViewModel(Server server, string line, MainViewModel owner) : ObservableObject
{
    public Server Server { get; } = server;
    public string Name => Server.Name;
    public string Line { get; } = line;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RetryLabel))]
    public partial bool Retrying { get; private set; }

    public string RetryLabel => Retrying ? "Comprobando…" : "Reintentar";

    [RelayCommand]
    private async Task Retry()
    {
        if (Retrying) return;
        Retrying = true;
        try { await owner.RefreshHealthAsync(Server); }
        finally { Retrying = false; }
    }

    [RelayCommand] private void Show() => owner.GoToServer(Server, connect: false);
}

/// <summary>Servidor en línea con uso o latencia críticos (ficha compacta).</summary>
public sealed class IssueChipViewModel(Server server, string issues, MetricLevel level, MainViewModel owner)
{
    public string Name { get; } = server.Name;
    public string Issues { get; } = issues;
    public IBrush Dot { get; } = LevelBrushes.Of(level);
    public IRelayCommand ShowCommand { get; } = new RelayCommand(() => owner.GoToServer(server, connect: false));
}

/// <summary>Tarjeta de «En línea»: estado, sistema, latencia, encendido, y CPU (gráfico) / RAM (barra) / disco (anillo).</summary>
public sealed partial class FleetCardViewModel(Server server, ServerMonitorViewModel? monitor, MainViewModel owner) : ObservableObject
{
    public Server Server { get; private set; } = server;
    public ServerMonitorViewModel? Monitor { get; } = monitor;
    public bool HasMonitor => Monitor is not null;
    public string Name => Server.Name;

    [ObservableProperty] public partial IBrush Dot { get; private set; } = MonitorColors.Uptime;
    [ObservableProperty] public partial string Line { get; private set; } = "";
    [ObservableProperty] public partial string LatencyText { get; private set; } = "";
    [ObservableProperty] public partial bool LatencySlow { get; private set; }
    [ObservableProperty] public partial bool HasLatency { get; private set; }
    [ObservableProperty] public partial string UptimeText { get; private set; } = "";
    [ObservableProperty] public partial bool HasUptime { get; private set; }

    public void Update(Server server, int? latency, IReadOnlyList<FleetIssue> issues, MonitorSample? sample)
    {
        Server = server;
        // En «En línea» todos responden: punto verde; los avisos los dicen las cifras de colores.
        Dot = MonitorColors.Uptime;
        Line = server.Os == ServerOS.Windows ? "Windows" : "Linux";
        HasLatency = latency is not null;
        LatencyText = latency is { } ms ? $"{ms} ms" : "";
        LatencySlow = latency >= Fleet.SlowMs;
        HasUptime = sample is not null;
        UptimeText = sample is { } s ? $"encendido {MonitorFormat.Uptime(s.Uptime)}" : "";
    }

    [RelayCommand] private void Show() => owner.GoToServer(Server, connect: false);
    [RelayCommand] private void Open() => owner.GoToServer(Server, connect: true);
    [RelayCommand] private void Files() => owner.OpenFilesFor(Server);
    [RelayCommand] private void Terminal() => owner.OpenTerminalFor(Server);
    [RelayCommand] private Task ToggleMonitor() => owner.ToggleQuickMonitor(Server);
}

/// <summary>
/// Inicio: panel de la flota (diseño de la Mac 1.0.3). Encabezado con alertas y «Actualizado hace X s», cuatro cifras,
/// «Necesitan atención» (caídos y críticos), «En línea» con tarjetas y su monitor, avisos y sesiones.
/// </summary>
public sealed partial class HomeViewModel(MainViewModel owner) : ObservableObject
{
    [ObservableProperty] public partial bool HasServers { get; private set; }
    [ObservableProperty] public partial int Total { get; private set; }
    [ObservableProperty] public partial string TotalDetail { get; private set; } = "registrados";
    [ObservableProperty] public partial int Online { get; private set; }
    [ObservableProperty] public partial string OperationalText { get; private set; } = "—";
    [ObservableProperty] public partial int Offline { get; private set; }
    [ObservableProperty] public partial bool HasOffline { get; private set; }
    [ObservableProperty] public partial string OfflineDetail { get; private set; } = "Todos responden";
    [ObservableProperty] public partial int Critical { get; private set; }
    [ObservableProperty] public partial bool HasCritical { get; private set; }
    public string CriticalDetail => $"Uso > 90 % o ≥ {Core.Monitor.Fleet.CriticalMs} ms";

    /// <summary>Botón «Alertas n» del encabezado: sin respuesta + críticos.</summary>
    [ObservableProperty] public partial int AlertCount { get; private set; }
    [ObservableProperty] public partial bool HasAlertCount { get; private set; }
    [ObservableProperty] public partial string UpdatedText { get; private set; } = "";

    [ObservableProperty] public partial bool HasAttention { get; private set; }
    [ObservableProperty] public partial string AttentionBadge { get; private set; } = "";
    public ObservableCollection<OfflineCardViewModel> OfflineCards { get; } = [];
    public ObservableCollection<IssueChipViewModel> CriticalChips { get; } = [];
    [ObservableProperty] public partial bool HasCriticalChips { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterAll), nameof(FilterAlerts), nameof(FilterWindows), nameof(FilterLinux))]
    public partial FleetFilter Filter { get; set; }

    public bool FilterAll => Filter == FleetFilter.All;
    public bool FilterAlerts => Filter == FleetFilter.Alerts;
    public bool FilterWindows => Filter == FleetFilter.Windows;
    public bool FilterLinux => Filter == FleetFilter.Linux;

    partial void OnFilterChanged(FleetFilter value) => Refresh();

    [RelayCommand] private void SetFilter(FleetFilter f) => Filter = f;

    [ObservableProperty] public partial bool HasFleetSection { get; private set; }
    [ObservableProperty] public partial string AllChip { get; private set; } = "Todos";
    [ObservableProperty] public partial string AlertsChip { get; private set; } = "Con alertas";
    [ObservableProperty] public partial bool FleetEmpty { get; private set; }
    public ObservableCollection<FleetCardViewModel> Fleet { get; } = [];
    private readonly Dictionary<Guid, FleetCardViewModel> _cards = [];

    [ObservableProperty] public partial string PauseLabel { get; private set; } = "Pausar monitoreo";
    [ObservableProperty] public partial string PauseIcon { get; private set; } = Icons.PauseCircle;
    [ObservableProperty] public partial string PauseTip { get; private set; } = "";
    [ObservableProperty] public partial string? SkippedText { get; private set; }

    public ObservableCollection<HomeRow> Alerts { get; } = [];
    public ObservableCollection<HomeRow> Sessions { get; } = [];
    [ObservableProperty] public partial bool HasAlerts { get; private set; }
    [ObservableProperty] public partial bool HasSessions { get; private set; }

    /// <summary>Píldora verde «SentryBox X lista» (actualización descargada).</summary>
    [ObservableProperty] public partial string? UpdateReady { get; set; }

    /// <summary>Lo pide la vista: bajar a «Necesitan atención».</summary>
    public event Action? ScrollToAttention;

    [RelayCommand] private void GoToAttention() => ScrollToAttention?.Invoke();
    [RelayCommand] private void ShowAll() => Filter = FleetFilter.All;
    [RelayCommand] private Task RefreshAll() => owner.RefreshHealthAsync();

    public void Refresh() => Refresh(DateTimeOffset.Now);

    public void Refresh(DateTimeOffset now)
    {
        var servers = owner.ServersForHome;
        var status = servers.ToDictionary(s => s.Id, owner.Status);
        var online = servers.Where(s => status[s.Id].IsOnline).ToList();
        var offline = servers.Where(s => status[s.Id] == ServerStatus.Offline)
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var issues = online.ToDictionary(s => s.Id, owner.IssuesOf);
        var critical = online.Where(s => Core.Monitor.Fleet.Level(issues[s.Id]) == MetricLevel.Critical)
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        HasServers = servers.Count > 0;
        Total = servers.Count;
        TotalDetail = servers.Count == 1 ? "registrado" : "registrados";
        Online = online.Count;
        OperationalText = Core.Monitor.Fleet.Operational(online.Count, servers.Count);
        Offline = offline.Count;
        HasOffline = offline.Count > 0;
        OfflineDetail = HasOffline ? "Requiere revisión" : "Todos responden";
        Critical = critical.Count;
        HasCritical = critical.Count > 0;
        AlertCount = offline.Count + critical.Count;
        HasAlertCount = AlertCount > 0;
        UpdatedText = owner.LastHealthCheck is { } last ? $"Actualizado {Core.Monitor.Fleet.Ago(last, now)}" : "Comprobando…";

        // Necesitan atención
        HasAttention = HasOffline || HasCritical;
        AttentionBadge = string.Join(" · ", new[]
        {
            HasOffline ? $"{offline.Count} sin respuesta" : null,
            HasCritical ? $"{critical.Count} {(critical.Count == 1 ? "crítico" : "críticos")}" : null,
        }.OfType<string>());
        Sync(OfflineCards, offline.Select(s => new OfflineCardViewModel(s, OfflineLine(s, now), owner)).ToList(),
            (a, b) => a.Server.Id == b.Server.Id && a.Line == b.Line);
        Sync(CriticalChips, critical.Select(s => new IssueChipViewModel(s, string.Join(" · ", issues[s.Id].Select(i => i.Text)),
            Core.Monitor.Fleet.Level(issues[s.Id]), owner)).ToList(), (a, b) => a.Name == b.Name && a.Issues == b.Issues);
        HasCriticalChips = CriticalChips.Count > 0;

        // En línea (solo con SSH)
        var sshOnline = online.Where(s => s.Ssh is not null).ToList();
        HasFleetSection = sshOnline.Count > 0;
        AllChip = $"Todos ({sshOnline.Count})";
        AlertsChip = $"Con alertas ({sshOnline.Count(s => issues[s.Id].Count > 0)})";
        var fleet = Core.Monitor.Fleet.Entries(servers.Where(s => s.Ssh is not null), owner.Status, owner.ShownSample, Filter);
        foreach (var id in _cards.Keys.Except(fleet.Select(s => s.Id)).ToList()) _cards.Remove(id);
        var cards = fleet.Select(s =>
        {
            if (!_cards.TryGetValue(s.Id, out var card)) _cards[s.Id] = card = new FleetCardViewModel(s, owner.MonitorOf(s), owner);
            card.Update(s, status[s.Id].LatencyMs, issues[s.Id], owner.ShownSample(s));
            return card;
        }).ToList();
        Reorder(Fleet, cards);
        FleetEmpty = HasFleetSection && Fleet.Count == 0;

        PauseLabel = owner.HomeMonitorPaused ? "Reanudar monitoreo" : "Pausar monitoreo";
        PauseIcon = owner.HomeMonitorPaused ? Icons.PlayCircle : Icons.PauseCircle;
        PauseTip = owner.HomeMonitorPaused
            ? "Vuelve a leer CPU, RAM y disco de los servidores SSH en línea mientras Inicio está a la vista"
            : "Cierra las conexiones de fondo que abrió Inicio (los monitores encendidos a mano siguen)";
        var skipped = owner.HomeSkipped.Count(id => status.ContainsKey(id));
        SkippedText = skipped > 0 && !owner.HomeMonitorPaused
            ? $"{skipped} sin monitor: confirma su huella abriendo la terminal una vez." : null;

        // Avisos de los vigilados y sesiones abiertas
        Sync(Alerts, owner.AlertRows(now).Select(r => new HomeRow(r.Server.Name, r.Text, Icons.Warning,
            () => owner.GoToServer(r.Server, connect: false), warning: true)).ToList(), (a, b) => a.Title == b.Title && a.Detail == b.Detail);
        HasAlerts = Alerts.Count > 0;
        Sync(Sessions, owner.Tabs.Select(t => new HomeRow(t.Title, t.Badge switch
        {
            "LOCAL" => "Terminal local",
            "SFTP" => "Archivos (SFTP)",
            "VNC" => "Pantalla remota (VNC)",
            _ => "Terminal SSH",
        }, t.Icon, () => owner.SelectedTab = t)).ToList(), (a, b) => a.Title == b.Title && a.Detail == b.Detail && a.Icon == b.Icon);
        HasSessions = Sessions.Count > 0;
    }

    /// <summary>«IP · Windows · Sin señal desde las 14:05 (hace 2 h)».</summary>
    private string OfflineLine(Server s, DateTimeOffset now) => string.Join(" · ",
        s.Host, s.Os == ServerOS.Windows ? "Windows" : "Linux",
        owner.LastSeen.TryGetValue(s.Id, out var seen)
            ? $"Sin señal desde las {seen.ToLocalTime():HH:mm} ({Core.Monitor.Fleet.Ago(seen, now)})"
            : "Sin señal desde que abriste la app");

    /// <summary>Reemplaza el contenido solo si cambió (evita parpadeos y que se pierda el ratón sobre una tarjeta).</summary>
    /// <summary>
    /// Deja <paramref name="target"/> igual a <paramref name="items"/> con los mínimos cambios (quitar, mover, insertar):
    /// las tarjetas que siguen no se vuelven a crear ni a dibujar.
    /// </summary>
    public static void Reorder<T>(ObservableCollection<T> target, IReadOnlyList<T> items) where T : class
    {
        if (target.SequenceEqual(items)) return;
        var keep = items.ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < items.Count; i++)
        {
            var at = target.IndexOf(items[i]);
            if (at == i) continue;
            if (at < 0) target.Insert(i, items[i]);
            else target.Move(at, i);
        }
    }

    private static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> items, Func<T, T, bool> same)
    {
        if (target.Count == items.Count && target.Zip(items).All(p => same(p.First, p.Second))) return;
        target.Clear();
        foreach (var i in items) target.Add(i);
    }
}
