using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ClipShelf;

internal enum UpdateStep { None, Offered, Downloading, Checking, Ready, Installing, Failed }

/// <summary>The panel's way to a new version: see what it brings, download while working on, restart when it suits, be told that it is done.</summary>
public partial class MainWindow
{
    private string? updateFailure;
    /// <summary>Downloaded and checked, waiting for the user to restart.</summary>
    private string? readyUpdateStage;

    internal UpdateStep UpdateNow => UpdateInstalling ? UpdateStep.Installing : updateCancellation is not null && availableUpdate is not null ? updatePercent is >= 100 ? UpdateStep.Checking : UpdateStep.Downloading
        : availableUpdate is null ? UpdateStep.None : readyUpdateStage is not null ? UpdateStep.Ready : updateFailure is not null ? UpdateStep.Failed : UpdateStep.Offered;
    internal WindowsRelease? UpdateOffer => availableUpdate;
    internal double? UpdatePercent => updatePercent;
    internal string? UpdateFailure => updateFailure;
    internal bool UpdateBusy => updateCancellation is not null;
    /// <summary>Asked, and there was nothing newer.</summary>
    internal bool UpdateIsLatest { get; private set; }
    internal const string UpdateUntouched = "点击检查更新，查看是否有新版。", UpdatePage = "更新与检查";
    private UpdateRing? updateRing;
    /// <summary>The user already looks at the page where it all happens.</summary>
    private bool OnUpdatePage => SettingsOverlay.Visibility == Visibility.Visible && !settingsClosing && (SettingsContent.Content as SettingsPanel)?.PageTitle == UpdatePage;

    private void BuildUpdateKey()
    {
        updateRing = new UpdateRing(18, large: false); panelUpdate!.Content = updateRing;
        UpdateChanged += RefreshPanelUpdate; panelUpdate.Click += (_, _) => OpenSettingsPage(UpdatePage);
    }

    /// <summary>What the ring beside the source stands for at each step.</summary>
    private string UpdateWords() => UpdateNow switch
    {
        UpdateStep.Downloading => $"下载中 {updatePercent ?? 0:0}%", UpdateStep.Checking => "正在校验…", UpdateStep.Ready => "新版已下载好",
        UpdateStep.Installing => "正在重启…", UpdateStep.Failed => "更新没完成", _ => $"有新版 {availableUpdate?.Version}",
    };

    internal static string Megabytes(long bytes) => $"{Math.Max(1, bytes / 1048576d):0} MB";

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
        else { updateCancellation?.Cancel(); UpdateRehearsal = false; readyUpdateStage = null; UpdateInstalling = false; availableUpdate = updateBeforeRehearsal; updateBeforeRehearsal = null; UpdateStatus = availableUpdate is null ? UpdateUntouched : UpdateFound(availableUpdate.Version); }
        updateFailure = null; updatePercent = null; UpdateIsLatest = false; if (panelUpdate is null) RefreshUpdateBadge(); UpdateChanged?.Invoke(); labWindow?.RefreshState();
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
