using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace ClipShelf;

/// <summary>The panel's messages: they float in from below, name a number in colour, and leave by themselves.</summary>
public partial class MainWindow
{
    private Button? toastUndo;
    private GlassPane? toastGlass;
    private SmoothBorder? toastShade, toastNear, toastFar;
    private bool dragsUp, toastAtTop;
    internal bool ToastAtTop => toastAtTop;
    private int toastSelection, toastArrived;
    private string? toastArrival;
    private bool toastShowsSelection, toastHolds, toastHeld, toastOver;
    private CountdownRing? toastRing;
    private DockPanel? toastLine;
    private readonly System.Collections.Generic.List<Button> problemKeys = new();
    private sealed record Problem(string Text, string Label, Action Solve, Func<bool> Solved);
    private Problem? problem;
    private readonly System.Windows.Threading.DispatcherTimer problemWatch = new() { Interval = TimeSpan.FromSeconds(1) };
    internal bool ProblemStands => problem is not null;
    internal CountdownRing? ToastRing => toastRing;

    /// <summary>At the bottom a small plate of glass that stands out from whatever is below; in the header's line nothing but the words.</summary>
    private void DressToast()
    {
        if (toastLine is null) return;
        bool plate = !toastAtTop; double corner = Tuning.Radius; const double line = 1;
        // The plate lies behind the words as a part of its own, so that it can change its size without moving them.
        Toast.Background = System.Windows.Media.Brushes.Transparent; Toast.BorderThickness = new Thickness(0); Toast.CornerRadius = new CornerRadius(corner); ToastText.FontSize = toastAtTop ? Tuning.CaptionSize : Tuning.BodySize;
        toastGlass!.Visibility = plate ? Visibility.Visible : Visibility.Collapsed; toastShade!.Visibility = toastAtTop ? Visibility.Collapsed : Visibility.Visible;
        toastShade.CornerRadius = new CornerRadius(corner); toastShade.SetResourceReference(Border.BackgroundProperty, "InkBrush"); toastShade.SetResourceReference(Border.BorderBrushProperty, "InkLineBrush"); toastShade.BorderThickness = new Thickness(line);
        toastNear!.Visibility = toastShade.Visibility; toastNear.CornerRadius = toastShade.CornerRadius; toastNear.SetResourceReference(Border.BackgroundProperty, "InkBrush");
        toastFar!.Visibility = toastShade.Visibility; toastFar.CornerRadius = toastShade.CornerRadius; toastFar.SetResourceReference(Border.BackgroundProperty, "InkBrush"); LayPlate(0, 0);
    }

    /// <summary>The part that is seen as the box.</summary>
    internal FrameworkElement ToastPlate => toastAtTop ? Toast : toastShade!;

    /// <summary>The plate reaches to the edge of the box, or stays so much inside it at both ends and at its top.</summary>
    private void LayPlate(double ends, double top)
    {
        var inside = (Thickness)FindResource("ToastPadding"); const double line = 1;
        toastFar!.Margin = toastNear!.Margin = toastShade!.Margin = new Thickness(ends - inside.Left, top - inside.Top, ends - inside.Right, -inside.Bottom);
        toastGlass!.Margin = new Thickness(ends + line - inside.Left, top + line - inside.Top, ends + line - inside.Right, line - inside.Bottom);
    }

