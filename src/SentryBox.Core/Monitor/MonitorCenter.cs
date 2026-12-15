using System.Collections.Concurrent;

namespace SentryBox.Core.Monitor;

public enum MonitorStateKind
{
    /// <summary>Nunca se consultó (sin conexión abierta).</summary>
    Idle,
    Live,
    /// <summary>Se perdió o se cerró la conexión: se muestra el último dato en gris.</summary>
    Offline,
    Error,
}

public sealed record MonitorState(MonitorStateKind Kind, string? Message = null)
{
    public static readonly MonitorState Idle = new(MonitorStateKind.Idle);
    public static readonly MonitorState Live = new(MonitorStateKind.Live);
    public static readonly MonitorState Offline = new(MonitorStateKind.Offline);
    public static MonitorState Error(string message) => new(MonitorStateKind.Error, message);
}

/// <summary>Resultado de una lectura para las alertas: una muestra o «no responde».</summary>
public abstract record MonitorObservation
{
    private MonitorObservation() { }
    public sealed record Sample(MonitorSample Value) : MonitorObservation;
    public sealed record Unreachable : MonitorObservation;
}

/// <summary>
/// Programa las lecturas del monitor: cada 5 s los servidores con conexión abierta o con el monitor encendido sin
/// terminal (botón 〰, «Peeking»), y cada 60 s los vigilados.
/// Nunca dos lecturas a la vez por servidor; un servidor lento no frena a los demás. Igual que la Mac.
/// </summary>
public sealed class MonitorCenter(IMonitorReader reader, TimeSpan? liveInterval = null, TimeSpan? watchInterval = null)
{
    private readonly TimeSpan _live = liveInterval ?? TimeSpan.FromSeconds(5);
    private readonly TimeSpan _watch = watchInterval ?? TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<Guid, MonitorHistory> _history = new();
    private readonly ConcurrentDictionary<Guid, MonitorState> _state = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastUpdate = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastAttempt = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    /// <summary>Servidores con conexión propia de «Vigilar» o del monitor sin terminal, tal como eran al abrirla.</summary>
    private readonly ConcurrentDictionary<Guid, Server> _watchConnections = new();
    private readonly ConcurrentDictionary<Guid, byte> _peeking = new();

    /// <summary>
    /// Servidores con el monitor encendido sin terminal (botón 〰): conexión de fondo, lectura cada 5 s.
    /// No se guarda: al cerrar la app se apaga.
    /// </summary>
    public IReadOnlyCollection<Guid> Peeking => [.. _peeking.Keys];
    public bool IsPeeking(Guid id) => _peeking.ContainsKey(id);

    /// <summary>Se encendió o apagó el monitor sin terminal de un servidor (también cuando se apaga solo).</summary>
    public event Action<Guid>? PeekChanged;

    public void SetPeek(Guid id, bool on)
    {
        var changed = on ? _peeking.TryAdd(id, 0) : _peeking.TryRemove(id, out _);
        if (!changed) return;
        if (on) _lastAttempt.TryRemove(id, out _); // se lee ya, sin esperar el intervalo de «Vigilar»
        PeekChanged?.Invoke(id);
    }

    /// <summary>Cambió el estado o llegó una muestra de un servidor (puede llegar desde otro hilo).</summary>
    public event Action<Guid>? Changed;
    /// <summary>Resultado de cada lectura: muestra, «no responde» o null (error que no es de conexión).</summary>
    public event Action<Server, MonitorObservation?, DateTimeOffset>? Observed;
    /// <summary>El saludo SSH dice otro sistema que el guardado.</summary>
    public event Action<Server, ServerOS>? OsMismatch;

    public MonitorState State(Guid id) => _state.GetValueOrDefault(id, MonitorState.Idle);
    public MonitorHistory? History(Guid id) => _history.GetValueOrDefault(id);
    public DateTimeOffset? LastUpdate(Guid id) => _lastUpdate.TryGetValue(id, out var d) ? d : null;

    /// <summary>Carga una historia ya hecha (modo demostración: las gráficas tienen forma desde el inicio).</summary>
    public void Seed(Guid id, IEnumerable<MonitorSample> samples, DateTimeOffset now)
    {
        var history = _history.GetOrAdd(id, _ => new MonitorHistory());
        foreach (var s in samples) history.Append(s);
        _lastUpdate[id] = now;
        SetState(id, MonitorState.Live);
    }

