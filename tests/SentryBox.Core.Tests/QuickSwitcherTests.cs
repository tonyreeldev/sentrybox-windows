namespace SentryBox.Core.Tests;

public class QuickSwitcherTests
{
    private static readonly Server[] Servers =
    [
        new(Guid.NewGuid(), "app-prod", "Oficina", "192.0.2.5", ServerOS.Linux),
        new(Guid.NewGuid(), "PROVEEDOR", "Clientes", "198.51.100.66", ServerOS.Windows),
        new(Guid.NewGuid(), "Servidor 30", "", "192.0.2.30", ServerOS.Windows),
    ];

    private static List<string> Names(string q) => [.. QuickSwitcher.Rank(Servers, q).Select(s => s.Name)];

    [Fact]
    public void EmptyQueryKeepsAll() => Assert.Equal(["app-prod", "PROVEEDOR", "Servidor 30"], Names("  "));

    [Fact]
    public void PrefixBeatsSubsequenceAndMatchesHostAndGroup()
    {
        Assert.Equal(["app-prod"], Names("app"));
        Assert.Equal("PROVEEDOR", Names("pro").First());
        Assert.Equal(["Servidor 30"], Names("192.0.2.30"));
        Assert.Equal(["PROVEEDOR"], Names("clientes"));
        Assert.Equal(["Servidor 30"], Names("s30"));
        Assert.Empty(Names("zzz"));
    }
}
