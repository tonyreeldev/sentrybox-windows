using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>El formulario de servidor: campos editables sobre un <see cref="ServerDraft"/>.</summary>
public sealed partial class ServerFormViewModel(
    ServerDraft draft, string title, Action<Server, string?, string?> save) : ObservableObject
{
    public string Title { get; } = title;
    public bool IsEditing => draft.Original is not null;
    public string PasswordHint => IsEditing ? "Vacía = se mantiene la guardada" : "";
    public string SecretsHint => OperatingSystem.IsWindows()
        ? "Las contraseñas se guardan en el Administrador de credenciales de Windows."
        : "Modo desarrollo: las contraseñas se guardan solo en memoria.";

    public IReadOnlyList<ServerOS> OsOptions { get; } = Enum.GetValues<ServerOS>();
    public IReadOnlyList<SshAuthKind> AuthOptions { get; } = Enum.GetValues<SshAuthKind>();
    public IReadOnlyList<RdpSize> RdpSizeOptions { get; } = Enum.GetValues<RdpSize>();

    /// <summary>Grupos ya usados por otros servidores, para elegirlos de la lista (también se puede escribir uno nuevo).</summary>
    public IReadOnlyList<string> GroupOptions { get; init; } = [];

    [ObservableProperty] public partial string? Error { get; private set; }

    public string Name { get => draft.Name; set => Set(draft.Name, value, v => draft.Name = v); }
    public string Group { get => draft.Group; set => Set(draft.Group, value, v => draft.Group = v); }
    public string Host { get => draft.Host; set => Set(draft.Host, value, v => draft.Host = v); }
    public ServerOS Os { get => draft.Os; set => Set(draft.Os, value, v => draft.Os = v); }
    public bool Watch { get => draft.Watch; set => Set(draft.Watch, value, v => draft.Watch = v); }

    public bool UseSsh { get => draft.UseSsh; set => Set(draft.UseSsh, value, v => draft.UseSsh = v); }
    public string SshPort { get => draft.SshPort; set => Set(draft.SshPort, value, v => draft.SshPort = v); }
    public string SshUser { get => draft.SshUser; set => Set(draft.SshUser, value, v => draft.SshUser = v); }
    public SshAuthKind AuthKind
    {
        get => draft.AuthKind;
        set
        {
            Set(draft.AuthKind, value, v => draft.AuthKind = v);
            OnPropertyChanged(nameof(UsesPassword));
            OnPropertyChanged(nameof(UsesKey));
        }
    }
    public bool UsesPassword => draft.AuthKind == SshAuthKind.Password;
    public bool UsesKey => draft.AuthKind == SshAuthKind.Key;
    public string KeyPath { get => draft.KeyPath; set => Set(draft.KeyPath, value, v => draft.KeyPath = v); }
    public string SshPassword { get => draft.SshPassword; set => Set(draft.SshPassword, value, v => draft.SshPassword = v); }
    public string ProxyJump { get => draft.ProxyJump; set => Set(draft.ProxyJump, value, v => draft.ProxyJump = v); }

    public bool UseVnc { get => draft.UseVnc; set => Set(draft.UseVnc, value, v => draft.UseVnc = v); }
    public string VncPort { get => draft.VncPort; set => Set(draft.VncPort, value, v => draft.VncPort = v); }
    public string VncPassword { get => draft.VncPassword; set => Set(draft.VncPassword, value, v => draft.VncPassword = v); }
    public string VncUser { get => draft.VncUser; set => Set(draft.VncUser, value, v => draft.VncUser = v); }

    public bool UseRdp { get => draft.UseRdp; set => Set(draft.UseRdp, value, v => draft.UseRdp = v); }
    public string RdpPort { get => draft.RdpPort; set => Set(draft.RdpPort, value, v => draft.RdpPort = v); }
    public string RdpUser { get => draft.RdpUser; set => Set(draft.RdpUser, value, v => draft.RdpUser = v); }
    public RdpSize RdpSize { get => draft.RdpSize; set => Set(draft.RdpSize, value, v => draft.RdpSize = v); }
    public bool RdpShareDrives { get => draft.RdpShareDrives; set => Set(draft.RdpShareDrives, value, v => draft.RdpShareDrives = v); }

    private void Set<T>(T current, T value, Action<T> assign, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        OnPropertyChanged(name);
    }

    // ── Cargar desde archivo ──

    /// <summary>Hosts del archivo elegido cuando trae varios: se elige cuál cargar.</summary>
    public ObservableCollection<ImportedHost> FileHosts { get; } = [];
    public bool HasFileHosts => FileHosts.Count > 0;
    [ObservableProperty] public partial string FileName { get; private set; } = "";
    [ObservableProperty] public partial string? LoadedFrom { get; private set; }

    /// <summary>«Cargar desde archivo…»: config de OpenSSH o Tabby, clave, .ppk o nota.</summary>
    public void LoadFromFile(string path, ProfileSources? sources = null)
    {
        FileName = SshPaths.Abbreviate(path);
        LoadedFrom = null;
        FileHosts.Clear();
        var hosts = SshFileImport.Load(path, sources);
        switch (hosts.Count)
        {
            case 0:
                Error = $"No encontré datos de conexión (IP, host o usuario) en {FileName}.";
                break;
            case 1:
                Apply(hosts[0]);
                break;
            default:
                Error = null;
                // Si el nombre o el host ya escritos coinciden con un bloque, se carga ese directamente.
                var typed = new[] { Name.Trim(), Host.Trim() }.Where(t => t.Length > 0).ToList();
                if (hosts.FirstOrDefault(h => typed.Contains(h.Alias) || typed.Contains(h.HostName)) is { } match) Apply(match);
                else foreach (var h in hosts) FileHosts.Add(h);
                break;
        }
        OnPropertyChanged(nameof(HasFileHosts));
    }

    /// <summary>Al elegir una clave: se completa lo que falte con lo que se sepa de ella (comentario, perfiles que la usan).</summary>
    public void KeyChosen(string path, ProfileSources? sources = null)
    {
        KeyPath = SshPaths.Abbreviate(path);
        FileName = KeyPath;
        if (SshFileImport.Load(path, sources).FirstOrDefault() is { } found) Apply(found, onlyEmpty: true);
    }

    [RelayCommand]
    private void ChooseFileHost(ImportedHost host) => Apply(host);

    [RelayCommand]
    private void DismissFileHosts()
    {
        FileHosts.Clear();
        OnPropertyChanged(nameof(HasFileHosts));
    }

    /// <summary>Llena el formulario con un host leído de un archivo. Con <paramref name="onlyEmpty"/> solo completa campos vacíos.</summary>
    public void Apply(ImportedHost h, bool onlyEmpty = false)
    {
        static bool Blank(string s) => s.Trim().Length == 0;
        var filled = new List<string>();
        if (Blank(Name) || (!onlyEmpty && !IsEditing)) Name = h.Alias;
        if (h.HostName.Length > 0 && (Blank(Host) || !onlyEmpty)) { Host = h.HostName; filled.Add($"IP/host {h.HostName}"); }
        UseSsh = true;
        if (h.User is { } user && (Blank(SshUser) || !onlyEmpty)) { SshUser = user; filled.Add($"usuario {user}"); }
        else if (!onlyEmpty) SshUser = Environment.UserName;
        if (!onlyEmpty || SshPort.Trim() == "22") SshPort = h.Port.ToString();
        if (!onlyEmpty || Blank(ProxyJump)) ProxyJump = h.ProxyJump ?? "";
        if (h.IdentityFile is { } key) { AuthKind = SshAuthKind.Key; KeyPath = key; filled.Add("clave"); }
        else if (!onlyEmpty) AuthKind = SshAuthKind.Agent;
        FileHosts.Clear();
        OnPropertyChanged(nameof(HasFileHosts));
        Error = null;
        LoadedFrom = filled.Count == 0
            ? onlyEmpty ? null : $"«{h.Alias}» cargado desde {FileName}. Revisa y guarda."
            : $"Desde {FileName}: {string.Join(", ", filled)}. Revisa y guarda.";
    }

    // ── Probar conexión ──

    /// <summary>Quién hace la prueba (null en las pruebas sin red: el botón no aparece).</summary>
    public Func<string, SshAccess?, int?, int?, Task<ConnectionReport>>? Tester { get; init; }

    public bool CanTest => Tester is not null;
    public ObservableCollection<DiagnosisRow> TestLines { get; } = [];
    public bool HasTestResult => IsTesting || TestLines.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestLabel), nameof(HasTestResult))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    public partial bool IsTesting { get; private set; }

    public string TestLabel => IsTesting ? "Probando…" : "Probar conexión";

    private bool CanRunTest() => !IsTesting && Tester is not null;

    /// <summary>Comprueba nombre, puerto, tipo de servidor, clave e inicio de sesión (sin enviar contraseñas).</summary>
    [RelayCommand(CanExecute = nameof(CanRunTest))]
    public async Task Test()
    {
        if (Tester is null) return;
        Error = null;
        TestLines.Clear();
        (string Host, SshAccess? Ssh, int? VncPort, int? RdpPort, bool DefaultUser) target;
        try { target = draft.TestTarget(); }
        catch (ServerFormException e)
        {
            TestLines.Add(new DiagnosisRow(DiagnosisLine.Failure(e.Message)));
            OnPropertyChanged(nameof(HasTestResult));
            return;
        }
        IsTesting = true;
        try
        {
            var report = await Tester(target.Host, target.Ssh, target.VncPort, target.RdpPort);
            if (target.DefaultUser)
                TestLines.Add(new DiagnosisRow(DiagnosisLine.Warning($"Sin usuario SSH: se probó con «{target.Ssh!.User}».")));
            foreach (var line in report.Lines) TestLines.Add(new DiagnosisRow(line));
            // Como al escribir el host en la Mac: el saludo SSH dice si es Windows o Linux.
            if (report.DetectedOs is { } os && UseSsh) Os = os;
        }
        catch (Exception e)
        {
            TestLines.Add(new DiagnosisRow(DiagnosisLine.Failure($"La prueba falló: {e.Message}")));
        }
        finally { IsTesting = false; }
    }

    /// <summary>Valida y guarda. false = hay un error para mostrar en <see cref="Error"/>.</summary>
    public bool TrySave()
    {
        try
        {
            var server = draft.Build();
            save(server, draft.UseSsh && draft.AuthKind == SshAuthKind.Password ? draft.SshPassword : null,
                draft.UseVnc ? draft.VncPassword : null);
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            Error = e.Message;
            return false;
        }
    }
}

public sealed class DiagnosisRow(DiagnosisLine line)
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush FailureBrush = new SolidColorBrush(Color.Parse("#F87171"));

    public DiagnosisLine Line { get; } = line;
    public string Text => Line.Text;
    public string Icon => Line.Level switch
    {
        DiagnosisLevel.Ok => Icons.Check,
        DiagnosisLevel.Warning => Icons.GppMaybe,
        _ => Icons.Error,
    };
    public IBrush Brush => Line.Level switch
    {
        DiagnosisLevel.Ok => OkBrush,
        DiagnosisLevel.Warning => WarningBrush,
        _ => FailureBrush,
    };
}
