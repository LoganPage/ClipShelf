using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ClipShelf;

public partial class SettingsPanel
{
    /// <summary>
    /// The whole way to a new version in one place: the ring, what it is about, and the one key that goes on. Only the words, the
    /// ring and the key change from step to step; nothing opens over the page and nothing jumps.
    /// </summary>
    private void AddUpdateStage(StackPanel card)
    {
        var ring = new UpdateRing(48, large: true) { Name = "UpdateStageRing" };
        TextBlock Words(string name, string size, string brush) { var words = new TextBlock { Name = name, TextWrapping = TextWrapping.Wrap }; words.SetResourceReference(TextBlock.FontSizeProperty, size); words.SetResourceReference(TextBlock.ForegroundProperty, brush); return words; }
        var title = Words("UpdateStageTitle", "PanelBodySize", "TextBrush"); var line = Words("UpdateStageLine", "PanelCaptionSize", "MutedBrush"); line.Margin = new Thickness(0, 4, 0, 0); AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        var said = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Children = { title, line } };
        var key = Button("检查更新", () => owner.RunUpdateAction()); key.Name = "CheckForUpdatesButton"; key.VerticalAlignment = VerticalAlignment.Center; key.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); key.FontWeight = FontWeights.Normal;
        var row = new Grid { MinHeight = 56, Margin = new Thickness(0, 4, 0, 4) }; foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Grid.SetColumn(said, 1); Grid.SetColumn(key, 2); row.Children.Add(ring); row.Children.Add(said); row.Children.Add(key);
        // What is new stays from the offer to the restart, so the page keeps its length while things happen.
        var notes = new StackPanel { Name = "UpdateStageNotes" }; var room = new Border { Child = notes, ClipToBounds = true, Visibility = Visibility.Collapsed };
        card.Children.Add(row); card.Children.Add(room);

        string? shown = null; string about = "";
        void Refresh()
        {
            var step = owner.UpdateNow; var release = owner.UpdateOffer; double percent = Math.Clamp(owner.UpdatePercent ?? 0, 0, 100);
            bool looking = step == UpdateStep.None && owner.UpdateBusy, latest = step == UpdateStep.None && !looking && owner.UpdateIsLatest;
            string size = release is { Size: > 0 } ? MainWindow.Megabytes(release.Size) : "";
            title.Text = "ClipShelf " + (release?.Version ?? WindowsUpdateService.CurrentVersion);
            line.Text = step switch
            {
                UpdateStep.Offered => $"现在是 {WindowsUpdateService.CurrentVersion}" + (size.Length > 0 ? " · " + size : ""),
                UpdateStep.Downloading => size.Length > 0 ? $"已下载 {release!.Size * percent / 100 / 1048576:0} / {size}，可以照常使用" : "正在下载，可以照常使用",
                UpdateStep.Checking => "下载好了，正在校验…", UpdateStep.Ready => "重启生效，历史和设置都保留", UpdateStep.Installing => "正在保存历史，随后自动重启", UpdateStep.Failed => owner.UpdateFailure ?? "",
                _ => looking ? "正在检查…" : latest ? "已经是最新版" : owner.UpdateStatus == MainWindow.UpdateUntouched ? "现在的版本" : owner.UpdateStatus,
            };
            line.SetResourceReference(TextBlock.ForegroundProperty, step == UpdateStep.Failed ? "PanelCloseBrush" : "MutedBrush");
            ring.Show(step, percent, looking, latest);
            string now = $"{step} {looking} {latest}"; if (now == shown) return;
            bool first = shown is null; shown = now;
            string label = step switch { UpdateStep.Offered => "下载更新", UpdateStep.Downloading => "取消", UpdateStep.Ready => "重启并更新", UpdateStep.Failed => "重试", _ => looking ? "取消" : "检查更新" };
            bool leads = step is UpdateStep.Offered or UpdateStep.Ready or UpdateStep.Failed; bool typed = key.IsKeyboardFocused;
            key.Content = label; AutomationProperties.SetName(key, label); PanelButtonLook.Dress(key, leads ? "Fill" : owner.Tuning.Button);
            if (leads) { key.SetResourceReference(BackgroundProperty, "AccentBrush"); key.SetResourceReference(ForegroundProperty, "OnAccentBrush"); }
            // Past the point of return there is nothing to press; its place stays, so the words do not move.
            key.Visibility = step is UpdateStep.Checking or UpdateStep.Installing ? Visibility.Hidden : Visibility.Visible; key.IsEnabled = !owner.UpdateInstalling; if (typed && key.IsVisible) key.Focus();
            if (!first) { PanelMotion.Rise(line); if (key.IsVisible) PanelMotion.Rise(key); }
            Unfold(release is null ? "" : string.Join("\n", MainWindow.UpdateNotes(release.Notes)), first);
        }

        void Unfold(string text, bool first)
        {
            if (text == about) return;
            double from = room.IsVisible ? room.ActualHeight : 0; about = text;
            if (text.Length > 0)
            {
                notes.Children.Clear(); double above = 4;
                foreach (string point in text.Split('\n')) { var words = Words("", "PanelCaptionSize", "TextBrush"); words.Text = "· " + point; words.Margin = new Thickness(60, above, 0, 0); notes.Children.Add(words); above = 6; }
                ((FrameworkElement)notes.Children[^1]).Margin = new Thickness(60, notes.Children.Count > 1 ? 6 : 4, 0, 8);
            }
            room.Visibility = Visibility.Visible; room.Height = double.NaN; if (IsLoaded) room.UpdateLayout(); double to = text.Length > 0 ? room.ActualHeight : 0;
            void Rest() { room.Height = double.NaN; room.Opacity = 1; room.Visibility = about.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
            if (first || !IsVisible || !room.IsVisible || !MotionPolicy.Allows(MotionDomain.Overlay)) { MotionDriver.Current.Cancel(room); Rest(); return; }
            double most = Math.Max(1, Math.Max(from, to)); room.Height = from;
            MotionDriver.Current.Animate(room, "fold", from, to, MotionTokens.SettingsFold(to - from), at => { room.Height = Math.Max(0, at); room.Opacity = Math.Clamp(room.Height / most, 0, 1); if (to > 0) KeepInView(card); }, Rest);
        }

        Loaded += (_, _) => { owner.UpdateChanged += Refresh; Refresh(); }; Unloaded += (_, _) => owner.UpdateChanged -= Refresh; Refresh();
    }
}
