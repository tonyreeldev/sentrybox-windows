using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace SentryBox.Core.Vnc;

/// <summary>Por qué terminó la sesión. Textos de la sección 6.8 del diseño de la versión de Mac.</summary>
public sealed record VncDisconnectReason(RfbErrorKind Kind, string Detail = "", byte[]? Offered = null)
{
    public static VncDisconnectReason Network(string detail) => new(RfbErrorKind.Closed, "red:" + detail);

    public bool IsNetwork => Detail.StartsWith("red:", StringComparison.Ordinal);

    public string Message
    {
        get
        {
            var tooMany = Detail.Contains("too many", StringComparison.OrdinalIgnoreCase);
            return Kind switch
            {
                RfbErrorKind.AuthFailed => tooMany ? "Demasiados intentos: el servidor bloqueó temporalmente las conexiones" : "Contraseña VNC incorrecta",
                RfbErrorKind.Rejected => tooMany ? "Demasiados intentos: el servidor bloqueó temporalmente las conexiones"
                    : Detail.Length == 0 ? "El servidor rechazó la conexión" : $"El servidor rechazó la conexión: {Detail}",
                RfbErrorKind.UnsupportedSecurity =>
                    $"El servidor solo acepta un cifrado que SentryBox todavía no soporta (tipos {string.Join(", ", Offered ?? [])})",
                RfbErrorKind.Truncated or RfbErrorKind.Invalid => "Se perdió la conexión: datos inválidos del servidor",
                RfbErrorKind.Downgrade => "Este servidor usaba cifrado RealVNC y ahora ofrece una conexión sin cifrar. Se detuvo por seguridad: "
                    + "si cambiaste la configuración del servidor, borra su huella en vnc_known_hosts.",
                _ when IsNetwork => Detail.Length > 4 ? $"No se pudo conectar: {Detail[4..]}" : "Se perdió la conexión",
                _ => "El servidor cerró la conexión",
            };
        }
    }

    public bool WrongPassword => Kind == RfbErrorKind.AuthFailed && !Message.StartsWith("Demasiados", StringComparison.Ordinal);
}

public abstract record VncEvent
{
    public sealed record Connected(ServerInit Init, byte Security) : VncEvent;
    public sealed record Updated(RfbRect Rect) : VncEvent;
    public sealed record Resized(int Width, int Height) : VncEvent;
    public sealed record Cursor(PseudoUpdate.CursorShape Shape) : VncEvent;
    public sealed record ClipboardText(string Text) : VncEvent;
    public sealed record Bell : VncEvent;
    public sealed record NeedsCredentials(bool UserRequired) : VncEvent;
    public sealed record HostKey(string Fingerprint, string Display, bool Changed) : VncEvent;
    public sealed record Disconnected(VncDisconnectReason Reason) : VncEvent;
}

/// <summary>Cliente RFB: conecta, autentica, recibe la pantalla y envía teclado, ratón y portapapeles.</summary>
public sealed class RfbClient
{
    public static readonly IReadOnlyDictionary<byte, ISecurityHandler> DefaultHandlers = new Dictionary<byte, ISecurityHandler>
    {
        [SecurityType.None] = new NoneSecurity(),
        [SecurityType.VncAuth] = new VncAuthSecurity(),
        [SecurityType.Tight] = new TightSecurityHandler(),
    };

    /// <summary>Límite del texto del portapapeles recibido (10 MB).</summary>
    public const int MaxCutText = 10 << 20;

    private readonly string _host;
    private readonly int _port;
    private readonly VncCredentials _credentials;
    private readonly IReadOnlyDictionary<byte, ISecurityHandler> _handlers;
    private readonly IVncHostKeyVerifier? _verifier;
    private readonly Func<string, int, Task<IRfbStream>>? _dial;
    private readonly Channel<VncEvent> _events = Channel.CreateUnbounded<VncEvent>();
    private readonly ZrleDecoder _zrle = new();
    private readonly TightDecoder _tight = new();
    private readonly ZlibInflater _clipboardInflater = new();
    private QualityMode _quality;
    private int? _latencyMs;
    private IRfbStream? _stream;
    private TcpClient? _tcp;
    private IRfbStream? _dialed;
    private volatile bool _stopped;
    private bool _started;
    private bool _connected;
    private uint _serverClipboardFlags;
    private string _localClipboard = "";

    public Framebuffer Framebuffer { get; } = new();
    public ChannelReader<VncEvent> Events => _events.Reader;

