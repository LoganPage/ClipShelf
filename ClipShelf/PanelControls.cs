using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>Shows its content from the top down: 0 is closed, 1 the whole. What is inside may change its size at any moment.</summary>
internal sealed class Drawer : Decorator
{
    private double shown;
    internal double Shown { get => shown; set { value = Math.Clamp(value, 0, 1); if (value == shown) return; shown = value; ClipToBounds = value < 1; InvalidateMeasure(); } }
    protected override Size MeasureOverride(Size room)
    {
        if (Child is null) return default;
        Child.Measure(new Size(room.Width, double.PositiveInfinity)); return new Size(Child.DesiredSize.Width, Child.DesiredSize.Height * shown);
    }
    protected override Size ArrangeOverride(Size size) { Child?.Arrange(new Rect(0, 0, size.Width, Math.Max(size.Height, Child.DesiredSize.Height))); return size; }
}

/// <summary>The filled block of a track with choices: it slides to the chosen one.</summary>
internal sealed class SegmentSlider
{
    private readonly FrameworkElement row;
    private readonly int count;
    private readonly TranslateTransform shift = new();
    private double at = -1;
    private int chosen = -1;
    internal Border Block { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left, SnapsToDevicePixels = true };
    internal double At => at;

    internal SegmentSlider(FrameworkElement row, int count)
    {
        this.row = row; this.count = count; Block.RenderTransform = shift; Block.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners"); row.SizeChanged += (_, _) => Place(at);
    }

    internal void Choose(int index)
    {
        if (index == chosen) return;
        bool first = chosen < 0; chosen = index;
        if (first || !row.IsVisible || !MotionPolicy.Allows(MotionDomain.SharedIndicator)) { MotionDriver.Current.Cancel(Block, "segment"); Place(index); return; }
        var swing = MotionTokens.OneSwing(at, index);
        MotionDriver.Current.Animate(Block, "segment", at, index, MotionTokens.Glide(index - at), value => Place(swing(value)), () => Place(index));
    }

    private void Place(double value)
    {
        at = value; if (row is Panel names) for (int name = 0; name < names.Children.Count; name++) if (names.Children[name] is Button option) FilterLabel.Cover(option, value < 0 ? 0 : Math.Clamp(1 - Math.Abs(name - value), 0, 1));
        if (value < 0 || row.ActualWidth <= 0) return;
        double each = row.ActualWidth / count, left = Math.Max(0, value), right = Math.Min(count, value + 1); // At an end there is nowhere to run to: there it is pressed together and springs open.
        Block.Width = Math.Max(0, right - left) * each; shift.X = left * each;
    }
}

/// <summary>A button that does something, in the look chosen on the board. What takes something away stays red in each.</summary>
internal static class PanelButtonLook
{
    internal static void Dress(Button button, string look, bool danger = false, bool plain = false)
    {
        if (plain && danger)
        {
            // As far past the key line as the ground of a row under the pointer.
            button.Style = (Style)Application.Current.FindResource("DangerButton"); button.Height = 28; button.MinHeight = button.MinWidth = 0; button.Padding = new Thickness(8, 0, 8, 0); button.Margin = new Thickness(0, 0, look == "Outline" ? 0 : -8, 0);
            button.BorderThickness = new Thickness(look == "Outline" ? 1 : 0); button.SetResourceReference(ContentControl.ContentTemplateProperty, "PanelSign"); return;
        }
        button.Height = 28; button.MinHeight = button.MinWidth = 0; button.Padding = new Thickness(look == "Text" ? 0 : 12, 0, look == "Text" ? 0 : 12, 0);
        button.BorderThickness = new Thickness(look == "Outline" ? 1 : 0); button.SetResourceReference(Control.BorderBrushProperty, "PanelThumbLineBrush");
        if (look == "Fill" && !plain) button.SetResourceReference(Control.BackgroundProperty, "PanelControlBrush"); else button.Background = Brushes.Transparent;
        button.SetResourceReference(Control.ForegroundProperty, danger ? "PanelCloseBrush" : look == "Text" ? "AccentBrush" : "TextBrush");
        button.SetResourceReference(ContentControl.ContentTemplateProperty, "PanelSign"); // Plain words would keep the app's text colour.
    }
}
