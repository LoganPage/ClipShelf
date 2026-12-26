using System;
using System.IO;
using System.Net.Http;
using System.Threading;

namespace ClipShelf;

public partial class MainWindow
{
    private readonly WindowsUpdateService updates = new();
    private CancellationTokenSource? updateCancellation;
    private WindowsRelease? availableUpdate;
    private string? pendingUpdateStage;
    internal event Action? UpdateChanged;
    internal string UpdateStatus { get; private set; } = File.Exists(Path.Combine(WindowsUpdateService.UpdateDirectory, "last-error.txt"))
        ? "上次安装未完成，已保留或恢复旧版。可重试更新；备份位于 ClipShelf-backups。" : "点击检查更新，查看是否有新版。";
    internal string UpdateActionLabel => UpdateInstalling ? "正在重启安装…" : updateCancellation is not null ? "取消" : readyUpdateStage is not null ? "重启并更新" : availableUpdate is not null ? RuntimeFeatureSwitches.PanelLayout ? $"下载 {availableUpdate.Version}" : $"下载并安装 {availableUpdate.Version}" : "检查更新";
    internal bool UpdateInstalling { get; private set; }
    internal async void RunUpdateAction()
    {
        if (UpdateInstalling) return;
        if (cleanupRunning) { UpdateStatus = "正在清理缓存，请完成后再更新。"; UpdateChanged?.Invoke(); return; }
        if (updateCancellation is not null) { updateCancellation.Cancel(); return; }
        if (readyUpdateStage is not null) { InstallReadyUpdate(); return; }
        updateFailure = null; updatePercent = null;
        using var cancellation = new CancellationTokenSource(); updateCancellation = cancellation;
        try
        {
            if (availableUpdate is null)
            {
                UpdateStatus = "正在检查 Windows 更新…"; UpdateChanged?.Invoke();
                var release = await updates.CheckAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                availableUpdate = release is not null && release.Version > WindowsUpdateService.CurrentVersion ? release : null;
                UpdateStatus = availableUpdate is not null ? UpdateFound(availableUpdate.Version) : "当前没有可安装的 Windows 新版。";
            }
            else
            {
                UpdateStatus = "正在下载更新…"; UpdateChanged?.Invoke();
                var progress = new Progress<double>(percent => { if (updateCancellation != cancellation || cancellation.IsCancellationRequested || UpdateInstalling) return; updatePercent = percent; UpdateStatus = percent < 100 ? $"正在下载更新：{percent:0}%" : "下载完成，正在校验和准备安装…"; UpdateChanged?.Invoke(); });
                bool rehearsal = UpdateRehearsal; string stage = rehearsal ? await RehearseDownloadAsync(progress, cancellation.Token) : await updates.PrepareAsync(availableUpdate, progress, cancellation.Token);
                if (cancellation.IsCancellationRequested) { WindowsUpdateService.DiscardStage(stage); cancellation.Token.ThrowIfCancellationRequested(); }
                readyUpdateStage = stage; UpdateStatus = "已下载好，重启后生效。历史和设置都会保留。";
                // The panel leaves the moment to the user; someone may be in the middle of something.
                if (!RuntimeFeatureSwitches.PanelLayout) InstallReadyUpdate();
                else if (updateCard?.IsOpen != true) ShowStatus($"{availableUpdate.Version} 已下载好，点“重启更新”生效");
            }
        }
        catch (OperationCanceledException) { UpdateStatus = cancellation.IsCancellationRequested ? "已取消更新，当前版本不受影响。" : "检查或下载超时，请稍后重试。"; if (!cancellation.IsCancellationRequested) UpdateFailed("下载超时了，请稍后重试。"); }
        catch (HttpRequestException) { UpdateStatus = "暂时无法连接 GitHub，请检查网络后重试。当前版本不受影响。"; UpdateFailed("下载中断了，请检查网络后重试。现在的版本不受影响。"); }
        catch (Exception ex) { UpdateStatus = ex is InvalidOperationException or InvalidDataException ? ex.Message : "更新准备失败，请稍后重试或从 GitHub 下载。当前版本不受影响。"; UpdateFailed(UpdateStatus); }
        finally { updateCancellation = null; UpdateChanged?.Invoke(); }
    }
    private static string UpdateFound(Version version) => $"发现 Windows {version}，" + (RuntimeFeatureSwitches.PanelLayout ? "点击按钮下载，下载好后由你决定什么时候重启。" : "点击按钮下载并重启安装。");
    private void UpdateFailed(string text)
    {
        if (availableUpdate is null) return; // Only a check failed; the settings say so.
        updateFailure = text; if (panelUpdate is not null && updateCard?.IsOpen != true) ShowStatus("更新没完成，点“更新没完成”查看");
    }
    private void InstallReadyUpdate()
    {
        UpdateInstalling = true; UpdateStatus = "正在保存历史；随后备份并重启安装。";
        if (UpdateRehearsal) { RefreshUpdateBadge(); RehearseRestart(); return; }
        pendingUpdateStage = readyUpdateStage; readyUpdateStage = null; UpdateChanged?.Invoke(); Quit();
    }
    /// <summary>Leaving without it: the package is fetched again next time.</summary>
    private void DropReadyUpdate() { if (readyUpdateStage is { } stage && !UpdateRehearsal) WindowsUpdateService.DiscardStage(stage); readyUpdateStage = null; }
    // As on the Mac: a quiet check at launch and when the window is activated, at most
    // every six hours. It only reveals the header badge; nothing is downloaded until the
    // user asks for it in settings.
    private static readonly TimeSpan AutomaticUpdateInterval = TimeSpan.FromHours(6);
    private DateTime lastAutomaticUpdateCheck = DateTime.MinValue;
    private bool automaticUpdateChecks;
    internal void EnableAutomaticUpdateChecks()
    {
        if (automaticUpdateChecks) return;
        automaticUpdateChecks = true; if (RuntimeFeatureSwitches.PanelLayout) TellUpdated();
        if (panelUpdate is null) UpdateChanged += RefreshUpdateBadge; // The panel's own key follows by itself.
        Activated += (_, _) => _ = CheckForUpdateQuietlyAsync();
        _ = CheckForUpdateQuietlyAsync();
    }
    private async System.Threading.Tasks.Task CheckForUpdateQuietlyAsync()
    {
        if (quitting || UpdateInstalling || updateCancellation is not null || availableUpdate is not null) return;
        if (DateTime.UtcNow - lastAutomaticUpdateCheck < AutomaticUpdateInterval) return;
        lastAutomaticUpdateCheck = DateTime.UtcNow;
        try
        {
            var release = await updates.CheckAsync(CancellationToken.None);
            // A manual check started meanwhile owns the result and the status text.
            if (quitting || updateCancellation is not null || availableUpdate is not null) return;
            if (release is null || release.Version <= WindowsUpdateService.CurrentVersion) return;
            availableUpdate = release;
            UpdateStatus = UpdateFound(release.Version);
            UpdateChanged?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException
            or InvalidDataException or IOException or System.Text.Json.JsonException) { /* Quiet: the manual check reports errors. */ }
    }
    private double? updatePercent;