    /// <param name="dial">Abre el canal (pruebas: servidor falso). Por defecto, TCP con 10 s de espera.</param>
    public RfbClient(string host, int port, VncCredentials credentials, QualityMode quality,
        IReadOnlyDictionary<byte, ISecurityHandler>? handlers = null, IVncHostKeyVerifier? verifier = null,
        Func<string, int, Task<IRfbStream>>? dial = null)
    {
        _host = host;
        _port = port;
        _credentials = credentials;
        _quality = quality;
        _handlers = handlers ?? DefaultHandlers;
        _verifier = verifier;
        _dial = dial;
    }

    /// <summary>RA2 de RealVNC: 129 y 5 cifran toda la sesión; 130 y 6 solo la autenticación.</summary>
    private Dictionary<byte, ISecurityHandler> Ra2Handlers() => new()
    {
        [129] = new Ra2SecurityHandler(256, true, _verifier, _host, _port),
        [5] = new Ra2SecurityHandler(128, true, _verifier, _host, _port),
        [130] = new Ra2SecurityHandler(256, false, _verifier, _host, _port),
        [6] = new Ra2SecurityHandler(128, false, _verifier, _host, _port),
    };

    public void Start()
    {
        if (_started) return;
        _started = true;
        _ = Task.Run(Run);
    }

    public void Stop()
    {
        _stopped = true;
        try { _tcp?.Dispose(); } catch { }
        try { (_dialed as IDisposable)?.Dispose(); } catch { }
        _events.Writer.TryComplete();
    }

    // Envío

    public Task SendKey(uint keysym, bool down) => Write(ClientMessage.Key(down, keysym));
    public Task SendPointer(byte buttons, int x, int y) => Write(ClientMessage.Pointer(buttons, x, y));

    /// <summary>Envía el texto en el formato negociado: ampliado (UTF-8) si el servidor lo anunció, si no Latin-1.</summary>
    public Task SendClipboard(string text)
    {
        _localClipboard = text;
        if ((_serverClipboardFlags & ClipboardCodec.ProvideFlag) != 0)
            return Write(ClientMessage.ExtendedCutText(ClipboardCodec.ExtendedProvide(text)));
        return Write(ClientMessage.CutText(ClipboardCodec.Latin1(text)));
    }

    public Task SetQuality(QualityMode q)
    {
        _quality = q;
        return Write(ClientMessage.SetEncodings(QualityPolicy.Encodings(q, _latencyMs)));
    }

    private async Task Write(byte[] d)
    {
        if (_stream is not { } s || _stopped) return;
        try { await s.Write(d); } catch { }
    }

    // Conexión

    private void Emit(VncEvent e)
    {
        if (!_stopped) _events.Writer.TryWrite(e);
    }

    private void Finish(VncDisconnectReason? reason)
    {
        if (reason is not null) Emit(new VncEvent.Disconnected(reason));
        try { _tcp?.Dispose(); } catch { }
        _events.Writer.TryComplete();
    }

