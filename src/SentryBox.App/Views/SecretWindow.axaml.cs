using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SentryBox.Core;

namespace SentryBox.App.Views;

/// <summary>Pide una contraseña o la frase de una clave. Lo escrito solo vuelve a quien lo pidió.</summary>
public partial class SecretWindow : Window
{
    public SecretWindow() => InitializeComponent();

    public SecretWindow(SecretRequest request) : this()
    {
        Title = request.Purpose == SecretPurpose.Password ? "Contraseña" : "Frase de la clave";
        Heading.Text = request.Title;
        Detail.Text = request.Message;
        if (request.Retry) Detail.Foreground = (IBrush)this.FindResource("Error")!;
        Save.IsVisible = request.CanSave;
        Save.IsChecked = request.CanSave;
        Opened += (_, _) => Secret.Focus();
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(Secret.Text)) return;
        Close(new SecretAnswer(Secret.Text, Save.IsChecked == true));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
