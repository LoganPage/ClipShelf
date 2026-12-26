using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ClipShelf;

// Only the two flat row surfaces animate. The cached row's text and icons stay static.
internal static class SelectionRowMotion
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SelectionRowMotion),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ListBoxItem row) return;
        if ((bool)args.NewValue)
        {
            row.Loaded += RowLoaded;
            row.Unloaded += RowUnloaded;
            row.Selected += SelectionChanged;
            row.Unselected += SelectionChanged;
            row.MouseEnter += HoverChanged;
            row.MouseLeave += HoverChanged;
            if (row.IsLoaded) Update(row, animate: false);
        }
        else
        {
            row.Loaded -= RowLoaded;
            row.Unloaded -= RowUnloaded;
            row.Selected -= SelectionChanged;
            row.Unselected -= SelectionChanged;
            row.MouseEnter -= HoverChanged;
            row.MouseLeave -= HoverChanged;
            StopAnimations(row);
        }
    }

    private static void RowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListBoxItem row) Update(row, animate: false);
    }

    private static void RowUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListBoxItem row) StopAnimations(row);
    }

    private static void SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is ListBoxItem row && ReferenceEquals(e.OriginalSource, row))
            Update(row, animate: CanAnimate(row));
    }

    private static void HoverChanged(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not ListBoxItem row) return;
        if (RuntimeFeatureSwitches.PanelLayout && CanAnimate(row)) FollowPointer(row, e);
        UpdateHover(row, animate: CanAnimate(row));
    }

    // Windows reports a quick pointer only here and there: rows between two reports never hear of it, and one it crosses
    // within a frame would go dark before it lit. Every row it passes is lit, then fades, the earlier the fainter.
    private static readonly WeakReference<ListBoxItem?> left = new(null);
    private static Point leftAt; private static long leftTime;

    private static void FollowPointer(ListBoxItem row, System.Windows.Input.MouseEventArgs e)
    {
        if (ItemsControl.ItemsControlFromItemContainer(row) is not ListBox list) return;
        Point now = e.GetPosition(list);
        if (!row.IsMouseOver)
        {
            left.SetTarget(row); leftAt = lastPoint; leftTime = Environment.TickCount64; lastPoint = now;
            return;
        }
        bool moved = Math.Abs(now.Y - leftAt.Y) > .5; lastPoint = now;
        if (!moved || list is HistoryListBox { IsGliding: true } || Environment.TickCount64 - leftTime > 60 || !left.TryGetTarget(out var from) || from is null) return;
        left.SetTarget(null);
        Trail(list, list.ItemContainerGenerator.IndexFromContainer(from), list.ItemContainerGenerator.IndexFromContainer(row));
    }
    private static Point lastPoint;

    /// <summary>Lights the row the pointer left and those it jumped over on its way to another, then lets them fade.</summary>
    internal static void Trail(ListBox list, int from, int to)
    {
        if (from < 0 || to < 0 || from == to) return;
        int step = Math.Sign(to - from), count = Math.Abs(to - from);
        for (int index = 0; index < count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(from + index * step) is not ListBoxItem { IsSelected: false } row || !CanAnimate(row)
                || row.Template.FindName("RowHover", row) is not Border hover) continue;
            hover.Opacity = Math.Max(hover.Opacity, count == 1 ? .8 : .4 + .5 * index / (count - 1));
            MotionDriver.Current.Cancel(hover, "hover-opacity");
            MotionDriver.Current.Animate(hover, "hover-opacity", hover.Opacity, 0, MotionTokens.HoverTrail, value => hover.Opacity = value);
        }
    }

    private static bool CanAnimate(ListBoxItem row) => row.IsLoaded && row.IsVisible
        && RuntimeFeatureSwitches.RowMotionEnabled && MotionPolicy.Allows(MotionDomain.MicroInteraction);

    private static void Update(ListBoxItem row, bool animate)
    {
        if (row.Template.FindName("RowBg", row) is Border layer)
        {
            SetOpacity(layer, "selection-opacity", row.IsSelected ? 1 : 0, MotionTokens.Selection, animate);
            UpdateAccentBar(layer, row.IsSelected, animate);
        }
        UpdateHover(row, animate);
    }

    // Dev build only: the accent bar grows from its middle as the row becomes selected.
    private static void UpdateAccentBar(Border layer, bool selected, bool animate)
    {
        if (!animate || !selected || !RuntimeFeatureSwitches.FluidMotion || layer.Child is not Border bar) { RestAccentBar(layer); return; }
        if (bar.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
        {
            bar.RenderTransformOrigin = new Point(.5, .5);
            bar.RenderTransform = scale = new ScaleTransform(1, 1);
        }
        if (!MotionDriver.Current.HasChannel(bar, "accent-bar")) scale.ScaleY = MotionTokens.AccentBarRest;
        MotionDriver.Current.Animate(bar, "accent-bar", scale.ScaleY, 1, MotionTokens.AccentBar, value => scale.ScaleY = value);
    }

    private static void RestAccentBar(Border layer)
    {
        if (layer.Child is not Border { RenderTransform: ScaleTransform { IsFrozen: false } scale } bar) return;
        MotionDriver.Current.Cancel(bar, "accent-bar");
        scale.ScaleY = 1;
    }

    private static void UpdateHover(ListBoxItem row, bool animate)
    {
        if (row.Template.FindName("RowHover", row) is Border hover)
            SetOpacity(hover, "hover-opacity", row.IsMouseOver && !row.IsSelected ? 1 : 0, MotionTokens.Hover, animate);
    }

    private static void StopAnimations(ListBoxItem row)
    {
        if (row.Template.FindName("RowBg", row) is Border layer)
        {
            MotionDriver.Current.Cancel(layer, "selection-opacity");
            RestAccentBar(layer);
        }
        if (row.Template.FindName("RowHover", row) is Border hover)
        {
            MotionDriver.Current.Cancel(hover, "hover-opacity");
            hover.Opacity = 0;
        }
    }

    private static void SetOpacity(Border surface, string channel, double target, MotionSpec spec, bool animate)
    {
        if (!animate)
        {
            MotionDriver.Current.Cancel(surface, channel);
            surface.Opacity = target;
            return;
        }
        MotionDriver.Current.Animate(surface, channel, surface.Opacity, target,
            spec, value => surface.Opacity = value);
    }
}
