using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// A button that opens a popup and closes it again. A press anywhere else closes the popup too: in the window, on the parts
/// that move the window, or in another program. A popup only notices these by itself while it holds the mouse, which it can lose.
/// </summary>
internal static class PopupToggle
{
    // The popup's Closed event comes only after it has faded, later than the click, so its IsOpen is followed instead.
    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached("Shown", typeof(bool), typeof(PopupToggle),
        new PropertyMetadata(false, (button, args) => { if (!(bool)args.NewValue) button.SetValue(ClosedAtProperty, Environment.TickCount64); ((Action<bool>?)button.GetValue(ChangedProperty))?.Invoke((bool)args.NewValue); }));
    private static readonly DependencyProperty ClosedAtProperty = DependencyProperty.RegisterAttached("ClosedAt", typeof(long), typeof(PopupToggle), new PropertyMetadata(long.MinValue / 2));
    private static readonly DependencyProperty ChangedProperty = DependencyProperty.RegisterAttached("Changed", typeof(Action<bool>), typeof(PopupToggle), new PropertyMetadata(null));

    /// <summary>Set by whoever places the popup: it stands above its button and rolls up from it.</summary>
    internal static readonly DependencyProperty AboveProperty = DependencyProperty.RegisterAttached("Above", typeof(bool), typeof(PopupToggle), new PropertyMetadata(false));

    /// <summary>A popup that rolls out from under its button and back. Windows does not close it; everything that does goes through here.</summary>
    private sealed class Roll(Popup popup, Grid host, Border surface, FrameworkElement content, Action<double> turned)
    {
        private double at; private bool leaving; private Action? after;
        internal bool Wanted => popup.IsOpen && !leaving;

        internal void Open()
        {
            bool fresh = !popup.IsOpen; leaving = false; Follow(); if (fresh) { at = 0; popup.IsOpen = true; }
            if (!popup.IsOpen) return;
            surface.Height = content.Height = host.Height = double.NaN; host.UpdateLayout();
            double whole = surface.ActualHeight;
            if (whole <= 0 || !MotionPolicy.Allows(MotionDomain.Overlay)) { at = 1; Free(); return; }
            // Its window keeps its full size; only the surface in it grows, over content that lies still
            // and is cut by its own layout. The surface itself is not clipped: that would take its shadow and round corners.
            host.Height = host.ActualHeight; content.Height = content.ActualHeight; content.VerticalAlignment = VerticalAlignment.Top; surface.VerticalAlignment = VerticalAlignment.Top;
            Run(1, whole, MotionTokens.MenuOut, Free);
        }

        /// <summary>What the choice sets going waits until the menu is gone: a list laid out anew in the same moment would swallow its way back.</summary>
        internal void Close(Action? then = null)
        {
            if (then is not null) { Follow(); after = then; }
            if (!popup.IsOpen) { Follow(); return; }
            if (leaving) return;
            if (!MotionPolicy.Allows(MotionDomain.Overlay) || surface.ActualHeight <= 0) { popup.IsOpen = false; return; }
            leaving = true; double whole = double.IsNaN(content.Height) ? surface.ActualHeight : content.Height + surface.ActualHeight - ((FrameworkElement)content).ActualHeight;
            if (double.IsNaN(content.Height)) { host.Height = host.ActualHeight; content.Height = content.ActualHeight; content.VerticalAlignment = surface.VerticalAlignment = VerticalAlignment.Top; full = whole; }
            Run(0, full, MotionTokens.MenuBack, () => popup.IsOpen = false);
        }

        private void Follow() { if (after is not { } next) return; after = null; popup.Dispatcher.BeginInvoke(next, DispatcherPriority.Background); }

        private double full;
        private void Run(double to, double whole, MotionSpec spec, Action done)
        {
            full = whole; void Step(double value) { at = value; double shown = Math.Clamp(value, 0, 1); content.VerticalAlignment = surface.VerticalAlignment = (bool)popup.GetValue(AboveProperty) ? VerticalAlignment.Bottom : VerticalAlignment.Top; surface.Height = Math.Max(16, full * shown); surface.Opacity = Math.Clamp(shown / .25, 0, 1); turned(shown); }
            Step(at); MotionDriver.Current.Animate(surface, "menu-roll", at, to, spec, Step, done);
        }

