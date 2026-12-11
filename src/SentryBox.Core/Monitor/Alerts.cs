using System.Globalization;

namespace SentryBox.Core.Monitor;

public enum AlertKind { Disk, Cpu, Ram, Unreachable }

/// <param name="Since">Desde cuándo se cumple la condición (CPU/RAM y «no responde»: el inicio del episodio).</param>
/// <param name="Detail">«/data al 94 % (12 GB libres)», «95 %»; vacío en «no responde».</param>
public sealed record ActiveAlert(AlertKind Kind, DateTimeOffset Since, string Detail);

public abstract record AlertEvent(AlertKind Kind)
{
    public sealed record Started(AlertKind Kind, ActiveAlert Alert) : AlertEvent(Kind);
    public sealed record Resolved(AlertKind Kind, string Detail) : AlertEvent(Kind);
}

/// <summary>
/// Decide cuándo empieza y cuándo termina cada aviso de un servidor a partir de sus lecturas (port de la Mac):
/// disco &gt; 90 % (termina ≤ 85 %); CPU/RAM &gt; 90 % sostenido 5 min (termina ≤ 80 %); «no responde» 3 min;
/// un hueco &gt; 150 s entre lecturas (equipo dormido) reinicia lo sostenido; re-aviso como mucho cada 30 min.
/// </summary>
public sealed class AlertEngine
{
    public const double DiskStart = 90, DiskEnd = 85, LoadStart = 90, LoadEnd = 80;
    public static readonly TimeSpan Sustained = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan UnreachableAfter = TimeSpan.FromSeconds(180);
    public static readonly TimeSpan Renotify = TimeSpan.FromSeconds(1800);
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(150);

    private readonly Dictionary<AlertKind, ActiveAlert> _active = [];
    private readonly Dictionary<AlertKind, DateTimeOffset> _highSince = [];
    private readonly Dictionary<AlertKind, DateTimeOffset> _lastNotifiedStart = [];
    private readonly Dictionary<AlertKind, bool> _episodeNotified = [];
    private DateTimeOffset? _lastObservation;

    public IReadOnlyDictionary<AlertKind, ActiveAlert> Active => _active;

    public List<AlertEvent> Observe(MonitorObservation o, DateTimeOffset now)
    {
        var gap = _lastObservation is { } last && now - last > MaxGap;
        _lastObservation = now;
        if (gap) _highSince.Clear();
        var events = new List<AlertEvent>();
        switch (o)
        {
            case MonitorObservation.Unreachable:
                Sustain(AlertKind.Unreachable, true, now, UnreachableAfter, "", events);
                break;
            case MonitorObservation.Sample { Value: var s }:
                _highSince.Remove(AlertKind.Unreachable);
                if (_active.ContainsKey(AlertKind.Unreachable)) events.Add(Resolve(AlertKind.Unreachable, ""));
                Disk(s, now, events);
                Load(AlertKind.Cpu, s.CpuPercent, now, events);
                Load(AlertKind.Ram, s.MemPercent, now, events);
                break;
        }
        return events;
    }

    /// <summary>¿Se notifica? Un aviso que vuelve a empezar antes de 30 min no notifica (ni su resolución).</summary>
    public bool Notifiable(AlertEvent e, DateTimeOffset now)
    {
        switch (e)
        {
            case AlertEvent.Started { Kind: var kind }:
                var ok = !_lastNotifiedStart.TryGetValue(kind, out var last) || now - last >= Renotify;
                if (ok) _lastNotifiedStart[kind] = now;
                _episodeNotified[kind] = ok;
                return ok;
            case AlertEvent.Resolved { Kind: var kind }:
                var notified = _episodeNotified.GetValueOrDefault(kind);
                _episodeNotified.Remove(kind);
                return notified;
            default:
                return false;
        }
    }

    private void Disk(MonitorSample s, DateTimeOffset now, List<AlertEvent> events)
    {
        if (s.FullestDisk is not { } full) return;
        if (!_active.ContainsKey(AlertKind.Disk) && full.Percent > DiskStart)
        {
            var a = new ActiveAlert(AlertKind.Disk, now, $"{full.Name} al {MonitorFormat.Percent(full.Percent)} ({MonitorFormat.Bytes(full.Free)} libres)");
            _active[AlertKind.Disk] = a;
            events.Add(new AlertEvent.Started(AlertKind.Disk, a));
        }
        else if (_active.ContainsKey(AlertKind.Disk) && full.Percent <= DiskEnd)
        {
            events.Add(Resolve(AlertKind.Disk, $"{full.Name} al {MonitorFormat.Percent(full.Percent)}"));
        }
    }

    private void Load(AlertKind kind, double value, DateTimeOffset now, List<AlertEvent> events)
    {
        if (_active.ContainsKey(kind))
        {
            if (value <= LoadEnd) events.Add(Resolve(kind, MonitorFormat.Percent(value)));
            return;
        }
        Sustain(kind, value > LoadStart, now, Sustained, MonitorFormat.Percent(value), events);
    }

    private void Sustain(AlertKind kind, bool high, DateTimeOffset now, TimeSpan after, string detail, List<AlertEvent> events)
    {
        if (!high) { _highSince.Remove(kind); return; }
        var since = _highSince.TryGetValue(kind, out var s) ? s : now;
        _highSince[kind] = since;
        if (_active.ContainsKey(kind) || now - since < after) return;
        var a = new ActiveAlert(kind, since, detail);
        _active[kind] = a;
        events.Add(new AlertEvent.Started(kind, a));
    }

