using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SentryBox.App.ViewModels;
using SentryBox.App.Views;
using SentryBox.Core;

namespace SentryBox.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // En Windows, el Administrador de credenciales. En otro sistema (desarrollo en la Mac),
            // solo en memoria: nada se escribe en disco y se pierde al cerrar.
            ISecretStore secrets = OperatingSystem.IsWindows() ? new WindowsCredentialStore() : new MemorySecretStore();
            var catalog = new ServerCatalog(new ServerStore(
                Environment.GetEnvironmentVariable("SENTRYBOX_SERVERS") is { Length: > 0 } path ? path : ServerStore.DefaultPath), secrets);
            var vm = new MainViewModel(catalog, secretsAreTemporary: !OperatingSystem.IsWindows());
            desktop.MainWindow = new MainWindow { DataContext = vm };
            vm.Start();
            // Para capturas y pruebas manuales: abrir con un servidor ya elegido.
            if (Environment.GetEnvironmentVariable("SENTRYBOX_SELECT") is { Length: > 0 } name)
                vm.SelectByName(name);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
