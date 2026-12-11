using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SentryBox.Core.Vnc;

public enum RfbErrorKind { Truncated, Invalid, UnsupportedSecurity, AuthFailed, Rejected, NeedsCredentials, HostKey, Downgrade, Closed }

/// <summary>Error del protocolo RFB (mismos casos que RFBError en la versión de Mac).</summary>
public sealed class RfbException(RfbErrorKind kind, string detail = "") : Exception(detail.Length > 0 ? detail : kind.ToString())
{
    public RfbErrorKind Kind { get; } = kind;
    public string Detail { get; } = detail;
    public byte[] Offered { get; init; } = [];
    public bool UserRequired { get; init; }
    public string Fingerprint { get; init; } = "";
    public string DisplayFingerprint { get; init; } = "";
    public bool Changed { get; init; }

    public static RfbException Invalid(string why) => new(RfbErrorKind.Invalid, why);
    public static RfbException Truncated() => new(RfbErrorKind.Truncated);
}

/// <summary>Lector big-endian. Lanza Truncated si faltan bytes.</summary>
public ref struct RfbReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _offset;

    public readonly int Remaining => _data.Length - _offset;

    public ReadOnlySpan<byte> Bytes(int n)
    {
        if (n < 0 || n > Remaining) throw RfbException.Truncated();
        var s = _data.Slice(_offset, n);
        _offset += n;
        return s;
    }

    public byte U8() => Bytes(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
    public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));
    public int I32() => BinaryPrimitives.ReadInt32BigEndian(Bytes(4));
    public void Skip(int n) => Bytes(n);
}

/// <summary>Escritor big-endian.</summary>
public sealed class RfbWriter
{
    private readonly MemoryStream _ms = new();
    public byte[] Data => _ms.ToArray();
    public RfbWriter U8(byte v) { _ms.WriteByte(v); return this; }
    public RfbWriter U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); _ms.Write(b); return this; }
    public RfbWriter U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); _ms.Write(b); return this; }
    public RfbWriter I32(int v) => U32(unchecked((uint)v));
    public RfbWriter Bytes(ReadOnlySpan<byte> d) { _ms.Write(d); return this; }
    public RfbWriter Padding(int n) { for (var i = 0; i < n; i++) _ms.WriteByte(0); return this; }
}

/// <summary>Flujo zlib persistente: ZRLE y Tight mantienen el diccionario entre rectángulos.</summary>
public sealed class ZlibInflater : IDisposable
{
    private FeedStream? _feed;
    private ZLibStream? _zlib;

    public void Reset()
    {
        _zlib?.Dispose();
        _zlib = null;
        _feed = null;
    }

    /// <summary>Descomprime toda la entrada. <paramref name="limit"/> corta las bombas de descompresión.</summary>
    public byte[] Inflate(ReadOnlySpan<byte> input, int limit)
    {
        if (_zlib is null)
        {
            _feed = new FeedStream();
            _zlib = new ZLibStream(_feed, CompressionMode.Decompress);
        }
        _feed!.Add(input);
        var output = new MemoryStream();
        var chunk = new byte[64 * 1024];
        try
        {
            int n;
            while ((n = _zlib.Read(chunk)) > 0)
            {
                output.Write(chunk, 0, n);
                if (output.Length > limit) throw RfbException.Invalid("datos comprimidos demasiado grandes");
            }
        }
        catch (InvalidDataException) { throw RfbException.Invalid("datos comprimidos inválidos"); }
        return output.ToArray();
    }

    public void Dispose() => Reset();

