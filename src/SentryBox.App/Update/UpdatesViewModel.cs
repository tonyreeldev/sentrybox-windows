using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SentryBox.App.ViewModels;
using SentryBox.Core;
using SentryBox.Core.Update;

namespace SentryBox.App.Update;

/// <summary>
/// Actualizaciones automáticas en la app: revisa 8 s después de abrir y cada 24 h (si el interruptor está activo),
/// muestra el estado en Ajustes y la píldora en Inicio, e instala al cerrar.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Updater _updater;
    private Avalonia.Threading.DispatcherTimer? _timer;

    public UpdatesViewModel(MainViewModel main, Updater updater)
    {
        _main = main;
        _updater = updater;
        // Siempre el estado actual: un aviso que llega tarde no debe pisar uno más nuevo.
        _updater.Changed += _ => Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(_updater.State));
        Apply(_updater.State);
    }

    /// <summary>Versión de la app que corre (la del .csproj).</summary>
    public static AppVersion CurrentVersion =>
        AppVersion.Parse(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
        ?? AppVersion.Parse(Assembly.GetEntryAssembly()?.GetName().Version?.ToString()) ?? AppVersion.Parse("0.0.0")!;

    /// <summary>El actualizador real: GitHub (o SENTRYBOX_UPDATE_FEED), firma Authenticode del propio SentryBox.exe.</summary>
    public static Updater CreateDefault()
    {
        var own = OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe ? Authenticode.SignerThumbprint(exe) : null;
        return new Updater
        {
            Current = CurrentVersion,
            OwnThumbprint = own,
            CacheDir = Updater.DefaultCacheDir,
            FetchFeed = Fetch,
            Download = DownloadTo,
            SignerOf = path => OperatingSystem.IsWindows() ? Authenticode.SignerThumbprint(path) : null,
        };
    }

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SentryBox-Updater");
        return http;
    }

    private static async Task<string> Fetch(CancellationToken ct)
    {
        var url = UpdateFeed.Url();
        if (url.IsFile) return await File.ReadAllTextAsync(url.LocalPath, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static async Task DownloadTo(Uri url, string path, CancellationToken ct)
    {
        var part = path + ".part";
        if (url.IsFile) File.Copy(url.LocalPath, part, overwrite: true);
        else
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(part);
            await response.Content.CopyToAsync(file, ct);
        }
        File.Move(part, path, overwrite: true);
    }

    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial bool IsReady { get; private set; }
    [ObservableProperty] public partial bool IsBusy { get; private set; }
    [ObservableProperty] public partial bool IsFailed { get; private set; }
    public bool CanUpdate => _updater.CanUpdate;
    public string Help => $"Busca al abrir y cada 24 h en github.com/{UpdateFeed.Repo}. Solo instala versiones firmadas con el mismo certificado que esta.";

    /// <summary>Interruptor «Descargar las versiones nuevas e instalarlas al cerrar» (guardado en ajustes).</summary>
    public bool Enabled
    {
        get => _main.Settings.AutoUpdate;
        set
        {
            if (value == _main.Settings.AutoUpdate) return;
            _main.Settings = _main.Settings with { AutoUpdate = value };
            OnPropertyChanged();
            if (value) _ = Check();
        }
    }

    private void Apply(UpdateState s)
    {
        Status = s.Message;
        IsReady = s.Kind == UpdateStateKind.Ready;
        IsBusy = s.Kind is UpdateStateKind.Checking or UpdateStateKind.Downloading;
        IsFailed = s.Kind == UpdateStateKind.Failed;
        _main.Home.UpdateReady = IsReady ? $"SentryBox {s.Version} lista" : null;
    }

    /// <summary>Al abrir: limpia descargas viejas, revisa a los 8 s y luego cada 24 h.</summary>
    public void Start()
    {
        if (!_updater.CanUpdate) return;
        try { _updater.CleanOld(); } catch (IOException) { }
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (Enabled) _ = Check(); }, Updater.FirstCheck);
        _timer = new Avalonia.Threading.DispatcherTimer { Interval = Updater.Every };
        _timer.Tick += (_, _) => { if (Enabled) _ = Check(); };
        _timer.Start();
    }

    [RelayCommand]
    public async Task<UpdateState> Check()
    {
        var s = await _updater.Check();
        Apply(_updater.State);
        return s;
    }

    /// <summary>«Buscar actualizaciones…» (bandeja): busca y deja el resultado en la franja de avisos.</summary>
    public async Task CheckAndReport()
    {
        var s = await Check();
        _main.Notice = s.Message;
    }

    /// <summary>Lo pide «Reiniciar y actualizar».</summary>
    public event Action? RestartRequested;

    [RelayCommand] private void RestartNow() => RestartRequested?.Invoke();

    /// <summary>Al salir de la app: lanza el instalador (en silencio) para cuando SentryBox haya terminado.</summary>
    public bool InstallOnExit(bool relaunch) =>
        _updater.InstallOnExit(Environment.ProcessId, relaunch ? Environment.ProcessPath : null, (exe, args) =>
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }));
}
