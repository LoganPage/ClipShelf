using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>The two looks of the panel layout. Stored in settings; anything else, such as the removed "Command", reads as Quiet.</summary>
public static class PanelStyle
{
    public const string Quiet = "Quiet", Cards = "Cards";
    public static readonly string[] All = { Quiet, Cards };
    public static string Normalize(string? value) => value is Cards ? value : Quiet;
    public static string Label(string? value) => Normalize(value) is Cards ? "内容卡片" : "安静列表";
}

/// <summary>Shows a record's title on one line: every run of whitespace, line breaks included, becomes one space.</summary>
public sealed class SingleLineConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Join(' ', (value as string ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True once there is a value, so a picture replaces its glyph only after it has loaded.</summary>
public sealed class HasValueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Drops "今天" from a time label where the list already says which day it is.</summary>
public sealed class ShortTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string label && label.StartsWith("今天 ", StringComparison.Ordinal) ? label[3..] : value ?? "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Republishes one theme brush under another key for part of the tree, and keeps following theme changes.
/// It must itself be in the visual tree: that is where the dynamic reference is resolved.
/// </summary>
internal sealed class BrushAlias : FrameworkElement
{
    private static readonly DependencyProperty SourceProperty = DependencyProperty.Register("Source", typeof(Brush), typeof(BrushAlias),
        new PropertyMetadata(null, (element, args) => ((BrushAlias)element).Publish()));
    private readonly ResourceDictionary target;
    private readonly string key;
    internal BrushAlias(ResourceDictionary target, string key, string source)
    {
        this.target = target; this.key = key; Visibility = Visibility.Collapsed;
        Follow(source);
    }
    internal void Follow(string source) => SetResourceReference(SourceProperty, source);
    private void Publish() { if (GetValue(SourceProperty) is Brush brush) target[key] = brush; }
}
