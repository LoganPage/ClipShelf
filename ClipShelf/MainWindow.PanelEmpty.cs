using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>A sign in two tones: its pale solid shape under its outline.</summary>
internal static class EmptySign
{
    internal static Grid Of(string outline, string solid, double size, string fill = "PanelTrackBrush", string line = "MutedBrush")
    {
        var sign = new Grid { HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = true }; TextOptions.SetTextRenderingMode(sign, TextRenderingMode.Grayscale); // No coloured fringes on thin lines.
        // These have no solid shape of their own in the font: theirs is drawn, in fortieths of the size.
        string? drawn = outline switch { "\uEB9F" => "M 9,3 H 31 A 6,6 0 0 1 37,9 V 31 A 6,6 0 0 1 31,37 H 9 A 6,6 0 0 1 3,31 V 9 A 6,6 0 0 1 9,3 Z", "\uE721" => "M 3,16 A 13,13 0 1 1 29,16 A 13,13 0 1 1 3,16 Z", "\uE769" => "M 4,4 H 13 V 36 H 4 Z M 27,4 H 36 V 36 H 27 Z", _ => null };
        if (drawn is not null)
        {
            var ground = new System.Windows.Shapes.Path { Data = Geometry.Parse(drawn), Width = 40, Height = 40, Stretch = Stretch.None, LayoutTransform = new ScaleTransform(size / 40, size / 40), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            ground.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, fill); sign.Children.Add(ground); solid = "";
        }
        foreach (var (glyph, brush) in new[] { (solid, fill), (outline, line) })
        {
            if (glyph.Length == 0) continue;
            var part = new TextBlock { Text = glyph, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
            part.SetResourceReference(TextBlock.ForegroundProperty, brush); sign.Children.Add(part);
        }
        return sign;
    }
}

// The list with nothing in it: what is missing, why, and the way on. First a sketch of the shelf once it is in use;
// for a filter or a search a sign of what was looked for.
public partial class MainWindow
{
    private Border? emptyPicture;
    private StackPanel? emptyKeys;
    private string emptyShown = "";

