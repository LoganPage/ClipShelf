using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Dev-only walkthrough of the motion set. It runs the app's own motion code on in-memory
/// samples: nothing here touches the clipboard, the history store or saved settings.
/// </summary>
internal sealed class MotionDemoWindow : Window
{
    internal sealed record Scene(string Title, string Detail, FrameworkElement Stage, Func<CancellationToken, Task> Play);

    internal event Action? ProfileChanged;
    internal IReadOnlyList<Scene> Scenes => scenes;
    internal ObservableCollection<ClipItem> Rows { get; } = new();

    private readonly List<Scene> scenes = new();
    private readonly List<Button> sceneButtons = new();
    private readonly List<(Button Button, Func<bool> Selected)> choices = new();
    private readonly Grid stage = new() { ClipToBounds = true };
    private readonly TextBlock title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock detail = new() { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly VisibleRowLayoutTransition rowTransition = new();
    private readonly Canvas exitLayer = new() { IsHitTestVisible = false };
    private readonly ListBox list;
    private CancellationTokenSource? playing;
    private int current;
    private int sampleNumber;

    internal MotionDemoWindow()
    {
        Title = "ClipShelf 动效演示 (dev)";
        Width = 800; Height = 600; MinWidth = 560; MinHeight = 480;
        ShowInTaskbar = false; UseLayoutRounding = true; SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "SettingsCanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        detail.SetResourceReference(TextBlock.ForegroundProperty, "SettingsSecondaryBrush");
        note.SetResourceReference(TextBlock.ForegroundProperty, "SettingsSecondaryBrush");

        list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, ItemsSource = Rows,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemContainerStyle = RowStyle();
        list.ItemTemplate = RowTemplate();

        scenes.Add(PressScene());
        scenes.Add(ToggleScene());
        scenes.Add(FilterScene());
        var listStage = new Grid { Margin = new Thickness(24, 16, 24, 16) };
        listStage.Children.Add(list); listStage.Children.Add(exitLayer);
        scenes.Add(new("列表变化", "新增逐行错峰进入；删除的行侧滑淡出，余下的行同时收拢；重排时每行从原位置出发。", listStage, PlayListAsync));
        scenes.Add(new("记录选中", "底色淡入，左侧强调条从中间生长；快速改选不排队。", listStage, PlaySelectionAsync));
        scenes.Add(new("筛选换页", "鲜明档：列表跟着指示器的方向左右换页；其他档位原地淡入淡出。", listStage, PlayPagesAsync));
        scenes.Add(SettingsScene());
        scenes.Add(SheetScene());
        scenes.Add(ToastScene());

        var root = new DockPanel { Margin = new Thickness(16) };
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        for (int index = 0; index < scenes.Count; index++)
        {
            int target = index;
            var tab = ActionButton(scenes[index].Title, () => _ = PlayAsync(target));
            tab.Margin = new Thickness(0, 0, 6, 6);
            sceneButtons.Add(tab); tabs.Children.Add(tab);
        }
        DockPanel.SetDock(tabs, Dock.Top); root.Children.Add(tabs);
        var caption = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        caption.Children.Add(title); caption.Children.Add(detail);
        DockPanel.SetDock(caption, Dock.Top); root.Children.Add(caption);

        var controls = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Choice(string label, Func<bool> selected, Action choose)
        {
            var button = ActionButton(label, () => { choose(); RefreshState(); ProfileChanged?.Invoke(); _ = PlayAsync(current); });
            button.Margin = new Thickness(0, 0, 6, 0); choices.Add((button, selected)); controls.Children.Add(button);
        }
        foreach (var (label, profile) in new[] { ("鲜明 (正式版)", MotionProfile.Bold), ("流动", MotionProfile.Fluid), ("旧版", MotionProfile.Shipped) })
            Choice(label, () => RuntimeFeatureSwitches.MotionProfile == profile, () => RuntimeFeatureSwitches.SetMotionProfile(profile));
        controls.Children.Add(new Border { Width = 12 });
        foreach (var (label, scale) in new[] { ("1x", 1d), ("0.5x", .5), ("0.2x", .2) })
            Choice(label, () => RuntimeFeatureSwitches.MotionTimeScale == scale, () => RuntimeFeatureSwitches.SetMotionTimeScale(scale));
        controls.Children.Add(new Border { Width = 12 });
        var all = ActionButton("连续播放全部", () => _ = PlayAllAsync()); all.Margin = new Thickness(0, 0, 12, 0);
        controls.Children.Add(all); controls.Children.Add(note);
        DockPanel.SetDock(controls, Dock.Bottom); root.Children.Add(controls);
        var frame = new Border { BorderThickness = new Thickness(1), Child = stage };
        frame.SetResourceReference(Border.CornerRadiusProperty, "CardCorners");
        frame.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
        root.Children.Add(frame);
        Content = root;

        ResetRows();
        Select(0);
        RefreshState();
        Loaded += (_, _) => _ = PlayAsync(0);
        Closed += (_, _) =>
        {
            playing?.Cancel();
            rowTransition.Cancel(list); rowTransition.ClearExits(exitLayer);
        };
    }

    internal void RefreshState()
    {
        foreach (var (button, selected) in choices) Highlight(button, selected());
        for (int index = 0; index < sceneButtons.Count; index++) Highlight(sceneButtons[index], index == current);
        note.Text = MotionPolicy.HighContrast || MotionPolicy.ReducedMotion ? "系统已关闭动画，演示显示静态结果。"
            : RuntimeFeatureSwitches.NoMicroMotion || RuntimeFeatureSwitches.NoOverlayMotion || RuntimeFeatureSwitches.NoListLayoutMotion
                ? "实验板已关闭部分动效。" : "";
    }

    internal async Task PlayAsync(int index)
    {
        playing?.Cancel();
        var cancellation = playing = new CancellationTokenSource();
        await RunAsync(index, cancellation.Token);
    }

    private async Task PlayAllAsync()
    {
        playing?.Cancel();
        var cancellation = playing = new CancellationTokenSource();
        for (int index = 0; index < scenes.Count && !cancellation.IsCancellationRequested; index++)
            await RunAsync(index, cancellation.Token);
    }

    private async Task RunAsync(int index, CancellationToken cancellation)
    {
        Select(index);
        try { await Wait(250, cancellation); await scenes[index].Play(cancellation); await Wait(350, cancellation); }
        catch (OperationCanceledException) { }
    }

    private void Select(int index)
    {
        current = index;
        title.Text = scenes[index].Title; detail.Text = scenes[index].Detail;
        if (stage.Children.Count != 1 || !ReferenceEquals(stage.Children[0], scenes[index].Stage))
        {
            stage.Children.Clear(); stage.Children.Add(scenes[index].Stage);
        }
        RefreshState();
    }

    /// <summary>Pauses stretch with the slow-motion factor, so a scene never outruns its own motion.</summary>
    private static Task Wait(int milliseconds, CancellationToken cancellation)
        => Task.Delay((int)(milliseconds / RuntimeFeatureSwitches.MotionTimeScale), cancellation);

    private Scene PressScene()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new[] { "复制", "置顶", "删除" }.Select(text => ActionButton(text, () => { })).ToArray();
        foreach (var button in buttons) { button.MinWidth = 112; button.MinHeight = 44; button.Margin = new Thickness(8); row.Children.Add(button); }
        return new("按钮按压", "按下立即收缩，松开时轻微回弹。也可以直接点按。", row, async cancellation =>
        {
            foreach (var button in buttons)
            {
                try { PressableMotion.ShowPress(button, true); await Wait(170, cancellation); }
                finally { PressableMotion.ShowPress(button, false); }
                await Wait(330, cancellation);
            }
        });
    }

