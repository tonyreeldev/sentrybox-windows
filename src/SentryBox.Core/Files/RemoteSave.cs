using System.Text;

namespace SentryBox.Core.Files;

public abstract record SaveOutcome
{
    private SaveOutcome() { }
    public sealed record Saved(string? Backup) : SaveOutcome;
    public sealed record Conflict(byte[] Current) : SaveOutcome;
    public sealed record DeletedOnServer : SaveOutcome;
    public sealed record CannotBackup : SaveOutcome;
}

/// <summary>Guardado de un archivo remoto con respaldos rotativos (spec 6.3.1, igual que la Mac).</summary>
public static class RemoteSave
{
    public const int BackupCount = 5;

    /// <summary>p.bak, p.bak.1 … p.bak.4.</summary>
    public static IReadOnlyList<string> BackupNames(string path) =>
        [path + ".bak", .. Enumerable.Range(1, BackupCount - 1).Select(i => $"{path}.bak.{i}")];

    /// <summary>Archivos nuevos: privados si suelen guardar secretos.</summary>
    public static int NewFileMode(string name)
    {
        var n = name.ToLowerInvariant();
        return n.StartsWith(".env") || n.EndsWith(".key") || n.EndsWith(".pem") ? 0b110_000_000 : 0b110_100_100;
    }

    /// <param name="original">Bytes que se abrieron (null para un archivo nuevo).</param>
    public static async Task<SaveOutcome> Save(byte[] data, string path, byte[]? original, IRemoteFiles files,
        bool force = false, bool skipBackup = false)
    {
        // 1. Estado actual en el servidor.
        if (await files.Stat(path) is not { } entry)
        {
            if (original is not null && !force) return new SaveOutcome.DeletedOnServer();
            await files.Upload(data, path);
            await files.Chmod(path, NewFileMode(RemotePath.Name(path)));
            return new SaveOutcome.Saved(null);
        }
        var current = await files.Download(path);
        // 2. ¿Lo cambió alguien desde que se abrió?
        if ((original is null || !current.AsSpan().SequenceEqual(original)) && !force) return new SaveOutcome.Conflict(current);
        string? backup = null;
        if (!skipBackup)
        {
            var names = BackupNames(path);
            try
            {
                // 3. Rotar: se pierde el más antiguo.
                if (await files.Stat(names[BackupCount - 1]) is not null) await files.Remove(names[BackupCount - 1]);
                for (var i = BackupCount - 2; i >= 0; i--)
                    if (await files.Stat(names[i]) is not null) await files.Rename(names[i], names[i + 1]);
                // 4. Respaldo con los permisos exactos del original.
                await files.Upload(current, names[0]);
            }
            catch (RemoteFilesException e) when (e.Kind == RemoteFilesErrorKind.PermissionDenied)
            {
                return new SaveOutcome.CannotBackup();
            }
            try
            {
                // Un enlace simbólico se lista con su propio modo: el de su destino no se conoce, el respaldo queda privado.
                await files.Chmod(names[0], entry.IsSymlink ? 0b110_000_000 : Permissions.Octal(entry.Permissions));
            }
            catch
            {
                try { await files.Remove(names[0]); } catch { /* se informa el error original */ }
                throw;
            }
            backup = RemotePath.Name(names[0]);
        }
        // 5. Sobrescribir conserva dueño y permisos.
        await files.Upload(data, path);
        return new SaveOutcome.Saved(backup);
    }

    /// <summary>Respaldos existentes, del más reciente (.bak) al más antiguo.</summary>
    public static async Task<IReadOnlyList<RemoteEntry>> Backups(string path, IRemoteFiles files)
    {
        var names = BackupNames(path).Select(RemotePath.Name);
        var entries = await files.List(RemotePath.Parent(path));
        return [.. names.Select(n => entries.FirstOrDefault(e => e.Name == n)).OfType<RemoteEntry>()];
    }
}

public enum TextEncodingKind { Utf8, Utf8Bom, Latin1 }
public enum LineEnding { Lf, CrLf, Mixed }

public sealed class TextEncodeException() : Exception("El texto tiene caracteres que Latin-1 no admite");

