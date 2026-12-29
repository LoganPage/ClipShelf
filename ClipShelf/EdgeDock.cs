using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ClipShelf;

internal enum DockEdge { None, Top, Left, Right }

/// <summary>One display in physical pixels: its full bounds and the part the taskbar leaves free.</summary>
internal readonly record struct DockMonitor(Rect Bounds, Rect WorkArea);

/// <summary>
/// Pure geometry for the auto-hide edge dock. Everything is in physical pixels and uses the
/// window's visible frame (DWM extended frame bounds), so "flush" means the drawn edge touches
/// the work area edge on any DPI.
/// </summary>
internal static class EdgeDockPolicy
{
    /// <summary>How close (DIP) a dropped window must be to an edge to dock there.</summary>
    internal const double SnapDistance = 12;
    /// <summary>How much of a hidden window (DIP) stays on screen as the hover strip.</summary>
    internal const double StripThickness = 4;

    internal static DockEdge Parse(string? value) => value switch
    {
        nameof(DockEdge.Top) => DockEdge.Top,
        nameof(DockEdge.Left) => DockEdge.Left,
        nameof(DockEdge.Right) => DockEdge.Right,
        _ => DockEdge.None
    };

    internal static string? Name(DockEdge edge) => edge == DockEdge.None ? null : edge.ToString();

