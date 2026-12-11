using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SentryBox.Core.Vnc;

/// <summary>Canal de bytes de la conexión (el socket, el canal cifrado de RA2, o el servidor falso de las pruebas).</summary>
public interface IRfbStream
{
    Task<byte[]> Read(int n);
    Task Write(byte[] d);
}

/// <summary>Socket TCP con lecturas exactas y escrituras en orden (lector y teclado escriben a la vez).</summary>
public sealed class SocketRfbStream(NetworkStream stream) : IRfbStream, IDisposable
{
    private readonly SemaphoreSlim _write = new(1, 1);

    public async Task<byte[]> Read(int n)
    {
        var buf = new byte[n];
        try { await stream.ReadExactlyAsync(buf); }
        catch (EndOfStreamException) { throw new RfbException(RfbErrorKind.Closed); }
        return buf;
    }

    public async Task Write(byte[] d)
    {
        await _write.WaitAsync();
        try { await stream.WriteAsync(d); }
        finally { _write.Release(); }
    }

    public void Dispose() => stream.Dispose();
}

public sealed record VncCredentials(string? User = null, string? Password = null);

/// <summary>Un tipo de seguridad: negocia y autentica. Devuelve el canal por el que sigue la sesión (RA2: cifrado) o null.</summary>
public interface ISecurityHandler
{
    Task<IRfbStream?> Authenticate(IRfbStream io, VncCredentials credentials);
}

public static partial class RfbVersion
{
    /// <summary>Versión con la que responde el cliente. RealVNC (005.x) acepta 3.8.</summary>
    public static string ClientReply(string serverLine)
    {
        var m = VersionRegex().Match(serverLine);
        if (!m.Success) throw RfbException.Invalid("el servidor no habla VNC (RFB)");
        int major = int.Parse(m.Groups[1].Value), minor = int.Parse(m.Groups[2].Value);
        if (major > 3 || minor >= 8) return "RFB 003.008\n";
        return minor == 7 ? "RFB 003.007\n" : "RFB 003.003\n";
    }

    [GeneratedRegex(@"^RFB (\d{3})\.(\d{3})")]
    private static partial Regex VersionRegex();
}

public static class SecurityType
{
    public const byte None = 1, VncAuth = 2, Ra2 = 5, Ra2ne = 6, Tight = 16, Ra2_256 = 129, Ra2ne_256 = 130;

    /// <summary>Preferencia: RA2 > Tight > contraseña clásica > sin seguridad.</summary>
    public static readonly byte[] Preference = [129, 5, 130, 6, 16, 2, 1];

    public static byte? Choose(IReadOnlyCollection<byte> offered, IReadOnlyCollection<byte> supported) =>
        Preference.Where(p => offered.Contains(p) && supported.Contains(p)).Select(p => (byte?)p).FirstOrDefault();
}

public static class VncAuth
{
    /// <summary>Respuesta al reto de 16 bytes: DES-ECB con la contraseña (8 bytes Latin-1, bits de cada byte invertidos).</summary>
    public static byte[] Response(byte[] challenge, string password)
    {
        var key = new byte[8];
        var bytes = ClipboardCodec.Latin1(password);
        for (var i = 0; i < Math.Min(8, bytes.Length); i++) key[i] = ReverseBits(bytes[i]);
        try
        {
            if (!DES.IsWeakKey(key) && !DES.IsSemiWeakKey(key))
            {
                using var des = DES.Create();
                des.Key = key;
                return des.EncryptEcb(challenge, PaddingMode.None);
            }
            // .NET rechaza las claves DES débiles (p. ej. la contraseña «xxxxpppp»), pero el servidor VNC y CommonCrypto
            // en la Mac las aceptan. 3DES-EDE con (K, X, X) es exactamente DES con K: E_X(D_X(E_K(m))) = E_K(m).
            using var tdes = TripleDES.Create();
            tdes.Mode = CipherMode.ECB;
            tdes.Padding = PaddingMode.None;
            byte[] x = [0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF];
            using var enc = tdes.CreateEncryptor([.. key, .. x, .. x], null);
            return enc.TransformFinalBlock(challenge, 0, challenge.Length);
        }
        catch (CryptographicException) { throw RfbException.Invalid("la contraseña VNC produce una clave DES no admitida"); }
    }

