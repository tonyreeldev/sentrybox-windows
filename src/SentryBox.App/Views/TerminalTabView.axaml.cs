using Avalonia.Controls;
using Avalonia.Media;
using Porta.Pty;
using SentryBox.App.Terminal;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

/// <summary>
/// Una pestaña de terminal con xterm.js. La vista vive mientras viva la pestaña (se oculta al cambiar de pestaña),
/// así no se pierde lo que hay en pantalla.
/// </summary>
public partial class TerminalTabView : UserControl
{
    private readonly XtermView _term;
    private bool _started;
    private bool _everConnected;
    private SshTerminalTabViewModel? _ssh;
    private IPtyConnection? _local;

    public TerminalTabView()
    {
        InitializeComponent();
        var look = App.TerminalLook();
        Frame.Background = new SolidColorBrush(Color.Parse(look.Colors.Background));
        _term = new XtermView(look);
        TermHost.Child = _term;
        _term.Ready += (_, _) => Start();
        _term.Resized += (c, r) => { if (DataContext is TabViewModel tab) tab.SizeText = $"{c}×{r}"; };
        _term.Exited += OnExited;
        _term.Shortcut += OnShortcut;
        DetachedFromVisualTree += (_, _) => { _local?.Dispose(); _local = null; };
    }

    private (int Cols, int Rows) Size() => (_term.Cols, _term.Rows);

    /// <summary>La página de xterm.js ya sabe su tamaño: se abre el shell con ese tamaño.</summary>
    private async void Start()
    {
        if (_started) return;
        _started = true;
        if (DataContext is TabViewModel tab) tab.SizeText = $"{_term.Cols}×{_term.Rows}";
        switch (DataContext)
        {
            case LocalTerminalTabViewModel localTab:
                try
                {
                    _local = await LocalShell.Start(localTab.Command, _term.Cols, _term.Rows);
                    _term.Attach(_local);
                }
                catch (Exception e) { _term.WriteNotice($"\r\nNo se pudo abrir {localTab.Command.Name} ({localTab.Command.App}): {e.Message}\r\n"); }
                _term.FocusTerminal();
                break;
            case SshTerminalTabViewModel ssh:
                _ssh = ssh;
                Overlay.DataContext = ssh;
                EndBar.DataContext = ssh;
                ssh.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SshTerminalTabViewModel.ShowOverlay)) UpdateOverlay();
                };
                ssh.ConnectionReady += OnConnectionReady;
                ssh.ReconnectRequested += (_, _) => _ = ssh.Connect(Size);
                UpdateOverlay();
                _ = ssh.Connect(Size);
                break;
        }
    }

    /// <summary>Antes de la primera conexión, la tarjeta tapa la terminal (vacía). Después, si la sesión termina,
    /// el aviso va abajo y lo que quedó en pantalla se sigue viendo.</summary>
    private void UpdateOverlay()
    {
        var show = _ssh?.ShowOverlay == true;
        Overlay.IsVisible = show && !_everConnected;
        EndBar.IsVisible = show && _everConnected && _ssh?.IsConnecting != true;
        // WebView2 es una ventana nativa: nada de Avalonia se dibuja encima, por eso se oculta mientras la tarjeta está.
        TermHost.IsVisible = !Overlay.IsVisible;
    }

    private void OnConnectionReady(object? sender, SshPtyConnection connection)
    {
        _everConnected = true;
        UpdateOverlay();
        _term.Attach(connection);
        _term.FocusTerminal();
    }

    private void OnExited()
    {
        if (DataContext is SshTerminalTabViewModel) _term.WriteNotice("\r\n\x1b[90m[Sesión SSH terminada]\x1b[0m\r\n");
        else
        {
            var code = _local?.ExitCode;
            _term.WriteNotice($"\r\n\x1b[90m[Proceso terminado{(code is { } c && c != 0 ? $" con código {c}" : "")}]\x1b[0m\r\n");
        }
    }

    /// <summary>Los atajos de SentryBox siguen funcionando con el foco dentro de la terminal.</summary>
    private void OnShortcut(string key)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow w || w.DataContext is not MainViewModel vm) return;
        switch (key)
        {
            case "ctrl+shift+t": vm.NewLocalTerminal(); break;
            case "ctrl+shift+w": if (DataContext is TabViewModel tab) vm.CloseTab(tab); break;
            case "ctrl+k": w.ShowSwitcher(); break;
        }
    }

    /// <summary>Al hacerse visible (cambio de pestaña), el foco va a la terminal.</summary>
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible && _started)
            Avalonia.Threading.Dispatcher.UIThread.Post(_term.FocusTerminal);
    }
}
