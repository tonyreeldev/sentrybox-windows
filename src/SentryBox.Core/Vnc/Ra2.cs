// RA2 (RSA-AES de RealVNC): port de la reimplementación en Swift de la versión de Mac, hecha estudiando
// TigerVNC (common/rfb/CSecurityRSAAES.cxx y common/rdr/AES*Stream.cxx, GPL-2.0-or-later). No contiene código de TigerVNC.
using System.Security.Cryptography;

namespace SentryBox.Core.Vnc;

/// <summary>AES-EAX (Bellare, Rogaway y Wagner): CTR para cifrar y OMAC (CMAC) para autenticar. Etiqueta de 16 bytes.</summary>
public static class Eax
{
    public static byte[] Seal(byte[] key, byte[] nonce, byte[] ad, byte[] plaintext)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var n = Omac(aes, 0, nonce);
        var h = Omac(aes, 1, ad);
        var c = Ctr(aes, n, plaintext);
        var cmac = Omac(aes, 2, c);
        var outp = new byte[c.Length + 16];
        c.CopyTo(outp, 0);
        for (var i = 0; i < 16; i++) outp[c.Length + i] = (byte)(n[i] ^ h[i] ^ cmac[i]);
        return outp;
    }

    public static byte[] Open(byte[] key, byte[] nonce, byte[] ad, byte[] sealedData)
    {
        if (sealedData.Length < 16) throw RfbException.Invalid("mensaje cifrado incompleto");
        var c = sealedData[..^16];
        var tag = sealedData[^16..];
        using var aes = Aes.Create();
        aes.Key = key;
        var n = Omac(aes, 0, nonce);
        var h = Omac(aes, 1, ad);
        var cmac = Omac(aes, 2, c);
        var diff = 0;
        for (var i = 0; i < 16; i++) diff |= tag[i] ^ n[i] ^ h[i] ^ cmac[i];
        if (diff != 0) throw RfbException.Invalid("mensaje cifrado alterado");
        return Ctr(aes, n, c);
    }

    /// <summary>OMAC^t(M) = CMAC(K, [t]₁₆ ‖ M).</summary>
    private static byte[] Omac(Aes aes, byte tweak, byte[] m)
    {
        var input = new byte[16 + m.Length];
        input[15] = tweak;
        m.CopyTo(input, 16);
        return Cmac(aes, input);
    }

    internal static byte[] Cmac(Aes aes, byte[] m)
    {
        var k1 = Double(aes.EncryptEcb(new byte[16], PaddingMode.None));
        var k2 = Double(k1);
        var blocks = Math.Max(1, (m.Length + 15) / 16);
        var last = new byte[16];
        var tail = m.AsSpan((blocks - 1) * 16);
        tail.CopyTo(last);
        if (tail.Length == 16)
            for (var i = 0; i < 16; i++) last[i] ^= k1[i];
        else
        {
            last[tail.Length] = 0x80;
            for (var i = 0; i < 16; i++) last[i] ^= k2[i];
        }
        // Los bloques completos previos de una vez: CBC con IV cero; el último bloque cifrado es el estado.
        var x = new byte[16];
        if (blocks > 1)
        {
            var cbc = aes.EncryptCbc(m.AsSpan(0, (blocks - 1) * 16), new byte[16], PaddingMode.None);
            x = cbc[^16..];
        }
        for (var i = 0; i < 16; i++) x[i] ^= last[i];
        return aes.EncryptEcb(x, PaddingMode.None);
    }

    /// <summary>Multiplicación por x en GF(2¹²⁸) (subclaves de CMAC).</summary>
    internal static byte[] Double(byte[] b)
    {
        var o = new byte[16];
        for (var i = 0; i < 16; i++) o[i] = (byte)(b[i] << 1 | (i < 15 ? b[i + 1] >> 7 : 0));
        if ((b[0] & 0x80) != 0) o[15] ^= 0x87;
        return o;
    }

    /// <summary>CTR con contador big-endian de 128 bits.</summary>
    private static byte[] Ctr(Aes aes, byte[] start, byte[] m)
    {
        if (m.Length == 0) return [];
        var blocks = (m.Length + 15) / 16;
        var counters = new byte[blocks * 16];
        var ctr = (byte[])start.Clone();
        for (var b = 0; b < blocks; b++)
        {
            ctr.CopyTo(counters, b * 16);
            for (var i = 15; i >= 0; i--) if (++ctr[i] != 0) break;
        }
        var stream = aes.EncryptEcb(counters, PaddingMode.None);
        var o = new byte[m.Length];
        for (var i = 0; i < m.Length; i++) o[i] = (byte)(m[i] ^ stream[i]);
        return o;
    }
}

