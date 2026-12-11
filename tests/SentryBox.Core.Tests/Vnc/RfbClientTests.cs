using System.Text;
using SentryBox.Core.Vnc;
using static SentryBox.Core.Tests.Vnc.RfbServerScript;

namespace SentryBox.Core.Tests.Vnc;

public sealed class RfbClientTests
{
    private static RfbClient Client(int port, VncCredentials? credentials = null) =>
        new("127.0.0.1", port, credentials ?? new VncCredentials(), QualityMode.Automatic);

    [Fact]
    public async Task ConnectsWithVncAuth()
    {
        byte[] challenge = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 2]);
            if ((await io.Read(1))[0] != 2) return;
            await io.Write(challenge);
            var answer = await io.Read(16);
            if (!answer.AsSpan().SequenceEqual(VncAuth.Response(challenge, "secreta"))) { await io.Failure("Authentication failed"); return; }
            await io.U32(0);
            await io.Read(1);   // ClientInit
            await io.ServerInit(64, 32);
            await io.DrainClientSetup();
        });
        var client = Client(server.Port, new VncCredentials(Password: "secreta"));
        client.Start();
        var events = await Collect(client, e => e is VncEvent.Connected || IsDisconnect(e));
        var c = Assert.IsType<VncEvent.Connected>(events.LastOrDefault());
        Assert.True(c.Security == 2 && c.Init.Width == 64 && client.Framebuffer.Width == 64);
        client.Stop();
    }

    private static async Task<VncEvent?> FailingAuth(string reason)
    {
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 2]);
            await io.Read(1);
            await io.Write([.. Enumerable.Repeat((byte)7, 16)]);
            await io.Read(16);
            await io.Failure(reason);
        });
        var client = Client(server.Port, new VncCredentials(Password: "mala"));
        client.Start();
        return (await Collect(client, IsDisconnect)).LastOrDefault();
    }

    [Fact]
    public async Task WrongPasswordReportsAuthFailed()
    {
        var reason = Assert.IsType<VncEvent.Disconnected>(await FailingAuth("Authentication failed")).Reason;
        Assert.Equal(RfbErrorKind.AuthFailed, reason.Kind);
        Assert.Equal("Authentication failed", reason.Detail);
        Assert.Equal("Contraseña VNC incorrecta", reason.Message);
    }

    [Fact]
    public async Task TooManyAttemptsMessage()
    {
        var reason = Assert.IsType<VncEvent.Disconnected>(await FailingAuth("Too many authentication failures")).Reason;
        Assert.Equal("Demasiados intentos: el servidor bloqueó temporalmente las conexiones", reason.Message);
    }

    [Fact]
    public async Task Ra2OnlyIsUnsupported()
    {
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([3, 13, 133, 192]);
            try { await io.Read(1); } catch { }
        });
        var client = Client(server.Port);
        client.Start();
        var reason = Assert.IsType<VncEvent.Disconnected>((await Collect(client, IsDisconnect)).LastOrDefault()).Reason;
        Assert.Equal(RfbErrorKind.UnsupportedSecurity, reason.Kind);
        Assert.Equal([13, 133, 192], reason.Offered);
        Assert.Equal("El servidor solo acepta un cifrado que SentryBox todavía no soporta (tipos 13, 133, 192)", reason.Message);
    }

    [Fact]
    public async Task MissingPasswordAsksCredentials()
    {
        var sentAfterHello = false;
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([1, 2]);
            try { await io.Read(1); sentAfterHello = true; } catch { }
        });
        var client = Client(server.Port);
        client.Start();
        var events = await Collect(client, e => e is VncEvent.NeedsCredentials || IsDisconnect(e));
        Assert.Contains(new VncEvent.NeedsCredentials(false), events);
        client.Stop();
        await Task.Delay(200);
        Assert.False(sentAfterHello);   // no gastó un intento
    }

    [Fact]
    public async Task RawUpdateAndResize()
    {
        using var server = Connected(async io =>
        {
            await io.Write([0, 0, 0, 1, .. Rect(0, 0, 1, 1, 0), 9, 8, 7, 0]);
            await io.Read(10);
            await io.Write([0, 0, 0, 1, .. Rect(0, 0, 800, 600, RfbEncoding.DesktopSize)]);
            await io.Read(10);
            await io.Write([0, 0, 0, 1, .. Rect(799, 599, 1, 1, 0), 1, 2, 3, 0]);
            await io.Read(10);
            await io.Write([2]);   // campana: marca el final
        });
        var client = Client(server.Port);
        client.Start();
        var events = await Collect(client, e => e is VncEvent.Bell || IsDisconnect(e));
        Assert.Contains(new VncEvent.Updated(new RfbRect(0, 0, 1, 1)), events);
        Assert.Contains(new VncEvent.Resized(800, 600), events);
        Assert.Equal(800, client.Framebuffer.Width);
        Assert.Equal(0x030201u, client.Framebuffer.Pixel(799, 599));
        Assert.IsType<VncEvent.Bell>(events.LastOrDefault());
        client.Stop();
    }

    [Fact]
    public async Task GarbageMessageDisconnectsInvalidData()
    {
        using var server = Connected(io => io.Write([0x77]));
        var client = Client(server.Port);
        client.Start();
        var last = (await Collect(client, IsDisconnect)).LastOrDefault();
        Ra2SessionTests.AssertInvalidData(last);
        Assert.Equal("Se perdió la conexión: datos inválidos del servidor", ((VncEvent.Disconnected)last!).Reason.Message);
    }

    [Fact]
    public async Task OutOfBoundsRectDisconnects()
    {
        using var server = Connected(io => io.Write([0, 0, 0, 1, .. Rect(3, 3, 5, 5, 0), .. new byte[100]]));
        var client = Client(server.Port);
        client.Start();
        Ra2SessionTests.AssertInvalidData((await Collect(client, IsDisconnect)).LastOrDefault());
    }

    [Fact]
    public async Task ServerCutTextLatin1()
    {
        using var server = Connected(io => io.Write([3, 0, 0, 0, 0, 0, 0, 6, 0x6D, 0x61, 0xF1, 0x61, 0x6E, 0x61]));
        var client = Client(server.Port);
        client.Start();
        var events = await Collect(client, e => e is VncEvent.ClipboardText || IsDisconnect(e));
        Assert.Equal(new VncEvent.ClipboardText("mañana"), events.LastOrDefault());
        client.Stop();
    }

    [Fact]
    public async Task ServerClosingIsReported()
    {
        using var server = Connected(async io =>
        {
            await Task.Delay(300);
            io.Close();
        });
        var client = Client(server.Port);
        client.Start();
        var reason = Assert.IsType<VncEvent.Disconnected>((await Collect(client, IsDisconnect)).LastOrDefault()).Reason;
        // Cerrado por el servidor (o error de red).
        Assert.Equal(RfbErrorKind.Closed, reason.Kind);
    }
}

