using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// The press response shared by every button, as on the Mac 2.0.0 (iOS 26 style): the control swells
/// a little while pressed and springs back on release. A quick click is held for a moment so it shows
/// as clearly as a long press. Inside a press group (a glass capsule of several buttons, marked with
/// <see cref="PressGroupProperty"/>) the whole capsule swells instead. ButtonBase semantics are untouched.
/// </summary>
internal static class PressableMotion
{
    private sealed class State
    {
        internal Surface? Surface;
        internal Window? Window;
        internal bool PointerPressed;
        internal bool PointerInside;
        internal bool KeyboardPressed;
        internal bool Pressed => PointerPressed && PointerInside || KeyboardPressed;
    }

    /// <summary>What visibly swells: the button itself, or the capsule of its press group.</summary>
    private sealed class Surface
    {
        internal required FrameworkElement Element;
        internal required ScaleTransform Scale;
        internal Transform? OriginalTransform;
        internal Point OriginalOrigin;
        internal readonly List<WeakReference<ButtonBase>> Members = new();
        internal bool Shown;
        internal long PressedAt;
        internal int Token;
        internal DispatcherTimer? HoldTimer;
    }

    private sealed class WindowButtons
    {
        internal readonly List<WeakReference<ButtonBase>> Buttons = new();
    }

