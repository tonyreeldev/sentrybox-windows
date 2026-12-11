using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Renci.SshNet;
using SentryBox.App.Terminal;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

public enum TabState { Connecting, Connected, Ended, Failed }

/// <summary>Una pestaña de la barra superior (por ahora, terminales SSH y locales).</summary>
public abstract partial class TabViewModel(MainViewModel owner) : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    protected MainViewModel Owner { get; } = owner;

    public abstract string Title { get; }
    public abstract string Badge { get; }
    public abstract bool IsLocal { get; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>Ícono de la pestaña: terminal (local), servidor Linux o equipo Windows.</summary>
    public abstract string Icon { get; }

    /// <summary>Franja superior de la terminal (izquierda) y su estado (derecha).</summary>
    public abstract string HeaderText { get; }
    public virtual string? StatusText => null;
    public virtual bool StatusGood => false;

    /// <summary>Franja inferior de la terminal.</summary>
    public abstract string FooterText { get; }
    public virtual string? FooterTip => null;

    /// <summary>Columnas × filas actuales (lo pone la vista al cambiar de tamaño).</summary>
    [ObservableProperty] public partial string SizeText { get; set; } = "";

    [RelayCommand] private void Select() => Owner.SelectedTab = this;
    [RelayCommand] private void Close() => Owner.CloseTab(this);

    /// <summary>Al cerrar la pestaña: suelta lo que tenga abierto.</summary>
    public virtual void Shutdown() { }
}

/// <summary>Terminal local (PowerShell o cmd, según Ajustes) en una pestaña: la lanza la vista con el control de terminal.</summary>
public sealed class LocalTerminalTabViewModel(MainViewModel owner, int number, string shell = "powershell.exe") : TabViewModel(owner)
{
    public override string Title { get; } = number == 1 ? "Terminal local" : $"Terminal local {number}";
    public override string Badge => "LOCAL";
    public override bool IsLocal => true;
    public override string Icon => Icons.Terminal;
    public override string HeaderText => ShellName(Shell) + " — local";
    public override string FooterText => "Shell nativa · Ctrl+Mayús+T nueva pestaña · Ctrl+Mayús+C/V copiar y pegar";

    /// <summary>Ejecutable de la shell (lo decide Ajustes al abrir la pestaña).</summary>
    public string Shell { get; } = shell;

    public static string ShellName(string exe) => exe switch
    {
        "pwsh.exe" => "PowerShell 7",
        "cmd.exe" => "Símbolo del sistema",
        _ => "Windows PowerShell",
    };
}

