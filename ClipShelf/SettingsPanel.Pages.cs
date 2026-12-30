using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Settings for the narrow panel layout: a short list of categories, each opening its own page.
/// It regroups the sections Build() made, so every control, name and handler stays the same.
/// The classic window keeps its single scrolling page.
/// </summary>
public sealed partial class SettingsPanel
{
    /// <summary>A category with few settings opens in place (Fold); only a long one has a page of its own (Summary).</summary>
    private sealed record Page(string Title, StackPanel Content, Fold Fold);
    private readonly List<Page> pages = new();
    private StackPanel? home;
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private void BuildPanelStyleChoice(StackPanel appearance)
    {
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        var card = Card(appearance);
        card.Children.Add(Label("列表样式", ""));
        var row = new UniformGridCompat(PanelStyle.All.Length) { Margin = new Thickness(0, 12, 0, 0) };
        for (int index = 0; index < PanelStyle.All.Length; index++)
        {
            string style = PanelStyle.All[index];
            var content = new StackPanel();
            content.Children.Add(StyleSketch(style));
            content.Children.Add(new TextBlock { Text = PanelStyle.Label(style), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
            var button = Button(content, () => { owner.ChoosePanelStyle(style); RefreshSummaries(); });
            if (Simple) button.Tag = "Segment"; // In one track with the block, as every choice.
            button.Name = "PanelStyle" + style; button.Padding = new Thickness(8, 12, 8, 8); button.Margin = Simple ? default : new Thickness(index == 0 ? 0 : 4, 0, index == PanelStyle.All.Length - 1 ? 0 : 4, 0);
            AutomationProperties.SetName(button, "列表样式：" + PanelStyle.Label(style));
            appearanceChoices.Add((button, () => PanelStyle.Normalize(S.PanelStyle) == style));
            row.Children.Add(button);
        }
        if (Simple) row.Margin = default;
        card.Children.Add(Simple ? SegmentTrack(row) : row);
        if (!Simple) return;
        var look = Card(appearance);
        look.Children.Add(TuningRow("字号", PanelTuning.SizeSteps, now => now.BodySize, (now, value) => now with { BodySize = value }));
        look.Children.Add(TuningRow("圆角", PanelTuning.RadiusSteps, now => now.Radius, (now, value) => now with { Radius = value }));
        look.Children.Add(TuningRow("顶栏玻璃", PanelTuning.Glasses, now => now.Glass, (now, value) => now with { Glass = value }));
        look.Children.Add(TuningRow("筛选样式", PanelTuning.Filters, now => now.Filter, (now, value) => now with { Filter = value }));
        Explain(look, "", "主窗口第一行“全部、文本、文件……”的样子。");
        look.Children.Add(TuningRow("选择样式", PanelTuning.Filters, now => now.Choice, (now, value) => now with { Choice = value }));
        Explain(look, "", "设置里几个选一个时的样子，这一行和上面的列表样式也是。");
    }

    private readonly List<Action> tuningShown = new();
    private Grid TuningRow(string label, (double Value, string Label)[] steps, Func<PanelTuning, double> read, Func<PanelTuning, double, PanelTuning> write) =>
        TuningRow(label, steps.Select(step => (step.Label, step.Label)).ToArray(), now => PanelTuning.Nearest(steps, read(now)), (now, name) => write(now, steps.First(step => step.Label == name).Value));
    /// <summary>A look that is chosen here and on the experiment board alike; whichever changes it, both show it.</summary>
    private Grid TuningRow(string label, (string Value, string Label)[] options, Func<PanelTuning, string> read, Func<PanelTuning, string, PanelTuning> write)
    {
        var row = SegmentRow(label, options.Select(option => option.Label).ToArray(), options.Select(option => option.Value).ToArray(), () => read(owner.Tuning), value => owner.ChoosePanelTuning(write(owner.Tuning, value)));
        tuningShown.Add(refreshControls[^1]); return row;
    }

    /// <summary>A tiny drawing of the look, in the theme's own colours.</summary>
    private static UIElement StyleSketch(string style)
    {
        static Border Bar(double width, double height, string brush, double radius = 2, double gap = 0)
        {
            var bar = new SmoothBorder { Width = width, Height = height, CornerRadius = new CornerRadius(radius), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, gap, 0, 0) };
            bar.SetResourceReference(Border.BackgroundProperty, brush); if (brush == "MutedBrush") bar.Opacity = .4; /* Seen on grey, white and blue grounds alike. */ return bar;
        }
        var lines = new StackPanel { Width = 72, Height = 52 };
        if (style == PanelStyle.Cards)
            for (int index = 0; index < 3; index++) lines.Children.Add(Bar(72, 14, "MutedBrush", 4, index == 0 ? 0 : 5));
        else
        {
            lines.Children.Add(Bar(18, 3, "TextBrush", 1, 3)); lines.Children.Add(Bar(72, 1, "MutedBrush", 0, 3));
            for (int index = 0; index < 4; index++) lines.Children.Add(Bar(new double[] { 60, 46, 66, 38 }[index], 4, "MutedBrush", 2, 6));
        }
        return lines;
    }

    private void BuildPages()
    {
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        var sections = body.Children.OfType<StackPanel>().ToDictionary(TitleOf);
        body.Children.Clear();
        Focusable = true; IsTabStop = false; FocusVisualStyle = null; // Takes the keyboard when typing ends.
        AddHandler(MouseDownEvent, new MouseButtonEventHandler((_, e) => { if (!(System.Windows.Input.Keyboard.FocusedElement is TextBox typed && typed.IsMouseOver)) EndTyping(); }), true);
        ShareControlLook((DockPanel)Content);
        home = new StackPanel { Name = "SettingsHome", Margin = new Thickness(-8, 4, -8, 0) };
        // Text sizes and corners are the ones chosen for the panel.
        SetResourceReference(FontSizeProperty, "PanelBodySize");
        ((SmoothScrollViewer)body.Parent).Loaded += (sender, _) =>
        {
            // The scroll bar lies in the right margin, so a long page keeps the same edge as a short one.
            if (((Control)sender).Template.FindName("PART_ScrollContentPresenter", (Control)sender) is UIElement content) Grid.SetColumnSpan(content, 2);
        };
        choiceHover = new BrushAlias(Resources, "FilterHoverBrush", "PanelRowHoverBrush"); pictureHover = new BrushAlias(pictureLook, "SettingsHoverBrush", "PanelRowHoverBrush"); home.Children.Add(choiceHover); home.Children.Add(pictureHover);
        home.SetResourceReference(System.Windows.Documents.TextElement.FontWeightProperty, "PanelBodyWeight"); // The names of the settings read like the names of the records.
        body.Children.Add(home);
        static string OnOff(bool value) => value ? "开" : "关";
        // How it is used every day, then where records come from, then upkeep.
        AddInline("外观", "\uE790", () => $"{PanelStyle.Label(S.PanelStyle)} · {(S.Theme == "Light" ? "浅色" : S.Theme == "Dark" ? "深色" : "跟随系统")}", "外观");
        AddInline("记录与选择", "\uE81C", () => S.HistoryEnabled ? "" : "已暂停", "历史与选择");
        AddInline("窗口与启动", "\uE737", () => "", "窗口", "启动与托盘");
        AddInline("快捷键设置", "\uE765", () => "", "快捷键");
        AddInline("监听文件夹", "\uE8B7", () => S.WatchScreenshots ? $"{S.EffectiveWatchedFolders().Count} 个" : "关", "监听文件夹");
        AddInline("互传与同步", "\uE895", () => OnOff(S.SyncEnabled || S.PhoneLinkEnabled), "同步");
        AddInline("数据与清理", "\uE74D", () => "", "数据管理", "缓存清理", "清理旧历史（可选）");
        AddInline("更新与检查", "\uE896", () => WindowsUpdateService.CurrentVersion.ToString(), "版本与更新");
        if (RuntimeFeatureSwitches.OpenLabOnStart)
        {
            var lab = Entry("界面调试面板", "\uE9E9");
            lab.Name = "OpenLabButton"; lab.Click += (_, _) => owner.OpenLabWindow();
            home.Children.Add(lab);
        }
        // A section added later without a page would otherwise vanish without a trace.
        if (sections.Count > 0) throw new InvalidOperationException("Settings sections without a page: " + string.Join("、", sections.Keys));

        var header = (Grid)SettingsHeaderElement!;
        var pageTitle = header.Children.OfType<TextBlock>().First(); pageTitle.FontSize = 16; Grid.SetColumn(pageTitle, 1); pageTitle.Margin = new Thickness(8, 0, 0, 0); // With the 8 of the row this is the 16 key line.
        doneButton.Style = (Style)owner.FindResource("PanelDoneButton"); doneButton.Tag = "DoneCaption"; // A green tick: settings are finished, not thrown away.
        var tick = new HeavySign("\uE73E") { RenderTransform = new TranslateTransform(2, 0) /* the sign ends short of its box */ }; System.Windows.Documents.TextElement.SetFontSize(tick, 16); doneButton.Content = tick;
        doneButton.MinWidth = 0; doneButton.Padding = new Thickness(0);
        AutomationProperties.SetName(doneButton, "完成"); doneButton.ToolTip = "完成";
        doneButton.Width = doneButton.Height = doneButton.MinHeight = 32; doneButton.FontFamily = IconFont; doneButton.FontSize = 12; doneButton.BorderThickness = new Thickness(0); doneButton.VerticalAlignment = VerticalAlignment.Center;
        // Back to the top, beside the tick, once there is a way back; the same key as the main list's.
        var up = new Button { Name = "SettingsTopButton", Style = (Style)owner.FindResource("ToolbarButton"), ToolTip = "回到顶部", Margin = new Thickness(0) }; AutomationProperties.SetName(up, "回到顶部"); MainWindow.StylePanelButton(up);
        up.FontSize = 14 * RowActionStrip.Evenness("\uE898"); up.SetResourceReference(ForegroundProperty, "MutedBrush"); up.MouseEnter += (_, _) => up.SetResourceReference(ForegroundProperty, "TextBrush"); up.MouseLeave += (_, _) => up.SetResourceReference(ForegroundProperty, "MutedBrush");
        up.Content = new HeavySign("\uE898"); System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(up, true);
        up.Click += (_, _) => { var page = (SmoothScrollViewer)body.Parent; if (!MotionPolicy.Allows(MotionDomain.SharedIndicator) || !page.GlideToTop()) page.ScrollToTop(); };
        toTop = new SmoothBorder { Child = up, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(toTop, 1); header.Children.Add(toTop); PanelMotion.Present([toTop], false, rises: true);
        foreach (var page in pages) FoldLongNotes(page.Content);
        foreach (var page in pages) SpaceGroups(page.Content);
        ApplyPanelLook();
        ResetPages();

        void AddInline(string title, string glyph, Func<string> describe, params string[] titles)
        {
            var fold = AddFold(home!, title, describe, glyph: glyph); fold.Whole.Margin = new Thickness(8, 0, 8, 0); fold.Reach(12); // Its card reaches 4 past the cards inside it; the words stay on the key line.
            fold.Head.MinHeight = 44; if (((Grid)fold.Head.Content).Children[0] is TextBlock sign) sign.Width = 30;
            var content = Gather(titles); fold.Inner.Children.Add(content); AsLesser(content);
            // The ground has its own room below; the last group brings no more.
            if (Inside<Border>(content).LastOrDefault(border => border.Name == "SettingsGroupCard") is { } end) end.Margin = new Thickness(0);
            pages.Add(new Page(title, content, fold)); fold.Head.Click += (_, _) => { if (!fold.Opened()) DropAskings(); }; // Folded away, a question is not left open.
        }

        StackPanel Gather(string[] titles)
        {
            var content = new StackPanel();
            foreach (string name in titles)
            {
                if (!sections.Remove(name, out var section)) throw new InvalidOperationException("Settings section not found: " + name);
                if (content.Children.Count == 0) section.Margin = new Thickness(0);
                // The page carries the name and the rows speak for themselves.
                if (section.Children[0] is DockPanel row) row.Visibility = Visibility.Collapsed;
                content.Children.Add(section);
            }
            return content;
        }

        Button Entry(string title, string glyph)
        {
            var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Width = 30, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var chevron = new TextBlock { Text = "\uE76C", FontFamily = IconFont, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
            chevron.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var line = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(chevron, Dock.Right);
            var name2 = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }; name2.SetResourceReference(TextBlock.FontSizeProperty, "PanelBodySize"); DockPanel.SetDock(name2, Dock.Left);
            foreach (UIElement part in new UIElement[] { icon, chevron, name2 }) line.Children.Add(part);
            var entry = new Button { Content = line, Style = (Style)owner.FindResource("FolderMenuRow"), Height = 44, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0) };
            AutomationProperties.SetName(entry, title);
            return entry;
        }
    }

    private static string TitleOf(StackPanel section) => section.Children.OfType<DockPanel>().First().Children.OfType<TextBlock>().First().Text;

    private static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in Inside<T>(child)) yield return nested;
        }
    }

    /// <summary>A note stays close to the control it explains and clear of the next one.</summary>
    private static void SpaceGroups(DependencyObject page)
    {
        static bool IsNote(object element) => element is TextBlock { FontSize: 12 };
        foreach (var group in Inside<Border>(page).Where(border => border.Name == "SettingsGroupCard").Select(border => (StackPanel)border.Child))
            for (int index = 1; index < group.Children.Count; index++)
            {
                if (group.Children[index] is not FrameworkElement element) continue;
                object before = group.Children[index - 1];
                // The room belongs to the note, so a note that is hidden leaves no gap behind.
                if (IsNote(before) && !IsNote(element)) { var note = (FrameworkElement)before; var room = note.Margin; note.Margin = new Thickness(room.Left, room.Top, room.Right, room.Bottom + 8); }
                if (!IsNote(element)) continue;
                // A line is 36 high with its words in the middle. Taken back, that slack leaves the note right under the words it explains.
                bool line = before is CheckBox || before is Grid row && !Inside<Button>(row).Any();
                if (Simple && line) { element.Margin = new Thickness(element.Margin.Left, -8, element.Margin.Right, element.Margin.Bottom); continue; }
                if (!(before is Button || before is StackPanel)) continue;
                var margin = element.Margin; element.Margin = new Thickness(margin.Left, margin.Top + 4, margin.Right, margin.Bottom);
            }
    }

    /// <summary>Explanations longer than two lines show their start; a click shows the rest.</summary>
    private static void FoldLongNotes(DependencyObject page)
    {
        foreach (var note in Inside<TextBlock>(page).Where(text => text is { FontSize: 12, TextWrapping: TextWrapping.Wrap, Name: "" } && text.Text.Length > 52 && text.MinHeight == 0).ToArray())
        {
            string full = note.Text;
            note.MaxHeight = 38; note.TextTrimming = TextTrimming.CharacterEllipsis; note.Cursor = Cursors.Hand;
            note.ToolTip = "点击展开说明";
            note.MouseLeftButtonUp += (_, _) =>
            {
                bool open = double.IsPositiveInfinity(note.MaxHeight);
                note.MaxHeight = open ? 38 : double.PositiveInfinity; note.ToolTip = open ? "点击展开说明" : "点击收起说明";
            };
            AutomationProperties.SetName(note, full);
        }
    }


    /// <summary>Settings follow the corners, the glass and the controls chosen for the panel.</summary>
    internal void ApplyPanelLook()
    {
        if (home is null) return;
        double radius = Math.Min(owner.Tuning.Radius, 16);
        Resources["InputPadding"] = new Thickness(4, 3, 4, 3); // Counted twice by the text box; as tall as the buttons beside it.
        Resources["CardCorners"] = new CornerRadius(radius); Resources["ControlCorners"] = Resources["CaptionButtonCorners"] = new CornerRadius(Math.Min(radius, 14)); FitSegments();
        double round = owner.Tuning.Switch == "Capsule" ? 10 : Math.Min(radius, 10); Resources["ToggleCorners"] = new CornerRadius(round); Resources["ToggleKnobRadius"] = Math.Max(0, round - 2);
        foreach (var (button, danger, plain) in framed) PanelButtonLook.Dress(button, owner.Tuning.Button, danger, plain);
        glass?.SetLook(owner.SettingsGround, owner.Tuning.GlassLook.Blur, owner.Tuning.GlassLook.Tint);
        LayGrounds(); foreach (var show in tuningShown) show();
        foreach (var page in pages)
        {
            // The options already lie on the fold's ground.
            foreach (var (card, index) in Inside<Border>(page.Content).Where(border => border.Name == "SettingsGroupCard").Select((card, index) => (card, index)))
            {
                // Rows lie straight on the ground, a hairline between groups.
                bool line = index > 0;
                card.BorderThickness = new Thickness(0, line ? 1 : 0, 0, 0); card.CornerRadius = new CornerRadius(0);
                card.Padding = new Thickness(0, line ? 12 : 0, 0, 0);
                card.Background = Brushes.Transparent;
            }
        }
    }

    private void RefreshSummaries() => RefreshFolds();

    /// <summary>Settings always open on the list of categories, all of them closed.</summary>
    internal void ResetPages()
    {
        if (home is null) return;
        DropAskings(); foreach (var fold in folds) fold.Open(false);
        RefreshSummaries(); ((ScrollViewer)body.Parent).ScrollToTop();
    }

    /// <summary>Has the controls of a closed category made, unseen.</summary>
    internal void WarmPage(int index, Action measure)
    {
        var page = pages[index]; var parts = folds.Where(fold => fold == page.Fold || Holds(page.Content, fold.Whole)).ToArray();
        foreach (var fold in parts) fold.Warm(true); try { measure(); } finally { foreach (var fold in parts) fold.Warm(false); }
    }

    /// <summary>Opens one category, the others closed, and brings it into view.</summary>
    internal void ShowPage(string title)
    {
        ResetPages(); var fold = pages.Single(page => page.Title == title).Fold; fold.Open(true); KeepInView(fold.Whole);
    }
    internal IReadOnlyList<string> PageTitles => pages.Select(page => page.Title).ToArray();
    internal string? PageTitle => pages.FirstOrDefault(page => page.Fold.Opened())?.Title;
}