    private AlertEvent Resolve(AlertKind kind, string detail)
    {
        _active.Remove(kind);
        _highSince.Remove(kind);
        return new AlertEvent.Resolved(kind, detail);
    }
}

/// <summary>Textos de las notificaciones y del menú de avisos (los de la Mac).</summary>
public static class AlertText
{
    public static string Title(string server) => server;

    internal static string Clock(DateTimeOffset d) => d.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    private static long Minutes(DateTimeOffset since, DateTimeOffset now) => Math.Max(1, (long)((now - since).TotalSeconds / 60));

    public static string Body(AlertEvent e, DateTimeOffset now) => e switch
    {
        AlertEvent.Started { Kind: AlertKind.Disk, Alert: var a } => $"Disco {a.Detail}",
        AlertEvent.Started { Kind: AlertKind.Cpu, Alert: var a } => $"CPU por encima del 90 % desde hace {Minutes(a.Since, now)} min",
        AlertEvent.Started { Kind: AlertKind.Ram, Alert: var a } => $"RAM al {a.Detail}",
        AlertEvent.Started { Kind: AlertKind.Unreachable, Alert: var a } => $"No responde desde las {Clock(a.Since)}",
        AlertEvent.Resolved { Kind: AlertKind.Disk, Detail: var d } => $"Disco {d.Replace(" al ", " de nuevo al ")}",
        AlertEvent.Resolved { Kind: AlertKind.Cpu, Detail: var d } => $"CPU de nuevo al {d}",
        AlertEvent.Resolved { Kind: AlertKind.Ram, Detail: var d } => $"RAM de nuevo al {d}",
        AlertEvent.Resolved { Kind: AlertKind.Unreachable } => "Vuelve a responder",
        _ => "",
    };

    public static string MenuLine(ActiveAlert a, DateTimeOffset now) => a.Kind switch
    {
        AlertKind.Disk => $"disco {a.Detail}",
        AlertKind.Cpu => $"CPU al {a.Detail} desde hace {Minutes(a.Since, now)} min",
        AlertKind.Ram => $"RAM al {a.Detail}",
        _ => $"no responde desde las {Clock(a.Since)}",
    };
}

/// <summary>Envía notificaciones del sistema (reemplazable en las pruebas).</summary>
public interface INotifier
{
    /// <summary>false = el usuario las desactivó en Configuración de Windows.</summary>
    bool Permitted { get; }
    void Post(string id, string title, string body, Guid serverId);
}

/// <summary>Avisos de los servidores con «Vigilar»: alimenta el menú del ícono de la bandeja y envía las notificaciones.</summary>
public sealed class AlertCenter(INotifier notifier)
{
    private readonly Dictionary<Guid, AlertEngine> _engines = [];
    private readonly Dictionary<Guid, IReadOnlyDictionary<AlertKind, ActiveAlert>> _active = [];

    public bool Silenced { get; set; }
    public INotifier Notifier => notifier;
    public bool NotificationsDisabled => !notifier.Permitted;
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<AlertKind, ActiveAlert>> Active => _active;
    public bool HasActive => _active.Count > 0;

    /// <summary>Cambiaron los avisos activos.</summary>
    public event Action? Changed;

    public void Handle(Server server, MonitorObservation? o, DateTimeOffset now)
    {
        if (!server.Watch || server.Ssh is null || o is null) return;
        if (!_engines.TryGetValue(server.Id, out var engine)) _engines[server.Id] = engine = new AlertEngine();
        foreach (var e in engine.Observe(o, now))
            if (engine.Notifiable(e, now) && !Silenced && notifier.Permitted)
                notifier.Post($"{server.Id}-{e.Kind}", AlertText.Title(server.Name), AlertText.Body(e, now), server.Id);
        var current = engine.Active.Count == 0 ? null : new Dictionary<AlertKind, ActiveAlert>(engine.Active);
        var had = _active.TryGetValue(server.Id, out var before);
        if (current is null && !had) return;
        if (current is not null && had && before!.Count == current.Count && before.All(kv => current.TryGetValue(kv.Key, out var v) && v == kv.Value)) return;
        if (current is null) _active.Remove(server.Id); else _active[server.Id] = current;
        Changed?.Invoke();
    }

    public sealed record Row(Server Server, ActiveAlert Alert)
    {
        public string Id => $"{Server.Id}-{Alert.Kind}";
    }

    /// <summary>Avisos activos de esos servidores, en orden.</summary>
    public IReadOnlyList<Row> Rows(IEnumerable<Server> servers) =>
        [.. servers.SelectMany(s => _active.TryGetValue(s.Id, out var a)
            ? a.Values.OrderBy(x => x.Kind.ToString(), StringComparer.Ordinal).Select(x => new Row(s, x)) : [])];

    /// <summary>Quita, sin notificar, los avisos de servidores que ya no se vigilan (o se borraron).</summary>
    public void Prune(IReadOnlySet<Guid> watched)
    {
        var changed = false;
        foreach (var id in _engines.Keys.Union(_active.Keys).Where(id => !watched.Contains(id)).ToList())
        {
            _engines.Remove(id);
            changed |= _active.Remove(id);
        }
        if (changed) Changed?.Invoke();
    }
}