    public static byte ReverseBits(byte b)
    {
        byte r = 0;
        for (var i = 0; i < 8; i++) { r = (byte)(r << 1 | (b & 1)); b >>= 1; }
        return r;
    }
}

public sealed record TightCap(int Code, string Vendor, string Name)
{
    internal static async Task<List<TightCap>> ParseList(int count, IRfbStream io)
    {
        if (count > 64) throw RfbException.Invalid("demasiadas capacidades Tight");
        var caps = new List<TightCap>();
        for (var i = 0; i < count; i++)
        {
            var d = await io.Read(16);
            caps.Add(Parse(d));
        }
        return caps;
    }

    private static TightCap Parse(byte[] d)
    {
        var r = new RfbReader(d);
        return new TightCap(r.I32(), Encoding.UTF8.GetString(r.Bytes(4)), Encoding.UTF8.GetString(r.Bytes(8)));
    }
}

public static class TightSecurity
{
    /// <summary>Nunca se usa túnel: se elige «sin túnel» (código 0) si el servidor lo ofrece.</summary>
    public static int? PickTunnel(IEnumerable<TightCap> caps) => caps.Any(c => c.Code == 0) ? 0 : null;

    /// <summary>Contraseña clásica (2) o sin autenticación (1).</summary>
    public static int? PickAuth(IReadOnlyCollection<TightCap> caps) =>
        caps.Any(c => c.Code == 2) ? 2 : caps.Any(c => c.Code == 1) ? 1 : null;
}

internal sealed class NoneSecurity : ISecurityHandler
{
    public Task<IRfbStream?> Authenticate(IRfbStream io, VncCredentials credentials) => Task.FromResult<IRfbStream?>(null);
}

internal sealed class VncAuthSecurity : ISecurityHandler
{
    public async Task<IRfbStream?> Authenticate(IRfbStream io, VncCredentials credentials)
    {
        if (string.IsNullOrEmpty(credentials.Password)) throw new RfbException(RfbErrorKind.NeedsCredentials);
        var challenge = await io.Read(16);
        await io.Write(VncAuth.Response(challenge, credentials.Password));
        return null;
    }
}

internal sealed class TightSecurityHandler : ISecurityHandler
{
    public async Task<IRfbStream?> Authenticate(IRfbStream io, VncCredentials credentials)
    {
        var tunnels = await TightCap.ParseList((int)Math.Min(ReadU32(await io.Read(4)), int.MaxValue), io);
        if (tunnels.Count > 0)
        {
            var t = TightSecurity.PickTunnel(tunnels) ?? throw RfbException.Invalid("el servidor Tight exige un túnel no soportado");
            await io.Write(new RfbWriter().I32(t).Data);
        }
        var auths = await TightCap.ParseList((int)Math.Min(ReadU32(await io.Read(4)), int.MaxValue), io);
        if (auths.Count == 0) return null;   // sin autenticación
        var code = TightSecurity.PickAuth(auths)
            ?? throw new RfbException(RfbErrorKind.UnsupportedSecurity) { Offered = [SecurityType.Tight] };
        // Con contraseña clásica, pedirla antes de elegir para no gastar un intento.
        if (code == 2 && string.IsNullOrEmpty(credentials.Password)) throw new RfbException(RfbErrorKind.NeedsCredentials);
        await io.Write(new RfbWriter().I32(code).Data);
        if (code == 2) await new VncAuthSecurity().Authenticate(io, credentials);
        return null;
    }

    private static uint ReadU32(byte[] d) { var r = new RfbReader(d); return r.U32(); }
}
