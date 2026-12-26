using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClipShelf;

/// <summary>A thin ring that empties clockwise: how long an offer still stands.</summary>
internal sealed class CountdownRing : FrameworkElement
{
    internal static readonly DependencyProperty LeftOverProperty = DependencyProperty.Register(nameof(LeftOver), typeof(double), typeof(CountdownRing), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    internal static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(CountdownRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    internal double LeftOver { get => (double)GetValue(LeftOverProperty); set => SetValue(LeftOverProperty, value); }
    internal Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    internal void Run(TimeSpan time) => BeginAnimation(LeftOverProperty, new DoubleAnimation(1, 0, time));
    /// <summary>Whole again, and waiting.</summary>
    internal void Rest() { BeginAnimation(LeftOverProperty, null); LeftOver = 1; }

    protected override void OnRender(DrawingContext drawing)
    {
        double left = Math.Clamp(LeftOver, 0, 1); if (Ink is null || left <= .002 || ActualWidth <= 2) return;
        var pen = new Pen(Ink, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; Point middle = new(ActualWidth / 2, ActualHeight / 2); double radius = Math.Min(ActualWidth, ActualHeight) / 2 - 1;
        if (left > .998) { drawing.DrawEllipse(null, pen, middle, radius, radius); return; }
        // What is left ends at the top; its start moves on clockwise.
        double from = (1 - left) * 2 * Math.PI; Point At(double turn) => new(middle.X + radius * Math.Sin(turn), middle.Y - radius * Math.Cos(turn));
        var arc = new StreamGeometry(); using (var line = arc.Open()) { line.BeginFigure(At(from), false, false); line.ArcTo(At(0), new Size(radius, radius), 0, left > .5, SweepDirection.Clockwise, true, false); } arc.Freeze();
        drawing.DrawGeometry(null, pen, arc);
    }
}
