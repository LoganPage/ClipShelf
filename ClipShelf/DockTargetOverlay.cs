using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Drag feedback for the edge dock: an accent glow drawn on the screen edge itself, along the span
/// the shelf will cover once it docks. It lives in its own click-through, non-activating topmost
/// window because while dragging the shelf's own edge is often past the screen edge or under
/// Windows' Snap Layouts flyout. Fades on the shared springs; reduced motion shows and hides at once.
/// </summary>
internal sealed class DockTargetOverlay
{
    internal const double Depth = 16; // DIP
    private readonly Window owner;
    private Window? overlay;
    private Border? glow;
    private DockEdge edge = DockEdge.None;

    internal DockTargetOverlay(Window owner) => this.owner = owner;

    internal bool IsShown => overlay is { IsVisible: true } && glow is { Opacity: > 0.01 };
    internal double Opacity => glow?.Opacity ?? 0;
    /// <summary>Native bounds of the overlay window, physical pixels.</summary>
    internal Rect Bounds => overlay is not null && GetWindowRect(new WindowInteropHelper(overlay).Handle, out NativeRect r)
        ? new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : Rect.Empty;

    /// <summary>Shows the glow on <paramref name="target"/>'s screen edge strip, or fades it out for None.</summary>
    internal void Update(DockEdge target, Rect strip)
    {
        if (target == DockEdge.None || strip.IsEmpty) { FadeOut(); return; }
        var window = Ensure(); if (MotionDriver.Current.HasChannel(glow!, "dock-run")) { MotionDriver.Current.Cancel(glow!, "dock-run"); edge = DockEdge.None; }
        if (target != edge) Paint(target);
        edge = target;
        double scale = owner.IsLoaded ? VisualTreeHelper.GetDpi(owner).DpiScaleX : 1;
        int depth = (int)Math.Round(Depth * scale);
        int x = (int)Math.Round(strip.Left), y = (int)Math.Round(strip.Top);
        int w = (int)Math.Round(strip.Width), h = (int)Math.Round(strip.Height);
        switch (target)
        {
            case DockEdge.Top: h = depth; break;
            case DockEdge.Left: w = depth; break;
            case DockEdge.Right: x -= depth; w = depth; break;
        }
        if (!window.IsVisible) { glow!.Opacity = 0; window.Show(); }
        IntPtr handle = new WindowInteropHelper(window).Handle;
        // HWND_TOPMOST each time: stay above the Snap flyout that Windows raises during the drag.
        SetWindowPos(handle, new IntPtr(-1), x, y, Math.Max(1, w), Math.Max(1, h), 0x0010 | 0x0040); // NOACTIVATE | SHOWWINDOW
        Fade(1);
    }

    /// <summary>In the panel layout the edge is marked by a line like the docked shelf's own bar, not by a glow.</summary>
    private static bool Plain => RuntimeFeatureSwitches.PanelLayout;

    /// <summary>Caught: the line that marked the place draws together into the bar, and goes.</summary>
    internal void Catch(DockEdge target, Rect shown, Rect seat)
    {
        if (!MotionPolicy.Allows(MotionDomain.Overlay)) { Hide(); return; }
        if (seat.IsEmpty) { Hide(); return; }
        // The bar may stand where the shelf does not reach; the line goes over to it.
        Rect all = Rect.Union(shown, seat), strip = target switch { DockEdge.Top => new Rect(all.Left, shown.Top, all.Width, 0), DockEdge.Left => new Rect(shown.Left, all.Top, 0, all.Height), _ => new Rect(shown.Right, all.Top, 0, all.Height) };
        Update(target, strip); var line = glow!; double scale = VisualTreeHelper.GetDpi(owner).DpiScaleX; bool top = target == DockEdge.Top;
        double near0 = (top ? shown.Left - all.Left : shown.Top - all.Top) / scale, near1 = (top ? seat.Left - all.Left : seat.Top - all.Top) / scale, far0 = (top ? all.Right - shown.Right : all.Bottom - shown.Bottom) / scale, far1 = (top ? all.Right - seat.Right : all.Bottom - seat.Bottom) / scale;
        MotionDriver.Current.Cancel(line, "dock-target"); line.Opacity = 1; Thickness rest = line.Margin;
        void Step(double value)
        {
            double t = Math.Clamp(value, 0, 1), near = near0 + (near1 - near0) * t, far = far0 + (far1 - far0) * t;
            line.Margin = top ? new Thickness(near, rest.Top, far, rest.Bottom) : new Thickness(rest.Left, near, rest.Right, far); line.Opacity = Math.Clamp((1 - t) / .25, 0, 1);
        }
        Step(0); MotionDriver.Current.Animate(line, "dock-run", 0, 1, MotionTokens.DockLengthIn, Step, () => { line.Margin = rest; if (edge == target) Hide(); });
    }

