using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// A border whose corners set out from the straight edge without a break: the bend grows from nothing instead of beginning at once.
/// Ground, line and shadow all take this one outline. Corners that make a half circle, and the classic window, keep the plain arc.
/// </summary>
public class SmoothBorder : Border
{
    /// <summary>How far along the edge such a corner begins, in radii.</summary>
    internal const double Reach = 1.52866;
    /// <summary>Set off by the picture that compares the two.</summary>
    internal static bool Allowed { get; set; } = true;
    private (Size Size, CornerRadius Corners, double Line) drawnFor;
    private Geometry? drawn;

    protected override void OnRender(DrawingContext dc)
    {
        var line = BorderThickness; var corners = CornerRadius; double least = Math.Min(ActualWidth, ActualHeight), most = Math.Max(Math.Max(corners.TopLeft, corners.TopRight), Math.Max(corners.BottomLeft, corners.BottomRight));
        bool even = line.Left == line.Top && line.Top == line.Right && line.Right == line.Bottom;
        if (!Allowed || !RuntimeFeatureSwitches.PanelLayout || !even || most <= 0 || least <= 0 || most >= least / 2 - .25) { base.OnRender(dc); return; }
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, thick = line.Left > 0 && BorderBrush is not (null or SolidColorBrush { Color.A: 0 }) /* an unseen line would take its width off the ground */ ? Math.Max(1, Math.Round(line.Left * scale)) / scale : 0; var asked = (RenderSize, corners, thick);
        if (drawn is null || drawnFor != asked) { drawn = Outline(new Rect(RenderSize), corners, thick / 2); drawnFor = asked; }
        Pen? pen = null; if (thick > 0 && BorderBrush is { } brush) { pen = new Pen(brush, thick); if (brush.IsFrozen) pen.Freeze(); }
        if (Background is not null || pen is not null) dc.DrawGeometry(Background, pen, drawn);
    }

    internal static Geometry Outline(Rect whole, CornerRadius corners, double inset = 0)
    {
        whole.Inflate(-inset, -inset); var shape = new StreamGeometry(); double room = Math.Min(whole.Width, whole.Height) / 2;
        using (var to = shape.Open())
        {
            bool begun = false;
            // Each corner seen from its own point: along the edge that comes in, along the edge that goes out.
            Corner(corners.TopRight, whole.TopRight, new Vector(-1, 0), new Vector(0, 1)); Corner(corners.BottomRight, whole.BottomRight, new Vector(0, -1), new Vector(-1, 0));
            Corner(corners.BottomLeft, whole.BottomLeft, new Vector(1, 0), new Vector(0, -1)); Corner(corners.TopLeft, whole.TopLeft, new Vector(0, 1), new Vector(1, 0));
            void Corner(double radius, Point tip, Vector back, Vector on)
            {
                double r = Math.Clamp(radius - inset, 0, room); void Reach(Point point) { if (begun) to.LineTo(point, true, false); else to.BeginFigure(point, true, true); begun = true; }
                if (r <= 0) { Reach(tip); return; }
                // Where the side is too short for the whole run-up, as much of it as there is room for.
                double soft = Math.Clamp((room / r - 1) / (SmoothBorder.Reach - 1), 0, 1); Point At(int index) { var (sx, sy) = Soft[index]; var (cx, cy) = Round[index]; double x = cx + (sx - cx) * soft, y = cy + (sy - cy) * soft; return tip + back * (x * r) + on * (y * r); }
                Reach(At(0)); to.BezierTo(At(1), At(2), At(3), true, true); to.BezierTo(At(4), At(5), At(6), true, true); to.BezierTo(At(7), At(8), At(9), true, true);
            }
        }
        shape.Freeze(); return shape;
    }

    // Three curves, in radii from the corner's tip: the soft corner, and the same pieces of a plain arc.
    private static readonly (double X, double Y)[] Soft = [(1.52866, 0), (1.08849, 0), (.86841, 0), (.63149, .07491), (.37282, .16906), (.16906, .37282), (.07491, .63149), (0, .86841), (0, 1.08849), (0, 1.52866)];
    private static readonly (double X, double Y)[] Round = Arc();
    private static (double, double)[] Arc()
    {
        double first = Math.Atan2(1 - .63149, 1 - .07491); double[] ends = [0, first, Math.PI / 2 - first, Math.PI / 2]; var points = new System.Collections.Generic.List<(double, double)> { (1, 0) };
        for (int part = 0; part < 3; part++)
        {
            double a = ends[part], b = ends[part + 1], k = 4d / 3 * Math.Tan((b - a) / 4);
            points.Add((1 - (Math.Sin(a) + k * Math.Cos(a)), 1 - (Math.Cos(a) - k * Math.Sin(a)))); points.Add((1 - (Math.Sin(b) - k * Math.Cos(b)), 1 - (Math.Cos(b) + k * Math.Sin(b)))); points.Add((1 - Math.Sin(b), 1 - Math.Cos(b)));
        }
        return points.ToArray();
    }
}