public sealed class ReviewFixTests
{
    private static RfbClient Client(int port, VncCredentials? credentials = null) =>
        new("127.0.0.1", port, credentials ?? new VncCredentials(), QualityMode.Automatic);

    /// <summary>C-1: con seguridad Tight, ServerInit lleva una sección de capacidades que hay que saltar.</summary>
    [Fact]
    public async Task TightSecurityFullSession()
    {
        byte[] challenge = [.. Enumerable.Repeat((byte)3, 16)];
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([2, 16, 2]);
            if ((await io.Read(1))[0] != 16) return;
            await io.U32(1);                                                                    // 1 túnel
            await io.Write(new RfbWriter().I32(0).Bytes(Encoding.UTF8.GetBytes("TGHTNOTUNNEL")).Data);
            await io.Read(4);                                                                   // elige túnel 0
            await io.U32(1);                                                                    // 1 autenticación
            await io.Write(new RfbWriter().I32(2).Bytes(Encoding.UTF8.GetBytes("STDVVNCAUTH_")).Data);
            await io.Read(4);                                                                   // elige 2
            await io.Write(challenge);
            await io.Read(16);
            await io.U32(0);
            await io.Read(1);
            await io.ServerInit(4, 4);
            await io.Write(new RfbWriter().U16(1).U16(1).U16(1).U16(0).Bytes([.. Enumerable.Repeat((byte)0x41, 3 * 16)]).Data);
            await io.DrainClientSetup();
            await io.Write(new RfbWriter().U8(0).U8(0).U16(1).U16(0).U16(0).U16(1).U16(1).I32(0).Bytes([7, 8, 9, 0]).Data);
            await io.Read(10);
            await io.Write([2]);
        });
        var client = Client(server.Port, new VncCredentials(Password: "x"));
        client.Start();
        var events = await Collect(client, e => e is VncEvent.Bell || IsDisconnect(e));
        Assert.IsType<VncEvent.Bell>(events.LastOrDefault());
        Assert.Equal(0x090807u, client.Framebuffer.Pixel(0, 0));
        client.Stop();
    }

    /// <summary>I-4: si el portapapeles se mandó en Latin-1 antes de los caps, al llegar los caps se reenvía ampliado.</summary>
    [Fact]
    public async Task ClipboardResentExtendedAfterCaps()
    {
        string? got = null;
        using var server = Connected(async io =>
        {
            // 1.º el cliente manda el portapapeles en Latin-1 (aún sin caps)
            var h = await io.Read(8);
            await io.Read(h[4] << 24 | h[5] << 16 | h[6] << 8 | h[7]);
            // 2.º el servidor anuncia el ampliado con «provide»
            await io.Write(ClientMessage.ExtendedCutText(new RfbWriter().U32(0x1100_0001).U32(1 << 20).Data).ReplacingFirstByte(3));
            // 3.º leer mensajes del cliente hasta un provide
            for (var i = 0; i < 3; i++)
            {
                var m = await io.Read(8);
                var len = m[4] << 24 | m[5] << 16 | m[6] << 8 | m[7];
                var payload = await io.Read(Math.Abs(len));
                if (len < 0 && ClipboardCodec.ParseExtended(payload, new ZlibInflater()) is ExtendedClipboardMessage.Provide p)
                {
                    got = p.Text;
                    return;
                }
            }
        });
        var client = Client(server.Port);
        client.Start();
        await Collect(client, e => e is VncEvent.Connected || IsDisconnect(e));
        await client.SendClipboard("precio 5 €");
        await WaitUntil(() => got is not null, 100, 20);
        Assert.Equal("precio 5 €", got);
        client.Stop();
    }

    private static async Task<VncEvent?> RejectWith(string reason)
    {
        using var server = new FakeRfbServer(async io =>
        {
            await io.ServerHello();
            await io.Write([0]);   // lista vacía + motivo
            var r = Encoding.UTF8.GetBytes(reason);
            await io.Write(new RfbWriter().U32((uint)r.Length).Bytes(r).Data);
        });
        var client = Client(server.Port);
        client.Start();
        return (await Collect(client, IsDisconnect)).LastOrDefault();
    }

    /// <summary>I-6: un rechazo antes de autenticar no es «contraseña incorrecta».</summary>
    [Fact]
    public async Task RejectionIsNotWrongPassword()
    {
        var r = Assert.IsType<VncEvent.Disconnected>(await RejectWith("Server is not accepting connections")).Reason;
        Assert.Equal(RfbErrorKind.Rejected, r.Kind);
        Assert.Equal("Server is not accepting connections", r.Detail);
        Assert.Equal("El servidor rechazó la conexión: Server is not accepting connections", r.Message);
        var t = Assert.IsType<VncEvent.Disconnected>(await RejectWith("Too many authentication failures")).Reason;
        Assert.Equal("Demasiados intentos: el servidor bloqueó temporalmente las conexiones", t.Message);
    }
}
