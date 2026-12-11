using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control)) SearchBox.Focus();
        };
    }

    private MainViewModel Vm => (MainViewModel)DataContext!;

    private void OnNewLinux(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.LinuxSsh));
    private void OnNewVnc(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.WindowsVnc));
    private void OnNewRdp(object? sender, RoutedEventArgs e) => _ = ShowForm(Vm.CreateForm(NewServerKind.WindowsRdp));

    private void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (Vm.CreateEditForm() is { } form) _ = ShowForm(form);
    }

    private Task ShowForm(ServerFormViewModel form) =>
        new ServerFormWindow { DataContext = form }.ShowDialog(this);
}
