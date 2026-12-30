using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ClipShelf;

// Watched-folder classification & multi-select dropdown ("按文件夹分类"):
// a compact capsule in TypeFilterRow that opens a native Windows 11 Fluent 2 flyout where
// the user can toggle any combination of watched folders (or clipboard-only) cleanly.
public partial class MainWindow
{
    private static readonly Geometry CheckboxCheckGeometry = FrozenGeometry("M 1,4.5 L 3.8,7.3 L 9,1.5");

    private IReadOnlyList<HistoryFolderFilter.FolderOption> cachedFolderOptions = Array.Empty<HistoryFolderFilter.FolderOption>();

    private static Geometry FrozenGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private IReadOnlyList<HistoryFolderFilter.FolderOption> CurrentFolderOptions()
    {
        cachedFolderOptions = HistoryFolderFilter.BuildOptions(Store.Settings.EffectiveWatchedFolders());
        return cachedFolderOptions;
    }

    private List<string> ActiveFolderFilterKeys(IReadOnlyList<HistoryFolderFilter.FolderOption> options) =>
        HistoryFolderFilter.NormalizeSelection(Store.Settings.HistoryFolderFilters, options);

    internal bool TryCloseFolderFilterPopup()
    {
        if (FolderFilterPopup?.IsOpen != true) return false;
        PopupToggle.Close(FolderFilterPopup);
        FolderFilterButton?.Focus();
        return true;
    }

    private const double MenuInset = 4, MenuWordsIn = 8, MenuRow = 30; // A small rounded plate lights up under the pointer; it stands off the edge, and the words stand off its end.
    private string? builtMenu;
    private GlassPane? menuGlass;
    internal GlassPane? MenuGlass => menuGlass;

    /// <summary>The menu takes the same step of glass as the header and the messages.</summary>
    private void DressMenuGlass()
    {
        if (menuGlass is null) return; var inside = FolderFilterPopupSurface.Padding;
        menuGlass.Margin = new Thickness(-inside.Left, -inside.Top, -inside.Right, -inside.Bottom); menuGlass.SetLook("MenuSurfaceBrush", Tuning.GlassLook.Blur, Tuning.GlassLook.Tint, Math.Max(0, ((CornerRadius)FindResource("OverlayCorners")).TopLeft - 1));
    }

