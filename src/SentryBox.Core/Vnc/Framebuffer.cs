namespace SentryBox.Core.Vnc;

public readonly record struct RfbRect(int X, int Y, int W, int H);

/// <summary>Pantalla remota en memoria: un uint por píxel (0x00RRGGBB; en memoria B, G, R, X).</summary>
public sealed class Framebuffer
{
    private readonly Lock _lock = new();
    private uint[] _pixels = [];

    /// <summary>Tamaño máximo aceptado (8K): evita reservar memoria absurda si el servidor manda basura.</summary>
    public const int MaxSide = 8192;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public Framebuffer(int width = 0, int height = 0) => Resize(width, height);

    public void Resize(int width, int height)
    {
        lock (_lock)
        {
            Width = Math.Clamp(width, 0, MaxSide);
            Height = Math.Clamp(height, 0, MaxSide);
            _pixels = new uint[Width * Height];
        }
    }

    public uint Pixel(int x, int y)
    {
        lock (_lock) return x >= 0 && y >= 0 && x < Width && y < Height ? _pixels[y * Width + x] : 0;
    }

    public void Check(RfbRect r)
    {
        if (r.X < 0 || r.Y < 0 || r.W < 0 || r.H < 0 || r.X + r.W > Width || r.Y + r.H > Height)
            throw RfbException.Invalid("rectángulo fuera de la pantalla");
    }

    public void Fill(RfbRect r, uint color)
    {
        lock (_lock)
        {
            Check(r);
            for (var row = r.Y; row < r.Y + r.H; row++) _pixels.AsSpan(row * Width + r.X, r.W).Fill(color);
        }
    }

    /// <summary>Copia r.W × r.H píxeles, fila a fila, desde px (que debe tener exactamente ese tamaño).</summary>
    public void Set(RfbRect r, ReadOnlySpan<uint> px)
    {
        lock (_lock)
        {
            Check(r);
            if (px.Length != r.W * r.H) throw RfbException.Invalid("tamaño de rectángulo incoherente");
            for (var row = 0; row < r.H; row++)
                px.Slice(row * r.W, r.W).CopyTo(_pixels.AsSpan((r.Y + row) * Width + r.X, r.W));
        }
    }

    public void Copy(int srcX, int srcY, RfbRect r)
    {
        lock (_lock)
        {
            Check(r);
            Check(new RfbRect(srcX, srcY, r.W, r.H));
            // Por filas, en el orden correcto aunque origen y destino se solapen (Span.CopyTo ya maneja el solape en una fila).
            if (srcY < r.Y)
                for (var row = r.H - 1; row >= 0; row--) CopyRow(row);
            else
                for (var row = 0; row < r.H; row++) CopyRow(row);

            void CopyRow(int row) => _pixels.AsSpan((srcY + row) * Width + srcX, r.W).CopyTo(_pixels.AsSpan((r.Y + row) * Width + r.X, r.W));
        }
    }

    /// <summary>Acceso a los píxeles bajo el candado (para copiarlos a la imagen en pantalla).</summary>
    public void WithPixels(Action<ReadOnlySpan<uint>, int, int> body)
    {
        lock (_lock) body(_pixels, Width, Height);
    }
}

public abstract record PseudoUpdate
{
    public sealed record CursorShape(int Width, int Height, int HotX, int HotY, byte[] Bgra, byte[] Mask) : PseudoUpdate;
    public sealed record DesktopSize(int Width, int Height) : PseudoUpdate;
    public sealed record LastRect : PseudoUpdate;
}

public static class PseudoDecoder
{
    public static bool IsPseudo(int encoding) =>
        encoding is RfbEncoding.Cursor or RfbEncoding.DesktopSize or RfbEncoding.LastRect;

    public static PseudoUpdate Decode(int encoding, RfbRect rect, ref RfbReader r)
    {
        switch (encoding)
        {
            case RfbEncoding.Cursor:
                if (rect.W > 256 || rect.H > 256) throw RfbException.Invalid("cursor demasiado grande");
                var bgra = r.Bytes(rect.W * rect.H * 4).ToArray();
                var mask = r.Bytes((rect.W + 7) / 8 * rect.H).ToArray();
                // En la seudo-codificación Cursor, x e y son el punto activo.
                return new PseudoUpdate.CursorShape(rect.W, rect.H, rect.X, rect.Y, bgra, mask);
            case RfbEncoding.DesktopSize:
                return new PseudoUpdate.DesktopSize(rect.W, rect.H);
            case RfbEncoding.LastRect:
                return new PseudoUpdate.LastRect();
            default:
                throw RfbException.Invalid("seudo-codificación desconocida");
        }
    }
}

internal static class Pixels
{
    /// <summary>Píxel de 4 bytes en bgra32 (little-endian).</summary>
    public static uint Read32(ref RfbReader r)
    {
        var b = r.Bytes(4);
        return b[0] | (uint)b[1] << 8 | (uint)b[2] << 16;
    }

