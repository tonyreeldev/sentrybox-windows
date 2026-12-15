using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SentryBox.Core;
using SentryBox.Core.Monitor;

namespace SentryBox.App.ViewModels;

public enum MetricKind { Cpu, Ram, Disk }

/// <summary>Colores del monitor (los de la Mac).</summary>
public static class MonitorColors
{
    public static readonly IBrush Cpu = Brush("#38BDF8");
    public static readonly IBrush Ram = Brush("#A78BFA");
    public static readonly IBrush Disk = Brush("#2DD4BF");
    public static readonly IBrush Warning = Brush("#F59E0B");
    public static readonly IBrush Critical = Brush("#F87171");
    public static readonly IBrush Stale = Brush("#A1A7B8");
    public static readonly IBrush Uptime = Brush("#4ADE80");

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex)).ToImmutable();

    /// <summary>Color propio de la métrica; ámbar &gt; 75 %, rojo &gt; 90 %; gris si el dato es viejo o no hay.</summary>
    public static IBrush Of(MetricKind kind, double? percent, bool stale)
    {
        if (percent is not { } p || stale) return Stale;
        return MetricLevels.Of(p) switch
        {
            MetricLevel.Critical => Critical,
            MetricLevel.Warning => Warning,
            _ => kind switch { MetricKind.Cpu => Cpu, MetricKind.Ram => Ram, _ => Disk },
        };
    }
}

public sealed record DiskRow(string Name, double Percent, string PercentText, IBrush Brush, string FreeText);

public sealed record ProcessRow(string Name, string Pid, string Cpu, string Memory);

/// <summary>
/// Monitor de un servidor para la tarjeta y el detalle. Uno por servidor, vive mientras la app: se actualiza en su
/// lugar (cada lectura y cada segundo para el «hace N s») sin reconstruir la lista.
/// </summary>
public sealed partial class ServerMonitorViewModel(Guid id) : ObservableObject
{
    public Guid Id { get; } = id;

