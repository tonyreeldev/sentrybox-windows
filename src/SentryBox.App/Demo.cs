using SentryBox.App.ViewModels;
using SentryBox.Core;
using SentryBox.Core.Monitor;

namespace SentryBox.App;

/// <summary>
/// Modo demostración (<c>SENTRYBOX_DEMO=1</c>): servidores ficticios en una carpeta temporal, estado y monitor
/// simulados. No lee ni escribe la lista real, los ajustes ni el Administrador de credenciales, y no se conecta
/// a nada. Sirve para las capturas del README (igual que en la versión de Mac).
/// </summary>
public static class Demo
{
    public static bool Requested => Environment.GetEnvironmentVariable("SENTRYBOX_DEMO") == "1";

    public static readonly HashSet<string> Live = ["web-01", "api-02"];
    public const string Offline = "recepción";

    /// <summary>Carpeta temporal con servers.json y settings.json ficticios (la bienvenida ya vista).</summary>
    public static (string ServersPath, string SettingsPath) Prepare()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sentrybox-demo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var serversPath = Path.Combine(dir, "servers.json");
        new ServerStore(serversPath).Save(Servers());
        var settingsPath = Path.Combine(dir, "settings.json");
        var settings = new SettingsStore(settingsPath);
        settings.Save(settings.Load() with { WelcomeShown = true });
        return (serversPath, settingsPath);
    }

    public static IReadOnlyList<Server> Servers()
    {
        var deploy = new SshAccess(22, "deploy", new SshAuth.Agent());
        var admin = new SshAccess(22, "admin", new SshAuth.Agent());
        return
        [
            new(Guid.NewGuid(), "web-01", "Producción", "192.0.2.10", ServerOS.Linux, deploy, Watch: true),
            new(Guid.NewGuid(), "db-01", "Producción", "192.0.2.11", ServerOS.Linux, deploy, Watch: true),
            new(Guid.NewGuid(), "erp-win", "Producción", "192.0.2.20", ServerOS.Windows, admin,
                Rdp: new RdpAccess(User: "admin"), Watch: true),
            new(Guid.NewGuid(), "api-02", "Producción", "192.0.2.12", ServerOS.Linux, deploy),
            new(Guid.NewGuid(), "staging", "Pruebas", "198.51.100.5", ServerOS.Linux, deploy),
            new(Guid.NewGuid(), "qa-windows", "Pruebas", "198.51.100.8", ServerOS.Windows,
                Vnc: new VncAccess(HasPassword: true), Rdp: new RdpAccess(User: "qa")),
            new(Guid.NewGuid(), "nas", "Oficina", "192.0.2.30", ServerOS.Linux, admin),
            new(Guid.NewGuid(), Offline, "Oficina", "192.0.2.31", ServerOS.Windows, Vnc: new VncAccess(HasPassword: true)),
        ];
    }

    /// <summary>Todos en línea menos «recepción», con una latencia fija por servidor.</summary>
    public static async Task<bool> Probe(string host, int port)
    {
        var server = Servers().FirstOrDefault(s => s.Host == host);
        if (server is null || server.Name == Offline) return false;
        await Task.Delay(3 + Math.Abs(Seed(server.Name)) % 30);
        return true;
    }

    /// <summary>Diez minutos de historia por servidor SSH, los «en vivo» marcados y las alertas de los vigilados.</summary>
    public static void Seed(MainViewModel vm, ServerCatalog catalog)
    {
        if (vm.Monitor is null) return;
        var now = DateTimeOffset.Now;
        vm.DemoLive = catalog.Servers.Where(s => Live.Contains(s.Name)).Select(s => s.Id).ToHashSet();
        // La primera comprobación coincide con el arranque y mide latencias de cientos de ms: se repite enseguida.
        Avalonia.Threading.DispatcherTimer.RunOnce(() => _ = vm.RefreshHealthAsync(), TimeSpan.FromSeconds(2));
        foreach (var server in catalog.Servers.Where(s => s.Ssh is not null))
        {
            var samples = Enumerable.Range(0, MonitorHistory.Capacity)
                .Select(i => Sample(server, now.AddSeconds((i - (MonitorHistory.Capacity - 1)) * 5))).ToList();
            vm.Monitor.Seed(server.Id, samples, now);
            if (server.Watch)
                foreach (var s in samples.TakeLast(2)) vm.Alerts?.Handle(server, new MonitorObservation.Sample(s), s.Date);
        }
    }

    private static int Seed(string name) => name.Sum(c => c);

    public static MonitorSample Sample(Server server, DateTimeOffset date)
    {
        var t = date.ToUnixTimeMilliseconds() / 1000.0;
        var seed = Seed(server.Name);
        double Wave(double b, double amp, double period) =>
            Math.Min(99, Math.Max(1, b + amp * Math.Sin(t / period + seed) + (Random.Shared.NextDouble() * 2 - 1) * amp / 3));
        const long gb = 1_073_741_824;
        var windows = server.Os == ServerOS.Windows;
        var (cpu, ram, disk) = server.Name switch
        {
            "web-01" => (Wave(38, 14, 40), Wave(62, 4, 90), 93.0),
            "db-01" => (Wave(55, 20, 25), Wave(81, 3, 120), 71.0),
            "erp-win" => (Wave(24, 10, 35), Wave(68, 5, 100), 58.0),
            "api-02" => (Wave(17, 8, 30), Wave(44, 3, 80), 39.0),
            _ => (Wave(8, 4, 50), Wave(30, 2, 100), 47.0),
        };
        var memTotal = (windows ? 32 : 16) * gb;
        var diskTotal = (windows ? 500 : 200) * gb;
        var disks = new List<DiskUsage> { new(windows ? "C:" : "/", diskTotal, (long)(diskTotal * disk / 100)) };
        if (server.Name == "db-01") disks.Add(new DiskUsage("/var/lib/postgresql", 1000 * gb, 412 * gb));
        if (server.Name == "erp-win") disks.Add(new DiskUsage("E:", 2000 * gb, 1210 * gb));
        string[] names = windows
            ? ["sqlservr", "w3wp", "MsMpEng", "svchost", "explorer", "powershell", "lsass"]
            : ["node", "postgres", "nginx", "dockerd", "systemd", "sshd", "cron"];
        var processes = names.Select((n, i) => new ProcessUsage(400 + i * 137, n,
                Math.Max(0, cpu / (i + 2) + Random.Shared.NextDouble()), (long)(memTotal * ram / 100 / (i + 3))))
            .OrderByDescending(p => p.CpuPercent).ToList();
        return new MonitorSample(date, cpu, windows ? 8 : 4, memTotal, (long)(memTotal * ram / 100),
            windows ? null : 2, disks, windows ? null : [cpu / 25, cpu / 28, cpu / 30], 86_400 * 37 + seed * 600,
            windows ? "Microsoft Windows Server 2022 Standard" : "Ubuntu 24.04.1 LTS", processes, false);
    }
}

/// <summary>Lecturas simuladas para el modo demostración.</summary>
public sealed class DemoMonitorReader : IMonitorReader
{
    public Task<MonitorReading> Read(Server server, bool watch, CancellationToken ct) =>
        Task.FromResult(new MonitorReading(Demo.Sample(server, DateTimeOffset.Now), null));

    public void Release(Guid serverId) { }
}

/// <summary>Sin notificaciones reales en la demostración (las alertas solo se ven en la app).</summary>
public sealed class DemoNotifier : INotifier
{
    public bool Permitted => true;
    public void Post(string id, string title, string body, Guid serverId) { }
}
