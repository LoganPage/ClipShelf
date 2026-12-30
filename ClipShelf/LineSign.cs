using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// A small sign of the icon font, drawn as the outline it is. As a letter its thin lines come out ragged at this size,
/// and with the coloured edges that sharpen words they turn blue and orange.
/// </summary>
public sealed class LineSign : FrameworkElement
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(LineSign), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(LineSign), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private static readonly System.Collections.Generic.Dictionary<(string, double), (Geometry Outline, Size Size)> made = new();

    private (Geometry Outline, Size Size) Sign()
    {
        double size = System.Windows.Documents.TextElement.GetFontSize(this);
        if (made.TryGetValue((Glyph, size), out var known)) return known;
        var text = new FormattedText(Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), size, Brushes.Black, 1);
        var outline = text.BuildGeometry(new Point()); outline.Freeze();
        return made[(Glyph, size)] = (outline, new Size(text.WidthIncludingTrailingWhitespace, text.Height));
    }

    protected override Size MeasureOverride(Size available) => string.IsNullOrEmpty(Glyph) ? default : Sign().Size;
    protected override void OnRender(DrawingContext drawing) { if (!string.IsNullOrEmpty(Glyph)) drawing.DrawGeometry(Foreground, null, Sign().Outline); }
}
