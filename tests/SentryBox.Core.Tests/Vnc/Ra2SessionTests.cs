using System.Security.Cryptography;
using System.Text;
using SentryBox.Core.Vnc;
using static SentryBox.Core.Tests.Vnc.RfbServerScript;

namespace SentryBox.Core.Tests.Vnc;

/// <summary>Lado servidor de RA2 para las pruebas (el cliente real va contra él).</summary>
internal sealed class Ra2Server(int keyBits = 256)
{
    public Ra2KeyPair Pair { get; } = Ra2KeyPair.Generate(2048);

    private byte[] Hash(byte[] d) => keyBits == 128 ? SHA1.HashData(d) : SHA256.HashData(d);

    /// <summary>Hasta el subtipo (incluido). Devuelve el canal cifrado del servidor.</summary>
    public async Task<EaxRfbStream> Handshake(IRfbStream io, byte type, byte subtype)
    {
        await io.ServerHello();
        await io.Write([1, type]);
        await io.Read(1);
        await io.Write(Pair.PublicKey.Encoded);
        var clientKey = await Ra2PublicKey.Read(io);
        var serverRandom = RandomNumberGenerator.GetBytes(keyBits / 8);
        var sealedServer = clientKey.Encrypt(serverRandom);
        await io.Write(new RfbWriter().U16((ushort)sealedServer.Length).Bytes(sealedServer).Data);
        var lr = await io.Read(2);
        var clientRandom = Pair.Decrypt(await io.Read(lr[0] << 8 | lr[1]));
        var (read, write) = Ra2Keys.Derive(clientRandom, serverRandom, keyBits);
        var enc = new EaxRfbStream(io, write, read);
        await enc.Write(Hash([.. Pair.PublicKey.Encoded, .. clientKey.Encoded]));
        var got = await enc.Read(keyBits == 128 ? 20 : 32);
        if (!got.AsSpan().SequenceEqual(Hash([.. clientKey.Encoded, .. Pair.PublicKey.Encoded])))
            throw RfbException.Invalid("hash del cliente");
        await enc.Write([subtype]);
        return enc;
    }

    public static async Task<(string User, string Password)> ReadCredentials(IRfbStream enc)
    {
        var ul = (await enc.Read(1))[0];
        var user = Encoding.UTF8.GetString(await enc.Read(ul));
        var pl = (await enc.Read(1))[0];
        return (user, Encoding.UTF8.GetString(await enc.Read(pl)));
    }

    public static byte[] RawRect(int x, int y, byte[] px) =>
        new RfbWriter().U8(0).U8(0).U16(1).U16((ushort)x).U16((ushort)y).U16(1).U16(1).I32(0).Bytes(px).Data;
}

public sealed class Ra2SessionTests
{
    private static RfbClient Client(int port, string? user = null, string? password = "x", IVncHostKeyVerifier? verifier = null) =>
        new("127.0.0.1", port, new VncCredentials(user, password), QualityMode.Automatic, verifier: verifier);

    [Fact]
    public async Task Ra2FullSession()
    {
        var ra2 = new Ra2Server();
        string? password = null;
        using var server = new FakeRfbServer(async io =>
        {
            var enc = await ra2.Handshake(io, 129, 2);
            password = (await Ra2Server.ReadCredentials(enc)).Password;
            await enc.U32(0);
            await enc.Read(1);
            await enc.ServerInit(4, 4);
            await enc.DrainClientSetup();
            await enc.Write(Ra2Server.RawRect(0, 0, [7, 8, 9, 0]));
            await enc.Read(10);
            await enc.Write([2]);
        });
        var c = Client(server.Port);
        c.Start();
        var events = await Collect(c, e => e is VncEvent.Bell || IsDisconnect(e));
        Assert.IsType<VncEvent.Bell>(events.LastOrDefault());
        Assert.Contains(events, e => e is VncEvent.Connected { Security: 129 });
        Assert.Equal(0x090807u, c.Framebuffer.Pixel(0, 0));
        Assert.Equal("x", password);
        c.Stop();
    }

    [Fact]
    public async Task Ra2CorruptMacDisconnects()
    {
        var ra2 = new Ra2Server(128);
        using var server = new FakeRfbServer(async io =>
        {
            await ra2.Handshake(io, 5, 2);
            // Un mensaje con el MAC roto en lugar de lo que sigue.
            await io.Write(new RfbWriter().U16(4).Bytes([1, 2, 3, 4]).Bytes(new byte[16]).Data);
            try { await io.Read(1); } catch { }
        });
        var c = Client(server.Port);
        c.Start();
        var last = (await Collect(c, IsDisconnect)).LastOrDefault();
        AssertInvalidData(last);
    }

    internal static void AssertInvalidData(VncEvent? e)
    {
        var d = Assert.IsType<VncEvent.Disconnected>(e);
        Assert.Contains(d.Reason.Kind, new[] { RfbErrorKind.Invalid, RfbErrorKind.Truncated });
    }