    private void BuildPanelEmpty()
    {
        EmptyPanel.Children.RemoveAt(0); EmptyPanel.IsHitTestVisible = true; EmptyPanel.MaxWidth = 300; EmptyPanel.Margin = new Thickness(16, 0, 16, 0);
        emptyPicture = new SmoothBorder { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) }; EmptyPanel.Children.Insert(0, emptyPicture);
        EmptyTitle.Margin = new Thickness(0); EmptyTitle.SetResourceReference(TextBlock.FontSizeProperty, "PanelBodySize"); EmptyTitle.SetResourceReference(TextBlock.FontWeightProperty, "PanelBodyWeight");
        EmptyDetail.Margin = new Thickness(0, 4, 0, 0); EmptyDetail.TextWrapping = TextWrapping.Wrap; EmptyDetail.TextAlignment = TextAlignment.Center; EmptyDetail.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize");
        emptyKeys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) }; EmptyPanel.Children.Add(emptyKeys);
        ((FrameworkElement)EmptyPanel.Parent).SizeChanged += (_, _) => FitPanelEmpty(); HeaderPanel.SizeChanged += (_, _) => FitPanelEmpty();
    }

    /// <summary>In a low window the picture goes first, then the explanation; the title and the way on stay.</summary>
    private void FitPanelEmpty()
    {
        // The list goes on under the header; this stands in what is left below it, a little above the middle.
        var host = (FrameworkElement)EmptyPanel.Parent; if (host.ActualHeight <= 0 || !host.IsAncestorOf(EmptyPanel) || !HeaderPanel.IsLoaded) return;
        double top = Math.Max(0, HeaderPanel.TranslatePoint(new Point(0, HeaderPanel.ActualHeight), host).Y), room = host.ActualHeight - top;
        emptyPicture!.Visibility = room < (emptyShown.StartsWith("first") ? 230 : 180) ? Visibility.Collapsed : Visibility.Visible; EmptyDetail.Visibility = room < 96 ? Visibility.Collapsed : Visibility.Visible;
        emptyKeys!.Margin = new Thickness(0, room < 130 ? 8 : 16, 0, 0); EmptyPanel.Margin = new Thickness(16, top, 16, Math.Clamp((room - 230) / 3, 0, 80));
    }

    private void DressEmptyKeys() { if (emptyKeys?.Children.Count > 0) PanelButtonLook.Dress((Button)emptyKeys.Children[0], "Outline"); } // A filled key alone here looks like something chosen.

    private void ShowPanelEmpty(string query)
    {
        string type = HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter); bool typed = type != HistoryTypeFilter.All;
        var sources = ActiveFolderFilterKeys(cachedFolderOptions); bool sourced = sources.Count > 0;
        string kind = type switch { HistoryTypeFilter.Text => "文本", HistoryTypeFilter.File => "文件", HistoryTypeFilter.Image => "图片", HistoryTypeFilter.Favorite => "收藏", _ => "记录" };
        string place = sources.Count > 1 ? "这些来源" : "这个来源";
        (string, Action) everyType = ("看全部类型", () => ShowEverything(types: true, sources: false)), everySource = ("看全部来源", () => ShowEverything(types: false, sources: true));
        bool none = Store.Items.Count == 0; // Then there is nothing to be led to in the other types.
        if (none && (!typed || !Store.Settings.HistoryEnabled))
        {
            if (!Store.Settings.HistoryEnabled) Say("paused", () => EmptySign.Of("\uE769", "\uE769", 40), "记录已暂停", "现在复制的内容不会保存。", ("继续记录", () => { Store.Settings.HistoryEnabled = true; ApplyPreferences(); Refresh(); }));
            else Say("first", Sketch, "还没有记录", "复制文本、文件或图片，就会出现在这里。", ("监听文件夹", () => OpenSettingsPage("监听文件夹")));
        }
        else if (!string.IsNullOrWhiteSpace(query))
        {
            (string, Action) clear = ("清除搜索", () => { SearchBox.Clear(); RestoreHistoryFocus(); });
            Func<UIElement> glass = () => EmptySign.Of("\uE721", "\uE721", 40);
            if (typed || sourced) Say("search-part", glass, "没有匹配的记录", $"只找了{(sourced ? "所选来源" : "")}{(typed && sourced ? "里的" : "")}{(typed ? kind : "")}，别处可能有。", ("在全部记录里找", () => ShowEverything(true, true)), clear);
            else Say("search", glass, "没有匹配的记录", "换个短一点的词，也可以用拼音。", clear);
        }
        else if (type == HistoryTypeFilter.Favorite)
            Say(sourced ? "star-part" : "star", () => { var star = EmptySign.Of("\uE734", "\uE735", 40, "PanelStarBrush"); star.Children.RemoveAt(1); return star; /* the lit star of a record, without an outline */ }, sourced ? place + "没有收藏" : "还没有收藏", "点记录上的星标就能收藏，收藏的记录会一直保留。", none ? [] : sourced ? [everySource, ("看全部记录", () => ShowEverything(true, true))] : [("看全部记录", () => ShowEverything(true, true))]);
        else if (sourced && !none)
        {
            var off = cachedFolderOptions.Where(option => sources.Contains(option.Key, StringComparer.OrdinalIgnoreCase)).ToArray();
            bool silent = off.Length == 1 && sources.Count == 1 && (!Store.Settings.WatchScreenshots || Store.Settings.EffectiveWatchedFolders().Any(folder => !folder.Enabled && SamePath(folder.Path, off[0].FullPath)));
            string sign = typed ? type : "Folder";
            if (silent) Say("silent" + sign, () => Sign(sign), place + "没有" + kind, "这个文件夹没有开启监听，新文件不会收进来。", ("去开启监听", () => OpenSettingsPage("监听文件夹")), everySource);
            else if (typed) Say("part" + sign, () => Sign(sign), place + "没有" + kind, "别的类型或别的来源里可能有。", everyType, everySource);
            else Say("source", () => Sign(sign), place + "还没有记录", off.Length == sources.Count ? "只收开始监听后放进文件夹的新文件。" : "有新内容时会出现在这里。", everySource);
        }
        else Say("type" + type, () => Sign(type), "还没有" + kind, type switch { HistoryTypeFilter.Image => "截图或复制一张图片，就会出现在这里。", HistoryTypeFilter.File => "在资源管理器里复制文件，就会出现在这里。", _ => "复制一段文本，就会出现在这里。" }, none ? [] : [everyType]);

        static Grid Sign(string of) => of switch { HistoryTypeFilter.Image => EmptySign.Of("\uEB9F", "\uE91B", 40, "ImageTileBrush", "ImageTileForeground"), HistoryTypeFilter.File => EmptySign.Of("\uE7C3", "\uE729", 40, "FileTileBrush", "FileTileForeground"), HistoryTypeFilter.Text => EmptySign.Of("\uE8A5", "\uE729", 40, "TextTileBrush", "TextTileForeground"), _ => EmptySign.Of("\uE8B7", "\uE8D5", 40) };
        static bool SamePath(string one, string two) => string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(two), StringComparison.OrdinalIgnoreCase);
    }

    private void Say(string state, Func<UIElement> picture, string title, string detail, params (string Label, Action Go)[] ways)
    {
        EmptyTitle.Text = title; EmptyDetail.Text = detail;
        string whole = state + "|" + ways.Length + "|" + title + "|" + detail; if (whole == emptyShown) return; emptyShown = whole; // A key in the hand or with the focus is not replaced.
        emptyPicture!.Child = picture(); emptyKeys!.Children.Clear();
        foreach (var (label, go) in ways)
        {
            // One framed key leads; the other is only its words.
            var key = new Button { Content = label, Style = (Style)FindResource("SoftButton"), Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(emptyKeys.Children.Count > 0 ? 8 : 0, 0, 0, 0) };
            if (emptyKeys.Children.Count > 0) key.Background = Brushes.Transparent;
            key.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); AutomationProperties.SetName(key, label);
            key.Click += (_, _) => go(); emptyKeys.Children.Add(key);
        }
        DressEmptyKeys();
        FitPanelEmpty();
    }

    private void ShowEverything(bool types, bool sources)
    {
        if (sources) ClearFolderFilter();
        if (types) TypeFilter_Click(FilterAllButton, new RoutedEventArgs());
        RestoreHistoryFocus();
    }

    private void OpenSettingsPage(string title) { OpenSettings(); (SettingsContent.Content as SettingsPanel)?.ShowPage(title); }

    /// <summary>The shelf in small, as it looks with a few records in it.</summary>
    private UIElement Sketch()
    {
        var sheet = new Canvas { Width = 136, Height = 96, SnapsToDevicePixels = true };
        void Put(double x, double y, double width, double height, string brush, double round, double opacity = 1)
        {
            var part = new SmoothBorder { Width = width, Height = height, CornerRadius = new CornerRadius(round), Opacity = opacity }; part.SetResourceReference(Border.BackgroundProperty, brush); Canvas.SetLeft(part, x); Canvas.SetTop(part, y); sheet.Children.Add(part);
        }
        Put(11, 11, 52, 10, "PanelTrackBrush", 3); Put(12, 12, 14, 8, "PanelThumbBrush", 2); foreach (int spot in new[] { 0, 1, 2 }) Put(101 + spot * 9, 13, 5, 5, "PanelTrackBrush", 2);
        double fade = 1; double top = 31; foreach (var (length, tile) in new[] { (62d, "TextTileBrush"), (44d, "FileTileBrush"), (54d, "ImageTileBrush") })
        {
            Put(11, top, 18, 13, tile, 3); Put(35, top + 4, length, 5, "MutedBrush", 2.5, fade * .45); Put(111, top + 4, 13, 5, "PanelTrackBrush", 2.5, fade); top += 20; fade -= .28;
        }
        var frame = new SmoothBorder { Child = sheet, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) }; frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); frame.SetResourceReference(Border.BackgroundProperty, FlatGround ? "BackgroundBrush" : "SettingsCardBrush"); return frame;
    }
}
