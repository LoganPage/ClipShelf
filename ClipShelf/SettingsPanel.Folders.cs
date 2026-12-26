using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

// Watched folders, as on the Mac: up to eight, each with what it takes in, whether new
// records are copied, and whether subfolders count. The rows are rebuilt only when the set
// of folders changes, so switching a rule keeps focus on the switch that was operated.
public sealed partial class SettingsPanel
{
    private static readonly string[] FolderContentTitles = { "截图", "图片", "所有文件" };
    private static readonly string[] FolderContentValues = { WatchedFolder.Screenshots, WatchedFolder.Images, WatchedFolder.Files };
    private readonly StackPanel folderRows = new();
    private readonly List<Action> folderRefreshers = new();
    private readonly List<(string Path, TextBlock Text)> folderProblems = new();
    private TextBlock? folderCount;
    private Button? addFolderButton;
    private TextBlock? folderLimitNote;
    private string? builtFolderSignature;
    // While set, Toggle and ChoiceRow register their refresh here instead of for the panel's lifetime.
    private List<Action>? rowRefreshScope;

    private List<Action> RefreshTarget => rowRefreshScope ?? refreshControls;

    private string FolderSummary()
    {
        var folders = S.EffectiveWatchedFolders(); int off = folders.Count(folder => !folder.Enabled);
        return $"{folders.Count} 个文件夹" + (off > 0 ? $" · {off} 个已停用" : "");
    }

    private void BuildFolderSection()
    {
        var card = Card(Section("监听文件夹"));
        card.Children.Add(Toggle(Say("监听文件夹里的新文件", "监听新文件"), () => S.WatchScreenshots, value => { S.WatchScreenshots = value; Changed(); }));
        Explain(card, "每个文件夹可以分别改名、停用，设置收什么、要不要自动复制、是否包括子文件夹。原文件都会保留；只收开始监听后新放进来的文件，正在下载的文件等下载完才收，同一个文件再下载一次不会重复记录。手机跨设备（CrossDevice）、网盘或网络共享目录如收不到系统实时通知，可单独开启“定时检查新文件”；iCloud 照片请选“图片”，HDR 截图 Windows 无法解码，会按文件收录；在主界面顶部的“全部来源”下拉里可按任意一个或多个文件夹筛选。",
            "只收打开之后新放进来的文件，原文件都会保留。正在下载的等下载完才收，同一个文件不会重复收。每个文件夹可以单独改名、停用。iCloud 照片请选“图片”。");
        if (Simple) { var folders = new StackPanel(); card.Children.Add(DrawerFor(folders, () => S.WatchScreenshots)); card = folders; }
        var header = new DockPanel { Margin = new Thickness(0, 12, 0, 6), LastChildFill = false };
        header.Children.Add(new TextBlock { Text = "监听的文件夹", VerticalAlignment = VerticalAlignment.Center });
        folderCount = Note(""); folderCount.Margin = new Thickness(0); folderCount.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(folderCount, Dock.Right); header.Children.Add(folderCount);
        card.Children.Add(Simple ? Caption("文件夹") : header);
        card.Children.Add(folderRows);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        addFolderButton = Button("添加文件夹", () => owner.ChooseFolder());
        addFolderButton.Name = "AddWatchedFolderButton";
        footer.Children.Add(addFolderButton); AsAdd(addFolderButton);
        folderLimitNote = Note($"最多同时监听 {WatchedFolder.Maximum} 个文件夹");
        folderLimitNote.Margin = new Thickness(10, 0, 0, 0); folderLimitNote.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(folderLimitNote);
        card.Children.Add(footer);
        refreshControls.Add(RefreshWatchedFolders);
        RefreshWatchedFolders();
    }

