using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class RemoteDesktopTests
{
    [Fact]
    public void WithSize() => Assert.Equal(
        "full address:s:192.0.2.30:3389\r\nusername:s:Administrator\r\nscreen mode id:i:1\r\ndesktopwidth:i:1920\r\ndesktopheight:i:1080\r\ndrivestoredirect:s:*\r\n",
        RemoteDesktop.FileContents("192.0.2.30", new RdpAccess(3389, "Administrator", 1920, 1080, ShareDrives: true)));

    [Fact]
    public void FullScreen() =>
        Assert.Equal("full address:s:h:3390\r\nscreen mode id:i:2\r\n", RemoteDesktop.FileContents("h", new RdpAccess(3390)));

    [Fact]
    public void Ipv6InBrackets() =>
        Assert.StartsWith("full address:s:[fe80::1]:3389\r\n", RemoteDesktop.FileContents("[fe80::1]", new RdpAccess()));

    [Fact]
    public void FileNames()
    {
        Assert.Equal("Oficina - Producción- 1.rdp", RemoteDesktop.FileName("Oficina / Producción: 1"));
        Assert.Equal("servidor.rdp", RemoteDesktop.FileName("  "));
        Assert.Equal("a-b.rdp", RemoteDesktop.FileName("a*b"));
    }
}
