using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>What cannot be undone is asked about in its own line, not in a window of its own.</summary>
public sealed partial class SettingsPanel
{
    /// <summary>A line that turns into its question, with a no and a yes at its end. The question is only words. Leaving it, Esc, or a press anywhere else is a no.</summary>
    private sealed class Asking
    {
        internal required StackPanel Whole; internal required Button Row, No, Back, Yes; internal required TextBlock Question, About; internal required Grid Line; internal required Drawer Below; internal required Func<(string Question, string About)?> Ask;
        internal bool Open;
        /// <summary>Cannot be taken back: what stands below is said in red.</summary>
        internal bool Final;
    }
    private readonly List<Asking> askings = new();
    private Asking? clearing;

    private Asking AddAsking(Panel card, string title, string yes, Func<(string Question, string About)?> ask, Action act)
    {
        Asking? mine = null; var row = Button(title, () => Turn(mine!, true)); var no = Button("", () => { }); // The question, laid out as the line it stands in for.

        var go = Button(yes, () => { Turn(mine!, false); act(); });
        AsRow(no); var question = (TextBlock)((DockPanel)no.Content).Children[1]; question.Margin = new Thickness(0, 0, 112, 0); no.Focusable = no.IsHitTestVisible = false;
        var back = Button("取消", () => { Turn(mine!, false); mine!.Row.Focus(); }); back.Name = "AskingBack";
        var line = new Grid { Visibility = Visibility.Collapsed, MinHeight = 36, Children = { no } }; Framed(go, danger: true, plain: true); Framed(back, plain: true);
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { back, go } }; line.Children.Add(keys);
        var about = Note(""); about.Margin = new Thickness(0, 0, 0, 10); // Away from what follows; how close it comes to its question is the drawer's doing, which would cut off what stands above its own edge.
         about.Name = "AskingAbout"; var below = new Drawer { Child = about, Visibility = Visibility.Collapsed };
        var whole = new StackPanel { Children = { new Grid { Children = { row, line } }, below } }; card.Children.Add(whole);
        mine = new Asking { Whole = whole, Row = row, No = no, Back = back, Yes = go, Question = question, About = about, Line = line, Below = below, Ask = ask };
        if (askings.Count == 0)
        {
            PreviewMouseDown += (_, _) => { foreach (var open in askings.Where(one => one.Open && !one.Whole.IsMouseOver)) Turn(open, false); };
            IsVisibleChanged += (_, _) => { if (!IsVisible) DropAskings(); };
        }
        askings.Add(mine); return mine;
    }

    private void Turn(Asking asking, bool open, bool animate = true)
    {
        if (asking.Open == open) return;
        if (open)
        {
            if (asking.Ask() is not { } said) return;
            foreach (var other in askings.Where(one => one.Open)) Turn(other, false);
            asking.Question.Inlines.Clear(); // How many go is the word to see.
            foreach (var part in System.Text.RegularExpressions.Regex.Split(said.Question, @"(\d+)")) { var run = new System.Windows.Documents.Run(part); if (part.Length > 0 && char.IsAsciiDigit(part[0])) run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "PanelCloseBrush"); asking.Question.Inlines.Add(run); }
            AutomationProperties.SetName(asking.No, said.Question); asking.About.Text = said.About; asking.About.FontSize = Math.Max(10, owner.Tuning.CaptionSize - 1); asking.About.LineHeight = Math.Round(asking.About.FontSize * 1.45); asking.About.SetResourceReference(TextBlock.ForegroundProperty, asking.Final ? "PanelCloseBrush" : "MutedBrush");
        }
        if (open && asking.Row.ActualHeight > 0) asking.Line.MinHeight = asking.No.MinHeight = asking.Row.ActualHeight; // The question is as high as its line, or all would jump by the difference when they change places.
        asking.Open = open; asking.Row.IsHitTestVisible = !open; asking.Line.Visibility = asking.Below.Visibility = Visibility.Visible; asking.Row.Visibility = Visibility.Visible;
        void Show(double at) { asking.Row.Opacity = Math.Clamp(1 - at * 2, 0, 1); asking.Line.Opacity = Math.Clamp(at * 2 - 1, 0, 1); asking.Below.Shown = at; asking.Below.Margin = new Thickness(0, -5 * at, 0, 0); asking.Below.Opacity = at; if (asking.Open && IsVisible) KeepInView(asking.Whole); }
        void Rest() { Show(open ? 1 : 0); asking.Line.Visibility = asking.Below.Visibility = open ? Visibility.Visible : Visibility.Collapsed; asking.Row.Visibility = open ? Visibility.Hidden : Visibility.Visible; }
        MotionDriver.Current.Cancel(asking.Whole);
        if (!animate || !IsVisible || !MotionPolicy.Allows(MotionDomain.Overlay)) Rest();
        else MotionDriver.Current.Animate(asking.Whole, "asking", asking.Below.Shown, open ? 1 : 0, MotionTokens.Drawer, Show, Rest);
        if (open && IsVisible) asking.Back.Focus(); // Enter by habit takes nothing away.
    }

    private void DropAskings() { foreach (var open in askings.Where(one => one.Open)) Turn(open, false, animate: false); }

    /// <summary>Esc says no to an open question first; false when there is none.</summary>
    internal bool CancelAsking()
    {
        var open = askings.FirstOrDefault(one => one.Open); if (open is null) return false;
        Turn(open, false); open.Row.Focus(); return true;
    }

    /// <summary>The same question for the commands outside of the settings.</summary>
    internal void AskToClear() { if (clearing is not null) Turn(clearing, true); }

    private void BuildClearing(Panel card)
    {
        clearing = AddAsking(card, "清空全部历史…", "清空", () =>
        {
            int favorites = owner.Store.Items.Count(item => item.IsFavorite), leaving = owner.Store.Items.Count - favorites;
            if (leaving == 0) { owner.ShowStatus(favorites > 0 ? "只剩收藏的记录，没有可清空的" : "还没有记录，不用清空"); return null; }
            return ($"清空 {leaving} 条记录？", "不能撤销，原文件不会删。" + (favorites > 0 ? $"{favorites} 条收藏会留下。" : ""));
        }, () => { owner.ClearHistory(); owner.ShowStatus("已清空全部历史记录"); });
        clearing.Final = true; clearing.Row.Name = "ClearHistoryButton"; AsRow(clearing.Row, danger: true);
    }

    /// <summary>How many old records there are stands in the line itself; the line asks and then takes them away.</summary>
    private void BuildOldHistory(StackPanel card)
    {
        int days = 30; ClipItem[] old = []; Asking asking = null!; Button row = null!; TextBlock number = null!;
        card.Children.Add(ChoiceRow("只留最近", ["7 天", "30 天", "90 天"], ["7", "30", "90"], () => days.ToString(), value => { days = int.Parse(value); if (asking.Open) Turn(asking, false); Count(); }));
        asking = AddAsking(card, "清理更早的记录", "清理", () => { Count(); return old.Length == 0 ? null : ($"清理 {old.Length} 条记录？", $"{days} 天以前的。置顶、收藏的和原文件都不动，按 Ctrl+Z 可以撤销。"); },
            () => { int count = owner.CleanOldHistory(old, days); Count(); owner.ShowStatus($"已清理 {count} 条旧记录"); });
        row = asking.Row; row.Name = "CleanOldHistoryButton"; AsRow(row); number = (TextBlock)((DockPanel)row.Content).Children[0]; number.ClearValue(TextBlock.FontFamilyProperty); number.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize");
        void Count()
        {
            old = owner.OldHistory(days); number.Text = old.Length == 0 ? "没有" : $"{old.Length} 条"; row.IsEnabled = old.Length > 0; row.Opacity = 1;
            ((TextBlock)((DockPanel)row.Content).Children[1]).SetResourceReference(TextBlock.ForegroundProperty, old.Length > 0 ? "PanelCloseBrush" : "MutedBrush"); AutomationProperties.SetItemStatus(row, number.Text);
        }
        row.IsVisibleChanged += (_, _) => { if (row.IsVisible && !asking.Open) Count(); }; refreshControls.Add(Count); Count();
    }

    /// <summary>The keys of the list and of the preview, behind a line that opens in place. Each is changed like the shortcuts above it.</summary>
    private void BuildOtherKeys(StackPanel card)
    {
        var fold = AddFold(card, "其他按键"); fold.Head.Name = "OtherKeysFold"; Button? back = null;
        void Follow() { KeyMap.Tell(S); if (back is not null) back.Visibility = KeyMap.Changed(S) ? Visibility.Visible : Visibility.Collapsed; }
        void Group(string title, Func<KeyMap.Command, bool> mine)
        {
            var caption = Caption(title); caption.Margin = new Thickness(0, fold.Inner.Children.Count == 0 ? 8 : 24, 0, 4); fold.Inner.Children.Add(caption);
            var rows = new StackPanel { Margin = new Thickness(12, 0, 0, 0) }; fold.Inner.Children.Add(rows); // They stand in from the name they belong to.
            foreach (var command in KeyMap.Commands.Where(mine))
                rows.Children.Add(ShortcutRow(command.Label, () => KeyMap.Show(KeyMap.Of(S, command)), value => TakeKey(command, value), KeyMap.Pressed, takesEscape: command.Name == "Close"));
        }
        Group("在列表里", command => command.List); Group("预览时", command => command.Preview && !command.List);
        back = Button("恢复默认按键", () => { S.ActionKeys = null; owner.Store.SaveSettings(); foreach (var refresh in RefreshTarget) refresh(); Follow(); RestoreFocusWithoutScrolling(fold.Head); });
        back.Name = "KeysBackButton"; back.HorizontalAlignment = HorizontalAlignment.Right; back.Margin = new Thickness(0, 8, 0, 8); fold.Inner.Children.Add(back); followKeys = Follow; refreshControls.Add(Follow); Follow();
    }
    private Action? followKeys;

    internal bool TakeKey(KeyMap.Command command, string value)
    {
        if (KeyMap.Set(S, command, value) is { } trouble) { Complain(trouble, trouble); return false; }
        owner.Store.SaveSettings(); followKeys?.Invoke(); return true;
    }

    private readonly List<Action> followers = new();

    /// <summary>Stays in sight but grey, switches too, while there is nothing it could apply to.</summary>
    private void GreyWhile(FrameworkElement part, Func<bool> idle)
    {
        void Follow()
        {
            bool grey = idle(); part.IsEnabled = !grey;
            if (grey) { if (part.TryFindResource("ScrollThumbBrush") is Brush dull) part.Resources["AccentBrush"] = part.Resources["ToggleOnBrush"] = dull; if (part.TryFindResource("ToggleKnobBrush") is Brush knob) part.Resources["OnAccentBrush"] = part.Resources["ToggleOnKnobBrush"] = knob; } else { part.Resources.Remove("AccentBrush"); part.Resources.Remove("OnAccentBrush"); part.Resources.Remove("ToggleOnBrush"); part.Resources.Remove("ToggleOnKnobBrush"); }
            foreach (var fold in folds.Where(fold => part.IsAncestorOf(fold.Whole))) if (grey) fold.Open(false);
        }
        followers.Add(Follow); refreshControls.Add(Follow); Follow();
    }

    /// <summary>The whole field takes the press, not just the line of text in it.</summary>
    private void AimAt(TextBox input)
    {
        input.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (input.Template.FindName("PART_ContentHost", input) is not FrameworkElement text || new Rect(text.RenderSize).Contains(e.GetPosition(text))) return;
            e.Handled = true; input.Focus(); Point at = e.GetPosition(input); input.UpdateLayout();
            if (!input.IsReadOnly) { at.Y = input.ActualHeight / 2; int near = input.GetCharacterIndexFromPoint(at, true); if (near >= 0) { Rect edge = input.GetRectFromCharacterIndex(near), far = input.GetRectFromCharacterIndex(near, true); input.CaretIndex = !far.IsEmpty && at.X > (edge.X + far.X) / 2 ? near + 1 : near; } }
        };
    }
}
