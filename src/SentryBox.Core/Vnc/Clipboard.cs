using System.IO.Compression;
using System.Text;

namespace SentryBox.Core.Vnc;

public abstract record ExtendedClipboardMessage
{
    public sealed record Caps(int TextMax) : ExtendedClipboardMessage;
    public sealed record Provide(string Text) : ExtendedClipboardMessage;
    public sealed record Request : ExtendedClipboardMessage;
    public sealed record Notify : ExtendedClipboardMessage;
    public sealed record Peek : ExtendedClipboardMessage;
}

/// <summary>Portapapeles de RFB: el clásico (Latin-1) y el ampliado (UTF-8 comprimido, seudo-codificación 0xC0A1E5CE).</summary>
public static class ClipboardCodec
{
    public const uint CapsFlag = 0x0100_0000, RequestFlag = 0x0200_0000, PeekFlag = 0x0400_0000,
        NotifyFlag = 0x0800_0000, ProvideFlag = 0x1000_0000, TextFormat = 0x1;
    /// <summary>Tamaño máximo de texto que aceptamos (10 MB).</summary>
    public const int TextMax = 10 << 20;

    public static byte[] Latin1(string s)
    {
        var o = new List<byte>(s.Length);
        foreach (var r in s.EnumerateRunes()) o.Add(r.Value <= 0xFF ? (byte)r.Value : (byte)'?');
        return [.. o];
    }

    public static string FromLatin1(byte[] d) => Encoding.Latin1.GetString(d);

    /// <summary>Nuestras capacidades: texto, y las acciones request, peek, notify y provide.</summary>
    public static byte[] ExtendedCaps() =>
        new RfbWriter().U32(CapsFlag | RequestFlag | PeekFlag | NotifyFlag | ProvideFlag | TextFormat).U32(TextMax).Data;

    public static byte[] FlagsOnly(uint flags) => new RfbWriter().U32(flags).Data;

    /// <summary>Provide: flags + flujo zlib con (longitud u32, texto UTF-8 terminado en NUL, saltos CRLF).</summary>
    public static byte[] ExtendedProvide(string s)
    {
        var text = Encoding.UTF8.GetBytes(s.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\0");
        var inner = new RfbWriter().U32((uint)text.Length).Bytes(text).Data;
        return new RfbWriter().U32(ProvideFlag | TextFormat).Bytes(Deflate(inner)).Data;
    }

    public static ExtendedClipboardMessage ParseExtended(byte[] payload, ZlibInflater inflater)
    {
        var r = new RfbReader(payload);
        var flags = r.U32();
        if ((flags & CapsFlag) != 0) return new ExtendedClipboardMessage.Caps((flags & TextFormat) != 0 ? (int)Math.Min(r.U32(), int.MaxValue) : 0);
        if ((flags & RequestFlag) != 0) return new ExtendedClipboardMessage.Request();
        if ((flags & PeekFlag) != 0) return new ExtendedClipboardMessage.Peek();
        if ((flags & NotifyFlag) != 0) return new ExtendedClipboardMessage.Notify();
        if ((flags & ProvideFlag) != 0)
        {
            if ((flags & TextFormat) == 0) return new ExtendedClipboardMessage.Provide("");
            // Cada «provide» es un flujo zlib completo e independiente.
            inflater.Reset();
            var inflated = inflater.Inflate(r.Bytes(r.Remaining), TextMax + 1024);
            var d = new RfbReader(inflated);
            var size = d.U32();
            if (size > TextMax) throw RfbException.Invalid("portapapeles demasiado grande");
            var text = d.Bytes((int)size);
            if (text.Length > 0 && text[^1] == 0) text = text[..^1];
            return new ExtendedClipboardMessage.Provide(Encoding.UTF8.GetString(text).Replace("\r\n", "\n"));
        }
        throw RfbException.Invalid("mensaje de portapapeles ampliado desconocido");
    }

    internal static byte[] Deflate(byte[] input)
    {
        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(input);
        return ms.ToArray();
    }
}

/// <summary>Evita el bucle del portapapeles: lo que llegó del servidor no se le reenvía, ni lo ya enviado.</summary>
public sealed class ClipboardSync
{
    private readonly Lock _lock = new();
    private string? _last;

    public void Received(string remote) { lock (_lock) _last = remote; }

    public bool ShouldSend(string local)
    {
        lock (_lock)
        {
            if (local == _last) return false;
            _last = local;
            return true;
        }
    }
}

public static class Keysym
{
    public const uint Ctrl = 0xFFE3, Shift = 0xFFE1, Alt = 0xFFE9, Delete = 0xFFFF, Return = 0xFF0D;

    /// <summary>Latin-1 → su código; controles (retorno, tab…) → 0xFF00 | código; el resto → keysym Unicode.</summary>
    public static uint ForCharacter(int codepoint)
    {
        if (codepoint < 0x20 || codepoint == 0x7F) return codepoint == 0x7F ? 0xFFFF : 0xFF00 | (uint)codepoint;
        if (codepoint <= 0xFF) return (uint)codepoint;
        return 0x0100_0000 | (uint)codepoint;
    }

    public static readonly (uint Keysym, bool Down)[] CtrlAltDel =
        [(Ctrl, true), (Alt, true), (Delete, true), (Delete, false), (Alt, false), (Ctrl, false)];
}

/// <summary>Teclas enviadas como «abajo»: al perder el foco se sueltan todas (evita teclas pegadas).</summary>
public sealed class PressedKeys
{
    private readonly Lock _lock = new();
    private readonly List<uint> _keys = [];

    public void Down(uint k) { lock (_lock) if (!_keys.Contains(k)) _keys.Add(k); }
    public void Up(uint k) { lock (_lock) _keys.Remove(k); }

    /// <summary>Las teclas pulsadas, de la última a la primera; queda vacío.</summary>
    public uint[] ReleaseAll()
    {
        lock (_lock)
        {
            var o = Enumerable.Reverse(_keys).ToArray();
            _keys.Clear();
            return o;
        }
    }
}