    /// <summary>Rebuilds the rows when folders were added, replaced or removed; otherwise updates them in place.</summary>
    internal void RefreshWatchedFolders()
    {
        var folders = S.EffectiveWatchedFolders();
        string signature = string.Join("\n", folders.Select(folder => folder.Path));
        if (signature != builtFolderSignature)
        {
            builtFolderSignature = signature;
            foreach (var gone in Inside<Drawer>(folderRows).ToArray()) drawers.RemoveAll(one => one.Drawer == gone); folderRefreshers.Clear(); folderProblems.Clear(); folderRows.Children.Clear();
            rowRefreshScope = folderRefreshers;
            folds.RemoveAll(fold => fold.Whole.Tag as string == "FolderFold");
            try { foreach (var folder in folders) folderRows.Children.Add(FolderRow(folder.Path)); }
            finally { rowRefreshScope = null; }
            LayGrounds();
            if (folders.Count == 0) folderRows.Children.Add(Note("还没有文件夹"));
        }
        else
        {
            bool wasRefreshing = refreshingControls;
            refreshingControls = true;
            try { foreach (var refresh in folderRefreshers) refresh(); }
            finally { refreshingControls = wasRefreshing; }
        }
        var problemBrush = new SolidColorBrush(ThemeManager.IsDark ? Color.FromRgb(0xFF, 0x99, 0xA4) : Color.FromRgb(0xC4, 0x2B, 0x1C));
        problemBrush.Freeze();
        foreach (var (path, text) in folderProblems)
        {
            if (Simple) text.SetResourceReference(TextBlock.ForegroundProperty, "PanelCloseBrush"); else text.Foreground = problemBrush;
            string? problem = owner.Integration?.FolderProblem(path);
            text.Text = problem ?? "";
            text.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (folderCount is not null) folderCount.Text = $"{folders.Count} / {WatchedFolder.Maximum}";
        bool full = folders.Count >= WatchedFolder.Maximum;
        if (addFolderButton is not null) { addFolderButton.IsEnabled = !full; SetText(addFolderButton, folders.Count == 0 ? "选择文件夹" : "添加文件夹"); }
        if (folderLimitNote is not null) folderLimitNote.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border FolderRow(string path)
    {
        var content = new StackPanel();
        var row = new SmoothBorder { Child = content, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1), Tag = "WatchedFolderRow" };
        row.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners");
        row.SetResourceReference(Border.BackgroundProperty, "SettingsControlBrush");
        row.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition());
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(name)) name = path;
        var heading = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        names.Children.Add(heading);
        var full = Note(path); full.TextWrapping = TextWrapping.NoWrap; full.TextTrimming = TextTrimming.CharacterEllipsis; full.ToolTip = path;
        names.Children.Add(full);
        title.Children.Add(names);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var replace = Button(Say("更换", "换一个文件夹"), () => owner.ChooseFolder(replacing: path)); actions.Children.Add(replace);
        var reveal = Button(Say("显示", "打开文件夹"), () => Reveal(path)); reveal.Margin = new Thickness(6, 0, 0, 0);
        reveal.ToolTip = "在资源管理器中显示"; actions.Children.Add(reveal);
        var remove = Button(Say("移除", "不再监听"), () => owner.RemoveWatchedFolder(path)); remove.Margin = new Thickness(6, 0, 0, 0);
        remove.ToolTip = "不再监听这个文件夹（不删除其中的文件）"; AutomationProperties.SetName(remove, "移除文件夹 " + name);
        actions.Children.Add(remove);
        Grid.SetColumn(actions, 1); title.Children.Add(actions);
        string normalized = WatchedFolder.NormalizePath(path) ?? path;
        // In the panel a folder is one line with its name; its options, path and buttons open below it.
        var outer = content; Fold? fold = null;
        if (Simple)
        {
            row.Padding = row.Margin = row.BorderThickness = new Thickness(0); row.Background = System.Windows.Media.Brushes.Transparent;
            fold = AddFold(outer, name, Summary, glyph: "\uE8B7"); fold.Whole.Tag = "FolderFold"; fold.Head.ToolTip = path; content = fold.Inner;
        }
        else content.Children.Add(title);

        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, Simple ? 8 : 6, 0, 0), Visibility = Visibility.Collapsed,
            Foreground = new SolidColorBrush(ThemeManager.IsDark ? Color.FromRgb(0xFF, 0x99, 0xA4) : Color.FromRgb(0xC4, 0x2B, 0x1C)) };
        folderProblems.Add((path, problem));
        outer.Children.Add(problem);

        WatchedFolder? Rule() => S.EffectiveWatchedFolders().FirstOrDefault(folder => string.Equals(WatchedFolder.NormalizePath(folder.Path) ?? folder.Path, normalized, StringComparison.OrdinalIgnoreCase));
        void Update(Action<WatchedFolder> change)
        {
            var rule = S.EditableWatchedFolders().FirstOrDefault(folder => string.Equals(WatchedFolder.NormalizePath(folder.Path) ?? folder.Path, normalized, StringComparison.OrdinalIgnoreCase));
            if (rule is null) return;
            change(rule); S.MirrorFirstWatchedFolder(); Changed(); fold?.Refresh();
        }
        string Summary() => Rule() is not { } rule ? "" : !rule.Enabled ? Disabled : Simple && !S.WatchScreenshots ? "未监听"
            : FolderContentTitles[Math.Max(0, Array.IndexOf(FolderContentValues, WatchedFolder.NormalizeContent(rule.Content)))] + (rule.CopyToClipboard ? " · 自动复制" : "");
        string DisplayName() => Rule()?.Name is { } custom && !string.IsNullOrWhiteSpace(custom) ? custom : name;
        void ShowState()
        {
            bool on = Rule()?.Enabled != false;
            heading.Text = DisplayName() + (on ? "" : "（已停用）");
            names.Opacity = on ? 1 : .6;
            if (fold is not null) { fold.Title.Text = DisplayName(); fold.Title.Opacity = names.Opacity; AutomationProperties.SetName(fold.Head, DisplayName()); fold.Refresh(); }
        }
        ShowState(); RefreshTarget.Add(ShowState);
        var enabled = Toggle("监听这个文件夹", () => Rule()?.Enabled != false, value => { Update(rule => rule.Enabled = value); ShowState(); });
        enabled.Name = "WatchedFolderEnabledToggle";
        const string aboutEnabled = "关闭后不再收新文件，这里的设置和已有记录都会保留；重新打开后只收之后放进来的文件。";
        if (Simple) Explained(enabled, aboutEnabled); else enabled.ToolTip = aboutEnabled;
        content.Children.Add(enabled);
        var nameInput = new TextBox { Name = "WatchedFolderNameInput", Text = DisplayName(), MinWidth = 170, MaxWidth = 220, MaxLength = 40,
            ToolTip = "只改 ClipShelf 里显示的名称，不会重命名文件夹；清空则恢复原名。" };
        AutomationProperties.SetName(nameInput, "显示名称 " + name);
        void Rename()
        {
            string typed = nameInput.Text.Trim(); string? custom = typed.Length == 0 || typed == name ? null : typed;
            if (custom != Rule()?.Name) { Update(rule => rule.Name = custom); ShowState(); }
            nameInput.Text = DisplayName();
        }
        AsPlainInput(nameInput);
        nameInput.LostKeyboardFocus += (_, _) => Rename();
        nameInput.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Rename(); e.Handled = true; } };
        RefreshTarget.Add(() => { if (!nameInput.IsKeyboardFocused) nameInput.Text = DisplayName(); });
        content.Children.Add(Row("显示名称", nameInput)); var options = content;
        if (Simple) { options = new StackPanel(); content.Children.Add(DrawerFor(options, () => Rule()?.Enabled != false)); }
        options.Children.Add(ChoiceRow("收进来", FolderContentTitles, FolderContentValues,
            () => WatchedFolder.NormalizeContent(Rule()?.Content), value => Update(rule => rule.Content = value)));
        options.Children.Add(Toggle("自动复制到剪贴板", () => Rule()?.CopyToClipboard == true, value => Update(rule => rule.CopyToClipboard = value)));
        options.Children.Add(Toggle("包括子文件夹", () => Rule()?.IncludeSubfolders == true, value => Update(rule => rule.IncludeSubfolders = value)));
        // Nobody can know whether a folder needs this; the program finds out by itself, and the panel does not ask.
        if (!Simple)
        {
        var pollToggle = Toggle("定时检查新文件（手机 / 网盘目录）", () => Rule()?.PollForChanges == true, value => Update(rule => rule.PollForChanges = value));
        const string aboutPoll = "适用于手机跨设备（CrossDevice）、网盘或网络共享等不触发系统实时通知的目录；仅定期扫描文件名，不会主动下载旧文件。";
        pollToggle.ToolTip = aboutPoll;
        options.Children.Add(pollToggle);
        }
        if (fold is not null) { title.Children.Remove(actions); content.Children.Add(actions); AsRow(reveal, "\uE8A7"); AsRow(replace, "\uE76C"); AsRow(remove, danger: true); AsLesser(content, actions); }
        return row;
    }
}