    /// <summary>The panel's own sign, beside the source: what a press does, then how far it is.</summary>
    private void RefreshPanelUpdate()
    {
        if (panelUpdate is null) return;
        bool busy = updateCancellation is not null; if (!busy) updatePercent = null;
        panelUpdate.Visibility = availableUpdate is not null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (availableUpdate is null) { RefreshUpdateCard(); return; }
        string words = UpdateWords();
        // Every percent only changes the words; the key is not made anew under the pointer.
        if (panelUpdate.Content is System.Windows.Controls.StackPanel { Children.Count: 2 } shown && Equals(shown.Tag, UpdateNow)) ((System.Windows.Controls.TextBlock)shown.Children[1]).Text = words;
        else
        {
            var line = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Tag = UpdateNow };
            void Part(string text, bool sign) { var part = new System.Windows.Controls.TextBlock { Text = text, VerticalAlignment = System.Windows.VerticalAlignment.Center }; if (sign) { part.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"); part.Margin = new System.Windows.Thickness(0, 0, 4, 0); } part.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, UpdateNow == UpdateStep.Failed ? "PanelCloseBrush" : "AccentBrush"); line.Children.Add(part); }
            Part(UpdateNow is UpdateStep.Ready or UpdateStep.Installing ? "\uE72C" : "\uE896", true); Part(words, false); panelUpdate.Content = line;
        }
        panelUpdate.IsEnabled = !UpdateInstalling;
        string tip = UpdateInstalling ? words : busy ? "查看进度" : UpdateNow switch { UpdateStep.Ready => "重启后用上新版", UpdateStep.Failed => "查看原因并重试", _ => "看看新版有什么" }; panelUpdate.ToolTip = tip; System.Windows.Automation.AutomationProperties.SetName(panelUpdate, words + "，" + tip);
        RefreshUpdateCard();
    }
    internal void OfferUpdateForTest(System.Version? version, double? percent = null)
    {
        availableUpdate = version is null ? null : new WindowsRelease(version, "", new Uri("https://localhost/"), 0, ""); updateCancellation = percent is null ? null : new CancellationTokenSource(); updatePercent = percent; RefreshPanelUpdate();
    }

    private void RefreshUpdateBadge()
    {
        RefreshPanelUpdate(); if (panelUpdate is not null) return;
        bool show = availableUpdate is not null && !UpdateInstalling;
        UpdateBadge.Visibility = show ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (!show) return;
        string tip = $"发现新版本 {availableUpdate!.Version}，点击打开设置更新";
        UpdateBadge.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(UpdateBadge, tip);
    }
    private void UpdateBadge_Click(object sender, System.Windows.RoutedEventArgs e) => OpenSettings();
    private void UpdateExitFailed(string message)
    {
        if (pendingUpdateStage is { } stage) WindowsUpdateService.DiscardStage(stage);
        pendingUpdateStage = null; UpdateInstalling = false; UpdateStatus = message; if (RuntimeFeatureSwitches.PanelLayout) UpdateFailed(message); UpdateChanged?.Invoke();
    }
}
