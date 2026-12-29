using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// A number inside a line of text that counts like a milometer: it runs on from wherever it has got to, so that changes in quick
/// succession, as in a drag over many records, make one movement. Every digit has the same room; only another digit more or less is new layout.
/// </summary>
internal sealed class RollingNumber : FrameworkElement
{
    /// <summary>Further than this is not counted through one by one.</summary>
    private const int Farthest = 9;
    private double at;

    internal int Value { get; private set; } = -1;
    /// <summary>What is seen just now, between two numbers while it rolls.</summary>
    internal double Shown => at;

    internal void Set(int value, bool roll)
    {
        if (value == Value) return;
        bool first = Value < 0; int digits = Digits(Value); Value = value; if (first || digits != Digits(value)) InvalidateMeasure();
        if (!roll || first || !IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.MicroInteraction)) { MotionDriver.Current.Cancel(this); Show(value); return; }
        if (Math.Abs(value - at) > Farthest) { MotionDriver.Current.Cancel(this, "roll"); Show(value - Math.Sign(value - at) * Farthest); }
        MotionDriver.Current.Animate(this, "roll", at, value, MotionTokens.Roll, Show, () => Show(Value));
    }

    private void Show(double value) { at = Math.Max(0, value); InvalidateVisual(); }
    private static int Digits(int value) => value < 10 ? 1 : (int)Math.Floor(Math.Log10(value)) + 1;

    private FormattedText Text(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this), TextElement.GetFontWeight(this), TextElement.GetFontStretch(this)),
        TextElement.GetFontSize(this), TextElement.GetForeground(this), null, TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available)
    {
        var digit = Text("0"); TextBlock.SetBaselineOffset(this, digit.Baseline);
        return new Size(digit.WidthIncludingTrailingWhitespace * Digits(Math.Max(0, Value)), digit.Height);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var zero = Text("0"); double room = zero.WidthIncludingTrailingWhitespace, height = zero.Height, part = at - Math.Floor(at); long low = (long)Math.Floor(at);
        if (part < .002) part = 0; else if (part > .998) { part = 0; low++; }
        if (part > 0) drawing.PushClip(new RectangleGeometry(new Rect(-1, 0, ActualWidth + 2, height)));
        // From the right, so that units stay under units. A digit turns only while all to the right of it go from nine to nought.
        long unit = 1;
        for (int place = 0; place == 0 || low + 1 >= unit; place++, unit *= 10)
        {
            bool turns = part > 0 && low % unit == unit - 1; double left = ActualWidth - (place + 1) * room;
            Put(low, turns ? -part * height : 0); if (turns) Put(low + 1, (1 - part) * height);
            void Put(long number, double top)
            {
                if (place > 0 && number < unit) return;
                var digit = Text((number / unit % 10).ToString(CultureInfo.InvariantCulture)); drawing.DrawText(digit, new Point(left + (room - digit.WidthIncludingTrailingWhitespace) / 2, top));
            }
        }
        if (part > 0) drawing.Pop();
    }
}
