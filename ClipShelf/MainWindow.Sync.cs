using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ClipShelf;

public partial class MainWindow
{
    internal SyncService? Sync { get; private set; }
    internal event Action? SyncChanged;
    private void AttachSyncCapture()
    {
        if (Integration is null) return;
        bool active = Store.Settings.SyncEnabled && Sync is not null;
        Func<ClipItem, string?, Task>? toPeers = active ? Sync!.ClipboardStoredAsync : null;
        Func<ClipItem, string?, Task>? toPhone = PhoneLink?.Running == true ? PhoneLink.ClipboardStoredAsync : null;
        Integration.ClipboardTextStoredAsync = toPeers is null ? toPhone : toPhone is null ? toPeers
            : async (item, app) => { await toPhone(item, app); await toPeers(item, app); };
        Func<ClipItem, byte[], string?, Task>? imageToPeers = active ? Sync!.ClipboardImageStoredAsync : null;
        Func<ClipItem, byte[], string?, Task>? imageToPhone = PhoneLink?.Running == true ? PhoneLink.ClipboardImageStoredAsync : null;
        Integration.ClipboardImageStoredAsync = imageToPeers is null ? imageToPhone : imageToPhone is null ? imageToPeers
            : async (item, png, app) => { await imageToPhone(item, png, app); await imageToPeers(item, png, app); };
        Integration.ClipboardFilesStoredAsync = PhoneLink?.Running == true ? PhoneLink.ClipboardFilesStoredAsync : null;
    }
    private void EnsureSyncService()
    {
        if (Sync is not null) return;
        InitializeSyncService(new SyncService(Store, Dispatcher));
    }
    internal void InitializeSyncService(SyncService service)
    {
        if(Sync is not null) throw new InvalidOperationException("Sync service already initialized.");
        Sync = service;
        Sync.HistoryImporting += PrepareReceivedText;
        Sync.HistoryImported += RefreshReceivedText;
        Sync.WriteReceivedClipboardAsync = (text, ct) => Integration?.CopyReceivedTextAsync(text, ct) ?? Task.FromResult(false);
        Sync.WriteReceivedImageAsync = (png, ct) => Integration?.CopyReceivedImageAsync(png, ct) ?? Task.FromResult(false);
        Sync.Changed += () => { AttachSyncCapture(); SyncChanged?.Invoke(); };
        Sync.Confirm = async (prompt, ct) => await Dispatcher.InvokeAsync(() =>
            SyncDialogs.Confirm(OwnedWindows.Cast<Window>().LastOrDefault(w => w.IsVisible) ?? this, prompt, ct), DispatcherPriority.Normal, ct).Task.WaitAsync(ct);
    }
    internal PhoneLinkService? PhoneLink { get; private set; }
    internal event Action? PhoneLinkChanged;
    internal async Task ApplyPhoneLinkAsync()
    {
        if (PhoneLink is null)
        {
            if (!Store.Settings.PhoneLinkEnabled || quitting) return;
            PhoneLink = new PhoneLinkService(Store, Dispatcher);
            PhoneLink.HistoryImporting += PrepareReceivedText;
            PhoneLink.HistoryImported += RefreshReceivedText;
            PhoneLink.WriteClipboardAsync = (text, ct) => Integration?.CopyReceivedTextAsync(text, ct) ?? Task.FromResult(false);
            PhoneLink.WriteImageAsync = (png, ct) => Integration?.CopyReceivedImageAsync(png, ct) ?? Task.FromResult(false);
            PhoneLink.Changed += () => PhoneLinkChanged?.Invoke();
        }
        await PhoneLink.ApplyAsync();
        AttachSyncCapture(); PhoneLinkChanged?.Invoke();
    }
    private bool receivedWhileAtTop;
    internal void PrepareReceivedText() => receivedWhileAtTop = HistoryScroll is null || HistoryScroll.VerticalOffset < 1;
    internal void RefreshReceivedText()
    {
        // New sync text is immediately visible when already viewing the newest rows.
        // Preserve a deliberately scrolled viewport and the existing drag lifecycle.
        if (receivedWhileAtTop && !HistoryList.IsWheelAnimating) resetScroll = true;
        Refresh();
    }
    internal void LoadSyncCatalogForSettings()
    {
        EnsureSyncService(); _ = Sync!.RefreshCatalogAsync();
    }
    internal async Task ApplySyncPreferencesAsync()
    {
        if (Sync is null && !Store.Settings.SyncEnabled) return;
        EnsureSyncService();
        await Sync!.ApplyAsync(); AttachSyncCapture(); SyncChanged?.Invoke();
    }
    internal async Task ShowSyncPairingAsync()
    {
        await ApplySyncPreferencesAsync();
        if (Sync?.Running != true) { ShowStatus(Sync?.Status ?? "请先开启同步。"); return; }
        try
        {
            var dialog = new SyncPairingWindow(this, Sync);
            dialog.ShowDialog();
        }
        catch (Exception error) { ShowStatus("配对未完成（" + error.GetType().Name + "）"); }
        finally { if (Sync is not null) await Sync.ClosePairingAsync(); }
    }
    private async Task StopProductSyncAsync()
    {
        if (Sync is not null) await Sync.StopAsync();
        AttachSyncCapture();
    }
    private async Task DisposeProductSyncAsync()
    {
        if (PhoneLink is not null) { await PhoneLink.DisposeAsync(); PhoneLink = null; }
        if (Sync is not null) { await Sync.DisposeAsync(); Sync = null; }
        AttachSyncCapture();
    }
    internal void CancelSyncOnExit() { PhoneLink?.CancelForExit(); Sync?.CancelForExit(); }
}