    internal void Hide()
    {
        if (glow is not null) MotionDriver.Current.Cancel(glow, "dock-target");
        if (glow is not null) glow.Opacity = 0;
        overlay?.Hide();
        edge = DockEdge.None;
    }

    internal void Close()
    {
        Hide();
        overlay?.Close(); overlay = null; glow = null;
    }

    private void FadeOut()
    {
        if (overlay is not { IsVisible: true } || glow is null) { edge = DockEdge.None; return; }
        edge = DockEdge.None;
        Fade(0, () => { if (edge == DockEdge.None) overlay?.Hide(); });
    }

    private void Fade(double target, Action? done = null)
    {
        if (glow is null) return;
        var border = glow;
        if (!MotionPolicy.Allows(MotionDomain.MicroInteraction))
        { MotionDriver.Current.Cancel(border, "dock-target"); border.Opacity = target; done?.Invoke(); return; }
        MotionDriver.Current.Animate(border, "dock-target", border.Opacity, target,
            target > 0 ? MotionTokens.Hover : MotionTokens.Overlay, value => border.Opacity = value, done);
    }

    private Window Ensure()
    {
        if (overlay is not null) return overlay;
        glow = new Border { Opacity = 0, IsHitTestVisible = false, SnapsToDevicePixels = true };
        overlay = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            Focusable = false, IsHitTestVisible = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000, Top = -32000, Width = 1, Height = 1, Title = "ClipShelf 贴边吸附预览", Content = glow
        };
        overlay.SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(overlay).Handle;
            // Click-through, never activated, not in Alt+Tab.
            long style = GetWindowLongPtr(handle, -20).ToInt64() | 0x20 | 0x08000000 | 0x80; // TRANSPARENT | NOACTIVATE | TOOLWINDOW
            SetWindowLongPtr(handle, -20, new IntPtr(style));
        };
        return overlay;
    }

    private void Paint(DockEdge target)
    {
        if (glow is null) return;
        if (Plain)
        {
            const double deep = DockFlight.BarDepth, gap = DockFlight.BarGap, spare = Depth - deep - gap;
            glow.SetResourceReference(Border.BackgroundProperty, "MutedBrush"); glow.CornerRadius = new CornerRadius(deep / 2);
            glow.Margin = target switch { DockEdge.Top => new Thickness(0, gap, 0, spare), DockEdge.Left => new Thickness(gap, 0, spare, 0), _ => new Thickness(spare, 0, gap, 0) };
            return;
        }
        Color accent = owner.TryFindResource("AccentBrush") is SolidColorBrush brush ? brush.Color : Color.FromRgb(0x28, 0x70, 0xDB);
        Point start = target switch { DockEdge.Left => new Point(0, 0.5), DockEdge.Right => new Point(1, 0.5), _ => new Point(0.5, 0) };
        Point end = target switch { DockEdge.Left => new Point(1, 0.5), DockEdge.Right => new Point(0, 0.5), _ => new Point(0.5, 1) };
        var brushGlow = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        brushGlow.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, accent.R, accent.G, accent.B), 0));
        brushGlow.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, accent.R, accent.G, accent.B), 0.2));
        brushGlow.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, accent.R, accent.G, accent.B), 0.4));
        brushGlow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1));
        brushGlow.Freeze();
        glow.Background = brushGlow;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rectangle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
}
