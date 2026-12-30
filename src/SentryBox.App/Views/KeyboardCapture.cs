using System.Runtime.InteropServices;
using Avalonia.Input;

namespace SentryBox.App.Views;

/// <summary>Una tecla quitada a Windows. <paramref name="HeldModifiers"/>: códigos de Ctrl, Alt y Mayús pulsados en ese momento.</summary>
public readonly record struct CapturedKey(int Vk, bool Down, IReadOnlyList<int> HeldModifiers);

/// <summary>
/// Qué teclas se le quitan a Windows mientras la pantalla remota tiene el teclado: la tecla Windows y todo lo que se
/// pulse con ella, Alt+Tab, Alt+Esc, Alt+F4, Alt+Espacio y Ctrl+Esc (también Ctrl+Mayús+Esc). Lo demás sigue su curso normal.
/// </summary>
public sealed class KeyCapturePolicy
{
    private readonly HashSet<int> _taken = [];

    /// <summary>true = no dejar que Windows la vea. Una tecla se suelta por el mismo camino por el que se pulsó.</summary>
    public bool Take(int vk, bool down, bool alt, bool ctrl)
    {
        if (!down) return _taken.Remove(vk);
        // Repetición de una tecla ya quitada (aunque se haya soltado antes Alt o Windows).
        if (_taken.Contains(vk)) return true;
        var take = IsWin(vk) || _taken.Any(IsWin)
            || alt && (vk is Vk.Tab or Vk.Escape or Vk.F4 or Vk.Space)
            || ctrl && vk == Vk.Escape;
        if (take) _taken.Add(vk);
        return take;
    }

    public void Reset() => _taken.Clear();

    private static bool IsWin(int vk) => vk is Vk.LWin or Vk.RWin;
}

/// <summary>Códigos de tecla virtual de Windows que usa la captura.</summary>
public static class Vk
{
    public const int Tab = 0x09, Escape = 0x1B, Space = 0x20, LWin = 0x5B, RWin = 0x5C, F4 = 0x73;
    public const int LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5;

    /// <summary>Teclas sin carácter (las que van por <see cref="KeyMap.Special"/>).</summary>
    public static Key? ToKey(int vk) => vk switch
    {
        0x08 => Key.Back, Tab => Key.Tab, 0x0D => Key.Enter, 0x13 => Key.Pause, 0x14 => Key.CapsLock, Escape => Key.Escape,
        0x21 => Key.PageUp, 0x22 => Key.PageDown, 0x23 => Key.End, 0x24 => Key.Home,
        0x25 => Key.Left, 0x26 => Key.Up, 0x27 => Key.Right, 0x28 => Key.Down,
        0x2C => Key.PrintScreen, 0x2D => Key.Insert, 0x2E => Key.Delete,
        LWin => Key.LWin, RWin => Key.RWin, 0x5D => Key.Apps,
        >= 0x60 and <= 0x69 => Key.NumPad0 + (vk - 0x60),
        0x6A => Key.Multiply, 0x6B => Key.Add, 0x6D => Key.Subtract, 0x6E => Key.Decimal, 0x6F => Key.Divide,
        >= 0x70 and <= 0x87 => Key.F1 + (vk - 0x70),
        0x90 => Key.NumLock, 0x91 => Key.Scroll,
        LShift => Key.LeftShift, RShift => Key.RightShift, LCtrl => Key.LeftCtrl, RCtrl => Key.RightCtrl,
        LAlt => Key.LeftAlt, RAlt => Key.RightAlt,
        _ => null,
    };

    /// <summary>La misma tecla modificadora como la nombra Avalonia (así su «soltar» normal también la encuentra).</summary>
    public static PhysicalKey ModifierKey(int vk) => vk switch
    {
        LShift => PhysicalKey.ShiftLeft, RShift => PhysicalKey.ShiftRight,
        LCtrl => PhysicalKey.ControlLeft, RCtrl => PhysicalKey.ControlRight,
        LAlt => PhysicalKey.AltLeft, RAlt => PhysicalKey.AltRight,
        _ => PhysicalKey.None,
    };
}

