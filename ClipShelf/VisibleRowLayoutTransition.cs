using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>FLIP-style motion for only the realized history containers.</summary>
internal sealed class VisibleRowLayoutTransition
{
    internal sealed record Snapshot(Dictionary<Guid, double> Positions, HashSet<Guid> Ids, bool Enabled);
    private static readonly DependencyProperty CleanupHookedProperty = DependencyProperty.RegisterAttached(
        "CleanupHooked", typeof(bool), typeof(VisibleRowLayoutTransition), new PropertyMetadata(false));
    private readonly DispatcherTimer exitCleanupTimer;
    private Canvas? exitOverlay;
    private int version;
    /// <summary>True between Play and the frame that starts its rows (for frame probes).</summary>
    internal bool StartPending { get; private set; }
    // Set while a crossfade's outgoing copies wait, at full strength, for the
    // new list (a search result arrives after the click).
    private ListBox? crossfadeList;
    // Bold dev motion: the way a filter change pages the list (1 = forward, 0 = no direction).
    private int pageDirection;

    internal VisibleRowLayoutTransition()
    {
        exitCleanupTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(600)
        };
        exitCleanupTimer.Tick += (_, _) =>
        {
            exitCleanupTimer.Stop();
            // A held crossfade whose new list never arrived must not leave the
            // live rows hidden under stale copies.
            if (crossfadeList is { } heldList) foreach (ListBoxItem row in RealizedRows(heldList)) Reset(row);
            if (exitOverlay is not null) ClearExits(exitOverlay);
        };
    }

    internal Snapshot Capture(ListBox list, bool enabled)
    {
        var positions = new Dictionary<Guid, double>();
        var ids = new HashSet<Guid>();
        if (!enabled || !list.IsLoaded || !list.IsVisible || !MotionPolicy.Allows(MotionDomain.ListLayout))
            return new(positions, ids, false);
        foreach (ListBoxItem row in RealizedRows(list))
        {
            if (row.DataContext is not ClipItem item) continue;
            ids.Add(item.Id);
            try { positions[item.Id] = row.TranslatePoint(new Point(), list).Y; } catch (InvalidOperationException) { }
        }
        return new(positions, ids, true);
    }

    /// <param name="crossfade">
    /// For a change of what the list shows (a type filter) rather than a reorder:
    /// nothing moves. The previous rows, captured with <see cref="CaptureExits"/>,
    /// fade out where they were while the new rows fade in where they are; a row
    /// that stays in the same place keeps showing without a dip.
    /// </param>
    internal void Play(ListBox list, Snapshot snapshot, bool crossfade = false)
    {
        int request = ++version;
        if (crossfade) ReleaseCrossfade();
        if (!snapshot.Enabled)
        {
            foreach (ListBoxItem row in RealizedRows(list)) Reset(row);
            return;
        }
        // The inverted start state must be in place before the new layout is
        // presented, or one frame shows the final layout and the rows then jump
        // back to animate. CompositionTarget.Rendering runs at the start of the
        // next render pass, before its layout and drawing; completing that
        // pending layout there costs nothing extra and stays outside the
        // collection update that called Play. A dispatcher callback covers the
        // case where no frame is due yet: whichever runs first starts the rows,
        // and both run before anything of the new layout has been presented.
        var handled = new HashSet<ListBoxItem>();
        bool started = false;
        StartPending = true;
        EventHandler? onFrame = null;
        void Start()
        {
            if (started) return;
            started = true;
            StartPending = false;
            CompositionTarget.Rendering -= onFrame;
            if (request != version || !list.IsLoaded || !list.IsVisible) return;
            list.UpdateLayout();
            if (request != version) return;
            StartRows(list, snapshot, handled, crossfade);
            // The panel realizes its off-screen cache rows in a later, lower
            // priority pass. Those rows have not been seen yet, so starting them
            // after they were first drawn off-screen shows no jump.
            list.Dispatcher.BeginInvoke(() =>
            {
                if (request == version && list.IsLoaded && list.IsVisible)
                    StartRows(list, snapshot, handled, crossfade);
            }, DispatcherPriority.ContextIdle);
        }
        onFrame = (_, _) => Start();
        CompositionTarget.Rendering += onFrame;
        list.Dispatcher.BeginInvoke(Start, DispatcherPriority.Loaded);
    }

    /// <summary>Bold dev motion: the rows of a window that has just opened arrive one after another.</summary>
    internal void PlayEntrance(ListBox list)
    {
        if (!RuntimeFeatureSwitches.BoldMotion || !list.IsLoaded || !list.IsVisible || !MotionPolicy.Allows(MotionDomain.ListLayout)) return;
        version++;
        list.UpdateLayout();
        StartRows(list, new Snapshot(new Dictionary<Guid, double>(), new HashSet<Guid>(), true), new HashSet<ListBoxItem>(), crossfade: false);
    }

    private void StartRows(ListBox list, Snapshot snapshot, HashSet<ListBoxItem> handled, bool crossfade)
    {
        double viewport = list.ActualHeight;
        int entering = 0;
        foreach (ListBoxItem row in RealizedRows(list))
        {
            if (row.DataContext is not ClipItem item || !handled.Add(row)) continue;
            HookCleanup(row);
            var shift = EnsureShift(row);
            MotionDriver.Current.Cancel(row);
            shift.X = 0;
            double newY;
            try { newY = row.TranslatePoint(new Point(), list).Y - shift.Y; } catch (InvalidOperationException) { continue; }
            bool known = snapshot.Positions.TryGetValue(item.Id, out double oldY);
            bool wasVisible = known && oldY + row.ActualHeight > 0 && oldY < viewport;
            bool isVisible = newY + row.ActualHeight > 0 && newY < viewport;
            if (crossfade)
            {
                shift.Y = 0;
                if (!isVisible) { row.Opacity = 1; continue; }
                if (pageDirection == 0 && wasVisible && Math.Abs(oldY - newY) < .5)
                {
                    // Same record in the same place: drop its outgoing copy instead
                    // of fading one image out over the same image fading in.
                    RemoveExit(item.Id);
                    row.Opacity = 1;
                    continue;
                }
                row.Opacity = 0;
                double wait = MotionTokens.Stagger(entering++);
                if (pageDirection != 0)
                {
                    shift.X = pageDirection * list.ActualWidth * MotionTokens.PageSlide;
                    MotionDriver.Current.Animate(row, "row-layout-x", shift.X, 0, MotionTokens.Sheet, value => shift.X = value, delay: wait / 2);
                }
                else if (RuntimeFeatureSwitches.FluidMotion)
                {
                    shift.Y = MotionTokens.CrossfadeRise;
                    MotionDriver.Current.Animate(row, "row-layout-y", shift.Y, 0, MotionTokens.Insert, value => shift.Y = value, delay: wait);
                }
                MotionDriver.Current.Animate(row, "row-layout-opacity", 0, 1, MotionTokens.ListCrossfadeIn, value => row.Opacity = value, delay: wait);
            }
            else if (known)
            {
                double offset = Math.Clamp(oldY - newY, -viewport, viewport);
                shift.Y = offset;
                row.Opacity = 1;
                MotionDriver.Current.Animate(row, "row-layout-y", offset, 0, MotionTokens.ListLayout, value => shift.Y = value);
            }
            else if (isVisible)
            {
                shift.Y = MotionTokens.ListEnterOffset;
                row.Opacity = 0;
                double wait = MotionTokens.Stagger(entering++);
                MotionDriver.Current.Animate(row, "row-layout-y", shift.Y, 0, MotionTokens.Insert, value => shift.Y = value, delay: wait);
                MotionDriver.Current.Animate(row, "row-layout-opacity", row.Opacity, 1, MotionTokens.InsertFade, value => row.Opacity = value, delay: wait);
            }
            else
            {
                shift.Y = 0;
                row.Opacity = 1;
            }
        }
    }

    internal void Cancel(ListBox list)
    {
        version++;
        foreach (ListBoxItem row in RealizedRows(list)) Reset(row);
    }

    internal void CaptureExits(ListBox list, IEnumerable<Guid> ids, Canvas overlay, double drift = -6, bool hold = false)
    {
        ClearExits(overlay);
        if (!MotionPolicy.Allows(MotionDomain.ListLayout) || !list.IsLoaded || !list.IsVisible) return;
        exitOverlay = overlay;
        var wanted = new HashSet<Guid>(ids);
        void Place(Guid id, BitmapSource source, Point at, double width, double height)
        {
            var image = new Image { Tag = id, Source = source, Width = width, Height = height, Opacity = 1, Stretch = Stretch.Fill, RenderTransform = new TranslateTransform() };
            Canvas.SetLeft(image, at.X); Canvas.SetTop(image, at.Y); overlay.Children.Add(image);
            if (hold) return;
            var shift = (TranslateTransform)image.RenderTransform;
            if (RuntimeFeatureSwitches.FluidMotion)
                MotionDriver.Current.Animate(image, "exit-x", 0, RuntimeFeatureSwitches.BoldMotion ? -width : MotionTokens.ExitSlide, MotionTokens.Remove, value => shift.X = value);
            else MotionDriver.Current.Animate(image, "exit-y", 0, drift, MotionTokens.Remove, value => shift.Y = value);
            MotionDriver.Current.Animate(image, "exit-opacity", 1, 0, MotionTokens.Remove, value => image.Opacity = value,
                () => { overlay.Children.Remove(image); image.Source = null; });
        }
        foreach (ListBoxItem row in RealizedRows(list))
        {
            if (row.DataContext is not ClipItem item || !wanted.Contains(item.Id)
                || row.ActualWidth <= 0 || row.ActualHeight <= 0) continue;
            try
            {
                Point point = row.TranslatePoint(new Point(), list);
                // Rows in the off-screen virtualization cache are never seen leaving.
                if (point.Y + row.ActualHeight <= 0 || point.Y >= list.ActualHeight) continue;
                DpiScale dpi = VisualTreeHelper.GetDpi(row);
                var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(row.ActualWidth * dpi.DpiScaleX)),
                    Math.Max(1, (int)Math.Ceiling(row.ActualHeight * dpi.DpiScaleY)), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                // A row's kept bitmap makes this drawing about five times slower, and this runs inside the click.
                CachedHistoryRow? record = RuntimeFeatureSwitches.PanelLayout ? RecordOf(row) : null; CacheMode? kept = record?.CacheMode;
                if (kept is not null) record!.CacheMode = null;
                bitmap.Render(row); bitmap.Freeze();
                if (kept is not null) record!.CacheMode = kept;
                Place(item.Id, bitmap, point, row.ActualWidth, row.ActualHeight);
            }
            catch (InvalidOperationException) { }
        }
        // MotionDriver deliberately drops callbacks when an owner becomes
        // hidden or unloaded. A bounded fallback prevents those interrupted
        // exit snapshots from surviving as translucent ghost rows.
        if (overlay.Children.Count > 0 && !hold) RestartCleanup();
    }

    private static CachedHistoryRow? RecordOf(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if ((child as CachedHistoryRow ?? RecordOf(child)) is { } record) return record;
        }
        return null;
    }

    /// <summary>
    /// Starts a whole-list crossfade: copies of the visible rows replace them at
    /// full strength and the live rows are hidden, so whenever the new list is
    /// applied (now, or when a search result arrives) nothing pops. The copies
    /// fade once <see cref="Play"/> runs with <c>crossfade</c>. A repeated call
    /// while copies are still waiting keeps them: they are what is on screen.
    /// </summary>
    internal void CaptureCrossfade(ListBox list, Canvas overlay, int direction = 0)
    {
        pageDirection = RuntimeFeatureSwitches.BoldMotion ? Math.Sign(direction) : 0;
        if (crossfadeList is not null && ReferenceEquals(exitOverlay, overlay) && overlay.Children.Count > 0) return;
        CaptureExits(list, RealizedRows(list).Select(row => row.DataContext).OfType<ClipItem>().Select(item => item.Id),
            overlay, drift: 0, hold: true);
        if (overlay.Children.Count == 0) return;
        crossfadeList = list;
        foreach (ListBoxItem row in RealizedRows(list)) { MotionDriver.Current.Cancel(row); row.Opacity = 0; }
        exitCleanupTimer.Stop();
        exitCleanupTimer.Interval = TimeSpan.FromMilliseconds(1500);
        exitCleanupTimer.Start();
    }

    private void ReleaseCrossfade()
    {
        if (crossfadeList is null || exitOverlay is not { } overlay) { crossfadeList = null; return; }
        crossfadeList = null;
        foreach (Image image in overlay.Children.OfType<Image>().ToArray())
        {
            if (pageDirection != 0 && image.RenderTransform is TranslateTransform shift)
                MotionDriver.Current.Animate(image, "exit-x", shift.X, -pageDirection * image.Width * MotionTokens.PageSlide, MotionTokens.Sheet, value => shift.X = value);
            MotionDriver.Current.Animate(image, "exit-opacity", image.Opacity, 0, MotionTokens.ListCrossfadeOut,
                value => image.Opacity = value, () => { overlay.Children.Remove(image); image.Source = null; });
        }
        RestartCleanup();
    }

    private void RestartCleanup()
    {
        exitCleanupTimer.Stop();
        exitCleanupTimer.Interval = TimeSpan.FromMilliseconds((RuntimeFeatureSwitches.BoldMotion ? 1200 : 600) / RuntimeFeatureSwitches.MotionTimeScale);
        exitCleanupTimer.Start();
    }

    /// <summary>Stops the outgoing copies fading on their own; their container's fade
    /// carries them, and <see cref="ClearExits"/> (or the cleanup fallback) removes them.</summary>
    internal void HoldExits(Canvas overlay)
    {
        crossfadeList = null;
        if (overlay.Children.Count > 0) RestartCleanup();
        foreach (Image image in overlay.Children.OfType<Image>())
        {
            MotionDriver.Current.Cancel(image);
            image.Opacity = 1;
        }
    }

    private void RemoveExit(Guid id)
    {
        if (exitOverlay is null) return;
        foreach (Image image in exitOverlay.Children.OfType<Image>().Where(image => Equals(image.Tag, id)).ToArray())
        {
            MotionDriver.Current.Cancel(image);
            exitOverlay.Children.Remove(image);
            image.Source = null;
        }
    }

    internal void ClearExits(Canvas overlay)
    {
        exitCleanupTimer.Stop();
        crossfadeList = null;
        foreach (Image image in overlay.Children.OfType<Image>().ToArray())
        {
            MotionDriver.Current.Cancel(image);
            image.Source = null;
        }
        overlay.Children.Clear();
        if (ReferenceEquals(exitOverlay, overlay)) exitOverlay = null;
    }

    private static TranslateTransform EnsureShift(ListBoxItem row)
    {
        if (row.RenderTransform is TranslateTransform existing) return existing;
        var shift = new TranslateTransform(); row.RenderTransform = shift; return shift;
    }

    private static IEnumerable<ListBoxItem> RealizedRows(DependencyObject root)
    {
        // Walk only the current visual subtree. ContainerFromIndex across the full
        // item count does not generate rows, but it still turns each refresh into
        // O(history size) work and defeats the purpose of a virtualized transition.
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is ListBoxItem row) yield return row;
            else foreach (ListBoxItem nested in RealizedRows(child)) yield return nested;
        }
    }

    private static void HookCleanup(ListBoxItem row)
    {
        if ((bool)row.GetValue(CleanupHookedProperty)) return;
        row.SetValue(CleanupHookedProperty, true);
        row.Unloaded += (_, _) => Reset(row);
        row.DataContextChanged += (_, _) => Reset(row);
    }

    private static void Reset(ListBoxItem row)
    {
        MotionDriver.Current.Cancel(row);
        if (row.RenderTransform is TranslateTransform shift) shift.X = shift.Y = 0;
        row.Opacity = 1;
    }
}
