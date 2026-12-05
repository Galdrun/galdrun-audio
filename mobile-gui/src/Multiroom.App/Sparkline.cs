using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Multiroom.App;

// A measure over time as a line (the web interface's spark): its values spread across the width, scaled between their
// lowest and highest; a dashed zero line where they cross it. Drawn anew only when its values change.
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> PointsProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Points));
    public IReadOnlyList<double>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public static readonly StyledProperty<bool> IsOffProperty = AvaloniaProperty.Register<Sparkline, bool>(nameof(IsOff));
    public bool IsOff { get => GetValue(IsOffProperty); set => SetValue(IsOffProperty, value); }
    static Sparkline() => AffectsRender<Sparkline>(PointsProperty, IsOffProperty);

    private static readonly IPen Line = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#CBEC97")), 2, lineJoin: PenLineJoin.Round);
    private static readonly IPen Dimmed = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#5A6462")), 2, lineJoin: PenLineJoin.Round);
    private static readonly IPen Zero = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#3A4446")), 1, new ImmutableDashStyle([4, 4], 0));

    public override void Render(DrawingContext context)
    {
        if (Points is not { Count: >= 2 } points) return;
        double min = points.Min(), max = points.Max();
        if (min == max) { min -= 1; max += 1; }
        var width = Bounds.Width; var height = Bounds.Height;
        double X(int i) => i * width / (points.Count - 1);
        double Y(double v) => 2 + (max - v) / (max - min) * (height - 4);
        if (min < 0 && max > 0) context.DrawLine(Zero, new Point(0, Y(0)), new Point(width, Y(0)));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(X(0), Y(points[0])), false);
            for (var i = 1; i < points.Count; i++) g.LineTo(new Point(X(i), Y(points[i])));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, IsOff ? Dimmed : Line, geometry);
    }
}
