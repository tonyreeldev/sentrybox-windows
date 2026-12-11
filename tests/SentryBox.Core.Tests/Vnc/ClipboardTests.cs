using SentryBox.Core.Vnc;
using static SentryBox.Core.Tests.Vnc.RfbServerScript;

namespace SentryBox.Core.Tests.Vnc;

public sealed class ClipboardTests
{
    [Fact]
    public void Latin1RoundTripSpanish()
    {
        var s = "Año número ñ";
        Assert.Equal(s, ClipboardCodec.FromLatin1(ClipboardCodec.Latin1(s)));
        Assert.Equal("emoji ?", ClipboardCodec.FromLatin1(ClipboardCodec.Latin1("emoji 😀")));
    }

    [Fact]
    public void ExtendedProvideRoundTrip()
    {
        var payload = ClipboardCodec.ExtendedProvide("señal ✓");
        Assert.Equal(new ExtendedClipboardMessage.Provide("señal ✓"), ClipboardCodec.ParseExtended(payload, new ZlibInflater()));
    }

    [Fact]
    public void ExtendedCapsParses() =>
        Assert.Equal(new ExtendedClipboardMessage.Caps(ClipboardCodec.TextMax),
            ClipboardCodec.ParseExtended(ClipboardCodec.ExtendedCaps(), new ZlibInflater()));

    [Fact]
    public void ClipboardNoLoop()
    {
        var sync = new ClipboardSync();
        sync.Received("x");
        Assert.False(sync.ShouldSend("x"));
        Assert.True(sync.ShouldSend("y"));
        Assert.False(sync.ShouldSend("y"));   // ya enviado
    }

    [Fact]
    public async Task NotifyTriggersRequest()
    {
        uint? flags = null;
        using var server = Connected(async io =>
        {
            await io.Write(ClientMessage.ExtendedCutText(new RfbWriter().U32(0x0800_0001).Data).ReplacingFirstByte(3));
            var head = await io.Read(8);
            if (head[0] != 6) return;
            var d = await io.Read(4);
            flags = (uint)(d[0] << 24 | d[1] << 16 | d[2] << 8 | d[3]);
        });
        var client = new RfbClient("127.0.0.1", server.Port, new VncCredentials(), QualityMode.Automatic);
        client.Start();
        await WaitUntil(() => flags is not null, 50, 20);
        Assert.Equal(0x0200_0001u, flags);
        client.Stop();
    }
}
