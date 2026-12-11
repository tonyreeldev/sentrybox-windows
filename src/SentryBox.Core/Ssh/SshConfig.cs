using System.Text.RegularExpressions;

namespace SentryBox.Core;

/// <summary>Un bloque <c>Host</c> de ~/.ssh/config (un alias).</summary>
public sealed record ImportedHost(string Alias, string HostName, string? User, int Port, string? IdentityFile,
    string? ProxyJump)
{
    /// <summary>
    /// Acceso SSH equivalente: con IdentityFile usa esa clave, sin ella el agente;
    /// sin User, el usuario local (como hace ssh).
    /// </summary>
    public SshAccess SshAccess(string defaultUser) =>
        new(Port, User ?? defaultUser, IdentityFile is { } key ? new SshAuth.Key(key) : new SshAuth.Agent(), ProxyJump);
}

/// <summary>
/// Lector sencillo de ~/.ssh/config: bloques <c>Host</c> concretos (sin comodines); ignora <c>Match</c> y las
/// opciones que no se usan. <c>Include</c> lo sigue <see cref="SshConfigLoader"/>. Igual que en la versión de Mac.
/// </summary>
public static class SshConfigParser
{
    private sealed class Block(List<string> aliases)
    {
        public List<string> Aliases { get; } = aliases;
        public Dictionary<string, string> Options { get; } = [];
    }

    public static IReadOnlyList<ImportedHost> Parse(string text)
    {
        var blocks = new List<Block>();
        Block? current = null;
        var inMatch = false;

        foreach (var raw in Lines(text))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (Split(line) is not var (key, value)) continue;
            switch (key)
            {
                case "host":
                    if (current is not null) blocks.Add(current);
                    inMatch = false;
                    current = new Block([.. Words(value).Where(a => !a.Contains('*') && !a.Contains('?') && !a.StartsWith('!'))]);
                    break;
                case "match":
                    if (current is not null) blocks.Add(current);
                    current = null;
                    inMatch = true;
                    break;
                default:
                    if (inMatch || current is null) continue;
                    current.Options.TryAdd(key, value); // como ssh: el primer valor gana
                    break;
            }
        }
        if (current is not null) blocks.Add(current);

        return [.. blocks.SelectMany(b => b.Aliases.Select(alias => new ImportedHost(
            alias,
            b.Options.GetValueOrDefault("hostname") ?? alias,
            b.Options.GetValueOrDefault("user"),
            int.TryParse(b.Options.GetValueOrDefault("port"), out var p) ? p : 22,
            b.Options.GetValueOrDefault("identityfile"),
            b.Options.GetValueOrDefault("proxyjump"))))];
    }

    /// <summary>Patrones de las líneas <c>Include</c> (varios por línea, en orden).</summary>
    public static IReadOnlyList<string> Includes(string text) =>
    [
        .. Lines(text).SelectMany(raw =>
        {
            var line = raw.Trim();
            return !line.StartsWith('#') && Split(line, keepQuotes: true) is ("include", var value) ? Words(value) : [];
        }),
    ];

    private static string[] Lines(string text) => text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

    /// <summary>Palabras separadas por espacios; "entre comillas" es una sola (rutas con espacios).</summary>
    private static List<string> Words(string value)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in value)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (!quoted && c is ' ' or '\t')
            {
                if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }

    /// <summary>"Clave valor", "Clave=valor" o "Clave = valor". Clave en minúsculas.</summary>
    private static (string Key, string Value)? Split(string line, bool keepQuotes = false)
    {
        var sep = line.IndexOfAny([' ', '\t', '=']);
        if (sep < 0) return null;
        var key = line[..sep].ToLowerInvariant();
        var rest = line[sep..].TrimStart(' ', '\t');
        if (rest.StartsWith('=')) rest = rest[1..].TrimStart(' ', '\t');
        var value = rest.Trim();
        if (!keepQuotes && value.Length >= 2 && value[0] == '"' && value[^1] == '"' && value.IndexOf('"', 1) == value.Length - 1)
            value = value[1..^1];
        return value.Length == 0 ? null : (key, value);
    }
}

/// <summary>
/// Lee un archivo de configuración SSH siguiendo sus <c>Include</c> (rutas relativas a la carpeta del archivo
/// principal, como ~/.ssh en la config de usuario; <c>~</c> y comodines), sin ciclos y con profundidad limitada.
/// </summary>
public static class SshConfigLoader
{
    public static string DefaultPath => Path.Combine(SshPaths.Home, ".ssh", "config");

