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

    private void BuildPanelToast()
    {
        Toast.Child = null;
        toastUndo = new Button { Style = (Style)FindResource("ToolbarButton"), Visibility = Visibility.Collapsed }; KeyMap.Tell(Store.Settings); toastUndo.SetResourceReference(ToolTipProperty, "UndoKeyTip");
        StylePanelButton(toastUndo); toastUndo.Margin = new Thickness(8, -4, -8, -4); toastUndo.FontSize = 14 * RowActionStrip.Evenness("\uE7A7");
        toastUndo.SetResourceReference(ForegroundProperty, "PanelCloseBrush"); AutomationProperties.SetName(toastUndo, "撤销删除");
        // Drawn, as heavy as the ring around it: the sign of the font stays thin even in bold.
        var sign = new System.Windows.Shapes.Path { Name = "UndoSign", Data = System.Windows.Media.Geometry.Parse("M4.5,1.5 L1.5,4.5 L4.5,7.5 M1.5,4.5 H7.6 A2.7,2.7 0 0 1 7.6,9.9 H5.2"), StrokeThickness = 1.8, StrokeLineJoin = System.Windows.Media.PenLineJoin.Round, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round, StrokeEndLineCap = System.Windows.Media.PenLineCap.Round, Width = 12, Height = 11.4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        toastRing = new CountdownRing { Width = 24, Height = 24 }; toastRing.SetResourceReference(CountdownRing.InkProperty, "PanelCloseBrush"); toastUndo.Content = new Grid { Children = { toastRing, sign } };
        sign.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = toastUndo });
        toastUndo.Click += (_, _) => UndoHistoryDelete();
        ToastText.VerticalAlignment = VerticalAlignment.Center;
        var line = toastLine = new DockPanel(); DockPanel.SetDock(toastUndo, Dock.Right); line.Children.Add(toastUndo); line.Children.Add(ToastText);
        // It floats on the header's glass, over the records or over the settings, and follows the same choice.
        var shift = new System.Windows.Media.TranslateTransform(); Toast.RenderTransform = shift;
        toastGlass = new GlassPane(() => SettingsOverlay.IsVisible ? SettingsContent : HistoryList, shift);
        Toast.Child = new Grid { Children = { toastGlass, line } };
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
            var key = new Button { Style = (Style)FindResource("ToolbarButton"), Content = content, Width = double.NaN, Height = 28, Padding = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(key, name); key.Click += (_, _) => act(); DockPanel.SetDock(key, Dock.Right); problemKeys.Add(key); toastLine!.Children.Insert(0, key); return key;
        }
        var words = new TextBlock { Text = problem.Label }; words.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); words.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont"); words.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize");
        var cross = new TextBlock { Text = "\uE8BB", FontSize = 10 }; cross.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Key(words, problem.Label, problem.Solve).Margin = new Thickness(8, -4, 0, -4); Key(cross, "知道了", () => { problem = null; EndToast(); }).Margin = new Thickness(0, -4, -8, -4);
        toastLine!.Children.Remove(problemKeys[1]); toastLine.Children.Insert(0, problemKeys[1]); // The cross at the very end.
    }

    private void ClearProblemKeys() { foreach (var key in problemKeys) toastLine!.Children.Remove(key); problemKeys.Clear(); }

    internal void ShowSaveProblem(string text, bool leaving = false)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ShowSaveProblem(text, leaving)); return; }
        if (toastLine is null) { ShowStatus(text); return; }
        ShowProblem(leaving ? "历史还没保存，先没有退出。请看看磁盘空间。" : "新记录还没保存到磁盘。请看看磁盘空间。", leaving ? "再次退出" : "重试", async () =>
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
        // Arrivals in quick succession are counted together.
        string? arrival = text.StartsWith("新截图已收录", StringComparison.Ordinal) ? "张新截图" : text.StartsWith("新图片已收录", StringComparison.Ordinal) ? "张新图片"
            : text.StartsWith("新文件已收录", StringComparison.Ordinal) ? "个新文件" : null;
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
        if (selected > 1) { toastArrival = null; PresentPanelToast($"已选 {selected} 条", "AccentBrush", false, dragging && dragsUp ? 1.2 : 2, dragging && dragsUp && Tuning.DragHint == "Follow"); toastShowsSelection = true; }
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
        var line = toastLine!; bool there = Toast.Visibility == Visibility.Visible && Toast.IsLoaded && Toast.ActualWidth > 0 && MotionPolicy.Allows(MotionDomain.Overlay); Size was = Toast.RenderSize; string said = AutomationProperties.GetName(ToastText); bool offered = toastUndo!.Visibility == Visibility.Visible;
        MotionDriver.Current.Cancel(line); Toast.Width = line.Width = double.NaN; Toast.Height = toastAtTop ? TypeFilterRow.ActualHeight : double.NaN; line.Opacity = 1; line.HorizontalAlignment = HorizontalAlignment.Stretch; change();
        // The number may still be rolling to its new width: the box goes to where that ends.
        var number = ToastText.Inlines.OfType<InlineUIContainer>().FirstOrDefault()?.Child as RollingNumber; if (number is not null) number.Settled = true;
        FitToastWords(); if (there) Toast.UpdateLayout(); Size now = Toast.RenderSize; double full = Math.Ceiling(line.ActualWidth) + 1; if (number is not null) number.Settled = false;
        if (!there) return;
        string says = AutomationProperties.GetName(ToastText);
        // The same words with another number only roll the number.
        if (Regex.Replace(said, @"\d+", "") != Regex.Replace(says, @"\d+", "") || offered != (toastUndo.Visibility == Visibility.Visible)) { line.Opacity = .4; MotionDriver.Current.Animate(line, "toast-words", .4, 1, MotionTokens.InsertFade, value => line.Opacity = value); }
        if (Math.Abs(was.Width - now.Width) < .5 && Math.Abs(was.Height - now.Height) < .5) return;
        line.Width = full; line.HorizontalAlignment = HorizontalAlignment.Center;
        void Size(double at) { Toast.Width = was.Width + (now.Width - was.Width) * at; Toast.Height = was.Height + (now.Height - was.Height) * at; }
        Size(0); MotionDriver.Current.Animate(line, "toast-size", 0, 1, MotionTokens.ToastSize, Size, () => { Toast.Width = line.Width = double.NaN; Toast.Height = toastAtTop ? TypeFilterRow.ActualHeight : double.NaN; line.HorizontalAlignment = HorizontalAlignment.Stretch; });
    }

    /// <summary>While a drag goes up, the count stands in the middle of the header's second line, out of the way of the hand; everything else is said at the bottom.</summary>
    private void PlaceToast(bool top)
    {
        if (toastAtTop == top) return;
        // It leaves the one place and comes in at the other; it never travels across the records.
        toastAtTop = top; MotionDriver.Current.Cancel(Toast); MotionDriver.Current.Cancel(toastLine!); Toast.Visibility = Visibility.Collapsed; Toast.Opacity = 1; Toast.Width = Toast.Height = toastLine!.Width = double.NaN;
        if (Toast.RenderTransform is System.Windows.Media.TranslateTransform shift) shift.Y = 0;
        if (!top) { Toast.VerticalAlignment = VerticalAlignment.Bottom; Toast.SetResourceReference(MarginProperty, "ToastMargin"); Toast.SetResourceReference(Border.PaddingProperty, "ToastPadding"); return; }
        var host = (FrameworkElement)Toast.Parent; var inside = (Thickness)FindResource("ToastPadding"); double high = TypeFilterRow.ActualHeight;
        double left = FolderFilterButton.TranslatePoint(new Point(FolderFilterButton.ActualWidth, 0), host).X, right = TypeFilterRow.TranslatePoint(new Point(TypeFilterRow.ActualWidth, 0), host).X - 28 * (panelActions.Length + 1), middle = host.ActualWidth / 2;
        // Where the keys come close in a narrow window it stands in the middle of what is free.
        if (middle - 50 < left || middle + 50 > right) middle = Math.Max((left + right) / 2, left + 46);
        Toast.VerticalAlignment = VerticalAlignment.Top; Toast.Padding = new Thickness(inside.Left, 0, inside.Right, 0); Toast.Height = high;
        Toast.Margin = new Thickness(Math.Max(0, 2 * middle - host.ActualWidth), TypeFilterRow.TranslatePoint(new Point(), host).Y, Math.Max(0, host.ActualWidth - 2 * middle), 0);
    }

    private void PresentPanelToast(string text, string numberBrush, bool undo, double seconds, bool top = false)
    {
        PlaceToast(top);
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
