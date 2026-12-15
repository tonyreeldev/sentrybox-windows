using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SentryBox.App.ViewModels;
using SentryBox.App.Views;
using SentryBox.Core;

namespace SentryBox.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    private Alerts.AppTray? _tray;

    /// <summary>Fuente y colores de cada terminal nueva: los del perfil de Windows Terminal elegido en Ajustes
    /// (se leen al abrir la pestaña, así un cambio vale sin reiniciar).</summary>
    public static Func<TerminalAppearance> TerminalLook { get; set; } = () => OperatingSystem.IsWindows()
        ? WindowsTerminalSettings.Load() : TerminalAppearance.Default;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // En Windows, el Administrador de credenciales. En otro sistema (desarrollo en la Mac),
            // solo en memoria: nada se escribe en disco y se pierde al cerrar.
            // Tight con JPEG (calidad automática en redes lentas, o «Rápida»): lo decodifica Skia.
            Core.Vnc.TightDecoder.JpegDecoder = JpegDecoder.Decode;
            var demo = Demo.Requested;
            string? demoSettings = null;
            ISecretStore secrets = OperatingSystem.IsWindows() && !demo ? new WindowsCredentialStore() : new MemorySecretStore();
            var serversPath = Environment.GetEnvironmentVariable("SENTRYBOX_SERVERS") is { Length: > 0 } path ? path : ServerStore.DefaultPath;
            if (demo) (serversPath, demoSettings) = Demo.Prepare();
            var catalog = new ServerCatalog(new ServerStore(serversPath), secrets);
            var connector = new SshConnector(new KnownHosts(KnownHosts.DefaultPath), secrets,
                () => catalog.Servers, () => SshConfigLoader.Load(SshConfigLoader.DefaultPath));
            var notifier = OperatingSystem.IsWindows() && !demo ? new Alerts.WindowsNotifier() : null;
            var vm = new MainViewModel(catalog, secretsAreTemporary: !OperatingSystem.IsWindows() && !demo,
                probe: demo ? Demo.Probe : null, pool: new SshSessionPool(connector),
                notifier: demo ? new DemoNotifier() : notifier, monitorReader: demo ? new DemoMonitorReader() : null)
                { SettingsStore = new SettingsStore(demoSettings ?? SettingsStore.DefaultPath), IsDemo = demo,
                DeferHomeRefresh = true };
            var updates = new Update.UpdatesViewModel(vm, Update.UpdatesViewModel.CreateDefault());
            vm.Updates = updates;
            var window = new MainWindow { DataContext = vm, ServersPath = serversPath };
            TerminalLook = vm.TerminalLook;
            // La primera vez: bienvenida (una sola vez por arranque, aunque la ventana se oculte y vuelva).
            var welcomeChecked = false;
            window.Opened += (_, _) =>
            {
                if (welcomeChecked) return;
                welcomeChecked = true;
                if (!vm.Settings.WelcomeShown) _ = window.ShowWelcome();
            };
            // Con servidores vigilados la app sigue en la bandeja al cerrar la ventana; «Salir» la cierra de verdad.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            void Reveal()
            {
                window.Show();
                if (window.WindowState == Avalonia.Controls.WindowState.Minimized) window.WindowState = Avalonia.Controls.WindowState.Normal;
                window.Activate();
            }
            // Al salir de verdad: si hay una versión descargada, se instala cuando SentryBox termine.
            var relaunch = false;
            desktop.Exit += (_, _) => updates.InstallOnExit(relaunch);
            void Quit()
            {
                window.ExitRequested = true;
                vm.Shutdown();
                window.Close();
                desktop.Shutdown();
            }
            window.Closed += (_, _) => { if (window.ExitRequested || !vm.HasWatched) desktop.Shutdown(); };
            _tray = new Alerts.AppTray(this, vm, Reveal, Quit);
            void RestartToUpdate() { relaunch = true; Quit(); }
            updates.RestartRequested += RestartToUpdate;
            window.RestartToUpdateRequested += RestartToUpdate;
            if (notifier is not null) notifier.OnOpen = id => { Reveal(); vm.Reveal(id); };
            vm.Start();
            updates.Start();
            if (demo) Demo.Seed(vm, catalog);
            // Al iniciar sesión (entrada «Run»): solo la bandeja, si hay algo que vigilar.
            if (desktop.Args?.Contains(Alerts.LoginItem.BackgroundArg) != true || !vm.HasWatched)
                desktop.MainWindow = window;
            // Para capturas y pruebas manuales: abrir con un servidor ya elegido.
            if (Environment.GetEnvironmentVariable("SENTRYBOX_SELECT") is { Length: > 0 } name)
                vm.SelectByName(name);
            if (Environment.GetEnvironmentVariable("SENTRYBOX_OPEN") == "local") vm.NewLocalTerminal();
            if (Environment.GetEnvironmentVariable("SENTRYBOX_OPEN") == "vnc") window.Opened += (_, _) => vm.OpenVnc();
            if (Environment.GetEnvironmentVariable("SENTRYBOX_OPEN") == "files") window.Opened += (_, _) => vm.OpenFiles();
            if (Environment.GetEnvironmentVariable("SENTRYBOX_OPEN") is "ssh" or "ssh-detail") window.Opened += (_, _) => vm.OpenTerminal();
            // Terminal abierta y, a los 6 s, el detalle del servidor (para ver el monitor en capturas).
            if (Environment.GetEnvironmentVariable("SENTRYBOX_OPEN") == "ssh-detail")
                Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (vm.Selected is { } s) vm.ShowDetails(s); }, TimeSpan.FromSeconds(6));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