    /// <summary>CPIXEL de 3 bytes (B, G, R).</summary>
    public static uint Read24(ref RfbReader r)
    {
        var b = r.Bytes(3);
        return b[0] | (uint)b[1] << 8 | (uint)b[2] << 16;
    }
}

public static class RawDecoder
{
    public static void Decode(ref RfbReader r, RfbRect rect, Framebuffer fb)
    {
        fb.Check(rect);
        var px = new uint[rect.W * rect.H];
        for (var i = 0; i < px.Length; i++) px[i] = Pixels.Read32(ref r);
        fb.Set(rect, px);
    }
}

public static class CopyRectDecoder
{
    public static void Decode(ref RfbReader r, RfbRect rect, Framebuffer fb)
    {
        int sx = r.U16(), sy = r.U16();
        fb.Copy(sx, sy, rect);
    }
}

/// <summary>ZRLE (RFC 6143 §7.7.6): mosaicos de 64×64 dentro de un flujo zlib que dura toda la conexión.</summary>
public sealed class ZrleDecoder
{
    private readonly ZlibInflater _zlib = new();
    public const int MaxCompressed = 64 << 20;

    public void Decode(ref RfbReader r, RfbRect rect, Framebuffer fb)
    {
        fb.Check(rect);
        var length = r.U32();
        if (length > MaxCompressed) throw RfbException.Invalid("rectángulo ZRLE demasiado grande");
        var compressed = r.Bytes((int)length);
        var tiles = (rect.W + 63) / 64 * ((rect.H + 63) / 64);
        var data = _zlib.Inflate(compressed, rect.W * rect.H * 4 + tiles * (1 + 128 * 3) + 1024);
        var t = new RfbReader(data);
        for (var ty = rect.Y; ty < rect.Y + rect.H; ty += 64)
        {
            var th = Math.Min(64, rect.Y + rect.H - ty);
            for (var tx = rect.X; tx < rect.X + rect.W; tx += 64)
                DecodeTile(ref t, new RfbRect(tx, ty, Math.Min(64, rect.X + rect.W - tx), th), fb);
        }
    }

    private static void DecodeTile(ref RfbReader t, RfbRect tile, Framebuffer fb)
    {
        var sub = t.U8();
        var count = tile.W * tile.H;
        var px = new uint[count];
        switch (sub)
        {
            case 0:
                for (var i = 0; i < count; i++) px[i] = Pixels.Read24(ref t);
                fb.Set(tile, px);
                return;
            case 1:
                fb.Fill(tile, Pixels.Read24(ref t));
                return;
            case >= 2 and <= 16:
            {
                var palette = new uint[sub];
                for (var i = 0; i < sub; i++) palette[i] = Pixels.Read24(ref t);
                var bits = sub == 2 ? 1 : sub <= 4 ? 2 : 4;
                var n = 0;
                for (var y = 0; y < tile.H; y++)
                {
                    byte b = 0;
                    var left = 0;
                    for (var x = 0; x < tile.W; x++)
                    {
                        if (left == 0) { b = t.U8(); left = 8; }
                        left -= bits;
                        var index = (b >> left) & ((1 << bits) - 1);
                        if (index >= palette.Length) throw RfbException.Invalid("índice de paleta ZRLE inválido");
                        px[n++] = palette[index];
                    }
                }
                fb.Set(tile, px);
                return;
            }
            case 128:
            {
                var n = 0;
                while (n < count)
                {
                    var color = Pixels.Read24(ref t);
                    var run = RunLength(ref t);
                    if (n + run > count) throw RfbException.Invalid("tramo ZRLE demasiado largo");
                    px.AsSpan(n, run).Fill(color);
                    n += run;
                }
                fb.Set(tile, px);
                return;
            }
            case >= 130:
            {
                var palette = new uint[sub - 128];
                for (var i = 0; i < palette.Length; i++) palette[i] = Pixels.Read24(ref t);
                var n = 0;
                while (n < count)
                {
                    var b = t.U8();
                    var index = b & 0x7F;
                    if (index >= palette.Length) throw RfbException.Invalid("índice de paleta ZRLE inválido");
                    var run = (b & 0x80) != 0 ? RunLength(ref t) : 1;
                    if (n + run > count) throw RfbException.Invalid("tramo ZRLE demasiado largo");
                    px.AsSpan(n, run).Fill(palette[index]);
                    n += run;
                }
                fb.Set(tile, px);
                return;
            }
            default:
                throw RfbException.Invalid($"subcodificación ZRLE desconocida {sub}");
        }
    }

    private static int RunLength(ref RfbReader t)
    {
        var total = 1;
        while (true)
        {
            var b = t.U8();
            total += b;
            if (total > 64 * 64 + 255) throw RfbException.Invalid("tramo ZRLE demasiado largo");
            if (b != 255) return total;
        }
    }
}