        private void Free() { surface.Height = content.Height = host.Height = double.NaN; content.VerticalAlignment = VerticalAlignment.Stretch; surface.Opacity = 1; turned(1); }
        /// <summary>However it was closed, the next opening starts from nothing.</summary>
        internal void Gone() { MotionDriver.Current.Cancel(surface, "menu-roll"); leaving = false; at = 0; Free(); turned(0); Follow(); }
    }

    private static readonly DependencyProperty RollProperty = DependencyProperty.RegisterAttached("Roll", typeof(Roll), typeof(PopupToggle), new PropertyMetadata(null));

    /// <summary>Puts a popup away the way it came.</summary>
    internal static void Close(Popup popup, Action? then = null) { if (popup.GetValue(RollProperty) is Roll roll) roll.Close(then); else { popup.IsOpen = false; then?.Invoke(); } }

    internal static void AttachRolling(Button button, Popup popup, Grid host, Border surface, FrameworkElement content, Action<double> turned)
    {
        popup.StaysOpen = true; popup.PopupAnimation = PopupAnimation.None; popup.SetValue(RollProperty, new Roll(popup, host, surface, content, turned)); Attach(button, popup);
    }

    internal static void Attach(Button button, Popup popup)
    {
        var roll = (Roll?)popup.GetValue(RollProperty);
        bool closing = false; Window? window = null; HwndSource? source = null;
        var watch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        watch.Tick += (_, _) => { if (Pressed() && OutsideProgram()) Close(popup); };
        MouseButtonEventHandler press = (_, e) => { if (!Within(popup.Child, e.OriginalSource) && !Within(button, e.OriginalSource)) Close(popup); };
        EventHandler left = (_, _) => Close(popup);
        HwndSourceHook hook = (IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) => { if (message is 0x00A1 or 0x00A4) Close(popup); return IntPtr.Zero; }; // A press on the caption.
        button.SetValue(ChangedProperty, new Action<bool>(shown =>
        {
            if (shown)
            {
                window = Window.GetWindow(button); if (window is null) return;
                source = PresentationSource.FromVisual(window) as HwndSource;
                window.AddHandler(UIElement.PreviewMouseDownEvent, press, true); window.Deactivated += left; source?.AddHook(hook); Pressed(); watch.Start();
            }
            else if (window is not null)
            {
                watch.Stop(); window.RemoveHandler(UIElement.PreviewMouseDownEvent, press); window.Deactivated -= left; source?.RemoveHook(hook); window = null; source = null; roll?.Gone();
            }
        }));
        BindingOperations.SetBinding(button, ShownProperty, new Binding(nameof(Popup.IsOpen)) { Source = popup, Mode = BindingMode.OneWay });
        if (roll is not null)
        {
            // Nothing else closes it on the press, so the click finds it as the user sees it.
            button.Click += (_, _) => { if (roll.Wanted) roll.Close(); else { if (!popup.IsOpen) PlaceAtRest(button, popup); roll.Open(); } };
            return;
        }
        button.PreviewMouseLeftButtonDown += (_, _) => closing = popup.IsOpen || Environment.TickCount64 - (long)button.GetValue(ClosedAtProperty) < 200;
        button.Click += (_, _) => { bool open = !closing && !popup.IsOpen; closing = false; if (open && RuntimeFeatureSwitches.PanelLayout) PlaceAtRest(button, popup); popup.IsOpen = open; };
    }

    /// <summary>A pressed button is drawn a little smaller. The popup goes by the place the button has at rest.</summary>
    private static void PlaceAtRest(Button button, Popup popup)
    {
        if (VisualTreeHelper.GetParent(button) is not UIElement parent) return;
        popup.PlacementTarget = parent; popup.PlacementRectangle = new Rect((Point)VisualTreeHelper.GetOffset(button), button.RenderSize);
    }

    private static bool Within(DependencyObject? root, object? part)
    {
        for (var at = part as DependencyObject; at is not null; at = (at is Visual ? VisualTreeHelper.GetParent(at) : null) ?? LogicalTreeHelper.GetParent(at)) if (ReferenceEquals(at, root)) return true;
        return false;
    }

    private static bool Pressed() => ((GetAsyncKeyState(1) | GetAsyncKeyState(2)) & 0x8001) != 0;
    private static bool OutsideProgram()
    {
        if (!GetCursorPos(out var at)) return false;
        IntPtr under = WindowFromPoint(at); if (under == IntPtr.Zero) return false;
        GetWindowThreadProcessId(under, out uint process); return process != (uint)Environment.ProcessId;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Place { public int X, Y; }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Place point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Place point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
