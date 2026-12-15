using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Views;

public partial class MainWindow : Window, IImmersiveHost
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control) { ShowSwitcher(); e.Handled = true; }
            if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control) { ShowSettings(); e.Handled = true; }
        };
        // Ctrl+Mayús+T (como Windows Terminal): se atrapa antes de que llegue a la terminal.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.T && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                Vm.NewLocalTerminal();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Inicio solo vigila mientras se ve: oculta en la bandeja o minimizada no cuenta.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) UpdateVisible();
        };
        Opened += (_, _) =>
        {
            var prompts = new DialogPrompts(this);
            Vm.Prompts = prompts;
            Vm.VncPrompts = prompts;
        };
        Closing += (_, e) =>
        {
            // Con servidores vigilados, cerrar la ventana la oculta: sigue vigilando desde la bandeja.
            if (!ExitRequested && Vm.HasWatched)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            Vm.Shutdown();
        };
    }

    private void OnImport(object? sender, RoutedEventArgs e) =>
        _ = new ImportWindow { DataContext = Vm.CreateImport() }.ShowDialog(this);

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        Vm.OpenDefault();
    }

    private void OnCardVnc(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } item) return;
        Vm.SelectedEntry = item;
        Vm.OpenVnc();
    }

    private void OnCardRdp(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } item) return;
        Vm.SelectedEntry = item;
        Vm.OpenRdp();
    }

    private void OnTabPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TabViewModel tab }) Vm.SelectedTab = tab;
    }

    private static ServerItemViewModel? CardOf(object? sender) => (sender as Control)?.DataContext as ServerItemViewModel;

    private void OnCardTerminal(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) Vm.OpenTerminalFor(item);
    }

    private void OnCardFiles(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) Vm.OpenFilesFor(item.Server);
    }

    private void OnCardPeek(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) _ = Vm.ToggleQuickMonitor(item.Server);
        e.Handled = true;
    }

    private void OnCardConnect(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) Vm.GoToServer(item.Server, connect: true);
        e.Handled = true;
    }

    /// <summary>Menú de protocolo: al elegir, se cierra.</summary>
    private void OnProtocolPicked(object? sender, RoutedEventArgs e)
    {
        ProtocolButton.Flyout?.Hide();
    }

    private void OnCardDetails(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) Vm.ShowDetails(item);
    }

    private void OnCardEdit(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } item) return;
        Vm.SelectedEntry = item;
        if (Vm.CreateEditForm() is { } form) _ = ShowForm(form);
    }

    private void OnCardRefresh(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } item) Vm.SelectedEntry = item;
        Vm.RefreshCommand.Execute(null);
    }

    private void OnCardDelete(object? sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } item) return;
        Vm.ShowDetails(item);
        Vm.RequestDeleteCommand.Execute(null);
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    private void UpdateVisible()
    {
        if (DataContext is MainViewModel vm) vm.WindowVisible = IsVisible && WindowState != WindowState.Minimized;
    }

    private void OnNewLinux(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.LinuxSsh));
    private void OnNewVnc(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.WindowsVnc));
    private void OnNewRdp(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.WindowsRdp));

    private void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (Vm.CreateEditForm() is { } form) _ = ShowForm(form);
    }

    private Task ShowForm(ServerFormViewModel form) =>
        new ServerFormWindow { DataContext = form }.ShowDialog(this);

    private WindowState _beforeImmersive = WindowState.Normal;

    public bool Immersive { get; private set; }

    /// <summary>Pantalla completa de verdad para la pantalla remota: sin pestañas, sin lista, todo el monitor.</summary>
    public void SetImmersive(bool on)
    {
        if (on == Immersive) return;
        Immersive = on;
        TopBar.IsVisible = !on;
        Sidebar.IsVisible = !on;
        Body.ColumnDefinitions[0].Width = on ? new GridLength(0) : new GridLength(320);
        if (on)
        {
            _beforeImmersive = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
        }
        else WindowState = _beforeImmersive;
        ImmersiveChanged?.Invoke(on);
    }

    public event Action<bool>? ImmersiveChanged;

    /// <summary>Ctrl+K desde la terminal (xterm.js tiene el foco del teclado).</summary>
    public void FocusSearch() => SearchBox.Focus();

    /// <summary>Dónde están los servidores (se muestra en Ajustes › Datos).</summary>
    public string ServersPath { get; set; } = ServerStore.DefaultPath;

    private void OnSettings(object? sender, RoutedEventArgs e) => ShowSettings();

    private void OnHomePressed(object? sender, Avalonia.Input.PointerPressedEventArgs e) => Vm.GoHome();
    public void NewTerminal() => Vm.NewLocalTerminal();
    public void Import() => OnImport(null, new RoutedEventArgs());
    public void NewServer(NewServerKind kind) => _ = ShowForm(Vm.CreateForm(kind));

    /// <summary>Píldora «SentryBox X lista»: reinicia e instala la versión descargada.</summary>
    public void RestartToUpdate() => RestartToUpdateRequested?.Invoke();
    public event Action? RestartToUpdateRequested;

    private SettingsWindow? _settings;

    public void ShowSettings()
    {
        if (_settings is not null) { _settings.Activate(); return; }
        var vm = new SettingsViewModel(Vm, ServersPath);
        _settings = new SettingsWindow { DataContext = vm };
        vm.WelcomeRequested += (_, _) => _ = ShowWelcome(_settings);
        _settings.Closed += (_, _) => _settings = null;
        _ = _settings.ShowDialog(this);
    }

    /// <summary>Bienvenida: la primera vez que se abre la ventana, y desde Ajustes.</summary>
    public async Task ShowWelcome(Window? owner = null)
    {
        await new WelcomeWindow().ShowDialog(owner ?? this);
        if (!Vm.Settings.WelcomeShown) Vm.Settings = Vm.Settings with { WelcomeShown = true };
    }

    private QuickSwitcherWindow? _switcher;

    /// <summary>Ctrl+K: selector rápido de servidores (una sola ventana a la vez).</summary>
    public void ShowSwitcher()
    {
        if (_switcher is not null) { _switcher.Activate(); return; }
        _switcher = new QuickSwitcherWindow { DataContext = Vm.CreateSwitcher() };
        _switcher.Closed += (_, _) => _switcher = null;
        _ = _switcher.ShowDialog(this);
    }

    private void OnSortCpu(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ServerMonitorViewModel m }) m.SortByRam = false;
    }

    private void OnSortRam(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ServerMonitorViewModel m }) m.SortByRam = true;
    }

    /// <summary>«Salir de SentryBox» (bandeja): cerrar de verdad aunque haya servidores vigilados.</summary>
    public bool ExitRequested { get; set; }
}
