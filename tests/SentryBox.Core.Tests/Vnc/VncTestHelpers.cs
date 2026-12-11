// Ayudas de las pruebas VNC: port de FakeRFBServer.swift, MemoryIO.swift y ZlibHelper.swift de la versión de Mac.
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

/// <summary>Canal en memoria: lo escrito se puede volver a leer (prueba de ida y vuelta).</summary>
internal sealed class MemoryRfbStream(byte[]? initial = null) : IRfbStream
{
    private readonly Lock _lock = new();
    private byte[] _buffer = initial ?? [];
    private readonly List<byte[]> _writes = [];

    public List<byte[]> Writes { get { lock (_lock) return [.. _writes]; } }

    public Task<byte[]> Read(int n)
    {
        lock (_lock)
        {
            if (_buffer.Length < n) throw new RfbException(RfbErrorKind.Closed);
            var o = _buffer[..n];
            _buffer = _buffer[n..];
            return Task.FromResult(o);
        }
    }

    public Task Write(byte[] d)
    {
        lock (_lock)
        {
            _writes.Add(d);
            _buffer = [.. _buffer, .. d];
        }
        return Task.CompletedTask;
    }
}

/// <summary>Canal del servidor falso: socket con lecturas exactas y cierre.</summary>
internal sealed class ServerIo(TcpClient tcp) : IRfbStream
{
    private readonly SocketRfbStream _s = new(tcp.GetStream());
    public Task<byte[]> Read(int n) => _s.Read(n);
    public Task Write(byte[] d) => _s.Write(d);
    public void Close() { try { tcp.Client.Shutdown(SocketShutdown.Both); } catch { } tcp.Dispose(); }
}

/// <summary>Servidor VNC de mentira en 127.0.0.1: acepta una conexión y ejecuta un guion con ella.</summary>
internal sealed class FakeRfbServer : IDisposable
{
    private readonly TcpListener _listener;
    private TcpClient? _client;
    public int Port { get; }

    public FakeRfbServer(Func<ServerIo, Task> script)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try
            {
                var c = await _listener.AcceptTcpClientAsync();
                _client = c;
                c.NoDelay = true;
                await script(new ServerIo(c));
            }
            catch { }
        });
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch { }
        try { _client?.Dispose(); } catch { }
    }
}

internal static class RfbServerScript
{
    /// <summary>Envía la versión 3.8 y lee la respuesta del cliente.</summary>
    public static async Task<string> ServerHello(this IRfbStream io)
    {
        await io.Write(Encoding.ASCII.GetBytes("RFB 003.008\n"));
        return Encoding.UTF8.GetString(await io.Read(12));
    }

    public static Task U32(this IRfbStream io, uint v) => io.Write(new RfbWriter().U32(v).Data);

    public static Task ServerInit(this IRfbStream io, int width, int height, string name = "Fake")
    {
        var n = Encoding.UTF8.GetBytes(name);
        var w = new RfbWriter().U16((ushort)width).U16((ushort)height)
            .Bytes(ClientMessage.SetPixelFormat(PixelFormat.Bgra32).AsSpan(4))   // los 16 bytes del formato
            .U32((uint)n.Length).Bytes(n);
        return io.Write(w.Data);
    }

    public static Task Failure(this IRfbStream io, string reason)
    {
        var r = Encoding.UTF8.GetBytes(reason);
        return io.Write(new RfbWriter().U32(1).U32((uint)r.Length).Bytes(r).Data);
    }

    /// <summary>Lee y descarta lo que el cliente manda tras ServerInit (SetPixelFormat, SetEncodings, petición).</summary>
    public static async Task DrainClientSetup(this IRfbStream io)
    {
        await io.Read(20);                                  // SetPixelFormat
        var h = await io.Read(4);                           // SetEncodings: tipo, relleno, cantidad
        await io.Read((h[2] << 8 | h[3]) * 4);
        await io.Read(10);                                  // FramebufferUpdateRequest
    }

    /// <summary>Servidor sin seguridad que llega hasta después de la configuración del cliente.</summary>
    public static FakeRfbServer Connected(Func<ServerIo, Task> after) => new(async io =>
    {
        await io.ServerHello();
        await io.Write([1, 1]);           // sin seguridad
        await io.Read(1);
        await io.U32(0);
        await io.Read(1);
        await io.ServerInit(4, 4);
        await io.DrainClientSetup();
        await after(io);
    });

    public static byte[] Rect(int x, int y, int w, int h, int enc) =>
        new RfbWriter().U16((ushort)x).U16((ushort)y).U16((ushort)w).U16((ushort)h).I32(enc).Data;

    /// <summary>ServerCutText tiene la misma forma que ClientCutText, con tipo 3.</summary>
    public static byte[] ReplacingFirstByte(this byte[] d, byte b) { var o = (byte[])d.Clone(); o[0] = b; return o; }

    public static bool IsDisconnect(VncEvent e) => e is VncEvent.Disconnected;

    /// <summary>Recoge eventos del cliente hasta que se cumple la condición (o hasta 5 s).</summary>
    public static async Task<List<VncEvent>> Collect(RfbClient client, Func<VncEvent, bool> done)
    {
        var seen = new List<VncEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await foreach (var e in client.Events.ReadAllAsync(cts.Token))
            {
                seen.Add(e);
                if (done(e)) break;
            }
        }
        catch (OperationCanceledException) { }
        return seen;
    }

    public static async Task WaitUntil(Func<bool> cond, int tries, int ms)
    {
        for (var i = 0; i < tries && !cond(); i++) await Task.Delay(ms);
    }
}

/// <summary>Compresor zlib persistente (como el del servidor VNC: Z_SYNC_FLUSH entre rectángulos).</summary>
internal sealed class TestDeflater : IDisposable
{
    private readonly MemoryStream _out = new();
    private readonly ZLibStream _z;
    private long _taken;

    public TestDeflater() => _z = new ZLibStream(_out, CompressionLevel.Optimal, leaveOpen: true);

    public byte[] Compress(byte[] input)
    {
        _z.Write(input);
        _z.Flush();   // Z_SYNC_FLUSH
        var all = _out.ToArray();
        var o = all[(int)_taken..];
        _taken = all.Length;
        return o;
    }

    public void Dispose() => _z.Dispose();

    /// <summary>ZRLE: longitud u32 + datos comprimidos.</summary>
    public static byte[] ZrlePayload(byte[] compressed) => new RfbWriter().U32((uint)compressed.Length).Bytes(compressed).Data;
}

internal static class Hex
{
    public static byte[] Bytes(string hex) => Convert.FromHexString(hex);
    public static string Of(byte[] d) => Convert.ToHexStringLower(d);
}

/// <summary>Verificador en memoria (MemVerifier de la versión de Mac).</summary>
internal sealed class MemVerifier(Dictionary<string, string>? known = null) : IVncHostKeyVerifier
{
    public HostKeyCheck Check(string host, int port, string fingerprint) =>
        known is null || !known.TryGetValue($"{host}:{port}", out var f) ? HostKeyCheck.Unknown
            : f == fingerprint ? HostKeyCheck.Trusted : HostKeyCheck.Changed;
}

internal sealed class AnyPortVerifier : IVncHostKeyVerifier
{
    public HostKeyCheck Check(string host, int port, string fingerprint) => HostKeyCheck.Changed;
}
