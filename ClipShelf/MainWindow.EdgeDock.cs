using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

// Auto-hide edge dock ("挂边吸附"). The geometry and motion live in EdgeDockController; this file
// decides what holds the shelf open, persists the docked edge, gives the attach feedback, owns the
// "keep expanded" pin, and moves keyboard focus in and out with the slide.
public partial class MainWindow
{
    private EdgeDockController? edgeDock;
    internal EdgeDockController? EdgeDock => edgeDock;
    private Border? dockHint;
    private DockEdge dockHintEdge;
    private readonly DispatcherTimer dockHintHold = new() { Interval = TimeSpan.FromMilliseconds(520) };
    private IntPtr dockReturnFocus;
    private DockTargetOverlay? dockTarget;
    /// <summary>The on-screen-edge glow shown while a drag is in range of an edge.</summary>
    internal DockTargetOverlay DockTarget => dockTarget ??= new DockTargetOverlay(this);

    private void InitializeEdgeDock()
    {
        edgeDock = new EdgeDockController(this, () => Store.Settings.EdgeDockEnabled, EdgeDockHoldsOpen, () => IsActive);
        edgeDock.Pinned = () => Store.Settings.EdgeDockPinned; edgeDock.Changed += EdgeDockChanged;
        edgeDock.Style = () => RuntimeFeatureSwitches.PanelLayout ? Tuning.Dock : "Slide"; edgeDock.BarPlace = side => side == DockEdge.Top ? Tuning.BarTop : Tuning.BarSide; edgeDock.BarMoved += (side, place) => { Tuning = side == DockEdge.Top ? Tuning with { BarTop = place } : Tuning with { BarSide = place }; Tuning.Save(Store.DirectoryPath); }; edgeDock.DrawerOpening += FollowDrawer;
        // While dragging: glow on the screen edge (the window's own edge may be off screen or under
        // the Snap flyout). After the drop: the window is flush, so its own edge pulses.
        edgeDock.DragHintChanged += (edge, strip) => { if (!quitting) DockTarget.Update(edge, strip); };
        Closed += (_, _) => dockTarget?.Close();
        edgeDock.Docked += EdgeDocked;
        edgeDock.Undocked += () => { if (!quitting) ShowStatus("已取消贴边吸附"); };
        edgeDock.PointerRevealed += () => BringShelfForward();
        edgeDock.AutoCollapsing += ReturnFocusOnCollapse;
        edgeDock.Ticked += () => { IntPtr now = GetForegroundWindow(); if (now != IntPtr.Zero && now != new WindowInteropHelper(this).Handle) foregroundBefore = now; }; edgeDock.Declines = DeclinesFocus;
        dockHintHold.Tick += (_, _) => { dockHintHold.Stop(); SetDockHint(DockEdge.None, pulse: false); };
    }

    /// <summary>
    /// QQ-style: the pointer decides. Leaving the shelf collapses it, whatever has focus or is
    /// typed in search. Only something still open on top of it holds it: the pin, settings, a row
    /// menu, the preview, a dialog, or a mouse drag in progress. Keyboard focus is handled by the
    /// controller and only keeps a hotkey/tray-opened shelf out until the pointer has visited it.
    /// </summary>
    internal bool EdgeDockHoldsOpen()
    {
        if (quitting) return true;
        if (Store.Settings.EdgeDockPinned) return true;
        if (pointerDown || dragging) return true;
        if (SettingsOverlay.Visibility == Visibility.Visible) return true;
        if (historyContextMenu?.IsOpen == true || FolderFilterPopup?.IsOpen == true || preview?.IsVisible == true) return true;
        if (OwnedWindows.Cast<Window>().Any(owned => owned.IsVisible)) return true;
        IntPtr handle = new WindowInteropHelper(this).Handle;
        // A native modal dialog (folder picker, message box) disables the owner.
        return handle != IntPtr.Zero && !IsWindowEnabled(handle);
    }

    private void RestoreEdgeDock()
    {
        if (demo || edgeDock is null) return;
        DockEdge saved = EdgeDockPolicy.Parse(Store.Settings.DockedEdge);
        if (saved != DockEdge.None && !edgeDock.Restore(saved)) { Store.Settings.DockedEdge = null; Store.Settings.EdgeDockPinned = false; }
        ApplyTopmost();
        UpdateDockPinButton();
    }

