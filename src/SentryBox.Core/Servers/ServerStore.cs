using System.Text.Json;

namespace SentryBox.Core;

public sealed class ServerStoreException() : Exception(
    "La lista de servidores no se pudo leer; no se guarda nada para no sobrescribirla. " +
    "Revisa servers.json y reinicia SentryBox.");

public sealed record ServerGroup(string Group, IReadOnlyList<Server> Servers);

/// <summary>Guarda la lista de servidores en un JSON (compatible con la versión de Mac).</summary>
public sealed class ServerStore(string filePath)
{
    public const string UngroupedLabel = "Sin grupo";

    public string FilePath { get; } = filePath;

    /// <summary>Si la última lectura falló, guardar está bloqueado (se perdería el archivo original).</summary>
    private bool _loadFailed;

    /// <summary>%APPDATA%\SentryBox\servers.json</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SentryBox", "servers.json");

    /// <summary>
    /// Lee los servidores. Archivo inexistente → []. Archivo ilegible como JSON → se aparta como
    /// <c>servers.json.corrupt-&lt;fecha&gt;</c> (nunca se sobrescribe) y se devuelve [].
    /// Si no se puede leer (permisos, bloqueo), lanza y bloquea el guardado.
    /// </summary>
    public IReadOnlyList<Server> Load()
    {
        _loadFailed = false;
        if (!File.Exists(FilePath) && !Directory.Exists(FilePath)) return [];
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch { _loadFailed = true; throw; }
        try
        {
            return ServerJson.Decode(text);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            _loadFailed = true;
            var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH-mm-ss'Z'");
            File.Move(FilePath, $"{FilePath}.corrupt-{stamp}");
            _loadFailed = false; // el original quedó a salvo
            return [];
        }
    }

    public void Save(IEnumerable<Server> servers)
    {
        if (_loadFailed) throw new ServerStoreException();
        var dir = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(FilePath)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, ServerJson.Encode(servers));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>Grupos en orden alfabético con «Sin grupo» al final; servidores por nombre natural.</summary>
    public static IReadOnlyList<ServerGroup> Grouped(IEnumerable<Server> servers)
    {
        var byGroup = servers.GroupBy(s => s.Group.Trim()).ToDictionary(g => g.Key, g => g.ToList());
        var result = byGroup.Keys.Where(k => k.Length > 0).Order(NaturalComparer.Instance)
            .Select(k => new ServerGroup(k, SortByName(byGroup[k]))).ToList();
        if (byGroup.TryGetValue("", out var ungrouped))
            result.Add(new ServerGroup(UngroupedLabel, SortByName(ungrouped)));
        return result;
    }

    private static IReadOnlyList<Server> SortByName(IEnumerable<Server> servers) =>
        servers.OrderBy(s => s.Name, NaturalComparer.Instance).ToList();
}
