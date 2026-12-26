using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClipShelf;

public sealed partial class SettingsPanel : UserControl
{
    private const string ShortcutHelpText = "↑↓ 选择 · Space 预览 · Ctrl+A 全选 · Ctrl+C 复制\n预览支持文本、常见文本文件、图片、PDF / DOCX / PPTX 及 XLSX / XLSM；不需要 Office。预览文本时 Ctrl+F 查找、F3 前后跳转，并可切换换行与行号。↑↓ 逐条切换记录，←→ 翻文档页或切换工作表，Home/End 跳文档首末页；图片及分页文档可用 Ctrl+滚轮缩放，表格不支持缩放。Space/Esc 关闭，普通滚轮滚动内容。\nDelete 删除 · Ctrl+Z 撤销 · Shift+F10 菜单 · Ctrl+F 搜索\n复制后，在需要输入的位置按 Ctrl+V 粘贴；ClipShelf 不自动切换应用。";
    private readonly MainWindow owner;
    private AppSettings S => owner.Store.Settings;
    private readonly StackPanel body = new() { Margin = new Thickness(16, 4, 16, 20) };
    private readonly List<(Button Button, Func<bool> Selected)> appearanceChoices = new();
    private readonly List<Action> refreshControls = new();
    internal Button DoneButton => doneButton;
    private bool refreshingControls, restoringFocus;
    private readonly Button doneButton;
    internal FrameworkElement? SettingsHeaderElement { get; private set; }
    internal Button? ShortcutHelpButton { get; private set; }
    internal Popup? ShortcutHelpPopup { get; private set; }
    public SettingsPanel(MainWindow owner)
    {
        this.owner = owner;
        body.SetResourceReference(MarginProperty, "SettingsBodyMargin");
        body.SetResourceReference(MaxWidthProperty, "SettingsContentMaxWidth");
        body.RequestBringIntoView += (_, e) => { if (restoringFocus) e.Handled = true; };
        SetResourceReference(ForegroundProperty, "TextBrush");
        if (Simple) { Resources[typeof(ComboBox)] = Application.Current.FindResource("PanelCombo"); Resources[typeof(TextBox)] = Application.Current.FindResource("PanelInput"); }
        var root = new DockPanel();
        var header = new Grid { Name = "SettingsHeader" };
        header.SetResourceReference(MarginProperty, "SettingsHeaderMargin");
        header.SetResourceReference(MaxWidthProperty, "SettingsContentMaxWidth");
        SettingsHeaderElement = header;
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "设置", FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        doneButton = Button("完成", owner.CloseSettings); doneButton.MinWidth = 76; doneButton.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(doneButton, true);
        Grid.SetColumn(doneButton, 2); header.Children.Add(doneButton);
        var scroller = new SmoothScrollViewer { Name = "SettingsScroller", Content = body };
        if (Simple) root.Children.Add(LayUnderGlass(header, scroller));
        else { DockPanel.SetDock(header, Dock.Top); root.Children.Add(header); root.Children.Add(scroller); }
        Content = root;
        Build();
        BuildPages();
    }
    private void Build()
    {
        var updates = Card(Section("版本与更新"));
        if (!Simple) updates.Children.Add(Label($"ClipShelf for Windows {WindowsUpdateService.CurrentVersion}", "检查开发者在 GitHub 发布的 Windows 新版（含体验版）。不会自动下载或安装。"));
        var updateStatus = Note(owner.UpdateStatus);
        updateStatus.MinHeight = 36; HideWhen(updateStatus, "点击检查更新，查看是否有新版。"); if (!Simple) updates.Children.Add(updateStatus);
        var updateButton = Button(owner.UpdateActionLabel, () => owner.RunUpdateAction());
        updateButton.Name = "CheckForUpdatesButton";
        updateButton.HorizontalAlignment = HorizontalAlignment.Left; Framed(updateButton);
        if (Simple) { updates.Children.Add(Row("ClipShelf " + WindowsUpdateService.CurrentVersion, updateButton)); updates.Children.Add(updateStatus); } else updates.Children.Add(updateButton);
        void RefreshUpdate() { updateStatus.Text = owner.UpdateStatus; updateButton.Content = owner.UpdateActionLabel; updateButton.IsEnabled = !owner.UpdateInstalling; }
        Loaded += (_, _) => { owner.UpdateChanged += RefreshUpdate; RefreshUpdate(); };
        Unloaded += (_, _) => owner.UpdateChanged -= RefreshUpdate;
        if (!Simple) updates.Children.Add(Note("下载后校验完整性，备份历史和设置，再重启完成覆盖安装。"));
        var appearance = Section("外观");
        var themeCard = Card(appearance);
        themeCard.Children.Add(Label("应用主题", "选择浅色、深色，或与 Windows 保持一致。"));
        var modes = new[] { "System", "Light", "Dark" }; var labels = new[] { "跟随系统", "浅色", "深色" };
        var segments = new UniformGridCompat(3);
        for (int i = 0; i < 3; i++) { string mode = modes[i]; var b = Button(labels[i], () => { S.Theme = mode; owner.ApplyPreferences(appearanceOnly: true); RefreshChoiceHighlights(); }); if (Simple) { b.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); b.FontWeight = FontWeights.Normal; } b.Margin = Simple ? default : new Thickness(i == 0 ? 0 : 6, 12, 0, 0); if (Simple) { b.MinHeight = 28; b.Tag = "Segment"; } appearanceChoices.Add((b, () => S.Theme == mode)); segments.Children.Add(b); }
        themeCard.Children.Add(Simple ? SegmentTrack(segments) : segments);
        BuildPanelStyleChoice(appearance);


