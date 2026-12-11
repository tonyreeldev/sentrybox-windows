using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

public sealed record ShellOption(LocalShellKind Kind, string Label);

/// <summary>Una app o componente que SentryBox usa, y si está en este equipo.</summary>
public sealed record ComponentRow(string Name, string Detail, bool Installed)
{
    public string State => Installed ? "Instalado" : "No encontrado";
}

/// <summary>Un archivo de datos de SentryBox, con su carpeta a un clic.</summary>
public sealed class DataPathRow(string label, string path)
{
    public string Label { get; } = label;
    public string Path { get; } = path;
    public string Shown => Path.StartsWith(SshPaths.Home, StringComparison.OrdinalIgnoreCase)
        ? "~" + Path[SshPaths.Home.Length..].Replace('\\', '/') : Path;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(() =>
    {
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (System.IO.Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
    });
}

/// <summary>Ajustes (como la ventana Ajustes de la Mac, con lo que tiene sentido en Windows).</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string KofiUrl = "https://ko-fi.com/tonyreel";

    private readonly MainViewModel _main;
    private readonly Func<bool> _loginItemEnabled;
    private readonly Action<bool> _setLoginItem;

    public SettingsViewModel(MainViewModel main, string serversPath, Func<bool>? loginItemEnabled = null, Action<bool>? setLoginItem = null)
    {
        _main = main;
        _loginItemEnabled = loginItemEnabled ?? (() => Alerts.LoginItem.IsEnabled);
        _setLoginItem = setLoginItem ?? Alerts.LoginItem.Set;
        var pwsh = AppSettings.OnPath("pwsh.exe");
        ShellOptions =
        [
            new(LocalShellKind.Auto, "Automática: " + LocalTerminalTabViewModel.ShellName(new AppSettings().ShellExecutable())),
            new(LocalShellKind.Pwsh, pwsh ? "PowerShell 7" : "PowerShell 7 (no instalado)"),
            new(LocalShellKind.WindowsPowerShell, "Windows PowerShell"),
            new(LocalShellKind.Cmd, "Símbolo del sistema (cmd)"),
        ];
        _shell = ShellOptions.First(o => o.Kind == main.Settings.LocalShell);

        var look = WindowsTerminalSettings.Load();
        Appearance = look.Source == TerminalAppearance.Default.Source
            ? "No se encontró Windows Terminal: se usa la apariencia de SentryBox."
            : $"Se toma de Windows Terminal: {look.Font ?? "fuente predeterminada"}, {look.FontSizePt:0.#} pt.";

        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        Components =
        [
            new("Escritorio remoto (mstsc)", "Abre los servidores RDP", File.Exists(System.IO.Path.Combine(system, "mstsc.exe"))),
            new("Windows Terminal", "De él se toman la fuente y los colores de la terminal", WindowsTerminalSettings.FindSettings() is not null),
            new("Cliente OpenSSH de Windows", "ssh-keygen lee el comentario de una clave al importarla",
                File.Exists(System.IO.Path.Combine(system, "OpenSSH", "ssh-keygen.exe"))),
            new("Visor VNC externo (TigerVNC o RealVNC Viewer)",
                "Respaldo si un servidor usa un cifrado que el visor integrado no habla", Core.Vnc.ExternalViewers.FirstInstalled() is not null),
        ];

        DataPaths =
        [
            new("Servidores", serversPath),
            new("Ajustes", main.SettingsStore?.FilePath ?? SettingsStore.DefaultPath),
            new("Huellas SSH (known_hosts)", KnownHosts.DefaultPath),
            new("Configuración SSH", SshConfigLoader.DefaultPath),
        ];
        Version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "";
    }

    public IReadOnlyList<ShellOption> ShellOptions { get; }
    public string Appearance { get; }
    public IReadOnlyList<ComponentRow> Components { get; }
    public IReadOnlyList<DataPathRow> DataPaths { get; }
    public string Version { get; }

    private ShellOption _shell;

    public ShellOption Shell
    {
        get => _shell;
        set
        {
            if (value is null || value == _shell) return;
            _shell = value;
            _main.Settings = _main.Settings with { LocalShell = value.Kind };
            OnPropertyChanged();
        }
    }

    [ObservableProperty] public partial string? LoginError { get; private set; }

    public bool OpenAtLogin
    {
        get => _loginItemEnabled();
        set
        {
            try { _setLoginItem(value); LoginError = null; }
            catch (Exception e) { LoginError = e.Message; }
            OnPropertyChanged();
        }
    }

    public bool HasAlerts => _main.Alerts is not null;
    public bool NotificationsDisabled => _main.Alerts?.NotificationsDisabled == true;

    public bool Silenced
    {
        get => _main.Alerts?.Silenced == true;
        set
        {
            if (_main.Alerts is null) return;
            _main.Alerts.Silenced = value;
            OnPropertyChanged();
        }
    }

    /// <summary>La vista abre la bienvenida.</summary>
    public event EventHandler? WelcomeRequested;

    [RelayCommand] private void ShowWelcome() => WelcomeRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand] private static void OpenNotificationSettings() => Open("ms-settings:notifications");

    [RelayCommand] private static void OpenKofi() => Open(KofiUrl);

    public static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { /* sin navegador */ }
    }
}
