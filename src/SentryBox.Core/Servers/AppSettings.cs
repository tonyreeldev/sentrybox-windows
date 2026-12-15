using System.Text.Json;
using System.Text.Json.Serialization;

namespace SentryBox.Core;

/// <summary>Shell de las terminales locales.</summary>
public enum LocalShellKind { Auto, Pwsh, WindowsPowerShell, Cmd }

/// <summary>Preferencias de la app (%APPDATA%\SentryBox\settings.json). Nunca contiene secretos.</summary>
public sealed record AppSettings
{
    /// <summary>Ya se mostró la bienvenida de la primera vez.</summary>
    public bool WelcomeShown { get; init; }

    public LocalShellKind LocalShell { get; init; } = LocalShellKind.Auto;

    /// <summary>Descargar las versiones nuevas e instalarlas al cerrar (por defecto, sí).</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>Perfil de Windows Terminal (guid) del que salen la apariencia y, en «Automática», la shell;
    /// null = el predeterminado de Windows Terminal.</summary>
    public string? TerminalProfile { get; init; }

    /// <summary>
    /// Qué abre una terminal local. Automática: la shell del perfil de Windows Terminal si SentryBox puede abrirla
    /// (no Azure Cloud Shell, por ejemplo) y está instalada; si no, pwsh si está instalado, si no Windows PowerShell.
    /// </summary>
    public LocalCommand LocalCommand(WtProfiles profiles, Func<string, bool>? onPath = null)
    {
        onPath ??= OnPath;
        static LocalCommand Plain(string exe) => new(exe, [], exe switch
        {
            "pwsh.exe" => "PowerShell 7",
            "cmd.exe" => "Símbolo del sistema",
            _ => "Windows PowerShell",
        });
        switch (LocalShell)
        {
            case LocalShellKind.Pwsh when onPath("pwsh.exe"): return Plain("pwsh.exe");
            case LocalShellKind.WindowsPowerShell: return Plain("powershell.exe");
            case LocalShellKind.Cmd: return Plain("cmd.exe");
        }
        if (LocalShell == LocalShellKind.Auto && profiles.Chosen(TerminalProfile)?.Command() is { } fromProfile && Exists(fromProfile.App, onPath))
            return fromProfile;
        return Plain(onPath("pwsh.exe") ? "pwsh.exe" : "powershell.exe");
    }

    private static bool Exists(string app, Func<string, bool> onPath) =>
        Path.IsPathRooted(app) ? File.Exists(app) : onPath(app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app : app + ".exe");

    public static bool OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(d => d.Trim().Length > 0 && File.Exists(Path.Combine(d.Trim(), exe)));
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>%APPDATA%\SentryBox\settings.json, o SENTRYBOX_SETTINGS (pruebas y desarrollo).</summary>
    public static string DefaultPath => Environment.GetEnvironmentVariable("SENTRYBOX_SETTINGS") is { Length: > 0 } p ? p
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SentryBox", "settings.json");

    public string FilePath { get; } = path;

    /// <summary>Lo guardado; sin archivo o ilegible, los valores por defecto.</summary>
    public AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>Escribe en un temporal y lo reemplaza, para no dejar el archivo a medias.</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, FilePath, overwrite: true);
    }
}
