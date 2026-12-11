using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SentryBox.Core;

namespace SentryBox.App.Views;

/// <summary>Primera conexión (huella nueva) o clave cambiada, con los mismos textos que en la versión de Mac.</summary>
public partial class HostKeyWindow : Window
{
    public HostKeyWindow() => InitializeComponent();

    public HostKeyWindow(Server server, string host, int port, HostKeyStatus status) : this()
    {
        var target = $"{server.Name} ({host}:{port})";
        switch (status)
        {
            case HostKeyStatus.Changed changed:
                Title = "La clave del servidor ha cambiado";
                Heading.Text = "La clave del servidor ha cambiado";
                Heading.Foreground = (IBrush)this.FindResource("Error")!;
                Subtitle.Text = $"{target} presentó una huella distinta a la guardada en known_hosts.";
                Explanation.Text = "Esto ocurre si el servidor fue reinstalado o si alguien está interceptando la conexión. " +
                                   "Verifica la huella con el administrador antes de continuar.";
                ExpectedBlock.IsVisible = true;
                Expected.Text = $"{changed.Expected.Fingerprint}  ({changed.Expected.Label})";
                ReceivedLabel.Text = $"HUELLA RECIBIDA AHORA ({changed.Received.Label})";
                Received.Text = changed.Received.Fingerprint;
                Received.Foreground = (IBrush)this.FindResource("Error")!;
                Note.Text = "Conexión detenida por seguridad";
                CancelButton.Content = "Cancelar conexión";
                AcceptButton.Content = "Actualizar clave y conectar";
                AcceptButton.Classes.Remove("primary");
                break;
            case HostKeyStatus.Unknown unknown:
                Title = "Primera conexión a este servidor";
                Heading.Text = "Primera conexión a este servidor";
                Subtitle.Text = $"{target} todavía no está en known_hosts.";
                Explanation.Text = "Compara la huella con la del servidor antes de confiar en ella. Se guardará en ~/.ssh/known_hosts.";
                ReceivedLabel.Text = $"HUELLA RECIBIDA ({unknown.Received.Label})";
                Received.Text = unknown.Received.Fingerprint;
                CancelButton.Content = "Cancelar";
                AcceptButton.Content = "Confiar y guardar clave";
                break;
        }
    }

    /// <summary>Huella de un servidor RealVNC (RA2): primera conexión o clave cambiada.</summary>
    public HostKeyWindow(string serverName, string address, string display, bool changed) : this()
    {
        Title = changed ? "La clave del servidor cambió" : "Primera conexión a este servidor";
        Heading.Text = changed ? "La clave del servidor cambió" : $"Primera conexión con {serverName}";
        Subtitle.Text = $"{serverName} ({address}) · VNC";
        Explanation.Text = changed
            ? "La clave del servidor cambió. Si no reinstalaste el servidor, podría ser un ataque. Verifica la huella con quien lo administra antes de continuar."
            : "Compara la firma con la que muestra RealVNC Server (Información del servidor) antes de confiar en ella. Se guardará para las próximas conexiones.";
        ReceivedLabel.Text = "FIRMA (COMO LA MUESTRA REALVNC)";
        Received.Text = display;
        if (changed)
        {
            Heading.Foreground = (IBrush)this.FindResource("Error")!;
            Received.Foreground = (IBrush)this.FindResource("Error")!;
            AcceptButton.Classes.Remove("primary");
            AcceptButton.Classes.Add("danger");
        }
        CancelButton.Content = "Cancelar";
        AcceptButton.Content = changed ? "Reemplazar la huella y conectar" : "Confiar y conectar";
    }

    private void OnAccept(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
