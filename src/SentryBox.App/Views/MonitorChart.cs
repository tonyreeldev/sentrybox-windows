using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SentryBox.App.Views;

/// <summary>
/// Área de 0–100 % (CPU o RAM) con línea y degradado, como las gráficas de la Mac. Sin ejes: el valor va al lado.
/// Con <see cref="ShowGrid"/> dibuja las líneas de 0, 50 y 100 %.
/// </summary>
public sealed class MonitorChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<MonitorChart, IReadOnlyList<double>?>(nameof(Values));
    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<MonitorChart, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<MonitorChart, bool>(nameof(ShowGrid));

    static MonitorChart() => AffectsRender<MonitorChart>(ValuesProperty, StrokeProperty, ShowGridProperty);

    public IReadOnlyList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#2E3342")), 1);

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 2 || size.Height <= 2) return;
        var color = (Stroke as ISolidColorBrush)?.Color ?? Colors.Gray;
        if (ShowGrid)
            foreach (var f in new[] { 0.0, 0.5, 1.0 })
            {
                var y = Math.Round(size.Height * f) + 0.5;
                context.DrawLine(GridPen, new Point(0, y), new Point(size.Width, y));
            }
        else
        {
            var box = new Rect(size);
            context.DrawRectangle(new SolidColorBrush(color, 0.1), new Pen(new SolidColorBrush(color, 0.28), 1), box.Deflate(0.5), 4, 4);
        }

        var values = Values;
        if (values is not { Count: >= 2 }) return;
        var step = size.Width / (values.Count - 1);
        var pts = values.Select((v, i) => new Point(i * step, size.Height * (1 - Math.Clamp(v, 0, 100) / 100))).ToList();

        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(pts[0].X, size.Height), true);
            foreach (var p in pts) g.LineTo(p);
            g.LineTo(new Point(pts[^1].X, size.Height));
            g.EndFigure(true);
        }
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(ShowGrid ? (byte)100 : (byte)140, color.R, color.G, color.B), 0),
                              new GradientStop(Color.FromArgb(8, color.R, color.G, color.B), 1) },
        };
        context.DrawGeometry(fill, null, area);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(pts[0], false);
            foreach (var p in pts.Skip(1)) g.LineTo(p);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(color), ShowGrid ? 1.5 : 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
    }
}
