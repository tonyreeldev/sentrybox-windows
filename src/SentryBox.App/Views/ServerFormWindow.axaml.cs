using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SentryBox.App.ViewModels;

namespace SentryBox.App.Views;

public partial class ServerFormWindow : Window
{
    public ServerFormWindow() => InitializeComponent();

    private ServerFormViewModel Vm => (ServerFormViewModel)DataContext!;

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Vm.TrySave()) Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private async void OnChooseKey(object? sender, RoutedEventArgs e)
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Elegir clave privada",
            AllowMultiple = false,
            SuggestedStartLocation = Directory.Exists(sshDir) ? await StorageProvider.TryGetFolderFromPathAsync(sshDir) : null,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Vm.KeyChosen(path);
    }

    private async void OnLoadFile(object? sender, RoutedEventArgs e)
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Cargar datos desde un archivo SSH: config, Tabby, clave, .ppk o nota",
            AllowMultiple = false,
            SuggestedStartLocation = Directory.Exists(sshDir) ? await StorageProvider.TryGetFolderFromPathAsync(sshDir) : null,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Vm.LoadFromFile(path);
    }
}