    [ObservableProperty] public partial bool HasData { get; private set; }
    [ObservableProperty] public partial bool Stale { get; private set; }
    [ObservableProperty] public partial string CpuText { get; private set; } = "—";
    [ObservableProperty] public partial string RamText { get; private set; } = "—";
    [ObservableProperty] public partial string DiskText { get; private set; } = "—";
    [ObservableProperty] public partial IBrush CpuBrush { get; private set; } = MonitorColors.Stale;
    [ObservableProperty] public partial IBrush RamBrush { get; private set; } = MonitorColors.Stale;
    [ObservableProperty] public partial IBrush DiskBrush { get; private set; } = MonitorColors.Stale;
    [ObservableProperty] public partial string UptimeText { get; private set; } = "—";
    [ObservableProperty] public partial double? RamPercent { get; private set; }
    [ObservableProperty] public partial double? DiskPercent { get; private set; }
    [ObservableProperty] public partial string DiskTip { get; private set; } = "";
    [ObservableProperty] public partial IBrush UptimeBrush { get; private set; } = MonitorColors.Stale;
    [ObservableProperty] public partial IReadOnlyList<double> CpuRecent { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<double> CpuSeries { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<double> RamSeries { get; private set; } = [];
    [ObservableProperty] public partial string CpuDetail { get; private set; } = "";
    [ObservableProperty] public partial string RamDetail { get; private set; } = "";
    [ObservableProperty] public partial string CpuValue { get; private set; } = "";
    [ObservableProperty] public partial string RamValue { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<DiskRow> Disks { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ProcessRow> Processes { get; private set; } = [];
    [ObservableProperty] public partial bool ProcessesApproximate { get; private set; }
    [ObservableProperty] public partial string SystemLine { get; private set; } = "";
    [ObservableProperty] public partial string StatusLine { get; private set; } = "";
    [ObservableProperty] public partial string? ErrorText { get; private set; }
    [ObservableProperty] public partial bool IsLive { get; private set; }
    [ObservableProperty] public partial string Tooltip { get; private set; } = "";
    /// <summary>Sin terminal abierta: se ofrece «Conectar para ver el monitor».</summary>
    [ObservableProperty] public partial bool ShowConnect { get; private set; } = true;

    /// <summary>Monitor encendido sin terminal (botón 〰), a mano o por Inicio.</summary>
    [ObservableProperty] public partial bool IsPeeking { get; private set; }
    /// <summary>Encendido a mano (no por Inicio): icono verde en la lista.</summary>
    [ObservableProperty] public partial bool ManualPeek { get; set; }

    public string PeekTip => IsPeeking ? "Dejar de ver el monitor" : "Ver el monitor sin abrir la terminal";
    partial void OnIsPeekingChanged(bool value) => OnPropertyChanged(nameof(PeekTip));

    /// <summary>Orden de la tabla de procesos: CPU (false) o RAM (true).</summary>
    [ObservableProperty] public partial bool SortByRam { get; set; }

    private MonitorSample? _latest;

    partial void OnSortByRamChanged(bool value) => Processes = Rows(_latest);

    /// <summary>Avisos activos (servidor vigilado), en rojo en el panel.</summary>
    [ObservableProperty] public partial IReadOnlyList<string> AlertLines { get; private set; } = [];
    [ObservableProperty] public partial bool HasAlerts { get; private set; }

    public void Refresh(MonitorCenter center, Server server, bool hasTerminal, DateTimeOffset now, IReadOnlyList<string>? alerts = null)
    {
        alerts ??= [];
        if (!alerts.SequenceEqual(AlertLines)) AlertLines = alerts;
        HasAlerts = alerts.Count > 0;
        var state = center.State(Id);
        var history = center.History(Id);
        var latest = history?.Latest;
        var updated = center.LastUpdate(Id);
        var stale = state.Kind != MonitorStateKind.Live;
        IsLive = state.Kind == MonitorStateKind.Live;
        var wasStale = Stale;
        Stale = stale;
        HasData = latest is not null;
        ErrorText = state.Kind == MonitorStateKind.Error ? $"No se pudo leer el monitor: {state.Message}" : null;
        IsPeeking = center.IsPeeking(Id);
        ShowConnect = stale && !hasTerminal && !IsPeeking;
        var age = updated is { } u ? $"actualizado {MonitorFormat.Age(u, now)}" : null;
        StatusLine = state.Kind switch
        {
            MonitorStateKind.Live => age ?? "",
            MonitorStateKind.Idle => server.Watch ? "vigilado · esperando la primera lectura" : "sin conexión",
            MonitorStateKind.Offline => string.Join(" · ", new[] { "sin conexión", age }.OfType<string>()),
            _ => age ?? "",
        };
        Tooltip = state.Kind == MonitorStateKind.Error ? ErrorText ?? ""
            : latest is null ? "—"
            : state.Kind == MonitorStateKind.Live ? MonitorFormat.Summary(latest)
            : $"sin conexión · último dato {(updated is { } d ? MonitorFormat.Age(d, now) : "")}\n{MonitorFormat.Summary(latest)}";

        if (ReferenceEquals(latest, _latest) && wasStale == stale) return;
        _latest = latest;
        if (latest is null) return;

        var disk = latest.FullestDisk;
        CpuText = Pct(latest.CpuPercent);
        RamText = Pct(latest.MemPercent);
        DiskText = disk is null ? "—" : Pct(disk.Percent);
        RamPercent = latest.MemPercent;
        DiskPercent = disk?.Percent;
        DiskTip = disk is null ? "Sin discos" : $"Disco más lleno: {disk.Name} ({MonitorFormat.Bytes(disk.Free)} libres)";
        CpuBrush = MonitorColors.Of(MetricKind.Cpu, latest.CpuPercent, stale);
        RamBrush = MonitorColors.Of(MetricKind.Ram, latest.MemPercent, stale);
        DiskBrush = MonitorColors.Of(MetricKind.Disk, disk?.Percent, stale);
        UptimeText = MonitorFormat.Uptime(latest.Uptime);
        UptimeBrush = stale ? MonitorColors.Stale : MonitorColors.Uptime;
        var samples = history!.Samples;
        CpuRecent = [.. history.Recent(24).Select(s => s.CpuPercent)];
        CpuSeries = [.. samples.Select(s => s.CpuPercent)];
        RamSeries = [.. samples.Select(s => s.MemPercent)];
        CpuValue = MonitorFormat.Percent(latest.CpuPercent);
        RamValue = MonitorFormat.Percent(latest.MemPercent);
        CpuDetail = latest.Load is { } l
            ? "carga " + string.Join(" · ", l.Select(x => x.ToString("0.00", CultureInfo.InvariantCulture))) + $" · {latest.Cores} núcleos"
            : $"{latest.Cores} núcleos";
        RamDetail = $"{MonitorFormat.Bytes(latest.MemUsed)} de {MonitorFormat.Bytes(latest.MemTotal)}" +
                    (latest.SwapPercent is { } sw ? $" · swap {MonitorFormat.Percent(sw)}" : "");
        Disks = [.. latest.DisksForDisplay.Select(d => new DiskRow(d.Name, Math.Min(100, d.Percent), MonitorFormat.Percent(d.Percent),
            MonitorColors.Of(MetricKind.Disk, d.Percent, stale), $"{MonitorFormat.Bytes(d.Free)} libres de {MonitorFormat.Bytes(d.Total)}"))];
        Processes = Rows(latest);
        ProcessesApproximate = latest.ProcessesApproximate;
        SystemLine = $"Encendido {MonitorFormat.Uptime(latest.Uptime)} · {latest.System}";
    }

    private IReadOnlyList<ProcessRow> Rows(MonitorSample? s) => s is null ? [] :
        [.. (SortByRam
                ? s.Processes.OrderByDescending(p => p.Memory).ThenByDescending(p => p.CpuPercent)
                : s.Processes.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.Memory))
            .Select(p => new ProcessRow(p.Name, p.Pid.ToString(CultureInfo.InvariantCulture),
                p.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " %", MonitorFormat.Bytes(p.Memory)))];

    private static string Pct(double p) => $"{(long)Math.Round(p, MidpointRounding.AwayFromZero)}%";
}