    /// <summary>Entrada que se va alimentando: devuelve 0 cuando se acaba lo recibido, sin cerrar el flujo.</summary>
    private sealed class FeedStream : Stream
    {
        private byte[] _buf = [];
        private int _pos;
        public void Add(ReadOnlySpan<byte> d)
        {
            var rest = _buf.AsSpan(_pos);
            var next = new byte[rest.Length + d.Length];
            rest.CopyTo(next);
            d.CopyTo(next.AsSpan(rest.Length));
            _buf = next;
            _pos = 0;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, _buf.Length - _pos);
            Array.Copy(_buf, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public readonly record struct PixelFormat(byte BitsPerPixel, byte Depth, bool BigEndian, bool TrueColor,
    ushort RedMax, ushort GreenMax, ushort BlueMax, byte RedShift, byte GreenShift, byte BlueShift)
{
    /// <summary>32 bits little-endian: en memoria B, G, R, X (lo que dibuja Avalonia como Bgra8888).</summary>
    public static readonly PixelFormat Bgra32 = new(32, 24, false, true, 255, 255, 255, 16, 8, 0);

    public static PixelFormat Parse(ref RfbReader r)
    {
        var f = new PixelFormat(r.U8(), r.U8(), r.U8() != 0, r.U8() != 0, r.U16(), r.U16(), r.U16(), r.U8(), r.U8(), r.U8());
        r.Skip(3);
        return f;
    }

    public void Write(RfbWriter w) => w.U8(BitsPerPixel).U8(Depth).U8((byte)(BigEndian ? 1 : 0)).U8((byte)(TrueColor ? 1 : 0))
        .U16(RedMax).U16(GreenMax).U16(BlueMax).U8(RedShift).U8(GreenShift).U8(BlueShift).Padding(3);
}

public sealed record ServerInit(int Width, int Height, PixelFormat Format, string Name)
{
    public const int MaxNameLength = 4096;

    public static ServerInit Parse(ref RfbReader r)
    {
        int width = r.U16(), height = r.U16();
        var format = PixelFormat.Parse(ref r);
        var length = r.U32();
        if (length > MaxNameLength) throw RfbException.Invalid("nombre del escritorio demasiado largo");
        var name = r.Bytes((int)length);
        return new ServerInit(width, height, format, Encoding.UTF8.GetString(name));
    }
}

/// <summary>Mensajes del cliente al servidor (RFC 6143, sección 7.5).</summary>
public static class ClientMessage
{
    private static ushort Clamp(int v) => (ushort)Math.Clamp(v, 0, ushort.MaxValue);

    public static byte[] SetPixelFormat(PixelFormat f) { var w = new RfbWriter().U8(0).Padding(3); f.Write(w); return w.Data; }

    public static byte[] SetEncodings(IReadOnlyList<int> e)
    {
        var w = new RfbWriter().U8(2).Padding(1).U16((ushort)e.Count);
        foreach (var x in e) w.I32(x);
        return w.Data;
    }

    public static byte[] UpdateRequest(bool incremental, int x, int y, int w, int h) =>
        new RfbWriter().U8(3).U8((byte)(incremental ? 1 : 0)).U16(Clamp(x)).U16(Clamp(y)).U16(Clamp(w)).U16(Clamp(h)).Data;

    public static byte[] Key(bool down, uint keysym) => new RfbWriter().U8(4).U8((byte)(down ? 1 : 0)).Padding(2).U32(keysym).Data;

    public static byte[] Pointer(byte buttons, int x, int y) => new RfbWriter().U8(5).U8(buttons).U16(Clamp(x)).U16(Clamp(y)).Data;

    public static byte[] CutText(byte[] latin1) => new RfbWriter().U8(6).Padding(3).U32((uint)latin1.Length).Bytes(latin1).Data;

    /// <summary>Portapapeles ampliado: longitud negativa seguida del contenido.</summary>
    public static byte[] ExtendedCutText(byte[] payload) => new RfbWriter().U8(6).Padding(3).I32(-payload.Length).Bytes(payload).Data;
}

public static class RfbEncoding
{
    public const int Raw = 0, CopyRect = 1, Tight = 7, Zrle = 16, Cursor = -239, DesktopSize = -223, LastRect = -224;
    public const int ExtendedClipboard = unchecked((int)0xC0A1E5CE);
    public static int JpegQuality(int q) => -32 + q;
    public static int CompressLevel(int l) => -256 + l;
}

public enum QualityMode { Automatic, Best, Fast }

public static class QualityPolicy
{
    /// <summary>Máxima, o automática en LAN (menos de 10 ms) o sin medir: sin pérdida (ZRLE primero, sin JPEG).
    /// Automática con 10 ms o más: Tight con JPEG 7. Rápida: Tight con JPEG 5.</summary>
    public static int[] Encodings(QualityMode mode, int? latencyMs)
    {
        int[] pseudo = [RfbEncoding.Cursor, RfbEncoding.DesktopSize, RfbEncoding.LastRect, RfbEncoding.ExtendedClipboard];
        int? jpeg = mode switch
        {
            QualityMode.Best => null,
            QualityMode.Fast => 5,
            _ => (latencyMs ?? 0) >= 10 ? 7 : null,
        };
        if (jpeg is { } q)
            return [RfbEncoding.Tight, RfbEncoding.Zrle, RfbEncoding.CopyRect, RfbEncoding.Raw, .. pseudo,
                RfbEncoding.CompressLevel(6), RfbEncoding.JpegQuality(q)];
        return [RfbEncoding.Zrle, RfbEncoding.Tight, RfbEncoding.CopyRect, RfbEncoding.Raw, .. pseudo, RfbEncoding.CompressLevel(1)];
    }
}
