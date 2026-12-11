using System.Text.RegularExpressions;

namespace SentryBox.Core.Files;

public enum RemoteFilesErrorKind { PermissionDenied, NotFound, ConnectionLost, NoSftp, InvalidName, Other }

public sealed class RemoteFilesException(RemoteFilesErrorKind kind, string detail = "", Exception? inner = null)
    : Exception(detail, inner)
{
    public RemoteFilesErrorKind Kind { get; } = kind;
    public string Detail { get; } = detail;

    /// <summary>Textos de la spec 6.7. <paramref name="action"/> en infinitivo: «abrir», «guardar», «borrar»…</summary>
    public string UserMessage(string action, string name, string server) => Kind switch
    {
        RemoteFilesErrorKind.PermissionDenied => $"No tienes permiso para {action} «{name}»",
        RemoteFilesErrorKind.NotFound => $"«{name}» ya no existe en el servidor",
        RemoteFilesErrorKind.ConnectionLost => $"Se perdió la conexión con {server}",
        RemoteFilesErrorKind.NoSftp => "Este servidor no ofrece SFTP",
        RemoteFilesErrorKind.InvalidName => $"El nombre «{name}» no es válido",
        _ => $"No se pudo {action} «{name}»: {Detail}",
    };
}

/// <summary>Un elemento de una carpeta remota.</summary>
/// <param name="Permissions">Texto tipo ls -l: "-rw-------".</param>
public sealed record RemoteEntry(string Name, bool IsDirectory, bool IsSymlink, long Size, string Permissions, DateTimeOffset? Modified);

/// <summary>Operaciones sobre los archivos de un servidor. Rutas absolutas.</summary>
public interface IRemoteFiles
{
    Task<string> Home();
    Task<IReadOnlyList<RemoteEntry>> List(string dir);
    /// <summary>null si no existe.</summary>
    Task<RemoteEntry?> Stat(string path);
    Task<byte[]> Download(string path);
    Task DownloadTo(string path, string localPath);
    Task Upload(byte[] data, string path);
    /// <summary>Archivo o carpeta (recursivo).</summary>
    Task UploadFrom(string localPath, string path);
    Task Rename(string from, string to);
    Task Remove(string path);
    Task RemoveRecursively(string path);
    Task MakeDirectory(string path);
    Task Chmod(string path, int mode);
    /// <summary>¿Se puede entrar? (carpetas y enlaces a carpetas).</summary>
    Task<bool> IsDirectory(string path);
}

public static class RemotePath
{
    public static string Parent(string path)
    {
        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        var i = trimmed.LastIndexOf('/');
        return i <= 0 ? "/" : trimmed[..i];
    }

    public static string Name(string path)
    {
        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    public static string Join(string dir, string name) => dir.EndsWith('/') ? dir + name : dir + "/" + name;
}

public static class Permissions
{
    /// <summary>"-rw-------" → 0o600 (ignora setuid/sticky).</summary>
    public static int Octal(string s)
    {
        if (s.Length < 10) return 0;
        var mode = 0;
        for (var i = 0; i < 9; i++)
            if (s[i + 1] is not ('-' or 'S' or 'T')) mode |= 1 << (8 - i);
        return mode;
    }

    public static string String(int mode, char kind)
    {
        const string letters = "rwx";
        return kind + new string([.. Enumerable.Range(0, 9).Select(i => (mode & (1 << (8 - i))) != 0 ? letters[i % 3] : '-')]);
    }
}

public enum SortKey { Name, Size, Modified }

public static class EntrySort
{
    /// <summary>Carpetas primero siempre; dentro, por la clave elegida (nombre con números en orden natural).</summary>
    public static IReadOnlyList<RemoteEntry> Sorted(IEnumerable<RemoteEntry> entries, SortKey key = SortKey.Name, bool ascending = true)
    {
        var list = entries.ToList();
        list.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            var byName = NaturalCompare(a.Name, b.Name);
            var order = key switch
            {
                SortKey.Size => a.Size == b.Size ? byName : a.Size.CompareTo(b.Size),
                SortKey.Modified => (a.Modified ?? DateTimeOffset.MinValue) == (b.Modified ?? DateTimeOffset.MinValue)
                    ? byName : (a.Modified ?? DateTimeOffset.MinValue).CompareTo(b.Modified ?? DateTimeOffset.MinValue),
                _ => byName,
            };
            return ascending ? order : -order;
        });
        return list;
    }

    /// <summary>Como el Explorador/Finder: «file2» antes que «file10», sin distinguir mayúsculas.</summary>
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++;
                j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

/// <summary>Tipo de archivo para el ícono y el color del explorador (spec 6.4).</summary>
public enum FileKind { Folder, Config, Code, Data, Document, Archive, Image, Backup, Other }

public static partial class FileKinds
{
    private static readonly HashSet<string> ConfigExt = ["env", "yml", "yaml", "toml", "ini", "conf", "cfg", "properties"];
    private static readonly HashSet<string> CodeExt = ["sh", "bash", "zsh", "py", "js", "ts", "mjs", "cjs", "jsx", "tsx", "php", "rb", "go",
        "ps1", "psm1", "cs", "java", "kt", "swift", "rs", "c", "h", "cpp", "lua", "pl", "bat", "cmd"];
    private static readonly HashSet<string> DataExt = ["json", "xml", "csv", "sql", "db", "sqlite", "sqlite3", "tsv", "parquet"];
    private static readonly HashSet<string> DocumentExt = ["md", "markdown", "txt", "log", "rst", "pdf", "doc", "docx"];
    private static readonly HashSet<string> ArchiveExt = ["zip", "tar", "gz", "tgz", "7z", "rar", "bz2", "xz", "zst"];
    private static readonly HashSet<string> ImageExt = ["png", "jpg", "jpeg", "gif", "svg", "webp", "ico", "bmp", "tiff"];

    [GeneratedRegex(@"\.bak(\.\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupRegex();

    public static bool IsBackup(string name) => BackupRegex().IsMatch(name);

    public static string Extension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? "" : name[(dot + 1)..].ToLowerInvariant();
    }

    public static FileKind Of(string name, bool isDirectory)
    {
        if (isDirectory) return FileKind.Folder;
        if (IsBackup(name)) return FileKind.Backup;
        var lower = name.ToLowerInvariant();
        if (lower.StartsWith(".env") || lower.StartsWith("docker-compose") || lower.StartsWith("dockerfile") || lower == "nginx.conf")
            return FileKind.Config;
        if (lower.StartsWith("readme") || lower.StartsWith("license") || lower.StartsWith("changelog")) return FileKind.Document;
        var ext = Extension(lower);
        if (ConfigExt.Contains(ext)) return FileKind.Config;
        if (CodeExt.Contains(ext)) return FileKind.Code;
        if (DataExt.Contains(ext)) return FileKind.Data;
        if (DocumentExt.Contains(ext)) return FileKind.Document;
        if (ArchiveExt.Contains(ext)) return FileKind.Archive;
        if (ImageExt.Contains(ext)) return FileKind.Image;
        return FileKind.Other;
    }

    /// <summary>Imágenes, comprimidos y binarios conocidos se descargan; lo demás va al editor
    /// (que, si resulta binario o &gt; 5 MB, ofrece descargarlo).</summary>
    public static bool OpensInEditor(string name) => Of(name, false) switch
    {
        FileKind.Image or FileKind.Archive => false,
        _ => Extension(name) is not ("db" or "sqlite" or "sqlite3" or "pdf" or "doc" or "docx" or "xls" or "xlsx" or "parquet" or "exe" or "dll" or "msi"),
    };
}
