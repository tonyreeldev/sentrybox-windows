using Avalonia.Data.Converters;
using SentryBox.Core;

namespace SentryBox.App.ViewModels;

/// <summary>Textos en español para las listas desplegables.</summary>
public static class Labels
{
    public static readonly IValueConverter Status =
        new FuncValueConverter<StatusFilter, string>(f => f == StatusFilter.All ? "Todos los estados" : f.Label());

    // Botón de filtros: naranja (Primary) cuando hay un filtro puesto; si no, los colores de siempre.
    private static readonly Avalonia.Media.IBrush PrimaryBrush = Avalonia.Media.Brush.Parse("#FB923C");
    private static readonly Avalonia.Media.IBrush OutlineVariantBrush = Avalonia.Media.Brush.Parse("#2E3342");
    private static readonly Avalonia.Media.IBrush MutedBrush = Avalonia.Media.Brush.Parse("#A1A7B8");

    public static readonly IValueConverter ActiveBorder =
        new FuncValueConverter<bool, Avalonia.Media.IBrush>(on => on ? PrimaryBrush : OutlineVariantBrush);

    public static readonly IValueConverter ActiveForeground =
        new FuncValueConverter<bool, Avalonia.Media.IBrush>(on => on ? PrimaryBrush : MutedBrush);

    public static readonly IValueConverter Os =
        new FuncValueConverter<ServerOS, string>(o => o == ServerOS.Windows ? "Windows" : "Linux");

    public static readonly IValueConverter Auth = new FuncValueConverter<SshAuthKind, string>(a => a switch
    {
        SshAuthKind.Key => "Clave privada",
        SshAuthKind.Agent => "Agente SSH",
        _ => "Contraseña",
    });

    public static readonly IValueConverter Size = new FuncValueConverter<RdpSize, string>(s => s switch
    {
        RdpSize.Hd1080 => "1920 × 1080",
        RdpSize.Hd900 => "1600 × 900",
        RdpSize.Wxga => "1280 × 800",
        _ => "Predeterminado",
    });
}