    /// <summary>Makes the rows before they are asked for, so that the menu does not begin with a stall.</summary>
    internal void PrepareSourceMenu()
    {
        if (!RuntimeFeatureSwitches.PanelLayout || quitting || FolderFilterPopup.IsOpen) return;
        RebuildFolderFilterPopup(); FolderFilterPopupHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    private void InitializeFolderFilter()
    {
        if (RuntimeFeatureSwitches.PanelLayout)
        {
            var arrow = (TextBlock)((Grid)FolderFilterButton.Content).Children[2]; var turn = new RotateTransform(); arrow.RenderTransformOrigin = new Point(.5, .5); arrow.RenderTransform = turn;
            // Filled before it is measured, so it rolls out to its real height.
            FolderFilterButton.Click += (_, _) => { if (!FolderFilterPopup.IsOpen) RebuildFolderFilterPopup(); }; FolderFilterButton.MouseEnter += (_, _) => PrepareSourceMenu();
            FolderFilterPopupSurface.Child = null; menuGlass = new GlassPane(() => HistoryList, new TranslateTransform()); FolderFilterPopupSurface.Child = new Grid { Children = { menuGlass, new BrushAlias(FolderFilterPopupSurface.Resources, "MenuHoverBrush", "PanelWashBrush"), FolderFilterPopupRoot } }; if (RuntimeFeatureSwitches.PanelLayout) { FolderFilterPopupSurface.MinWidth = 192; FolderFilterPopupSurface.MaxWidth = 260; } // A see-through wash: an opaque plate would lie on the glass like a patch.
            PopupToggle.AttachRolling(FolderFilterButton, FolderFilterPopup, FolderFilterPopupHost, FolderFilterPopupSurface, FolderFilterPopupRoot, open => turn.Angle = 180 * open);
        }
        else PopupToggle.Attach(FolderFilterButton, FolderFilterPopup);
        FolderFilterPopup.Opened += (_, _) => { if (!RuntimeFeatureSwitches.PanelLayout) RebuildFolderFilterPopup(); };
        FolderFilterPopup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !FolderFilterPopup.IsOpen) return;
            TryCloseFolderFilterPopup();
            e.Handled = true;
        };
    }

    internal void RefreshFolderFilterUi()
    {
        if (FolderFilterButton is null) return;
        var options = CurrentFolderOptions();
        var active = ActiveFolderFilterKeys(options);

        // Keep persisted selection tidy if watched folders were removed.
        if (!active.SequenceEqual(Store.Settings.HistoryFolderFilters ?? new List<string>(), StringComparer.OrdinalIgnoreCase))
            Store.Settings.HistoryFolderFilters = new List<string>(active);

        UpdateFolderDropdownButton(active, options);
        if (FolderFilterPopup.IsOpen) RebuildFolderFilterPopup();
    }

    private void UpdateFolderDropdownButton(IReadOnlyList<string> active, IReadOnlyList<HistoryFolderFilter.FolderOption> options)
    {
        string summary = HistoryFolderFilter.SummaryLabel(active, options);
        bool hasFilter = active.Count > 0;
        FolderFilterButtonText.Text = summary;
        FolderFilterButton.ToolTip = hasFilter
            ? $"按来源筛选：{BuildSelectionTooltip(active, options)}（点击可多选或重置）"
            : "按文件夹筛选来源（可多选监听文件夹）";
        AutomationProperties.SetName(FolderFilterButton, $"按文件夹筛选：{summary}");
        if (hasFilter)
        {
            FolderFilterButton.SetResourceReference(BackgroundProperty, "SelectedBrush");
            FolderFilterButton.SetResourceReference(BorderBrushProperty, "RowSelectedBorderBrush");
            FolderFilterButton.SetResourceReference(ForegroundProperty, "FilterSelectedTextBrush");
            if (!RuntimeFeatureSwitches.PanelLayout) FolderFilterButtonText.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            FolderFilterButton.SetResourceReference(BackgroundProperty, "GlassBodyBrush");
            FolderFilterButton.SetResourceReference(BorderBrushProperty, "GlassRimBrush");
            FolderFilterButton.SetResourceReference(ForegroundProperty, "TextBrush");
            if (!RuntimeFeatureSwitches.PanelLayout) FolderFilterButtonText.FontWeight = FontWeights.Normal;
        }
        StylePanelFolderButton();
    }

    internal void RebuildFolderFilterPopup()
    {
        var options = CurrentFolderOptions();
        var active = ActiveFolderFilterKeys(options);
        var counts = ComputeScopeCounts(options);

        if (RuntimeFeatureSwitches.PanelLayout)
        {
            string now = string.Join("\n", options.Select(option => $"{option.Key}|{option.Label}|{option.FullPath}|{(counts.ByFolder.TryGetValue(option.Key, out int many) ? many : 0)}")) + $"\n{counts.Total}|{counts.Clipboard}\n" + string.Join("|", active);
            if (now == builtMenu) return; builtMenu = now; DressMenuGlass();
        }
        FolderFilterHeaderPanel.Children.Clear();
        FolderFilterFoldersPanel.Children.Clear();
        FolderFilterFooterPanel.Children.Clear();

        var header = new DockPanel { Margin = new Thickness(10, 4, 4, 4), MinHeight = 24, LastChildFill = false };
        var title = new TextBlock
        {
            Text = active.Count == 0 ? "来源筛选" : $"来源筛选 · 已选 {active.Count} 项",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        header.Children.Add(title);
        if (active.Count > 0)
        {
            var clearBtn = new Button
            {
                Content = "重置",
                Style = (Style)FindResource("FolderPopupLinkButton"),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(clearBtn, "重置来源筛选");
            clearBtn.Click += (_, _) => { ClearFolderFilter(); RebuildFolderFilterPopup(); };
            DockPanel.SetDock(clearBtn, Dock.Right);
            header.Children.Add(clearBtn);
        }
        if (!RuntimeFeatureSwitches.PanelLayout) FolderFilterHeaderPanel.Children.Add(header);

        FolderFilterHeaderPanel.Children.Add(BuildPopupOptionRow(
            label: "全部来源",
            tooltip: "显示剪贴板与全部监听文件夹的记录",
            count: counts.Total,
            selected: active.Count == 0,
            click: () => PopupToggle.Close(FolderFilterPopup, ClearFolderFilter)));

        bool clipSelected = active.Any(k => string.Equals(k, HistoryFolderFilter.ClipboardOnly, StringComparison.OrdinalIgnoreCase));
        FolderFilterHeaderPanel.Children.Add(BuildPopupOptionRow(
            label: "仅剪贴板",
            tooltip: RuntimeFeatureSwitches.PanelLayout ? "只显示不属于任何监听文件夹的记录" : "只显示不属于任何监听文件夹的记录（可与文件夹多选）",
            count: counts.Clipboard,
            selected: clipSelected,
            click: () => ChooseSource(HistoryFolderFilter.ClipboardOnly)));

        FolderFilterHeaderPanel.Children.Add(PopupDivider());

        if (options.Count == 0)
        {
            var empty = new TextBlock { Text = "尚未添加监听文件夹", FontSize = 12, Margin = new Thickness(10, 8, 10, 8) };
            if (RuntimeFeatureSwitches.PanelLayout) { empty.Text = "还没有监听文件夹"; empty.Height = MenuRow; empty.Padding = new Thickness(0, 7, 0, 0); empty.Margin = new Thickness(MenuWordsIn, 0, MenuWordsIn, 0); } // A row like the others.
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            FolderFilterFoldersPanel.Children.Add(empty);
        }
        else
        {
            foreach (var option in options)
            {
                bool selected = active.Any(k => string.Equals(k, option.Key, StringComparison.OrdinalIgnoreCase));
                counts.ByFolder.TryGetValue(option.Key, out int count);
                string key = option.Key;
                FolderFilterFoldersPanel.Children.Add(BuildPopupOptionRow(
                    label: option.Label,
                    tooltip: option.FullPath,
                    count: count,
                    selected: selected,
                    click: () => MarkSource(key), several: true));
            }
        }

        FolderFilterFooterPanel.Children.Add(PopupDivider());
        FolderFilterFooterPanel.Children.Add(BuildPopupActionRow(
            iconGlyph: "\uE713",
            label: RuntimeFeatureSwitches.PanelLayout ? "管理监听文件夹" : "管理监听文件夹…",
            // The page covers the menu, so nobody waits for the menu to roll back first.
            click: () => { if (RuntimeFeatureSwitches.PanelLayout) { FolderFilterPopup.IsOpen = false; OpenSettingsPage("监听文件夹"); } else PopupToggle.Close(FolderFilterPopup, OpenSettings); }));
    }

    private void MarkSource(string key) { ToggleFolderScope(key); RebuildFolderFilterPopup(); }

    /// <summary>In the panel all sources, or the clipboard only, is one choice, and the menu goes. Folders have boxes: a press anywhere on their row marks them, and the menu stays.</summary>
    private void ChooseSource(string key)
    {
        if (!RuntimeFeatureSwitches.PanelLayout) { MarkSource(key); return; }
        PopupToggle.Close(FolderFilterPopup, () => ApplyFolderFilterSelection([key]));
    }

    private Button BuildPopupOptionRow(string label, string tooltip, int count, bool selected, Action click, bool several = false)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bool panel = RuntimeFeatureSwitches.PanelLayout, lit = selected && !panel; var box = BuildSelectionIndicator(selected, panel && !several);
        if (panel)
        {
            // All names begin on one line. The mark stands at the end: a box where several can be chosen together, a ring where one replaces the others. Mark and name turn blue and the name bold; the row stays as it is.
            grid.ColumnDefinitions[0].Width = new GridLength(0); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) }); Grid.SetColumn(box, 3); box.HorizontalAlignment = HorizontalAlignment.Right;
        }
        grid.Children.Add(box);

        var title = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = selected && panel ? FontWeights.Bold : lit ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, selected && panel || lit ? "FilterSelectedTextBrush" : "TextBrush");
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        var countText = new TextBlock
        {
            Text = count.ToString(),
            FontSize = 12,
            MinWidth = 20,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 2, 0),
            Opacity = !RuntimeFeatureSwitches.PanelLayout && !selected && count == 0 ? 0.48 : 1.0
        };
        countText.SetResourceReference(TextBlock.ForegroundProperty, lit ? "FilterSelectedTextBrush" : "MutedBrush");
        Grid.SetColumn(countText, 2);
        grid.Children.Add(countText);

        var button = new Button
        {
            Content = grid,
            Style = (Style)FindResource("FolderMenuRow"),
            Height = 34,
            ToolTip = tooltip,
            Tag = lit ? "Selected" : null
        };
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetItemStatus(button, selected ? "已选择" : "未选择");
        if (RuntimeFeatureSwitches.PanelLayout) { button.Padding = new Thickness(MenuWordsIn, 0, MenuWordsIn, 0); button.MinHeight = button.Height = MenuRow; button.Margin = default; }
        button.Click += (_, _) => click();
        return button;
    }

    private static FrameworkElement BuildSelectionIndicator(bool selected, bool ring = false)
    {
        var box = new SmoothBorder
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(ring ? 8 : 4),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        if (selected)
        {
            box.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            box.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            var check = new Path
            {
                Data = CheckboxCheckGeometry,
                StrokeThickness = 1.75,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 10,
                Height = 9,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            check.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
            box.Child = check;
            if (ring) { var dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; dot.SetResourceReference(Shape.FillProperty, "OnAccentBrush"); box.Child = dot; }
        }
        else
        {
            box.Background = Brushes.Transparent;
            box.SetResourceReference(Border.BorderBrushProperty, "MutedBrush");
            box.Opacity = 0.58;
        }
        return box;
    }

    private Button BuildPopupActionRow(string iconGlyph, string label, Action click)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new TextBlock
        {
            Text = iconGlyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13.5,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        grid.Children.Add(icon);
        if (RuntimeFeatureSwitches.PanelLayout)
        {
            // Words alone; its name begins on the line of the others.
            grid.ColumnDefinitions[0].Width = new GridLength(0); icon.Visibility = Visibility.Collapsed;
        }

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var button = new Button
        {
            Content = grid,
            Style = (Style)FindResource("FolderMenuRow"),
            Height = 34
        };
        AutomationProperties.SetName(button, label);
        if (RuntimeFeatureSwitches.PanelLayout) { button.Padding = new Thickness(MenuWordsIn, 0, MenuWordsIn, 0); button.MinHeight = button.Height = MenuRow; button.Margin = default; }
        button.Click += (_, _) => click();
        return button;
    }

    private Border PopupDivider()
    {
        var divider = new SmoothBorder { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
        divider.SetResourceReference(Border.BackgroundProperty, "MenuDividerBrush");
        return divider;
    }

    private (int Total, int Clipboard, Dictionary<string, int> ByFolder) ComputeScopeCounts(IReadOnlyList<HistoryFolderFilter.FolderOption> options)
    {
        var byFolder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int clipboard = 0;
        var items = Store.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var owner = HistoryFolderFilter.ResolveOwner(items[i], options);
            if (owner is null) clipboard++;
            else byFolder[owner.Key] = byFolder.TryGetValue(owner.Key, out int c) ? c + 1 : 1;
        }
        return (items.Count, clipboard, byFolder);
    }

    private static string BuildSelectionTooltip(IReadOnlyList<string> active, IReadOnlyList<HistoryFolderFilter.FolderOption> options)
    {
        var labels = new List<string>(active.Count);
        foreach (string key in active)
        {
            if (string.Equals(key, HistoryFolderFilter.ClipboardOnly, StringComparison.OrdinalIgnoreCase))
                labels.Add("仅剪贴板");
            else
            {
                var match = options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase));
                labels.Add(match?.Label ?? key);
            }
        }
        return string.Join("、", labels);
    }

    private void ClearFolderFilter() => ApplyFolderFilterSelection(new List<string>());

    private void ToggleFolderScope(string key)
    {
        var options = CurrentFolderOptions();
        var next = new List<string>(ActiveFolderFilterKeys(options));
        int existing = next.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) next.RemoveAt(existing);
        else next.Add(key);
        // "Only the clipboard" and a folder cannot both be meant.
        if (RuntimeFeatureSwitches.PanelLayout && key != HistoryFolderFilter.ClipboardOnly) next.RemoveAll(one => string.Equals(one, HistoryFolderFilter.ClipboardOnly, StringComparison.OrdinalIgnoreCase));
        ApplyFolderFilterSelection(next);
    }

    internal void ApplyFolderFilterSelection(List<string> nextSelection)
    {
        var options = CurrentFolderOptions();
        var normalized = HistoryFolderFilter.NormalizeSelection(nextSelection, options);
        var previous = HistoryFolderFilter.NormalizeSelection(Store.Settings.HistoryFolderFilters, options);
        if (normalized.Count == previous.Count && normalized.SequenceEqual(previous, StringComparer.OrdinalIgnoreCase)) return;
        rowLayoutTransition.CaptureCrossfade(HistoryList, HistoryExitLayer);
        Store.Settings.HistoryFolderFilters = normalized;
        Store.SaveSettings();
        suppressViewportCompensation = false;
        resetScroll = true;
        resetFilterContainers = true;
        RefreshFolderFilterUi();
        Refresh();
    }
}
