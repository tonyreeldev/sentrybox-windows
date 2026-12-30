using Avalonia.Controls;
using Avalonia.Input;
using SentryBox.App.Views;

namespace SentryBox.App.Tests;

public sealed class KeyboardCaptureTests
{
    private readonly KeyCapturePolicy _policy = new();
    private const int R = 0x52, A = 0x41;

    private bool Down(int vk, bool alt = false, bool ctrl = false) => _policy.Take(vk, true, alt, ctrl);
    private bool Up(int vk) => _policy.Take(vk, false, false, false);

    [Fact]
    public void WindowsComboNeverReachesTheLocalPc()
    {
        Assert.True(Down(Vk.LWin));
        Assert.True(Down(R));
        Assert.True(Up(R));
        Assert.True(Up(Vk.LWin));
        Assert.False(Down(R));   // sin Windows, la R es normal
        Assert.False(Up(R));
    }

    [Fact]
    public void KeyIsReleasedTheWayItWasPressed()
    {
        // Windows se suelta antes que la R: el «soltar» de la R también es del servidor.
        Down(Vk.RWin); Down(R);
        Assert.True(Up(Vk.RWin));
        Assert.True(Up(R));
        // A pulsada antes que Windows: su «soltar» sigue el camino normal.
        Assert.False(Down(A));
        Down(Vk.LWin);
        Assert.False(Up(A));
    }

    [Fact]
    public void SystemShortcutsWithAltAndCtrl()
    {
        foreach (var vk in new[] { Vk.Tab, Vk.Escape, Vk.F4, Vk.Space })
        {
            Assert.True(Down(vk, alt: true));
            Assert.True(Up(vk));
            Assert.Equal(vk == Vk.Escape, Down(vk, ctrl: true));
            _policy.Reset();
            Assert.False(Down(vk));
        }
        Assert.False(Down(Vk.LAlt, alt: true));
        Assert.False(Down(A, ctrl: true));
        Assert.False(Down(0x7A));   // F11 sigue siendo la salida
    }

    [Fact]
    public void ResetForgetsAWindowsKeyWhoseReleaseWasLost()
    {
        Down(Vk.LWin);
        _policy.Reset();
        Assert.False(Down(A));
    }

    [Theory]
    [InlineData(WindowState.FullScreen, false, true)]
    [InlineData(WindowState.FullScreen, true, true)]
    [InlineData(WindowState.Maximized, true, true)]
    [InlineData(WindowState.Maximized, false, false)]
    [InlineData(WindowState.Normal, true, false)]
    public void OnlyWhenTheRemoteScreenFillsTheMonitor(WindowState state, bool own, bool expected)
    {
        Assert.Equal(expected, VncScreen.ShouldCapture(true, true, true, state, own));
        Assert.False(VncScreen.ShouldCapture(false, true, true, state, own));
        Assert.False(VncScreen.ShouldCapture(true, false, true, state, own));
        Assert.False(VncScreen.ShouldCapture(true, true, false, state, own));
    }

    [Fact]
    public void KeysToKeysyms()
    {
        Assert.Equal(0xFFEBu, KeyMap.Special(Vk.ToKey(Vk.LWin)!.Value));
        Assert.Equal(0xFF09u, KeyMap.Special(Vk.ToKey(Vk.Tab)!.Value));
        Assert.Equal(Key.F4, Vk.ToKey(Vk.F4));
        Assert.Null(Vk.ToKey(R));
        if (OperatingSystem.IsWindows()) Assert.Equal('r', KeyboardCapture.CharacterOf(R));
    }

    [Fact]
    public void HookInstallsAndStops()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Ventana inexistente: nunca quita una tecla de verdad durante la prueba.
        var capture = new KeyboardCapture(-1, _ => { }, () => { });
        Assert.True(capture.Installed);
        capture.Dispose();
    }
}