    [Fact]
    public async Task Ra2RejectsBadKeyLength()
    {
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 5]);
            await io.Read(1);
            await io.Write(new RfbWriter().U32(512).Bytes(new byte[128]).Data);
            try { await io.Read(1); } catch { }
        });
        var c = Client(server.Port);
        c.Start();
        AssertInvalidData((await Collect(c, IsDisconnect)).LastOrDefault());
    }

    [Fact]
    public async Task Ra2UserPassAsksUser()
    {
        var ra2 = new Ra2Server();
        var gotCredentials = false;
        using var server = new FakeRfbServer(async io =>
        {
            var enc = await ra2.Handshake(io, 129, 1);
            try { await enc.Read(1); gotCredentials = true; } catch { }
        });
        var c = Client(server.Port, user: null, password: "x");
        c.Start();
        var events = await Collect(c, e => e is VncEvent.NeedsCredentials || IsDisconnect(e));
        Assert.Equal(new VncEvent.NeedsCredentials(true), events.LastOrDefault());
        c.Stop();
        await Task.Delay(200);
        Assert.False(gotCredentials);
    }

    [Fact]
    public async Task Ra2neLeavesChannelPlain()
    {
        var ra2 = new Ra2Server(128);
        using var server = new FakeRfbServer(async io =>
        {
            var enc = await ra2.Handshake(io, 6, 2);
            await Ra2Server.ReadCredentials(enc);
            await io.U32(0);
            await io.Read(1);
            await io.ServerInit(4, 4);
            await io.DrainClientSetup();
            await io.Write([2]);
        });
        var c = Client(server.Port);
        c.Start();
        var events = await Collect(c, e => e is VncEvent.Bell || IsDisconnect(e));
        Assert.IsType<VncEvent.Bell>(events.LastOrDefault());
        Assert.Contains(events, e => e is VncEvent.Connected { Security: 6 });
        c.Stop();
    }

    [Fact]
    public async Task EaxStreamSplitsLargeWrites()
    {
        var mem = new MemoryRfbStream();
        byte[] a = [.. Enumerable.Repeat((byte)1, 16)], b = [.. Enumerable.Repeat((byte)2, 16)];
        var writer = new EaxRfbStream(mem, b, a);
        var reader = new EaxRfbStream(mem, a, b);
        byte[] payload = [.. Enumerable.Range(0, 20_000).Select(i => (byte)(i % 251))];
        await writer.Write(payload);
        // Los mensajes salen juntos en una escritura; se recorren por su encabezado de longitud.
        var wire = mem.Writes.SelectMany(w => w).ToArray();
        var lengths = new List<int>();
        for (var i = 0; i < wire.Length;)
        {
            var len = wire[i] << 8 | wire[i + 1];
            lengths.Add(len);
            i += 2 + len + 16;
        }
        Assert.Equal([8192, 8192, 3616], lengths);
        Assert.Equal(payload, await reader.Read(20_000));
    }

    // De VNCKnownHostsTests.swift (extensión de RA2SessionTests).

    private static async Task<(VncEvent? Event, bool GotMore)> HostKeyEvent(IVncHostKeyVerifier verifier)
    {
        var ra2 = new Ra2Server();
        var gotMore = false;
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 129]);
            await io.Read(1);
            await io.Write(ra2.Pair.PublicKey.Encoded);
            try { await io.Read(1); gotMore = true; } catch { }
        });
        var c = Client(server.Port, verifier: verifier);
        c.Start();
        var events = await Collect(c, e => e is VncEvent.HostKey || IsDisconnect(e));
        c.Stop();
        await Task.Delay(200);
        return (events.LastOrDefault(), gotMore);
    }

    [Fact]
    public async Task Ra2UnknownKeyStopsBeforeClientKey()
    {
        var (e, gotMore) = await HostKeyEvent(new MemVerifier());
        var hk = Assert.IsType<VncEvent.HostKey>(e);
        Assert.False(hk.Changed);
        Assert.True(hk.Fingerprint.Length == 64 && hk.Display.Split('-').Length == 8);
        Assert.False(gotMore);
    }

    [Fact]
    public async Task Ra2ChangedKeyReported()
    {
        var (e, gotMore) = await HostKeyEvent(new AnyPortVerifier());
        Assert.True(Assert.IsType<VncEvent.HostKey>(e).Changed);
        Assert.False(gotMore);
    }

    [Fact]
    public async Task Ra2TrustedKeyConnects()
    {
        var ra2 = new Ra2Server();
        using var server = new FakeRfbServer(async io =>
        {
            var enc = await ra2.Handshake(io, 129, 2);
            await Ra2Server.ReadCredentials(enc);
            await enc.U32(0);
            await enc.Read(1);
            await enc.ServerInit(4, 4);
            await enc.DrainClientSetup();
            await enc.Write([2]);
        });
        var verifier = new MemVerifier(new() { [$"127.0.0.1:{server.Port}"] = ra2.Pair.PublicKey.Fingerprint });
        var c = Client(server.Port, verifier: verifier);
        c.Start();
        var events = await Collect(c, e => e is VncEvent.Bell || IsDisconnect(e));
        Assert.IsType<VncEvent.Bell>(events.LastOrDefault());
        c.Stop();
    }

    // De RA2ReviewFixTests.swift (extensión de RA2SessionTests).

    /// <summary>#3: con huella guardada, un servidor que ya no ofrece RA2 no recibe nada (ni la respuesta DES).</summary>
    [Fact]
    public async Task KnownHostDowngradeIsRefused()
    {
        var gotMore = false;
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 2]);
            try { await io.Read(1); gotMore = true; } catch { }
        });
        var c = Client(server.Port, verifier: new AnyPortVerifier());
        c.Start();
        var last = (await Collect(c, IsDisconnect)).LastOrDefault();
        Assert.Equal(RfbErrorKind.Downgrade, Assert.IsType<VncEvent.Disconnected>(last).Reason.Kind);
        await Task.Delay(200);
        Assert.False(gotMore);
    }
}
