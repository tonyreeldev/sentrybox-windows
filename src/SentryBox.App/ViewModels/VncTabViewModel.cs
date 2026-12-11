using System.Threading.Channels;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;
using SentryBox.Core.Vnc;

namespace SentryBox.App.ViewModels;

public sealed record VncCredentialsAnswer(string Password, string? User, bool Save);

/// <summary>Las preguntas de una conexión VNC (huella RealVNC y contraseña): la ventana principal.</summary>
public interface IVncPrompts
{
    Task<bool> ConfirmVncHostKey(Server server, string address, string display, bool changed);
    Task<VncCredentialsAnswer?> AskVncCredentials(Server server, bool userRequired, string initialUser, bool retry);
}

public enum VncScale { Fit, Actual }

/// <summary>Pantalla remota VNC en una pestaña (equivale a VNCSession + VNCTab de la versión de Mac).</summary>
public sealed partial class VncTabViewModel : TabViewModel
{
    private readonly ISecretStore _secrets;
    private readonly IVncPrompts _prompts;
    private readonly VncKnownHosts _knownHosts;
    private readonly Func<Server, VncCredentials, VncKnownHosts, RfbClient> _makeClient;
    private RfbClient? _client;
    private Channel<Func<RfbClient, Task>>? _outgoing;
    private (string? Password, string? User) _last;
    private int _generation;

    public VncTabViewModel(MainViewModel owner, Server server, ISecretStore secrets, IVncPrompts prompts,
        VncKnownHosts? knownHosts = null, Func<Server, VncCredentials, VncKnownHosts, RfbClient>? makeClient = null) : base(owner)
    {
        Server = server;
        _secrets = secrets;
        _prompts = prompts;
        _knownHosts = knownHosts ?? new VncKnownHosts(VncKnownHosts.DefaultPath);
        _makeClient = makeClient ?? ((s, c, k) => new RfbClient(s.Host, s.Vnc!.Port, c, Quality, verifier: k));
    }

    public Server Server { get; private set; }
    public ClipboardSync Clipboard { get; } = new();

    public override string Title => Server.Name;
    public override string Badge => "VNC";
    public override bool IsLocal => false;
    public override string Icon => Icons.DesktopWindows;
    public string Address => $"{Server.Host}:{Server.Vnc?.Port ?? 5900}";

    public override string HeaderText => $"VNC — {Address}" + (DesktopName.Length > 0 ? $" · {DesktopName}" : "");

    public override string? StatusText => State switch
    {
        TabState.Connecting => "Conectando…",
        TabState.Connected => (Encrypted ? "Cifrado" : "Sin cifrar") + (Owner.LatencyOf(Server.Id) is { } ms ? $" · {ms} ms" : ""),
        TabState.Ended => "Sesión terminada",
        _ => "Sin conexión",
    };

    public override bool StatusGood => State == TabState.Connected && Encrypted;