/// <summary>Tight (codificación 7): fill, JPEG y basic con filtros copy, palette y gradient; 4 flujos zlib.</summary>
public sealed class TightDecoder
{
    private readonly ZlibInflater[] _streams = [new(), new(), new(), new()];
    public const int MaxCompressed = 64 << 20;

    /// <summary>Decodifica un JPEG a píxeles 0x00RRGGBB del tamaño dado (lo pone la app: SkiaSharp).</summary>
    public static Func<byte[], int, int, uint[]>? JpegDecoder { get; set; }

    /// <summary>TPIXEL de Tight: 3 bytes en orden R, G, B.</summary>
    private static uint TPixel(ref RfbReader r)
    {
        var b = r.Bytes(3);
        return (uint)b[0] << 16 | (uint)b[1] << 8 | b[2];
    }

    public static int CompactLength(ref RfbReader r)
    {
        int b0 = r.U8(), n = b0 & 0x7F;
        if ((b0 & 0x80) != 0)
        {
            int b1 = r.U8();
            n |= (b1 & 0x7F) << 7;
            if ((b1 & 0x80) != 0) n |= r.U8() << 14;
        }
        return n;
    }

    public void Decode(ref RfbReader r, RfbRect rect, Framebuffer fb)
    {
        fb.Check(rect);
        var control = r.U8();
        for (var i = 0; i < 4; i++) if ((control & (1 << i)) != 0) _streams[i].Reset();
        var kind = control >> 4;
        if (kind == 0x8) { fb.Fill(rect, TPixel(ref r)); return; }
        if (kind == 0x9)
        {
            var jpeg = r.Bytes(CompactLength(ref r)).ToArray();
            var decoder = JpegDecoder ?? throw RfbException.Invalid("JPEG no soportado");
            uint[] px;
            try { px = decoder(jpeg, rect.W, rect.H); }
            catch (Exception e) when (e is not RfbException) { throw RfbException.Invalid("JPEG inválido"); }
            fb.Set(rect, px);
            return;
        }
        if ((kind & 0x8) != 0) throw RfbException.Invalid("compresión Tight no soportada");
        DecodeBasic(ref r, control, rect, fb);
    }

    private void DecodeBasic(ref RfbReader r, byte control, RfbRect rect, Framebuffer fb)
    {
        var stream = _streams[(control >> 4) & 0x3];
        var filter = (control & 0x40) != 0 ? r.U8() : (byte)0;
        var count = rect.W * rect.H;
        uint[] palette = [];
        int size;
        switch (filter)
        {
            case 0 or 2: size = count * 3; break;
            case 1:
                palette = new uint[r.U8() + 1];
                for (var i = 0; i < palette.Length; i++) palette[i] = TPixel(ref r);
                size = palette.Length == 2 ? (rect.W + 7) / 8 * rect.H : count;
                break;
            default: throw RfbException.Invalid("filtro Tight desconocido");
        }
        byte[] data;
        if (size < 12) data = r.Bytes(size).ToArray();
        else
        {
            var length = CompactLength(ref r);
            if (length > MaxCompressed) throw RfbException.Invalid("rectángulo Tight demasiado grande");
            data = stream.Inflate(r.Bytes(length), size);
        }
        if (data.Length != size) throw RfbException.Invalid("datos Tight incompletos");
        var px = new uint[count];
        switch (filter)
        {
            case 0:
                for (var i = 0; i < count; i++) px[i] = (uint)data[i * 3] << 16 | (uint)data[i * 3 + 1] << 8 | data[i * 3 + 2];
                break;
            case 1 when palette.Length == 2:
                var rowBytes = (rect.W + 7) / 8;
                for (var y = 0; y < rect.H; y++)
                    for (var x = 0; x < rect.W; x++)
                        px[y * rect.W + x] = palette[(data[y * rowBytes + x / 8] >> (7 - x % 8)) & 1];
                break;
            case 1:
                for (var i = 0; i < count; i++)
                {
                    if (data[i] >= palette.Length) throw RfbException.Invalid("índice de paleta Tight inválido");
                    px[i] = palette[data[i]];
                }
                break;
            default:   // gradiente
                var prev = new int[rect.W * 3];
                var cur = new int[rect.W * 3];
                for (var y = 0; y < rect.H; y++)
                {
                    for (var x = 0; x < rect.W; x++)
                    {
                        for (var c = 0; c < 3; c++)
                        {
                            var left = x > 0 ? cur[(x - 1) * 3 + c] : 0;
                            var up = prev[x * 3 + c];
                            var upLeft = x > 0 ? prev[(x - 1) * 3 + c] : 0;
                            var predicted = Math.Clamp(left + up - upLeft, 0, 255);
                            cur[x * 3 + c] = (predicted + data[(y * rect.W + x) * 3 + c]) & 0xFF;
                        }
                        px[y * rect.W + x] = (uint)cur[x * 3] << 16 | (uint)cur[x * 3 + 1] << 8 | (uint)cur[x * 3 + 2];
                    }
                    (prev, cur) = (cur, prev);
                }
                break;
        }
        fb.Set(rect, px);
    }
}
