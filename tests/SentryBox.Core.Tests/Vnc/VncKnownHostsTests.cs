using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class VncKnownHostsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbvnc-" + Guid.NewGuid().ToString("N")[..6]);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    // Adaptado: sin la comprobación de permisos POSIX 0600 de la versión de Mac (en Windows el perfil ya es privado).
    [Fact]
    public void KnownHostsRoundTrip()
    {
        var path = Path.Combine(_dir, "vnc_known_hosts");
        var store = new VncKnownHosts(path);
        Assert.Equal(HostKeyCheck.Unknown, store.Check("192.0.2.30", 5900, "aa"));
        store.Trust("192.0.2.30", 5900, "aa");
        store.Trust("otro", 5901, "cc");
        Assert.Equal(HostKeyCheck.Trusted, store.Check("192.0.2.30", 5900, "aa"));
        Assert.Equal(HostKeyCheck.Changed, store.Check("192.0.2.30", 5900, "bb"));
        Assert.Equal(HostKeyCheck.Unknown, store.Check("192.0.2.30", 5901, "aa"));
        store.Trust("192.0.2.30", 5900, "bb");
        Assert.Equal(HostKeyCheck.Trusted, store.Check("192.0.2.30", 5900, "bb"));
        var lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines, l => l.StartsWith("192.0.2.30:5900 ", StringComparison.Ordinal));
        Assert.Contains("otro:5901 cc", lines);
    }
}
