using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

public partial class VncTabView : UserControl
{
    private VncTabViewModel? _vm;

    /// <summary>Esta vista vive en la ventana propia (no en la pestaña de la ventana principal).</summary>
    public bool InOwnWindow
    {
        get => _inOwnWindow;
        set { _inOwnWindow = value; ApplyDetached(); }
    }

    private bool _inOwnWindow;

    public VncTabView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as VncTabViewModel);
        PropertyChanged += (_, e) =>
        {
            // Al volver a la pestaña, el foco va a la pantalla remota (y con él, el portapapeles).
            if (e.Property == IsVisibleProperty && IsVisible) Avalonia.Threading.Dispatcher.UIThread.Post(() => Screen.Focus());
            // Cambiar o cerrar la pestaña sale de pantalla completa.
            if (e.Property == IsVisibleProperty && !IsVisible && TopLevel.GetTopLevel(this) is IImmersiveHost { Immersive: true } w)
                w.SetImmersive(false);
        };
        AddHandler(KeyDownEvent, OnF11, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerNearTop, RoutingStrategies.Tunnel);
        _hideExit.Tick += (_, _) =>
        {
            _hideExit.Stop();
            if (_immersive && !ExitFull.IsPointerOver) ExitFull.IsVisible = false;
            else if (_immersive) HideExitSoon();
        };
        DetachedFromVisualTree += (_, e) =>
        {
            if (e.RootVisual is not IImmersiveHost w) return;
            if (_hooked) { w.ImmersiveChanged -= ApplyImmersive; _hooked = false; }
            if (w.Immersive) w.SetImmersive(false);
        };
    }

    private void Attach(VncTabViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (vm is null) return;
        vm.PropertyChanged += OnVmChanged;
        ApplyScale();
        ApplyDetached();
    }

    /// <summary>
    /// La pantalla remota se muestra en un solo sitio: la pestaña si está acoplada, la ventana propia si no.
    /// La que no la muestra suelta la pantalla (sin eventos ni teclado).
    /// </summary>
    private void ApplyDetached()
    {
        var holds = _vm is not null && _inOwnWindow == _vm.Detached;
        Screen.Holds = holds;
        DetachedNote.IsVisible = !_inOwnWindow && _vm?.Detached == true;
        PopOutButton.IsVisible = !_inOwnWindow && _vm?.Detached != true;
        BringBackButton.IsVisible = _inOwnWindow;
        if (holds && IsVisible) Avalonia.Threading.Dispatcher.UIThread.Post(() => Screen.Focus());
    }

    private void OnPopOut(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (TopLevel.GetTopLevel(this) is IImmersiveHost { Immersive: true } host) host.SetImmersive(false);
        VncWindow.Show(_vm, TopLevel.GetTopLevel(this) as Window);
    }

    private void OnShowWindow(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null) VncWindow.Show(_vm, TopLevel.GetTopLevel(this) as Window);
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VncTabViewModel.Scale)) ApplyScale();
        if (e.PropertyName == nameof(VncTabViewModel.State) && _vm?.IsLive == true) Screen.Focus();
        if (e.PropertyName == nameof(VncTabViewModel.Detached)) ApplyDetached();
    }

    /// <summary>«Ajustar» ocupa todo sin barras; «1:1» usa el tamaño real con barras de desplazamiento.</summary>
    private void ApplyScale()
    {
        var fit = _vm?.FitToWindow != false;
        Scroller.HorizontalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Scroller.VerticalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Screen.InvalidateMeasure();
    }

    private async void OnTypeClipboard(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } cb || _vm is null) return;
        if (await cb.TryGetTextAsync() is { Length: > 0 } text) _vm.TypeText(text);
        Screen.Focus();
    }

    private void OnF11(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F11) return;
        e.Handled = true;
        OnFullScreen(sender, e);
    }

    /// <summary>Pantalla completa: la pantalla remota ocupa todo el monitor (sin pestañas, lista ni marco).</summary>
    private void OnFullScreen(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not IImmersiveHost w) return;
        if (!_hooked) { w.ImmersiveChanged += ApplyImmersive; _hooked = true; }
        w.SetImmersive(!w.Immersive);
        Screen.Focus();
    }

    private bool _hooked;
    private bool _immersive;
    private readonly Avalonia.Threading.DispatcherTimer _hideExit = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>El botón «Salir» se esconde para no tapar la pantalla y vuelve al acercar el ratón al borde superior.</summary>
    private void HideExitSoon()
    {
        _hideExit.Stop();
        _hideExit.Start();
    }

    private void OnPointerNearTop(object? sender, PointerEventArgs e)
    {
        if (!_immersive) return;
        var y = e.GetPosition(this).Y;
        if (y < 12 && !ExitFull.IsVisible) { ExitFull.IsVisible = true; HideExitSoon(); }
        else if (ExitFull.IsVisible && y < 60) HideExitSoon();
    }

    private void ApplyImmersive(bool on)
    {
        // Solo la pestaña visible cambia de aspecto; las demás quedan como estaban.
        var mine = on && IsVisible;
        _immersive = mine;
        Header.IsVisible = !mine;
        Footer.IsVisible = !mine;
        ExitFull.IsVisible = mine;
        if (mine) HideExitSoon();
        Frame.Margin = mine ? new Thickness(0) : new Thickness(16);
        Frame.Padding = mine ? new Thickness(0) : new Thickness(12, 10);
        Frame.BorderThickness = mine ? new Thickness(0) : new Thickness(1);
        Frame.CornerRadius = mine ? new CornerRadius(0) : new CornerRadius(8);
    }
}