    public override string FooterText => State != TabState.Connected ? "Pantalla remota (VNC)"
        : Encrypted ? "Sesión cifrada (RealVNC RA2) · Ctrl+Alt+Supr en la barra"
        : "La pantalla viaja sin cifrar: úsalo en la red local o por VPN";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnecting), nameof(ShowOverlay), nameof(CanReconnect), nameof(IsLive))]
    public partial TabState State { get; private set; } = TabState.Connecting;

    [ObservableProperty] public partial string? Message { get; private set; }
    [ObservableProperty] public partial string DesktopName { get; private set; } = "";
    [ObservableProperty] public partial bool Encrypted { get; private set; }
    [ObservableProperty] public partial bool WrongPassword { get; private set; }

    /// <summary>La pantalla está en su propia ventana; la pestaña queda como marcador («Traer aquí»).</summary>
    [ObservableProperty] public partial bool Detached { get; set; }

    /// <summary>El servidor solo ofrece un cifrado que el visor integrado no habla: se ofrece un visor externo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExternalLabel), nameof(ShowExternal))]
    public partial bool UnsupportedSecurity { get; private set; }

    /// <summary>Visor externo instalado (TigerVNC o RealVNC Viewer); null = se ofrece descargar TigerVNC.</summary>
    public Func<(ExternalVncViewer Viewer, string Path)?> FindViewer { get; set; } = () => ExternalViewers.FirstInstalled();

    /// <summary>Abre un programa (visor o página de descarga). Reemplazable en pruebas.</summary>
    public Action<string, IReadOnlyList<string>> Launch { get; set; } = (file, args) =>
    {
        var info = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = args.Count == 0 };
        foreach (var a in args) info.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(info);
    };

    public bool ShowExternal => UnsupportedSecurity;

    public string ExternalLabel => FindViewer() is { } v
        ? $"Abrir con {ExternalViewers.DisplayName(v.Viewer)}"
        : $"Descargar {ExternalViewers.DisplayName(ExternalVncViewer.TigerVnc)}";

    [RelayCommand]
    private void OpenExternal()
    {
        try
        {
            if (FindViewer() is { } v) Launch(v.Path, ExternalViewers.Arguments(v.Viewer, Server.Host, Server.Vnc?.Port ?? 5900));
            else Launch(ExternalViewers.DownloadUrl(ExternalVncViewer.TigerVnc), []);
        }
        catch (Exception e) { Message = $"No se pudo abrir el visor externo: {e.Message}"; }
    }

    [RelayCommand] private void PopOut() => Detached = true;
    [RelayCommand] private void BringBack() => Detached = false;
    [ObservableProperty] public partial VncScale Scale { get; set; } = VncScale.Fit;
    [ObservableProperty] public partial QualityMode Quality { get; set; } = QualityMode.Automatic;

    public bool IsConnecting => State == TabState.Connecting;
    public bool ShowOverlay => State != TabState.Connected;
    public bool CanReconnect => State is TabState.Ended or TabState.Failed;
    public bool IsLive => State == TabState.Connected;
    public bool FitToWindow => Scale == VncScale.Fit;

    /// <summary>La pantalla remota del cliente actual (cambia al reconectar).</summary>
    [ObservableProperty] public partial Framebuffer? Framebuffer { get; private set; }

    /// <summary>Eventos para la vista: pantalla actualizada o redimensionada, cursor, portapapeles remoto.</summary>
    public event Action? FrameUpdated;
    public event Action? FrameResized;
    public event Action<PseudoUpdate.CursorShape>? CursorChanged;

    /// <summary>El último cursor remoto (para la vista que toma la pantalla al pasar a otra ventana).</summary>
    public PseudoUpdate.CursorShape? LastCursor { get; private set; }
    public event Action<string>? RemoteClipboard;

    partial void OnStateChanged(TabState value) => RefreshStrips();
    partial void OnDesktopNameChanged(string value) => OnPropertyChanged(nameof(HeaderText));
    partial void OnEncryptedChanged(bool value) => RefreshStrips();
    partial void OnScaleChanged(VncScale value) => OnPropertyChanged(nameof(FitToWindow));
    partial void OnQualityChanged(QualityMode value) => Enqueue(c => c.SetQuality(value));

    private void RefreshStrips()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusGood));
        OnPropertyChanged(nameof(FooterText));
    }

    /// <summary>Conecta con la contraseña guardada (si hay).</summary>
    public void Start()
    {
        Server = Owner.CurrentServer(Server.Id) ?? Server;
        if (Server.Vnc is not { } vnc) { End("El servidor ya no existe o no tiene VNC configurado."); return; }
        var saved = vnc.HasPassword ? _secrets.Get(SecretAccounts.Account(Server.Id, SecretKind.Vnc)) : null;
        Connect(saved, vnc.User);
    }

    public void Connect(string? password, string? user)
    {
        StopClient();
        Server = Owner.CurrentServer(Server.Id) ?? Server;
        if (Server.Vnc is not { } vnc) { End("El servidor ya no existe o no tiene VNC configurado."); return; }
        State = TabState.Connecting;
        Message = $"Conectando con {Server.Host}…";
        WrongPassword = false;
        UnsupportedSecurity = false;
        _last = (password, user);
        var generation = ++_generation;
        var client = _makeClient(Server, new VncCredentials(user ?? vnc.User, password), _knownHosts);
        _client = client;
        Framebuffer = client.Framebuffer;
        // Un único bucle de envío: el orden de las teclas se conserva.
        var outgoing = Channel.CreateUnbounded<Func<RfbClient, Task>>(new UnboundedChannelOptions { SingleReader = true });
        _outgoing = outgoing;
        _ = Task.Run(async () =>
        {
            await foreach (var op in outgoing.Reader.ReadAllAsync()) await op(client);
        });
        client.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var ev in client.Events.ReadAllAsync())
                {
                    if (ev is VncEvent.Updated) { ScheduleFrame(generation); continue; }
                    Dispatcher.UIThread.Post(() => { if (generation == _generation) Handle(ev); });
                }
            }
            catch (ChannelClosedException) { }
        });
    }

    private int _framePending;

    /// <summary>Junta las actualizaciones: un repintado por vuelta del hilo de la interfaz.</summary>
    private void ScheduleFrame(int generation)
    {
        if (Interlocked.Exchange(ref _framePending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _framePending, 0);
            if (generation == _generation) FrameUpdated?.Invoke();
        }, DispatcherPriority.Render);
    }

    internal async void Handle(VncEvent ev)
    {
        switch (ev)
        {
            case VncEvent.Connected c:
                State = TabState.Connected;
                Message = null;
                Encrypted = c.Security is 5 or 129;
                DesktopName = c.Init.Name;
                FrameResized?.Invoke();
                Owner.SessionsChanged();
                break;
            case VncEvent.Resized:
                FrameResized?.Invoke();
                break;
            case VncEvent.Cursor cur:
                LastCursor = cur.Shape;
                CursorChanged?.Invoke(cur.Shape);
                break;
            case VncEvent.ClipboardText t:
                Clipboard.Received(t.Text);
                RemoteClipboard?.Invoke(t.Text);
                break;
            case VncEvent.NeedsCredentials n:
                await AskCredentials(n.UserRequired, retry: false);
                break;
            case VncEvent.HostKey hk:
                if (await _prompts.ConfirmVncHostKey(Server, Address, hk.Display, hk.Changed))
                {
                    try { _knownHosts.Trust(Server.Host, Server.Vnc!.Port, hk.Fingerprint); }
                    catch (Exception e) { End($"No se pudo guardar la huella: {e.Message}"); return; }
                    Connect(_last.Password, _last.User);
                }
                else End("Conexión cancelada: huella del servidor sin confirmar");
                break;
            case VncEvent.Disconnected d:
                End(d.Reason.Message);
                WrongPassword = d.Reason.WrongPassword;
                UnsupportedSecurity = d.Reason.Kind == RfbErrorKind.UnsupportedSecurity;
                break;
        }
    }

    private async Task AskCredentials(bool userRequired, bool retry)
    {
        var answer = await _prompts.AskVncCredentials(Server, userRequired, _last.User ?? Server.Vnc?.User ?? "", retry);
        if (answer is null) { End("Conexión cancelada"); return; }
        if (answer.Save) Owner.SaveVncPassword(Server.Id, answer.Password, answer.User);
        Connect(answer.Password, answer.User);
    }

    private void End(string message)
    {
        StopClient();
        State = TabState.Ended;
        Message = message;
        Owner.SessionsChanged();
    }

    private void StopClient()
    {
        _generation++;
        _outgoing?.Writer.TryComplete();
        _outgoing = null;
        _client?.Stop();
        _client = null;
    }

    // Envío (desde la vista)

    private void Enqueue(Func<RfbClient, Task> op)
    {
        if (State == TabState.Connected) _outgoing?.Writer.TryWrite(op);
    }

    public void SendKey(uint keysym, bool down) => Enqueue(c => c.SendKey(keysym, down));
    public void SendPointer(byte buttons, int x, int y) => Enqueue(c => c.SendPointer(buttons, x, y));

    public void Tap(uint keysym, bool ctrl = false)
    {
        if (ctrl) SendKey(Keysym.Ctrl, true);
        SendKey(keysym, true);
        SendKey(keysym, false);
        if (ctrl) SendKey(Keysym.Ctrl, false);
    }

    [RelayCommand]
    public void SendCtrlAltDel()
    {
        foreach (var (k, down) in Keysym.CtrlAltDel) SendKey(k, down);
    }

    /// <summary>El portapapeles local viaja al servidor al entrar en la pestaña o antes de pegar, sin repetir ni rebotar.</summary>
    public void SendLocalClipboard(string? text)
    {
        if (State != TabState.Connected || text is null || !Clipboard.ShouldSend(text)) return;
        Enqueue(c => c.SendClipboard(text));
    }

    /// <summary>Para pantallas de inicio de sesión y servidores sin portapapeles: teclea el texto.</summary>
    public void TypeText(string text)
    {
        foreach (var rune in text.Replace("\r\n", "\n").EnumerateRunes())
            Tap(rune.Value == '\n' ? Keysym.Return : Keysym.ForCharacter(rune.Value));
    }

    [RelayCommand] private void SetFit() => Scale = VncScale.Fit;
    [RelayCommand] private void SetActual() => Scale = VncScale.Actual;
    [RelayCommand] private void SetQualityMode(QualityMode q) => Quality = q;

    [RelayCommand] private void Reconnect() => Connect(_last.Password, _last.User);

    [RelayCommand] private async Task EnterPassword() => await AskCredentials(Server.Vnc?.User is not null, retry: true);

    public override void Shutdown()
    {
        Detached = false;
        StopClient();
        State = TabState.Ended;
    }
}
