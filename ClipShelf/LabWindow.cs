using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Floating developer experiment board for live A/B layout comparison, alignment guides,
/// and runtime feature switch toggling without restarting or reverting via Git.
/// </summary>
public sealed class LabWindow : Window
{
    private readonly MainWindow ownerWindow;
    private readonly List<(Button Button, Func<bool> IsSelected)> selectorButtons = new();
    private readonly CheckBox keylinesCheck;
    private readonly List<Action> followers = [];
    private readonly CheckBox grid4pxCheck;
    private readonly CheckBox noBackdropCheck;
    private readonly CheckBox noMotionCheck;
    private readonly TextBox seedTextBox;
    private readonly TextBox seedFileBox;
    private readonly TextBox seedImageBox;
    private readonly Button clearSeedButton;
    private readonly TextBlock statusText;
    private bool syncing;

    public LabWindow(MainWindow owner)
    {
        ownerWindow = owner;
        Title = "ClipShelf 开发者实验板";
        Width = 312;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ShowInTaskbar = true; // Minimised, it is brought back from there.
        Topmost = owner.Tuning.BoardOnTop;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetResourceReference(BackgroundProperty, "SettingsCanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var root = new StackPanel { Margin = new Thickness(12) };

        if (RuntimeFeatureSwitches.PanelLayout)
        {
            var ways = CreateCard("进出设置的动画", "点一下主窗口立刻进出各演示一次，之后点设置也用这一种。");
            foreach (var part in new[] { PanelTuning.SettingsWays[..3], PanelTuning.SettingsWays[3..5], PanelTuning.SettingsWays[5..] })
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                for (int index = 0; index < part.Length; index++)
                {
                    if (index > 0) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var (value, label) = part[index]; AddChoiceButton(row, index * 2, label, () => ownerWindow.Tuning.SettingsWay == value, () => ownerWindow.ShowSettingsWay(value));
                }
                ways.Children.Add(row);
            }
            root.Children.Add(WrapCard(ways));
        }

        // Section 1: Layout profile A/B switching.
        var layoutCard = RuntimeFeatureSwitches.PanelLayout ? CreateCard("列表样式", "主窗口立即切换，并保存到设置。")
            : CreateCard("布局方案 A/B 对照", "实时热切换 Token，无需重启或回退代码。");
        var layoutRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (RuntimeFeatureSwitches.PanelLayout)
        {
            for (int index = 0; index < PanelStyle.All.Length; index++)
            {
                string style = PanelStyle.All[index];
                AddChoiceButton(layoutRow, index * 2, PanelStyle.Label(style), () => PanelStyle.Normalize(ownerWindow.Store.Settings.PanelStyle) == style,
                    () => ownerWindow.ChoosePanelStyle(style));
            }
        }
        else
        {
        AddChoiceButton(layoutRow, 0, "当前默认", () => RuntimeFeatureSwitches.LayoutProfile == LayoutProfile.Default,
            () => ApplyLayout(LayoutProfile.Default));
        AddChoiceButton(layoutRow, 2, "4px 栅格", () => RuntimeFeatureSwitches.LayoutProfile == LayoutProfile.Grid4px,
            () => ApplyLayout(LayoutProfile.Grid4px));
        AddChoiceButton(layoutRow, 4, "4px 紧凑", () => RuntimeFeatureSwitches.LayoutProfile == LayoutProfile.Compact4px,
            () => ApplyLayout(LayoutProfile.Compact4px));
        }
        layoutCard.Children.Add(layoutRow);
        root.Children.Add(WrapCard(layoutCard));

        if (RuntimeFeatureSwitches.PanelLayout)
        {
            var said = CreateCard("底部提示框", "点一下就在主窗口里出现，只是演示，不动你的记录。"); int saidAt = -1;
            var saidName = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Text = $"共 {MainWindow.ToastSamples.Length} 种" };
            void Say(int index) { int all = MainWindow.ToastSamples.Length; saidAt = (index % all + all) % all; var one = MainWindow.ToastSamples[saidAt]; saidName.Text = $"{saidAt + 1} / {all}　{one.Group} · {one.Name}"; ownerWindow.ShowToastSample(one); }
            var saidStep = CreateThreeColumnRow(); AddMiniActionButton(saidStep, 0, "上一个", () => Say(saidAt < 0 ? -1 : saidAt - 1)); AddMiniActionButton(saidStep, 2, "再来一次", () => Say(Math.Max(0, saidAt))); AddMiniActionButton(saidStep, 4, "下一个", () => Say(saidAt + 1));
            var saidStay = CreateCheck("停住不消失", value => ownerWindow.SampleStays = value); followers.Add(() => { bool was = syncing; syncing = true; saidStay.IsChecked = ownerWindow.SampleStays; syncing = was; });
            said.Children.Add(saidStep); said.Children.Add(saidName); said.Children.Add(saidStay); var saidList = new StackPanel(); string? group = null; Grid? pair = null; int filled = 0;
            for (int index = 0; index < MainWindow.ToastSamples.Length; index++)
            {
                var one = MainWindow.ToastSamples[index]; int mine = index;
                if (one.Group != group) { group = one.Group; pair = null; var caption = new TextBlock { Text = group, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) }; caption.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); saidList.Children.Add(caption); }
                if (pair is null || filled == 2)
                {
                    pair = new Grid { Margin = new Thickness(0, 4, 0, 0) }; filled = 0; foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(4), new GridLength(1, GridUnitType.Star) }) pair.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                    saidList.Children.Add(pair);
                }
                AddMiniActionButton(pair, filled++ * 2, one.Name, () => Say(mine));
            }
            said.Children.Add(saidList); root.Children.Add(WrapCard(said));

            var updateCardPlay = CreateCard("更新流程演示", "不联网、不下载、不重启，只把每一步走一遍。");
            var offer = CreateCheck("显示更新标识", ownerWindow.RehearseUpdate); offer.Name = "UpdateRehearsalToggle"; var fail = CreateCheck("下载到一半时失败", value => ownerWindow.RehearseFailure = value);
            followers.Add(() => { bool was = syncing; syncing = true; offer.IsChecked = ownerWindow.UpdateRehearsal; fail.IsChecked = ownerWindow.RehearseFailure; syncing = was; });
            updateCardPlay.Children.Add(offer); updateCardPlay.Children.Add(fail); root.Children.Add(WrapCard(updateCardPlay));
        }

        // Looks still to be chosen for the panel.
        if (RuntimeFeatureSwitches.PanelLayout)
        {
            var tuning = CreateCard("界面方案", "点一下主窗口立即切换，重启后保留。");
            void Options<T>(string title, (T Value, string Label)[] options, Func<PanelTuning, T> read, Func<PanelTuning, T, PanelTuning> write)
            {
                var name = new TextBlock { Text = title, FontSize = 12, Margin = new Thickness(0, 8, 0, 4) }; name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                tuning.Children.Add(name);
                var row = new Grid();
                for (int index = 0; index < options.Length; index++)
                {
                    if (index > 0) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var (value, label) = options[index];
                    AddChoiceButton(row, index * 2, label, () => Equals(read(ownerWindow.Tuning), value), () => ownerWindow.ChoosePanelTuning(write(ownerWindow.Tuning, value)));
                }
                tuning.Children.Add(row);
            }
            void Range(string title, double from, double to, double step, string format, Func<PanelTuning, double> read, Func<PanelTuning, double, PanelTuning> write)
            {
                var name = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 4) }; name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var slider = new Slider { Minimum = from, Maximum = to, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5, IsMoveToPointEnabled = true };
                System.Windows.Automation.AutomationProperties.SetName(slider, title);
                bool following = false;
                void Show() { following = true; slider.Value = read(ownerWindow.Tuning); following = false; name.Text = $"{title}：{read(ownerWindow.Tuning).ToString(format)}"; }
                slider.ValueChanged += (_, e) => { if (!following) ownerWindow.ChoosePanelTuning(write(ownerWindow.Tuning, Math.Round(e.NewValue, 2))); };
                tuning.Children.Add(name); tuning.Children.Add(slider); followers.Add(Show); Show();
            }
            Options("安静列表的底色", PanelTuning.Grounds, now => now.Ground, (now, value) => now with { Ground = value });
            Options("文字清晰度", PanelTuning.Texts, now => now.Text, (now, value) => now with { Text = value });
            Options("筛选（主窗口顶栏）", PanelTuning.Filters, now => now.Filter, (now, value) => now with { Filter = value });
            Options("选择（设置里几个选一个）", PanelTuning.Filters, now => now.Choice, (now, value) => now with { Choice = value });
            Options("开关", PanelTuning.Switches, now => now.Switch, (now, value) => now with { Switch = value });
            Options("按钮", PanelTuning.Buttons, now => now.Button, (now, value) => now with { Button = value });
            Options("圆角", PanelTuning.Radii, now => now.Radius, (now, value) => now with { Radius = value });
            Range("圆角 · 无级", 0, 15, .1, "0.0", now => now.Radius, (now, value) => now with { Radius = value });
            Options("玻璃（顶栏与提示框）", PanelTuning.Glasses, now => now.Glass, (now, value) => now with { Glass = value });
            Options("字号（正文 / 次要）", PanelTuning.Sizes, now => now.BodySize, (now, value) => now with { BodySize = value });
            Options("字体（混排：英文和数字用 Segoe）", PanelTuning.Fonts[..3], now => now.Font, (now, value) => now with { Font = value }); InOwnFace(PanelTuning.Fonts[..3]);
            Options("更细的字体", PanelTuning.Fonts[3..], now => now.Font, (now, value) => now with { Font = value }); InOwnFace(PanelTuning.Fonts[3..]);
            void InOwnFace((string Value, string Label)[] fonts) { var keys = ((Grid)tuning.Children[^1]).Children.OfType<Button>().ToArray(); for (int index = 0; index < keys.Length; index++) keys[index].FontFamily = PanelTuning.Face(fonts[index].Value); }
            Range("停留多久才出现功能键", 0, 1, .01, "0.00 秒", now => now.Dwell / 1000, (now, value) => now with { Dwell = value * 1000 });
            Options("贴边动画", PanelTuning.Docks, now => now.Dock, (now, value) => now with { Dock = value });
            Options("置于顶部图标", PanelTuning.OnTopIcons, now => now.OnTopIcon, (now, value) => now with { OnTopIcon = value });
            root.Children.Add(WrapCard(tuning));
        }

        // Section 2: Alignment guides overlay.
        var overlayCard = CreateCard("对齐参考线", "叠加在主窗口最顶层，不拦截点击。");
        keylinesCheck = CreateCheck("显示 16px 外边距基准线 (Keylines)", isChecked =>
        {
            ownerWindow.SetGridOverlay(keylines: isChecked, grid4px: null);
            RefreshState();
        });
        grid4pxCheck = CreateCheck("显示 4px / 16px 像素网格", isChecked =>
        {
            ownerWindow.SetGridOverlay(keylines: null, grid4px: isChecked);
            RefreshState();
        });
        overlayCard.Children.Add(keylinesCheck);
        overlayCard.Children.Add(grid4pxCheck);
        root.Children.Add(WrapCard(overlayCard));

        // Section 3: Theme & backdrop quick comparison.
        var themeCard = CreateCard("主题与背景对照", "临时覆盖，不改动用户保存的设置。");
        var themeRow = new Grid { Margin = new Thickness(0, 8, 0, 4) };
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddChoiceButton(themeRow, 0, "跟随设置", () => RuntimeFeatureSwitches.ThemeOverride is null,
            () => ApplyThemeOverride(null));
        AddChoiceButton(themeRow, 2, "浅色", () => RuntimeFeatureSwitches.ThemeOverride == "Light",
            () => ApplyThemeOverride("Light"));
        AddChoiceButton(themeRow, 4, "深色", () => RuntimeFeatureSwitches.ThemeOverride == "Dark",
            () => ApplyThemeOverride("Dark"));
        themeCard.Children.Add(themeRow);

        noBackdropCheck = CreateCheck("关闭 Mica 背景（纯色回退）", isChecked =>
        {
            RuntimeFeatureSwitches.SetNoBackdrop(isChecked);
            ownerWindow.ApplyLabAppearance();
            RefreshState();
        });
        themeCard.Children.Add(noBackdropCheck);
        root.Children.Add(WrapCard(themeCard));

        // Section 4: Wheel & motion runtime switches.
        var interactionCard = CreateCard("滚轮与动效开关", "对应 RuntimeFeatureSwitches，实时生效。");
        var wheelRow1 = CreateThreeColumnRow();
        AddChoiceButton(wheelRow1, 0, "Classic (默认)", () => CurrentWheelMode() is null, () => ApplyWheelMode(null));
        AddChoiceButton(wheelRow1, 2, "Snappy", () => CurrentWheelMode() == "snappy", () => ApplyWheelMode("snappy"));
        AddChoiceButton(wheelRow1, 4, "Balanced", () => CurrentWheelMode() == "balanced", () => ApplyWheelMode("balanced"));
        interactionCard.Children.Add(wheelRow1);

        var wheelRow2 = CreateThreeColumnRow();
        wheelRow2.Margin = new Thickness(0, 4, 0, 4);
        AddChoiceButton(wheelRow2, 0, "Soft", () => CurrentWheelMode() == "soft", () => ApplyWheelMode("soft"));
        AddChoiceButton(wheelRow2, 2, "快起步 (原默认)", () => CurrentWheelMode() == "quick", () => ApplyWheelMode("quick"));
        AddChoiceButton(wheelRow2, 4, "Native", () => CurrentWheelMode() == "native", () => ApplyWheelMode("native"));
        interactionCard.Children.Add(wheelRow2);

        noMotionCheck = CreateCheck("关闭全部界面动效", isChecked =>
        {
            RuntimeFeatureSwitches.SetAllMotionOff(isChecked);
            RefreshState();
        });
        interactionCard.Children.Add(noMotionCheck);
        root.Children.Add(WrapCard(interactionCard));

        // Dev build only: the released app does not switch motion sets.
        if (RuntimeFeatureSwitches.OpenLabOnStart)
        {
            var motionCard = CreateCard("动效方案 A/B 与演示", "主窗口实时生效；演示只用内存中的示例数据。");
            var profileRow = CreateThreeColumnRow();
            foreach (var (column, label, profile) in new[] { (0, "鲜明 (正式版)", MotionProfile.Bold), (2, "流动", MotionProfile.Fluid), (4, "旧版", MotionProfile.Shipped) })
                AddChoiceButton(profileRow, column, label, () => RuntimeFeatureSwitches.MotionProfile == profile,
                    () => { RuntimeFeatureSwitches.SetMotionProfile(profile); RefreshState(); });
            motionCard.Children.Add(profileRow);
            var speedRow = CreateThreeColumnRow();
            speedRow.Margin = new Thickness(0, 4, 0, 4);
            foreach (var (column, label, scale) in new[] { (0, "1x", 1d), (2, "0.5x", .5), (4, "0.2x", .2) })
                AddChoiceButton(speedRow, column, label, () => RuntimeFeatureSwitches.MotionTimeScale == scale,
                    () => { RuntimeFeatureSwitches.SetMotionTimeScale(scale); RefreshState(); });
            motionCard.Children.Add(speedRow);
            var openRow = new Grid();
            AddMiniActionButton(openRow, 0, "打开动效演示", ownerWindow.OpenMotionDemo);
            motionCard.Children.Add(openRow);
            root.Children.Add(WrapCard(motionCard));
        }

        // Section 5: Test data seeder (text / file / image).
        var seedCard = CreateCard("测试数据填充", "生成可预览的测试记录，支持一键清除本次填充。");
        var seedGrid = CreateThreeColumnRow();
        seedTextBox = AddLabeledCountInput(seedGrid, 0, "文本", "10");
        seedFileBox = AddLabeledCountInput(seedGrid, 2, "文件", "5");
        seedImageBox = AddLabeledCountInput(seedGrid, 4, "图片", "5");
        seedCard.Children.Add(seedGrid);

        var presetRow = CreateThreeColumnRow();
        presetRow.Margin = new Thickness(0, 6, 0, 0);
        AddMiniActionButton(presetRow, 0, "10 / 5 / 5", () => SetSeedCounts(10, 5, 5));
        AddMiniActionButton(presetRow, 2, "50 / 20 / 10", () => SetSeedCounts(50, 20, 10));
        AddMiniActionButton(presetRow, 4, "150 / 30 / 20", () => SetSeedCounts(150, 30, 20));
        seedCard.Children.Add(presetRow);

        var seedActions = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        seedActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        seedActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        seedActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var seedButton = new Button
        {
            Content = "填充数据",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            MinHeight = 30,
            Padding = new Thickness(8, 4, 8, 4)
        };
        seedButton.SetResourceReference(StyleProperty, "SettingsButton");
        seedButton.SetResourceReference(Control.BackgroundProperty, "SelectedBrush");
        seedButton.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        seedButton.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
        seedButton.Click += (_, _) => RunSeed();
        seedActions.Children.Add(seedButton);

        clearSeedButton = new Button
        {
            Content = "清除已填充 (0)",
            FontSize = 12,
            MinHeight = 30,
            Padding = new Thickness(8, 4, 8, 4)
        };
        clearSeedButton.SetResourceReference(StyleProperty, "SettingsButton");
        clearSeedButton.Click += (_, _) => ownerWindow.ClearLabSeededItems();
        Grid.SetColumn(clearSeedButton, 2);
        seedActions.Children.Add(clearSeedButton);
        seedCard.Children.Add(seedActions);
        root.Children.Add(WrapCard(seedCard));

        // Footer: status + reset button.
        var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        statusText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        footer.Children.Add(statusText);

        var resetButton = new Button
        {
            Content = "重置全部",
            Padding = new Thickness(12, 6, 12, 6),
            FontSize = 12
        };
        resetButton.SetResourceReference(StyleProperty, "SettingsButton");
        resetButton.Click += (_, _) => ResetAll();
        Grid.SetColumn(resetButton, 1);
        footer.Children.Add(resetButton);
        root.Children.Add(footer);

        // The panel has grown past short screens; scroll instead of running off the bottom.
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 16);
        var onTop = CreateCheck("实验板置顶", value => { Topmost = value; ownerWindow.KeepBoardOnTop(value); }); onTop.Name = "BoardOnTopToggle"; onTop.Margin = new Thickness(24, 12, 24, 0); onTop.IsChecked = Topmost;
        // Above what scrolls, so it is always at hand.
        var whole = new DockPanel(); DockPanel.SetDock(onTop, Dock.Top); whole.Children.Add(onTop); whole.Children.Add(new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Content = whole;
        Loaded += (_, _) => PositionBesideOwner();
        RefreshState();
    }

    public void PositionBesideOwner()
    {
        if (ownerWindow is null) return;
        var workArea = SystemParameters.WorkArea;
        double rightSide = ownerWindow.Left + ownerWindow.ActualWidth + 12;
        double leftSide = ownerWindow.Left - ActualWidth - 12;
        if (rightSide + ActualWidth <= workArea.Right)
            Left = rightSide;
        else if (leftSide >= workArea.Left)
            Left = leftSide;
        else
            Left = Math.Max(workArea.Left, workArea.Right - ActualWidth - 12);
        Top = Math.Clamp(ownerWindow.Top, workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - ActualHeight - 8));
    }

    private void ApplyLayout(LayoutProfile profile)
    {
        RuntimeFeatureSwitches.SetLayoutProfile(profile);
        ownerWindow.ApplyLabAppearance();
        RefreshState();
    }

    private void ApplyThemeOverride(string? theme)
    {
        RuntimeFeatureSwitches.SetThemeOverride(theme);
        ownerWindow.ApplyLabAppearance();
        RefreshState();
    }

    private void ApplyWheelMode(string? mode)
    {
        RuntimeFeatureSwitches.SetWheelMode(mode);
        RefreshState();
    }

    private void ResetAll()
    {
        RuntimeFeatureSwitches.ResetLabOverrides();
        ownerWindow.SetGridOverlay(keylines: false, grid4px: false);
        ownerWindow.ApplyLabAppearance();
        RefreshState();
    }

    internal void RefreshState()
    {
        ownerWindow.RefreshMotionDemo();
        foreach (var follow in followers) follow();
        syncing = true;
        try
        {
            foreach (var (button, isSelected) in selectorButtons)
            {
                bool active = isSelected();
                button.Tag = active ? "Selected" : null;
                button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                if (active)
                {
                    button.SetResourceReference(Control.BackgroundProperty, "SelectedBrush");
                    button.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                    button.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                }
                else
                {
                    button.SetResourceReference(Control.BackgroundProperty, "SettingsControlBrush");
                    button.SetResourceReference(Control.BorderBrushProperty, "SettingsStrokeBrush");
                    button.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                }
            }
            keylinesCheck.IsChecked = ownerWindow.IsKeylinesVisible;
            grid4pxCheck.IsChecked = ownerWindow.IsGrid4pxVisible;
            noBackdropCheck.IsChecked = RuntimeFeatureSwitches.NoBackdrop;
            noMotionCheck.IsChecked = RuntimeFeatureSwitches.NoRowMotion && RuntimeFeatureSwitches.NoMicroMotion;
            int seeded = ownerWindow.LabSeededCount;
            clearSeedButton.Content = $"清除已填充 ({seeded})";
            clearSeedButton.IsEnabled = seeded > 0;
            statusText.Text = $"快捷键 Ctrl+Shift+Alt+D · {RuntimeFeatureSwitches.LayoutProfile}";
        }
        finally { syncing = false; }
    }

    private static string? CurrentWheelMode() =>
        RuntimeFeatureSwitches.NativeWheel ? "native"
        : RuntimeFeatureSwitches.SnappyWheel ? "snappy"
        : RuntimeFeatureSwitches.BalancedWheel ? "balanced"
        : RuntimeFeatureSwitches.SoftWheel ? "soft"
        : RuntimeFeatureSwitches.WheelLaunch == WheelScrollMotion.DefaultLaunchRatio ? "quick"
        : null;

    private static StackPanel CreateCard(string title, string subtitle)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold });
        var sub = new TextBlock { Text = subtitle, FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        panel.Children.Add(sub);
        return panel;
    }

    private static Border WrapCard(UIElement child)
    {
        var border = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            Child = child
        };
        border.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners");
        border.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
        return border;
    }

    private static Grid CreateThreeColumnRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private void AddChoiceButton(Grid row, int column, string label, Func<bool> isSelected, Action onClick)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 12,
            MinHeight = 28,
            Padding = new Thickness(4, 4, 4, 4)
        };
        button.SetResourceReference(StyleProperty, "SettingsButton");
        button.Click += (_, _) => onClick();
        Grid.SetColumn(button, column);
        row.Children.Add(button);
        selectorButtons.Add((button, isSelected));
    }

    private void SetSeedCounts(int text, int file, int image)
    {
        seedTextBox.Text = text.ToString();
        seedFileBox.Text = file.ToString();
        seedImageBox.Text = image.ToString();
    }

    private void RunSeed()
    {
        int text = ParseCount(seedTextBox.Text);
        int file = ParseCount(seedFileBox.Text);
        int image = ParseCount(seedImageBox.Text);
        ownerWindow.SeedLabItems(text, file, image);
    }

    private static int ParseCount(string raw) => int.TryParse(raw.Trim(), out int value) && value > 0 ? value : 0;

    private static TextBox AddLabeledCountInput(Grid row, int column, string label, string initialValue)
    {
        var panel = new StackPanel();
        var title = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var input = new TextBox
        {
            Text = initialValue,
            FontSize = 12,
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        panel.Children.Add(title);
        panel.Children.Add(input);
        Grid.SetColumn(panel, column);
        row.Children.Add(panel);
        return input;
    }

    private static void AddMiniActionButton(Grid row, int column, string label, Action onClick)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 11,
            MinHeight = 24,
            Padding = new Thickness(4, 2, 4, 2)
        };
        button.SetResourceReference(StyleProperty, "SettingsButton");
        button.Click += (_, _) => onClick();
        Grid.SetColumn(button, column);
        row.Children.Add(button);
    }

    private CheckBox CreateCheck(string text, Action<bool> onChanged)
    {
        var check = new CheckBox
        {
            Content = text,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0)
        };
        check.Checked += (_, _) => { if (!syncing) onChanged(true); };
        check.Unchecked += (_, _) => { if (!syncing) onChanged(false); };
        return check;
    }
}
