using Avalonia.Controls;
using Avalonia.Interactivity;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

/// <summary>Bienvenida de la primera vez (como en la Mac): qué es SentryBox y qué conviene saber en Windows.</summary>
public partial class WelcomeWindow : Window
{
    public WelcomeWindow() => InitializeComponent();

    private void OnStart(object? sender, RoutedEventArgs e) => Close();

    private void OnKofi(object? sender, RoutedEventArgs e) => SettingsViewModel.Open(SettingsViewModel.KofiUrl);
}