/// <summary>
/// Texto de un archivo remoto que, al guardarse, vuelve con su misma codificación y finales de línea.
/// Text usa "\n" salvo con finales mixtos, donde se deja tal cual.
/// </summary>
public sealed record TextDocument(string Text, TextEncodingKind Encoding, LineEnding LineEnding, bool EndsWithNewline, int? IndentSpaces)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public enum DecodeStatus { Text, Binary, TooLarge }

    public static (DecodeStatus Status, TextDocument? Document) Decode(byte[] data, string fileName)
    {
        if (data.Length > MaxBytes) return (DecodeStatus.TooLarge, null);
        if (LooksBinary(data.AsSpan(0, Math.Min(8192, data.Length)))) return (DecodeStatus.Binary, null);
        TextEncodingKind encoding;
        string raw;
        try
        {
            if (data.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF])) { raw = StrictUtf8.GetString(data, 3, data.Length - 3); encoding = TextEncodingKind.Utf8Bom; }
            else { raw = StrictUtf8.GetString(data); encoding = TextEncodingKind.Utf8; }
        }
        catch (DecoderFallbackException)
        {
            raw = System.Text.Encoding.Latin1.GetString(data);
            encoding = TextEncodingKind.Latin1;
        }
        int crlf = 0, lf = 0, loneCr = 0;
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == 0x0A) { if (i > 0 && data[i - 1] == 0x0D) crlf++; else lf++; }
            if (data[i] == 0x0D && (i + 1 == data.Length || data[i + 1] != 0x0A)) loneCr++;
        }
        var ending = loneCr > 0 || (crlf > 0 && lf > 0) ? LineEnding.Mixed : crlf > 0 ? LineEnding.CrLf : LineEnding.Lf;
        var text = ending == LineEnding.CrLf ? raw.Replace("\r\n", "\n") : raw;
        return (DecodeStatus.Text, new TextDocument(text, encoding, ending,
            data.Length > 0 && data[^1] is 0x0A or 0x0D, DetectIndent(text, fileName)));
    }

    /// <summary>Un NUL, o más del 1 % de caracteres de control (salvo tab, saltos, avance de página y escape).</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.IsEmpty) return false;
        if (sample.Contains((byte)0)) return true;
        var controls = 0;
        foreach (var b in sample)
            if ((b < 0x20 && b is not (0x09 or 0x0A or 0x0D or 0x0C or 0x1B)) || b == 0x7F) controls++;
        return controls * 100 > sample.Length;
    }

    /// <summary>Sangría más usada: null = tabuladores; si no, espacios (2–8). Sin sangría: 2 en YAML, 4 en lo demás.</summary>
    public static int? DetectIndent(string text, string fileName)
    {
        int tabLines = 0, spaceLines = 0, minSpaces = int.MaxValue;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line[0] == '\t') { tabLines++; continue; }
            var n = line.TakeWhile(c => c == ' ').Count();
            if (n > 0 && n < line.Length) { spaceLines++; minSpaces = Math.Min(minSpaces, n); }
        }
        if (tabLines > spaceLines) return null;
        if (spaceLines > 0) return Math.Clamp(minSpaces, 2, 8);
        var lower = fileName.ToLowerInvariant();
        return lower.EndsWith(".yml") || lower.EndsWith(".yaml") ? 2 : 4;
    }

    public byte[] Encoded()
    {
        var body = LineEnding == LineEnding.CrLf ? Text.Replace("\n", "\r\n") : Text;
        switch (Encoding)
        {
            case TextEncodingKind.Utf8: return System.Text.Encoding.UTF8.GetBytes(body);
            case TextEncodingKind.Utf8Bom: return [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(body)];
            default:
                if (body.Any(c => c > 0xFF)) throw new TextEncodeException();
                return System.Text.Encoding.Latin1.GetBytes(body);
        }
    }

    public string Label =>
        (LineEnding switch { LineEnding.Lf => "LF", LineEnding.CrLf => "CRLF", _ => "Mixto" }) + " · " +
        (Encoding switch { TextEncodingKind.Utf8 => "UTF-8", TextEncodingKind.Utf8Bom => "UTF-8 con BOM", _ => "Latin-1" });
}

/// <summary>Diferencias por líneas (LCS), con el prefijo y el sufijo comunes recortados antes.</summary>
public static class LineDiff
{
    public enum Change { Same, Added, Removed }
    public sealed record Line(Change Change, string Text);

    /// <summary>Por encima de esto (celdas de la tabla LCS) el bloque se muestra como quitado + añadido.</summary>
    private const long MaxCells = 25_000_000;

    private static string[] Lines(string s) => s.Length == 0 ? [] : s.Split('\n');

    public static IReadOnlyList<Line> Diff(string oldText, string newText)
    {
        var a = Lines(oldText);
        var b = Lines(newText);
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(1 + suffix)] == b[^(1 + suffix)]) suffix++;
        var output = new List<Line>();
        output.AddRange(a[..prefix].Select(l => new Line(Change.Same, l)));
        output.AddRange(Middle(a[prefix..(a.Length - suffix)], b[prefix..(b.Length - suffix)]));
        output.AddRange(a[(a.Length - suffix)..].Select(l => new Line(Change.Same, l)));
        return output;
    }

    private static IEnumerable<Line> Middle(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length;
        if (n == 0) return b.Select(l => new Line(Change.Added, l));
        if (m == 0) return a.Select(l => new Line(Change.Removed, l));
        if ((long)n * m > MaxCells) return a.Select(l => new Line(Change.Removed, l)).Concat(b.Select(l => new Line(Change.Added, l)));
        var w = m + 1;
        var lcs = new int[(n + 1) * w];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i * w + j] = a[i] == b[j] ? lcs[(i + 1) * w + j + 1] + 1 : Math.Max(lcs[(i + 1) * w + j], lcs[i * w + j + 1]);
        var output = new List<Line>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y]) { output.Add(new Line(Change.Same, a[x])); x++; y++; }
            else if (lcs[(x + 1) * w + y] >= lcs[x * w + y + 1]) { output.Add(new Line(Change.Removed, a[x])); x++; }
            else { output.Add(new Line(Change.Added, b[y])); y++; }
        }
        output.AddRange(a[x..].Select(l => new Line(Change.Removed, l)));
        output.AddRange(b[y..].Select(l => new Line(Change.Added, l)));
        return output;
    }

    /// <summary>Líneas modificadas para la barra del editor (lineal, por multiconjunto; sin LCS).</summary>
    public static int ChangedLines(string oldText, string newText)
    {
        var counts = new Dictionary<string, int>();
        foreach (var l in Lines(oldText)) counts[l] = counts.GetValueOrDefault(l) + 1;
        var added = 0;
        foreach (var l in Lines(newText))
            if (counts.TryGetValue(l, out var c) && c > 0) counts[l] = c - 1; else added++;
        return Math.Max(added, counts.Values.Sum());
    }
}