    private async Task<IRfbStream> Dial()
    {
        if (_dial is not null) return _dialed = await _dial(_host, _port);
        var tcp = new TcpClient { NoDelay = true };
        _tcp = tcp;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await tcp.ConnectAsync(Server.NormalizeHost(_host), _port, cts.Token); }
        catch (OperationCanceledException) { throw new SocketException((int)SocketError.TimedOut); }
        return new SocketRfbStream(tcp.GetStream());
    }

    private async Task Run()
    {
        try
        {
            var sw = Stopwatch.StartNew();
            var socket = await Dial();
            _latencyMs = (int)sw.ElapsedMilliseconds;
            _stream = socket;
            var (security, io) = await Handshake(socket);
            _stream = io;
            await io.Write([1]);   // ClientInit: compartir la sesión
            var init = await ReadServerInit(io);
            if (security == SecurityType.Tight) await SkipTightInteractionCaps(io);
            Framebuffer.Resize(init.Width, init.Height);
            await io.Write(ClientMessage.SetPixelFormat(PixelFormat.Bgra32));
            await io.Write(ClientMessage.SetEncodings(QualityPolicy.Encodings(_quality, _latencyMs)));
            await io.Write(ClientMessage.UpdateRequest(false, 0, 0, Framebuffer.Width, Framebuffer.Height));
            _connected = true;
            Emit(new VncEvent.Connected(init, security));
            while (!_stopped) await ReadMessage(io);
        }
        catch (RfbException e) when (e.Kind == RfbErrorKind.NeedsCredentials)
        {
            Emit(new VncEvent.NeedsCredentials(e.UserRequired));
            Finish(null);
        }
        catch (RfbException e) when (e.Kind == RfbErrorKind.HostKey)
        {
            Emit(new VncEvent.HostKey(e.Fingerprint, e.DisplayFingerprint, e.Changed));
            Finish(null);
        }
        catch (RfbException e)
        {
            Finish(_stopped ? null : new VncDisconnectReason(e.Kind, e.Detail, e.Offered));
        }
        catch (Exception e)
        {
            Finish(_stopped ? null : VncDisconnectReason.Network(_connected ? "" : e is SocketException se ? SocketMessage(se) : e.Message));
        }
    }

    private static string SocketMessage(SocketException e) => e.SocketErrorCode switch
    {
        SocketError.TimedOut => "el servidor no responde",
        SocketError.ConnectionRefused => "el puerto VNC está cerrado",
        SocketError.HostNotFound or SocketError.NoData => "no se encontró el servidor",
        SocketError.ConnectionReset or SocketError.ConnectionAborted => "la conexión se cortó",
        _ => e.Message,
    };

    private bool KnowsHostKey() => _verifier is not null && _verifier.Check(_host, _port, "") != HostKeyCheck.Unknown;

    /// <summary>Un servidor con huella RA2 confirmada que ahora elige otro tipo podría ser un ataque: no se le envía nada.</summary>
    private void RefuseDowngrade(byte chosen, IReadOnlyDictionary<byte, ISecurityHandler> ra2)
    {
        if (!ra2.ContainsKey(chosen) && KnowsHostKey()) throw new RfbException(RfbErrorKind.Downgrade);
    }

    private static async Task<ServerInit> ReadServerInit(IRfbStream io)
    {
        var head = await io.Read(24);
        var length = (uint)(head[20] << 24 | head[21] << 16 | head[22] << 8 | head[23]);
        if (length > ServerInit.MaxNameLength) throw RfbException.Invalid("nombre del escritorio demasiado largo");
        byte[] all = [.. head, .. await io.Read((int)length)];
        var r = new RfbReader(all);
        return ServerInit.Parse(ref r);
    }

    /// <summary>Con seguridad Tight, ServerInit sigue con las capacidades de interacción (3 contadores + relleno, 16 bytes cada una).</summary>
    private static async Task SkipTightInteractionCaps(IRfbStream io)
    {
        var d = await io.Read(8);
        var total = (d[0] << 8 | d[1]) + (d[2] << 8 | d[3]) + (d[4] << 8 | d[5]);
        if (total > 768) throw RfbException.Invalid("demasiadas capacidades Tight");
        await io.Read(total * 16);
    }

    private static async Task<string> ReadReason(IRfbStream io)
    {
        var d = await io.Read(4);
        var n = (uint)(d[0] << 24 | d[1] << 16 | d[2] << 8 | d[3]);
        if (n > 4096) throw RfbException.Invalid("motivo demasiado largo");
        return Encoding.UTF8.GetString(await io.Read((int)n));
    }

    /// <summary>Versión, elección de seguridad, autenticación y resultado. Devuelve el tipo usado y el canal.</summary>
    private async Task<(byte, IRfbStream)> Handshake(IRfbStream raw)
    {
        var io = raw;
        var reply = RfbVersion.ClientReply(Encoding.ASCII.GetString(await io.Read(12)));
        await io.Write(Encoding.ASCII.GetBytes(reply));
        var ra2 = Ra2Handlers();
        var handlers = new Dictionary<byte, ISecurityHandler>(ra2);
        foreach (var (k, v) in _handlers) handlers[k] = v;   // los propios (pruebas) mandan
        var supported = handlers.Keys.ToArray();
        byte chosen;
        if (reply == "RFB 003.003\n")
        {
            var d = await io.Read(4);
            var type = (uint)(d[0] << 24 | d[1] << 16 | d[2] << 8 | d[3]);
            if (type == 0) throw new RfbException(RfbErrorKind.Rejected, await ReadReason(io));
            if (type > 255 || !supported.Contains((byte)type))
                throw new RfbException(RfbErrorKind.UnsupportedSecurity) { Offered = [(byte)Math.Min(type, 255)] };
            chosen = (byte)type;
            RefuseDowngrade(chosen, ra2);
        }
        else
        {
            var count = (await io.Read(1))[0];
            if (count == 0) throw new RfbException(RfbErrorKind.Rejected, await ReadReason(io));
            var offered = await io.Read(count);
            chosen = SecurityType.Choose(offered, supported)
                ?? throw new RfbException(RfbErrorKind.UnsupportedSecurity) { Offered = offered };
            RefuseDowngrade(chosen, ra2);
            // Pedir la contraseña antes de elegir el tipo: así no se gasta un intento.
            if (chosen == SecurityType.VncAuth && string.IsNullOrEmpty(_credentials.Password))
                throw new RfbException(RfbErrorKind.NeedsCredentials);
            await io.Write([chosen]);
        }
        if (await handlers[chosen].Authenticate(io, _credentials) is { } secured) io = secured;
        // En 3.3 y 3.7 no hay SecurityResult con «sin seguridad».
        if (chosen == SecurityType.None && reply != "RFB 003.008\n") return (chosen, io);
        var result = await io.Read(4);
        if (result.Any(b => b != 0))
        {
            var reason = reply == "RFB 003.008\n" ? await ReadReason(io) : "Authentication failed";
            throw new RfbException(RfbErrorKind.AuthFailed, reason);
        }
        return (chosen, io);
    }

    // Mensajes del servidor

    private async Task ReadMessage(IRfbStream io)
    {
        var type = (await io.Read(1))[0];
        switch (type)
        {
            case 0: await ReadUpdate(io); break;
            case 1:
                var h = await io.Read(5);
                await io.Read((h[3] << 8 | h[4]) * 6);
                break;
            case 2: Emit(new VncEvent.Bell()); break;
            case 3: await ReadCutText(io); break;
            default: throw RfbException.Invalid($"tipo de mensaje desconocido {type}");
        }
    }

    private async Task ReadCutText(IRfbStream io)
    {
        var h = await io.Read(7);
        var length = h[3] << 24 | h[4] << 16 | h[5] << 8 | h[6];
        var size = (long)Math.Abs((long)length);
        if (size > MaxCutText) throw RfbException.Invalid("portapapeles demasiado grande");
        var payload = await io.Read((int)size);
        if (length >= 0) Emit(new VncEvent.ClipboardText(ClipboardCodec.FromLatin1(payload)));
        else if (await HandleExtendedClipboard(payload) is { } text) Emit(new VncEvent.ClipboardText(text));
    }

    /// <summary>Portapapeles ampliado: responde a caps, notify, request y peek; devuelve el texto de un provide.</summary>
    internal async Task<string?> HandleExtendedClipboard(byte[] payload)
    {
        switch (ClipboardCodec.ParseExtended(payload, _clipboardInflater))
        {
            case ExtendedClipboardMessage.Caps:
                _serverClipboardFlags = (uint)(payload[0] << 24 | payload[1] << 16 | payload[2] << 8 | payload[3]);
                await Write(ClientMessage.ExtendedCutText(ClipboardCodec.ExtendedCaps()));
                // Lo enviado antes en Latin-1 perdió caracteres («?»): se reenvía completo.
                if ((_serverClipboardFlags & ClipboardCodec.ProvideFlag) != 0 && _localClipboard.EnumerateRunes().Any(r => r.Value > 0xFF))
                    await Write(ClientMessage.ExtendedCutText(ClipboardCodec.ExtendedProvide(_localClipboard)));
                break;
            case ExtendedClipboardMessage.Notify:
                await Write(ClientMessage.ExtendedCutText(ClipboardCodec.FlagsOnly(ClipboardCodec.RequestFlag | ClipboardCodec.TextFormat)));
                break;
            case ExtendedClipboardMessage.Request:
                await Write(ClientMessage.ExtendedCutText(ClipboardCodec.ExtendedProvide(_localClipboard)));
                break;
            case ExtendedClipboardMessage.Peek:
                await Write(ClientMessage.ExtendedCutText(ClipboardCodec.FlagsOnly(ClipboardCodec.NotifyFlag | ClipboardCodec.TextFormat)));
                break;
            case ExtendedClipboardMessage.Provide p:
                return p.Text;
        }
        return null;
    }

    private async Task ReadUpdate(IRfbStream io)
    {
        var h = await io.Read(3);
        var count = h[1] << 8 | h[2];
        var resized = false;
        for (var i = 0; i < count; i++)
        {
            var rh = await io.Read(12);
            var rect = new RfbRect(rh[0] << 8 | rh[1], rh[2] << 8 | rh[3], rh[4] << 8 | rh[5], rh[6] << 8 | rh[7]);
            var encoding = rh[8] << 24 | rh[9] << 16 | rh[10] << 8 | rh[11];
            if (PseudoDecoder.IsPseudo(encoding))
            {
                var data = await FetchPseudo(io, encoding, rect);
                var update = DecodePseudo(data, encoding, rect);
                switch (update)
                {
                    case PseudoUpdate.LastRect:
                        await RequestUpdate(io, resized);
                        return;
                    case PseudoUpdate.DesktopSize ds:
                        Framebuffer.Resize(ds.Width, ds.Height);
                        resized = true;
                        Emit(new VncEvent.Resized(Framebuffer.Width, Framebuffer.Height));
                        break;
                    case PseudoUpdate.CursorShape c:
                        Emit(new VncEvent.Cursor(c));
                        break;
                }
                continue;
            }
            Framebuffer.Check(rect);
            var body = await Fetch(io, encoding, rect);
            DecodeRect(body, encoding, rect);
            Emit(new VncEvent.Updated(rect));
        }
        await RequestUpdate(io, resized);
    }

    private static PseudoUpdate DecodePseudo(byte[] data, int encoding, RfbRect rect)
    {
        var r = new RfbReader(data);
        return PseudoDecoder.Decode(encoding, rect, ref r);
    }

    private void DecodeRect(byte[] body, int encoding, RfbRect rect)
    {
        var r = new RfbReader(body);
        switch (encoding)
        {
            case RfbEncoding.Raw: RawDecoder.Decode(ref r, rect, Framebuffer); break;
            case RfbEncoding.CopyRect: CopyRectDecoder.Decode(ref r, rect, Framebuffer); break;
            case RfbEncoding.Zrle: _zrle.Decode(ref r, rect, Framebuffer); break;
            case RfbEncoding.Tight: _tight.Decode(ref r, rect, Framebuffer); break;
            default: throw RfbException.Invalid($"codificación desconocida {encoding}");
        }
    }

    private Task RequestUpdate(IRfbStream io, bool full) =>
        io.Write(ClientMessage.UpdateRequest(!full, 0, 0, Framebuffer.Width, Framebuffer.Height));

    private static async Task<byte[]> FetchPseudo(IRfbStream io, int encoding, RfbRect rect)
    {
        if (encoding != RfbEncoding.Cursor) return [];
        if (rect.W > 256 || rect.H > 256) throw RfbException.Invalid("cursor demasiado grande");
        return await io.Read(rect.W * rect.H * 4 + (rect.W + 7) / 8 * rect.H);
    }

    /// <summary>Lee del socket exactamente los bytes del rectángulo, para decodificarlo después sin esperas.</summary>
    private static async Task<byte[]> Fetch(IRfbStream io, int encoding, RfbRect rect)
    {
        switch (encoding)
        {
            case RfbEncoding.Raw: return await io.Read(rect.W * rect.H * 4);
            case RfbEncoding.CopyRect: return await io.Read(4);
            case RfbEncoding.Zrle:
                var head = await io.Read(4);
                var length = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
                if (length > ZrleDecoder.MaxCompressed) throw RfbException.Invalid("rectángulo ZRLE demasiado grande");
                return [.. head, .. await io.Read((int)length)];
            case RfbEncoding.Tight: return await FetchTight(io, rect);
            default: throw RfbException.Invalid($"codificación desconocida {encoding}");
        }
    }

    private static async Task<byte[]> FetchTight(IRfbStream io, RfbRect rect)
    {
        var o = new List<byte>(await io.Read(1));
        var control = o[0];

        async Task<int> Compact()
        {
            var n = 0;
            for (var i = 0; i < 3; i++)
            {
                var b = (await io.Read(1))[0];
                o.Add(b);
                n |= (i < 2 ? b & 0x7F : b) << (7 * i);
                if (i == 2 || (b & 0x80) == 0) break;
            }
            if (n > TightDecoder.MaxCompressed) throw RfbException.Invalid("rectángulo Tight demasiado grande");
            return n;
        }

        var kind = control >> 4;
        if (kind == 0x8) o.AddRange(await io.Read(3));
        else if (kind == 0x9) o.AddRange(await io.Read(await Compact()));
        else if ((kind & 0x8) == 0)
        {
            byte filter = 0;
            if ((control & 0x40) != 0)
            {
                filter = (await io.Read(1))[0];
                o.Add(filter);
            }
            var count = rect.W * rect.H;
            var size = count * 3;
            if (filter == 1)
            {
                var n = (await io.Read(1))[0];
                o.Add(n);
                var colors = n + 1;
                o.AddRange(await io.Read(colors * 3));
                size = colors == 2 ? (rect.W + 7) / 8 * rect.H : count;
            }
            else if (filter != 0 && filter != 2) throw RfbException.Invalid("filtro Tight desconocido");
            if (size < 12) o.AddRange(await io.Read(size));
            else o.AddRange(await io.Read(await Compact()));
        }
        else throw RfbException.Invalid("compresión Tight no soportada");
        return [.. o];
    }
}
