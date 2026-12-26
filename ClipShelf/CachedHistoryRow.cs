using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

// Cache only the row contents, not selection backgrounds or the scrolling surface.
// Moving a realized row can reuse its text/icons at the monitor's native density.
public sealed class CachedHistoryRow : Grid
{
    internal static bool DiagnosticsDisableCache { get; set; }
    private int contentVersion;
    /// <summary>Off only while the experiment board tries the soft text.</summary>
    internal static bool SharpText { get; set; } = true;

    public CachedHistoryRow()
    {
        Loaded += (_, _) => UpdateCache(VisualTreeHelper.GetDpi(this));
        DataContextChanged += (_, e) => { if (!ReferenceEquals(e.OldValue, e.NewValue)) RefreshCacheAfterContentChange(); };
        Unloaded += (_, _) => contentVersion++;
    }
    internal void RefreshTextLook() => UpdateCache(VisualTreeHelper.GetDpi(this));
    /// <summary>Takes a new bitmap. A kept one can stay at an earlier frame of a motion inside the row.</summary>
    internal void RenewCache()
    {
        if (CacheMode is null) return;
        CacheMode = null; UpdateCache(VisualTreeHelper.GetDpi(this));
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateCache(newDpi);
    }

    private void RefreshCacheAfterContentChange()
    {
        int request = ++contentVersion;
        // A recycling container can receive its next DataContext before WPF has
        // invalidated the old bitmap. Drop it immediately so one presented frame
        // can never contain text or thumbnails from the previous history item.
        CacheMode = null;
        InvalidateVisual();
        if (!IsLoaded) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (request == contentVersion && IsLoaded)
                UpdateCache(VisualTreeHelper.GetDpi(this));
        }, DispatcherPriority.Render);
    }

    private void UpdateCache(DpiScale dpi)
    {
        if (RuntimeFeatureSwitches.PanelLayout) RenderOptions.SetClearTypeHint(this, SharpText ? ClearTypeHint.Enabled : ClearTypeHint.Auto);
        // WPF draws letters in a kept bitmap about a twentieth darker than the same letters beside it, and without their fine edges: one black looked like two.
        // So the panel's records are drawn directly, like its first line.
        bool enabled = !RuntimeFeatureSwitches.PanelLayout && !DiagnosticsDisableCache && !RuntimeFeatureSwitches.NoRowCache && (RenderCapability.Tier >> 16) > 0;
        if (!enabled)
        {
            if (CacheMode is not null) CacheMode = null;
            return;
        }
        if (CacheMode is BitmapCache current
            && Math.Abs(current.RenderAtScale - dpi.DpiScaleX) < .001
            && current.EnableClearType == SharpText && current.SnapsToDevicePixels) return;
        CacheMode = new BitmapCache { RenderAtScale = dpi.DpiScaleX, EnableClearType = SharpText, SnapsToDevicePixels = true };
    }
}
