using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SentryBox.App.ViewModels;
using SentryBox.Core;

namespace SentryBox.App.Views;

public partial class HomeView : UserControl
{
    /// <summary>Ancho de cada tarjeta de «En línea»: columnas de al menos 300 px que llenan el ancho.</summary>
    public static readonly StyledProperty<double> CardWidthProperty =
        AvaloniaProperty.Register<HomeView, double>(nameof(CardWidth), 316);

    public double CardWidth { get => GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }

    private const double MinCard = 300, Gap = 16;

    public HomeView()
    {
        InitializeComponent();
        FleetList.SizeChanged += (_, e) =>
        {
            var w = e.NewSize.Width;
            if (w <= 0) return;
            var columns = Math.Max(1, (int)((w + Gap) / (MinCard + Gap)));
            CardWidth = Math.Floor(w / columns);
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is HomeViewModel home) home.ScrollToAttention += () => Attention.BringIntoView();
        };
    }

    private MainWindow? Main => this.FindAncestorOfType<MainWindow>();
    private HomeViewModel? Home => DataContext as HomeViewModel;

    /// <summary>Los botones de la tarjeta no disparan el clic de la tarjeta.</summary>
    private static bool FromButton(RoutedEventArgs e) =>
        e.Source is Visual v && v.GetSelfAndVisualAncestors().TakeWhile(x => x is not Border { Classes: var c } || !c.Contains("fleetcard"))
            .Any(x => x is Button);

    private void OnCardTapped(object? sender, TappedEventArgs e)
    {
        if (FromButton(e)) return;
        if ((sender as Control)?.DataContext is FleetCardViewModel card) card.ShowCommand.Execute(null);
    }

    private void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FromButton(e)) return;
        if ((sender as Control)?.DataContext is FleetCardViewModel card) card.OpenCommand.Execute(null);
    }

    private void OnChipPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is IssueChipViewModel chip) chip.ShowCommand.Execute(null);
    }

    private void OnKpiAll(object? sender, PointerPressedEventArgs e) => Home?.ShowAllCommand.Execute(null);
    private void OnKpiAttention(object? sender, PointerPressedEventArgs e) => Home?.GoToAttentionCommand.Execute(null);

    private void OnSwitcher(object? sender, RoutedEventArgs e) => Main?.ShowSwitcher();
    private void OnNewTerminal(object? sender, RoutedEventArgs e) => Main?.NewTerminal();
    private void OnImport(object? sender, RoutedEventArgs e) => Main?.Import();
    private void OnNewLinux(object? sender, RoutedEventArgs e) => Main?.NewServer(NewServerKind.LinuxSsh);
    private void OnNewVnc(object? sender, RoutedEventArgs e) => Main?.NewServer(NewServerKind.WindowsVnc);
    private void OnNewRdp(object? sender, RoutedEventArgs e) => Main?.NewServer(NewServerKind.WindowsRdp);
    private void OnUpdateNow(object? sender, RoutedEventArgs e) => Main?.RestartToUpdate();
}
