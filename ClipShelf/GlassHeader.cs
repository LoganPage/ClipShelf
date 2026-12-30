using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ClipShelf;

/// <summary>
/// The glass the header lies on. Records scrolled under it stay visible, blurred through a tint of the window's
/// ground; a hairline marks where it ends, and comes and goes with what lies below. It covers the sharp list with the
/// ground instead of masking it: a mask would soften the text of every row.
/// </summary>
internal sealed class GlassHeader : Grid
{
    private readonly FrameworkElement surface;
    private readonly VisualBrush records;
    private readonly Rectangle image;
    private readonly BlurEffect blur = new() { RenderingBias = RenderingBias.Performance };
    private readonly Border ground = new(), tint = new(), line = new() { VerticalAlignment = VerticalAlignment.Bottom, SnapsToDevicePixels = true };
    internal Border Line => line;
    private double top, bottom, lead;

    /// <param name="source">The list; it stays whole for the blurred copy.</param>
    /// <param name="surface">Its parent, whose width the glass covers.</param>
    internal GlassHeader(FrameworkElement source, FrameworkElement surface)
    {
        this.surface = surface;
        IsHitTestVisible = false; ClipToBounds = true; VerticalAlignment = VerticalAlignment.Top; Visibility = Visibility.Collapsed;
        records = new VisualBrush(source) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false };
        image = new Rectangle { Fill = records, Effect = blur };
        Children.Add(ground); Children.Add(image); Children.Add(tint); Children.Add(line); line.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        surface.SizeChanged += (_, _) => Update();
    }

    /// <param name="before">How far the list stands in from the window's edge; the header reaches over it, as it does on the other side.</param>
    internal void SetInsets(double topInset, double bottomInset, double before = 0) { top = topInset; bottom = bottomInset; lead = before; Margin = new Thickness(-before, 0, 0, 0); Update(); }

    internal void SetLook(string groundKey, double radius, double strength)
    {
        ground.SetResourceReference(Border.BackgroundProperty, groundKey); tint.SetResourceReference(Border.BackgroundProperty, groundKey); tint.Opacity = strength; blur.Radius = radius;
        Update();
    }

    /// <summary>Arrives with the first pixels of scrolling; at the top nothing lies under the header and nothing is drawn.</summary>
    internal void SetOffset(double offset)
    {
        Opacity = Math.Clamp(offset / 6, 0, 1);
        Visibility = offset > .5 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Update()
    {
        double width = surface.ActualWidth, height = surface.ActualHeight;
        if (width <= 0 || height <= top + bottom || top <= 0) return;
        Height = top; line.Height = 1 / VisualTreeHelper.GetDpi(this).DpiScaleY; // One pixel of the screen.
        double pad = blur.Radius; // The blur reaches no further; more would only be drawn to be thrown away.
        image.Margin = new Thickness(-pad); records.Viewbox = new Rect(-pad - lead, -pad, width + lead + 2 * pad, Height + 2 * pad);
    }
}
