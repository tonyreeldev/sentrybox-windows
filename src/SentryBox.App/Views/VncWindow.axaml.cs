using Avalonia.Controls;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

/// <summary>
/// Ventana propia de una pestaña VNC (como «Abrir en ventana propia» de la Mac): la misma sesión, sin reconectar.
/// La pestaña queda como marcador; al cerrar la ventana la pantalla vuelve a la pestaña, y al cerrar la pestaña se cierra.
/// </summary>
public partial class VncWindow : Window, IImmersiveHost
{
    private static readonly Dictionary<VncTabViewModel, VncWindow> Open = [];

    private readonly VncTabViewModel? _vm;
    private WindowState _before = WindowState.Normal;

    public VncWindow() => InitializeComponent();

    private VncWindow(VncTabViewModel vm) : this()
    {
        _vm = vm;
        DataContext = vm;
        vm.PropertyChanged += OnVmChanged;
        Closed += (_, _) =>
        {
            vm.PropertyChanged -= OnVmChanged;
            Open.Remove(vm);
            vm.Detached = false;
        };
    }

    /// <summary>Muestra (o trae al frente) la ventana de esa pestaña.</summary>
    public static void Show(VncTabViewModel vm, Window? near)
    {
        if (Open.TryGetValue(vm, out var existing)) { existing.Activate(); return; }
        var w = new VncWindow(vm);
        if (near is not null)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new Avalonia.PixelPoint(near.Position.X + 60, near.Position.Y + 60);
        }
        Open[vm] = w;
        vm.Detached = true;
        w.Show();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // «Traer aquí» o la pestaña se cerró: la ventana se va.
        if (e.PropertyName == nameof(VncTabViewModel.Detached) && _vm?.Detached == false) Close();
    }

    public bool Immersive { get; private set; }
    public event Action<bool>? ImmersiveChanged;

    public void SetImmersive(bool on)
    {
        if (on == Immersive) return;
        Immersive = on;
        if (on)
        {
            _before = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
        }
        else WindowState = _before;
        ImmersiveChanged?.Invoke(on);
    }
}

/// <summary>Una ventana que puede poner la pantalla remota a pantalla completa (la principal o la de VNC).</summary>
public interface IImmersiveHost
{
    bool Immersive { get; }
    void SetImmersive(bool on);
    event Action<bool>? ImmersiveChanged;
}