        BuildFolderSection();

        var historySection = Section("历史与选择");
        var history = Card(historySection);
        history.Children.Add(Toggle(Say("记录文本、文件和图片复制历史", "记录复制历史"), () => S.HistoryEnabled, value => { S.HistoryEnabled = value; Changed(); }));
        Explain(history, "默认只保存在本机。开启同步后，仅与已配对设备交换新增文本。", "默认只保存在这台电脑。关掉后不再收新内容，已有的记录还在。");
        var selectionCard = Simple ? history : Card(historySection);
        var repeatClick = Toggle(Say("再次点击已选记录时取消选中", "再次点击取消选中"), () => S.DeselectOnRepeatedClick,
            value => { S.DeselectOnRepeatedClick = value; owner.Store.SaveSettings(); });
        repeatClick.Name = "DeselectOnRepeatedClickToggle";
        selectionCard.Children.Add(repeatClick);
        Explain(selectionCard, "仅作用于单条选择；Ctrl / Shift 多选和拖选不受影响。", "只在选中一条时有效，多选不受影响。");
        var multiSelectOrder = ChoiceRow("多选复制顺序",
            new[] { Say("按选中顺序", "按选中"), Say("列表顺序（从新到旧）", "从新到旧"), Say("时间正序（从旧到新）", "从旧到新") },
            new[] { MultiSelectOrder.Selection, MultiSelectOrder.NewestFirst, MultiSelectOrder.OldestFirst },
            () => MultiSelectOrder.Normalize(S.MultiSelectOrder),
            value => { S.MultiSelectOrder = MultiSelectOrder.Normalize(value); owner.Store.SaveSettings(); owner.RefreshSelectionPresentation(); });
        if (multiSelectOrder.Children.OfType<ComboBox>().FirstOrDefault() is { } orderCombo)
            orderCombo.Name = "MultiSelectOrderCombo";
        selectionCard.Children.Add(multiSelectOrder);
        Explain(selectionCard, "按选中顺序时，Ctrl 点击按先后累加，Shift 或拖选按起点到终点方向排列；多选时会在行上显示 1、2、3 序号。", "“按选中”就是先点的排前面，多选时记录上会标 1、2、3。");
        if (Simple)
        {
            selectionCard.Children.Add(TuningRow("拖选提示位置", PanelTuning.DragHints, now => now.DragHint, (now, value) => now with { DragHint = value }));
            Explain(selectionCard, "", "跟随方向：往上拖选时，“已选几条”显示在顶栏第二行中间，往下拖时在底部。其他提示一直在底部。");
            selectionCard.Children.Add(TuningRow("功能键出现", PanelTuning.DwellSteps, now => now.Dwell, (now, value) => now with { Dwell = value }));
            Explain(selectionCard, "", "指针停在记录上多久才出现预览、收藏这些键。选中的记录总是立即出现。");
            selectionCard.Children.Add(TuningRow("功能键动画", PanelTuning.RowKeyWays, now => now.RowKeys, (now, value) => now with { RowKeys = value }));
            Explain(selectionCard, "", "记录上的收藏、置顶、预览、复制、删除怎样出现和消失：从右边滑出，或在原位淡入淡出。");
            selectionCard.Children.Add(Toggle("总功能键只在多选时出现", () => owner.Tuning.KeysWhenSeveral, value => owner.ChoosePanelTuning(owner.Tuning with { KeysWhenSeveral = value })));
            Explain(selectionCard, "", "总功能键是顶栏第二行的收藏、置顶、预览、复制、删除。关掉后一直显示，没有选中记录时是灰的。");
        }
        if (!Simple) selectionCard.Children.Add(Note("行内按钮操作当前记录；顶部工具栏操作选中的记录。"));
        var historyButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var files = Button(Say("显示历史文件", "打开历史文件夹"), () => Reveal(owner.Store.DirectoryPath)); historyButtons.Children.Add(files);
        AsRow(files, "\uE8A7");
        if (Simple) BuildClearing(historyButtons);
        else { var clear = Button("清空全部历史…", owner.ConfirmClearHistory); clear.Margin = new Thickness(8, 0, 0, 0); historyButtons.Children.Add(clear); }

