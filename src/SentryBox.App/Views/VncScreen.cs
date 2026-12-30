using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SentryBox.App.ViewModels;
using SentryBox.Core.Vnc;

namespace SentryBox.App.Views;

/// <summary>Pantalla remota: dibuja el framebuffer y envía ratón y teclado (equivale a VNCView.swift).</summary>
public sealed class VncScreen : Control
{
    private VncTabViewModel? _vm;
    private WriteableBitmap? _bitmap;
    private Rect _dest;
    private byte _buttons;
    private double _wheel;
    private (int X, int Y)? _lastPoint;
    private readonly PressedKeys _pressed = new();
    private readonly Dictionary<PhysicalKey, uint> _keySyms = [];
    /// <summary>La última tecla no dio un keysym (tecla muerta, compuesta): el carácter llega por TextInput.</summary>
    private bool _expectText;

    public VncScreen()
    {
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        DataContextChanged += (_, _) => Attach(_holds ? DataContext as VncTabViewModel : null);
        AddHandler(TextInputEvent, OnText, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private bool _holds = true;

    /// <summary>
    /// Si esta vista muestra la pantalla remota. Con la pantalla en su ventana propia, la de la pestaña la suelta
    /// (sin eventos ni teclado) y viceversa: solo una a la vez.
    /// </summary>
    public bool Holds
    {
        get => _holds;
        set
        {
            if (value == _holds) return;
            _holds = value;
            Attach(value ? DataContext as VncTabViewModel : null);
            UpdateCapture();
        }
    }

    private void Attach(VncTabViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.FrameUpdated -= OnFrame;
            _vm.FrameResized -= OnResized;
            _vm.CursorChanged -= OnCursor;
            _vm.RemoteClipboard -= OnRemoteClipboard;
            _vm.PropertyChanged -= OnVmProperty;
        }
        _vm = vm;
        if (vm is null) return;
        vm.FrameUpdated += OnFrame;
        vm.FrameResized += OnResized;
        vm.CursorChanged += OnCursor;
        vm.RemoteClipboard += OnRemoteClipboard;
        vm.PropertyChanged += OnVmProperty;
        OnResized();
        if (vm.LastCursor is { } cursor) OnCursor(cursor);
    }

    private void OnVmProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VncTabViewModel.Scale)) InvalidateMeasure();
        if (e.PropertyName is nameof(VncTabViewModel.State) && _vm?.IsLive == false) ReleaseAll();
        if (e.PropertyName is nameof(VncTabViewModel.State)) UpdateCapture();
    }

    // Dibujo

    private void OnResized()
    {
        var fb = _vm?.Framebuffer;
        if (fb is null || fb.Width == 0 || fb.Height == 0) { _bitmap = null; InvalidateVisual(); return; }
        if (_bitmap is null || _bitmap.PixelSize.Width != fb.Width || _bitmap.PixelSize.Height != fb.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(fb.Width, fb.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        InvalidateMeasure();
        OnFrame();
    }

    private unsafe void OnFrame()
    {
        var fb = _vm?.Framebuffer;
        if (fb is null || _bitmap is null) return;
        if (_bitmap.PixelSize.Width != fb.Width || _bitmap.PixelSize.Height != fb.Height) { OnResized(); return; }
        using (var locked = _bitmap.Lock())
        {
            var bmp = locked;
            fb.WithPixels((px, w, h) =>
            {
                if (w != bmp.Size.Width || h != bmp.Size.Height) return;
                for (var y = 0; y < h; y++)
                {
                    var dst = new Span<uint>((byte*)bmp.Address + (long)y * bmp.RowBytes, w);
                    px.Slice(y * w, w).CopyTo(dst);
                }
            });
        }
        InvalidateVisual();
    }

    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var fb = _vm?.Framebuffer;
        if (_vm?.Scale == VncScale.Actual && fb is { Width: > 0 })
            return new Size(fb.Width / Scaling, fb.Height / Scaling);
        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_bitmap is null) return;
        double fw = _bitmap.PixelSize.Width, fh = _bitmap.PixelSize.Height;
        if (_vm?.Scale == VncScale.Actual)
            _dest = new Rect(0, 0, fw / Scaling, fh / Scaling);
        else
        {
            var s = Math.Min(Bounds.Width / fw, Bounds.Height / fh);
            _dest = new Rect((Bounds.Width - fw * s) / 2, (Bounds.Height - fh * s) / 2, fw * s, fh * s);
        }
        context.DrawImage(_bitmap, new Rect(0, 0, fw, fh), _dest);
    }

    // Cursor y portapapeles

    private void OnCursor(PseudoUpdate.CursorShape c) => Cursor = MakeCursor(c) ?? new Cursor(StandardCursorType.Arrow);

    /// <summary>null si el cursor está vacío o es invisible: así siempre se ve una flecha.</summary>
    internal static unsafe Cursor? MakeCursor(PseudoUpdate.CursorShape c)
    {
        int w = c.Width, h = c.Height, rowBytes = (w + 7) / 8;
        if (w <= 0 || h <= 0 || c.Bgra.Length < w * h * 4 || c.Mask.Length < rowBytes * h || c.Mask.All(b => b == 0)) return null;
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            for (var y = 0; y < h; y++)
            {
                var row = (byte*)fb.Address + y * fb.RowBytes;
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    var visible = ((c.Mask[y * rowBytes + x / 8] >> (7 - x % 8)) & 1) == 1;
                    row[x * 4] = visible ? c.Bgra[i] : (byte)0;
                    row[x * 4 + 1] = visible ? c.Bgra[i + 1] : (byte)0;
                    row[x * 4 + 2] = visible ? c.Bgra[i + 2] : (byte)0;
                    row[x * 4 + 3] = visible ? (byte)255 : (byte)0;
                }
            }
        }
        return new Cursor(bmp, new PixelPoint(Math.Clamp(c.HotX, 0, w - 1), Math.Clamp(c.HotY, 0, h - 1)));
    }

    private async void OnRemoteClipboard(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            try { await cb.SetTextAsync(text); } catch { }
    }

    private async Task<string?> LocalClipboard()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } cb) return null;
        try { return await cb.TryGetTextAsync(); } catch { return null; }
    }

    // Foco

    protected override async void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        UpdateCapture();
        _vm?.SendLocalClipboard(await LocalClipboard());
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        UpdateCapture();
        ReleaseAll();
    }

    // Captura de teclas del sistema (Windows+R, Alt+Tab…): solo con la pantalla remota ocupando el monitor

    private Window? _window;
    private KeyboardCapture? _capture;
    private readonly Dictionary<int, uint> _captured = [];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.PropertyChanged += OnWindowProperty;
        UpdateCapture();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.PropertyChanged -= OnWindowProperty;
        _window = null;
        UpdateCapture();
    }

    private void OnWindowProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == WindowBase.IsActiveProperty) UpdateCapture();
    }

    /// <summary>Pantalla completa, o la ventana propia de VNC maximizada. En la ventana principal maximizada no: Alt+Tab sigue siendo local.</summary>
    internal static bool ShouldCapture(bool live, bool focused, bool active, WindowState state, bool ownWindow) =>
        live && focused && active && (state == WindowState.FullScreen || ownWindow && state == WindowState.Maximized);

    private void UpdateCapture()
    {
        var on = OperatingSystem.IsWindows() && _holds && _window is { } w
            && ShouldCapture(_vm?.IsLive == true, IsFocused, w.IsActive, w.WindowState, w is VncWindow);
        if (on == _capture is not null) return;
        if (!on)
        {
            _capture!.Dispose();
            _capture = null;
            ReleaseAll();
            return;
        }
        if (_window!.TryGetPlatformHandle()?.Handle is not { } handle) return;
        // Prioridad de envío: las teclas capturadas llegan antes que las normales pulsadas después.
        KeyboardCapture? mine = null;
        mine = new KeyboardCapture(handle,
            k => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_capture == mine) OnCaptured(k); }, Avalonia.Threading.DispatcherPriority.Send),
            () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_capture == mine) ReleaseAll(); }, Avalonia.Threading.DispatcherPriority.Send));
        _capture = mine;
    }

    private void OnCaptured(CapturedKey k)
    {
        if (_vm is null) return;
        if (!k.Down)
        {
            if (!_captured.Remove(k.Vk, out var up)) return;
            _pressed.Up(up);
            _vm.SendKey(up, false);
            return;
        }
        // Alt de Alt+Tab viaja por el camino normal: si aún no se envió, va primero.
        foreach (var m in k.HeldModifiers)
            if (Vk.ToKey(m) is { } mk && KeyMap.Special(mk) is { } ms && _keySyms.TryAdd(Vk.ModifierKey(m), ms))
            {
                _pressed.Down(ms);
                _vm.SendKey(ms, true);
            }
        uint sym;
        if (Vk.ToKey(k.Vk) is { } key && KeyMap.Special(key) is { } special) sym = special;
        else if (KeyboardCapture.CharacterOf(k.Vk) is { } c) sym = Keysym.ForCharacter(c);
        else return;
        _captured[k.Vk] = sym;
        _pressed.Down(sym);
        _vm.SendKey(sym, true);
    }

    /// <summary>Suelta todas las teclas y botones enviados como «abajo» (evita teclas pegadas en el servidor).</summary>
    public void ReleaseAll()
    {
        foreach (var k in _pressed.ReleaseAll()) _vm?.SendKey(k, false);
        _keySyms.Clear();
        _captured.Clear();
        if (_buttons != 0 && _lastPoint is { } p)
        {
            _buttons = 0;
            _vm?.SendPointer(0, p.X, p.Y);
        }
    }

    // Ratón

    /// <summary>Punto de la vista → píxel remoto (sirve para «Ajustar» y para 1:1).</summary>
    private (int X, int Y)? RemotePoint(Point p)
    {
        if (_bitmap is null || _dest.Width <= 0 || _dest.Height <= 0) return null;
        int fw = _bitmap.PixelSize.Width, fh = _bitmap.PixelSize.Height;
        var x = (int)Math.Floor((p.X - _dest.X) * fw / _dest.Width);
        var y = (int)Math.Floor((p.Y - _dest.Y) * fh / _dest.Height);
        var point = (Math.Clamp(x, 0, fw - 1), Math.Clamp(y, 0, fh - 1));
        _lastPoint = point;
        return point;
    }

    private void SendPointer(PointerEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        _buttons = (byte)((_buttons & ~7) | (props.IsLeftButtonPressed ? 1 : 0) | (props.IsMiddleButtonPressed ? 2 : 0) | (props.IsRightButtonPressed ? 4 : 0));
        if (RemotePoint(e.GetPosition(this)) is { } p) _vm?.SendPointer(_buttons, p.X, p.Y);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        e.Pointer.Capture(this);
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) => SendPointer(e);

    /// <summary>Rueda: botón 4 (máscara 8) arriba y botón 5 (máscara 16) abajo, una pulsación por paso.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (RemotePoint(e.GetPosition(this)) is not { } p) return;
        _wheel += e.Delta.Y;
        var steps = 0;
        while (Math.Abs(_wheel) >= 1 && steps++ < 20)
        {
            var mask = (byte)(_wheel > 0 ? 8 : 16);
            _vm?.SendPointer((byte)(_buttons | mask), p.X, p.Y);
            _vm?.SendPointer(_buttons, p.X, p.Y);
            _wheel += _wheel > 0 ? -1 : 1;
        }
    }

    // Teclado

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        _expectText = false;
        if (_vm is null) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        // Ctrl+V: primero el portapapeles al servidor, luego la V (Ctrl ya está abajo allí).
        if (ctrl && !alt && e.Key == Key.V)
        {
            _ = PasteThenV();
            return;
        }

        uint sym;
        if (KeyMap.Special(e.Key) is { } special) sym = special;
        else if (e.KeySymbol is { Length: > 0 } text && text[0] >= 0x20 && char.ConvertToUtf32(text, 0) is var cp && cp != 0x7F)
        {
            // AltGr llega como Ctrl+Alt: el carácter (@, #, €…) viaja ya hecho, sin Ctrl ni Alt en el servidor.
            if (ctrl && alt) ReleaseCtrlAlt();
            sym = Keysym.ForCharacter(cp);
        }
        else if (KeyMap.Letter(e.Key) is { } letter) sym = Keysym.ForCharacter(letter);
        else { _expectText = true; return; }   // tecla muerta (´, ¨): el carácter llega por TextInput

        _keySyms[e.PhysicalKey] = sym;
        _pressed.Down(sym);
        _vm.SendKey(sym, true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        e.Handled = true;
        if (!_keySyms.Remove(e.PhysicalKey, out var sym)) return;
        _pressed.Up(sym);
        _vm?.SendKey(sym, false);
    }

    private void OnText(object? sender, TextInputEventArgs e)
    {
        if (!_expectText || string.IsNullOrEmpty(e.Text) || _vm is null) return;
        _expectText = false;
        e.Handled = true;
        foreach (var rune in e.Text.EnumerateRunes()) _vm.Tap(Keysym.ForCharacter(rune.Value));
    }

    private void ReleaseCtrlAlt()
    {
        foreach (var (key, sym) in _keySyms.Where(k => KeyMap.IsCtrlOrAlt(k.Value)).ToList())
        {
            _keySyms.Remove(key);
            _pressed.Up(sym);
            _vm?.SendKey(sym, false);
        }
    }

    private async Task PasteThenV()
    {
        _vm?.SendLocalClipboard(await LocalClipboard());
        _vm?.SendKey(Keysym.ForCharacter('v'), true);
        _vm?.SendKey(Keysym.ForCharacter('v'), false);
    }
}

