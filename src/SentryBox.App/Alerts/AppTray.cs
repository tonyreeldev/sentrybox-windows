using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using SentryBox.App.ViewModels;
using SentryBox.Core;
using SentryBox.Core.Monitor;

namespace SentryBox.App.Alerts;

/// <summary>
/// Ícono en la bandeja (junto al reloj) mientras haya servidores vigilados: su estado, los avisos activos,
/// «Abrir SentryBox», «Silenciar avisos», «Abrir al iniciar sesión» y «Salir». Equivale a la barra de menús de la Mac.
/// </summary>
public sealed class AppTray : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly Action _reveal;
    private readonly Action _quit;
    private readonly TrayIcon _tray;
    private readonly WindowIcon _normal;
    private readonly WindowIcon _alert;
    private readonly DispatcherTimer _timer;
    private string _lastMenu = "";

    public AppTray(Application app, MainViewModel vm, Action reveal, Action quit)
    {
        _vm = vm;
        _reveal = reveal;
        _quit = quit;
        _normal = new WindowIcon(AssetLoader.Open(new Uri("avares://SentryBox/Assets/SentryBox.ico")));
        _alert = new WindowIcon(AssetLoader.Open(new Uri("avares://SentryBox/Assets/SentryBox-alert.ico")));
        _tray = new TrayIcon { Icon = _normal, ToolTipText = "SentryBox", IsVisible = false, Menu = new NativeMenu() };
        _tray.Clicked += (_, _) => _reveal();
        TrayIcon.SetIcons(app, [_tray]);
        vm.WatchChanged += Update;
        // Las edades («hace N min») y los servidores vigilados cambian sin evento: repaso cada 10 s.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        Update();
    }

    public void Update()
    {
        var watched = _vm.WatchedServers;
        _tray.IsVisible = watched.Count > 0;
        if (watched.Count == 0) return;
        var alerts = _vm.Alerts;
        var hasAlerts = alerts?.HasActive == true;
        _tray.Icon = hasAlerts ? _alert : _normal;
        var now = DateTimeOffset.Now;
        var rows = alerts?.Rows(watched) ?? [];
        _tray.ToolTipText = hasAlerts
            ? $"SentryBox · {(rows.Count == 1 ? "1 aviso" : $"{rows.Count} avisos")}"
            : $"SentryBox · vigilando {(watched.Count == 1 ? "1 servidor" : $"{watched.Count} servidores")}";

        var lines = watched.Select(s => $"{Mark(s)}  {s.Name}  —  {Status(s, now)}").ToList();
        var alertLines = rows.Select(r => $"{r.Server.Name} · {AlertText.MenuLine(r.Alert, now)}").ToList();
        // Reconstruir el menú solo si cambió (si está abierto, no se cierra a cada lectura).
        var signature = string.Join("\n", lines.Concat(alertLines)) + alerts?.Silenced + alerts?.NotificationsDisabled + LoginItem.IsEnabled;
        if (signature == _lastMenu) return;
        _lastMenu = signature;

        var menu = new NativeMenu();
        menu.Add(new NativeMenuItem("SentryBox") { IsEnabled = false });
        for (var i = 0; i < watched.Count; i++)
        {
            var id = watched[i].Id;
            var item = new NativeMenuItem(lines[i]);
            item.Click += (_, _) => { _reveal(); _vm.Reveal(id); };
            menu.Add(item);
        }
        if (alertLines.Count > 0)
        {
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(new NativeMenuItem("Avisos activos") { IsEnabled = false });
            foreach (var (row, text) in rows.Zip(alertLines))
            {
                var id = row.Server.Id;
                var item = new NativeMenuItem("⚠  " + text);
                item.Click += (_, _) => { _reveal(); _vm.Reveal(id); };
                menu.Add(item);
            }
        }
        if (alerts?.NotificationsDisabled == true)
            menu.Add(new NativeMenuItem("Notificaciones desactivadas en Configuración de Windows") { IsEnabled = false });
        menu.Add(new NativeMenuItemSeparator());
        var open = new NativeMenuItem("Abrir SentryBox");
        open.Click += (_, _) => _reveal();
        menu.Add(open);
        if (alerts is not null)
        {
            var silence = new NativeMenuItem("Silenciar avisos") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = alerts.Silenced };
            silence.Click += (_, _) => { alerts.Silenced = !alerts.Silenced; Update(); };
            menu.Add(silence);
        }
        var login = new NativeMenuItem("Abrir al iniciar sesión") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = LoginItem.IsEnabled };
        login.Click += (_, _) =>
        {
            try { LoginItem.Set(!LoginItem.IsEnabled); } catch { /* sin permiso en el registro: queda como estaba */ }
            Update();
        };
        menu.Add(login);
        if (_vm.Updates is { CanUpdate: true } updates)
        {
            var check = new NativeMenuItem("Buscar actualizaciones…");
            check.Click += (_, _) => { _reveal(); _ = updates.CheckAndReport(); };
            menu.Add(check);
        }
        menu.Add(new NativeMenuItemSeparator());
        var quit = new NativeMenuItem("Salir de SentryBox");
        quit.Click += (_, _) => _quit();
        menu.Add(quit);
        _tray.Menu = menu;
    }

    private string Mark(Server s)
    {
        if (_vm.Alerts?.Active.ContainsKey(s.Id) == true) return "⚠";
        return _vm.Monitor?.State(s.Id).Kind == MonitorStateKind.Live ? "●" : "○";
    }

    private string Status(Server s, DateTimeOffset now)
    {
        if (_vm.Alerts?.Active.TryGetValue(s.Id, out var a) == true && a.TryGetValue(AlertKind.Unreachable, out var u))
            return AlertText.MenuLine(u, now);
        var state = _vm.Monitor?.State(s.Id);
        if (state?.Kind == MonitorStateKind.Error) return state.Message ?? "error";
        if (_vm.Monitor?.History(s.Id)?.Latest is { } x)
            return $"CPU {MonitorFormat.Percent(x.CpuPercent)} · RAM {MonitorFormat.Percent(x.MemPercent)}" +
                   (x.FullestDisk is { } d ? $" · Disco {MonitorFormat.Percent(d.Percent)}" : "");
        return "esperando datos…";
    }

    public void Dispose()
    {
        _timer.Stop();
        _tray.IsVisible = false;
        _tray.Dispose();
    }
}
