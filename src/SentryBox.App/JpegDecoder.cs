using SkiaSharp;

namespace SentryBox.App;

/// <summary>JPEG de Tight → píxeles 0x00RRGGBB (lo que guarda el framebuffer).</summary>
public static class JpegDecoder
{
    public static uint[] Decode(byte[] jpeg, int width, int height)
    {
        using var decoded = SKBitmap.Decode(jpeg) ?? throw new InvalidDataException("JPEG inválido");
        if (decoded.Width != width || decoded.Height != height) throw new InvalidDataException("JPEG de tamaño distinto al rectángulo");
        using var bgra = decoded.ColorType == SKColorType.Bgra8888 ? decoded.Copy() : decoded.Copy(SKColorType.Bgra8888);
        var px = new uint[width * height];
        var bytes = bgra.GetPixelSpan();
        for (var y = 0; y < height; y++)
        {
            var row = bytes.Slice(y * bgra.RowBytes, width * 4);
            for (var x = 0; x < width; x++)
                px[y * width + x] = row[x * 4] | (uint)row[x * 4 + 1] << 8 | (uint)row[x * 4 + 2] << 16;
        }
        return px;
    }
}
