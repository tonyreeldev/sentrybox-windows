using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class DecoderTests
{
    [Fact]
    public void RawFillsPixels()
    {
        var fb = new Framebuffer(4, 4);
        var r = new RfbReader([1, 2, 3, 0, 4, 5, 6, 0]);
        RawDecoder.Decode(ref r, new RfbRect(0, 0, 2, 1), fb);
        Assert.Equal(0x0003_0201u, fb.Pixel(0, 0));
        Assert.Equal(0x0006_0504u, fb.Pixel(1, 0));
        Assert.Equal(0, r.Remaining);
    }

    [Fact]
    public void CopyRectMovesBlock()
    {
        var fb = new Framebuffer(4, 4);
        fb.Fill(new RfbRect(0, 0, 2, 2), 0xAABBCC);
        var r = new RfbReader([0, 0, 0, 0]);   // origen (0,0)
        CopyRectDecoder.Decode(ref r, new RfbRect(2, 2, 2, 2), fb);
        Assert.Equal(0xAABBCCu, fb.Pixel(3, 3));
        Assert.Equal(0u, fb.Pixel(2, 0));
    }

    [Fact]
    public void OutOfBoundsRectThrows()
    {
        var fb = new Framebuffer(1280, 800);
        Assert.Throws<RfbException>(() => fb.Fill(new RfbRect(1270, 0, 20, 1), 1));
        Assert.Throws<RfbException>(() =>
        {
            var r = new RfbReader([0, 0, 0, 0]);
            CopyRectDecoder.Decode(ref r, new RfbRect(0, 0, 10, 10), new Framebuffer(5, 5));
        });
    }

    [Fact]
    public void ZrleSolidTile()
    {
        var fb = new Framebuffer(64, 64);
        byte[] tile = [1, 0x33, 0x22, 0x11];   // sólido, CPIXEL B G R → 0x112233
        using var z = new TestDeflater();
        var r = new RfbReader(TestDeflater.ZrlePayload(z.Compress(tile)));
        new ZrleDecoder().Decode(ref r, new RfbRect(0, 0, 64, 64), fb);
        foreach (var (x, y) in new[] { (0, 0), (63, 0), (0, 63), (63, 63) }) Assert.Equal(0x112233u, fb.Pixel(x, y));
    }

    [Fact]
    public void ZrlePaletteRleTile()
    {
        var fb = new Framebuffer(4, 1);
        // RLE con paleta de 2: índice 0 con tramo de 3 (0x80|0, longitud-1=2), índice 1 suelto.
        byte[] tile = [130, 0xFF, 0, 0, 0, 0xFF, 0, 0x80, 2, 1];
        using var z = new TestDeflater();
        var r = new RfbReader(TestDeflater.ZrlePayload(z.Compress(tile)));
        new ZrleDecoder().Decode(ref r, new RfbRect(0, 0, 4, 1), fb);
        Assert.All(Enumerable.Range(0, 3), x => Assert.Equal(0x0000FFu, fb.Pixel(x, 0)));
        Assert.Equal(0x00FF00u, fb.Pixel(3, 0));
    }

    [Fact]
    public void ZrlePackedPaletteAndPlainRle()
    {
        var fb = new Framebuffer(3, 2);
        // Paleta de 2 (1 bit por píxel, filas rellenas a byte): fila 0 = 0,1,0 → 0b01000000; fila 1 = 1,1,1 → 0b11100000.
        byte[] packed = [2, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0b0100_0000, 0b1110_0000];
        using var deflater = new TestDeflater();
        var decoder = new ZrleDecoder();
        var r = new RfbReader(TestDeflater.ZrlePayload(deflater.Compress(packed)));
        decoder.Decode(ref r, new RfbRect(0, 0, 3, 2), fb);
        Assert.True(fb.Pixel(1, 0) == 0xFFFFFF && fb.Pixel(0, 0) == 0 && fb.Pixel(2, 1) == 0xFFFFFF);
        // RLE simple: un color con tramo de 6 (longitud-1 = 5), en el mismo flujo zlib.
        var r2 = new RfbReader(TestDeflater.ZrlePayload(deflater.Compress([128, 0x01, 0x02, 0x03, 5])));
        decoder.Decode(ref r2, new RfbRect(0, 0, 3, 2), fb);
        Assert.Equal(0x030201u, fb.Pixel(2, 1));
    }

    [Fact]
    public void ZrleStreamPersistsAcrossRects()
    {
        var fb = new Framebuffer(2, 1);
        using var deflater = new TestDeflater();
        var decoder = new ZrleDecoder();
        var r1 = new RfbReader(TestDeflater.ZrlePayload(deflater.Compress([1, 1, 0, 0])));
        decoder.Decode(ref r1, new RfbRect(0, 0, 1, 1), fb);
        var r2 = new RfbReader(TestDeflater.ZrlePayload(deflater.Compress([1, 2, 0, 0])));
        decoder.Decode(ref r2, new RfbRect(1, 0, 1, 1), fb);
        Assert.True(fb.Pixel(0, 0) == 1 && fb.Pixel(1, 0) == 2);
    }

    [Fact]
    public void CorruptZlibThrows()
    {
        var fb = new Framebuffer(64, 64);
        Assert.Throws<RfbException>(() =>
        {
            var r = new RfbReader(TestDeflater.ZrlePayload([0x12, 0x34, 0x56, 0x78, 0x9A]));
            new ZrleDecoder().Decode(ref r, new RfbRect(0, 0, 64, 64), fb);
        });
    }

    [Fact]
    public void ZrleTruncatedTileThrows()
    {
        var fb = new Framebuffer(64, 64);
        using var z = new TestDeflater();
        var payload = TestDeflater.ZrlePayload(z.Compress([0, 1, 2]));   // raw sin suficientes píxeles
        Assert.Throws<RfbException>(() =>
        {
            var r = new RfbReader(payload);
            new ZrleDecoder().Decode(ref r, new RfbRect(0, 0, 64, 64), fb);
        });
    }

    [Fact]
    public void ResizeClears()
    {
        var fb = new Framebuffer(2, 2);
        fb.Resize(800, 600);
        Assert.True(fb.Width == 800 && fb.Height == 600 && fb.Pixel(799, 599) == 0);
    }
}
