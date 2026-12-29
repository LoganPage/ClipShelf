using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// WPF drops the fine edges of letters wherever they lie inside a clip, a mask or an opacity, and every text that may be cut short brings a clip of its own.
/// So each text asks for them itself, by inheriting this from its window. All grounds here are opaque. Signs of the icon fonts stay plain.
/// </summary>
internal static class CrispText
{
    internal static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(CrispText), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (part, e) =>
    {
        if (part is RollingNumber || part is TextBlock words && !words.FontFamily.Source.Contains("Icons")) RenderOptions.SetClearTypeHint(part, (bool)e.NewValue ? ClearTypeHint.Enabled : ClearTypeHint.Auto);
    }));
}
