using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Motion for the parts only the dev panel layout has: a row's actions replacing its time, and the
/// selected records' buttons. Uses the shared driver and tokens; with motion off or on the shipped set, states switch at once.
/// </summary>
internal static class PanelMotion
{
    /// <summary>Set on a row's action strip. The previous sibling (the row's time) makes way for it.</summary>
    public static readonly DependencyProperty RevealedProperty = DependencyProperty.RegisterAttached(
        "Revealed", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false, RevealedChanged));
    public static void SetRevealed(DependencyObject element, bool value) => element.SetValue(RevealedProperty, value);
    public static bool GetRevealed(DependencyObject element) => (bool)element.GetValue(RevealedProperty);

    /// <summary>Set while the pointer is over the row. Only a pointer that stays brings the actions; one that passes does not.</summary>
    public static readonly DependencyProperty HoveredProperty = DependencyProperty.RegisterAttached(
        "Hovered", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false, IntentChanged));
    public static void SetHovered(DependencyObject element, bool value) => element.SetValue(HoveredProperty, value);
    public static bool GetHovered(DependencyObject element) => (bool)element.GetValue(HoveredProperty);

    /// <summary>Set while the keyboard is on one of the row's actions, which shows them at once.</summary>
    public static readonly DependencyProperty FocusedProperty = DependencyProperty.RegisterAttached(
        "Focused", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false, IntentChanged));
    public static void SetFocused(DependencyObject element, bool value) => element.SetValue(FocusedProperty, value);
    public static bool GetFocused(DependencyObject element) => (bool)element.GetValue(FocusedProperty);

    /// <summary>Set while the record is selected, which shows its actions at once and keeps them, wherever the pointer is.</summary>
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.RegisterAttached(
        "Selected", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false, IntentChanged));
    public static void SetSelected(DependencyObject element, bool value) => element.SetValue(SelectedProperty, value);
    public static bool GetSelected(DependencyObject element) => (bool)element.GetValue(SelectedProperty);

    /// <summary>How long the pointer must stay on a record, in milliseconds.</summary>
    internal static double Dwell { get; set; } = 300;
    /// <summary>A record's keys fade where they stand instead of sliding out.</summary>
    internal static bool Fades { get; set; }
    private static readonly DispatcherTimer dwellTimer = new(DispatcherPriority.Input);
    private static DependencyObject? waiting;
    private static bool preparing;

    static PanelMotion() => dwellTimer.Tick += (_, _) =>
    {
        dwellTimer.Stop();
        if (preparing)
        {
            // Halfway through the wait the buttons are made, unseen, so that the slide does not begin with a stall.
            preparing = false; (waiting as RowActionStrip)?.EnsureButtons();
            dwellTimer.Interval = System.TimeSpan.FromMilliseconds(Dwell / 2); dwellTimer.Start(); return;
        }
        var row = waiting; waiting = null;
        if (row is not null && GetHovered(row)) SetRevealed(row, true);
    };

    // A click that unselects a record puts its keys away for good: the pointer still lies there, and while the button was down the
    // window held the mouse, so the row takes the release for a new arrival. They come again once the pointer has left and returned.
    private static DependencyObject? dismissed;
    private static bool parting;
    internal static System.Func<FrameworkElement, bool> PointerOver { get; set; } = element =>
    {
        if (VisualTreeHelper.GetParent(element) is null || Record(element) is not { } row) return false;
        Point at = System.Windows.Input.Mouse.GetPosition(row); return at.X >= 0 && at.Y >= 0 && at.X < row.ActualWidth && at.Y < row.ActualHeight;
    };

    // While a drag chooses records their keys come with it, but unpacked with the pictures rather than all in the one that passes many records.
    private static readonly System.Collections.Generic.List<DependencyObject> held = new();
    private static bool holding;
    internal static bool Holding
    {
        get => holding;
        set
        {
            holding = value;
        }
    }
    private static void Unpack(object? sender, System.EventArgs e)
    {
        int many = System.Math.Max(1, held.Count / 4); // A quick drag must not leave them behind.
        while (held.Count > 0)
        {
            var next = held[0]; held.RemoveAt(0);
            if (!GetSelected(next) || GetRevealed(next)) continue;
            SetRevealed(next, true); if (--many <= 0 && held.Count > 0) return;
        }
        CompositionTarget.Rendering -= Unpack;
    }

    private static void IntentChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        bool unselected = args.Property == SelectedProperty && !(bool)args.NewValue;
        if (unselected && !GetFocused(element) && element is FrameworkElement keys && PointerOver(keys)) dismissed = element;
        else if (ReferenceEquals(dismissed, element) && (GetSelected(element) || GetFocused(element) || args.Property == HoveredProperty && !(bool)args.NewValue)) dismissed = null;
        if (ReferenceEquals(waiting, element)) { dwellTimer.Stop(); waiting = null; }
        if (holding && args.Property == SelectedProperty) { if (GetSelected(element) && !GetRevealed(element)) { if (!held.Contains(element)) { held.Add(element); CompositionTarget.Rendering -= Unpack; CompositionTarget.Rendering += Unpack; } return; } held.Remove(element); }
        if (GetFocused(element) || GetSelected(element) && !held.Contains(element)) SetRevealed(element, true);
        else if (!GetHovered(element) || ReferenceEquals(dismissed, element)) { parting = unselected; try { SetRevealed(element, false); } finally { parting = false; } }
        else if (!GetRevealed(element))
        {
            waiting = element; preparing = true; dwellTimer.Stop(); dwellTimer.Interval = System.TimeSpan.FromMilliseconds(Dwell / 2); dwellTimer.Start();
        }
    }

    private static bool Animates(FrameworkElement element) => RuntimeFeatureSwitches.FluidMotion && element.IsLoaded && element.IsVisible
        && MotionPolicy.Allows(MotionDomain.MicroInteraction);

    private static void RevealedChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        bool shown = (bool)args.NewValue;
        if (shown && element is RowActionStrip strip) strip.EnsureButtons();
        if (element is not FrameworkElement actions || actions.Parent is not Panel row) return;
        actions.Unloaded -= Settle; actions.Unloaded += Settle;
        actions.IsHitTestVisible = shown; // Never clickable while unseen.
        double away = Away(actions, row); System.Action done = () => Record(actions)?.RenewCache();
        if (Fades && Animates(actions))
        {
            // In place at once, and in place until they are gone: the title gives way before the keys are seen and comes back after them.
            var time = Info(actions, row); if (shown) Stand(actions, 0); if (time is not null) Stand(time, 0);
            Fade(actions, shown ? 1 : 0, () => { if (!GetRevealed(actions)) Stand(actions, away); done(); }); if (time is not null) Fade(time, shown ? 0 : 1, done);
            return;
        }
        // Leaving is quicker than arriving, so sweeping the pointer down the list leaves no trail.
        Move(actions, shown ? 1 : 0, shown ? 0 : away, 0, shown, settled: done);
        if (Info(actions, row) is { } info)
            Move(info, shown ? 0 : 1, shown ? -MotionTokens.RowActionSlide / 2 : 0, 0, !shown, settled: done);
    }

    private static void Stand(FrameworkElement part, double x) { MotionDriver.Current.Cancel(part, "panel-x"); Shift(part).X = x; (part as RowActionStrip)?.GiveRoom(x); }
    private static void Fade(FrameworkElement part, double to, System.Action settled) => MotionDriver.Current.Animate(part, "panel-opacity", part.Opacity, to, parting ? MotionTokens.RowPutAway : MotionTokens.Hover, value => part.Opacity = value, settled);

    /// <summary>A star just lit springs up from small and rests at its size.</summary>
    internal static void PopStar(DependencyObject row)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(row); index++)
        {
            var child = VisualTreeHelper.GetChild(row, index); PopStar(child);
            if (child is not FrameworkElement { Name: "StarFill" or "StarMark", Visibility: Visibility.Visible } star || !Animates(star)) continue;
            var scale = new ScaleTransform(.3, .3); star.RenderTransformOrigin = new Point(.5, .5); star.RenderTransform = scale;
            MotionDriver.Current.Animate(star, "star-pop", .3, 1, MotionTokens.StarPop, value => scale.ScaleX = scale.ScaleY = value, () => Record(star)?.RenewCache());
        }
    }

    // A clipped strip starts wholly behind its right edge and slides out from it.
    private static double Away(FrameworkElement actions, Panel row) => row.ClipToBounds && actions.ActualWidth > 0 ? actions.ActualWidth : MotionTokens.RowActionSlide;

    private static FrameworkElement? Info(FrameworkElement actions, Panel row) => row.Children.OfType<FrameworkElement>().ElementAtOrDefault(row.Children.IndexOf(actions) - 1);

    private static CachedHistoryRow? Record(DependencyObject part)
    {
        for (DependencyObject? at = part; at is not null; at = VisualTreeHelper.GetParent(at)) if (at is CachedHistoryRow record) return record;
        return null;
    }

    // The driver drops the motion of a part that leaves the window, wherever it was. Put it at its end, or the row comes back with half its actions.
    private static void Settle(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement actions || actions.Parent is not Panel row) return;
        bool shown = GetRevealed(actions);
        Put(actions, shown ? 1 : 0, shown ? 0 : Away(actions, row), 0);
        if (Info(actions, row) is { } info) Put(info, shown ? 0 : 1, shown ? -MotionTokens.RowActionSlide / 2 : 0, 0);
        Record(actions)?.RenewCache();
    }

    private static void Put(FrameworkElement element, double opacity, double x, double y)
    {
        MotionDriver.Current.Cancel(element);
        TranslateTransform shift = Shift(element); element.Opacity = opacity; shift.X = x; shift.Y = y; (element as RowActionStrip)?.GiveRoom(x);
    }

    /// <summary>Shows or hides button slots one after another; a hidden slot gives up its space once it has left.</summary>
    /// <param name="rises">Where keys slide, it comes up from below and goes down again.</param>
    internal static void Present(FrameworkElement[] slots, bool shown, bool rises = false)
    {
        if (rises) foreach (var slot in slots) slot.SetValue(RisesProperty, true);
        rises &= !Fades; // One setting for all keys: they fade in place, or they slide.
        for (int index = 0; index < slots.Length; index++)
        {
            FrameworkElement slot = slots[index];
            if (Equals(slot.Tag, shown)) continue;
            bool first = slot.Tag is null;
            slot.Tag = shown;
            if (shown && slot.Visibility != Visibility.Visible)
            {
                slot.Visibility = Visibility.Visible;
                slot.Opacity = 0; Shift(slot).X = rises || Fades ? 0 : MotionTokens.KeySlide; Shift(slot).Y = rises ? MotionTokens.KeySlide : 0; if (!first) MakeRoom(slot, -1, slots);
            }
            slot.IsHitTestVisible = shown;
            if (first || !Animates(slot))
            {
                MotionDriver.Current.Cancel(slot);
                slot.Opacity = shown ? 1 : 0; Shift(slot).X = Shift(slot).Y = 0;
                slot.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }
            Move(slot, shown ? 1 : 0, shown || rises || Fades ? 0 : MotionTokens.KeySlide / 2, rises && !shown ? MotionTokens.KeySlide : 0, shown, shown && !Fades ? MotionTokens.Stagger(index) / 2 : 0,
                shown ? null : () => { if (!Equals(slot.Tag, false) || slot.Visibility != Visibility.Visible) return; MakeRoom(slot, 1, slots); slot.Visibility = Visibility.Collapsed; }, arrive: MotionTokens.KeyReveal);
        }
    }

    private static readonly DependencyProperty RisesProperty = DependencyProperty.RegisterAttached("Rises", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false));

    /// <summary>The keys before one that comes or goes are laid out in their new places at once; they are seen to move there.</summary>
    private static void MakeRoom(FrameworkElement slot, int way, FrameworkElement[] together)
    {
        if (slot.Parent is not Panel line) return; double wide = slot is Decorator { Child: FrameworkElement { Width: > 0 } key } ? key.Width : slot.ActualWidth;
        foreach (var other in line.Children.OfType<FrameworkElement>().TakeWhile(other => other != slot))
        {
            if (Fades && together.Contains(other)) continue; // Those that fade in with it stand where they belong at once.
            if (!Equals(other.Tag, true) || other.Visibility != Visibility.Visible || !Animates(other) || other.ActualWidth <= 0) continue;
            if (Fades || (bool)other.GetValue(RisesProperty))
            {
                // It never goes sideways: it comes anew in its new place, in its own way.
                MotionDriver.Current.Cancel(other); other.Opacity = 0; Shift(other).X = 0; Shift(other).Y = Fades ? 0 : MotionTokens.KeySlide; Move(other, 1, 0, 0, true, arrive: MotionTokens.KeyReveal); continue;
            }
            var shift = Shift(other); double from = shift.X - way * wide; shift.X = from; MotionDriver.Current.Cancel(other, "panel-x");
            MotionDriver.Current.Animate(other, "panel-x", from, 0, MotionTokens.KeyReveal, value => shift.X = value);
        }
    }

    /// <summary>A label whose meaning has just changed rises into place.</summary>
    internal static void Rise(FrameworkElement label)
    {
        if (!Animates(label)) return;
        label.Opacity = 0; Shift(label).Y = MotionTokens.FooterRise / 2;
        Move(label, 1, 0, 0, true);
    }

    private static void Move(FrameworkElement element, double opacity, double x, double y, bool arriving, double delay = 0, System.Action? completed = null, System.Action? settled = null, MotionSpec? arrive = null)
    {
        TranslateTransform shift = Shift(element);
        if (!Animates(element))
        {
            Put(element, opacity, x, y); completed?.Invoke(); settled?.Invoke();
            return;
        }
        var strip = element as RowActionStrip;
        MotionSpec move = arriving ? strip is null ? arrive ?? MotionTokens.PanelReveal : MotionTokens.RowReveal : parting ? MotionTokens.RowPutAway : MotionTokens.Hover, fade = parting ? MotionTokens.RowPutAway : MotionTokens.Hover;
        MotionDriver.Current.Animate(element, "panel-x", shift.X, x, move, value => { shift.X = value; strip?.GiveRoom(value); }, settled, delay);
        MotionDriver.Current.Animate(element, "panel-y", shift.Y, y, move, value => shift.Y = value, delay: delay);
        MotionDriver.Current.Animate(element, "panel-opacity", element.Opacity, opacity, fade, value => element.Opacity = value, completed + settled, delay);
    }

    private static TranslateTransform Shift(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform { IsFrozen: false } existing) return existing;
        var shift = new TranslateTransform(); element.RenderTransform = shift; return shift;
    }
}
