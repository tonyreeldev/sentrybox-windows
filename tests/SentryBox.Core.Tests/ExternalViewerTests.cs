using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests;

public sealed class ExternalViewerTests
{
    [Fact]
    public void ArgumentsUsePortSyntaxAndBracketIpv6()
    {
        Assert.Equal(["10.0.0.30::5900"], ExternalViewers.Arguments(ExternalVncViewer.RealVnc, "10.0.0.30", 5900));
        Assert.Equal(["-AlwaysCursor=1", "-CursorType=System", "[fe80::1]::5901"],
            ExternalViewers.Arguments(ExternalVncViewer.TigerVnc, "fe80::1", 5901));
    }

    [Fact]
    public void PrefersTigerThenRealVnc()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var real = Path.Combine(pf, "RealVNC", "VNC Viewer", "vncviewer.exe");
        var tiger = Path.Combine(pf, "TigerVNC", "vncviewer.exe");
        Assert.Null(ExternalViewers.FirstInstalled(_ => false));
        Assert.Equal((ExternalVncViewer.RealVnc, real), ExternalViewers.FirstInstalled(p => p == real));
        Assert.Equal((ExternalVncViewer.TigerVnc, tiger), ExternalViewers.FirstInstalled(p => p == tiger || p == real));
    }
}
