using System;
using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

public sealed class HistoryListBox : ListBox
{
    private readonly WheelScrollMotion wheelMotion = new();
    private ScrollViewer? wheelViewer;
    private VirtualizingStackPanel? wheelPanel;
    private bool rendering, hasRequestedOffset;
    private double requestedOffset;
    private double? dragScrollOffset;
    private readonly FrameClock wheelClock = new();
    private readonly DispatcherTimer nativeDiagnosticSettle = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool nativeDiagnosticPending;
    internal event Action<WheelDiagnosticPacket>? DiagnosticWheelPacket;
    internal event Action<WheelDiagnosticMove>? DiagnosticWheelMove;
    internal event Action<long, double>? DiagnosticWheelSettled;

    public HistoryListBox()
    {
        nativeDiagnosticSettle.Tick += (_, _) =>
        {
            nativeDiagnosticSettle.Stop();
            if (!nativeDiagnosticPending || wheelPanel is null) return;
            nativeDiagnosticPending = false;
            long now = Stopwatch.GetTimestamp();
            DiagnosticWheelMove?.Invoke(new WheelDiagnosticMove(now, wheelPanel.VerticalOffset, false));
            DiagnosticWheelSettled?.Invoke(now, wheelPanel.VerticalOffset);
        };
        Loaded += (_, _) => FindScrollParts();
        Unloaded += (_, _) => DetachScrollParts();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelWheelMotion(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) CancelWheelMotion(); };
        PreviewMouseDown += (_, _) => CancelWheelMotion();
        PreviewKeyDown += (_, e) => { if (!IsModifierKey(e.Key == Key.System ? e.SystemKey : e.Key)) CancelWheelMotion(); };
        PreviewTouchDown += (_, _) => CancelWheelMotion();
        ManipulationStarting += (_, _) => CancelWheelMotion();
    }

    // WPF batches this replacement into one selection transaction instead of
    // clearing then notifying once per row on every pointer movement.
    public void ReplaceSelection(IEnumerable items)
    {
        var desired = items.Cast<object>().ToHashSet();
        var existing = SelectedItems.Cast<object>().ToHashSet();
        var removed = existing.Except(desired).ToArray();
        var added = desired.Except(existing).ToArray();
        if (removed.Length + added.Length == 0) return;
        // The common drag step crosses one row: avoid rebuilding WPF's selection.
        if (removed.Length == 1 && added.Length == 0) SelectedItems.Remove(removed[0]);
        else if (added.Length == 1 && removed.Length == 0) SelectedItems.Add(added[0]);
        else SetSelectedItems(desired);
    }

    /// <summary>Stop at the current scroll position before a new selection/navigation intent.</summary>
    public void CancelWheelMotion()
    {
        dragScrollOffset = null; glide = null;
        StopRendering();
        double current = wheelPanel?.VerticalOffset ?? 0;
        // InvalidateMeasure may not have presented the last request yet. Stop at the
        // last laid-out position instead of letting that old request move a clicked row.
        if (hasRequestedOffset && wheelPanel is not null) ((IScrollInfo)wheelPanel).SetVerticalOffset(current);
        hasRequestedOffset = false;
        wheelMotion.Reset(current, MaximumOffset);
    }

    public override void OnApplyTemplate()
    {
        DetachScrollParts(); base.OnApplyTemplate(); FindScrollParts();
    }

    // The panel keeps a retired row among its children until some later measure. Still visible, it holds every other
    // row at its old width after the window has shrunk, and may be drawn just outside the live rows.
    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        if (RuntimeFeatureSwitches.PanelLayout && element is UIElement row) row.Visibility = Visibility.Collapsed;
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        if (RuntimeFeatureSwitches.PanelLayout) element.ClearValue(VisibilityProperty);
        base.PrepareContainerForItemOverride(element, item);
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        CancelWheelMotion(); base.OnItemsChanged(e);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Handled || e.Delta == 0) return;
        if (RuntimeFeatureSwitches.NativeWheel || UsesNativeWheel(Keyboard.Modifiers, e.StylusDevice is not null))
        {
            CancelWheelMotion();
            if (DiagnosticWheelPacket is not null && FindScrollParts() && wheelPanel is not null)
            {
                double current = wheelPanel.VerticalOffset;
                double distance = WheelScrollMotion.WheelDistance(e.Delta, SystemParameters.WheelScrollLines, wheelPanel.ViewportHeight);
                DiagnosticWheelPacket(new WheelDiagnosticPacket(Stopwatch.GetTimestamp(), current,
                    Math.Clamp(current + distance, 0, MaximumOffset), e.Delta));
                nativeDiagnosticPending = true;
                nativeDiagnosticSettle.Stop(); nativeDiagnosticSettle.Start();
            }
            return;
        }
        if (!FindScrollParts() || wheelViewer is null) return;
        // A future nested editor/scroll viewer keeps its own wheel behavior.
        var nearest = Ancestor<ScrollViewer>(e.OriginalSource as DependencyObject);
        if (nearest is not null && !ReferenceEquals(nearest, wheelViewer)) return;
        if (HandleWheelDelta(e.Delta, IsMouseCaptureWithin)) e.Handled = true;
    }

    // Ctrl/Shift belong to selection; holding them must not switch wheel physics.
    internal static bool UsesNativeWheel(ModifierKeys modifiers, bool stylus) => stylus || (modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
    internal static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl
        or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    // Also used by the isolated rendering probe; never synthesizes a system input event.
    internal bool IsGliding => wheelMotion.IsActive || glide is not null;
    private (double From, double Seconds, double Elapsed)? glide;

    /// <summary>One uninterrupted way back to the first record: fastest at once, slower all the way. Farther takes a little longer.</summary>
    internal bool GlideToTop()
    {
        if (!FindScrollParts() || wheelPanel is null || !MotionPolicy.Allows(MotionDomain.DirectManipulation)) return false;
        double from = hasRequestedOffset ? requestedOffset : wheelPanel.VerticalOffset;
        CancelWheelMotion();
        if (from <= 0) return true;
        // From very far only the last screens are travelled: at the speed of the whole way nothing could be read, and every picture would need several new rows.
        from = Math.Min(from, wheelPanel.ViewportHeight * GlideReach);
        glide = (from, GlideSeconds(from, wheelPanel.ViewportHeight) * 1.25, 0);
        wheelClock.Start(); CompositionTarget.Rendering += RenderWheelFrame; rendering = true;
        return true;
    }

    private const double GlideReach = 4;
    internal static double GlideSeconds(double distance, double viewport) => Math.Clamp(.4 + .16 * Math.Log2(1 + distance / Math.Max(1, viewport)), .4, 1.2);
    // Cubic: the speed falls evenly to nothing, without a long crawl at the end.
    internal static double GlideOffset(double from, double progress) => from * Math.Pow(1 - Math.Clamp(progress, 0, 1), 3);
    internal bool HandleWheelDelta(int delta, bool directInput = false)
    {
        dragScrollOffset = null;
        if (glide is not null) CancelWheelMotion(); // The wheel takes over where the glide is.
        if (delta == 0 || !FindScrollParts() || wheelPanel is null || wheelViewer is null
            || !wheelViewer.CanContentScroll || VirtualizingPanel.GetScrollUnit(this) != ScrollUnit.Pixel) return false;
        double distance = WheelScrollMotion.WheelDistance(delta, SystemParameters.WheelScrollLines, wheelPanel.ViewportHeight);
        if (distance == 0) { CancelWheelMotion(); return true; }
        double maximum = MaximumOffset;
        long now = Stopwatch.GetTimestamp();
        // A small delta does not identify a touchpad: high-resolution mouse wheels
        // produce them too. Keep every packet on the same critically damped response;
        // accelerating fractional packets made short moves finish between input packets
        // and read as a sequence of tiny starts and stops.
        wheelMotion.ResponseFrequency = RuntimeFeatureSwitches.WheelResponse
            ?? WheelScrollMotion.DefaultResponseFrequency;
        wheelMotion.LaunchRatio = RuntimeFeatureSwitches.WheelLaunch ?? WheelScrollMotion.DefaultLaunchRatio;
        bool immediate = !MotionPolicy.Allows(MotionDomain.DirectManipulation) || directInput || RuntimeFeatureSwitches.InstantWheel;
        double current = hasRequestedOffset ? requestedOffset : wheelPanel.VerticalOffset;
        double target = Math.Clamp(current + distance, 0, maximum);
        DiagnosticWheelPacket?.Invoke(new WheelDiagnosticPacket(now, current, target, delta));
        if (immediate)
        {
            StopRendering(); wheelMotion.Reset(current, maximum);
            wheelMotion.Reset(current + distance, maximum);
            RequestOffset(wheelMotion.Position);
        }
        else
        {
            if (!wheelMotion.IsActive) wheelMotion.Reset(current, maximum);
            wheelMotion.AddDistance(distance, maximum);
            if (ShouldApplyWheelPrewarm(SystemParameters.ClientAreaAnimation, directInput))
                RequestOffset(wheelMotion.Advance(RuntimeFeatureSwitches.WheelPrewarmMs / 1000.0, maximum));
            if (wheelMotion.IsActive && !rendering)
            {
                wheelClock.Start();
                CompositionTarget.Rendering += RenderWheelFrame; rendering = true;
            }
        }
        // Also honor an OS setting of zero lines: never fall through to a whole-notch jump.
        return true;
    }

    private double MaximumOffset => wheelPanel is null ? 0 : Math.Max(0, wheelPanel.ExtentHeight - wheelPanel.ViewportHeight);
    internal bool IsWheelAnimating => rendering;
    internal int VirtualizedContainerResetCount { get; private set; }
    internal void ResetVirtualizedContainers()
    {
        CancelWheelMotion();
        ((IItemContainerGenerator)ItemContainerGenerator).RemoveAll();
        VirtualizedContainerResetCount++;
        InvalidateMeasure();
    }

    internal static bool ShouldApplyWheelPrewarm(bool clientAreaAnimation, bool directInput)
        => clientAreaAnimation && !directInput && !RuntimeFeatureSwitches.NativeWheel
            && !RuntimeFeatureSwitches.InstantWheel && !RuntimeFeatureSwitches.NoDirectMotion
            && RuntimeFeatureSwitches.WheelPrewarmMs > 0;

    private void RenderWheelFrame(object? sender, EventArgs e)
    {
        if (!wheelClock.TryAdvance(e, out double elapsed)) return;
        if (!IsVisible || !IsEnabled || !IsLoaded || wheelPanel is null || !MotionPolicy.Allows(MotionDomain.DirectManipulation)
            || IsMouseCaptureWithin)
        { CancelWheelMotion(); return; }
        if (glide is { } way)
        {
            // A slow frame delays the glide; it never makes it leap.
            way.Elapsed += Math.Min(elapsed, 1.0 / 28);
            double offset = GlideOffset(way.From, way.Elapsed / way.Seconds);
            glide = offset < .3 ? null : way;
            RequestOffset(glide is null ? 0 : offset); wheelMotion.Reset(requestedOffset, MaximumOffset);
            if (glide is null) StopRendering();
            return;
        }
        RequestOffset(wheelMotion.Advance(elapsed, MaximumOffset));
        if (!wheelMotion.IsActive) StopRendering();
    }

    private void RequestOffset(double value)
    {
        if (wheelPanel is null) return;
        if (RuntimeFeatureSwitches.WheelPixelSnap)
        {
            double scale = Math.Max(.01, VisualTreeHelper.GetDpi(this).DpiScaleY);
            value = Math.Round(value * scale) / scale;
        }
        requestedOffset = value; hasRequestedOffset = true;
        // Use the public IScrollInfo path directly, just like WPF's native wheel handler.
        // This avoids a per-frame ScrollViewer command queue while retaining recycling,
        // real content offsets and correct hit testing. No RenderTransform or UpdateLayout.
        ((IScrollInfo)wheelPanel).SetVerticalOffset(value);
        DiagnosticWheelMove?.Invoke(new WheelDiagnosticMove(Stopwatch.GetTimestamp(), value, wheelMotion.IsActive));
    }

    internal double ScrollDragBy(double distance)
    {
        if (!FindScrollParts() || wheelPanel is null) return 0;
        // Keep the fractional remainder: WPF rounds its laid-out offset to pixels.
        // Re-reading that rounded value each frame slows motion on high-Hz screens.
        double current = dragScrollOffset is double previous && Math.Abs(previous - wheelPanel.VerticalOffset) <= 1
            ? previous : wheelPanel.VerticalOffset;
        double target = Math.Clamp(current + distance, 0, MaximumOffset);
        dragScrollOffset = target;
        RequestOffset(target);
        return target;
    }

    private void OnWheelScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, wheelViewer)) return;
        // Estimated heights change while far records are first laid out; the glide still ends at the top.
        if (glide is not null && e.ViewportHeightChange == 0 && e.ViewportWidthChange == 0 && (e.ExtentHeightChange != 0 || Math.Abs(wheelPanel!.VerticalOffset - requestedOffset) <= 1)) return;
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
        { CancelWheelMotion(); return; }
        if (e.VerticalChange == 0 || wheelPanel is null) return;
        if (nativeDiagnosticPending)
        {
            DiagnosticWheelMove?.Invoke(new WheelDiagnosticMove(Stopwatch.GetTimestamp(), wheelPanel.VerticalOffset, true));
            nativeDiagnosticSettle.Stop(); nativeDiagnosticSettle.Start();
        }
        // A thumb drag, keyboard/bring-into-view request, or app command owns the new
        // position. Small layout rounding differences in our own request are harmless.
        if (hasRequestedOffset && Math.Abs(wheelPanel.VerticalOffset - requestedOffset) <= 1)
        { hasRequestedOffset = false; return; }
        if (IsGliding) CancelWheelMotion();
        hasRequestedOffset = false;
    }

    private bool FindScrollParts()
    {
        if (wheelViewer is null)
        {
            wheelViewer = Descendants<ScrollViewer>(this).FirstOrDefault();
            if (wheelViewer is not null) wheelViewer.ScrollChanged += OnWheelScrollChanged;
        }
        if (wheelPanel is null)
            wheelPanel = Descendants<VirtualizingStackPanel>(this).FirstOrDefault(panel => ReferenceEquals(ItemsControl.GetItemsOwner(panel), this) && panel.Orientation == Orientation.Vertical);
        return wheelViewer is not null && wheelPanel is not null && ReferenceEquals(wheelPanel.ScrollOwner, wheelViewer);
    }

    private void StopRendering()
    {
        if (!rendering) return;
        CompositionTarget.Rendering -= RenderWheelFrame; rendering = false;
        DiagnosticWheelSettled?.Invoke(Stopwatch.GetTimestamp(), requestedOffset);
    }

    private void DetachScrollParts()
    {
        nativeDiagnosticSettle.Stop(); nativeDiagnosticPending = false;
        CancelWheelMotion();
        if (wheelViewer is not null) wheelViewer.ScrollChanged -= OnWheelScrollChanged;
        wheelViewer = null; wheelPanel = null;
    }

    private static T? Ancestor<T>(DependencyObject? item) where T : DependencyObject
    {
        while (item is not null)
        {
            if (item is T match) return match;
            item = item is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
        }
        return null;
    }

    private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}

internal readonly record struct WheelDiagnosticPacket(long Timestamp, double StartOffset, double TargetOffset, int Delta);
internal readonly record struct WheelDiagnosticMove(long Timestamp, double Offset, bool IsActive);
