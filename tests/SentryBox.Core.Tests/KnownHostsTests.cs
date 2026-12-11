using System.Text;
using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class KnownHostsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbkh-" + Guid.NewGuid().ToString("N")[..6]);
    private string FilePath => Path.Combine(_dir, ".ssh", "known_hosts");

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    /// <summary>Blob SSH válido de un tipo dado: string tipo + datos de relleno.</summary>
    internal static HostKey Key(string type, byte fill)
    {
        var name = Encoding.ASCII.GetBytes(type);
        var blob = new byte[4 + name.Length + 8];
        blob[3] = (byte)name.Length;
        name.CopyTo(blob, 4);
        Array.Fill(blob, fill, 4 + name.Length, 8);
        return new HostKey(type, blob);
    }

    private static readonly HostKey Ed = Key("ssh-ed25519", 1);
    private static readonly HostKey Ed2 = Key("ssh-ed25519", 2);
    private static readonly HostKey Rsa = Key("ssh-rsa", 3);

    private KnownHosts WithText(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
        return new KnownHosts(FilePath);
    }

    private static string Line(string pattern, HostKey k) => $"{pattern} {k.Type} {k.Base64}";

    [Fact]
    public void FingerprintLikeSsh()
    {
        // Huella conocida de una clave ed25519 real (ssh-keygen -lf).
        var blob = Convert.FromBase64String("AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl");
        var key = HostKey.FromBlob(blob)!;
        Assert.Equal("ssh-ed25519", key.Type);
        Assert.StartsWith("SHA256:", key.Fingerprint);
        Assert.DoesNotContain("=", key.Fingerprint);
        Assert.Equal(50, key.Fingerprint.Length);
    }

    [Fact]
    public void InvalidBlob() => Assert.Null(HostKey.FromBlob([0, 0, 0, 99, 1]));

    [Theory]
    [InlineData("10.0.0.1", 22, "10.0.0.1")]
    [InlineData("10.0.0.1", 2222, "[10.0.0.1]:2222")]
    [InlineData("[fe80::1]", 22, "fe80::1")]
    public void Pattern(string host, int port, string expected) => Assert.Equal(expected, KnownHosts.HostPattern(host, port));

    [Fact]
    public void KnownUnknownChanged()
    {
        var kh = WithText(Line("10.0.0.1", Ed) + "\n");
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.1", 22, Ed));
        Assert.IsType<HostKeyStatus.Unknown>(kh.Check("10.0.0.2", 22, Ed));
        var changed = Assert.IsType<HostKeyStatus.Changed>(kh.Check("10.0.0.1", 22, Ed2));
        Assert.True(changed.Expected.SameAs(Ed));
    }

    [Fact]
    public void PortMatters()
    {
        var kh = WithText(Line("[10.0.0.1]:2222", Ed) + "\n");
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.1", 2222, Ed));
        Assert.IsType<HostKeyStatus.Unknown>(kh.Check("10.0.0.1", 22, Ed));
    }

    [Fact]
    public void CommaListsWildcardsNegationAndCase()
    {
        var kh = WithText(string.Join("\n",
            Line("uno,SERVER26,10.0.0.26", Ed),
            Line("*.lan,!malo.lan", Rsa)) + "\n");
        Assert.IsType<HostKeyStatus.Known>(kh.Check("server26", 22, Ed));
        Assert.IsType<HostKeyStatus.Known>(kh.Check("bueno.lan", 22, Rsa));
        Assert.IsType<HostKeyStatus.Unknown>(kh.Check("malo.lan", 22, Rsa));
    }

    [Fact]
    public void HashedNames()
    {
        var salt = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();
        var kh = WithText(Line(KnownHosts.HashedPattern("10.0.0.9", salt), Ed) + "\n" +
                          Line(KnownHosts.HashedPattern("[10.0.0.9]:2200", salt), Rsa) + "\n");
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.9", 22, Ed));
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.9", 2200, Rsa));
        Assert.IsType<HostKeyStatus.Unknown>(kh.Check("10.0.0.8", 22, Ed));
    }

    [Fact]
    public void MarkersCommentsAndGarbageIgnored()
    {
        var kh = WithText("# comentario\n@cert-authority *.lan " + Ed.Type + " " + Ed.Base64 + "\nbasura\n" +
                          "10.0.0.1 ssh-ed25519 no-es-base64!!\n");
        Assert.Empty(kh.Lookup("x.lan", 22));
        Assert.Empty(kh.Lookup("10.0.0.1", 22));
    }

    [Fact]
    public void OtherTypeKnownCountsAsChanged()
    {
        var kh = WithText(Line("10.0.0.1", Rsa) + "\n");
        Assert.IsType<HostKeyStatus.Changed>(kh.Check("10.0.0.1", 22, Ed));
        Assert.Equal(["ssh-rsa"], kh.KnownTypes("10.0.0.1", 22));
    }

    [Fact]
    public void TrustCreatesFolderAndAppends()
    {
        var kh = new KnownHosts(FilePath);
        kh.Trust("10.0.0.1", 2222, Ed, replacing: false);
        Assert.Equal(Line("[10.0.0.1]:2222", Ed) + "\n", File.ReadAllText(FilePath));
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.1", 2222, Ed));
    }

    [Fact]
    public void TrustAddsMissingNewlineAndKeepsOtherBytes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        byte[] original = [.. Encoding.UTF8.GetBytes("# año\r\n"), 0xFF, .. Encoding.ASCII.GetBytes("raro\n" + Line("10.0.0.5", Rsa))];
        File.WriteAllBytes(FilePath, original);
        new KnownHosts(FilePath).Trust("10.0.0.1", 22, Ed, replacing: false);
        var after = File.ReadAllBytes(FilePath);
        Assert.Equal(original, after[..original.Length]);
        Assert.Equal("\n" + Line("10.0.0.1", Ed) + "\n", Encoding.ASCII.GetString(after[original.Length..]));
    }

    [Fact]
    public void ReplacingRemovesOnlyThatHost()
    {
        var salt = new byte[20];
        var kh = WithText(string.Join("\n",
            Line("10.0.0.1", Ed),
            Line("10.0.0.2", Ed),
            Line(KnownHosts.HashedPattern("10.0.0.1", salt), Rsa),
            Line("[10.0.0.1]:2222", Ed)) + "\n");
        kh.Trust("10.0.0.1", 22, Ed2, replacing: true);
        Assert.Equal(string.Join("\n",
            Line("10.0.0.2", Ed),
            Line("[10.0.0.1]:2222", Ed),
            Line("10.0.0.1", Ed2)) + "\n", File.ReadAllText(FilePath));
        Assert.IsType<HostKeyStatus.Known>(kh.Check("10.0.0.1", 22, Ed2));
    }

    [Fact]
    public void PreferKnownTypes()
    {
        var info = new Renci.SshNet.ConnectionInfo("h", "u", new Renci.SshNet.NoneAuthenticationMethod("u"));
        SshConnector.PreferKnownHostKeyTypes(info, ["ssh-rsa"]);
        Assert.Equal(["rsa-sha2-512", "rsa-sha2-256", "ssh-rsa"], info.HostKeyAlgorithms.Keys.Order().Reverse()
            .Where(a => !a.Contains("cert")).OrderBy(a => a switch { "rsa-sha2-512" => 0, "rsa-sha2-256" => 1, _ => 2 }));
        var untouched = new Renci.SshNet.ConnectionInfo("h", "u", new Renci.SshNet.NoneAuthenticationMethod("u"));
        var before = untouched.HostKeyAlgorithms.Count;
        SshConnector.PreferKnownHostKeyTypes(untouched, ["tipo-raro"]);
        Assert.Equal(before, untouched.HostKeyAlgorithms.Count);
    }
}
