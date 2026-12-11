using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Views;

public partial class ImportWindow : Window
{
    public ImportWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await Vm.DetectSystems();
    }

    private ImportViewModel Vm => (ImportViewModel)DataContext!;

    private void OnImport(object? sender, RoutedEventArgs e)
    {
        if (Vm.TryImport()) Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private async void OnTabby(object? sender, RoutedEventArgs e)
    {
        if (ImportViewModel.TabbyConfig is not { } path) return;
        Vm.Load(path);
        await Vm.DetectSystems();
    }

    private async void OnChooseFile(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Elegir archivo SSH: config, Tabby, clave, .ppk o nota",
            AllowMultiple = false,
            SuggestedStartLocation = Directory.Exists(SshPaths.SshDir)
                ? await StorageProvider.TryGetFolderFromPathAsync(SshPaths.SshDir) : null,
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        Vm.Load(path);
        await Vm.DetectSystems();
    }
}