/// <summary>Nonce de RA2: entero de 128 bits little-endian que empieza en cero y sube uno por mensaje.</summary>
public sealed class NonceCounter
{
    private readonly byte[] _bytes = new byte[16];

    public byte[] Next()
    {
        var current = (byte[])_bytes.Clone();
        for (var i = 0; i < 16; i++) if (++_bytes[i] != 0) break;
        return current;
    }
}

public static class Ra2Keys
{
    /// <summary>Clave para leer (servidor → cliente) y para escribir (cliente → servidor).</summary>
    public static (byte[] Read, byte[] Write) Derive(byte[] clientRandom, byte[] serverRandom, int keyBits)
    {
        if (keyBits == 128)
            return (SHA1.HashData([.. clientRandom, .. serverRandom])[..16], SHA1.HashData([.. serverRandom, .. clientRandom])[..16]);
        return (SHA256.HashData([.. clientRandom, .. serverRandom]), SHA256.HashData([.. serverRandom, .. clientRandom]));
    }
}

/// <summary>Canal cifrado de RA2: cada mensaje es u16 longitud (dato asociado) + AES-EAX + MAC de 16 bytes.
/// El nonce es un contador por sentido; cifrar y enviar van juntos bajo un candado para no invertir nonces.</summary>
public sealed class EaxRfbStream(IRfbStream raw, byte[] readKey, byte[] writeKey) : IRfbStream
{
    private const int MaxMessage = 8192;
    private readonly NonceCounter _readNonce = new(), _writeNonce = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private byte[] _buffer = [];

    public async Task<byte[]> Read(int n)
    {
        while (_buffer.Length < n)
        {
            var head = await raw.Read(2);
            var length = head[0] << 8 | head[1];
            var sealedData = await raw.Read(length + 16);
            _buffer = [.. _buffer, .. Eax.Open(readKey, _readNonce.Next(), head, sealedData)];
        }
        var outp = _buffer[..n];
        _buffer = _buffer[n..];
        return outp;
    }

    public async Task Write(byte[] d)
    {
        await _write.WaitAsync();
        try
        {
            var frames = new List<byte>();
            var offset = 0;
            do
            {
                var end = Math.Min(offset + MaxMessage, d.Length);
                var chunk = d[offset..end];
                byte[] ad = [(byte)(chunk.Length >> 8), (byte)(chunk.Length & 0xFF)];
                frames.AddRange(ad);
                frames.AddRange(Eax.Seal(writeKey, _writeNonce.Next(), ad, chunk));
                offset = end;
            } while (offset < d.Length);
            await raw.Write([.. frames]);
        }
        finally { _write.Release(); }
    }
}

/// <summary>Clave pública RSA tal como viaja en RA2: u32 bits, módulo y exponente, ambos de (bits+7)/8 bytes.</summary>
public sealed record Ra2PublicKey(int Bits, byte[] N, byte[] E)
{
    public const int MinBits = 1024, MaxBits = 8192;
    public int Size => (Bits + 7) / 8;

