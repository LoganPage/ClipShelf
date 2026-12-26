using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ClipShelf;

internal enum UpdateStep { None, Offered, Downloading, Checking, Ready, Installing, Failed }

/// <summary>The panel's way to a new version: see what it brings, download while working on, restart when it suits, be told that it is done.</summary>
public partial class MainWindow
{
    private Popup? updateCard;
    private StackPanel? updateCardBody;
    private Border? updateFill;
    private TextBlock? updateLine;
    private UpdateStep updateCardStep;
    private double updateShown;
    private string? updateFailure;
    /// <summary>Downloaded and checked, waiting for the user to restart.</summary>
    private string? readyUpdateStage;
    private const double UpdateCardWidth = 264, UpdateCardInside = 12;

    internal UpdateStep UpdateNow => UpdateInstalling ? UpdateStep.Installing : updateCancellation is not null && availableUpdate is not null ? updatePercent is >= 100 ? UpdateStep.Checking : UpdateStep.Downloading
        : availableUpdate is null ? UpdateStep.None : readyUpdateStage is not null ? UpdateStep.Ready : updateFailure is not null ? UpdateStep.Failed : UpdateStep.Offered;
    internal Popup? UpdateCard => updateCard;

    private void BuildUpdateCard()
    {
        updateCardBody = new StackPanel { Width = UpdateCardWidth - 2 * UpdateCardInside - 2 };
        KeyboardNavigation.SetTabNavigation(updateCardBody, KeyboardNavigationMode.Cycle);
        var surface = new SmoothBorder { Child = updateCardBody, Width = UpdateCardWidth, BorderThickness = new Thickness(1), Padding = new Thickness(UpdateCardInside), SnapsToDevicePixels = true };
        surface.SetResourceReference(MarginProperty, "SourceMenuRoom"); surface.SetResourceReference(EffectProperty, "MenuShadow"); surface.SetResourceReference(Border.BackgroundProperty, "MenuSurfaceBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "MenuBorderBrush"); surface.SetResourceReference(Border.CornerRadiusProperty, "OverlayCorners");
        var host = new Grid { Children = { surface }, Background = System.Windows.Media.Brushes.Transparent, UseLayoutRounding = true }; host.SetResourceReference(MarginProperty, "SourceMenuOuterRoom");
        updateCard = new Popup { Child = host, Placement = PlacementMode.Bottom, AllowsTransparency = true };
        updateCard.SetResourceReference(Popup.VerticalOffsetProperty, "SourceMenuShiftY");
        TypeFilterRow.Children.Add(updateCard); UpdateChanged += RefreshPanelUpdate;
        panelUpdate!.Click += (_, _) =>
        {
            if (updateCard.IsOpen) return;
            // It opens under its key, but no further right than the window's own margin.
            double left = panelUpdate.TranslatePoint(new Point(), this).X, over = Math.Max(0, left + UpdateCardWidth + 16 - ActualWidth);
            updateCard.HorizontalOffset = (double)FindResource("SourceMenuShiftX") - Math.Min(over, Math.Max(0, left - 16)); FillUpdateCard();
        };
        PopupToggle.AttachRolling(panelUpdate, updateCard, host, surface, updateCardBody, _ => { });
        updateCard.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { PopupToggle.Close(updateCard); e.Handled = true; } };
    }

    /// <summary>What the key in the bar says at each step.</summary>
    private string UpdateWords() => UpdateNow switch
    {
        UpdateStep.Downloading => $"下载中 {updatePercent ?? 0:0}%", UpdateStep.Checking => "正在校验…", UpdateStep.Ready => "重启更新",
        UpdateStep.Installing => "正在重启…", UpdateStep.Failed => "更新没完成", _ => $"更新到 {availableUpdate?.Version}",
    };

    private void RefreshUpdateCard()
    {
        if (updateCard?.IsOpen != true) return;
        if (UpdateNow == UpdateStep.None) { PopupToggle.Close(updateCard); return; }
        if (UpdateNow == updateCardStep && UpdateNow == UpdateStep.Downloading) { ShowUpdateProgress(); return; }
        FillUpdateCard();
    }

