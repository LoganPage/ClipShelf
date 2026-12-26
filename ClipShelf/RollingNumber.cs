using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>A number inside a line of text. When it changes, only the digits that differ roll: up for more, down for fewer.</summary>
internal sealed class RollingNumber : FrameworkElement
{
    private string from = "", to = "";
    private double progress = 1;
    private bool more = true;

    private bool settled;
    /// <summary>As wide as when it has come to rest, while what holds it finds out how large it will be.</summary>
    internal bool Settled { set { settled = value; InvalidateMeasure(); } }
    internal int Value { get; private set; } = -1;

    internal void Set(int value, bool roll)
    {
        if (value == Value) return;
        more = value > Value; from = Value < 0 ? "" : to; to = value.ToString(CultureInfo.InvariantCulture); Value = value;
        if (!roll || from.Length == 0 || !IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.MicroInteraction)) { MotionDriver.Current.Cancel(this); Show(1); return; }
        Show(0);
        MotionDriver.Current.Animate(this, "roll", 0, 1, MotionTokens.Roll, Show);
        void Show(double at) { progress = at; InvalidateMeasure(); InvalidateVisual(); }
    }

    private FormattedText Text(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this), TextElement.GetFontWeight(this), TextElement.GetFontStretch(this)),
        TextElement.GetFontSize(this), TextElement.GetForeground(this), null, TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available)
    {
        var next = Text(to); double was = from.Length == 0 ? next.WidthIncludingTrailingWhitespace : Text(from).WidthIncludingTrailingWhitespace;
        TextBlock.SetBaselineOffset(this, next.Baseline);
        return new Size(Math.Max(0, was + (next.WidthIncludingTrailingWhitespace - was) * (settled ? 1 : Math.Clamp(progress, 0, 1))), next.Height);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (progress >= 1) { drawing.DrawText(Text(to), new Point()); return; }
        double height = ActualHeight, shift = (more ? 1 : -1) * height, x = ActualWidth;
        drawing.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        // From the right, so that units stay under units when the number grows by a digit.
        for (int place = 0; place < Math.Max(from.Length, to.Length); place++)
        {
            string old = place < from.Length ? from[^(place + 1)].ToString() : "", now = place < to.Length ? to[^(place + 1)].ToString() : "";
            var face = Text(now.Length > 0 ? now : old); x -= face.WidthIncludingTrailingWhitespace;
            if (old == now) { drawing.DrawText(face, new Point(x, 0)); continue; }
            if (old.Length > 0) drawing.DrawText(Text(old), new Point(x, -progress * shift));
            if (now.Length > 0) drawing.DrawText(face, new Point(x, (1 - progress) * shift));
        }
        drawing.Pop();
    }
}
