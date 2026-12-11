using System.Text;
using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class Ra2RsaTests
{
    [Fact]
    public void RoundTripThroughRebuiltKey()
    {
        using var pair = Ra2KeyPair.Generate(2048);
        var secret = Encoding.UTF8.GetBytes("secreto16bytes!!");
        var sealedData = pair.PublicKey.Encrypt(secret);
        Assert.Equal(256, sealedData.Length);
        Assert.Equal(secret, pair.Decrypt(sealedData));
    }

    [Fact]
    public void PublicKeySizes()
    {
        using var pair = Ra2KeyPair.Generate(2048);
        var key = pair.PublicKey;
        Assert.True(key.Bits == 2048 && key.N.Length == 256 && key.E.Length == 256);
        Assert.Equal([1, 0, 1], key.E[^3..]);
        Assert.Equal(4 + 512, key.Encoded.Length);
        Assert.Equal([0, 0, 8, 0], key.Encoded[..4]);
    }

    private static byte[] Header(uint bits) => new RfbWriter().U32(bits).Data;

    [Fact]
    public async Task ReadRejectsBadLengths()
    {
        await Assert.ThrowsAsync<RfbException>(() => Ra2PublicKey.Read(new MemoryRfbStream([.. Header(512), .. new byte[128]])));
        await Assert.ThrowsAsync<RfbException>(() => Ra2PublicKey.Read(new MemoryRfbStream(Header(16384))));
    }

    [Fact]
    public async Task ReadParsesWhatWasEncoded()
    {
        using var pair = Ra2KeyPair.Generate(2048);
        Assert.Equal(pair.PublicKey, await Ra2PublicKey.Read(new MemoryRfbStream(pair.PublicKey.Encoded)));
    }

    [Fact]
    public void FingerprintIsStable()
    {
        using var pair = Ra2KeyPair.Generate(2048);
        var key = pair.PublicKey;
        Assert.True(key.Fingerprint.Length == 64 && key.Fingerprint == key.Fingerprint.ToLowerInvariant());
        Assert.True(key.Fingerprint.All(Uri.IsHexDigit));
        Assert.Equal(8, key.DisplayFingerprint.Split('-').Length);
        Assert.Equal(key.Fingerprint, new Ra2PublicKey(key.Bits, key.N, key.E).Fingerprint);
    }
}