    private void EdgeDockChanged()
    {
        if (edgeDock is not null && !edgeDock.IsDocked) Store.Settings.EdgeDockPinned = false;
        ApplyTopmost();
        UpdateDockPinButton();
        if (demo || edgeDock is null) return;
        Store.Settings.DockedEdge = EdgeDockPolicy.Name(edgeDock.Edge);
        if (edgeDock.ShownWindowOrigin() is Point origin)
        { Store.Settings.WindowLeft = origin.X; Store.Settings.WindowTop = origin.Y; }
        Store.SaveSettings();
    }

    /// <summary>
    /// A docked shelf is kept above other windows so its strip stays reachable. Pinned open, it is
    /// an ordinary window again unless "always on top" is on.
    /// </summary>
    private void ApplyTopmost() => Topmost = Store.Settings.AlwaysOnTop
        || edgeDock?.IsDocked == true && !Store.Settings.EdgeDockPinned;

    // ---- Pin: keep the docked shelf expanded ----

    private void DockPin_Click(object sender, RoutedEventArgs e) => SetDockPinned(!Store.Settings.EdgeDockPinned);

    internal void SetDockPinned(bool pinned)
    {
        if (edgeDock?.IsDocked != true) pinned = false;
        Store.Settings.EdgeDockPinned = pinned;
        if (pinned) edgeDock?.Reveal();
        Store.SaveSettings();
        ApplyTopmost();
        UpdateDockPinButton();
        ShowStatus(pinned ? "已固定在边缘，不会自动收起" : "已取消固定，鼠标移开后自动收起");
    }

    private void UpdateDockPinButton()
    {
        if (DockPinButton is null) return;
        bool docked = edgeDock?.IsDocked == true;
        bool pinned = docked && Store.Settings.EdgeDockPinned;
        if (!RuntimeFeatureSwitches.PanelLayout) DockPinButton.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        DockPinButton.Tag = pinned ? "Selected" : null;
        if (!RuntimeFeatureSwitches.PanelLayout) DockPinButton.Content = pinned ? "" : ""; // Lock / Unlock
        if (RuntimeFeatureSwitches.PanelLayout) { ShowPanelLock(docked, pinned); ShowPanelSwitch(DockPinButton, pinned); }
        DockPinButton.ToolTip = pinned ? "取消固定（鼠标移开后自动收起）" : "固定在边缘（不自动收起）";
        AutomationProperties.SetName(DockPinButton, pinned ? "固定在边缘，已开启" : "固定在边缘，已关闭");
    }

    // ---- Attach feedback ----

    private void EdgeDocked(DockEdge edge)
    {
        if (RuntimeFeatureSwitches.PanelLayout && edgeDock is { } dock) DockTarget.Catch(edge, dock.ShownFrame, dock.SeatNow()); else SetDockHint(edge, pulse: true);
        string side = edge switch { DockEdge.Top => "上", DockEdge.Left => "左", _ => "右" };
        ShowStatus(Store.Settings.EdgeDockPinned
            ? $"已吸附到{side}边缘 · 已固定展开"
            : $"已吸附到{side}边缘 · 鼠标移开后自动收起");
    }

    /// <summary>The drawer's records follow it one after another.</summary>
    private void FollowDrawer()
    {
        if (!MotionPolicy.Allows(MotionDomain.Overlay) || edgeDock is null) return;
        double from = edgeDock.Edge == DockEdge.Right ? 40 : -40; int place = 0; bool top = edgeDock.Edge == DockEdge.Top;
        for (int index = 0; index < HistoryList.Items.Count && place < 14; index++)
        {
            if (HistoryList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem { IsVisible: true } row) continue;
            // A row busy with a motion of its own is left to it.
            if (MotionDriver.Current.HasChannels(row) && !MotionDriver.Current.HasChannel(row, "drawer")) continue;
            var before = row.ReadLocalValue(RenderTransformProperty); if (MotionDriver.Current.HasChannel(row, "drawer")) before = DependencyProperty.UnsetValue;
            var shift = new TranslateTransform(); row.RenderTransform = shift; double start = from * (1 + place++ * .35);
            void At(double value) { if (top) shift.Y = value; else shift.X = value; }
            At(start);
            MotionDriver.Current.Animate(row, "drawer", start, 0, MotionTokens.DrawerRow, At, () => { if (ReferenceEquals(row.RenderTransform, shift)) { if (before == DependencyProperty.UnsetValue) row.ClearValue(RenderTransformProperty); else row.SetValue(RenderTransformProperty, before); } });
        }
    }

