using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

public sealed class RfbSecurityTests
{
    [Fact]
    public void VersionReplies()
    {
        Assert.Equal("RFB 003.008\n", RfbVersion.ClientReply("RFB 003.008\n"));
        Assert.Equal("RFB 003.008\n", RfbVersion.ClientReply("RFB 005.000\n"));
        Assert.Equal("RFB 003.007\n", RfbVersion.ClientReply("RFB 003.007\n"));
        Assert.Equal("RFB 003.003\n", RfbVersion.ClientReply("RFB 003.003\n"));
        Assert.Throws<RfbException>(() => RfbVersion.ClientReply("HTTP/1.1 400"));
    }

    [Fact]
    public void ChooseSecurityPrefersStrongest()
    {
        byte[] phase1 = [16, 2, 1];
        Assert.Equal((byte)16, SecurityType.Choose([2, 16], phase1));
        Assert.Null(SecurityType.Choose([13, 133, 5, 129, 192], phase1));
        Assert.Equal((byte)2, SecurityType.Choose([1, 2], phase1));
        Assert.Equal((byte)1, SecurityType.Choose([1], phase1));
    }

    // Vector calculado con `openssl enc -des-ecb` y la clave «password» con los bits invertidos (0E86CECEEEF64E26).
    [Fact]
    public void VncAuthKnownVector()
    {
        byte[] challenge = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
        byte[] expected = [0xb8, 0x66, 0x92, 0x41, 0x25, 0xc8, 0xee, 0xbb, 0x9d, 0xeb, 0xc1, 0xdb, 0x61, 0xc5, 0x38, 0xe2];
        Assert.Equal(expected, VncAuth.Response(challenge, "password"));
        Assert.Equal(expected, VncAuth.Response(challenge, "password123"));   // solo 8 caracteres
        Assert.NotEqual(expected, VncAuth.Response(challenge, "otra"));
    }

    // Prueba propia del port (no está en la versión de Mac): «xxxxpppp» da la clave DES débil 1F1F1F1F0E0E0E0E,
    // que CommonCrypto acepta y .NET no. Con una clave débil DES es una involución: E_K(E_K(m)) = m.
    [Fact]
    public void VncAuthAcceptsWeakDesKey()
    {
        byte[] challenge = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
        var once = VncAuth.Response(challenge, "xxxxpppp");
        Assert.NotEqual(challenge, once);
        Assert.Equal(challenge, VncAuth.Response(once, "xxxxpppp"));
    }

    [Fact]
    public void TightAuthPicksVncAuth()
    {
        Assert.Equal(2, TightSecurity.PickAuth([new TightCap(1, "STDV", "NOAUTH__"), new TightCap(2, "STDV", "VNCAUTH_")]));
        Assert.Equal(1, TightSecurity.PickAuth([new TightCap(1, "STDV", "NOAUTH__")]));
        Assert.Null(TightSecurity.PickAuth([new TightCap(130, "TGHT", "ULGNAUTH")]));
    }

    [Fact]
    public void TightTunnelIsAlwaysNone()
    {
        Assert.Equal(0, TightSecurity.PickTunnel([new TightCap(0, "TGHT", "NOTUNNEL")]));
        Assert.Null(TightSecurity.PickTunnel([]));   // sin lista no se responde nada
    }
}