    private static readonly ConditionalWeakTable<ButtonBase, State> states = new();
    private static readonly ConditionalWeakTable<FrameworkElement, Surface> surfaces = new();
    private static readonly ConditionalWeakTable<Window, WindowButtons> windowButtons = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PressableMotion), new PropertyMetadata(false, Changed));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>Marks a capsule whose buttons swell it as a whole.</summary>
    public static readonly DependencyProperty PressGroupProperty = DependencyProperty.RegisterAttached(
        "PressGroup", typeof(bool), typeof(PressableMotion), new PropertyMetadata(false));

    public static void SetPressGroup(DependencyObject element, bool value) => element.SetValue(PressGroupProperty, value);
    public static bool GetPressGroup(DependencyObject element) => (bool)element.GetValue(PressGroupProperty);

    /// <summary>Shows or releases the press response without running the button's command (motion demo).</summary>
    internal static void ShowPress(ButtonBase button, bool pressed)
    {
        if (!states.TryGetValue(button, out var state)) return;
        state.KeyboardPressed = pressed;
        Apply(button, true);
    }

    /// <summary>The element that swells for this button (for tests).</summary>
    internal static FrameworkElement? SurfaceOf(ButtonBase button) =>
        states.TryGetValue(button, out var state) ? state.Surface?.Element : null;

    /// <summary>The swell transform of an element that has been a press surface (for tests).</summary>
    internal static ScaleTransform? ScaleOf(FrameworkElement element) =>
        surfaces.TryGetValue(element, out var surface) ? surface.Scale : null;

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ButtonBase button) return;
        if ((bool)args.NewValue) Attach(button); else Detach(button);
    }

    private static void Attach(ButtonBase button)
    {
        if (states.TryGetValue(button, out _)) return;
        states.Add(button, new State());
        button.Loaded += Loaded;
        button.Unloaded += Unloaded;
        button.MouseEnter += MouseEnter;
        button.MouseLeave += MouseLeave;
        button.PreviewMouseMove += PointerMove;
        button.PreviewMouseLeftButtonDown += PointerDown;
        button.PreviewMouseLeftButtonUp += PointerUp;
        button.LostMouseCapture += LostCapture;
        button.PreviewKeyDown += KeyDown;
        button.PreviewKeyUp += KeyUp;
        button.LostKeyboardFocus += LostKeyboardFocus;
        button.IsEnabledChanged += EnabledChanged;
        if (button.IsLoaded) Loaded(button, new RoutedEventArgs());
    }

    private static void Detach(ButtonBase button)
    {
        if (!states.TryGetValue(button, out var state)) return;
        DetachWindow(button, state);
        Reset(button, state, animate: false);
        Leave(button, state);
        button.Loaded -= Loaded; button.Unloaded -= Unloaded;
        button.MouseEnter -= MouseEnter; button.MouseLeave -= MouseLeave;
        button.PreviewMouseMove -= PointerMove;
        button.PreviewMouseLeftButtonDown -= PointerDown; button.PreviewMouseLeftButtonUp -= PointerUp;
        button.LostMouseCapture -= LostCapture; button.PreviewKeyDown -= KeyDown; button.PreviewKeyUp -= KeyUp;
        button.LostKeyboardFocus -= LostKeyboardFocus;
        button.IsEnabledChanged -= EnabledChanged;
        states.Remove(button);
    }

    private static void Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || !states.TryGetValue(button, out var state)) return;
        DetachWindow(button, state);
        state.Window = Window.GetWindow(button);
        if (state.Window is { } window)
        {
            var entry = windowButtons.GetValue(window, target =>
            {
                var created = new WindowButtons();
                target.Deactivated += WindowDeactivated;
                return created;
            });
            entry.Buttons.RemoveAll(item => !item.TryGetTarget(out var live) || ReferenceEquals(live, button));
            entry.Buttons.Add(new WeakReference<ButtonBase>(button));
        }
        FrameworkElement element = GroupOf(button) ?? button;
        if (!ReferenceEquals(state.Surface?.Element, element))
        {
            Leave(button, state);
            state.Surface = Join(element, button);
        }
        Reset(button, state, animate: false);
    }

    private static void Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ButtonBase button && states.TryGetValue(button, out var state))
        { DetachWindow(button, state); Reset(button, state, animate: false); }
    }

    private static FrameworkElement? GroupOf(DependencyObject button)
    {
        for (DependencyObject? node = VisualTreeHelper.GetParent(button); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && GetPressGroup(element)) return element;
            if (node is Window) break;
        }
        return null;
    }

    private static Surface Join(FrameworkElement element, ButtonBase button)
    {
        if (!surfaces.TryGetValue(element, out var surface))
        {
            var scale = new ScaleTransform(1, 1);
            surface = new Surface { Element = element, Scale = scale,
                OriginalTransform = element.RenderTransform, OriginalOrigin = element.RenderTransformOrigin };
            Transform original = element.RenderTransform;
            if (original is null || original == Transform.Identity || original.Value.IsIdentity && original is MatrixTransform)
                element.RenderTransform = scale;
            else
            {
                var group = new TransformGroup(); group.Children.Add(scale); group.Children.Add(original);
                element.RenderTransform = group;
            }
            element.RenderTransformOrigin = new Point(.5, .5);
            surfaces.Add(element, surface);
        }
        surface.Members.RemoveAll(member => !member.TryGetTarget(out var live) || ReferenceEquals(live, button));
        surface.Members.Add(new WeakReference<ButtonBase>(button));
        return surface;
    }

    private static void Leave(ButtonBase button, State state)
    {
        if (state.Surface is not { } surface) return;
        state.Surface = null;
        surface.Members.RemoveAll(member => !member.TryGetTarget(out var live) || ReferenceEquals(live, button));
        if (surface.Members.Count > 0) return;
        surface.HoldTimer?.Stop();
        MotionDriver.Current.Cancel(surface.Element);
        surface.Element.RenderTransform = surface.OriginalTransform ?? Transform.Identity;
        surface.Element.RenderTransformOrigin = surface.OriginalOrigin;
        surfaces.Remove(surface.Element);
    }

    private static void DetachWindow(ButtonBase button, State state)
    {
        if (state.Window is { } window && windowButtons.TryGetValue(window, out var entry))
            entry.Buttons.RemoveAll(item => !item.TryGetTarget(out var live) || ReferenceEquals(live, button));
        state.Window = null;
    }

    private static void WindowDeactivated(object? sender, EventArgs e)
    {
        if (sender is not Window window || !windowButtons.TryGetValue(window, out var entry)) return;
        for (int index = entry.Buttons.Count - 1; index >= 0; index--)
        {
            if (!entry.Buttons[index].TryGetTarget(out var button)) { entry.Buttons.RemoveAt(index); continue; }
            if (states.TryGetValue(button, out var state)) Reset(button, state, animate: true);
        }
    }

    private static bool HitInside(ButtonBase button, MouseEventArgs e)
    {
        Point point = e.GetPosition(button);
        return point.X >= 0 && point.Y >= 0 && point.X <= button.ActualWidth && point.Y <= button.ActualHeight;
    }

    private static void MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not ButtonBase button || !states.TryGetValue(button, out var state)) return;
        if (state.PointerPressed && e.LeftButton != MouseButtonState.Pressed) state.PointerPressed = false;
        state.PointerInside = true;
        Apply(button, true);
    }

    private static void MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase button && states.TryGetValue(button, out var state))
        { state.PointerInside = false; Apply(button, true); }
    }

    private static void PointerMove(object sender, MouseEventArgs e)
    {
        if (sender is not ButtonBase button || !states.TryGetValue(button, out var state) || !state.PointerPressed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            state.PointerPressed = false;
            state.PointerInside = HitInside(button, e);
            Apply(button, true);
            return;
        }
        bool inside = HitInside(button, e);
        if (state.PointerInside == inside) return;
        state.PointerInside = inside;
        Apply(button, true);
    }

    private static void PointerDown(object sender, MouseButtonEventArgs e)
    { if (sender is ButtonBase button && states.TryGetValue(button, out var state)) { state.PointerInside = true; state.PointerPressed = true; Apply(button, true); } }
    private static void PointerUp(object sender, MouseButtonEventArgs e)
    { if (sender is ButtonBase button && states.TryGetValue(button, out var state)) { state.PointerPressed = false; Apply(button, true); } }
    private static void LostCapture(object sender, MouseEventArgs e)
    { if (sender is ButtonBase button && states.TryGetValue(button, out var state)) { state.PointerPressed = false; Apply(button, true); } }
    private static void KeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || e.Key is not (Key.Space or Key.Enter) || sender is not ButtonBase button || !states.TryGetValue(button, out var state)) return;
        state.KeyboardPressed = true; Apply(button, true);
    }
    private static void KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter) || sender is not ButtonBase button || !states.TryGetValue(button, out var state)) return;
        state.KeyboardPressed = false; Apply(button, true);
    }
    private static void LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is ButtonBase button && states.TryGetValue(button, out var state) && state.KeyboardPressed)
        { state.KeyboardPressed = false; Apply(button, true); }
    }
    private static void EnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    { if (sender is ButtonBase button && !button.IsEnabled && states.TryGetValue(button, out var state)) Reset(button, state, animate: true); }

    /// <summary>Clears this button's press at once (no minimum hold): deactivation, disabling, unloading.</summary>
    private static void Reset(ButtonBase button, State state, bool animate)
    {
        state.PointerPressed = state.PointerInside = state.KeyboardPressed = false;
        if (state.Surface is not { } surface) return;
        if (AnyPressed(surface)) return;
        surface.Token++;
        surface.HoldTimer?.Stop();
        surface.Shown = false;
        Move(surface, 1, MotionTokens.PressRelease, animate);
    }

    private static bool AnyPressed(Surface surface)
    {
        for (int index = surface.Members.Count - 1; index >= 0; index--)
        {
            if (!surface.Members[index].TryGetTarget(out var button)) { surface.Members.RemoveAt(index); continue; }
            if (button.IsEnabled && states.TryGetValue(button, out var state) && state.Pressed) return true;
        }
        return false;
    }

    private static void Apply(ButtonBase button, bool animate)
    {
        if (!states.TryGetValue(button, out var state) || state.Surface is not { } surface) return;
        bool pressed = AnyPressed(surface);
        if (pressed)
        {
            // A new press while the last one is still held keeps it up.
            surface.Token++;
            surface.HoldTimer?.Stop();
            if (surface.Shown) return;
            surface.Shown = true;
            surface.PressedAt = Environment.TickCount64;
            Move(surface, GetPressGroup(surface.Element) ? MotionTokens.GroupPressScale : MotionTokens.PressScale, MotionTokens.Press, animate);
            return;
        }
        if (!surface.Shown) return;
        if (!animate || !surface.Element.IsLoaded || !surface.Element.IsVisible || !MotionPolicy.Allows(MotionDomain.MicroInteraction))
        {
            surface.Token++;
            surface.HoldTimer?.Stop();
            Release(surface, animate: false);
            return;
        }
        double wait = MotionTokens.PressMinimumHold - (Environment.TickCount64 - surface.PressedAt) / 1000d;
        if (wait <= 0) { Release(surface, animate); return; }
        if (surface.HoldTimer is null)
        {
            surface.HoldTimer = new DispatcherTimer(DispatcherPriority.Normal, surface.Element.Dispatcher);
            surface.HoldTimer.Tick += (_, _) =>
            {
                surface.HoldTimer.Stop();
                if (surface.Shown && !AnyPressed(surface)) Release(surface, animate: true);
            };
        }
        surface.HoldTimer.Stop();
        surface.HoldTimer.Interval = TimeSpan.FromSeconds(wait);
        surface.HoldTimer.Start();
    }

    private static void Release(Surface surface, bool animate)
    {
        surface.Shown = false;
        Move(surface, 1, MotionTokens.PressRelease, animate);
    }

    private static void Move(Surface surface, double scale, MotionSpec spec, bool animate)
    {
        FrameworkElement element = surface.Element;
        ScaleTransform transform = surface.Scale;
        if (!animate || !element.IsLoaded || !MotionPolicy.Allows(MotionDomain.MicroInteraction))
        {
            MotionDriver.Current.Snap(element, "press-x", scale, value => transform.ScaleX = value);
            MotionDriver.Current.Snap(element, "press-y", scale, value => transform.ScaleY = value);
            return;
        }
        MotionDriver.Current.Animate(element, "press-x", transform.ScaleX, scale, spec, value => transform.ScaleX = value);
        MotionDriver.Current.Animate(element, "press-y", transform.ScaleY, scale, spec, value => transform.ScaleY = value);
    }
}
