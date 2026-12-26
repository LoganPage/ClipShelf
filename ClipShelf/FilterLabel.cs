using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace ClipShelf;

/// <summary>A filter's name in two weights, one over the other. The heavy one shows as far as the plate covers the name, so it thickens while the plate arrives; the font itself has nothing between the two.</summary>
internal static class FilterLabel
{
    internal static readonly DependencyProperty CoveredProperty = DependencyProperty.RegisterAttached("Covered", typeof(double), typeof(FilterLabel), new PropertyMetadata(0d));
    internal static double Covered(Button filter) => (double)filter.GetValue(CoveredProperty);
    internal static void Cover(Button filter, double part) { filter.SetValue(CoveredProperty, part); filter.SetValue(BareProperty, 1 - part); }
    /// <summary>The rest of it: where the heavy name has a colour of its own, the plain one gives way instead of showing round its edges.</summary>
    internal static readonly DependencyProperty BareProperty = DependencyProperty.RegisterAttached("Bare", typeof(double), typeof(FilterLabel), new PropertyMetadata(1d));
    private static Binding Of(object property) => new() { Path = new PropertyPath(property), RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) };

    /// <summary>Words of an option in the settings: chosen, they are bold and blue, as in the source menu.</summary>
    internal static readonly DataTemplate Choice = BuildChoice();
    private static DataTemplate BuildChoice()
    {
        var words = new FrameworkElementFactory(typeof(ChoiceWords)); words.SetBinding(ChoiceWords.TextProperty, new Binding());
        var template = new DataTemplate { VisualTree = words }; template.Seal(); return template;
    }
    internal sealed class ChoiceWords : Grid
    {
        internal static readonly DependencyProperty TextProperty = DependencyProperty.Register("Text", typeof(string), typeof(ChoiceWords), new PropertyMetadata("", (part, e) => { foreach (TextBlock layer in ((ChoiceWords)part).Children) layer.Text = (string)e.NewValue; }));
        internal TextBlock Plain { get; } = new() { HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.Normal };
        internal TextBlock Heavy { get; } = new() { HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.Bold };
        public ChoiceWords()
        {
            System.Windows.Media.TextOptions.SetTextRenderingMode(this, System.Windows.Media.TextRenderingMode.Grayscale); // One way of drawing, moving or at rest.
            Plain.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); Heavy.SetResourceReference(TextBlock.ForegroundProperty, "FilterSelectedTextBrush");
            Plain.SetBinding(OpacityProperty, Of(BareProperty)); Heavy.SetBinding(OpacityProperty, Of(CoveredProperty)); Children.Add(Plain); Children.Add(Heavy);
        }
        /// <summary>Takes the place of a name that stands beside or under a picture.</summary>
        internal static void Replace(Panel host, TextBlock name)
        {
            int at = host.Children.IndexOf(name); host.Children.RemoveAt(at);
            var words = new ChoiceWords { Margin = name.Margin, HorizontalAlignment = name.HorizontalAlignment, VerticalAlignment = name.VerticalAlignment };
            words.SetValue(TextProperty, name.Text); SetColumn(words, GetColumn(name)); SetRow(words, GetRow(name));
            foreach (var layer in new[] { words.Plain, words.Heavy }) if (name.ReadLocalValue(TextBlock.FontSizeProperty) is double size) layer.FontSize = size;
            host.Children.Insert(at, words);
        }
    }

    internal static readonly DataTemplate Template = Build();
    private static DataTemplate Build()
    {
        var both = new FrameworkElementFactory(typeof(Grid));
        var plain = new FrameworkElementFactory(typeof(TextBlock)); plain.SetBinding(TextBlock.TextProperty, new Binding()); plain.SetValue(TextBlock.FontWeightProperty, FontWeights.Normal); plain.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        var heavy = new FrameworkElementFactory(typeof(TextBlock)); heavy.SetBinding(TextBlock.TextProperty, new Binding()); heavy.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center); // Its weight is the button's.
        heavy.SetBinding(UIElement.OpacityProperty, Of(CoveredProperty));
        both.AppendChild(plain); both.AppendChild(heavy);
        var template = new DataTemplate { VisualTree = both }; template.Seal(); return template;
    }
}