    internal double DockHintOpacity => dockHint?.Opacity ?? 0;
    internal DockEdge DockHintEdge => dockHint is { Opacity: > 0.01 } ? dockHintEdge : DockEdge.None;

    /// <summary>
    /// An accent glow along the window edge that faces the screen edge. While dragging in range it
    /// says "drop here to dock"; on docking it brightens, holds briefly and fades.
    /// </summary>
    private void SetDockHint(DockEdge edge, bool pulse)
    {
        if (edge == DockEdge.None && pulse) return;
        var hint = EnsureDockHint();
        if (hint is null) return;
        if (edge != DockEdge.None)
        {
            dockHintHold.Stop();
            if (edge != dockHintEdge || hint.Opacity < 0.01) PlaceDockHint(hint, edge);
            if (pulse) dockHintHold.Start();
        }
        else if (dockHintHold.IsEnabled) return; // a dock pulse is holding; it fades on its own
        double target = edge == DockEdge.None ? 0 : 1;
        if (!IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.MicroInteraction))
        { MotionDriver.Current.Cancel(hint, "dock-hint"); hint.Opacity = target; return; }
        MotionDriver.Current.Animate(hint, "dock-hint", hint.Opacity, target,
            target > 0 ? MotionTokens.Hover : MotionTokens.Overlay, value => hint.Opacity = value);
    }

    private Border? EnsureDockHint()
    {
        if (dockHint is not null) return dockHint;
        if (WindowFrame.Child is not Grid host) return null;
        dockHint = new SmoothBorder { IsHitTestVisible = false, Opacity = 0, SnapsToDevicePixels = true };
        Grid.SetRowSpan(dockHint, Math.Max(1, host.RowDefinitions.Count));
        Panel.SetZIndex(dockHint, 60);
        AutomationProperties.SetName(dockHint, "贴边吸附提示");
        host.Children.Add(dockHint);
        return dockHint;
    }

    private void PlaceDockHint(Border hint, DockEdge edge)
    {
        dockHintEdge = edge;
        const double depth = 14;
        Color accent = TryFindResource("AccentBrush") is SolidColorBrush brush ? brush.Color : Color.FromRgb(0x28, 0x70, 0xDB);
        Point start = edge switch { DockEdge.Left => new Point(0, 0.5), DockEdge.Right => new Point(1, 0.5), _ => new Point(0.5, 0) };
        Point end = edge switch { DockEdge.Left => new Point(1, 0.5), DockEdge.Right => new Point(0, 0.5), _ => new Point(0.5, 1) };
        var glow = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, accent.R, accent.G, accent.B), 0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, accent.R, accent.G, accent.B), 0.16));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, accent.R, accent.G, accent.B), 0.34));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, accent.R, accent.G, accent.B), 1));
        glow.Freeze();
        hint.Background = glow;
        bool vertical = edge is DockEdge.Left or DockEdge.Right;
        hint.Width = vertical ? depth : double.NaN;
        hint.Height = vertical ? double.NaN : depth;
        hint.HorizontalAlignment = edge switch { DockEdge.Left => HorizontalAlignment.Left, DockEdge.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Stretch };
        hint.VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Top;
    }

    // ---- Keyboard focus follows the slide ----

    /// <summary>
    /// The pointer opened the shelf: make it the active window with keyboard focus so typing and
    /// shortcuts work at once. Remembers the window that had focus, to hand it back on collapse.
    /// </summary>
    internal bool BringShelfForward()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || quitting) return false;
        RememberReturnFocus(handle);
        bool foreground = ForceForeground(handle);
        Activate();
        if (!IsKeyboardFocusWithin) RestoreHistoryFocus(scrollIntoView: false);
        return foreground;
    }

    private void RememberReturnFocus(IntPtr handle)
    {
        IntPtr current = GetForegroundWindow();
        dockReturnFocus = current != handle && IsReturnCandidate(current) ? current : IntPtr.Zero;
    }

    /// <summary>The shelf is sliding out: keystrokes must not keep going to a window that is off screen.</summary>
    private void ReturnFocusOnCollapse()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || GetForegroundWindow() != handle) { dockReturnFocus = IntPtr.Zero; return; }
        IntPtr target = IsReturnCandidate(dockReturnFocus) ? dockReturnFocus : NextWindowBelow(handle);
        if (target == IntPtr.Zero) target = GetShellWindow();
        dockReturnFocus = IntPtr.Zero;
        if (target != IntPtr.Zero && target != handle) SetForegroundWindow(target);
    }

    private IntPtr foregroundBefore;
    internal Func<IntPtr, bool> AnotherShelf { get; set; } = IsAnotherShelf;
    /// <summary>
    /// Another copy of ClipShelf on the edge (the test build beside the official one) hands its focus on as it slides in, and
    /// an older one may hand it to this shelf. Taken for a wish to open, the two would call each other out for ever.
    /// </summary>
    private bool DeclinesFocus()
    {
        // Alt+Tab and a click are a wish.
        if (!AnotherShelf(foregroundBefore) || new[] { 0x12, 0x01, 0x02 }.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0)) return false;
        IntPtr target = NextWindowBelow(new WindowInteropHelper(this).Handle, AnotherShelf); if (target == IntPtr.Zero) target = GetShellWindow();
        if (target != IntPtr.Zero) SetForegroundWindow(target);
        return true;
    }

    private static bool IsAnotherShelf(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        GetWindowThreadProcessId(window, out uint process); if (process == 0 || process == (uint)Environment.ProcessId) return false;
        try { using var other = Process.GetProcessById((int)process); using var mine = Process.GetCurrentProcess(); return other.ProcessName == mine.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Tool windows are no place to type, and a window that must not be activated is another shelf put away at the edge.</summary>
    internal static bool TakesFocus(IntPtr window) => (GetWindowLongPtr(window, -20).ToInt64() & (0x80 | 0x08000000)) == 0;

    /// <summary>
    /// Windows grants foreground only to the process that received the last input. A hover is not
    /// input to us, so join the current foreground thread's input state for the switch.
    /// </summary>
    private static bool ForceForeground(IntPtr handle)
    {
        if (GetForegroundWindow() == handle) return true;
        if (SetForegroundWindow(handle) && GetForegroundWindow() == handle) return true;
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        uint thread = GetCurrentThreadId();
        if (foregroundThread != 0 && foregroundThread != thread && AttachThreadInput(thread, foregroundThread, true))
        {
            try { BringWindowToTop(handle); SetForegroundWindow(handle); }
            finally { AttachThreadInput(thread, foregroundThread, false); }
        }
        return GetForegroundWindow() == handle;
    }

    private static bool IsReturnCandidate(IntPtr candidate)
    {
        if (candidate == IntPtr.Zero || !IsWindow(candidate) || !IsWindowVisible(candidate) || IsIconic(candidate)) return false;
        GetWindowThreadProcessId(candidate, out uint process);
        if (process == (uint)Environment.ProcessId) return false;
        if (!TakesFocus(candidate)) return false;
        if (DwmGetWindowAttribute(candidate, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        var name = new StringBuilder(64);
        GetClassName(candidate, name, name.Capacity);
        return name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland");
    }

    /// <summary>The next ordinary window under the shelf in z-order, as Windows picks on minimize.</summary>
    private static IntPtr NextWindowBelow(IntPtr handle, Func<IntPtr, bool>? except = null)
    {
        for (IntPtr next = GetWindow(handle, 2); next != IntPtr.Zero; next = GetWindow(next, 2)) // GW_HWNDNEXT
            if (IsReturnCandidate(next) && GetWindow(next, 4) == IntPtr.Zero && except?.Invoke(next) != true) return next;    // unowned
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
