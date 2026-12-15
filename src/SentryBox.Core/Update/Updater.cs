using System.Diagnostics;

namespace SentryBox.Core.Update;

public enum UpdateStateKind { Disabled, Idle, Checking, UpToDate, Downloading, Ready, Failed }

/// <param name="Message">Texto para Ajustes («Versión 0.3.0: es la última (revisado a las 10:15)»…).</param>
public sealed record UpdateState(UpdateStateKind Kind, string Message, AppVersion? Version = null, string? Installer = null);

/// <summary>
/// Actualizaciones automáticas (como Updater.swift de la Mac): busca la última release, descarga el instalador,
/// comprueba que está firmado con el mismo certificado que la app instalada, y lo deja listo para instalarse al cerrar.
/// Todo lo de fuera (red, firma, reloj) se inyecta para poder probarlo.
/// </summary>
public sealed class Updater
{
    public required AppVersion Current { get; init; }
    /// <summary>Huella del certificado que firmó la app que corre; null = compilación sin firma: no se actualiza.</summary>
    public required string? OwnThumbprint { get; init; }
    /// <summary>%LOCALAPPDATA%\SentryBox\Actualizaciones.</summary>
    public required string CacheDir { get; init; }
    public required Func<CancellationToken, Task<string>> FetchFeed { get; init; }
    public required Func<Uri, string, CancellationToken, Task> Download { get; init; }
    /// <summary>Huella del firmante de un archivo si la firma está íntegra.</summary>
    public required Func<string, string?> SignerOf { get; init; }
    /// <summary>Versión que dice el propio instalador (ProductVersion del .exe).</summary>
    public Func<string, AppVersion?> FileVersionOf { get; init; } =
        path => AppVersion.Parse(FileVersionInfo.GetVersionInfo(path).ProductVersion);
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    public static readonly string DefaultCacheDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SentryBox", "Actualizaciones");

    public static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    public bool CanUpdate => OwnThumbprint is not null;

    private UpdateState? _state;
    public UpdateState State => _state ??= CanUpdate
        ? new UpdateState(UpdateStateKind.Idle, $"Versión {Current}.")
        : new UpdateState(UpdateStateKind.Disabled, "Esta copia de SentryBox no está firmada: las actualizaciones automáticas están desactivadas.");

    public event Action<UpdateState>? Changed;

    private void Set(UpdateState s)
    {
        _state = s;
        Changed?.Invoke(s);
    }

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Al abrir: borra descargas de versiones iguales o anteriores a la que corre.</summary>
    public void CleanOld()
    {
        if (!Directory.Exists(CacheDir)) return;
        foreach (var dir in Directory.GetDirectories(CacheDir))
            if (AppVersion.Parse(Path.GetFileName(dir)) is not { } v || v <= Current)
                TryDelete(dir);
    }

    /// <summary>Busca, descarga y verifica. Devuelve el estado final.</summary>
    public async Task<UpdateState> Check(CancellationToken ct = default)
    {
        if (!CanUpdate) return State;
        if (!await _one.WaitAsync(0, ct)) return State; // ya hay una búsqueda en curso
        try
        {
            if (State.Kind == UpdateStateKind.Ready) return State;
            Set(new UpdateState(UpdateStateKind.Checking, "Buscando actualizaciones…"));
            UpdateRelease? release;
            try { release = UpdateFeed.Parse(await FetchFeed(ct)); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Fail($"No se pudo consultar las versiones: {e.Message}");
            }
            if (release is null || release.Version <= Current)
            {
                var at = Now().ToLocalTime().ToString("HH:mm");
                Set(new UpdateState(UpdateStateKind.UpToDate, $"Versión {Current}: es la última (revisado a las {at})."));
                return State;
            }

            var dir = Path.Combine(CacheDir, release.Version.ToString());
            var file = Path.Combine(dir, release.AssetName);
            Set(new UpdateState(UpdateStateKind.Downloading, $"Descargando la versión {release.Version}…", release.Version));
            try
            {
                Directory.CreateDirectory(dir);
                if (!File.Exists(file)) await Download(release.InstallerUrl, file, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                TryDelete(dir);
                return Fail($"No se pudo descargar la versión {release.Version}: {e.Message}");
            }

            var signer = SignerOf(file);
            if (signer is null || !string.Equals(signer, OwnThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(dir);
                return Fail($"La versión {release.Version} no está firmada con el mismo certificado que esta: no se instala.");
            }
            if (FileVersionOf(file) is not { } fileVersion || fileVersion != release.Version)
            {
                TryDelete(dir);
                return Fail($"El instalador descargado no es la versión {release.Version} que se anunció: no se instala.");
            }
            Set(new UpdateState(UpdateStateKind.Ready, $"La versión {release.Version} está lista: se instala al cerrar SentryBox.",
                release.Version, file));
            return State;
        }
        catch (OperationCanceledException)
        {
            Set(new UpdateState(UpdateStateKind.Idle, $"Versión {Current}."));
            return State;
        }
        finally { _one.Release(); }
    }

    private UpdateState Fail(string message)
    {
        Set(new UpdateState(UpdateStateKind.Failed, message));
        return State;
    }

    /// <summary>
    /// Al cerrar la app: si hay una versión lista, la instala un proceso aparte cuando SentryBox termine.
    /// <paramref name="relaunch"/>: la app a abrir después («Reiniciar y actualizar»). false si no había nada.
    /// </summary>
    public bool InstallOnExit(int pid, string? relaunch, Action<string, string> start)
    {
        if (State is not { Kind: UpdateStateKind.Ready, Installer: { } installer } || !File.Exists(installer)) return false;
        start("powershell.exe", UpdateInstallScript.Arguments(UpdateInstallScript.Build(pid, installer, relaunch)));
        return true;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