    /// <summary>The display that holds most of the frame, or the nearest one when it is on none.</summary>
    internal static DockMonitor? PickMonitor(Rect frame, IReadOnlyList<DockMonitor> monitors)
    {
        if (monitors.Count == 0) return null;
        DockMonitor? best = null; double bestArea = 0;
        foreach (var monitor in monitors)
        {
            var overlap = Rect.Intersect(frame, monitor.Bounds);
            double area = overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            if (area > bestArea) { bestArea = area; best = monitor; }
        }
        if (best is not null) return best;
        var center = new Point(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
        return monitors.OrderBy(monitor => Distance(center, monitor.Bounds)).First();
    }

    /// <summary>
    /// An edge can hold a hidden window only when it is the outside of the desktop there:
    /// no taskbar on it (the window would hide behind the taskbar) and no other display beyond
    /// it (the hidden part would appear on that display).
    /// </summary>
    internal static bool IsDockable(DockEdge edge, DockMonitor monitor, IReadOnlyList<DockMonitor> monitors)
    {
        Rect bounds = monitor.Bounds, work = monitor.WorkArea;
        if (edge == DockEdge.None || bounds.IsEmpty || work.IsEmpty) return false;
        const double tolerance = 1;
        bool clear = edge switch
        {
            DockEdge.Top => Math.Abs(work.Top - bounds.Top) <= tolerance,
            DockEdge.Left => Math.Abs(work.Left - bounds.Left) <= tolerance,
            DockEdge.Right => Math.Abs(work.Right - bounds.Right) <= tolerance,
            _ => false
        };
        if (!clear) return false;
        foreach (var other in monitors)
        {
            Rect o = other.Bounds;
            if (o == bounds || o.IsEmpty) continue;
            bool beyond = edge switch
            {
                DockEdge.Top => o.Bottom <= bounds.Top + tolerance && o.Bottom >= bounds.Top - tolerance
                    && o.Right > bounds.Left && o.Left < bounds.Right,
                DockEdge.Left => o.Right <= bounds.Left + tolerance && o.Right >= bounds.Left - tolerance
                    && o.Bottom > bounds.Top && o.Top < bounds.Bottom,
                DockEdge.Right => o.Left >= bounds.Right - tolerance && o.Left <= bounds.Right + tolerance
                    && o.Bottom > bounds.Top && o.Top < bounds.Bottom,
                _ => false
            };
            if (beyond) return false;
        }
        return true;
    }

    /// <summary>The dockable edge a dropped frame touches (or overshoots), nearest first; top wins a tie.</summary>
    internal static DockEdge Detect(Rect frame, DockMonitor monitor, IReadOnlyList<DockMonitor> monitors, double snapPixels)
    {
        DockEdge best = DockEdge.None; double bestGap = double.MaxValue;
        foreach (var edge in new[] { DockEdge.Top, DockEdge.Left, DockEdge.Right })
        {
            if (!Touches(edge, frame, monitor, monitors, snapPixels)) continue;
            double distance = Math.Max(0, Gap(edge, frame, monitor.WorkArea));
            if (distance < bestGap) { best = edge; bestGap = distance; }
        }
        return best;
    }

    /// <summary>Whether the frame touches or overshoots a dockable <paramref name="edge"/> of this display.</summary>
    internal static bool Touches(DockEdge edge, Rect frame, DockMonitor monitor, IReadOnlyList<DockMonitor> monitors, double snapPixels)
    {
        if (edge == DockEdge.None || frame.IsEmpty) return false;
        Rect work = monitor.WorkArea;
        // Only a frame that lies on this display along the edge can dock to it.
        bool along = edge == DockEdge.Top
            ? frame.Right > work.Left && frame.Left < work.Right
            : frame.Bottom > work.Top && frame.Top < work.Bottom;
        return along && Gap(edge, frame, work) <= snapPixels && IsDockable(edge, monitor, monitors);
    }

    private static double Gap(DockEdge edge, Rect frame, Rect work) => edge switch
    {
        DockEdge.Top => frame.Top - work.Top,
        DockEdge.Left => frame.Left - work.Left,
        DockEdge.Right => work.Right - frame.Right,
        _ => double.MaxValue
    };

    /// <summary>The expanded frame: flush against the edge and kept inside the work area along it.</summary>
    internal static Rect Shown(DockEdge edge, Rect frame, Rect work)
    {
        double x = ClampStart(frame.Left, frame.Width, work.Left, work.Right);
        double y = ClampStart(frame.Top, frame.Height, work.Top, work.Bottom);
        switch (edge)
        {
            case DockEdge.Top: y = work.Top; break;
            case DockEdge.Left: x = work.Left; break;
            case DockEdge.Right: x = work.Right - frame.Width; break;
            default: return frame;
        }
        return new Rect(x, y, frame.Width, frame.Height);
    }

    /// <summary>The collapsed frame: slid past the edge until only the strip remains on screen.</summary>
    internal static Rect Hidden(DockEdge edge, Rect shown, Rect work, double stripPixels)
    {
        double strip = Math.Max(1, Math.Round(stripPixels));
        return edge switch
        {
            DockEdge.Top => new Rect(shown.Left, work.Top - shown.Height + strip, shown.Width, shown.Height),
            DockEdge.Left => new Rect(work.Left - shown.Width + strip, shown.Top, shown.Width, shown.Height),
            DockEdge.Right => new Rect(work.Right - strip, shown.Top, shown.Width, shown.Height),
            _ => shown
        };
    }

    private static double ClampStart(double start, double length, double min, double max)
        => length >= max - min ? min : Math.Clamp(start, min, max - length);

    private static double Distance(Point point, Rect rect)
    {
        double dx = Math.Max(Math.Max(rect.Left - point.X, 0), point.X - rect.Right);
        double dy = Math.Max(Math.Max(rect.Top - point.Y, 0), point.Y - rect.Bottom);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

/// <summary>
/// Auto-hide edge dock for a top-level window ("挂边吸附"): a window dropped against the top,
/// left or right edge of its display snaps flush; while the pointer is away and nothing holds it
/// open it slides off screen, leaving a thin strip; hovering the strip slides it back.
/// The window is moved natively, so size, acrylic and DWM framing are untouched.
/// </summary>
internal sealed class EdgeDockController : IDisposable
{
    private const int WmMoving = 0x0216, WmSizing = 0x0214, WmEnterSizeMove = 0x0231, WmExitSizeMove = 0x0232,
        WmNcHitTest = 0x0084, WmDisplayChange = 0x007E, WmMouseActivate = 0x0021, HtClient = 1, MaActivate = 1,
        GwlExStyle = -20, VkLButton = 0x01, VkRButton = 0x02;
    private const long WsExAppWindow = 0x00040000L, WsExNoActivate = 0x08000000L;
    internal static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(90);
    internal static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(400);
    /// <summary>The bar is a small aim and answers sooner both ways.</summary>
    internal static readonly TimeSpan QuickReveal = TimeSpan.FromMilliseconds(40), QuickHide = TimeSpan.FromMilliseconds(180);

    private readonly Window window;
    private readonly Func<bool> enabled;
    private readonly Func<bool> holdOpen;
    private readonly DispatcherTimer timer;
    private HwndSource? source;
    private IntPtr handle;
    private readonly Func<bool> focusHold;
    private bool moving, sized, disposed, pointerVisited, noActivateApplied, addedAppWindow;
    private DateTime? pointerAwaySince, pointerOverSince;
    private double presentedX, presentedY;
    private readonly VsyncWindowSlide slide;

    /// <summary>Raised after the docked edge or its expanded position changes; persist it here.</summary>
    internal event Action? Changed;
    /// <summary>
    /// While a drag is in range of a dockable edge: that edge and the strip of the screen edge the
    /// window would cover (physical pixels, zero thickness); None and Rect.Empty when out of range or ended.
    /// </summary>
    internal event Action<DockEdge, Rect>? DragHintChanged;
    internal Rect DragHintStrip { get; private set; } = Rect.Empty;
    /// <summary>A drag was dropped against an edge and the window docked there.</summary>
    internal event Action<DockEdge>? Docked;
    /// <summary>The window stopped being docked (dragged away, setting off, display change).</summary>
    internal event Action? Undocked;
    /// <summary>The pointer dwelt on the strip and the window slid in; the owner activates it.</summary>
    internal event Action? PointerRevealed;
    /// <summary>The pointer left and the window is about to slide out of view.</summary>
    internal event Action? AutoCollapsing;
    internal DockEdge DragHint { get; private set; }
    internal DockEdge Edge { get; private set; }
    internal bool IsDocked => Edge != DockEdge.None;
    /// <summary>True while collapsed or sliding toward the collapsed position.</summary>
    internal bool IsHidden { get; private set; }
    internal bool IsAnimating => slide.IsRunning || flight?.Running == true;
    /// <summary>"Slide", "Grow" (with or without glow) or "Drawer"; anything but the slide is a look on trial.</summary>
    internal Func<string> Style { get; set; } = () => "Slide";
    /// <summary>The remembered middle of the bar along an edge of the work area, 0 to 1; none until it was dragged.</summary>
    internal Func<DockEdge, double?> BarPlace { get; set; } = _ => null;
    /// <summary>The bar was let go somewhere else on this edge.</summary>
    internal event Action<DockEdge, double>? BarMoved;
    private BarHandle? barHandle;
    internal bool HandleShown => barHandle?.IsShown == true;
    private bool fromBar;
    /// <summary>Tests answer for the mouse button.</summary>
    internal Func<bool>? PressedOverride { get; set; }
    private DispatcherTimer? hand;
    private double handFrom, handOffset;
    private bool handMoved, handLeft = true;
    internal bool BarHeld => hand is not null;
    internal event Action? DrawerOpening;
    private DockFlight? flight;
    internal DockFlight? Flight => flight;
    private DispatcherTimer? windUp;
    private bool Grows => Style().StartsWith("Grow", StringComparison.Ordinal);

    /// <summary>A look chosen on the board while the shelf is away takes effect from its place in view.</summary>
    internal void StyleChanged()
    {
        if (flight is { Away: true } != Grows && IsDocked && IsHidden) Reveal(animate: false);
    }
    /// <summary>Visible frame of the expanded window, physical pixels.</summary>
    internal Rect ShownFrame { get; private set; } = Rect.Empty;

    // Test seams. Production reads the real cursor, displays and motion preference.
    internal Func<Point>? CursorOverride { get; set; }
    internal Func<IReadOnlyList<DockMonitor>>? MonitorsOverride { get; set; }
    internal bool? AnimateOverride { get; set; }
    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    /// <summary>Tests and probes turn the 50 ms pointer timer off to drive <see cref="Tick"/> themselves.</summary>
    internal bool AutoTick { get; set; } = true;

    /// <param name="holdOpen">Work in progress that always keeps the window expanded (menus, settings, search…).</param>
    /// <param name="focusHold">
    /// Keyboard focus. It keeps a window opened by keyboard (hotkey, tray, Alt+Tab) expanded only until
    /// the pointer has been over it; after that, as in QQ, the pointer leaving collapses it even when focused.
    /// </param>
    internal EdgeDockController(Window window, Func<bool> enabled, Func<bool> holdOpen, Func<bool>? focusHold = null)
    {
        this.window = window; this.enabled = enabled; this.holdOpen = holdOpen; this.focusHold = focusHold ?? (() => false);
        timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => { if (AutoTick) Tick(); };
        slide = new VsyncWindowSlide(window.Dispatcher, (x, y) => { presentedX = x; presentedY = y; Commit(); });
        window.SourceInitialized += (_, _) => Attach();
        window.IsVisibleChanged += (_, _) => { UpdateTimer(); flight?.SetVisible(window.IsVisible); };
        window.StateChanged += (_, _) => StateChanged();
        window.Activated += (_, _) => { if (IsDocked && IsHidden && Declines?.Invoke() != true) Reveal(); };
        window.Closed += (_, _) => Dispose();
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Attach();
    }

    private void Attach()
    {
        if (source is not null || disposed) return;
        handle = new WindowInteropHelper(window).Handle;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(MessageHook);
    }

    internal IReadOnlyList<DockMonitor> Monitors() => MonitorsOverride?.Invoke() ?? Forms.Screen.AllScreens
        .Select(screen => new DockMonitor(ToRect(screen.Bounds), ToRect(screen.WorkingArea))).ToArray();

    private static Rect ToRect(System.Drawing.Rectangle r) => new(r.Left, r.Top, r.Width, r.Height);

    private double Scale => window.IsLoaded || PresentationSource.FromVisual(window) is not null
        ? VisualTreeHelper.GetDpi(window).DpiScaleX : 1;

    private bool Animate => AnimateOverride ?? MotionPolicy.Allows(MotionDomain.Overlay);

    /// <summary>Docks to <paramref name="edge"/> if that edge of the window's display can hold it. Used on startup.</summary>
    internal bool Restore(DockEdge edge)
    {
        if (edge == DockEdge.None || !enabled() || !TryGetFrame(out Rect frame)) return false;
        var monitors = Monitors();
        if (EdgeDockPolicy.PickMonitor(frame, monitors) is not { } monitor || !EdgeDockPolicy.IsDockable(edge, monitor, monitors)) return false;
        Edge = edge; IsHidden = false;
        SetCollapsedActivationGuard(false);
        ShownFrame = EdgeDockPolicy.Shown(edge, frame, monitor.WorkArea);
        MoveFrame(ShownFrame, animate: false);
        UpdateTimer();
        return true;
    }

    /// <summary>Re-evaluates the current position, as after a drag ends. Returns the resulting edge.</summary>
    internal DockEdge EvaluateDrop(bool resized = false)
    {
        if (!enabled() || window.WindowState != WindowState.Normal || IsArranged() || !TryGetFrame(out Rect frame))
        { Undock(); return DockEdge.None; }
        var monitors = Monitors();
        if (EdgeDockPolicy.PickMonitor(frame, monitors) is not { } monitor) { Undock(); return DockEdge.None; }
        double snap = EdgeDockPolicy.SnapDistance * Scale;
        // A resize keeps an existing dock that still touches its edge but never starts one.
        DockEdge edge = resized
            ? (EdgeDockPolicy.Touches(Edge, frame, monitor, monitors, snap) ? Edge : DockEdge.None)
            : EdgeDockPolicy.Detect(frame, monitor, monitors, snap);
        if (edge == DockEdge.None) { Undock(); return DockEdge.None; }
        Edge = edge; IsHidden = false;
        SetCollapsedActivationGuard(false);
        pointerAwaySince = pointerOverSince = null;
        // Docked by a mouse drag: the pointer is already on the window, so leaving it collapses.
        pointerVisited = true;
        ShownFrame = EdgeDockPolicy.Shown(edge, frame, monitor.WorkArea);
        MoveFrame(ShownFrame, Animate);
        UpdateTimer();
        if (Grows) window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { if (!disposed && Grows && IsDocked && window.IsVisible) (flight ??= new DockFlight(window, Grab)).Warm(); });
        Changed?.Invoke();
        if (!resized) Docked?.Invoke(edge);
        return edge;
    }

    /// <summary>Leaves the dock. The window stays where it is (expanded) and becomes a normal window.</summary>
    internal void Undock()
    {
        if (!IsDocked) return;
        SetCollapsedActivationGuard(false);
        if (IsHidden && !ShownFrame.IsEmpty) MoveFrame(ShownFrame, animate: false);
        else CancelMotion();
        Edge = DockEdge.None; IsHidden = false; ShownFrame = Rect.Empty;
        UpdateTimer();
        Changed?.Invoke();
        Undocked?.Invoke();
    }

    /// <summary>Slides a collapsed window back in.</summary>
    internal void Reveal(bool animate = true)
    {
        if (!IsDocked || ShownFrame.IsEmpty) return;
        SetCollapsedActivationGuard(false); putIn = false;
        pointerAwaySince = null;
        if (IsHidden) Wake();
        // Opened again: focus holds it until the pointer has been over it once more.
        pointerVisited = false;
        // A window hidden to the tray mid-slide keeps its partial position; settle it too.
        if (!IsHidden && !IsAnimating && TryGetFrame(out Rect frame)
            && Math.Abs(frame.Left - ShownFrame.Left) < 1 && Math.Abs(frame.Top - ShownFrame.Top) < 1) return;
        IsHidden = false;
        MoveFrame(ShownFrame, animate && Animate);
    }

    /// <summary>Native window origin (GetWindowRect) of the expanded position, for persistence.</summary>
    internal Point? ShownWindowOrigin()
    {
        if (!IsDocked || ShownFrame.IsEmpty || handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect r)) return null;
        Thickness inset = FrameInset(r);
        return new Point(Math.Round(ShownFrame.Left - inset.Left), Math.Round(ShownFrame.Top - inset.Top));
    }

    /// <summary>Slides the window out until only the strip remains.</summary>
    internal void Collapse(bool animate = true)
    {
        if (!IsDocked || IsHidden || ShownFrame.IsEmpty || moving) return;
        var monitors = Monitors();
        if (EdgeDockPolicy.PickMonitor(ShownFrame, monitors) is not { } monitor) return;
        IsHidden = true; pointerOverSince = null; fromBar = false; barHandle?.Hide();
        // Keep Windows' Z-order focus fallback from activating a collapsed topmost shelf when
        // another desktop window closes, minimizes, or a tray menu/app opens or quits.
        SetCollapsedActivationGuard(true);
        MoveFrame(EdgeDockPolicy.Hidden(Edge, ShownFrame, monitor.WorkArea, EdgeDockPolicy.StripThickness * Scale), animate && Animate);
    }

    /// <summary>A shelf pinned open is an ordinary window, and is minimised like one.</summary>
    internal Func<bool> Pinned { get; set; } = () => false;
    private bool putIn, waking;

    /// <summary>The taskbar asks the window in use to minimise. A docked shelf has its own way out of sight: it draws back to the edge.</summary>
    /// <returns>False when it is to be minimised after all.</returns>
    internal bool PutIn()
    {
        if (!IsDocked || ShownFrame.IsEmpty || moving || Pinned() || !window.IsVisible || window.WindowState != WindowState.Normal) return false;
        if (IsHidden) { if (!IsAnimating) Reveal(); return true; } // On its way in already; or in, and called.
        pointerAwaySince = null; AutoCollapsing?.Invoke(); Collapse();
        putIn = IsHidden; return true; // Meant so: open settings do not call it out again.
    }

    /// <summary>A minimised window comes back where it was, out of sight, before it is shown.</summary>
    private void Wake()
    {
        if (window.WindowState != WindowState.Minimized) return;
        waking = true; try { window.WindowState = WindowState.Normal; } finally { waking = false; }
    }

    /// <summary>Asked when a collapsed shelf becomes the active window: true when nobody meant it, and the shelf stays in.</summary>
    internal Func<bool>? Declines { get; set; }
    internal event Action? Ticked;
    /// <summary>One pointer/hold check; the timer calls this every 50 ms while docked.</summary>
    internal void Tick() { Look(); RefreshHandle(); Ticked?.Invoke(); }

    private void Look()
    {
        // Put down with every other window (Win+D), the shelf still has its bar on the screen, and that has to open it.
        bool barAlone = IsHidden && flight is { Away: true } && window.WindowState == WindowState.Minimized;
        if (!IsDocked || moving || BarHeld || !window.IsVisible || window.WindowState != WindowState.Normal && !barAlone) return;
        DateTime now = Clock();
        bool over = PointerOverWindow();
        // Just let go of, the bar lies under the pointer; it opens only when that has left and comes again.
        if (IsHidden && !handLeft) { if (over) over = false; else handLeft = true; }
        if (IsHidden)
        {
            if (over && CursorOverride is null && ((GetAsyncKeyState(VkLButton) & 0x8000) != 0 || (GetAsyncKeyState(VkRButton) & 0x8000) != 0))
                over = false;
            // A short dwell keeps a pointer that only crosses the screen edge from opening the shelf.
            bool held = holdOpen() && !putIn;
            if (!over && !held) { if (pointerOverSince is not null) flight?.Swell(false); pointerOverSince = null; return; }
            if (pointerOverSince is null) flight?.Swell(true);
            pointerOverSince ??= now;
            if (held) Reveal();
            else if (now - pointerOverSince >= (Grows ? QuickReveal : RevealDelay))
            {
                Reveal();
                // The pointer opened it, so its leaving closes it, even when it is gone before the shelf has grown under it.
                if (Grows) pointerVisited = fromBar = true;
                PointerRevealed?.Invoke();
            }
            return;
        }
        if (Grows && !over && CursorNow() is { } cursor && SeatNow() is { IsEmpty: false } seat)
        {
            // Opened by a bar that stands apart, the shelf waits while the pointer is on the bar or on its way over.
            Rect strip = seat; strip.Inflate(3 * Scale, 3 * Scale);
            over = !ShownFrame.Contains(seat) && strip.Contains(cursor) || fromBar && Rect.Union(strip, ShownFrame).Contains(cursor);
            if (!over) fromBar = false;
        }
        else if (over) fromBar = false;
        if (over) pointerVisited = true;
        if (over || holdOpen() || (!pointerVisited && focusHold())) { pointerAwaySince = null; return; }
        pointerAwaySince ??= now;
        if (now - pointerAwaySince >= (Grows ? QuickHide : HideDelay)) { pointerAwaySince = null; AutoCollapsing?.Invoke(); Collapse(); }
    }

    private Point? CursorNow() => CursorOverride is not null ? CursorOverride() : GetCursorPos(out NativePoint p) ? new Point(p.X, p.Y) : null;

    private bool PointerOverWindow()
    {
        Point cursor;
        if (CursorOverride is not null) cursor = CursorOverride();
        else if (GetCursorPos(out NativePoint p)) cursor = new Point(p.X, p.Y);
        else return false;
        // While the picture stands for the window, the window itself is elsewhere.
        if (!IsHidden && flight is { Away: true }) return ShownFrame.Contains(cursor);
        if (IsHidden && flight is { Running: true } leaving && leaving.Now.Contains(cursor)) return true;
        if (IsHidden && flight is { Away: true })
            return EdgeStrip() is { IsEmpty: false } strip && cursor.X >= strip.Left && cursor.X < strip.Right && cursor.Y >= strip.Top && cursor.Y < strip.Bottom;
        if (IsHidden && TryGetFrame(out Rect frame))
            return cursor.X >= frame.Left && cursor.X < frame.Right && cursor.Y >= frame.Top && cursor.Y < frame.Bottom;
        if (!GetWindowRect(handle, out NativeRect r)) return false;
        return cursor.X >= r.Left && cursor.X < r.Right && cursor.Y >= r.Top && cursor.Y < r.Bottom;
    }

    private void SetCollapsedActivationGuard(bool active)
    {
        if (handle == IntPtr.Zero) handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || active == noActivateApplied) return;
        long ex = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        long next;
        if (active)
        {
            next = ex | WsExNoActivate;
            // Preserve the taskbar button without flickering while WS_EX_NOACTIVATE is active.
            if (window.ShowInTaskbar && (ex & WsExAppWindow) == 0) { next |= WsExAppWindow; addedAppWindow = true; }
            noActivateApplied = true;
        }
        else
        {
            next = ex & ~WsExNoActivate;
            if (addedAppWindow) { next &= ~WsExAppWindow; addedAppWindow = false; }
            noActivateApplied = false;
        }
        if (next != ex)
            SetWindowLongPtr(handle, GwlExStyle, new IntPtr(next));
    }

