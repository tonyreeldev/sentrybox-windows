using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace SentryBox.Core;

public enum SshFileKind { SshConfig, PrivateKey, PublicKey, PuttyKey, Tabby, Text }

/// <summary>Dónde buscar perfiles que ya usan una clave (para sacar de ahí la IP, el usuario y el puerto).</summary>
public sealed record ProfileSources(string SshConfig, string Tabby)
{
    /// <summary>~/.ssh/config y el config.yaml de Tabby para Windows (%APPDATA%\tabby).</summary>
    public static ProfileSources Default => new(SshConfigLoader.DefaultPath,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "tabby", "config.yaml"));
}

/// <summary>
/// Saca datos de conexión de cualquier archivo SSH que se elija (port de SSHFileImport de la Mac): config de
/// OpenSSH, config de Tabby, clave privada o pública, clave de PuTTY o una nota de texto. En Windows la .ppk
/// sirve como clave (SSH.NET la lee); en la Mac solo se aprovechaba su comentario.
/// </summary>
public static partial class SshFileImport
{
    public static IReadOnlyList<ImportedHost> Load(string path, ProfileSources? sources = null)
    {
        sources ??= ProfileSources.Default;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
        switch (Kind(text))
        {
            case SshFileKind.SshConfig: return SshConfigLoader.Load(path);
            case SshFileKind.Tabby: return TabbyProfiles(text);
            case SshFileKind.PrivateKey: return FromKey(path, comment: null, sources);
            case SshFileKind.PublicKey:
                var comment = PublicKeyComment(text);
                if (path.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) && File.Exists(path[..^4]))
                    return FromKey(path[..^4], comment, sources);
                return FromComment(comment, identity: null, Path.GetFileNameWithoutExtension(path), sources);
            case SshFileKind.PuttyKey:
                var puttyComment = text.Split('\n').Select(l => l.TrimEnd('\r'))
                    .FirstOrDefault(l => l.StartsWith("Comment:"))?["Comment:".Length..].Trim();
                return FromKey(path, puttyComment, sources);
            default: return LabeledText(text);
        }
    }

    public static SshFileKind Kind(string text)
    {
        var head = text.Trim();
        if (head.StartsWith("-----BEGIN ") && head[..Math.Min(80, head.Length)].Contains("PRIVATE KEY")) return SshFileKind.PrivateKey;
        if (head.StartsWith("PuTTY-User-Key-File")) return SshFileKind.PuttyKey;
        if (head.StartsWith("ssh-") || head.StartsWith("ecdsa-") || head.StartsWith("sk-")) return SshFileKind.PublicKey;
        if (TabbyRegex().IsMatch(text)) return SshFileKind.Tabby;
        if (SshConfigParser.Parse(text).Count > 0) return SshFileKind.SshConfig;
        return SshFileKind.Text;
    }

    [GeneratedRegex(@"(?m)^profiles:\s*$")]
    private static partial Regex TabbyRegex();

    /// <summary>"usuario@host" → (usuario, host). Cualquier otro comentario no dice nada útil.</summary>
    public static (string? User, string? Host) ParseComment(string comment)
    {
        var parts = comment.Trim().Split('@');
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || parts[1].Contains(' ')) return (null, null);
        return (parts[0], parts[1]);
    }

    // ── Claves ──

    private static string? PublicKeyComment(string line)
    {
        var fields = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length == 3 ? fields[2].Trim() : null;
    }

    private static List<ImportedHost> FromKey(string key, string? comment, ProfileSources sources)
    {
        var identity = SshPaths.Abbreviate(key);
        var profiles = ProfilesUsing(key, sources);
        if (profiles.Count > 0) return [.. profiles.Select(h => h with { IdentityFile = identity })];
        if (comment is null && File.Exists(key + ".pub"))
            try { comment = PublicKeyComment(File.ReadAllText(key + ".pub")); } catch { /* sin .pub legible */ }
        comment ??= CommentFromKeygen(key);
        return FromComment(comment, identity, Path.GetFileName(key), sources);
    }

    /// <summary>Comentario de una clave OpenSSH sin frase, con el ssh-keygen de Windows (si está instalado).</summary>
    private static string? CommentFromKeygen(string key)
    {
        var keygen = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh-keygen.exe");
        if (!File.Exists(keygen)) return null;
        try
        {
            var psi = new ProcessStartInfo(keygen)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            // Con frase, -P "" falla sin preguntar.
            foreach (var a in new[] { "-y", "-P", "", "-f", key }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? PublicKeyComment(output.Result) : null;
        }
        catch { return null; }
    }

    private static List<ImportedHost> FromComment(string? comment, string? identity, string fallbackName, ProfileSources sources)
    {
        var (user, host) = comment is null ? (null, null) : ParseComment(comment);
        if (user is not null && host is not null)
        {
            // "deployer@app-prod": un perfil del mismo usuario cuyo nombre o host coincide trae la IP real.
            static string Squash(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
            var matches = AllProfiles(sources)
                .Where(p => p.User == user && (p.HostName == host || Squash(p.Alias).Contains(Squash(host)))).ToList();
            if (matches.Count > 0) return [.. matches.Select(h => identity is null ? h : h with { IdentityFile = identity })];
        }
        return [new ImportedHost(host ?? fallbackName, host ?? "", user, 22, identity, null)];
    }

    private static List<ImportedHost> ProfilesUsing(string key, ProfileSources sources)
    {
        static string Canonical(string path)
        {
            try { return Path.GetFullPath(SshPaths.ResolveKeyPath(path)); } catch { return path; }
        }
        var target = Canonical(key);
        return [.. AllProfiles(sources).Where(h => h.IdentityFile is { } f && string.Equals(Canonical(f), target, StringComparison.OrdinalIgnoreCase))];
    }

    private static List<ImportedHost> AllProfiles(ProfileSources sources)
    {
        var all = new List<ImportedHost>(SshConfigLoader.Load(sources.SshConfig, mergeAliases: false));
        try { if (File.Exists(sources.Tabby)) all.AddRange(TabbyProfiles(File.ReadAllText(sources.Tabby))); }
        catch { /* sin Tabby */ }
        return all;
    }

    // ── Tabby ──

    /// <summary>Lector mínimo del config.yaml de Tabby: perfiles <c>type: ssh</c> con host, user, port y la primera clave.</summary>
    public static IReadOnlyList<ImportedHost> TabbyProfiles(string yaml)
    {
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == "profiles:" && !l.StartsWith(' '));
        if (start < 0) return [];
        var items = new List<List<string>>();
        int? itemIndent = null;
        foreach (var line in lines[(start + 1)..])
        {
            var indent = line.TakeWhile(c => c == ' ').Count();
            var body = line[indent..];
            if (body.Length == 0 || body.StartsWith('#')) continue;
            if (indent == 0) break; // fin de la lista de perfiles
            if (body.StartsWith("- ") && (itemIndent is null || indent == itemIndent))
            {
                itemIndent = indent;
                items.Add(["  " + body[2..]]);
            }
            else if (items.Count > 0) items[^1].Add(line);
        }
        return [.. items.Select(TabbyProfile).OfType<ImportedHost>()];
    }

    private static ImportedHost? TabbyProfile(List<string> lines)
    {
        var fields = new Dictionary<string, string>();
        string? key = null;
        int? keysIndent = null;
        foreach (var line in lines)
        {
            var indent = line.TakeWhile(c => c == ' ').Count();
            var body = line.Trim();
            if (keysIndent is { } ki)
            {
                if (indent <= ki && (!body.StartsWith("- ") || indent < ki)) keysIndent = null;
                else
                {
                    if (body.StartsWith("- ")) body = body[2..].Trim();
                    if (key is null && body.Length > 0 && body is not (">-" or ">" or "|" or "|-")) key = Unquote(body);
                    continue;
                }
            }
            var colon = body.IndexOf(':');
            if (colon < 0) continue;
            var name = body[..colon];
            var value = Unquote(body[(colon + 1)..].Trim());
            if (name == "privateKeys") { keysIndent = indent; continue; }
            if (!fields.ContainsKey(name) && value.Length > 0) fields[name] = value;
        }
        if (fields.GetValueOrDefault("type") != "ssh" || !fields.TryGetValue("host", out var host)) return null;
        if (key is not null && key.StartsWith("file://"))
            key = Uri.TryCreate(key, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.AbsolutePath) : key[7..];
        // file:///C:/Users/x/.ssh/k → /C:/Users/x/.ssh/k
        if (key is not null && Regex.IsMatch(key, "^/[A-Za-z]:/")) key = key[1..];
        return new ImportedHost(fields.GetValueOrDefault("name") ?? host, host, fields.GetValueOrDefault("user"),
            int.TryParse(fields.GetValueOrDefault("port"), out var port) ? port : 22, key, null);
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')) ? s[1..^1] : s;

    // ── Texto libre ──

    private static readonly (string Field, string[] Words)[] Labels =
    [
        ("name", ["nombre", "name", "alias"]),
        ("host", ["host", "hostname", "ip", "servidor", "server", "dirección", "direccion"]),
        ("user", ["usuario", "user", "username"]),
        ("port", ["puerto", "port"]),
        ("key", ["llave privada", "clave privada", "private key", "identityfile", "llave", "clave"]),
    ];

    /// <summary>Notas como "Host: 192.0.2.5 / Usuario: deployer"; si no hay etiquetas, la primera IP (y <c>usuario@</c> o <c>-p</c>).</summary>
    public static IReadOnlyList<ImportedHost> LabeledText(string text)
    {
        var found = new Dictionary<string, string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Replace("*", "").Replace("`", "").Trim('-', '#', '>', ' ', '\t');
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var label = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            var field = Labels.FirstOrDefault(l => l.Words.Contains(label)).Field;
            if (value.Length == 0 || field is null || found.ContainsKey(field)) continue;
            var token = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            switch (field)
            {
                case "name": found[field] = value; break;
                // Rutas de Mac/Linux (/…, ~…) y de Windows (C:\…).
                case "key": if (value.StartsWith('/') || value.StartsWith('~') || WindowsPathRegex().IsMatch(value)) found[field] = value; break;
                case "port": if (int.TryParse(token, out _)) found[field] = token; break;
                case "host": if (HostTokenRegex().IsMatch(token)) found[field] = token; break;
                default: found[field] = token; break;
            }
        }
        if (!found.ContainsKey("host") && FirstIpRegex().Match(text) is { Success: true } m)
        {
            found["host"] = m.Groups[2].Value;
            if (m.Groups[1].Success && !found.ContainsKey("user")) found["user"] = m.Groups[1].Value;
            if (!found.ContainsKey("port") && DashPRegex().Match(text) is { Success: true } p) found["port"] = p.Groups[1].Value;
        }
        if (!found.TryGetValue("host", out var h)) return [];
        return [new ImportedHost(found.GetValueOrDefault("name") ?? h, h, found.GetValueOrDefault("user"),
            int.TryParse(found.GetValueOrDefault("port"), out var port) ? port : 22, found.GetValueOrDefault("key"), null)];
    }

    [GeneratedRegex(@"^[A-Za-z]:[\\/]")]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex HostTokenRegex();

    [GeneratedRegex(@"(?:([A-Za-z0-9._-]+)@)?\b(\d{1,3}(?:\.\d{1,3}){3})\b")]
    private static partial Regex FirstIpRegex();

    [GeneratedRegex(@"-p\s*(\d{1,5})\b")]
    private static partial Regex DashPRegex();
}