    private Scene ToggleScene()
    {
        var panel = new StackPanel { Width = 320, VerticalAlignment = VerticalAlignment.Center };
        var toggles = new[] { "开机启动", "总在最前", "预热相邻记录" }.Select(text =>
        {
            var toggle = new CheckBox { Content = text, Margin = new Thickness(0, 6, 0, 6) };
            toggle.SetResourceReference(StyleProperty, "SettingsToggle");
            toggle.Loaded += (_, _) => SettingsPanel.MoveToggleKnob(toggle, false);
            toggle.Checked += (_, _) => SettingsPanel.MoveToggleKnob(toggle, true);
            toggle.Unchecked += (_, _) => SettingsPanel.MoveToggleKnob(toggle, true);
            panel.Children.Add(toggle); return toggle;
        }).ToArray();
        return new("设置开关", "圆点带一点惯性到位；连续切换从当前位置折返。", panel, async cancellation =>
        {
            foreach (bool on in new[] { true, false })
                foreach (var toggle in toggles) { toggle.IsChecked = on; await Wait(130, cancellation); }
            // Interrupted on purpose: the knob turns back from wherever it is.
            foreach (bool on in new[] { true, false, true }) { toggles[0].IsChecked = on; await Wait(70, cancellation); }
        });
    }

    private Scene FilterScene()
    {
        const double segment = 88;
        var shift = new TranslateTransform();
        var pill = new Border { Width = segment, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = shift };
        pill.SetResourceReference(Border.BackgroundProperty, "SelectedBrush");
        pill.SetResourceReference(Border.CornerRadiusProperty, "FilterSelectionCorners");
        var labels = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (string text in new[] { "全部", "文本", "文件", "图片" })
            labels.Children.Add(new TextBlock { Text = text, Width = segment, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var inner = new Grid(); inner.Children.Add(pill); inner.Children.Add(labels);
        var bar = new Border { Child = inner, Width = segment * 4 + 2, Height = 40, BorderThickness = new Thickness(1), ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        bar.SetResourceReference(Border.CornerRadiusProperty, "FilterCorners");
        bar.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
        double left = 0, right = segment;
        void Draw() { shift.X = left; pill.Width = Math.Max(0, right - left); }
        void Move(int index)
        {
            double target = index * segment; bool forward = target > left;
            if (!MotionPolicy.Allows(MotionDomain.SharedIndicator))
            { MotionDriver.Current.Cancel(pill); left = target; right = target + segment; Draw(); return; }
            MotionDriver.Current.Animate(pill, "demo-left", left, target, forward ? MotionTokens.IndicatorTrail : MotionTokens.IndicatorLead, value => { left = value; Draw(); });
            MotionDriver.Current.Animate(pill, "demo-right", right, target + segment, forward ? MotionTokens.IndicatorLead : MotionTokens.IndicatorTrail, value => { right = value; Draw(); });
        }
        return new("类型筛选", "前沿先到、后沿跟上，指示器像被拉过去；中途改目标不跳变。", bar, async cancellation =>
        {
            foreach (int index in new[] { 1, 3, 0 }) { Move(index); await Wait(480, cancellation); }
            foreach (int index in new[] { 3, 1, 2, 0 }) { Move(index); await Wait(110, cancellation); }
        });
    }

    private Scene SheetScene()
    {
        var scale = new ScaleTransform(1, 1); var shift = new TranslateTransform();
        var transforms = new TransformGroup(); transforms.Children.Add(scale); transforms.Children.Add(shift);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "快速预览", FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        text.Children.Add(new TextBlock { Text = "打开稍有弹性，关闭更快更干脆。", FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
        var card = new Border { Width = 380, Height = 220, BorderThickness = new Thickness(1), Child = text, Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = transforms };
        var origin = new Border { Width = 480, Height = 46, BorderThickness = new Thickness(1), Child = new TextBlock { Text = "选中的记录", Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 18) };
        origin.SetResourceReference(Border.CornerRadiusProperty, "OverlayCorners");
        origin.SetResourceReference(Border.BackgroundProperty, "RowSelectedBrush");
        origin.SetResourceReference(Border.BorderBrushProperty, "RowSelectedBorderBrush");
        var surface = new Grid(); surface.Children.Add(origin); surface.Children.Add(card);
        (double X, double Y, double Offset) Rest() => RuntimeFeatureSwitches.BoldMotion && surface.ActualHeight > 0
            ? (origin.Width / card.Width, origin.Height / card.Height, surface.ActualHeight / 2 - 18 - origin.Height / 2)
            : (MotionTokens.PreviewScale, MotionTokens.PreviewScale, MotionTokens.PreviewOffset);
        card.SetResourceReference(Border.CornerRadiusProperty, "OverlayCorners");
        card.SetResourceReference(Border.BackgroundProperty, "SettingsCanvasBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
        void Show(bool open)
        {
            var (sizeX, sizeY, offset) = open ? (1, 1, 0) : Rest(); double opacity = open ? 1 : 0;
            if (!MotionPolicy.Allows(MotionDomain.Overlay))
            { MotionDriver.Current.Cancel(card); scale.ScaleX = sizeX; scale.ScaleY = sizeY; shift.Y = offset; card.Opacity = opacity; return; }
            MotionSpec spec = open ? MotionTokens.Preview : MotionTokens.PreviewExit;
            MotionDriver.Current.Animate(card, "demo-scale-x", scale.ScaleX, sizeX, spec, value => scale.ScaleX = value);
            MotionDriver.Current.Animate(card, "demo-scale-y", scale.ScaleY, sizeY, spec, value => scale.ScaleY = value);
            MotionDriver.Current.Animate(card, "demo-shift", shift.Y, offset, spec, value => shift.Y = value);
            MotionDriver.Current.Animate(card, "demo-opacity", card.Opacity, opacity, spec, value => card.Opacity = value);
        }
        return new("预览浮层", "鲜明档：从选中的那一行长成浮层，关闭时收回那一行；其他档位原地放大。", surface, async cancellation =>
        {
            MotionDriver.Current.Cancel(card);
            card.Opacity = 0; (scale.ScaleX, scale.ScaleY, shift.Y) = Rest();
            Show(true); await Wait(800, cancellation);
            Show(false); await Wait(400, cancellation);
            Show(true); await Wait(90, cancellation);
            Show(false); await Wait(60, cancellation);
            Show(true); await Wait(700, cancellation);
            Show(false); await Wait(450, cancellation);
        });
    }

    private Scene SettingsScene()
    {
        FrameworkElement Page(string heading, string brush, int lines)
        {
            var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
            panel.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            for (int index = 0; index < lines; index++)
            {
                var line = new Border { Height = 44, Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
                line.SetResourceReference(Border.CornerRadiusProperty, "OverlayCorners");
                line.SetResourceReference(Border.BackgroundProperty, "RowCardBrush");
                line.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush");
                panel.Children.Add(line);
            }
            var page = new Border { Child = panel }; page.SetResourceReference(Border.BackgroundProperty, brush); return page;
        }
        var main = Page("剪贴板历史", "SettingsCardBrush", 5); var sheet = Page("设置", "SettingsCanvasBrush", 4);
        var mainShift = new TranslateTransform(); main.RenderTransform = mainShift;
        var scale = new ScaleTransform(1, 1); var shift = new TranslateTransform();
        sheet.RenderTransformOrigin = new Point(.5, .5);
        sheet.RenderTransform = new TransformGroup { Children = { scale, shift } };
        sheet.Opacity = 0;
        var surface = new Grid { ClipToBounds = true }; surface.Children.Add(main); surface.Children.Add(sheet);
        double progress = 0;
        void Apply(double value)
        {
            progress = value;
            bool bold = RuntimeFeatureSwitches.BoldMotion; double width = surface.ActualWidth;
            shift.X = bold ? (1 - value) * width : 0; shift.Y = bold ? 0 : (1 - value) * MotionTokens.SheetOffset;
            scale.ScaleX = scale.ScaleY = bold ? 1 : MotionTokens.SheetScale + (1 - MotionTokens.SheetScale) * value;
            sheet.Opacity = bold ? 1 : value;
            mainShift.X = bold ? -value * width * .3 : 0; main.Opacity = bold ? 1 - .7 * value : 1;
        }
        void Show(bool open)
        {
            double target = open ? 1 : 0;
            if (!MotionPolicy.Allows(MotionDomain.Overlay)) { MotionDriver.Current.Cancel(surface); Apply(target); return; }
            MotionDriver.Current.Animate(surface, "demo-page", progress, target, open ? MotionTokens.Sheet : MotionTokens.SheetExit, Apply);
        }
        return new("设置页", "鲜明档：设置从右侧整页滑入，主界面后退变淡；其他档位原地淡入。", surface, async cancellation =>
        {
            MotionDriver.Current.Cancel(surface); Apply(0);
            Show(true); await Wait(900, cancellation);
            Show(false); await Wait(700, cancellation);
            Show(true); await Wait(140, cancellation);
            Show(false); await Wait(600, cancellation);
        });
    }

    private async Task PlayPagesAsync(CancellationToken cancellation)
    {
        foreach (int direction in new[] { 1, 1, -1, -1 })
        {
            rowTransition.CaptureCrossfade(list, exitLayer, direction);
            var before = rowTransition.Capture(list, enabled: true);
            ResetRows();
            rowTransition.Play(list, before, crossfade: true);
            await Wait(850, cancellation);
        }
    }

    private Scene ToastScene()
    {
        var text = new TextBlock { Text = "已复制 3 条记录", FontSize = 12.5 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "ToastTextBrush");
        var toast = new Border { Child = text, Margin = new Thickness(18), Padding = new Thickness(16, 10, 16, 10), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        toast.SetResourceReference(Border.BackgroundProperty, "ToastBrush");
        toast.SetResourceReference(Border.CornerRadiusProperty, "ToastCorners");
        return new("状态提示", "从底部浮起，结束时淡出；正式版为直接出现和消失。", toast, async cancellation =>
        {
            for (int round = 0; round < 2; round++)
            {
                ToastMotion.Show(toast); await Wait(900, cancellation);
                ToastMotion.Hide(toast); await Wait(500, cancellation);
            }
        });
    }

    private async Task PlayListAsync(CancellationToken cancellation)
    {
        ChangeRows(Rows.Clear);
        await Wait(200, cancellation);
        ChangeRows(() => { for (int index = 0; index < 5; index++) Rows.Add(Sample()); });
        await Wait(700, cancellation);
        ChangeRows(() => Rows.Insert(0, Sample()));
        await Wait(600, cancellation);
        var removed = Rows.Skip(1).Take(2).ToArray();
        rowTransition.CaptureExits(list, removed.Select(item => item.Id), exitLayer);
        ChangeRows(() => { foreach (var item in removed) Rows.Remove(item); });
        await Wait(700, cancellation);
        ChangeRows(() => Rows.Move(Rows.Count - 1, 0));
        await Wait(600, cancellation);
    }

    private async Task PlaySelectionAsync(CancellationToken cancellation)
    {
        if (Rows.Count < 4) ResetRows();
        foreach (int index in new[] { 0, 1, 2, 3 }) { list.SelectedIndex = index; await Wait(330, cancellation); }
        foreach (int index in new[] { 2, 1, 0 }) { list.SelectedIndex = index; await Wait(80, cancellation); }
        await Wait(400, cancellation);
        list.SelectedIndex = -1;
    }

    private void ChangeRows(Action change)
    {
        var before = rowTransition.Capture(list, enabled: true);
        change();
        rowTransition.Play(list, before);
    }

    private void ResetRows() { Rows.Clear(); for (int index = 0; index < 5; index++) Rows.Add(Sample()); }
    private ClipItem Sample()
    {
        string text = $"示例记录 {++sampleNumber}";
        return new ClipItem { Kind = ClipKind.Text, Title = text, Text = text };
    }

    private static Button ActionButton(string text, Action click)
    {
        var button = new Button { Content = text, FontSize = 12, MinHeight = 30 };
        button.SetResourceReference(StyleProperty, "SettingsButton");
        button.Click += (_, _) => click();
        return button;
    }

    private static void Highlight(Button button, bool active)
    {
        button.SetResourceReference(BackgroundProperty, active ? "SelectedBrush" : "SettingsControlBrush");
        button.SetResourceReference(BorderBrushProperty, active ? "AccentBrush" : "SettingsStrokeBrush");
    }

    // The part names match the history rows, so SelectionRowMotion drives both.
    private static Style RowStyle()
    {
        var style = (Style)XamlReader.Parse("""
        <Style TargetType="ListBoxItem" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         <Setter Property="Focusable" Value="False"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem">
          <Grid Height="50" Background="Transparent">
           <Border Margin="0,3" CornerRadius="8" Background="{DynamicResource RowCardBrush}" BorderBrush="{DynamicResource RowCardBorderBrush}" BorderThickness="1"/>
           <Border x:Name="RowHover" Margin="0,3" CornerRadius="8" Background="{DynamicResource RowHoverBrush}" Opacity="0"/>
           <Border x:Name="RowBg" Margin="0,3" CornerRadius="8" Background="{DynamicResource RowSelectedBrush}" Opacity="0"><Border Width="3" Height="22" HorizontalAlignment="Left" VerticalAlignment="Center" Margin="3,0,0,0" CornerRadius="1.5" Background="{DynamicResource AccentBrush}"/></Border>
           <ContentPresenter Margin="18,0" VerticalAlignment="Center"/>
          </Grid></ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
        // Internal type, so XamlReader cannot name it.
        style.Setters.Add(new Setter(SelectionRowMotion.IsEnabledProperty, true));
        return style;
    }

    private static DataTemplate RowTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(ClipItem.Title)));
        return new DataTemplate { VisualTree = text };
    }
}