/// <summary>
/// Gancho de teclado de bajo nivel (WH_KEYBOARD_LL) mientras la pantalla remota ocupa el monitor. Corre en su propio
/// hilo: si la interfaz se traba, el teclado del equipo no se retrasa ni Windows retira el gancho.
/// Ctrl+Alt+Supr no se puede capturar (lo atiende Windows antes que nadie).
/// </summary>
public sealed class KeyboardCapture : IDisposable
{
    private readonly nint _window;
    private readonly Action<CapturedKey> _onKey;
    private readonly Action _onLost;
    private readonly KeyCapturePolicy _policy = new();
    private readonly HookProc _hookProc;       // referencias vivas: Windows guarda los punteros
    private readonly WinEventProc _eventProc;
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private uint _threadId;

    /// <param name="window">Solo se quitan teclas si esta ventana está delante.</param>
    /// <param name="onKey">Se llama en el hilo del gancho: debe volver enseguida.</param>
    /// <param name="onLost">Windows cambió de escritorio (bloqueo, UAC, Ctrl+Alt+Supr): no llegarán los «soltar».</param>
    public KeyboardCapture(nint window, Action<CapturedKey> onKey, Action onLost)
    {
        _window = window;
        _onKey = onKey;
        _onLost = onLost;
        _hookProc = OnHook;
        _eventProc = OnDesktopSwitch;
        _thread = new Thread(Run) { IsBackground = true, Name = "SentryBox teclado VNC", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait();
    }

    public bool Installed { get; private set; }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        PeekMessageW(out _, 0, 0, 0, 0);   // crea la cola de mensajes antes de que Dispose pueda enviar WM_QUIT
        var hook = SetWindowsHookExW(13, _hookProc, GetModuleHandleW(null), 0);
        var ev = SetWinEventHook(0x0020, 0x0020, 0, _eventProc, 0, 0, 0);   // EVENT_SYSTEM_DESKTOPSWITCH
        Installed = hook != 0;
        _ready.Set();
        while (GetMessageW(out _, 0, 0, 0) > 0) { }
        if (hook != 0) UnhookWindowsHookEx(hook);
        if (ev != 0) UnhookWinEvent(ev);
    }

    private nint OnHook(int code, nint wParam, nint lParam)
    {
        if (code == 0)
        {
            if (GetForegroundWindow() != _window) _policy.Reset();
            else
            {
                var vk = Marshal.ReadInt32(lParam);
                var flags = Marshal.ReadInt32(lParam, 8);
                var down = (flags & 0x80) == 0;
                var alt = (flags & 0x20) != 0;
                if (_policy.Take(vk, down, alt, IsDown(Vk.LCtrl) || IsDown(Vk.RCtrl)))
                {
                    _onKey(new CapturedKey(vk, down, down ? Held() : []));
                    return 1;
                }
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static int[] Held() =>
        new[] { Vk.LCtrl, Vk.RCtrl, Vk.LAlt, Vk.RAlt, Vk.LShift, Vk.RShift }.Where(IsDown).ToArray();

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void OnDesktopSwitch(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        _policy.Reset();
        _onLost();
    }

    /// <summary>El carácter de la tecla sin modificadores, según la distribución del teclado (null si no tiene).</summary>
    public static int? CharacterOf(int vk)
    {
        var c = MapVirtualKeyW((uint)vk, 2) & 0x7FFFFFFF;   // el bit alto marca una tecla muerta
        return c < 0x20 ? null : char.ToLowerInvariant((char)c);
    }

    public void Dispose()
    {
        PostThreadMessageW(_threadId, 0x0012, 0, 0);   // WM_QUIT
        _thread.Join(1000);
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);
    private delegate void WinEventProc(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
