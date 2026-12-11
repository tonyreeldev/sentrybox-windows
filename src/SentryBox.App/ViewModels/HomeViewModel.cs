using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>Una fila de la pantalla de Inicio que lleva a un servidor o a una pestaña.</summary>
public sealed class HomeRow(string title, string detail, string icon, Action open, bool warning = false)
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public string Icon { get; } = icon;
    public bool Warning { get; } = warning;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(open);
}

/// <summary>
/// Inicio (sin servidor ni pestaña elegidos): resumen del estado, avisos, lo que necesita atención, los vigilados
/// con sus cifras y las sesiones abiertas, más los atajos para empezar.
/// </summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    [ObservableProperty] public partial string Greeting { get; private set; } = "";
    [ObservableProperty] public partial string Today { get; private set; } = "";
    [ObservableProperty] public partial int Total { get; private set; }
    [ObservableProperty] public partial int Online { get; private set; }
    [ObservableProperty] public partial int Offline { get; private set; }
    [ObservableProperty] public partial int WatchedCount { get; private set; }
    [ObservableProperty] public partial bool HasServers { get; private set; }

    public ObservableCollection<HomeRow> Alerts { get; } = [];
    public ObservableCollection<HomeRow> Attention { get; } = [];
    public ObservableCollection<ServerItemViewModel> Watched { get; } = [];
    public ObservableCollection<HomeRow> Sessions { get; } = [];

    public bool HasOffline => Offline > 0;
    public bool HasAlerts => Alerts.Count > 0;
    public bool HasAttention => Attention.Count > 0;
    public bool HasWatched => Watched.Count > 0;
    public bool HasSessions => Sessions.Count > 0;
    /// <summary>Hay servidores y todo responde: se dice en vez de dejar el hueco vacío.</summary>
    public bool AllGood => HasServers && !HasAlerts && !HasAttention;

    public static string GreetingFor(DateTime now) => now.Hour switch
    {
        < 6 => "Buenas noches",
        < 12 => "Buenos días",
        < 20 => "Buenas tardes",
        _ => "Buenas noches",
    };

    public void Refresh(IReadOnlyList<Server> servers, Func<Server, ServerStatus> status, Func<Server, ServerMonitorViewModel?> monitor,
        IEnumerable<(Server Server, string Text)> alerts, IEnumerable<TabViewModel> tabs,
        Action<Server> showServer, Action<TabViewModel> showTab, DateTime now)
    {
        Greeting = GreetingFor(now);
        var date = now.ToString("dddd, d 'de' MMMM", Es);
        Today = char.ToUpper(date[0], Es) + date[1..];
        Total = servers.Count;
        Online = servers.Count(s => status(s).IsOnline);
        Offline = servers.Count(s => status(s) == ServerStatus.Offline);
        HasServers = servers.Count > 0;

        Alerts.Clear();
        foreach (var (server, text) in alerts)
            Alerts.Add(new HomeRow(server.Name, text, Icons.Error, () => showServer(server), warning: true));

        Attention.Clear();
        foreach (var s in servers.Where(s => status(s) == ServerStatus.Offline).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            Attention.Add(new HomeRow(s.Name, $"No responde · {s.Host}", Icons.CloudOff, () => showServer(s), warning: true));

        Watched.Clear();
        foreach (var s in servers.Where(s => s.Watch && s.Ssh is not null).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            Watched.Add(new ServerItemViewModel(s, status(s), monitor(s)));
        WatchedCount = Watched.Count;

        Sessions.Clear();
        foreach (var t in tabs)
            Sessions.Add(new HomeRow(t.Title, t.Badge switch
            {
                "LOCAL" => "Terminal local",
                "SFTP" => "Archivos (SFTP)",
                "VNC" => "Pantalla remota (VNC)",
                _ => "Terminal SSH",
            }, t.Icon, () => showTab(t)));

        OnPropertyChanged(nameof(HasOffline));
        OnPropertyChanged(nameof(HasAlerts));
        OnPropertyChanged(nameof(HasAttention));
        OnPropertyChanged(nameof(HasWatched));
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(AllGood));
    }
}
