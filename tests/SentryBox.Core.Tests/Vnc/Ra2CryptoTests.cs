using System.Text;
using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

/// <summary>Vectores calculados con pycryptodome (implementación independiente).</summary>
public sealed class Ra2CryptoTests
{
    private static readonly byte[] K128 = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
    private static readonly byte[] K256 = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly byte[] Nonce0 = new byte[16];
    private static readonly byte[] Nonce1 = [1, .. new byte[15]];

    [Fact]
    public void EaxEmpty() =>
        Assert.Equal("2980c8400e1d3951f786a786351b1c0d", Hex.Of(Eax.Seal(K128, Nonce0, [0, 0], [])));

    [Fact]
    public void EaxHola()
    {
        Assert.Equal("10f32a3ebec09caf41bff618f96bce93cc6173b3", Hex.Of(Eax.Seal(K128, Nonce0, [0, 4], Encoding.UTF8.GetBytes("hola"))));
        Assert.Equal("886bfc802c8aa4c8a008a65ef8363a971f2c6e16", Hex.Of(Eax.Seal(K128, Nonce1, [0, 4], Encoding.UTF8.GetBytes("hola"))));
    }

    [Fact]
    public void Eax256() =>
        Assert.Equal("d55ce7a6a0acd13786b95d3248c1174f93dedf24b78d9a0caa4a67e255d1721e56aa6ee5ed2e0d1ebf86bd70f5fed355144a954fad6aa0f0",
            Hex.Of(Eax.Seal(K256, Nonce0, [0, 0x28], [.. Enumerable.Range(0, 40).Select(i => (byte)i)])));

    [Fact]
    public void EaxOpenRejectsTamper()
    {
        var sealedData = Hex.Bytes("10f32a3ebec09caf41bff618f96bce93cc6173b3");
        Assert.Equal(Encoding.UTF8.GetBytes("hola"), Eax.Open(K128, Nonce0, [0, 4], sealedData));
        var badMac = (byte[])sealedData.Clone(); badMac[^1] ^= 1;
        Assert.Throws<RfbException>(() => Eax.Open(K128, Nonce0, [0, 4], badMac));
        var badText = (byte[])sealedData.Clone(); badText[0] ^= 0x80;
        Assert.Throws<RfbException>(() => Eax.Open(K128, Nonce0, [0, 4], badText));
        Assert.Throws<RfbException>(() => Eax.Open(K128, Nonce0, [0, 4], [1, 2]));
    }

    [Fact]
    public void NonceCounterCounts()
    {
        var c = new NonceCounter();
        Assert.Equal(new byte[16], c.Next());
        Assert.Equal(Nonce1, c.Next());
        // Adaptado: el port no tiene NonceCounter(bytes:); se llega a [0xFF, 0, …] avanzando 255 veces.
        var d = new NonceCounter();
        for (var i = 0; i < 255; i++) d.Next();
        Assert.Equal([0xFF, .. new byte[15]], d.Next());
        Assert.Equal([0, 1, .. new byte[14]], d.Next());
    }

    [Fact]
    public void DeriveKeys()
    {
        var (read, write) = Ra2Keys.Derive([.. Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i))],
            [.. Enumerable.Range(0, 16).Select(i => (byte)(0x10 + i))], 128);
        Assert.Equal("48c42303972bdd35696ce95118021209", Hex.Of(read));
        Assert.Equal("d1254e23cde6d2f5866e08c7347f7a10", Hex.Of(write));
        var (read2, write2) = Ra2Keys.Derive([.. Enumerable.Range(0, 32).Select(i => (byte)(0xA0 + i))],
            [.. Enumerable.Range(0, 32).Select(i => (byte)(0x10 + i))], 256);
        Assert.Equal("387e97abe24a593bc618ede60680d244e1302b81127e0c35ae3eee6a7f20816e", Hex.Of(read2));
        Assert.Equal("deda912ee52c1fa228bfd962d704e8895695ddcf51fbf56ea5bc9f493af55ddb", Hex.Of(write2));
    }
}
