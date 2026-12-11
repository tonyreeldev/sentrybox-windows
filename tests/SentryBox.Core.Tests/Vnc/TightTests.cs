using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class TightTests
{
    private static void Decode(byte[] data, RfbRect rect, Framebuffer fb)
    {
        var r = new RfbReader(data);
        new TightDecoder().Decode(ref r, rect, fb);
    }

    [Fact]
    public void TightFill()
    {
        var fb = new Framebuffer(10, 10);
        Decode([0x80, 0x33, 0x22, 0x11], new RfbRect(0, 0, 10, 10), fb);   // TPIXEL R G B
        Assert.Equal(0x0033_2211u, fb.Pixel(5, 5));
    }

    [Fact]
    public void TightCompactLength()
    {
        var a = new RfbReader([0x7F]); Assert.Equal(127, TightDecoder.CompactLength(ref a));
        var b = new RfbReader([0x80, 0x01]); Assert.Equal(128, TightDecoder.CompactLength(ref b));
        var c = new RfbReader([0xFF, 0xFF, 0x03]); Assert.Equal(65535, TightDecoder.CompactLength(ref c));
    }

    private static byte[] Compact(int n)
    {
        var d = new List<byte> { (byte)((n & 0x7F) | (n > 0x7F ? 0x80 : 0)) };
        if (n > 0x7F) d.Add((byte)(((n >> 7) & 0x7F) | (n > 0x3FFF ? 0x80 : 0)));
        if (n > 0x3FFF) d.Add((byte)(n >> 14));
        return [.. d];
    }

    // Adaptado: en Windows el JPEG lo decodifica la app (TightDecoder.JpegDecoder, SkiaSharp); aquí un decodificador
    // falso que «decodifica» un JPEG de 8×8 rojo tal como lo devolvería un decodificador real: (255, 39, 0).
    private static readonly byte[] FakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 0xFF, 0xD9];

    private static uint[] FakeJpegDecoder(byte[] jpeg, int w, int h)
    {
        if (!jpeg.AsSpan().SequenceEqual(FakeJpeg)) throw new InvalidOperationException("JPEG inválido");
        return [.. Enumerable.Repeat(0xFF2700u, 8 * 8)];   // tamaño propio de la imagen, no el del rectángulo
    }

    [Fact]
    public void TightJpeg()
    {
        var previous = TightDecoder.JpegDecoder;
        TightDecoder.JpegDecoder = FakeJpegDecoder;
        try
        {
            var fb = new Framebuffer(8, 8);
            Decode([0x90, .. Compact(FakeJpeg.Length), .. FakeJpeg], new RfbRect(0, 0, 8, 8), fb);
            // Con pérdida; lo que importa es el orden de canales.
            var p = fb.Pixel(4, 4);
            Assert.True(((p >> 16) & 0xFF) > 0xF0 && ((p >> 8) & 0xFF) < 0x40 && (p & 0xFF) < 0x20);

            // tightJPEGWrongSizeThrows
            var fb16 = new Framebuffer(16, 16);
            Assert.Throws<RfbException>(() => Decode([0x90, .. Compact(FakeJpeg.Length), .. FakeJpeg], new RfbRect(0, 0, 16, 16), fb16));
            // Un JPEG que el decodificador no entiende también es «datos inválidos».
            Assert.Throws<RfbException>(() => Decode([0x90, 3, 1, 2, 3], new RfbRect(0, 0, 8, 8), fb));
        }
        finally { TightDecoder.JpegDecoder = previous; }
    }

    [Fact]
    public void TightPalette2Bit()
    {
        var fb = new Framebuffer(3, 2);
        // basic + filtro (0x40), flujo 0; paleta (1) de 2 colores (n-1 = 1): negro, blanco; 1 bit por píxel: 2 bytes < 12 → sin comprimir.
        Decode([0x40, 1, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0b0100_0000, 0b1110_0000], new RfbRect(0, 0, 3, 2), fb);
        Assert.True(fb.Pixel(0, 0) == 0 && fb.Pixel(1, 0) == 0xFFFFFF && fb.Pixel(2, 1) == 0xFFFFFF);
    }

    [Fact]
    public void TightBasicUncompressedUnder12Bytes()
    {
        var fb = new Framebuffer(2, 1);
        Decode([0x00, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60], new RfbRect(0, 0, 2, 1), fb);   // copy, 6 bytes sin zlib
        Assert.True(fb.Pixel(0, 0) == 0x102030 && fb.Pixel(1, 0) == 0x405060);
    }

    [Fact]
    public void TightBasicCompressed()
    {
        var fb = new Framebuffer(4, 1);
        byte[] raw = [.. Enumerable.Range(0, 12).Select(i => (byte)(i * 10))];   // 4 TPIXEL = 12 bytes → comprimido
        using var deflater = new TestDeflater();
        var z = deflater.Compress(raw);
        Decode([0x00, .. Compact(z.Length), .. z], new RfbRect(0, 0, 4, 1), fb);
        Assert.Equal(0x5A646Eu, fb.Pixel(3, 0));   // 90, 100, 110
    }

    [Fact]
    public void TightGradientFilter()
    {
        var fb = new Framebuffer(2, 2);
        // Filtro gradiente (2). Predicción por canal = izq + arriba − arriba-izq (recortada 0…255); valor = pred + dato.
        // Píxeles deseados (un solo canal R para leerlo fácil): [10, 30 / 20, 45] → datos: 10, 20, 10, 5.
        byte[] data = [10, 0, 0, 20, 0, 0, 10, 0, 0, 5, 0, 0];
        using var deflater = new TestDeflater();
        var z = deflater.Compress(data);
        Decode([0x40, 2, .. Compact(z.Length), .. z], new RfbRect(0, 0, 2, 2), fb);
        Assert.Equal([10u, 30u, 20u, 45u], new[] { fb.Pixel(0, 0), fb.Pixel(1, 0), fb.Pixel(0, 1), fb.Pixel(1, 1) }.Select(p => p >> 16));
    }

    [Fact]
    public void TightUnknownCompressionThrows()
    {
        var fb = new Framebuffer(2, 2);
        Assert.Throws<RfbException>(() => Decode([0xA0, 0, 0, 0], new RfbRect(0, 0, 2, 2), fb));
    }

    [Fact]
    public void CursorPseudo()
    {
        byte[] bytes = [.. Enumerable.Repeat((byte)0xFF, 2 * 2 * 4), 0b1100_0000, 0b1100_0000];
        var r = new RfbReader(bytes);
        var c = Assert.IsType<PseudoUpdate.CursorShape>(PseudoDecoder.Decode(RfbEncoding.Cursor, new RfbRect(1, 0, 2, 2), ref r));
        Assert.True(c.Width == 2 && c.Height == 2 && c.HotX == 1 && c.HotY == 0);
        Assert.Equal(Enumerable.Repeat((byte)0xFF, 16), c.Bgra);
        Assert.Equal([0b1100_0000, 0b1100_0000], c.Mask);
    }

    [Fact]
    public void DesktopSizePseudo()
    {
        var r = new RfbReader([]);
        Assert.Equal(new PseudoUpdate.DesktopSize(1920, 1080), PseudoDecoder.Decode(RfbEncoding.DesktopSize, new RfbRect(0, 0, 1920, 1080), ref r));
        Assert.IsType<PseudoUpdate.LastRect>(PseudoDecoder.Decode(RfbEncoding.LastRect, new RfbRect(0, 0, 0, 0), ref r));
    }
}
