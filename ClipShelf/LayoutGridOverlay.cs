using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Non-interactive alignment overlay for developer layout inspection.
/// Collapsed by default so normal launches incur zero render cost.
/// </summary>
public sealed class LayoutGridOverlay : FrameworkElement
{
    private static readonly Pen KeylinePen = CreatePen(Color.FromArgb(145, 232, 48, 86), 1.0, dashed: false);
    private static readonly Pen GutterFillPen = CreatePen(Color.FromArgb(120, 0, 158, 224), 1.0, dashed: true);
    private static readonly Brush KeylineBandBrush = CreateBrush(Color.FromArgb(20, 232, 48, 86));
    private static readonly Pen MinorGridPen = CreatePen(Color.FromArgb(24, 0, 145, 234), 1.0, dashed: false);
    private static readonly Pen MajorGridPen = CreatePen(Color.FromArgb(56, 0, 145, 234), 1.0, dashed: false);
    private static readonly Brush LabelBgBrush = CreateBrush(Color.FromArgb(200, 24, 26, 32));
    private static readonly Brush LabelFgBrush = CreateBrush(Color.FromArgb(245, 255, 255, 255));
    private static readonly Typeface LabelTypeface = new("Consolas");

    private bool showKeylines;
    private bool showGrid4px;

    public LayoutGridOverlay()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        SnapsToDevicePixels = true;
    }

    public bool ShowKeylines
    {
        get => showKeylines;
        set
        {
            if (showKeylines == value) return;
            showKeylines = value;
            SyncVisibility();
        }
    }

    public bool ShowGrid4px
    {
        get => showGrid4px;
        set
        {
            if (showGrid4px == value) return;
            showGrid4px = value;
            SyncVisibility();
        }
    }

    public void Refresh()
    {
        if (Visibility == Visibility.Visible) InvalidateVisual();
    }

    private void SyncVisibility()
    {
        Visibility = (showKeylines || showGrid4px) ? Visibility.Visible : Visibility.Collapsed;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        if (showGrid4px)
        {
            for (double x = 4; x < w; x += 4)
            {
                bool major = ((int)Math.Round(x)) % 16 == 0;
                double px = x + 0.5;
                dc.DrawLine(major ? MajorGridPen : MinorGridPen, new Point(px, 0), new Point(px, h));
            }
            for (double y = 4; y < h; y += 4)
            {
                bool major = ((int)Math.Round(y)) % 16 == 0;
                double py = y + 0.5;
                dc.DrawLine(major ? MajorGridPen : MinorGridPen, new Point(0, py), new Point(w, py));
            }
        }

        if (showKeylines)
        {
            const double outerMargin = 16.0;
            const double scrollbarGutterRight = 16.0;
            // Outer 16px margin bands (left & right).
            dc.DrawRectangle(KeylineBandBrush, null, new Rect(0, 0, outerMargin, h));
            dc.DrawRectangle(KeylineBandBrush, null, new Rect(Math.Max(0, w - outerMargin), 0, outerMargin, h));

            // 16px left/right keylines.
            dc.DrawLine(KeylinePen, new Point(outerMargin + 0.5, 0), new Point(outerMargin + 0.5, h));
            double rightKeyline = Math.Max(0, w - scrollbarGutterRight) + 0.5;
            dc.DrawLine(KeylinePen, new Point(rightKeyline, 0), new Point(rightKeyline, h));

            // Inner card content left keyline (16px outer + 12px row padding = 28px).
            double contentLeft = outerMargin + 12.0 + 0.5;
            dc.DrawLine(GutterFillPen, new Point(contentLeft, 0), new Point(contentLeft, h));

            // If active layout profile caps Settings content MaxWidth and the window is wider, show centered column guides.
            if (Application.Current?.TryFindResource("SettingsContentMaxWidth") is double maxW
                && double.IsFinite(maxW) && w > maxW + outerMargin * 2)
            {
                double colLeft = Math.Floor((w - maxW) / 2.0) + 0.5;
                double colRight = Math.Floor((w + maxW) / 2.0) + 0.5;
                dc.DrawLine(GutterFillPen, new Point(colLeft, 0), new Point(colLeft, h));
                dc.DrawLine(GutterFillPen, new Point(colRight, 0), new Point(colRight, h));
            }

            // Compact badge at top-left showing active layout profile & grid status.
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            string caption = $" {RuntimeFeatureSwitches.LayoutProfile} · 16px keylines" + (showGrid4px ? " + 4px grid " : " ");
            var text = new FormattedText(caption, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                LabelTypeface, 10.5, LabelFgBrush, dpi);
            var badgeRect = new Rect(outerMargin + 4, h - text.Height - 10, text.Width + 6, text.Height + 4);
            dc.DrawRoundedRectangle(LabelBgBrush, null, badgeRect, 4, 4);
            dc.DrawText(text, new Point(badgeRect.X + 3, badgeRect.Y + 2));
        }
    }

    private static Pen CreatePen(Color color, double thickness, bool dashed)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        if (dashed) pen.DashStyle = DashStyles.Dash;
        pen.Freeze();
        return pen;
    }

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
