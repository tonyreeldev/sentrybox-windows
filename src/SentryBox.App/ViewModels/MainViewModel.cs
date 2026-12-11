using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>Estado de la ventana principal: lista, filtros, selección, estado en línea. Equivale a AppModel en Mac.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ServerCatalog _catalog;
    private readonly HealthCheck.Probe? _probe;
    private readonly Dictionary<Guid, ServerHealth> _health = [];
    private Guid? _selectedId;

    public MainViewModel(ServerCatalog catalog, bool secretsAreTemporary = false, HealthCheck.Probe? probe = null)
    {
        _catalog = catalog;
        _probe = probe;
        SecretsNotice = secretsAreTemporary ? "Modo desarrollo: las contraseñas se guardan solo en memoria." : null;
        Chips = [.. Enum.GetValues<ProtocolFilter>().Select(f => new FilterChipViewModel(f, this))];
        Chips[0].IsSelected = true;
    }

    public ObservableCollection<object> Entries { get; } = [];
    public IReadOnlyList<FilterChipViewModel> Chips { get; }
    public IReadOnlyList<StatusFilter> StatusOptions { get; } = Enum.GetValues<StatusFilter>();
    public string? SecretsNotice { get; }

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial ProtocolFilter ProtocolFilter { get; set; }
    [ObservableProperty] public partial StatusFilter StatusFilter { get; set; }
    [ObservableProperty] public partial ServerItemViewModel? Selected { get; private set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? EmptyMessage { get; private set; }
    [ObservableProperty] public partial bool ConfirmingDelete { get; private set; }

    partial void OnSearchChanged(string value) => Rebuild();
    partial void OnStatusFilterChanged(StatusFilter value) => Rebuild();
    partial void OnProtocolFilterChanged(ProtocolFilter value)
    {
        foreach (var c in Chips) c.IsSelected = c.Filter == value;
        Rebuild();
    }

    /// <summary>Lo elegido en la lista; los encabezados de grupo no se pueden elegir.</summary>
    public object? SelectedEntry
    {
        get => Selected;
        set
        {
            if (value is not ServerItemViewModel item) { OnPropertyChanged(); return; }
            _selectedId = item.Server.Id;
            Selected = item;
            ConfirmingDelete = false;
            OnPropertyChanged();
        }
    }

    public void SelectByName(string name)
    {
        if (Entries.OfType<ServerItemViewModel>().FirstOrDefault(i => i.Name == name) is { } item) SelectedEntry = item;
    }

    public void Load()
    {
        try { _catalog.Load(); Error = null; }
        catch (Exception e) { Error = $"No se pudo leer la lista de servidores: {e.Message}"; }
        Rebuild();
    }

    /// <summary>Al abrir la ventana: lee la lista y comprueba el estado ahora y cada 30 s.</summary>
    public void Start()
    {
        Load();
        _ = RefreshHealthAsync();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += async (_, _) => await RefreshHealthAsync();
        timer.Start();
    }

    private ServerStatus StatusOf(Server s) => ServerStatus.From(_health.GetValueOrDefault(s.Id), sessionOpen: false);

    private void Rebuild()
    {
        var all = _catalog.Servers;
        var groups = ServerFilter.Apply(all, Search, ProtocolFilter, StatusFilter, StatusOf);
        Entries.Clear();
        ServerItemViewModel? selected = null;
        foreach (var g in groups)
        {
            Entries.Add(new GroupHeaderViewModel(g.Group, g.Servers.Count, g.Servers.Count(s => StatusOf(s).IsOnline)));
            foreach (var s in g.Servers)
            {
                var item = new ServerItemViewModel(s, StatusOf(s));
                if (s.Id == _selectedId) selected = item;
                Entries.Add(item);
            }
        }
        // La selección se mantiene aunque el filtro la oculte; desaparece si se borró el servidor.
        var stillThere = _selectedId is { } id ? _catalog.Find(id) : null;
        Selected = selected ?? (stillThere is null ? null : new ServerItemViewModel(stillThere, StatusOf(stillThere)));
        if (stillThere is null) _selectedId = null;
        OnPropertyChanged(nameof(SelectedEntry));

        foreach (var c in Chips) c.Count = ServerFilter.Count(all, c.Filter);
        var online = all.Count(s => StatusOf(s).IsOnline);
        Summary = (all.Count == 1 ? "1 servidor" : $"{all.Count} servidores") + (online > 0 ? $" · {online} en línea" : "");
        EmptyMessage = Entries.Count > 0 ? null
            : all.Count == 0 ? "Todavía no hay servidores. Agrega uno con «Nuevo»."
            : "Ningún servidor coincide con la búsqueda o los filtros.";
    }

    /// <summary>Prueba todos los servidores a la vez (cada 30 s desde la ventana).</summary>
    public async Task RefreshHealthAsync()
    {
        var servers = _catalog.Servers.ToList();
        var results = await Task.WhenAll(servers.Select(s => HealthCheck.Check(s, _probe)));
        for (var i = 0; i < servers.Count; i++) _health[servers[i].Id] = results[i];
        Rebuild();
    }

    private async Task RefreshHealthAsync(Server server)
    {
        _health[server.Id] = await HealthCheck.Check(server, _probe);
        Rebuild();
    }

    public ServerFormViewModel CreateForm(NewServerKind kind) =>
        new(ServerDraft.New(kind), kind switch
        {
            NewServerKind.WindowsVnc => "Nuevo servidor · Windows (VNC)",
            NewServerKind.WindowsRdp => "Nuevo servidor · Windows (RDP)",
            _ => "Nuevo servidor · Linux (SSH)",
        }, Save);

    public ServerFormViewModel? CreateEditForm() =>
        Selected is { } item ? new ServerFormViewModel(ServerDraft.From(item.Server), "Editar servidor", Save) : null;

    private void Save(Server server, string? sshPassword, string? vncPassword)
    {
        _catalog.Save(server, sshPassword, vncPassword);
        _selectedId = server.Id;
        _health.Remove(server.Id);
        Rebuild();
        _ = RefreshHealthAsync(server);
    }

    [RelayCommand] private void RequestDelete() => ConfirmingDelete = Selected is not null;
    [RelayCommand] private void CancelDelete() => ConfirmingDelete = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        ConfirmingDelete = false;
        if (Selected is not { } item) return;
        try
        {
            _catalog.Delete(item.Server.Id);
            _health.Remove(item.Server.Id);
            Error = null;
        }
        catch (Exception e) { Error = $"No se pudo borrar: {e.Message}"; }
        Rebuild();
    }

    [RelayCommand] private Task Refresh() => RefreshHealthAsync();
}

