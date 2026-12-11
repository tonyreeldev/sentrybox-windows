using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

public partial class QuickSwitcherWindow : Window
{
    public QuickSwitcherWindow()
    {
        InitializeComponent();
        // Las flechas, Intro y Esc se atrapan antes que el cuadro de texto y la lista.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => QueryBox.Focus();
    }

    private QuickSwitcherViewModel? Vm => DataContext as QuickSwitcherViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.Done += (_, _) => Close();
            vm.PropertyChanged += (_, p) =>
            {
                if (p.PropertyName == nameof(QuickSwitcherViewModel.Current) && vm.Current is { } c) Results.ScrollIntoView(c);
            };
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Down: vm.Move(1); break;
            case Key.Up: vm.Move(-1); break;
            case Key.Enter: vm.Go(connect: e.KeyModifiers.HasFlag(KeyModifiers.Control)); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ServerItemViewModel item) Vm?.Go(connect: false, item);
    }
}