    private IntPtr MessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmEnterSizeMove:
                moving = true; sized = false; pointerAwaySince = null; barHandle?.Hide();
                if (IsDocked) { SetCollapsedActivationGuard(false); CancelMotion(); IsHidden = false; }
                break;
            case WmSizing: sized = true; SetDragHint(DockEdge.None); break;
            case WmMoving when moving && !sized && lParam != IntPtr.Zero:
                if (enabled()) SetDragHint(HintFor(Marshal.PtrToStructure<NativeRect>(lParam)));
                else SetDragHint(DockEdge.None);
                break;
            case WmExitSizeMove:
                if (!moving) break;
                moving = false;
                SetDragHint(DockEdge.None);
                bool resized = sized;
                // Windows applies Snap/maximize arrangement as the loop ends; judge the settled result.
                window.Dispatcher.BeginInvoke(() => { if (!disposed && (enabled() || IsDocked)) EvaluateDrop(resized); }, DispatcherPriority.Background);
                break;
            case WmMouseActivate when IsDocked && IsHidden:
                // Directly clicking the collapsed hover strip reveals and activates the shelf immediately.
                Reveal();
                PointerRevealed?.Invoke();
                handled = true;
                return new IntPtr(MaActivate);
            case WmNcHitTest when !IsHidden && OnBarOfOpenShelf(new Point((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF))):
                handled = true; return new IntPtr(Edge == DockEdge.Top ? 10 : 12); // The arrows along the edge; the press below is ours.
            case 0x00A1 when !IsHidden && OnBarOfOpenShelf(new Point((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF))): // WM_NCLBUTTONDOWN
                handled = true; Grab(); return IntPtr.Zero;
            case WmNcHitTest when IsDocked && IsHidden:
                // The strip is the far edge of the window, which WindowChrome treats as a resize
                // border. A collapsed shelf is only hovered, never resized from there.
                handled = true; return new IntPtr(HtClient);
            case 0x0112 when (wParam.ToInt64() & 0xFFF0) == 0xF020 && PutIn(): // WM_SYSCOMMAND, SC_MINIMIZE
                handled = true; break;
            case WmDisplayChange:
                window.Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Background);
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// The edge a window at the proposed native rectangle would dock to if dropped now, and the part
    /// of that screen edge it would cover — where the drag feedback is drawn, since the window's own
    /// edge may be past the screen edge or under Windows' Snap flyout while dragging.
    /// </summary>
    private (DockEdge Edge, Rect Strip) HintFor(NativeRect proposed)
    {
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect current)) return (DockEdge.None, Rect.Empty);
        Thickness inset = FrameInset(current);
        var frame = new Rect(proposed.Left + inset.Left, proposed.Top + inset.Top,
            Math.Max(1, proposed.Right - proposed.Left - inset.Left - inset.Right), Math.Max(1, proposed.Bottom - proposed.Top - inset.Top - inset.Bottom));
        var monitors = Monitors();
        if (EdgeDockPolicy.PickMonitor(frame, monitors) is not { } monitor) return (DockEdge.None, Rect.Empty);
        DockEdge edge = EdgeDockPolicy.Detect(frame, monitor, monitors, EdgeDockPolicy.SnapDistance * Scale);
        if (edge == DockEdge.None) return (edge, Rect.Empty);
        // Where the window will sit once flush: along the edge, clamped into the work area.
        Rect shown = EdgeDockPolicy.Shown(edge, frame, monitor.WorkArea);
        Rect work = monitor.WorkArea;
        Rect strip = edge switch
        {
            DockEdge.Top => new Rect(shown.Left, work.Top, shown.Width, 0),
            DockEdge.Left => new Rect(work.Left, shown.Top, 0, shown.Height),
            _ => new Rect(work.Right, shown.Top, 0, shown.Height)
        };
        return (edge, strip);
    }

    private void SetDragHint(DockEdge edge, Rect strip = default)
    {
        if (edge == DockEdge.None) strip = Rect.Empty;
        if (edge == DragHint && strip == DragHintStrip) return;
        DragHint = edge; DragHintStrip = strip;
        DragHintChanged?.Invoke(edge, strip);
    }

    private void SetDragHint((DockEdge Edge, Rect Strip) hint) => SetDragHint(hint.Edge, hint.Strip);

    /// <summary>Test seam: what WM_MOVING reports for a proposed native rectangle during a drag.</summary>
    internal DockEdge SimulateDragAt(int left, int top, int right, int bottom)
    {
        if (enabled()) SetDragHint(HintFor(new NativeRect { Left = left, Top = top, Right = right, Bottom = bottom }));
        else SetDragHint(DockEdge.None);
        return DragHint;
    }

    internal void EndSimulatedDrag() => SetDragHint(DockEdge.None);

    private void DisplaySettingsChanged(object? sender, EventArgs e)
        => window.Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Background);

    /// <summary>After a display/taskbar change, keep the dock if its edge is still an outer edge.</summary>
    internal void Reposition()
    {
        if (!IsDocked || disposed || ShownFrame.IsEmpty) return;
        var monitors = Monitors();
        bool wasHidden = IsHidden;
        if (EdgeDockPolicy.PickMonitor(ShownFrame, monitors) is not { } monitor || !EdgeDockPolicy.IsDockable(Edge, monitor, monitors))
        {
            // Bring the shelf back on screen as a normal window inside the nearest work area.
            DockMonitor? nearest = EdgeDockPolicy.PickMonitor(ShownFrame, monitors);
            Rect target = ShownFrame;
            if (nearest is { } n) target = new Rect(
                Math.Clamp(ShownFrame.Left, n.WorkArea.Left, Math.Max(n.WorkArea.Left, n.WorkArea.Right - ShownFrame.Width)),
                Math.Clamp(ShownFrame.Top, n.WorkArea.Top, Math.Max(n.WorkArea.Top, n.WorkArea.Bottom - ShownFrame.Height)),
                ShownFrame.Width, ShownFrame.Height);
            Edge = DockEdge.None; IsHidden = false; ShownFrame = Rect.Empty;
            SetCollapsedActivationGuard(false);
            MoveFrame(target, animate: false);
            UpdateTimer(); Changed?.Invoke(); Undocked?.Invoke();
            return;
        }
        ShownFrame = EdgeDockPolicy.Shown(Edge, ShownFrame, monitor.WorkArea);
        IsHidden = false;
        SetCollapsedActivationGuard(false);
        MoveFrame(ShownFrame, animate: false);
        if (wasHidden) Collapse(animate: false);
        Changed?.Invoke();
    }

    private void StateChanged()
    {
        if (!IsDocked || waking) return;
        // Maximize/minimize suspend the dock. Returning to Normal restores the expanded position.
        if (window.WindowState == WindowState.Normal)
            window.Dispatcher.BeginInvoke(() => { if (IsDocked && !moving) Reveal(animate: false); }, DispatcherPriority.Background);
        else CancelMotion();
    }

    private void UpdateTimer()
    {
        bool run = IsDocked && window.IsVisible && !disposed;
        if (run && !timer.IsEnabled) timer.Start();
        else if (!run && timer.IsEnabled) timer.Stop();
        if (!run) barHandle?.Hide();
    }

    private void CancelMotion() { slide.Cancel(); windUp?.Stop(); }

    /// <summary>Only the bar opens the shelf, with the gap behind it: a pointer thrown against the screen's edge there has reached it.</summary>
    private Rect EdgeStrip()
    {
        if (flight is null || flight.Seat.IsEmpty) return Rect.Empty;
        Rect bar = flight.Seat; double slack = 3 * Scale; bar.Inflate(slack, slack);
        if (Edge == DockEdge.None || EdgeDockPolicy.PickMonitor(ShownFrame, Monitors()) is not { } monitor) return Rect.Empty;
        return Rect.Intersect(bar, monitor.Bounds);
    }

    private static bool PrimaryDown() => (GetAsyncKeyState(GetSystemMetrics(23) != 0 ? VkRButton : VkLButton) & 0x8000) != 0;
    private Point Pointer() => CursorOverride?.Invoke() ?? (GetCursorPos(out NativePoint p) ? new Point(p.X, p.Y) : new Point());
    private double Along(Point point) => Edge == DockEdge.Top ? point.X : point.Y;

    /// <summary>Open, the outermost pixels where the bar was still are the bar: pressed and moved, they draw it out again.</summary>
    private bool OnBarOfOpenShelf(Point point)
    {
        if (!Grows || !IsDocked || IsHidden || ShownFrame.IsEmpty || holdOpen()) return false;
        Rect seat = SeatNow(); double deep = 5 * Scale; if (seat.IsEmpty) return false;
        Rect zone = Edge switch { DockEdge.Top => new Rect(seat.Left, ShownFrame.Top, seat.Width, deep), DockEdge.Left => new Rect(ShownFrame.Left, seat.Top, deep, seat.Height), _ => new Rect(ShownFrame.Right - deep, seat.Top, deep, seat.Height) };
        return Rect.Intersect(zone, ShownFrame).Contains(point);
    }

    /// <summary>Pressed on the bar: moved, it slides along the edge by itself; let go in place, it opens.</summary>
    internal void Grab()
    {
        if (!Grows || !IsDocked || BarHeld || ShownFrame.IsEmpty) return;
        Rect seat = flight is { Away: true } ? flight.Seat : SeatNow(); if (seat.IsEmpty) return;
        handFrom = Along(Pointer()); handOffset = handFrom - Along(new Point(seat.Left + seat.Width / 2, seat.Top + seat.Height / 2)); handMoved = false;
        hand = new DispatcherTimer(DispatcherPriority.Render, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(5) };
        hand.Tick += (_, _) => FollowHand(); if (PressedOverride is null) hand.Start();
    }

    internal void FollowHand()
    {
        if (hand is null) return;
        if (disposed || !IsDocked || !window.IsVisible) { LetGo(); return; }
        double at = Along(Pointer());
        if (!(PressedOverride?.Invoke() ?? PrimaryDown())) { bool moved = handMoved; LetGo(); if (moved) Settle(); else if (IsHidden) { Reveal(); pointerVisited = true; PointerRevealed?.Invoke(); } return; }
        if (!handMoved && Math.Abs(at - handFrom) < 4 * Scale) return;
        if (!handMoved) { handMoved = true; if (!IsHidden) { AutoCollapsing?.Invoke(); Collapse(); } }
        if (flight is null || EdgeDockPolicy.PickMonitor(ShownFrame, Monitors()) is not { } monitor) return;
        Rect seat = flight.Seat, work = monitor.WorkArea; bool top = Edge == DockEdge.Top; double size = top ? seat.Width : seat.Height, room = 16 * Scale;
        double start = Math.Clamp(at - handOffset - size / 2, (top ? work.Left : work.Top) + room, Math.Max((top ? work.Left : work.Top) + room, (top ? work.Right : work.Bottom) - room - size));
        if (top) seat.X = start; else seat.Y = start;
        flight.Slide(seat, Band());
    }

    private void LetGo() { hand?.Stop(); hand = null; handLeft = false; }

    /// <summary>The bar keeps its place on the screen's edge, for this docking and the next; the shelf stays where it was docked.</summary>
    private void Settle()
    {
        if (flight is null || EdgeDockPolicy.PickMonitor(ShownFrame, Monitors()) is not { } monitor) return;
        Rect seat = flight.Seat, work = monitor.WorkArea;
        BarMoved?.Invoke(Edge, Edge == DockEdge.Top ? (seat.Left + seat.Width / 2 - work.Left) / work.Width : (seat.Top + seat.Height / 2 - work.Top) / work.Height);
    }

    /// <summary>Where the bar stands or would stand now.</summary>
    internal Rect SeatNow() => EdgeDockPolicy.PickMonitor(ShownFrame, Monitors()) is { } monitor ? DockFlight.SeatFor(Edge, ShownFrame, monitor.WorkArea, BarPlace(Edge), Scale) : Rect.Empty;

    /// <summary>The strip along the whole edge that a bar in the hand may need.</summary>
    private Rect Band()
    {
        if (EdgeDockPolicy.PickMonitor(ShownFrame, Monitors()) is not { } monitor) return ShownFrame;
        Rect work = monitor.WorkArea; double deep = 16 * Scale;
        return Edge switch { DockEdge.Top => new Rect(work.Left, work.Top, work.Width, deep), DockEdge.Left => new Rect(work.Left, work.Top, deep, work.Height), _ => new Rect(work.Right - deep, work.Top, deep, work.Height) };
    }

    private void RefreshHandle()
    {
        if (!disposed && Grows && IsDocked && !IsHidden && !moving && window.IsVisible && window.WindowState == WindowState.Normal && !ShownFrame.IsEmpty && flight is not { Away: true } and not { Running: true }
            && SeatNow() is { IsEmpty: false } seat && !ShownFrame.Contains(seat)) (barHandle ??= new BarHandle(Grab)).Show(Edge, seat, Scale);
        else barHandle?.Hide();
    }

    /// <param name="mover">Makes the window's move itself, together with one of its own, so that both fall into the same refresh. Without a window there is only its own to make.</param>
    private void Place(Rect target, Action<nint, int, int>? mover = null)
    {
        CancelMotion(); presentedX = target.Left; presentedY = target.Top; joined = mover; Commit(); joined?.Invoke(0, 0, 0); joined = null; // It stood there already.
    }
    private Action<nint, int, int>? joined;

    /// <summary>True when the picture does the moving and the window itself only jumps where it cannot be seen.</summary>
    private bool Fly(Rect target, bool animate)
    {
        if (IsHidden && Grows && target != ShownFrame)
        {
            flight ??= new DockFlight(window, Grab);
            // Well past the edge, so not even its shadow is seen.
            Rect gone = target; double far = 60 * Scale;
            if (Edge == DockEdge.Top) gone.Y -= far; else gone.X += Edge == DockEdge.Left ? -far : far;
            flight.Hide(Edge, ShownFrame, Scale, SeatNow(), BarHeld ? Band() : SeatNow(), mover => Place(gone, mover), animate && window.IsVisible); return true;
        }
        if (flight is null || !flight.Away && !flight.Running) return false;
        flight.Show(target, mover => Place(target, mover), animate && window.IsVisible && IsDocked); return true;
    }

    /// <summary>Moves the visible frame to <paramref name="target"/> (physical pixels), on the window springs or at once.</summary>
    private void MoveFrame(Rect target, bool animate)
    {
        if (!TryGetFrame(out Rect frame) || Fly(target, animate)) return;
        windUp?.Stop();
        if (!slide.IsRunning) { presentedX = frame.Left; presentedY = frame.Top; }
        if (!animate || !window.IsVisible)
        {
            CancelMotion();
            presentedX = target.Left; presentedY = target.Top; Commit();
            return;
        }
        MotionSpec spec = IsHidden ? MotionTokens.EdgeDockHide : MotionTokens.EdgeDockReveal;
        if (Style() == "Drawer" && IsDocked)
        {
            if (IsHidden)
            {
                // A small step inward, then away.
                double step = 8 * Scale, sx = Edge == DockEdge.Left ? step : Edge == DockEdge.Right ? -step : 0, sy = Edge == DockEdge.Top ? step : 0;
                slide.AnimateTo(presentedX, presentedY, ShownFrame.Left + sx, ShownFrame.Top + sy, MotionTokens.DrawerWindUp);
                windUp = new DispatcherTimer(DispatcherPriority.Send, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(80) }; var wait = windUp;
                wait.Tick += (_, _) => { wait.Stop(); if (wait == windUp && IsDocked && IsHidden && !disposed) slide.AnimateTo(presentedX, presentedY, target.Left, target.Top, MotionTokens.DrawerHide); };
                wait.Start(); return;
            }
            spec = MotionTokens.DrawerReveal; DrawerOpening?.Invoke();
        }
        // Retargets a running slide from its live position and velocity.
        slide.AnimateTo(presentedX, presentedY, target.Left, target.Top, spec);
    }

    private void Commit()
    {
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect r)) return;
        Thickness inset = FrameInset(r);
        int x = (int)Math.Round(presentedX - inset.Left), y = (int)Math.Round(presentedY - inset.Top);
        if (x == r.Left && y == r.Top) return;
        var mover = joined; joined = null; long before = System.Diagnostics.Stopwatch.GetTimestamp();
        if (mover is not null) mover(handle, x, y); else SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
        CommitProbe?.Invoke(before, System.Diagnostics.Stopwatch.GetTimestamp(), x, y);
    }

    /// <summary>Diagnostics: (timestamp before, after SetWindowPos, x, y) for every committed frame.</summary>
    internal static Action<long, long, int, int>? CommitProbe;

    /// <summary>Visible frame (DWM extended frame bounds) in physical pixels.</summary>
    internal bool TryGetFrame(out Rect frame)
    {
        frame = Rect.Empty;
        if (handle == IntPtr.Zero) handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect r)) return false;
        Thickness inset = FrameInset(r);
        frame = new Rect(r.Left + inset.Left, r.Top + inset.Top,
            Math.Max(1, r.Right - r.Left - inset.Left - inset.Right), Math.Max(1, r.Bottom - r.Top - inset.Top - inset.Bottom));
        return true;
    }

    private Thickness FrameInset(NativeRect r)
    {
        try
        {
            if (DwmGetWindowAttribute(handle, 9, out NativeRect f, Marshal.SizeOf<NativeRect>()) == 0
                && f.Right > f.Left && f.Bottom > f.Top)
                return new Thickness(Math.Max(0, f.Left - r.Left), Math.Max(0, f.Top - r.Top),
                    Math.Max(0, r.Right - f.Right), Math.Max(0, r.Bottom - f.Bottom));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return new Thickness(0);
    }

    private bool IsArranged()
    {
        try { return handle != IntPtr.Zero && IsWindowArranged(handle); }
        catch (EntryPointNotFoundException) { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop(); LetGo(); flight?.Dispose(); barHandle?.Dispose();
        SetCollapsedActivationGuard(false);
        SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
        source?.RemoveHook(MessageHook); source = null;
        CancelMotion();
    }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowArranged(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
}
