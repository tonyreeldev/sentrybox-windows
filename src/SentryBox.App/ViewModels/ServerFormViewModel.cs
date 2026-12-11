using CommunityToolkit.Mvvm.ComponentModel;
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
