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

    /// <summary>Ejecutable de la shell elegida; Auto = pwsh si está instalado, si no Windows PowerShell.</summary>
    public string ShellExecutable(Func<string, bool>? onPath = null)
    {
        onPath ??= OnPath;
        return LocalShell switch
        {
            LocalShellKind.Pwsh when onPath("pwsh.exe") => "pwsh.exe",
            LocalShellKind.WindowsPowerShell => "powershell.exe",
            LocalShellKind.Cmd => "cmd.exe",
            _ => onPath("pwsh.exe") ? "pwsh.exe" : "powershell.exe",
        };
    }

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
