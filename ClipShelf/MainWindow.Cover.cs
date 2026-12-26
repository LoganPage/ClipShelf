using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace ClipShelf;

public partial class MainWindow
{
    /// <summary>Lets a test's own window count as another program's.</summary>
    internal Func<IntPtr, bool>? CoversForTest { get; set; }

    /// <summary>
    /// Whether this press on the panel only brings it to the front. It does when another program's window lies over some of it: who presses
    /// what still shows wants the panel first. With nothing over it the press does its work at once, in use or not.
    /// </summary>
    private bool OnlyBringsForward(IntPtr handle, long how)
    {
        const long Client = 1; long message = (how >> 16) & 0xffff;
        return RuntimeFeatureSwitches.PanelLayout && !IsActive && edgeDock?.IsDocked != true && (how & 0xffff) == Client && (message is 0x0201 or 0x0204 or 0x0207) && !OnWindowKey() && IsCovered(handle);
    }

    /// <summary>Settings, keep on top and close are about the window itself: they work at once, covered or not.</summary>
    private bool OnWindowKey()
    {
        Point at; if (PressedAtForTest is { } told) at = told; else if (GetCursorPos(out var pointer)) at = new Point(pointer.X, pointer.Y); else return false;
        foreach (var key in new FrameworkElement?[] { panelSettings, AlwaysOnTopButton, panelClose })
            if (key is { IsVisible: true, IsEnabled: true } && key.InputHitTest(key.PointFromScreen(at)) is not null && SettingsOverlay.Visibility != Visibility.Visible) return true;
        return false;
    }
    /// <summary>Where a test presses, in pixels on the screen.</summary>
    internal Point? PressedAtForTest { get; set; }
    [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Pixel point);

    private bool IsCovered(IntPtr handle)
    {
        var own = Seen(handle);
        for (IntPtr above = GetWindow(handle, 3); above != IntPtr.Zero; above = GetWindow(above, 3)) // GW_HWNDPREV
        {
            if (!(CoversForTest?.Invoke(above) ?? false) && (!IsReturnCandidate(above) || (GetWindowLongPtr(above, -20).ToInt64() & 0x20) != 0 /* the pointer goes through it */)) continue;
            var other = Seen(above);
            if (other.Left < own.Right && other.Right > own.Left && other.Top < own.Bottom && other.Bottom > own.Top) return true;
        }
        return false;
    }

    // Without the unseen edge by which a window is resized; two that only lie side by side do not cover each other.
    private static Frame Seen(IntPtr window) { if (FrameOf(window, 9, out var seen, Marshal.SizeOf<Frame>()) != 0 || seen.Right <= seen.Left) RectOf(window, out seen); return seen; }
    [StructLayout(LayoutKind.Sequential)] private struct Frame { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int FrameOf(IntPtr window, int attribute, out Frame value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RectOf(IntPtr window, out Frame value);
}
