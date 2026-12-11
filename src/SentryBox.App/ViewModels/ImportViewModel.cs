using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>
/// Importar servidores de ~/.ssh/config o de otro archivo SSH (config de Tabby, clave privada o pública, .ppk de
/// PuTTY o una nota de texto), como en la versión de Mac.
/// </summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly ServerCatalog _catalog;
    private readonly Action<int> _imported;
    private readonly Func<string, int, Task<ServerOS?>> _detectOs;

    public ImportViewModel(ServerCatalog catalog, string path, Action<int> imported,
        Func<string, int, Task<ServerOS?>>? detectOs = null)
    {
        _catalog = catalog;
        _imported = imported;
        _detectOs = detectOs ?? SshBanner.Detect;
        Load(path);
    }

    public ObservableCollection<ImportRowViewModel> Rows { get; } = [];

    [ObservableProperty] public partial string SourcePath { get; private set; } = "";
    [ObservableProperty] public partial string Group { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; private set; }
    [ObservableProperty] public partial bool Missing { get; private set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "";

    public string SourceLabel => SourcePath.StartsWith(SshPaths.Home, StringComparison.OrdinalIgnoreCase)
        ? "~" + SourcePath[SshPaths.Home.Length..].Replace('\\', '/')
        : SourcePath;

    /// <summary>Config de Tabby para Windows, si está instalado.</summary>
    public static string? TabbyConfig => File.Exists(ProfileSources.Default.Tabby) ? ProfileSources.Default.Tabby : null;
    public bool HasTabby => TabbyConfig is not null;

    public bool AllSelected
    {
        get => Rows.Count > 0 && Rows.All(r => r.IsSelected);
        set
        {
            foreach (var r in Rows) r.IsSelected = value;
            OnPropertyChanged();
        }
    }

    public void Load(string path)
    {
        SourcePath = path;
        OnPropertyChanged(nameof(SourceLabel));
        Error = null;
        foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
        Rows.Clear();
        Missing = !File.Exists(path);
        if (!Missing)
        {
            var hosts = SshFileImport.Load(path);
            if (hosts.Count == 0) Error = "No encontré datos de conexión (IP, host o usuario) en ese archivo.";
            foreach (var item in ImportPlan.Make(hosts, _catalog.Servers))
            {
                var existing = item.Action.To is { } id ? _catalog.Find(id) : null;
                var row = new ImportRowViewModel(item, existing?.Name);
                row.PropertyChanged += OnRowChanged;
                Rows.Add(row);
            }
        }
        UpdateSummary();
        OnPropertyChanged(nameof(AllSelected));
    }

    /// <summary>El sistema de los nuevos se deduce del saludo SSH, todos a la vez (unos segundos como mucho).</summary>
    public async Task DetectSystems()
    {
        var pending = Rows.Where(r => r.Item.Action.Kind == ImportActionKind.New).ToList();
        await Task.WhenAll(pending.Select(async r =>
        {
            r.Detecting = true;
            var os = await _detectOs(r.Item.Host.HostName, r.Item.Host.Port);
            r.Detecting = false;
            if (os is { } detected) r.Os = detected;
        }));
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ImportRowViewModel.IsSelected)) return;
        UpdateSummary();
        OnPropertyChanged(nameof(AllSelected));
    }

    private void UpdateSummary()
    {
        var n = Rows.Count(r => r.IsSelected);
        Summary = Rows.Count == 0 ? "" : n == 1 ? "1 host seleccionado para importar" : $"{n} hosts seleccionados para importar";
        OnPropertyChanged(nameof(CanImport));
    }

    public bool CanImport => Rows.Any(r => r.IsSelected);

    /// <summary>true si se importó (la ventana se cierra).</summary>
    public bool TryImport()
    {
        var chosen = Rows.Where(r => r.IsSelected).Select(r => r.Item with { Os = r.Os }).ToList();
        if (chosen.Count == 0) return false;
        try
        {
            _catalog.Import(chosen, Group.Trim(), SshConnector.DefaultUser);
            _imported(chosen.Count);
            return true;
        }
        catch (Exception e)
        {
            Error = $"No se pudo guardar la lista: {e.Message}";
            return false;
        }
    }
}

public sealed partial class ImportRowViewModel(ImportPlanItem item, string? existingName) : ObservableObject
{
    public ImportPlanItem Item { get; } = item;
    public string Alias => Item.Host.Alias;
    public string HostPort => $"{Item.Host.HostName}:{Item.Host.Port}";
    public string User => Item.Host.User ?? "—";
    public string Identity => Item.Host.IdentityFile is { } k ? Path.GetFileName(k) : "Agente SSH";
    public string Action => Item.Action.Kind == ImportActionKind.AddSsh ? $"Añadir SSH a «{existingName}»" : "Nuevo";
    public bool IsNew => Item.Action.Kind == ImportActionKind.New;

    [ObservableProperty] public partial bool IsSelected { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OsLabel))]
    public partial ServerOS Os { get; set; } = item.Os;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OsLabel))]
    public partial bool Detecting { get; set; }

    public string OsLabel => !IsNew ? "" : Detecting ? "…" : Os == ServerOS.Windows ? "Windows" : "Linux";
}
