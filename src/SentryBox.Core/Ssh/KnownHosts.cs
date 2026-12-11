using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SentryBox.Core;

/// <summary>Una clave de servidor: su tipo ("ssh-ed25519"…) y el blob en formato SSH.</summary>
public sealed record HostKey(string Type, byte[] Blob)
{
    /// <summary>Huella como la muestra ssh: "SHA256:" + base64 sin relleno.</summary>
    public string Fingerprint => "SHA256:" + Convert.ToBase64String(SHA256.HashData(Blob)).TrimEnd('=');

    public string Base64 => Convert.ToBase64String(Blob);

    /// <summary>"ED25519", "RSA", "ECDSA"… para mostrar.</summary>
    public string Label => Type switch
    {
        "ssh-ed25519" => "ED25519",
        "ssh-rsa" => "RSA",
        _ when Type.StartsWith("ecdsa") => "ECDSA",
        _ => Type,
    };

    /// <summary>Lee el tipo del propio blob (el primer campo es su nombre). null si el blob no es válido.</summary>
    public static HostKey? FromBlob(byte[] blob)
    {
        if (blob.Length < 4) return null;
        var len = (blob[0] << 24) | (blob[1] << 16) | (blob[2] << 8) | blob[3];
        if (len <= 0 || len > blob.Length - 4) return null;
        return new HostKey(Encoding.ASCII.GetString(blob, 4, len), blob);
    }

    public bool SameAs(HostKey other) => Type == other.Type && Blob.AsSpan().SequenceEqual(other.Blob);
}

public abstract record HostKeyStatus
{
    private HostKeyStatus() { }
    public sealed record Known : HostKeyStatus;
    /// <summary>Primera vez: el host no está en known_hosts.</summary>
    public sealed record Unknown(HostKey Received) : HostKeyStatus;
    /// <summary>El host está en known_hosts con otra clave. <paramref name="Expected"/>: la guardada.</summary>
    public sealed record Changed(HostKey Expected, HostKey Received) : HostKeyStatus;
}

/// <summary>
/// El archivo known_hosts de OpenSSH (el mismo que usa ssh.exe): nombres en claro, listas con comas,
/// "[host]:puerto", comodines, negaciones y nombres cifrados ("|1|sal|hmac"). Las líneas con marcadores
/// (@cert-authority, @revoked) se ignoran.
/// </summary>
public sealed class KnownHosts(string path)
{
    public static string DefaultPath => Path.Combine(SshPaths.SshDir, "known_hosts");

    public string FilePath { get; } = path;

    /// <summary>Lo que ssh escribe y busca: "host" en el 22, "[host]:puerto" en otro.</summary>
    public static string HostPattern(string host, int port)
    {
        var h = Server.NormalizeHost(host);
        return port == 22 ? h : $"[{h}]:{port}";
    }

    /// <summary>Claves guardadas para ese host y puerto, en el orden del archivo.</summary>
    public IReadOnlyList<HostKey> Lookup(string host, int port)
    {
        var target = HostPattern(host, port);
        return [.. ReadLines().Select(l => Parse(l)).OfType<Entry>().Where(e => Matches(e.Patterns, target)).Select(e => e.Key)];
    }

    /// <summary>Tipos de clave conocidos del host (para pedir al servidor uno de esos, como hace ssh).</summary>
    public IReadOnlyList<string> KnownTypes(string host, int port) => [.. Lookup(host, port).Select(k => k.Type).Distinct()];

    public HostKeyStatus Check(string host, int port, HostKey received) => Evaluate(Lookup(host, port), received);

    public static HostKeyStatus Evaluate(IReadOnlyList<HostKey> known, HostKey received)
    {
        if (known.Any(k => k.SameAs(received))) return new HostKeyStatus.Known();
        var expected = known.FirstOrDefault(k => k.Type == received.Type) ?? known.FirstOrDefault();
        return expected is null ? new HostKeyStatus.Unknown(received) : new HostKeyStatus.Changed(expected, received);
    }

    /// <summary>
    /// Guarda la clave con el patrón correcto, al final del archivo y sin reescribir lo demás.
    /// <paramref name="replacing"/>: antes quita las líneas de ese host (también las cifradas), byte a byte.
    /// No toca known_hosts.old, que es el respaldo del usuario.
    /// </summary>
    public void Trust(string host, int port, HostKey key, bool replacing)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        var data = File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : [];
        var target = HostPattern(host, port);

        var output = new MemoryStream();
        if (replacing)
        {
            var start = 0;
            while (start < data.Length)
            {
                var nl = Array.IndexOf(data, (byte)'\n', start);
                var end = nl < 0 ? data.Length : nl + 1;
                var line = Encoding.UTF8.GetString(data, start, end - start);
                if (!(Parse(line) is { } e && Matches(e.Patterns, target))) output.Write(data, start, end - start);
                start = end;
            }
        }
        else output.Write(data);

        if (output.Length > 0)
        {
            output.Position = output.Length - 1;
            if (output.ReadByte() != '\n') output.WriteByte((byte)'\n');
        }
        output.Write(Encoding.ASCII.GetBytes($"{target} {key.Type} {key.Base64}\n"));

        var tmp = FilePath + ".sentrybox-tmp";
        File.WriteAllBytes(tmp, output.ToArray());
        File.Move(tmp, FilePath, overwrite: true);
    }

    private IEnumerable<string> ReadLines()
    {
        if (!File.Exists(FilePath)) return [];
        try { return File.ReadAllLines(FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private sealed record Entry(string Patterns, HostKey Key);

    private static Entry? Parse(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line[0] == '#' || line[0] == '@') return null;
        var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return null;
        try
        {
            var key = new HostKey(parts[1], Convert.FromBase64String(parts[2]));
            return new Entry(parts[0], key);
        }
        catch (FormatException) { return null; }
    }

    /// <summary>¿La lista de patrones de una línea incluye el host? Una negación que coincide la descarta.</summary>
    internal static bool Matches(string patterns, string target)
    {
        var matched = false;
        foreach (var p in patterns.Split(','))
        {
            if (p.Length == 0) continue;
            if (p.StartsWith("|1|"))
            {
                if (HashedMatches(p, target)) matched = true;
                continue;
            }
            var negated = p[0] == '!';
            var pattern = negated ? p[1..] : p;
            if (!WildcardMatches(pattern, target)) continue;
            if (negated) return false;
            matched = true;
        }
        return matched;
    }

    private static bool WildcardMatches(string pattern, string target)
    {
        if (pattern.IndexOfAny(['*', '?']) < 0) return string.Equals(pattern, target, StringComparison.OrdinalIgnoreCase);
        var regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(target, regex, RegexOptions.IgnoreCase);
    }

    /// <summary>"|1|base64(sal)|base64(HMAC-SHA1(sal, host))", como HashKnownHosts.</summary>
    private static bool HashedMatches(string pattern, string target)
    {
        var parts = pattern.Split('|');
        if (parts.Length != 4) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var hash = Convert.FromBase64String(parts[3]);
            var computed = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(target.ToLowerInvariant()));
            return CryptographicOperations.FixedTimeEquals(computed, hash);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Línea cifrada para un host (solo para pruebas: así escribe ssh con HashKnownHosts).</summary>
    internal static string HashedPattern(string target, byte[] salt) =>
        $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(target)))}";
}
