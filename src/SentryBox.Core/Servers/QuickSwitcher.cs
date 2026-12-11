namespace SentryBox.Core;

/// <summary>
/// Filtro de Ctrl+K (como ⌘K en la Mac): primero los que empiezan por el texto, luego los que lo contienen
/// (nombre, host, grupo) y al final los que lo tienen como subsecuencia del nombre. Empate: orden original.
/// </summary>
public static class QuickSwitcher
{
    public static IReadOnlyList<Server> Rank(IEnumerable<Server> servers, string query)
    {
        var q = query.Trim().ToLowerInvariant();
        var list = servers.ToList();
        if (q.Length == 0) return list;
        return [.. list
            .Select((server, index) => (Score: Score(server, q), Index: index, Server: server))
            .Where(x => x.Score is not null)
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.Server)];
    }

    private static int? Score(Server server, string q)
    {
        var name = server.Name.ToLowerInvariant();
        if (name.StartsWith(q, StringComparison.Ordinal)) return 0;
        if (name.Contains(q, StringComparison.Ordinal)) return 1;
        if (server.Host.Contains(q, StringComparison.OrdinalIgnoreCase)) return 2;
        if (server.Group.Contains(q, StringComparison.OrdinalIgnoreCase)) return 3;
        if (IsSubsequence(q, name)) return 4;
        return null;
    }

    private static bool IsSubsequence(string needle, string haystack)
    {
        var j = 0;
        foreach (var c in haystack)
            if (j < needle.Length && needle[j] == c) j++;
        return j == needle.Length;
    }
}
