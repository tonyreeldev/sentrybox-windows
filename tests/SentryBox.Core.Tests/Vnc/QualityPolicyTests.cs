using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class QualityPolicyTests
{
    [Fact]
    public void AutomaticFollowsLatency()
    {
        Assert.Equal(RfbEncoding.Zrle, QualityPolicy.Encodings(QualityMode.Automatic, 3)[0]);
        Assert.Equal(RfbEncoding.Zrle, QualityPolicy.Encodings(QualityMode.Automatic, null)[0]);
        Assert.Equal(RfbEncoding.Tight, QualityPolicy.Encodings(QualityMode.Automatic, 40)[0]);
        Assert.Contains(RfbEncoding.JpegQuality(5), QualityPolicy.Encodings(QualityMode.Fast, 1));
        Assert.Equal(RfbEncoding.Zrle, QualityPolicy.Encodings(QualityMode.Best, 90)[0]);
        Assert.Contains(RfbEncoding.ExtendedClipboard, QualityPolicy.Encodings(QualityMode.Best, 1));
        Assert.Contains(RfbEncoding.Cursor, QualityPolicy.Encodings(QualityMode.Best, 1));
    }
}

/// <summary>Sin la seudo-codificación de calidad JPEG, los servidores Tight envían sin pérdida (nada pixelado).</summary>
public sealed class NoJpegTests
{
    private static bool HasJpeg(int[] list) =>
        list.Any(e => e >= RfbEncoding.JpegQuality(0) && e <= RfbEncoding.JpegQuality(9));

    [Fact]
    public void BestNeverAsksForJpeg()
    {
        Assert.False(HasJpeg(QualityPolicy.Encodings(QualityMode.Best, 1)));
        Assert.False(HasJpeg(QualityPolicy.Encodings(QualityMode.Best, 90)));
    }

    [Fact]
    public void AutomaticOnLanIsLossless()
    {
        Assert.False(HasJpeg(QualityPolicy.Encodings(QualityMode.Automatic, 3)));
        Assert.False(HasJpeg(QualityPolicy.Encodings(QualityMode.Automatic, null)));
        Assert.True(HasJpeg(QualityPolicy.Encodings(QualityMode.Automatic, 40)));
        Assert.True(HasJpeg(QualityPolicy.Encodings(QualityMode.Fast, 1)));
    }
}