    private void BuildPanelToast()
    {
        Toast.Child = null;
        toastUndo = new Button { Style = (Style)FindResource("ToolbarButton"), Visibility = Visibility.Collapsed }; KeyMap.Tell(Store.Settings); toastUndo.SetResourceReference(ToolTipProperty, "UndoKeyTip");
        StylePanelButton(toastUndo); toastUndo.Margin = new Thickness(8, -4, -8, -4); toastUndo.FontSize = 14 * RowActionStrip.Evenness("\uE7A7");
        toastUndo.SetResourceReference(ForegroundProperty, "PanelCloseBrush"); AutomationProperties.SetName(toastUndo, "撤销删除");
        // Drawn, as heavy as the ring around it: the sign of the font stays thin even in bold.
        var sign = new System.Windows.Shapes.Path { Name = "UndoSign", Data = System.Windows.Media.Geometry.Parse("M4.5,1.5 L1.5,4.5 L4.5,7.5 M1.5,4.5 H7.6 A2.7,2.7 0 0 1 7.6,9.9 H5.2"), StrokeThickness = 1.8, StrokeLineJoin = System.Windows.Media.PenLineJoin.Round, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round, StrokeEndLineCap = System.Windows.Media.PenLineCap.Round, Width = 12, Height = 11.4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        toastRing = new CountdownRing { Width = 21, Height = 21 }; toastRing.SetResourceReference(CountdownRing.InkProperty, "PanelCloseBrush"); toastUndo.Content = new Grid { Children = { toastRing, sign } };
        sign.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = toastUndo });
        toastUndo.Click += (_, _) => { if (sampleShown) EndSample(); else UndoHistoryDelete(); }; // One called up from the board has deleted nothing.
        ToastText.VerticalAlignment = VerticalAlignment.Center;
        var line = toastLine = new DockPanel(); DockPanel.SetDock(toastUndo, Dock.Right); line.Children.Add(toastUndo); line.Children.Add(ToastText);
        // It floats on the header's glass, over the records or over the settings, and follows the same choice.
        var shift = new System.Windows.Media.TranslateTransform(); Toast.RenderTransform = shift;
        toastGlass = new GlassPane(() => SettingsOverlay.IsVisible ? SettingsContent : HistoryList, shift);
        // The shadow is cast by a plate of its own: an effect turns all it holds into a picture, and letters in it lose their fine edges.
        toastShade = new SmoothBorder { IsHitTestVisible = false }; toastShade.SetResourceReference(EffectProperty, "ToastShadow"); Toast.Effect = null;
        toastNear = new SmoothBorder { IsHitTestVisible = false }; toastNear.SetResourceReference(EffectProperty, "ToastNearShadow");
        toastFar = new SmoothBorder { IsHitTestVisible = false }; toastFar.SetResourceReference(EffectProperty, "ToastFarShadow");
        Toast.Child = new Grid { Children = { toastFar, toastNear, toastShade, toastGlass, line } };
        ((FrameworkElement)Toast.Parent).SizeChanged += (_, e) => { if (e.WidthChanged && Toast.Visibility == Visibility.Visible) FitToastWords(); };
        problemWatch.Tick += (_, _) => { if (problem is null || problem.Solved()) { problem = null; problemWatch.Stop(); if (toastHolds) EndToast(); } };
        AutomationProperties.SetLiveSetting(ToastText, AutomationLiveSetting.Polite);
        // Pushed down it leaves at once; let go too early, it springs back.
        // Its time runs on under the pointer; only one held in the hand is not taken away.
        double? grip = null; double pushed = 0;
        Toast.MouseLeftButtonDown += (_, e) => { grip = e.GetPosition(this).Y; pushed = 0; Toast.CaptureMouse(); toastHeld = true; e.Handled = true; };
        Toast.MouseMove += (_, e) => { if (grip is { } start) { pushed = e.GetPosition(this).Y - start; ToastMotion.Push(Toast, pushed); } };
        Toast.MouseLeftButtonUp += (_, e) => { if (grip is null) return; e.Handled = true; Toast.ReleaseMouseCapture(); };
        Toast.LostMouseCapture += (_, _) => { if (grip is null) return; grip = null; toastHeld = false; ReleasePanelToast(pushed); };
    }

    internal void ReleasePanelToast(double pushed)
    {
        if (pushed > 20 || toastOver) { toastShowsSelection = false; if (toastHolds) problem = null; EndToast(); return; }
        ToastMotion.Show(Toast);
    }

    private void CountToast()
    {
        toastTimer.Stop(); toastRing?.Rest(); toastOver = false; if (toastHolds) return;
        toastTimer.Start(); if (toastUndo!.Visibility == Visibility.Visible) toastRing!.Run(toastTimer.Interval);
    }

    /// <summary>The message has had its time. A problem that still waits for the user comes back in its place.</summary>
    private void EndToast()
    {
        toastTimer.Stop(); if (toastHeld) { toastOver = true; return; } toastOver = false; if (toastLine is null) { ToastMotion.Hide(Toast); return; }
        // The ring stays as empty as it has become; it is whole again only when the next message comes.
        if (problem is not null && !problem.Solved()) { PresentProblem(); return; }
        problem = null; problemWatch.Stop(); toastHolds = false; ToastMotion.Hide(Toast);
    }

    /// <summary>What the user has to deal with does not leave by itself: it stays, with the way to solve it, until solved or put away.</summary>
    internal void ShowProblem(string text, string label, Action solve, Func<bool> solved)
    {
        if (toastLine is null) { ShowStatus(text); return; }
        if (problem?.Text == text && toastHolds) return;
        problem = new Problem(text, label, solve, solved); problemWatch.Start(); PresentProblem();
    }

    private void PresentProblem()
    {
        PlaceToast(false); ChangeToast(SayProblem); Toast.IsHitTestVisible = true; ToastMotion.Show(Toast); if (!problemWatch.IsEnabled) problemWatch.Start();
    }

    private void SayProblem()
    {
        toastTimer.Stop(); toastHolds = true; toastArrival = null; toastShowsSelection = false; toastUndo!.Visibility = Visibility.Collapsed; ClearProblemKeys();
        ToastText.Tag = null; ToastText.Text = problem!.Text; AutomationProperties.SetName(ToastText, problem.Text);
        Button Key(object content, string name, Action act)
        {
            var key = new Button { Style = (Style)FindResource("ToolbarButton"), Content = content }; StylePanelButton(key); key.Width = double.NaN; key.Height = 24; key.MinWidth = 24; key.MinHeight = 0; key.Padding = new Thickness(6, 0, 6, 0); key.VerticalAlignment = VerticalAlignment.Center; // Words and a sign on the plate, no boxes inside a box.
            AutomationProperties.SetName(key, name); key.Click += (_, _) => act(); DockPanel.SetDock(key, Dock.Right); problemKeys.Add(key); toastLine!.Children.Insert(0, key); return key;
        }
        var words = new TextBlock { Text = problem.Label }; words.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); words.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont"); words.SetResourceReference(TextBlock.FontSizeProperty, "PanelBodySize");
        var cross = new TextBlock { Text = "\uE8BB", FontSize = 9 }; cross.SetResourceReference(TextBlock.ForegroundProperty, "PanelCloseBrush");
        Key(words, problem.Label, problem.Solve).Margin = new Thickness(10, -4, 0, -4); Key(cross, "知道了", () => { problem = null; EndToast(); }).Margin = new Thickness(0, -4, -8, -4);
        toastLine!.Children.Remove(problemKeys[1]); toastLine.Children.Insert(0, problemKeys[1]); // The cross at the very end.
    }

    private void ClearProblemKeys() { foreach (var key in problemKeys) toastLine!.Children.Remove(key); problemKeys.Clear(); }

    internal void ShowSaveProblem(string text, bool leaving = false)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ShowSaveProblem(text, leaving)); return; }
        if (toastLine is null) { ShowStatus(text); return; }
        ShowProblem(leaving ? "历史未保存，请检查磁盘空间" : "保存失败，请检查磁盘空间", leaving ? "重试退出" : "重试", async () =>
        {
            if (leaving) { problem = null; Quit(); return; }
            Store.Save(); Store.SaveSettings(); if (await Store.FlushAsync()) { problem = null; ShowStatus("已保存"); }
        }, () => Store.LastError is null && !leaving);
    }

    /// <summary>Writes a line whose count, if it has one, is coloured and rolls when only it has changed.</summary>
    private static void SayCount(TextBlock line, string text, string? numberBrush, bool roll)
    {
        AutomationProperties.SetName(line, text);
        // Only a count is taken, not a number that belongs to a name or a time.
        if (Regex.Match(text, @"\d+(?= ?[条张个项])") is not { Success: true, Length: < 9 } found) { line.Text = text; line.Tag = null; return; }
        string before = text[..found.Index], after = text[(found.Index + found.Length)..], shape = before + "#" + after + numberBrush;
        if (!Equals(line.Tag, shape) || line.Inlines.OfType<InlineUIContainer>().FirstOrDefault()?.Child is not RollingNumber number)
        {
            line.Text = ""; line.Inlines.Clear(); line.Tag = shape; roll = false; number = new RollingNumber();
            if (numberBrush is not null) { TextElement.SetFontWeight(number, FontWeights.SemiBold); number.SetResourceReference(TextElement.ForegroundProperty, numberBrush); }
            line.Inlines.Add(new Run(before)); line.Inlines.Add(new InlineUIContainer(number) { BaselineAlignment = BaselineAlignment.Baseline }); line.Inlines.Add(new Run(after));
        }
        number.Set(int.Parse(found.Value), roll);
    }

    private void ShowPanelToast(string text)
    {
        text = PanelWords.Say(text);
        // Arrivals in quick succession are counted together.
        string? arrival = text.StartsWith("新截图已收录", StringComparison.Ordinal) ? "张截图" : text.StartsWith("新图片已收录", StringComparison.Ordinal) ? "张图片"
            : text.StartsWith("新文件已收录", StringComparison.Ordinal) ? "个文件" : null;
        if (arrival is not null)
        {
            toastArrived = arrival == toastArrival && Toast.Visibility == Visibility.Visible ? toastArrived + 1 : 1;
            text = $"已收录 {toastArrived} {arrival}";
        }
        toastArrival = arrival; toastShowsSelection = false;
        bool deleted = text.StartsWith("已删除 ", StringComparison.Ordinal);
        PresentPanelToast(text, deleted ? "PanelCloseBrush" : "AccentBrush", deleted && Store.CanUndoDelete, deleted ? 5 : 3);
    }

    /// <summary>Says how many records are chosen each time that number changes, from two on.</summary>
    private void ToastSelection(int selected)
    {
        if (selected == toastSelection) return;
        toastSelection = selected;
        bool top = dragging && dragsUp && Tuning.DragHint == "Follow";
        // Counting on only rolls the number, which widens the box itself. Finding out the size of the box each time cost two layouts of the window for every record.
        if (selected > 1 && toastShowsSelection && toastAtTop == top && Toast.Visibility == Visibility.Visible)
        {
            if (MotionDriver.Current.HasChannel(toastLine!, "toast-size")) { MotionDriver.Current.Cancel(toastLine!, "toast-size"); LayPlate(0, 0); }
            SayCount(ToastText, $"已选 {selected} 条", "AccentBrush", true); ToastMotion.Show(Toast); toastTimer.Interval = TimeSpan.FromSeconds(dragging && dragsUp ? 1.2 : 2); CountToast(); return;
        }
        if (selected > 1) { toastArrival = null; PresentPanelToast($"已选 {selected} 条", "AccentBrush", false, dragging && dragsUp ? 1.2 : 2, top); toastShowsSelection = true; }
        else if (toastShowsSelection) { toastShowsSelection = false; EndToast(); }
    }

    /// <summary>Words that fit on one line never break, whatever size the box has on its way; only a message too long for the window takes two.</summary>
    private void FitToastWords()
    {
        var host = (FrameworkElement)Toast.Parent; ToastText.TextWrapping = TextWrapping.NoWrap; if (host.ActualWidth <= 0) return;
        Toast.InvalidateMeasure(); Toast.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (Toast.DesiredSize.Width > host.ActualWidth || ToastText.DesiredSize.Width >= ToastText.MaxWidth) ToastText.TextWrapping = TextWrapping.Wrap;
        Toast.InvalidateMeasure(); host.InvalidateMeasure();
    }

    /// <summary>One message after another in the same box: the box slides to its new size and the new words come up in it.</summary>
    private void ChangeToast(Action change)
    {
        var line = toastLine!; bool there = Toast.Visibility == Visibility.Visible && Toast.IsLoaded && Toast.ActualWidth > 0 && !toastAtTop && MotionPolicy.Allows(MotionDomain.Overlay); Size was = toastShade!.RenderSize; string said = AutomationProperties.GetName(ToastText); bool offered = toastUndo!.Visibility == Visibility.Visible;
        MotionDriver.Current.Cancel(line); LayPlate(0, 0); line.Opacity = 1; change();
        FitToastWords(); if (there) Toast.UpdateLayout(); Size now = Toast.RenderSize;
        if (!there) return;
        string says = AutomationProperties.GetName(ToastText);
        // The same words with another number only roll the number.
        if (Regex.Replace(said, @"\d+", "") != Regex.Replace(says, @"\d+", "") || offered != (toastUndo.Visibility == Visibility.Visible)) { line.Opacity = 0; MotionDriver.Current.Animate(line, "toast-words", 0, 1, MotionTokens.InsertFade, value => line.Opacity = value); }
        if (Math.Abs(was.Width - now.Width) < .5 && Math.Abs(was.Height - now.Height) < .5) return;
        // The words are laid out once, where they stay; only the plate goes from its old size to the new one, by whole pixels and alike at both ends.
        double unit = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(Toast).DpiScaleX; double Whole(double value) => Math.Round(value / unit) * unit;
        void Size(double at) => LayPlate(Whole((now.Width - was.Width) / 2 * (1 - at)), Whole((now.Height - was.Height) * (1 - at)));
        Size(0); MotionDriver.Current.Animate(line, "toast-size", 0, 1, MotionTokens.ToastSize, Size, () => LayPlate(0, 0));
    }

    /// <summary>While a drag goes up, the count stands in the header's second line, right after the source, out of the way of the hand; everything else is said at the bottom.</summary>
    private void PlaceToast(bool top)
    {
        if (toastAtTop == top) return;
        // It leaves the one place and comes in at the other; it never travels across the records.
        toastAtTop = top; MotionDriver.Current.Cancel(Toast); MotionDriver.Current.Cancel(toastLine!); Toast.Visibility = Visibility.Collapsed; Toast.Opacity = 1; Toast.Height = double.NaN;
        if (Toast.RenderTransform is System.Windows.Media.TranslateTransform shift) shift.Y = 0;
        DressToast();
        if (!top) { Toast.VerticalAlignment = VerticalAlignment.Bottom; Toast.HorizontalAlignment = HorizontalAlignment.Center; Toast.SetResourceReference(MarginProperty, "ToastMargin"); Toast.SetResourceReference(Border.PaddingProperty, "ToastPadding"); return; }
        // Part of the line it stands in: right after the source, in the source's size, without a box.
        var host = (FrameworkElement)Toast.Parent; double Edge(FrameworkElement part, double at) => part.TranslatePoint(new Point(at, 0), host).X;
        double left = Edge(FolderFilterButton, FolderFilterButton.ActualWidth), right = Edge(TypeFilterRow, TypeFilterRow.ActualWidth) - 28 * (panelActions.Length + 1);
        if (panelUpdate is { IsVisible: true }) left = Math.Max(left, Edge(panelUpdate, panelUpdate.ActualWidth));
        Toast.VerticalAlignment = VerticalAlignment.Top; Toast.HorizontalAlignment = HorizontalAlignment.Left; Toast.Padding = new Thickness(0); Toast.Height = TypeFilterRow.ActualHeight;
        Toast.Margin = new Thickness(Math.Max(0, Math.Min(left + 8, right - 56)), TypeFilterRow.TranslatePoint(new Point(), host).Y, 0, 0);
    }

    private void PresentPanelToast(string text, string numberBrush, bool undo, double seconds, bool top = false)
    {
        sampleShown = false; PlaceToast(top);
        ChangeToast(() =>
        {
            SayCount(ToastText, text, numberBrush, Toast.Visibility == Visibility.Visible);
            toastUndo!.Visibility = undo ? Visibility.Visible : Visibility.Collapsed; Toast.IsHitTestVisible = !top; // At the bottom it can be pushed away; at the top the keys beside it stay in reach.
            toastHolds = false; ClearProblemKeys();
        });
        ToastMotion.Show(Toast);
        toastTimer.Interval = TimeSpan.FromSeconds(seconds); CountToast();
    }
}
