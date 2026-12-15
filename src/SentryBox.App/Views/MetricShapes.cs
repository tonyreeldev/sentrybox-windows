using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SentryBox.App.Views;

/// <summary>Barra vertical de 0–100 % (RAM en las tarjetas de Inicio), como VerticalBar de la Mac.</summary>
public sealed class MetricBar : Control
{
    public static readonly StyledProperty<double?> PercentProperty = AvaloniaProperty.Register<MetricBar, double?>(nameof(Percent));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<MetricBar, IBrush?>(nameof(Fill));

    static MetricBar() => AffectsRender<MetricBar>(PercentProperty, FillProperty);

    public double? Percent { get => GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var color = (Fill as ISolidColorBrush)?.Color ?? Colors.Gray;
        var radius = Math.Min(3, size.Width / 2);
        context.DrawRectangle(new SolidColorBrush(color, 0.18), null, new Rect(size), radius, radius);
        if (Percent is not { } p) return;
        var h = size.Height * Math.Clamp(p, 0, 100) / 100;
        if (h > 0) context.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, size.Height - h, size.Width, h), radius, radius);
    }
}

/// <summary>Anillo de 0–100 % (disco más lleno en las tarjetas de Inicio), como Ring de la Mac.</summary>
public sealed class MetricRing : Control
{
    public static readonly StyledProperty<double?> PercentProperty = AvaloniaProperty.Register<MetricRing, double?>(nameof(Percent));
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<MetricRing, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<MetricRing, double>(nameof(Thickness), 4);

    static MetricRing() => AffectsRender<MetricRing>(PercentProperty, StrokeProperty, ThicknessProperty);

    public double? Percent { get => GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= Thickness * 2) return;
        var color = (Stroke as ISolidColorBrush)?.Color ?? Colors.Gray;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var r = (size - Thickness) / 2;
        context.DrawEllipse(null, new Pen(new SolidColorBrush(color, 0.18), Thickness), center, r, r);
        if (Percent is not { } p || p <= 0) return;
        var fraction = Math.Clamp(p, 0, 100) / 100;
        var pen = new Pen(new SolidColorBrush(color), Thickness, lineCap: PenLineCap.Round);
        if (fraction >= 0.999) { context.DrawEllipse(null, pen, center, r, r); return; }
        var start = -Math.PI / 2;
        var end = start + fraction * 2 * Math.PI;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(center.X + r * Math.Cos(start), center.Y + r * Math.Sin(start)), false);
            g.ArcTo(new Point(center.X + r * Math.Cos(end), center.Y + r * Math.Sin(end)), new Size(r, r), 0,
                fraction > 0.5, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
