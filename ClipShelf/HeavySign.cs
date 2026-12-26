using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>A sign of the icon font whose lines are as thick as those the panel draws itself. The font's own grow and shrink with its size, so signs side by side never match.</summary>
internal sealed class HeavySign : FrameworkElement
{
    internal const double Line = 1.3;
    private readonly string glyph;
    /// <summary>Thickness of the font's line, as a part of the size.</summary>
    private readonly double own;
    private Geometry? shape; private double shapeSize; private Rect box;

    static HeavySign()
    {
        foreach (var property in new[] { TextElement.FontSizeProperty, TextElement.ForegroundProperty })
            property.OverrideMetadata(typeof(HeavySign), new FrameworkPropertyMetadata(property == TextElement.FontSizeProperty ? 12d : Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    }

    internal HeavySign(string glyph) { this.glyph = glyph; own = glyph == "\uE8BB" ? .1006 : .0628; IsHitTestVisible = false; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center; }

    internal string Glyph => glyph;
    internal double Added => Math.Max(0, Line - own * TextElement.GetFontSize(this));
    internal double Thickness => own * TextElement.GetFontSize(this) + Added;

    private void Shape()
    {
        double size = TextElement.GetFontSize(this); if (shape is not null && shapeSize == size) return;
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), size, Brushes.Black, 1);
        shape = text.BuildGeometry(new Point()); shape.Freeze(); shapeSize = size; box = new Rect(0, 0, text.Width, text.Height);
    }

    protected override Size MeasureOverride(Size available) { Shape(); return box.Size; }
    protected override void OnRender(DrawingContext drawing)
    {
        Shape(); var ink = TextElement.GetForeground(this); var pen = new Pen(ink, Added) { LineJoin = PenLineJoin.Round };
        drawing.DrawGeometry(ink, Added > 0 ? pen : null, shape);
    }
}