        var keys = Card(Section("快捷键", Simple ? null : ShortcutHelpText));
        keys.Children.Add(ShortcutRow("全局呼出", () => S.GlobalHotKey, value => {
            if (!ValidateShortcut(value, S.ClearSelectionHotKey, S.PinHotKey, S.SearchHotKey)) return false;
            if (owner.Integration is not null && !owner.Integration.RegisterHotKey(value)) { Complain(owner.Integration.LastHotKeyError ?? "这个快捷键已被占用。", "被别的应用占用了，换一个组合。"); return false; }
            S.GlobalHotKey = value; owner.Store.SaveSettings(); return true;
        }));
        keys.Children.Add(ShortcutRow("取消选择", () => S.ClearSelectionHotKey, value => { if (!ValidateShortcut(value, S.GlobalHotKey, S.PinHotKey, S.SearchHotKey)) return false; S.ClearSelectionHotKey = value; owner.Store.SaveSettings(); return true; }));
        keys.Children.Add(ShortcutRow("置顶选中记录", () => S.PinHotKey, value => { if (!ValidateShortcut(value, S.GlobalHotKey, S.ClearSelectionHotKey, S.SearchHotKey)) return false; S.PinHotKey = value; owner.Store.SaveSettings(); return true; }));
        // Ctrl+F is the standard search shortcut and stays available here although other commands may not take it.
        keys.Children.Add(ShortcutRow("搜索", () => S.SearchHotKey, value => {
            bool standard = HistoryShortcutPolicy.Normalize(value) == "CTRL+F";
            if (!standard && !ValidateShortcut(value, S.GlobalHotKey, S.ClearSelectionHotKey, S.PinHotKey)) return false;
            S.SearchHotKey = value; owner.Store.SaveSettings(); return true;
        }));
        if (Simple) BuildOtherKeys(keys); else keys.Children.Add(Note("点击右侧输入框，按下新的组合键。"));
        // The panel layout always readies the neighbouring records; it is not a choice worth asking for.
        if (!Simple)
        {
            var previewPerformance = Card(Section("快速预览性能"));
            previewPerformance.Children.Add(Toggle("预热相邻记录首屏（实验性）", () => S.PrewarmAdjacentPreview, value => { S.PrewarmAdjacentPreview = value; Changed(); }));
            Explain(previewPerformance, "默认关闭。开启后，当前预览稳定显示时会在后台准备相邻记录，可能增加短时内存和磁盘活动。");
        }