    public static async Task<Ra2PublicKey> Read(IRfbStream io)
    {
        var h = await io.Read(4);
        var bits = (int)Math.Min((uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]), int.MaxValue);
        if (bits is < MinBits or > MaxBits) throw RfbException.Invalid($"clave RSA del servidor de {bits} bits");
        var size = (bits + 7) / 8;
        var n = await io.Read(size);
        var e = await io.Read(size);
        return new Ra2PublicKey(bits, n, e);
    }

    public byte[] Encoded => new RfbWriter().U32((uint)Bits).Bytes(N).Bytes(E).Data;

    /// <summary>SHA-256 de la clave codificada, en hex (lo que se guarda en vnc_known_hosts).</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoded));

    /// <summary>La «firma» que muestran RealVNC Server y Viewer: 8 primeros bytes del SHA-1, separados por «-».</summary>
    public string DisplayFingerprint => string.Join("-", SHA1.HashData(Encoded)[..8].Select(b => b.ToString("x2")));

    /// <summary>PKCS#1 v1.5 (como rsa_encrypt de nettle en TigerVNC).</summary>
    public byte[] Encrypt(byte[] d)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters { Modulus = Trim(N), Exponent = Trim(E) });
            return rsa.Encrypt(d, RSAEncryptionPadding.Pkcs1);
        }
        catch (CryptographicException) { throw RfbException.Invalid("clave RSA del servidor inválida"); }
    }

    internal static byte[] Trim(byte[] v)
    {
        var i = 0;
        while (i < v.Length - 1 && v[i] == 0) i++;
        return v[i..];
    }

    public bool Equals(Ra2PublicKey? other) => other is not null && Bits == other.Bits && N.AsSpan().SequenceEqual(other.N) && E.AsSpan().SequenceEqual(other.E);
    public override int GetHashCode() => HashCode.Combine(Bits, N.Length);
}

/// <summary>Par de claves efímero del cliente (no se guarda).</summary>
public sealed class Ra2KeyPair : IDisposable
{
    private readonly RSA _rsa;
    public Ra2PublicKey PublicKey { get; }

    private Ra2KeyPair(RSA rsa, Ra2PublicKey key) { _rsa = rsa; PublicKey = key; }

    public static Ra2KeyPair Generate(int bits)
    {
        var rsa = RSA.Create(bits);
        var p = rsa.ExportParameters(false);
        var size = (bits + 7) / 8;
        var n = Ra2PublicKey.Trim(p.Modulus!);
        var e = Ra2PublicKey.Trim(p.Exponent!);
        if (n.Length > size || e.Length > size) throw RfbException.Invalid("clave RSA generada incoherente");
        static byte[] Pad(byte[] d, int size) { var o = new byte[size]; d.CopyTo(o, size - d.Length); return o; }
        return new Ra2KeyPair(rsa, new Ra2PublicKey(bits, Pad(n, size), Pad(e, size)));
    }

    public byte[] Decrypt(byte[] d)
    {
        try { return _rsa.Decrypt(d, RSAEncryptionPadding.Pkcs1); }
        catch (CryptographicException) { throw RfbException.Invalid("no se pudo descifrar el dato del servidor"); }
    }

    public void Dispose() => _rsa.Dispose();
}

