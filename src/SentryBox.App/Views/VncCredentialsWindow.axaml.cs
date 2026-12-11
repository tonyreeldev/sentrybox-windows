using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

/// <summary>Pide la contraseña VNC (y el usuario si el servidor lo exige) antes de gastar un intento del servidor.</summary>
public partial class VncCredentialsWindow : Window
{
    private readonly bool _userRequired;

    public VncCredentialsWindow() => InitializeComponent();

    public VncCredentialsWindow(string serverName, bool userRequired, string initialUser, bool retry) : this()
    {
        _userRequired = userRequired;
        Detail.Text = retry ? $"La contraseña de «{serverName}» no fue aceptada. Escríbela de nuevo."
            : $"«{serverName}» pide contraseña para ver la pantalla.";
        if (retry) Detail.Foreground = (IBrush)this.FindResource("Error")!;
        UserBlock.IsVisible = userRequired;
        User.Text = initialUser;
        Opened += (_, _) => (userRequired && string.IsNullOrEmpty(initialUser) ? User : Secret).Focus();
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(Secret.Text) || (_userRequired && string.IsNullOrWhiteSpace(User.Text))) return;
        Close(new VncCredentialsAnswer(Secret.Text, _userRequired ? User.Text!.Trim() : null, Save.IsChecked == true));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