    private void FillUpdateCard()
    {
        if (availableUpdate is not { } release) return;
        updateCardStep = UpdateNow; var body = updateCardBody!; bool typed = body.IsKeyboardFocusWithin; body.Children.Clear(); updateFill = null; updateLine = null;
        TextBlock Words(string text, bool caption, double above, string brush = "TextBrush")
        {
            var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, above, 0, 0) };
            words.SetResourceReference(TextBlock.FontSizeProperty, caption ? "PanelCaptionSize" : "PanelBodySize"); words.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont"); words.SetResourceReference(TextBlock.ForegroundProperty, brush);
            body.Children.Add(words); return words;
        }
        Words($"ClipShelf {release.Version}", false, 0).FontWeight = FontWeights.SemiBold;
        Words($"现在是 {WindowsUpdateService.CurrentVersion}" + (release.Size > 0 ? $" · {Megabytes(release.Size)}" : ""), true, 4, "MutedBrush");
        if (updateCardStep is UpdateStep.Offered or UpdateStep.Failed)
        {
            double above = 12; foreach (string line in UpdateNotes(release.Notes)) { Words("· " + line, true, above); above = 4; }
        }
        if (updateCardStep is UpdateStep.Downloading or UpdateStep.Checking)
        {
            updateFill = new SmoothBorder { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left }; updateFill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var track = new SmoothBorder { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 16, 0, 0), Child = updateFill }; track.SetResourceReference(Border.BackgroundProperty, "PanelTrackBrush"); body.Children.Add(track);
        }
        updateLine = Words("", true, 12, updateCardStep == UpdateStep.Failed ? "PanelCloseBrush" : "MutedBrush"); AutomationProperties.SetLiveSetting(updateLine, AutomationLiveSetting.Polite);
        updateLine.Text = updateCardStep switch
        {
            UpdateStep.Offered => "下载时可以照常使用，下载好后由你决定什么时候重启。", UpdateStep.Checking => "下载好了，正在校验…",
            UpdateStep.Ready => "已经下载好。重启后生效，历史和设置都会保留。", UpdateStep.Installing => "正在保存历史，随后自动重启。", UpdateStep.Failed => updateFailure!, _ => "",
        };
        var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; body.Children.Add(keys);
        void Key(string label, bool main, Action act)
        {
            var key = new Button { Style = (Style)Application.Current.FindResource("SettingsButton"), Content = label, Margin = new Thickness(keys.Children.Count > 0 ? 8 : 0, 0, 0, 0) };
            PanelButtonLook.Dress(key, main ? "Fill" : "Outline"); key.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); key.SetResourceReference(FontFamilyProperty, "UiFont"); AutomationProperties.SetName(key, label);
            if (main) { key.SetResourceReference(BackgroundProperty, "AccentBrush"); key.SetResourceReference(ForegroundProperty, "OnAccentBrush"); }
            key.Click += (_, _) => act(); keys.Children.Add(key); if (main && typed) key.Focus();
        }
        void Later() => PopupToggle.Close(updateCard!);
        switch (updateCardStep)
        {
            case UpdateStep.Offered: Key("以后再说", false, Later); Key("下载更新", true, RunUpdateAction); break;
            case UpdateStep.Failed: Key("以后再说", false, Later); Key("重试", true, RunUpdateAction); break;
            case UpdateStep.Downloading: Key("取消下载", false, RunUpdateAction); break;
            case UpdateStep.Ready: Key("稍后重启", false, Later); Key("重启并更新", true, RunUpdateAction); break;
            default: keys.Visibility = Visibility.Collapsed; break;
        }
        ShowUpdateProgress(first: true);
    }

    private void ShowUpdateProgress(bool first = false)
    {
        if (updateFill is not { } fill || availableUpdate is not { } release) return;
        double percent = Math.Clamp(updatePercent ?? 0, 0, 100), whole = updateCardBody!.Width;
        if (updateCardStep == UpdateStep.Downloading) updateLine!.Text = release.Size > 0 ? $"已下载 {release.Size * percent / 100 / 1048576:0} / {Megabytes(release.Size)}" : $"已下载 {percent:0}%";
        void Step(double value) { updateShown = value; fill.Width = Math.Max(0, whole * value / 100); }
        if (first && updateCardStep == UpdateStep.Downloading || !MotionPolicy.Allows(MotionDomain.Overlay)) { Step(percent); return; }
        Step(updateShown); MotionDriver.Current.Animate(updateCardBody, "update-progress", updateShown, percent, MotionTokens.Drawer, value => { if (ReferenceEquals(fill, updateFill)) Step(value); }, () => { });
    }

    private static string Megabytes(long bytes) => $"{Math.Max(1, bytes / 1048576d):0} MB";

    /// <summary>The first few points of the release's own text, without its markup.</summary>
    internal static IReadOnlyList<string> UpdateNotes(string? text) => (text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
        .Select(line => System.Text.RegularExpressions.Regex.Replace(line[2..].Replace("**", "").Replace("`", ""), @"\[([^\]]*)\]\([^)]*\)", "$1").Trim()).Where(line => line.Length > 0).Select(line => line.Length > 60 ? line[..59] + "…" : line).Take(4).ToArray();

    /// <summary>The first start of a newer version says so, once.</summary>
    private void TellUpdated()
    {
        string now = WindowsUpdateService.CurrentVersion.ToString(), before = Store.Settings.LastVersion ?? ""; if (before == now) return;
        Store.Settings.LastVersion = now; Store.SaveSettings();
        if (Version.TryParse(before, out var old) && old < WindowsUpdateService.CurrentVersion) ShowStatus($"已更新到 {now}");
    }

    // ---- The board plays the whole way through. Nothing is asked of the network, downloaded, installed or restarted.
    private WindowsRelease? updateBeforeRehearsal;
    internal bool UpdateRehearsal { get; private set; }
    internal bool RehearseFailure { get; set; }
    /// <summary>How long the pretended download takes; a test shortens it.</summary>
    internal TimeSpan RehearsalLength { get; set; } = TimeSpan.FromSeconds(6);

    internal void RehearseUpdate(bool on)
    {
        if (on == UpdateRehearsal || !RuntimeFeatureSwitches.PanelLayout || on && (updateCancellation is not null || UpdateInstalling)) { labWindow?.RefreshState(); return; }
        if (on)
        {
            updateBeforeRehearsal = availableUpdate; UpdateRehearsal = true; var now = WindowsUpdateService.CurrentVersion;
            availableUpdate = new WindowsRelease(new Version(now.Major, now.Minor + 1, 0), "", new Uri("https://localhost/"), 45L * 1048576, "", "- 演示：窗口叉号可以选择收到哪里\n- 演示：设置页左右边和列表对齐\n- 演示：修正多选时的先后顺序");
        }
        else { updateCancellation?.Cancel(); UpdateRehearsal = false; readyUpdateStage = null; UpdateInstalling = false; availableUpdate = updateBeforeRehearsal; updateBeforeRehearsal = null; }
        updateFailure = null; updatePercent = null; RefreshUpdateBadge(); labWindow?.RefreshState();
    }

    private async Task<string> RehearseDownloadAsync(IProgress<double> progress, CancellationToken token)
    {
        const int steps = 40;
        for (int step = 1; step <= steps; step++)
        {
            await Task.Delay(RehearsalLength / steps, token); progress.Report(step * 100d / steps);
            if (RehearseFailure && step == steps / 2) throw new System.Net.Http.HttpRequestException();
        }
        await Task.Delay(RehearsalLength / 8, token); return "rehearsal";
    }

    private async void RehearseRestart()
    {
        string version = availableUpdate!.Version.ToString(); await Task.Delay(RehearsalLength / 4); if (!UpdateRehearsal) return;
        RehearseUpdate(false); ShowStatus($"已更新到 {version}（演示）");
    }
}