public sealed partial class FilterChipViewModel(ProtocolFilter filter, MainViewModel owner) : ObservableObject
{
    public ProtocolFilter Filter { get; } = filter;
    public string Label { get; } = filter.Label();
    [ObservableProperty] public partial int Count { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    [RelayCommand]
    public void Select()
    {
        owner.ProtocolFilter = Filter;
        IsSelected = true; // un clic en la ficha ya elegida no la apaga
    }
}

public sealed class GroupHeaderViewModel(string title, int count, int online)
{
    public string Title { get; } = title;
    public string Detail { get; } = online > 0 ? $"{online}/{count}" : $"{count}";
}

public sealed class ServerItemViewModel(Server server, ServerStatus status)
{
    public Server Server { get; } = server;
    public string Name => Server.Name;
    public string Host => Server.Host;
    public string OsLabel => Server.Os == ServerOS.Windows ? "Windows" : "Linux";
    public bool HasSsh => Server.Ssh is not null;
    public bool HasVnc => Server.Vnc is not null;
    public bool HasRdp => Server.Rdp is not null;
    public bool Watch => Server.Watch;
    public bool IsOnline => status.IsOnline;
    public bool IsOffline => status == ServerStatus.Offline;
    public string StatusLabel => status.Label;

    /// <summary>Líneas del detalle: un acceso por línea.</summary>
    public IReadOnlyList<string> Accesses => [
        .. Server.Ssh is { } ssh
            ? [$"SSH  {ssh.User}@{Server.Host}:{ssh.Port}  ·  {AuthLabel(ssh.Auth)}" + (ssh.ProxyJump is { } j ? $"  ·  vía {j}" : "")]
            : Array.Empty<string>(),
        .. Server.Vnc is { } vnc
            ? [$"VNC  {Server.Host}:{vnc.Port}" + (vnc.HasPassword ? "  ·  con contraseña" : "")]
            : Array.Empty<string>(),
        .. Server.Rdp is { } rdp
            ? [$"RDP  {(rdp.User is { } u ? u + "@" : "")}{Server.Host}:{rdp.Port}" +
               (rdp.Width is { } w ? $"  ·  {w}×{rdp.Height}" : "") + (rdp.ShareDrives ? "  ·  comparte unidades" : "")]
            : Array.Empty<string>(),
    ];

    private static string AuthLabel(SshAuth auth) => auth switch
    {
        SshAuth.Password => "contraseña",
        SshAuth.Key k => $"clave {Path.GetFileName(k.Path)}",
        _ => "agente SSH",
    };
}
