using System.Text;
using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class RfbMessagesTests
{
    [Fact]
    public void KeyEventBytes() => Assert.Equal([4, 1, 0, 0, 0, 0, 0xFF, 0xE3], ClientMessage.Key(true, 0xFFE3));

    [Fact]
    public void PointerBytes() => Assert.Equal([5, 1, 0x01, 0x2C, 0x00, 0x02], ClientMessage.Pointer(1, 300, 2));

    [Fact]
    public void UpdateRequestBytes() =>
        Assert.Equal([3, 1, 0, 0, 0, 0, 0x07, 0x80, 0x04, 0x38], ClientMessage.UpdateRequest(true, 0, 0, 1920, 1080));

    [Fact]
    public void SetEncodingsBytes() =>
        Assert.Equal([2, 0, 0, 2, 0, 0, 0, 16, 0xFF, 0xFF, 0xFF, 0x11], ClientMessage.SetEncodings([16, -239]));

    [Fact]
    public void SetPixelFormatBytes() =>
        Assert.Equal([0, 0, 0, 0, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0], ClientMessage.SetPixelFormat(PixelFormat.Bgra32));

    [Fact]
    public void CutTextBytes() => Assert.Equal([6, 0, 0, 0, 0, 0, 0, 2, 0x61, 0xF1], ClientMessage.CutText([0x61, 0xF1]));

    private static byte[] ServerInitBytes(uint nameLength, byte[] name) =>
        new RfbWriter().U16(1280).U16(800).Bytes([32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0])
            .U32(nameLength).Bytes(name).Data;

    [Fact]
    public void ServerInitParses()
    {
        var r = new RfbReader(ServerInitBytes(6, Encoding.UTF8.GetBytes("WIN-34")));
        Assert.Equal(new ServerInit(1280, 800, PixelFormat.Bgra32, "WIN-34"), ServerInit.Parse(ref r));
        Assert.Equal(0, r.Remaining);
    }

    [Fact]
    public void ServerInitRejectsHugeName() =>
        Assert.Throws<RfbException>(() =>
        {
            var r = new RfbReader(ServerInitBytes(0x7FFF_FFFF, []));
            ServerInit.Parse(ref r);
        });

    [Fact]
    public void ReaderThrowsTruncated()
    {
        var e = Assert.Throws<RfbException>(() =>
        {
            var r = new RfbReader([1]);
            r.U16();
        });
        Assert.Equal(RfbErrorKind.Truncated, e.Kind);
    }

    [Fact]
    public void EncodingHelpers()
    {
        Assert.Equal(-23, RfbEncoding.JpegQuality(9));
        Assert.Equal(-255, RfbEncoding.CompressLevel(1));
        Assert.Equal(unchecked((int)0xC0A1E5CE), RfbEncoding.ExtendedClipboard);
    }
}