        BuildSyncSection();
        var windowCard = Card(Section("窗口"));
        var edgeDock = Toggle("挂边吸附", () => S.EdgeDockEnabled, value => { S.EdgeDockEnabled = value; Changed(); });
        edgeDock.Name = "EdgeDockToggle";
        windowCard.Children.Add(edgeDock);
        Explain(windowCard, "把窗口拖到屏幕的上、左、右边缘即可吸附。鼠标离开后自动收起，只留一条细边；指向细边即可展开。打开菜单、预览或设置时保持展开。拖离边缘即取消吸附。", "把窗口拖到屏幕上、左、右边缘就会吸附。鼠标离开后收成一条细条，指向细条就展开，拖离边缘就取消。");
        var startup = Card(Section("启动与托盘"));
        startup.Children.Add(Toggle(Say("开机时启动 ClipShelf", "开机启动"), () => S.LaunchAtLogin, value => { S.LaunchAtLogin = value; Changed(); }));
        if (Simple) startup.Children.Add(Below(SegmentRow("点叉号后", new[] { "只留托盘", "托盘和任务栏", "退出程序" }, new[] { "Tray", "Taskbar", "Exit" }, () => !S.CloseToTray ? "Exit" : S.CloseToTaskbar ? "Taskbar" : "Tray", value => { S.CloseToTray = value != "Exit"; S.CloseToTaskbar = value == "Taskbar"; Changed(); })));
        else startup.Children.Add(ChoiceRow("点击关闭按钮时", new[] { "最小化到托盘", "退出程序" }, new[] { "Tray", "Exit" }, () => S.CloseToTray ? "Tray" : "Exit", value => { S.CloseToTray = value == "Tray"; Changed(); }));
        Explain(startup, "托盘模式下继续记录；退出程序会停止记录。左键托盘图标可重新打开窗口。", "前两项都会继续记录。只留托盘：窗口从任务栏消失，点托盘图标打开。托盘和任务栏：两边都有图标，点哪个都能打开。退出程序：不再记录。");
        var data = Card(Section("数据管理"));
        var historyLimit = new TextBox { Name = "HistoryLimitInput", Text = S.MaxItems.ToString(), Width = 92, MaxLength = 5,
            HorizontalContentAlignment = HorizontalAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
        var historyLimitNote = Note(Say("允许 1–10000 条；调低后立即移除超出上限的最旧未置顶记录，不删除任何原文件。", "调低会移除最旧的，置顶和收藏除外"));
        void RefreshHistoryLimit() { if (!historyLimit.IsKeyboardFocusWithin) historyLimit.Text = S.MaxItems.ToString(); }
        void CommitHistoryLimit()
        {
            if (refreshingControls) return;
            if (!int.TryParse(historyLimit.Text, out int requested)) { historyLimit.Text = S.MaxItems.ToString(); return; }
            int removed = owner.Store.SetMaxItems(requested);
            historyLimit.Text = S.MaxItems.ToString();
            historyLimitNote.Text = removed > 0
                ? $"已移除 {removed} 条超出上限的旧记录；置顶记录和原文件保留。"
                : Say("允许 1–10000 条；置顶记录优先保留，不删除任何原文件。", "调低会移除最旧的，置顶和收藏除外");
        }
        AsPlainInput(historyLimit);
        historyLimit.PreviewTextInput += (_, e) => e.Handled = e.Text.Any(character => !char.IsDigit(character));
        historyLimit.LostKeyboardFocus += (_, _) => CommitHistoryLimit();
        historyLimit.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitHistoryLimit(); e.Handled = true; } };
        refreshControls.Add(RefreshHistoryLimit);
        data.Children.Add(Row(Say("本地历史上限", "最多保留条数"), historyLimit));
        if (Simple) Explain(data, "", "调低会移除最旧的，置顶和收藏除外，也不会删原文件。收藏的记录不占条数，“清空全部”也会留下它们。按 Ctrl+Z 可以撤销最近 10 批删除，清空全部或退出后就不行了。");
        data.Children.Add(HideWhen(historyLimitNote, "调低会移除最旧的，置顶和收藏除外"));
        data.Children.Add(historyButtons);
        if (!Simple) Explain(data, "Ctrl+Z 可撤销本次运行中最近 10 批删除。清空全部或退出后不再可撤销。");
        var cleanup = Card(Section("缓存清理"));
        if (!Simple) cleanup.Children.Add(Label("一键清理", "清理预览缓存、内存缩略图和过期更新下载包。不删除历史、置顶记录、原文件或备份。"));
        var cleanupStatus = Note(owner.CleanupStatus); cleanupStatus.MinHeight = 36; HideWhen(cleanupStatus, "仅清理可重新生成的缓存和超过一天的更新下载包。"); if (!Simple) cleanup.Children.Add(cleanupStatus);
        var cleanupButton = Button("一键清理", owner.RunCleanup);
        cleanupButton.Name = "CleanCacheButton"; cleanupButton.HorizontalAlignment = HorizontalAlignment.Left;
        cleanup.Children.Add(Simple ? Row("预览缓存", Framed(cleanupButton, danger: true)) : cleanupButton);
        Explain(cleanup, Say("清理后首次预览可能稍慢；正在使用的缓存会按需重新生成。", "清理预览缓存、内存缩略图和过期更新下载包。不删除历史、置顶记录、原文件或备份。"));
        if (Simple) cleanup.Children.Add(cleanupStatus);
        void RefreshCleanup() { cleanupStatus.Text = owner.CleanupStatus; cleanupButton.IsEnabled = !owner.CleanupRunning; cleanupButton.Content = owner.CleanupRunning ? "正在清理…" : Say("一键清理", "清理"); }
        Loaded += (_, _) => { owner.CleanupChanged += RefreshCleanup; RefreshCleanup(); };
        Unloaded += (_, _) => owner.CleanupChanged -= RefreshCleanup;
        var historyCleanup = Card(Section("清理旧历史（可选）"));
        if (Simple) BuildOldHistory(historyCleanup);
        else
        {
            historyCleanup.Children.Add(Note("只移除所选天数之前的未置顶记录，不删除原文件。不随缓存清理自动执行。"));
            int retentionDays = 30; ClipItem[]? confirmedItems = null;
            var historyStatus = Note("先查看待清理数量，再确认执行。可在本次运行中回到主列表按 Ctrl+Z 撤销。 ");
            var historyConfirm = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
            historyCleanup.Children.Add(ChoiceRow("保留最近", new[] { "7 天", "30 天", "90 天" }, new[] { "7", "30", "90" }, () => retentionDays.ToString(), value => { retentionDays = int.Parse(value); confirmedItems = null; historyConfirm.Visibility = Visibility.Collapsed; historyStatus.Text = "先查看待清理数量，再确认执行。"; }));
            historyCleanup.Children.Add(historyStatus);
            var inspectHistory = Button("查看待清理记录数量", () => {
                confirmedItems = owner.OldHistory(retentionDays);
                historyStatus.Text = confirmedItems.Length == 0 ? "没有符合条件的旧记录。" : $"将清理 {retentionDays} 天前的 {confirmedItems.Length} 条未置顶记录。置顶记录和原文件保留。";
                historyConfirm.Visibility = confirmedItems.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            });
            inspectHistory.HorizontalAlignment = HorizontalAlignment.Left; historyCleanup.Children.Add(inspectHistory);
            historyConfirm.Children.Add(Button("确认清理这些记录", () => {
                if (confirmedItems is null) return;
                int count = owner.CleanOldHistory(confirmedItems, retentionDays); confirmedItems = null;
                historyConfirm.Visibility = Visibility.Collapsed; historyStatus.Text = $"已清理 {count} 条旧记录。返回主列表按 Ctrl+Z 可撤销；退出程序后不可撤销。";
            }));
            var cancelHistory = Button("取消", () => { confirmedItems = null; historyConfirm.Visibility = Visibility.Collapsed; historyStatus.Text = "已取消，历史未改动。"; });
            cancelHistory.Margin = new Thickness(8, 0, 0, 0); historyConfirm.Children.Add(cancelHistory); historyCleanup.Children.Add(historyConfirm);
        }
        var about = new TextBlock { Text = $"ClipShelf for Windows {WindowsUpdateService.CurrentVersion}", FontSize = 12, Margin = new Thickness(0, Simple ? 24 : 20, 0, 0), TextWrapping = TextWrapping.Wrap };
        about.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); body.Children.Add(about);
        RefreshChoiceHighlights();
    }
    private void RefreshChoiceHighlights()
    {
        // Keep the active buttons and their keyboard focus instead of rebuilding the settings tree.
        foreach (var choice in appearanceChoices)
        {
            if (Simple) { ShowChoice(choice.Button, choice.Selected()); continue; }
            choice.Button.SetResourceReference(BackgroundProperty, choice.Selected() ? "SelectedBrush" : "SettingsControlBrush");
            choice.Button.SetResourceReference(BorderBrushProperty, choice.Selected() ? "AccentBrush" : "SettingsStrokeBrush");
            System.Windows.Automation.AutomationProperties.SetItemStatus(choice.Button, choice.Selected() ? "已选择" : "未选择");
        }
    }
    private void Changed() => owner.ApplyPreferences();
    internal void RefreshFromSettings()
    {
        refreshingControls = true;
        try { foreach (var refresh in refreshControls) refresh(); RefreshChoiceHighlights(); }
        finally { refreshingControls = false; }
    }
    internal bool RestoreFocusWithoutScrolling(UIElement control)
    {
        restoringFocus = true;
        try { return control.Focus(); }
        finally { restoringFocus = false; }
    }
    internal bool TryCloseShortcutHelp()
    {
        if (ShortcutHelpPopup?.IsOpen != true) return false;
        ShortcutHelpPopup.IsOpen = false;
        ShortcutHelpButton?.Focus();
        return true;
    }
    private bool ValidateShortcut(string value, params string[] otherShortcuts)
    {
        if (HistoryShortcutPolicy.IsReserved(value)) { Complain("这个组合用于标准编辑或窗口操作，请选择其它快捷键。", "这是编辑或窗口的常用组合，换一个。"); return false; }
        if (KeyMap.Taken(S, value) is { } mine) { Complain("这个组合已用于 ClipShelf 的其它操作，请选择不同的快捷键。", $"已经用在“{mine}”上，换一个。"); return false; }
        if (otherShortcuts.Any(other => HistoryShortcutPolicy.Normalize(other) == HistoryShortcutPolicy.Normalize(value)))
        { Complain("这个组合已用于 ClipShelf 的其它操作，请选择不同的快捷键。", "已经用在另一个操作上，换一个组合。"); return false; }
        return true;
    }
    private StackPanel Section(string title, string? help = null)
    {
        var section = new StackPanel();
        if (body.Children.Count > 0) section.SetResourceReference(MarginProperty, "SettingsSectionMargin");
        var titleRow = new DockPanel { Margin = new Thickness(2, 0, 0, 8), LastChildFill = false };
        var sectionTitle = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        sectionTitle.SetResourceReference(TextBlock.ForegroundProperty, "SectionTitleBrush"); titleRow.Children.Add(sectionTitle);
        if (help is not null)
        {
            var helpButton = Button("?", () => { });
            helpButton.Name = "ShortcutsHelpButton"; helpButton.MinWidth = 24; helpButton.MinHeight = 24;
            ShortcutHelpButton = helpButton;
            helpButton.Padding = new Thickness(0); helpButton.Margin = new Thickness(7, 0, 0, 0);
            AutomationProperties.SetName(helpButton, "查看快捷键说明");
            var helpText = Note(help); helpText.Margin = new Thickness(0); helpText.MaxWidth = 400;
            var surface = new SmoothBorder { Child = helpText, Padding = new Thickness(14, 12, 14, 12), MaxWidth = 430,
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Focusable = true };
            surface.SetResourceReference(Border.CornerRadiusProperty, "CardCorners");
            surface.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush");
            surface.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
            var popup = new Popup { Name = "ShortcutsHelpPopup", PlacementTarget = helpButton, Placement = PlacementMode.Bottom,
                VerticalOffset = 4, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, Child = surface };
            ShortcutHelpPopup = popup;
            void CloseHelp(KeyEventArgs e) { if (e.Key != Key.Escape || !popup.IsOpen) return; popup.IsOpen = false; helpButton.Focus(); e.Handled = true; }
            PopupToggle.Attach(helpButton, popup);
            helpButton.PreviewKeyDown += (_, e) => CloseHelp(e);
            surface.PreviewKeyDown += (_, e) => CloseHelp(e);
            popup.Opened += (_, _) => surface.Focus();
            DockPanel.SetDock(helpButton, Dock.Right); titleRow.Children.Add(helpButton); titleRow.Children.Add(popup);
        }
        section.Children.Add(titleRow); body.Children.Add(section); return section;
    }
    private static StackPanel Card(StackPanel section)
    {
        var content = new StackPanel();
        var card = new SmoothBorder { Name = "SettingsGroupCard", Child = content, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.PaddingProperty, "SettingsCardPadding");
        card.SetResourceReference(MarginProperty, "SettingsCardMargin");
        card.SetResourceReference(Border.CornerRadiusProperty, "CardCorners");
        card.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); card.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
        section.Children.Add(card); return content;
    }
    private static StackPanel Label(string title, string description)
    {
        if (Simple) { var caption = Caption(title); caption.Margin = new Thickness(0, 4, 0, 0); var alone = new StackPanel(); alone.Children.Add(caption); return alone; }
        var titleBlock = new TextBlock { Text = title, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
        titleBlock.SetResourceReference(TextBlock.FontSizeProperty, "SettingsLabelFontSize");
        var label = new StackPanel(); label.Children.Add(titleBlock); if (!Simple) label.Children.Add(Note(description)); return label;
    }
    private static TextBlock Note(string text)
    { var note = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 4, 0, 0) }; note.SetResourceReference(TextBlock.ForegroundProperty, "SettingsSecondaryBrush"); return note; }
    private static Button Button(object content, Action click)
    { var b = new Button { Content = content, Style = (Style)Application.Current.FindResource("SettingsButton") }; b.Click += (_, _) => click(); return b; }
    internal static void MoveToggleKnob(CheckBox b, bool animate)
    {
        if (!b.IsLoaded || b.Template is null) return;
        if (b.Template.FindName("knob", b) is not FrameworkElement knob || knob.RenderTransform is not TranslateTransform shift) return;
        if (shift.IsFrozen) { shift = shift.Clone(); knob.RenderTransform = shift; }
        double target = b.IsChecked == true ? 20 : 0, size = knob.Height;
        double from = shift.X;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        if (animate && b.IsVisible && MotionPolicy.Allows(MotionDomain.MicroInteraction))
            MotionDriver.Current.Animate(knob, "toggle-x", from, target, MotionTokens.Toggle, Apply);
        else { MotionDriver.Current.Cancel(knob, "toggle-x"); Apply(target); }
        void Apply(double value)
        {
            // Bold dev motion: the knob stretches mid-way, centred on its path. At either end it is its normal size.
            double extra = RuntimeFeatureSwitches.BoldMotion ? MotionTokens.KnobStretch * Math.Sin(Math.PI * Math.Clamp(value / 20, 0, 1)) : 0;
            if (Math.Abs(knob.Width - size - extra) > .001) knob.Width = size + extra;
            shift.X = value - extra / 2;
        }
    }
    private CheckBox Toggle(string text, Func<bool> value, Action<bool> change)
    {
        var b = new CheckBox { Content = text, IsChecked = value(), Style = (Style)Application.Current.FindResource("SettingsToggle") };
        RefreshTarget.Add(() => b.IsChecked = value());
        void MoveKnob(bool animate) => MoveToggleKnob(b, animate);
        b.Loaded += (_, _) => MoveKnob(false);
        // React to state, not only Click, so keyboard and accessibility toggles save too.
        b.Checked += (_, _) => { MoveKnob(!refreshingControls); if (!refreshingControls) { change(true); FollowSwitches(); } };
        b.Unchecked += (_, _) => { MoveKnob(!refreshingControls); if (!refreshingControls) { change(false); FollowSwitches(); } }; return b;
    }
    private static Grid Row(string label, UIElement control)
    {
        var grid = new Grid();
        grid.SetResourceReference(MarginProperty, "SettingsRowMargin"); if (Simple) grid.MinHeight = 36; // As tall as a switch or an action, so all lines keep one rhythm.
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }); Grid.SetColumn(control, 1); grid.Children.Add(control); return grid;
    }
    /// <summary>Names that need room: the options take the whole line under their label.</summary>
    private static Grid Below(Grid row)
    {
        var options = (FrameworkElement)row.Children[1]; row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) }); row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(options, 1); Grid.SetColumn(options, 0); Grid.SetColumnSpan(options, 2); options.HorizontalAlignment = HorizontalAlignment.Stretch; options.Margin = new Thickness(0, 0, 0, 8); return row;
    }
    private Grid ChoiceRow(string label, string[] titles, string[] values, Func<string> current, Action<string> change)
    {
        if (Simple) return SegmentRow(label, titles, values, current, change);
        var choice = new ComboBox { ItemsSource = titles, SelectedIndex = Math.Max(0, Array.IndexOf(values, current())), MaxWidth = 220 };
        choice.SetResourceReference(MinWidthProperty, "SettingsControlColumnWidth");
        RefreshTarget.Add(() => choice.SelectedIndex = Math.Max(0, Array.IndexOf(values, current())));
        choice.SelectionChanged += (_, _) => { if (!refreshingControls && choice.SelectedIndex >= 0) change(values[choice.SelectedIndex]); }; return Row(label, choice);
    }
    /// <param name="read">What counts as a shortcut here; none given: a combination with Ctrl or Alt.</param>
    private Grid ShortcutRow(string label, Func<string> current, Func<string, bool> change, Func<KeyEventArgs, string?>? read = null, bool takesEscape = false)
    {
        var input = new TextBox { Text = current(), IsReadOnly = true, HorizontalContentAlignment = HorizontalAlignment.Center, ToolTip = "点击后按下新的快捷键" };
        input.SetResourceReference(WidthProperty, "SettingsControlColumnWidth");
        input.Tag = "ShortcutRecorder"; AsPlainInput(input);
        RefreshTarget.Add(() => { if (!input.IsKeyboardFocusWithin) input.Text = current(); });
        input.GotKeyboardFocus += (_, _) => { owner.Integration?.SuspendHotKey(); input.SelectAll(); };
        input.LostKeyboardFocus += (_, _) => { owner.Integration?.RegisterHotKey(S.GlobalHotKey); };
        input.PreviewKeyDown += (_, e) => {
            // Shortcut recording must not trap keyboard users inside the input.
            if (e.Key == Key.Tab) return;
            e.Handled = true;
            if (e.Key == Key.Escape && !takesEscape) { RestoreFocusWithoutScrolling(doneButton); return; }
            string? shortcut = read is null ? Shortcut.FromEvent(e) : read(e); if (shortcut is null) return;
            if (shortcut == "Ctrl+Escape" || Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) return;
            if (change(shortcut)) { input.Text = read is null ? shortcut : current(); RestoreFocusWithoutScrolling(doneButton); }
        };
        var row = Row(label, input); if (!Simple) return row;
        // What went wrong stays under the line it belongs to until another try or until the line is left.
        var trouble = new TextBlock { Name = "ShortcutTrouble", Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        trouble.SetResourceReference(TextBlock.ForegroundProperty, "PanelCloseBrush"); trouble.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize"); AutomationProperties.SetLiveSetting(trouble, AutomationLiveSetting.Assertive);
        row.RowDefinitions.Add(new RowDefinition { MinHeight = 32 }); row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.SetRow(trouble, 1); Grid.SetColumnSpan(trouble, 2); row.Children.Add(trouble);
        void Tell(string words) { trouble.Text = words; trouble.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
        input.GotKeyboardFocus += (_, _) => complain = Tell; input.LostKeyboardFocus += (_, _) => { Tell(""); if (complain == Tell) complain = null; }; return row;
    }
    private Action<string>? complain;
    private void Complain(string classic, string simple) { if (Simple && complain is { } tell) tell(simple); else owner.ShowStatus(classic); }
    /// <summary>Tests try a shortcut in a line as if it had been typed there.</summary>
    internal bool TryShortcutForTest(string value, params string[] others) => ValidateShortcut(value, others);
    public static void Reveal(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = true });
        else if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = "/select,\"" + path + "\"", UseShellExecute = true });
    }
    private sealed class UniformGridCompat : System.Windows.Controls.Primitives.UniformGrid { public UniformGridCompat(int columns) { Columns = columns; } }
}

public static class Shortcut
{
    public static string? FromEvent(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0) return null;
        return (modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (modifiers.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + new KeyConverter().ConvertToInvariantString(key);
    }
    public static bool Matches(KeyEventArgs e, string shortcut) => string.Equals(FromEvent(e), shortcut, StringComparison.OrdinalIgnoreCase);
}