    /// <param name="live">Servidores con terminal (conexión) abierta.</param>
    public void Tick(IReadOnlyList<Server> servers, IReadOnlySet<Guid> live, DateTimeOffset now)
    {
        var byId = servers.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        // Monitor sin terminal de un servidor borrado o sin SSH: se apaga.
        foreach (var id in _peeking.Keys)
            if (!byId.TryGetValue(id, out var p) || p.Ssh is null) SetPeek(id, false);
        // Conexiones propias que sobran: servidor borrado, con otra dirección, o ya sin vigilar ni monitor encendido.
        foreach (var (id, opened) in _watchConnections)
        {
            byId.TryGetValue(id, out var current);
            var changed = current is null || current.Host != opened.Host || current.Ssh?.Port != opened.Ssh?.Port ||
                          current.Ssh?.User != opened.Ssh?.User;
            if (changed || (!current!.Watch && !_peeking.ContainsKey(id)))
            {
                _watchConnections.TryRemove(id, out _);
                reader.Release(id);
            }
        }

        foreach (var server in servers.Where(s => s.Ssh is not null))
        {
            var id = server.Id;
            var isLive = live.Contains(id);
            var isPeek = _peeking.ContainsKey(id);
            if (!isLive && !isPeek && !server.Watch)
            {
                if (State(id).Kind == MonitorStateKind.Live) SetState(id, MonitorState.Offline);
                continue;
            }
            if (_running.ContainsKey(id)) continue;
            var interval = isLive || isPeek ? _live : _watch;
            if (_lastAttempt.TryGetValue(id, out var last) && now - last < interval - TimeSpan.FromMilliseconds(50)) continue;
            _lastAttempt[id] = now;
            // En segundo plano: conectar, leer y analizar no debe pasar por el hilo de la interfaz (lo trababa).
            var watch = !isLive;
            var peek = isPeek && !isLive;
            var task = Task.Run(() => Poll(server, watch, peek, now));
            _running[id] = task;
            task.ContinueWith(_ => _running.TryRemove(id, out Task? _), TaskScheduler.Default);
        }
    }

    /// <param name="peek">Monitor sin terminal: si no se puede conectar, se apaga solo (no reintenta cada 5 s).</param>
    private async Task Poll(Server server, bool watch, bool peek, DateTimeOffset now)
    {
        var id = server.Id;
        try
        {
            var reading = await reader.Read(server, watch, CancellationToken.None);
            if (watch) _watchConnections[id] = server;
            if (reading.DetectedOs is { } os && os != server.Os) OsMismatch?.Invoke(server, os);
            _history.GetOrAdd(id, _ => new MonitorHistory()).Append(reading.Sample);
            _lastUpdate[id] = now;
            SetState(id, MonitorState.Live);
            Observed?.Invoke(server, new MonitorObservation.Sample(reading.Sample), now);
        }
        catch (HostKeyUnconfirmedException e)
        {
            if (peek) SetPeek(id, false);
            SetState(id, MonitorState.Error(e.Message));
            Observed?.Invoke(server, null, now);
        }
        catch (MonitorException e) when (e.Kind is MonitorErrorKind.NoConnection or MonitorErrorKind.TimedOut)
        {
            // Sin conexión: el monitor sin terminal se apaga; «Vigilar» sí sigue reintentando.
            if (peek && e.Kind == MonitorErrorKind.NoConnection) SetPeek(id, false);
            SetState(id, MonitorState.Offline);
            Observed?.Invoke(server, new MonitorObservation.Unreachable(), now);
        }
        catch (Exception e)
        {
            SetState(id, MonitorState.Error(e.Message.Length > 0 ? e.Message : e.GetType().Name));
            Observed?.Invoke(server, null, now);
        }
    }

    private void SetState(Guid id, MonitorState state)
    {
        _state[id] = state;
        Changed?.Invoke(id);
    }

    /// <summary>Espera las lecturas en curso (pruebas).</summary>
    public async Task Drain()
    {
        while (_running.Values.FirstOrDefault() is Task t) await t;
        await Task.Delay(1);
    }

    /// <summary>Al salir: suelta las conexiones de «Vigilar» y apaga el monitor sin terminal.</summary>
    public void Stop()
    {
        foreach (var id in _watchConnections.Keys) reader.Release(id);
        _watchConnections.Clear();
        _peeking.Clear();
    }
}