/// <summary>Terminal SSH de un servidor. Usa la conexión compartida del servidor (<see cref="SshSessionPool"/>).</summary>
public sealed partial class SshTerminalTabViewModel(MainViewModel owner, Server server, SshSessionPool pool, ISshPrompts prompts)
    : TabViewModel(owner)
{
    private SshPtyConnection? _connection;
    private CancellationTokenSource? _cts;

    public Server Server { get; private set; } = server;
    public override string Title => Server.Name;
    public override string Badge => "SSH";
    public override bool IsLocal => false;
    public override string Icon => Server.Os == ServerOS.Windows ? Icons.Computer : Icons.Dns;

    private HostKey? _hostKey;

    public override string HeaderText => Server.Ssh is { } s
        ? $"SSH — {s.User}@{Server.Host}:{s.Port} ({(_hostKey is { } k ? k.Label + " · " : "")}{AuthLabel(s.Auth)})"
        : $"SSH — {Server.Host}";

    public override string? StatusText => State switch
    {
        TabState.Connecting => "Conectando…",
        TabState.Connected => Owner.LatencyOf(Server.Id) is { } ms ? $"Conectado · {ms} ms" : "Conectado",
        TabState.Ended => "Sesión terminada",
        _ => "Sin conexión",
    };

    public override bool StatusGood => State == TabState.Connected;

    public override string FooterText => _hostKey is { } k
        ? $"known_hosts verificado · {ShortFingerprint(k.Fingerprint)}" + (Server.Os == ServerOS.Windows ? " · Windows (OpenSSH)" : "")
        : "Clave del servidor sin verificar todavía";

    public override string? FooterTip => _hostKey?.Fingerprint;

    /// <summary>"SHA256:9xK4m…pQ2", como en el diseño (la huella completa va en la descripción emergente).</summary>
    public static string ShortFingerprint(string fp)
    {
        const string prefix = "SHA256:";
        var body = fp.StartsWith(prefix) ? fp[prefix.Length..] : fp;
        return body.Length <= 10 ? fp : $"{prefix}{body[..5]}…{body[^3..]}";
    }

    private static string AuthLabel(SshAuth auth) => auth switch
    {
        SshAuth.Password => "contraseña",
        SshAuth.Key k => $"clave {Path.GetFileName(k.Path)}",
        _ => "agente SSH",
    };

    partial void OnStateChanged(TabState value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusGood));
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(FooterTip));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnecting), nameof(ShowOverlay), nameof(CanReconnect))]
    public partial TabState State { get; private set; } = TabState.Connecting;

    [ObservableProperty] public partial string? Message { get; private set; }

    public bool IsConnecting => State == TabState.Connecting;
    public bool ShowOverlay => State != TabState.Connected;
    public bool CanReconnect => State is TabState.Ended or TabState.Failed;
    public bool IsLive => State == TabState.Connected;
    public string Target => Server.Ssh is { } s ? $"{s.User}@{Server.Host}:{s.Port}" : Server.Host;

    /// <summary>La conexión ya está lista para unirla al control de terminal.</summary>
    public event EventHandler<SshPtyConnection>? ConnectionReady;

    /// <summary>Abre (o reutiliza) la conexión y un canal de shell del tamaño de la terminal.</summary>
    public async Task Connect(Func<(int Cols, int Rows)> size)
    {
        if (State == TabState.Connected) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Server = Owner.CurrentServer(Server.Id) ?? Server; // por si se editó mientras tanto
        State = TabState.Connecting;
        Message = $"Conectando a {Target}…";
        OnPropertyChanged(nameof(Target));

        SshLease? lease = null;
        try
        {
            // SSH.NET hace parte del saludo de forma síncrona: fuera del hilo de la interfaz.
            lease = await Task.Run(() => pool.Acquire(Server, prompts, ct), ct);
            var (cols, rows) = size();
            var shell = await Task.Run(() => lease.Session.OpenShell(cols, rows), ct);
            ct.ThrowIfCancellationRequested();
            _hostKey = lease.Session.HostKey;
            var connection = new SshPtyConnection(shell, lease);
            lease = null;
            connection.Ended += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnEnded(connection));
            _connection = connection;
            State = TabState.Connected;
            Message = null;
            Owner.SessionsChanged();
            ConnectionReady?.Invoke(this, connection);
        }
        catch (OperationCanceledException)
        {
            lease?.Dispose();
            State = TabState.Failed;
            Message = "Conexión cancelada.";
        }
        catch (Exception e)
        {
            lease?.Dispose();
            State = TabState.Failed;
            Message = e is SshConnectException ? e.Message : $"No se pudo conectar: {e.Message}";
        }
    }

    private void OnEnded(SshPtyConnection connection)
    {
        if (_connection != connection) return;
        _connection = null;
        connection.Dispose();
        State = TabState.Ended;
        Message = "La sesión terminó.";
        Owner.SessionsChanged();
    }

    /// <summary>La vista lo pide con el tamaño actual de la terminal.</summary>
    public event EventHandler? ReconnectRequested;

    [RelayCommand] private void Reconnect() => ReconnectRequested?.Invoke(this, EventArgs.Empty);

    public override void Shutdown()
    {
        _cts?.Cancel();
        var c = _connection;
        _connection = null;
        c?.Dispose();
        State = TabState.Ended;
        Owner.SessionsChanged();
    }
}