/// <summary>Teclas de Windows (Avalonia) → keysyms X11.</summary>
public static class KeyMap
{
    private static readonly Dictionary<Key, uint> Specials = new()
    {
        [Key.Enter] = 0xFF0D, [Key.Tab] = 0xFF09, [Key.Escape] = 0xFF1B, [Key.Back] = 0xFF08, [Key.Delete] = 0xFFFF,
        [Key.Insert] = 0xFF63, [Key.Home] = 0xFF50, [Key.End] = 0xFF57, [Key.PageUp] = 0xFF55, [Key.PageDown] = 0xFF56,
        [Key.Left] = 0xFF51, [Key.Up] = 0xFF52, [Key.Right] = 0xFF53, [Key.Down] = 0xFF54,
        [Key.LeftShift] = 0xFFE1, [Key.RightShift] = 0xFFE2, [Key.LeftCtrl] = 0xFFE3, [Key.RightCtrl] = 0xFFE4,
        [Key.LeftAlt] = 0xFFE9, [Key.RightAlt] = 0xFFEA, [Key.LWin] = 0xFFEB, [Key.RWin] = 0xFFEC, [Key.Apps] = 0xFF67,
        [Key.CapsLock] = 0xFFE5, [Key.NumLock] = 0xFF7F, [Key.Scroll] = 0xFF14, [Key.PrintScreen] = 0xFF61, [Key.Pause] = 0xFF13,
        [Key.Multiply] = 0xFFAA, [Key.Add] = 0xFFAB, [Key.Subtract] = 0xFFAD, [Key.Decimal] = 0xFFAE, [Key.Divide] = 0xFFAF,
    };

    public static uint? Special(Key key)
    {
        if (Specials.TryGetValue(key, out var s)) return s;
        if (key is >= Key.F1 and <= Key.F24) return 0xFFBE + (uint)(key - Key.F1);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return 0xFFB0 + (uint)(key - Key.NumPad0);
        return null;
    }

    /// <summary>Con Ctrl, Windows no da el carácter: letras y dígitos por su tecla.</summary>
    public static int? Letter(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 'a' + (key - Key.A),
        >= Key.D0 and <= Key.D9 => '0' + (key - Key.D0),
        Key.Space => ' ',
        _ => null,
    };

    public static bool IsCtrlOrAlt(uint sym) => sym is 0xFFE3 or 0xFFE4 or 0xFFE9 or 0xFFEA;
}
