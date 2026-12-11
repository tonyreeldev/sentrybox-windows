using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Porta.Pty;
using SentryBox.Core;

namespace SentryBox.App.Terminal;

/// <summary>
/// Terminal con xterm.js (el motor de VS Code y Tabby) dentro de WebView2. Lo que sale del shell entra en lotes
/// (base64) y lo que escribe el usuario vuelve por postMessage. La página se carga una sola vez por pestaña.
/// </summary>
public sealed class XtermView : Decorator
{
    private readonly NativeWebView _web;
    private readonly ConcurrentQueue<byte[]> _output = new();
    private IPtyConnection? _pty;
    private int _pumping;
    private bool _loaded;
    private bool _pageReady;
    private readonly List<string> _pendingScripts = [];

    public XtermView(TerminalAppearance look)
    {
        Look = look;
        var bg = Color.Parse(look.Colors.Background);
        _web = new NativeWebView { Background = new SolidColorBrush(bg) };
        _web.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = false;
            if (e is WindowsWebView2EnvironmentRequestedEventArgs w)
                w.UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SentryBox", "WebView2");
        };
        _web.WebMessageReceived += (_, e) => { if (e.Body is { } body) OnMessage(body); };
        Child = _web;
        AttachedToVisualTree += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var page = Page(look);
                _web.Navigate(page);
            }
            catch (Exception e) { Log("error al navegar: " + e); }
        };
    }

    public TerminalAppearance Look { get; }

    internal static void Log(string m)
    {
        if (Environment.GetEnvironmentVariable("SENTRYBOX_LOG") is { Length: > 0 } f)
            try { File.AppendAllText(f, $"{DateTime.Now:HH:mm:ss.fff} {m}\n"); } catch { }
    }
    public int Cols { get; private set; } = 80;
    public int Rows { get; private set; } = 24;

    /// <summary>La página está lista y sabe su tamaño (columnas, filas): ya se puede abrir el shell.</summary>
    public event Action<int, int>? Ready;
    public event Action<int, int>? Resized;
    /// <summary>El shell cerró su salida (exit, desconexión).</summary>
    public event Action? Exited;
    /// <summary>Atajos de SentryBox pulsados dentro de la terminal («ctrl+shift+t», «ctrl+shift+w», «ctrl+k»).</summary>
    public event Action<string>? Shortcut;

    /// <summary>Une la terminal a un shell (local o SSH). La lectura va en un hilo propio (es bloqueante).</summary>
    public void Attach(IPtyConnection pty)
    {
        _pty = pty;
        pty.Resize(Cols, Rows);
        var thread = new Thread(() => ReadLoop(pty)) { IsBackground = true, Name = "xterm-read" };
        thread.Start();
    }

    private void ReadLoop(IPtyConnection pty)
    {
        var buf = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var n = pty.ReaderStream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                _output.Enqueue(buf[..n]);
                Pump();
            }
        }
        catch (Exception) { /* canal cerrado */ }
        Dispatcher.UIThread.Post(() =>
        {
            if (_pty == pty) _pty = null;
            Exited?.Invoke();
        });
    }

    /// <summary>Un solo envío a la vez a la página: junta todo lo pendiente en un lote.</summary>
    private void Pump()
    {
        if (Interlocked.Exchange(ref _pumping, 1) == 1) return;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                while (!_output.IsEmpty)
                {
                    using var batch = new MemoryStream();
                    while (batch.Length < 512 * 1024 && _output.TryDequeue(out var chunk)) batch.Write(chunk);
                    await Script($"sb.write('{Convert.ToBase64String(batch.GetBuffer(), 0, (int)batch.Length)}')");
                }
            }
            finally
            {
                Interlocked.Exchange(ref _pumping, 0);
                if (!_output.IsEmpty) Pump();
            }
        });
    }

    private async Task Script(string js)
    {
        if (!_pageReady) { _pendingScripts.Add(js); return; }
        try { await _web.InvokeScript(js); } catch { /* página cerrada */ }
    }

    /// <summary>Escribe un aviso en la terminal (no va al shell).</summary>
    public void WriteNotice(string text) => _ = Script($"sb.text({JsonSerializer.Serialize(text)})");

    public void FocusTerminal()
    {
        _web.Focus();
        _ = Script("sb.focus()");
    }

    private void Send(byte[] bytes)
    {
        if (_pty is not { } pty) return;
        try
        {
            pty.WriterStream.Write(bytes, 0, bytes.Length);
            pty.WriterStream.Flush();
        }
        catch { /* canal cerrado */ }
    }

    private async void OnMessage(string body)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(body).RootElement; } catch (JsonException) { return; }
        switch (m.GetProperty("t").GetString())
        {
            case "ready":
                Cols = m.GetProperty("cols").GetInt32();
                Rows = m.GetProperty("rows").GetInt32();
                _pageReady = true;
                foreach (var js in _pendingScripts) await Script(js);
                _pendingScripts.Clear();
                Ready?.Invoke(Cols, Rows);
                break;
            case "resize":
                Cols = m.GetProperty("cols").GetInt32();
                Rows = m.GetProperty("rows").GetInt32();
                _pty?.Resize(Cols, Rows);
                Resized?.Invoke(Cols, Rows);
                break;
            case "data":
                Send(Encoding.UTF8.GetBytes(m.GetProperty("d").GetString() ?? ""));
                break;
            case "bin":
                Send(Encoding.Latin1.GetBytes(m.GetProperty("d").GetString() ?? ""));
                break;
            case "copy":
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                    try { await cb.SetTextAsync(m.GetProperty("s").GetString() ?? ""); } catch { }
                break;
            case "paste":
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip && await clip.TryGetTextAsync() is { Length: > 0 } text)
                    await Script($"sb.paste({JsonSerializer.Serialize(text)})");
                break;
            case "link":
                if (Uri.TryCreate(m.GetProperty("url").GetString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                break;
            case "log":
                Log(m.GetProperty("s").GetString() ?? "");
                break;
            case "key":
                Shortcut?.Invoke(m.GetProperty("k").GetString() ?? "");
                break;
        }
    }

    private static readonly string[] Files = ["xterm.js", "xterm.css", "addon-fit.js", "addon-unicode11.js", "addon-web-links.js", "addon-webgl.js"];

    /// <summary>
    /// Escribe la página (con la apariencia en línea) y los archivos de xterm.js en %LOCALAPPDATA%\SentryBox\xterm
    /// y devuelve su dirección. Se cargan desde disco: NavigateToString de WebView2 corta a los 2 MB.
    /// </summary>
    internal static Uri Page(TerminalAppearance look)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SentryBox", "xterm");
        Directory.CreateDirectory(dir);
        foreach (var name in Files)
        {
            var target = Path.Combine(dir, name);
            using var src = AssetLoader.Open(new Uri($"avares://SentryBox/Assets/xterm/{name}"));
            if (File.Exists(target) && new FileInfo(target).Length == src.Length) continue;
            using var dst = File.Create(target);
            src.CopyTo(dst);
        }
        var html = Html(look);
        var file = Path.Combine(dir, $"terminal-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(html)))[..12]}.html");
        if (!File.Exists(file)) File.WriteAllText(file, html);
        return new Uri(file);
    }

    internal static string Html(TerminalAppearance look)
    {
        using var s = AssetLoader.Open(new Uri("avares://SentryBox/Assets/xterm/terminal.html"));
        var template = new StreamReader(s).ReadToEnd();
        var c = look.Colors;
        var sel = Color.Parse(c.Selection);
        var config = new
        {
            fontFamily = string.Join(", ", new[] { look.Font is null ? null : $"'{look.Font}'", "'Cascadia Mono'", "Consolas", "monospace" }.OfType<string>()),
            fontSize = Math.Round(look.FontSizePt * 96 / 72, 1),
            theme = new
            {
                background = c.Background, foreground = c.Foreground, cursor = c.Cursor, cursorAccent = c.Background,
                selectionBackground = $"rgba({sel.R},{sel.G},{sel.B},0.35)",
                black = c.Ansi[0], red = c.Ansi[1], green = c.Ansi[2], yellow = c.Ansi[3],
                blue = c.Ansi[4], magenta = c.Ansi[5], cyan = c.Ansi[6], white = c.Ansi[7],
                brightBlack = c.Ansi[8], brightRed = c.Ansi[9], brightGreen = c.Ansi[10], brightYellow = c.Ansi[11],
                brightBlue = c.Ansi[12], brightMagenta = c.Ansi[13], brightCyan = c.Ansi[14], brightWhite = c.Ansi[15],
            },
        };
        // «<» escapado: el JSON va dentro de un <script>.
        return template.Replace("/*CONFIG*/", JsonSerializer.Serialize(config).Replace("<", "\\u003c"));
    }
}

/// <summary>Shell local en una consola de Windows (ConPTY): pwsh si está instalado, si no Windows PowerShell.</summary>
public static class LocalShell
{
    public static Task<IPtyConnection> Start(LocalCommand command, int cols, int rows)
    {
        var shell = command.App;
        var exe = shell.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? shell : shell + ".exe";
        var path = Path.IsPathRooted(shell) ? shell
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(d => Path.Combine(d.Trim(), exe)).FirstOrDefault(File.Exists) ?? shell;
        return PtyProvider.SpawnAsync(new PtyOptions
        {
            Name = "SentryBox",
            App = path,
            CommandLine = [.. command.Args],
            Cwd = command.StartingDirectory ?? SshPaths.Home,
            Cols = Math.Max(cols, 2),
            Rows = Math.Max(rows, 2),
            InheritEnvironment = true,
            Environment = new Dictionary<string, string> { ["TERM_PROGRAM"] = "SentryBox", ["COLORTERM"] = "truecolor" },
        }, CancellationToken.None);
    }
}
