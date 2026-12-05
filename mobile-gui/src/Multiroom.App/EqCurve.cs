using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Multiroom.App;

// An equalizer's response, 20 Hz to 20 kHz on a log scale (Points evenly spaced on it), ±Range dB over the height: the
// zero line, the curve and a soft fill between them (the web interface's Basic fill).
public sealed class EqCurve : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> PointsProperty =
        AvaloniaProperty.Register<EqCurve, IReadOnlyList<double>?>(nameof(Points));
    public IReadOnlyList<double>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public static readonly StyledProperty<double> RangeProperty = AvaloniaProperty.Register<EqCurve, double>(nameof(Range), 12);
    public double Range { get => GetValue(RangeProperty); set => SetValue(RangeProperty, value); }
    static EqCurve() => AffectsRender<EqCurve>(PointsProperty, RangeProperty);

    private static readonly IPen Line = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#CBEC97")), 2, lineJoin: PenLineJoin.Round);
    private static readonly IPen Zero = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#3A4446")), 1, new ImmutableDashStyle([4, 4], 0));
    private static readonly IBrush Fill = new ImmutableSolidColorBrush(Color.Parse("#CBEC97"), 0.14);

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width; var height = Bounds.Height;
        double Y(double db) => height / 2 - Math.Clamp(db, -Range, Range) / Range * (height / 2 - 2);
        context.DrawLine(Zero, new Point(0, Y(0)), new Point(width, Y(0)));
        if (Points is not { Count: >= 2 } points) return;
        double X(int i) => i * width / (points.Count - 1);
        var area = new StreamGeometry(); var line = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(0, Y(0)), true);
            for (var i = 0; i < points.Count; i++) g.LineTo(new Point(X(i), Y(points[i])));
            g.LineTo(new Point(width, Y(0)));
            g.EndFigure(true);
        }
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(0, Y(points[0])), false);
            for (var i = 1; i < points.Count; i++) g.LineTo(new Point(X(i), Y(points[i])));
            g.EndFigure(false);
        }
        context.DrawGeometry(Fill, null, area);
        context.DrawGeometry(null, Line, line);
    }
}
