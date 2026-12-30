using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ClipShelf;

/// <summary>
/// The header's glass for something that floats: whatever lies under its place shows through, blurred and tinted.
/// It keeps to that place while its owner moves or what is below scrolls. It takes no room of its own.
/// </summary>
internal sealed class GlassPane : Grid
{
    private readonly VisualBrush below = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false };
    private readonly BlurEffect blur = new() { RenderingBias = RenderingBias.Performance };
    private readonly Border ground = new(), tint = new();
    private readonly Rectangle image;
    private readonly Func<FrameworkElement> source;
    private readonly RectangleGeometry shape = new();
    private double corner;
    private (Size Size, double Corner) cutFor;
    private bool watching;

    /// <param name="source">What lies below just now.</param>
    /// <param name="shift">The movement of the owner, which causes no layout.</param>
    internal GlassPane(Func<FrameworkElement> source, Transform shift)
    {
        this.source = source; IsHitTestVisible = false; Clip = shape;
        image = new Rectangle { Fill = below, Effect = blur };
        Children.Add(ground); Children.Add(image); Children.Add(tint);
        shift.Changed += (_, _) => { if (watching) Follow(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible == watching) return;
            watching = IsVisible;
            if (watching) { LayoutUpdated += Laid; Follow(); } else { LayoutUpdated -= Laid; below.Visual = null; }
        };
    }

    internal double BlurRadius => blur.Radius;
    internal double Strength => tint.Opacity;
    internal Rect Seen => below.Viewbox;
    internal Visual? Below => below.Visual;

    internal void SetLook(string groundKey, double radius, double strength, double corner)
    {
        this.corner = corner;
        ground.SetResourceReference(Border.BackgroundProperty, groundKey); tint.SetResourceReference(Border.BackgroundProperty, groundKey);
        tint.Opacity = strength; blur.Radius = radius; image.Margin = new Thickness(-radius); shape.RadiusX = shape.RadiusY = corner;
        if (watching) Follow();
    }

    private void Laid(object? sender, EventArgs e) => Follow();

    private void Follow()
    {
        var part = source();
        if (ActualWidth <= 0 || ActualHeight <= 0 || !part.IsVisible || PresentationSource.FromVisual(this) is null || PresentationSource.FromVisual(part) is null) return;
        if (!ReferenceEquals(below.Visual, part)) below.Visual = part;
        double pad = blur.Radius; // A menu lies in a window of its own.
        Rect place = part.FindCommonVisualAncestor(this) is not null ? TransformToVisual(part).TransformBounds(new Rect(RenderSize)) : new Rect(part.PointFromScreen(PointToScreen(new Point())), part.PointFromScreen(PointToScreen(new Point(ActualWidth, ActualHeight)))); place.Inflate(pad, pad);
        if (below.Viewbox != place) below.Viewbox = place;
        var whole = new Rect(RenderSize); if (shape.Rect != whole) shape.Rect = whole;
        // The outline of the surface it lies in.
        if (corner <= 0 || corner >= Math.Min(whole.Width, whole.Height) / 2 - .25) { if (Clip != shape) Clip = shape; cutFor = default; }
        else if (cutFor != (whole.Size, corner)) { Clip = SmoothBorder.Outline(whole, new CornerRadius(corner)); cutFor = (whole.Size, corner); }
    }
}