/// <summary>Seguridad RA2 de RealVNC: tipos 5 (AES-128), 129 (AES-256) y sus variantes «ne» 6 y 130,
/// que solo cifran la autenticación.</summary>
public sealed class Ra2SecurityHandler(int keyBits, bool allEncrypted, IVncHostKeyVerifier? verifier = null, string host = "", int port = 0)
    : ISecurityHandler
{
    private byte[] Hash(byte[] d) => keyBits == 128 ? SHA1.HashData(d) : SHA256.HashData(d);

    public async Task<IRfbStream?> Authenticate(IRfbStream io, VncCredentials credentials)
    {
        var serverKey = await Ra2PublicKey.Read(io);
        // Antes de enviar nada más: la clave tiene que estar confirmada.
        if (verifier is not null)
        {
            var check = verifier.Check(host, port, serverKey.Fingerprint);
            if (check != HostKeyCheck.Trusted)
                throw new RfbException(RfbErrorKind.HostKey)
                {
                    Fingerprint = serverKey.Fingerprint, DisplayFingerprint = serverKey.DisplayFingerprint,
                    Changed = check == HostKeyCheck.Changed,
                };
        }
        // El cliente usa una clave del mismo tamaño que la del servidor (como TigerVNC).
        Ra2KeyPair pair;
        try { pair = Ra2KeyPair.Generate(serverKey.Bits); }
        catch (CryptographicException) { pair = Ra2KeyPair.Generate(2048); }
        using var _ = pair;
        await io.Write(pair.PublicKey.Encoded);

        var clientRandom = RandomNumberGenerator.GetBytes(keyBits / 8);
        var sealedRandom = serverKey.Encrypt(clientRandom);
        await io.Write(new RfbWriter().U16((ushort)sealedRandom.Length).Bytes(sealedRandom).Data);

        var lh = await io.Read(2);
        var length = lh[0] << 8 | lh[1];
        if (length != pair.PublicKey.Size) throw RfbException.Invalid("dato aleatorio del servidor de tamaño incorrecto");
        var serverRandom = pair.Decrypt(await io.Read(length));
        if (serverRandom.Length != keyBits / 8) throw RfbException.Invalid("dato aleatorio del servidor de tamaño incorrecto");

        var (readKey, writeKey) = Ra2Keys.Derive(clientRandom, serverRandom, keyBits);
        var enc = new EaxRfbStream(io, readKey, writeKey);
        await enc.Write(Hash([.. pair.PublicKey.Encoded, .. serverKey.Encoded]));
        var expected = Hash([.. serverKey.Encoded, .. pair.PublicKey.Encoded]);
        if (!(await enc.Read(expected.Length)).AsSpan().SequenceEqual(expected))
            throw RfbException.Invalid("el servidor no confirmó las claves");

        var subtype = (await enc.Read(1))[0];
        if (subtype is not (1 or 2)) throw RfbException.Invalid($"subtipo RA2 desconocido {subtype}");
        var user = subtype == 1 ? credentials.User ?? "" : "";
        var password = credentials.Password ?? "";
        // Sin todo lo necesario no se envía nada: se piden las credenciales.
        if (password.Length == 0 || (subtype == 1 && user.Length == 0))
            throw new RfbException(RfbErrorKind.NeedsCredentials) { UserRequired = subtype == 1 };
        var u = System.Text.Encoding.UTF8.GetBytes(user);
        var p = System.Text.Encoding.UTF8.GetBytes(password);
        if (u.Length > 255 || p.Length > 255) throw RfbException.Invalid("usuario o contraseña demasiado largos");
        await enc.Write([(byte)u.Length, .. u, (byte)p.Length, .. p]);
        return allEncrypted ? enc : null;
    }
}

public enum HostKeyCheck { Trusted, Unknown, Changed }

public interface IVncHostKeyVerifier
{
    HostKeyCheck Check(string host, int port, string fingerprint);
}

/// <summary>Huellas de servidores RealVNC confirmadas: «host:puerto huella-sha256-hex», una por línea
/// (mismo formato que la versión de Mac).</summary>
public sealed class VncKnownHosts(string path) : IVncHostKeyVerifier
{
    private readonly Lock _lock = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SentryBox", "vnc_known_hosts");

    public string FilePath => path;

    private static string Key(string host, int port) => $"{host}:{port} ";

    private string[] Lines() => File.Exists(path)
        ? File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray()
        : [];

    public HostKeyCheck Check(string host, int port, string fingerprint)
    {
        lock (_lock)
        {
            var prefix = Key(host, port);
            var line = Lines().FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
            if (line is null) return HostKeyCheck.Unknown;
            return line[prefix.Length..] == fingerprint ? HostKeyCheck.Trusted : HostKeyCheck.Changed;
        }
    }

    /// <summary>¿Hay huella guardada? (entonces el servidor debe seguir usando RA2).</summary>
    public bool Knows(string host, int port) => Check(host, port, "") != HostKeyCheck.Unknown;

    /// <summary>Guarda (o reemplaza) la huella de host:puerto; el resto de líneas se conserva.</summary>
    public void Trust(string host, int port, string fingerprint)
    {
        lock (_lock)
        {
            var prefix = Key(host, port);
            var kept = Lines().Where(l => !l.StartsWith(prefix, StringComparison.Ordinal));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, string.Join("\n", kept.Append(prefix + fingerprint)) + "\n");
            File.Move(tmp, path, overwrite: true);
        }
    }
}
