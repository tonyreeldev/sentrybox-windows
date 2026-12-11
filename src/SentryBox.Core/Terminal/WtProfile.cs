namespace SentryBox.Core;

/// <summary>Un perfil de Windows Terminal: su nombre y con qué shell abre.</summary>
public sealed record WtProfile(string Id, string Name, string? CommandLine, string? StartingDirectory, bool Hidden, string? Source)
{
    /// <summary>
    /// El programa que abre el perfil, o null si SentryBox no puede abrirlo como terminal local
    /// (Azure Cloud Shell, Visual Studio y otros perfiles generados por extensiones).
    /// </summary>
    public LocalCommand? Command(Func<string, string>? expand = null)
    {
        expand ??= Environment.ExpandEnvironmentVariables;
        if (CommandLine is { Length: > 0 } line)
        {
            var parts = CommandLineParts.Split(expand(line));
            return parts.Count == 0 ? null : new LocalCommand(parts[0], parts.Skip(1).ToList(), Name, Directory(expand));
        }
        return Source switch
        {
            "Windows.Terminal.PowershellCore" => new LocalCommand("pwsh.exe", [], Name, Directory(expand)),
            "Windows.Terminal.Wsl" or "Microsoft.WSL" => new LocalCommand("wsl.exe", ["-d", Name], Name, Directory(expand)),
            _ => null,
        };
    }

    /// <summary>Carpeta inicial ya expandida; «~» y las rutas de Linux (WSL) no se usan como carpeta de Windows.</summary>
    private string? Directory(Func<string, string> expand)
    {
        if (StartingDirectory is not { Length: > 0 } dir || dir.StartsWith('~') || dir.StartsWith('/')) return null;
        var full = expand(dir);
        return System.IO.Directory.Exists(full) ? full : null;
    }
}

public sealed record WtProfiles(IReadOnlyList<WtProfile> List, string? DefaultId)
{
    public static readonly WtProfiles None = new([], null);

    public WtProfile? Default => List.FirstOrDefault(p => string.Equals(p.Id, DefaultId, StringComparison.OrdinalIgnoreCase));

    public WtProfile? Find(string? id) => id is null ? null
        : List.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>El perfil elegido en Ajustes, o el predeterminado de Windows Terminal si no hay o ya no existe.</summary>
    public WtProfile? Chosen(string? id) => Find(id) ?? Default;
}

/// <summary>Qué abre una terminal local: programa, argumentos, nombre para la cabecera y carpeta inicial.</summary>
public sealed record LocalCommand(string App, IReadOnlyList<string> Args, string Name, string? StartingDirectory = null);

/// <summary>Separa una línea de comandos de Windows en programa y argumentos (comillas dobles agrupan).</summary>
public static class CommandLineParts
{
    public static IReadOnlyList<string> Split(string line)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in line)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) { parts.Add(current.ToString()); current.Clear(); any = false; }
                continue;
            }
            current.Append(c);
            any = true;
        }
        if (any) parts.Add(current.ToString());
        return parts;
    }
}