    public static IReadOnlyList<ImportedHost> Load(string path, int maxDepth = 8, bool mergeAliases = true)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hosts = Collect(path, Path.GetDirectoryName(Path.GetFullPath(path))!, maxDepth, visited);
        return mergeAliases ? Merged(hosts) : hosts;
    }

    private static List<ImportedHost> Collect(string path, string baseDir, int depth, HashSet<string> visited)
    {
        string full, text;
        try
        {
            full = Path.GetFullPath(path);
            if (depth < 0 || !visited.Add(full) || !File.Exists(full)) return [];
            text = File.ReadAllText(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }

        var hosts = SshConfigParser.Parse(text).ToList();
        foreach (var pattern in SshConfigParser.Includes(text))
            foreach (var file in Expand(pattern, baseDir))
                hosts.AddRange(Collect(file, baseDir, depth - 1, visited));
        return hosts;
    }

    /// <summary>Rutas de un patrón de Include: <c>~</c>, relativas a <paramref name="baseDir"/> y comodines en el nombre.</summary>
    internal static IReadOnlyList<string> Expand(string pattern, string baseDir)
    {
        var path = SshPaths.ExpandHome(pattern);
        if (!Path.IsPathRooted(path) || path.StartsWith('/') && OperatingSystem.IsWindows())
            path = Path.Combine(baseDir, path.TrimStart('/'));
        path = path.Replace('/', Path.DirectorySeparatorChar);
        if (path.IndexOfAny(['*', '?', '[']) < 0) return [path];

        // Comodines solo en el último tramo (lo habitual: conf.d/*). Una carpeta con comodines no se sigue.
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (dir is null || dir.IndexOfAny(['*', '?', '[']) >= 0 || !Directory.Exists(dir)) return [];
        var regex = new Regex("^" + GlobToRegex(name) + "$", RegexOptions.IgnoreCase);
        try
        {
            return [.. Directory.EnumerateFiles(dir).Where(f => regex.IsMatch(Path.GetFileName(f)))
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string GlobToRegex(string glob)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*': sb.Append(".*"); break;
                case '?': sb.Append('.'); break;
                case '[':
                    var end = glob.IndexOf(']', i + 1);
                    if (end < 0) { sb.Append(@"\["); break; }
                    var body = glob[(i + 1)..end];
                    if (body.StartsWith('!')) body = "^" + body[1..];
                    sb.Append('[').Append(body.Replace(@"\", @"\\")).Append(']');
                    i = end;
                    break;
                default: sb.Append(Regex.Escape(c.ToString())); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Une los alias de un mismo servidor (mismo host, puerto y usuario): queda el primero.</summary>
    internal static IReadOnlyList<ImportedHost> Merged(IEnumerable<ImportedHost> hosts)
    {
        var seen = new HashSet<string>();
        return [.. hosts.Where(h => seen.Add($"{Server.NormalizeHost(h.HostName).ToLowerInvariant()}:{h.Port}:{h.User}"))];
    }

    /// <summary>
    /// El bloque de la configuración que corresponde a un servidor (por alias o por dirección), para usar su
    /// IdentityFile cuando el servidor se conecta con el agente, como haría ssh.
    /// </summary>
    public static ImportedHost? Match(IEnumerable<ImportedHost> hosts, string host, int port)
    {
        var h = Server.NormalizeHost(host);
        return hosts.FirstOrDefault(x => string.Equals(x.Alias, h, StringComparison.OrdinalIgnoreCase))
            ?? hosts.FirstOrDefault(x => x.Port == port &&
                string.Equals(Server.NormalizeHost(x.HostName), h, StringComparison.OrdinalIgnoreCase));
    }
}

public enum ImportActionKind { New, AddSsh }

/// <param name="To">Con <see cref="ImportActionKind.AddSsh"/>: el servidor existente que recibe el acceso SSH.</param>
public sealed record ImportAction(ImportActionKind Kind, Guid? To = null)
{
    public static readonly ImportAction New = new(ImportActionKind.New);
    /// <summary>Completa un servidor existente sin SSH (conserva VNC, RDP, sistema y grupo).</summary>
    public static ImportAction AddSsh(Guid to) => new(ImportActionKind.AddSsh, to);
}

/// <param name="Os">Sistema de un servidor nuevo (se detecta por el saludo SSH antes de importar).</param>
public sealed record ImportPlanItem(ImportedHost Host, ImportAction Action, ServerOS Os = ServerOS.Linux);

public static class ImportPlan
{
    /// <summary>
    /// Por cada host: si ya hay un servidor con esa dirección (o ese nombre) sin SSH, se le añade;
    /// si ya tiene SSH, se omite; si no, es nuevo.
    /// </summary>
    public static IReadOnlyList<ImportPlanItem> Make(IEnumerable<ImportedHost> hosts, IReadOnlyList<Server> existing)
    {
        static string Norm(string h) => Server.NormalizeHost(h).ToLowerInvariant();
        var used = new HashSet<Guid>();
        var plan = new List<ImportPlanItem>();
        foreach (var h in hosts)
        {
            var match = existing.FirstOrDefault(s => Norm(s.Host) == Norm(h.HostName))
                ?? existing.FirstOrDefault(s => string.Equals(s.Name, h.Alias, StringComparison.OrdinalIgnoreCase));
            if (match is null) plan.Add(new ImportPlanItem(h, ImportAction.New));
            else if (match.Ssh is null && used.Add(match.Id)) plan.Add(new ImportPlanItem(h, ImportAction.AddSsh(match.Id)));
        }
        return plan;
    }

    /// <summary>Aplica el plan a la lista: los nuevos van al grupo indicado; los existentes conservan todo lo demás.</summary>
    public static IReadOnlyList<Server> Apply(IReadOnlyList<Server> servers, IEnumerable<ImportPlanItem> items,
        string group, string defaultUser)
    {
        var result = servers.ToList();
        foreach (var item in items)
        {
            var access = item.Host.SshAccess(defaultUser);
            if (item.Action.Kind == ImportActionKind.AddSsh)
            {
                var i = result.FindIndex(s => s.Id == item.Action.To);
                if (i >= 0) result[i] = result[i] with { Ssh = access };
            }
            else
            {
                result.Add(new Server(Guid.NewGuid(), item.Host.Alias, group, item.Host.HostName, item.Os, Ssh: access));
            }
        }
        return result;
    }
}
