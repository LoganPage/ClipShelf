using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ClipShelf;

/// <summary>Edge dock ("挂边吸附") checks, run as part of --window-position-test.</summary>
internal static class EdgeDockTests
{
    internal static async Task RunAsync(string directory, ICollection<string> checks)
    {
        PolicyChecks(checks);
        await ControllerChecksAsync(checks);
        await MainWindowChecksAsync(directory, checks);
        PersistenceChecks(directory, checks);
    }

    private static void Check(bool condition, string name, ICollection<string> checks)
    {
        if (!condition) throw new InvalidOperationException(name); checks.Add("PASS " + name);
    }

    private static void PolicyChecks(ICollection<string> checks)
    {
        // A: 1920x1080 with a bottom taskbar. B: 2560x1440 to its right, raised, with a top taskbar.
        var a = new DockMonitor(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040));
        var b = new DockMonitor(new Rect(1920, -200, 2560, 1440), new Rect(1920, -152, 2560, 1392));
        var monitors = new[] { a, b };
        Check(EdgeDockPolicy.Detect(new Rect(300, 5, 680, 552), a, monitors, 12) == DockEdge.Top, "Edge dock: a frame dropped near the top docks to the top", checks);
        Check(EdgeDockPolicy.Detect(new Rect(-30, 200, 680, 552), a, monitors, 12) == DockEdge.Left, "Edge dock: a frame overshooting the left edge docks left", checks);
        Check(EdgeDockPolicy.Detect(new Rect(400, 200, 680, 552), a, monitors, 12) == DockEdge.None, "Edge dock: a frame away from every edge stays a normal window", checks);
        Check(EdgeDockPolicy.Detect(new Rect(1240, 200, 680, 552), a, monitors, 12) == DockEdge.None, "Edge dock: an edge shared with another display never docks", checks);
        Check(EdgeDockPolicy.Detect(new Rect(300, 488, 680, 552), a, monitors, 12) == DockEdge.None, "Edge dock: the bottom edge never docks", checks);
        Check(EdgeDockPolicy.Detect(new Rect(2400, -150, 680, 552), b, monitors, 12) == DockEdge.None, "Edge dock: an edge holding the taskbar never docks", checks);
        Check(EdgeDockPolicy.Detect(new Rect(4480 - 680 + 4, 300, 680, 552), b, monitors, 12) == DockEdge.Right, "Edge dock: the outer right edge of a secondary display docks", checks);
        Check(EdgeDockPolicy.Detect(new Rect(2, 3, 680, 552), a, monitors, 12) == DockEdge.Left
            && EdgeDockPolicy.Detect(new Rect(0, 0, 680, 552), a, monitors, 12) == DockEdge.Top, "Edge dock: in a corner the nearer edge wins and top wins a tie", checks);
        Check(EdgeDockPolicy.PickMonitor(new Rect(1800, 100, 680, 552), monitors) == b, "Edge dock: the display holding most of the frame is used", checks);

        var shown = EdgeDockPolicy.Shown(DockEdge.Top, new Rect(-50, 6, 680, 552), a.WorkArea);
        Check(shown == new Rect(0, 0, 680, 552), "Edge dock: the expanded frame is flush and kept inside the work area", checks);
        var right = EdgeDockPolicy.Shown(DockEdge.Right, new Rect(4000, 1300, 680, 552), b.WorkArea);
        Check(right.Right == b.WorkArea.Right && right.Bottom == b.WorkArea.Bottom, "Edge dock: a right dock stays above the work area bottom", checks);
        var hiddenTop = EdgeDockPolicy.Hidden(DockEdge.Top, shown, a.WorkArea, 4);
        Check(hiddenTop.Bottom == a.WorkArea.Top + 4 && hiddenTop.Left == shown.Left, "Edge dock: a collapsed top dock leaves a 4 px strip", checks);
        // Mixed DPI: the 4 DIP strip is 6 physical pixels at 150 %, 8 at 200 %.
        var hiddenLeft = EdgeDockPolicy.Hidden(DockEdge.Left, new Rect(0, 100, 1020, 828), a.WorkArea, 4 * 1.5);
        var hiddenRight = EdgeDockPolicy.Hidden(DockEdge.Right, right, b.WorkArea, 4 * 2.0);
        Check(hiddenLeft.Right == a.WorkArea.Left + 6 && hiddenRight.Left == b.WorkArea.Right - 8, "Edge dock: the strip scales with the display DPI", checks);
        Check(EdgeDockPolicy.Parse("Left") == DockEdge.Left && EdgeDockPolicy.Parse("Bottom") == DockEdge.None
            && EdgeDockPolicy.Parse(null) == DockEdge.None && EdgeDockPolicy.Name(DockEdge.None) is null && EdgeDockPolicy.Name(DockEdge.Right) == "Right",
            "Edge dock: persisted edge names round-trip and unknown values undock", checks);
    }

    private static async Task Idle() => await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static async Task ControllerChecksAsync(ICollection<string> checks)
    {
        var area = Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var work = new Rect(area.Left, area.Top, area.Width, area.Height);
        // One synthetic display whose every edge is outer, so the run does not depend on the taskbar.
        var monitors = new[] { new DockMonitor(work, work) };
        var window = new Window { Width = 520, Height = 420, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Opacity = .01, WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000 };
        bool enabled = true, hold = false, focused = false; Point cursor = new(-100000, -100000); var now = DateTime.UtcNow;
        var dock = new EdgeDockController(window, () => enabled, () => hold, () => focused)
        { MonitorsOverride = () => monitors, CursorOverride = () => cursor, AnimateOverride = false, Clock = () => now };
        int changes = 0, dockedEvents = 0, autoCollapses = 0;
        dock.Changed += () => changes++; dock.Docked += _ => dockedEvents++; dock.AutoCollapsing += () => autoCollapses++;
        try
        {
            window.Show(); await Idle();
            IntPtr handle = new WindowInteropHelper(window).Handle;
            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            void Place(double frameX, double frameY)
            {
                dock.TryGetFrame(out Rect f); GetWindowRect(handle, out NativeRect r);
                SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(frameX - (f.Left - r.Left)), (int)Math.Round(frameY - (f.Top - r.Top)), 0, 0, 0x0001 | 0x0004 | 0x0010);
            }
            Rect Frame() { dock.TryGetFrame(out Rect f); return f; }
            void TickAfter(TimeSpan delay) { dock.Tick(); now += delay; dock.Tick(); }

            Place(work.Left + 300, work.Top + 6);
            Check(dock.EvaluateDrop() == DockEdge.Top && Math.Abs(Frame().Top - work.Top) < 1 && changes == 1 && dockedEvents == 1,
                "Edge dock: dropping a real window near the top snaps it flush and reports the change", checks);
            Check(dock.EvaluateDrop(resized: true) == DockEdge.Top && dockedEvents == 1, "Edge dock: a resize at the edge keeps the dock without re-announcing it", checks);
            Rect shown = Frame();
            cursor = new Point(shown.Left + 40, shown.Top + 40);
            TickAfter(EdgeDockController.HideDelay + TimeSpan.FromMilliseconds(50));
            Check(!dock.IsHidden, "Edge dock: the window stays expanded while the pointer is over it", checks);
            cursor = new Point(shown.Right + 200, shown.Bottom + 200);
            dock.Tick(); now += TimeSpan.FromMilliseconds(100); dock.Tick();
            Check(!dock.IsHidden, "Edge dock: a pointer that just left does not collapse the window yet", checks);
            TickAfter(EdgeDockController.HideDelay);
            double strip = Math.Max(1, Math.Round(EdgeDockPolicy.StripThickness * scale));
            Check(dock.IsHidden && autoCollapses == 1 && Math.Abs(Frame().Bottom - (work.Top + strip)) < 1 && Math.Abs(Frame().Left - shown.Left) < 1,
                "Edge dock: after the pointer leaves, the window slides off the top leaving only the strip", checks);
            cursor = new Point(shown.Left + 100, work.Top + 1);
            dock.Tick();
            Check(dock.IsHidden, "Edge dock: a pointer crossing the strip does not reveal before the dwell", checks);
            now += EdgeDockController.RevealDelay; dock.Tick();
            Check(!dock.IsHidden && Math.Abs(Frame().Top - work.Top) < 1, "Edge dock: hovering the strip slides the window back in", checks);
            hold = true; cursor = new Point(shown.Right + 200, shown.Bottom + 200);
            TickAfter(EdgeDockController.HideDelay + TimeSpan.FromSeconds(1));
            Check(!dock.IsHidden, "Edge dock: a hold (menu, search, settings) keeps the window expanded", checks);
            hold = false; TickAfter(EdgeDockController.HideDelay + TimeSpan.FromMilliseconds(50));
            Check(dock.IsHidden, "Edge dock: releasing the hold lets the window collapse again", checks);

            // Focus (QQ-like): a shelf opened by hotkey/tray stays while focused until the mouse has
            // been over it; after that, the pointer leaving collapses it even while it has focus.
            focused = true;
            dock.Reveal(animate: false);
            TickAfter(EdgeDockController.HideDelay + TimeSpan.FromSeconds(1));
            Check(!dock.IsHidden, "Edge dock: a focused shelf opened by keyboard waits for the pointer before collapsing", checks);
            cursor = new Point(shown.Left + 40, shown.Top + 40); dock.Tick();
            cursor = new Point(shown.Right + 200, shown.Bottom + 200);
            TickAfter(EdgeDockController.HideDelay + TimeSpan.FromMilliseconds(50));
            Check(dock.IsHidden, "Edge dock: once the pointer has been over it, leaving collapses the shelf even while focused", checks);
            focused = false;
            dock.Reveal(animate: false);
            focused = true;
            Place(work.Left + 300, work.Top + 4);
            dock.EvaluateDrop();
            TickAfter(EdgeDockController.HideDelay + TimeSpan.FromMilliseconds(50));
            Check(dock.IsHidden, "Edge dock: right after a drag-dock, moving the pointer away collapses the focused shelf", checks);
            focused = false;
            dock.Reveal(animate: false);
            Place(work.Left + 300, work.Top + 4); dock.EvaluateDrop();

            Place(work.Right - Frame().Width + 5, work.Top + 200);
            Check(dock.EvaluateDrop() == DockEdge.Right && Math.Abs(Frame().Right - work.Right) < 1, "Edge dock: dragging along to the right edge re-docks there", checks);
            dock.Collapse(animate: false);
            Check(Math.Abs(Frame().Left - (work.Right - strip)) < 1, "Edge dock: a right dock collapses to the right with the strip on screen", checks);
            dock.Reveal(animate: false);
            Place(work.Left + 400, work.Top + 200);
            Check(dock.EvaluateDrop() == DockEdge.None && !dock.IsDocked && Math.Abs(Frame().Left - (work.Left + 400)) < 1,
                "Edge dock: dragging the window away from the edge undocks it in place", checks);
            enabled = false; Place(work.Left + 300, work.Top + 2);
            Check(dock.EvaluateDrop() == DockEdge.None, "Edge dock: nothing docks while the setting is off", checks);
            enabled = true;
            Place(work.Left - 20, work.Top + 160);
            Check(dock.EvaluateDrop() == DockEdge.Left && Math.Abs(Frame().Left - work.Left) < 1, "Edge dock: a window dropped past the left edge snaps flush left", checks);

            // The slide runs on the shared spring model, paced by the display's vsync.
            dock.AnimateOverride = true;
            Rect leftShown = Frame();
            var commits = new List<(long Ticks, double SwpMs, int X)>();
            EdgeDockController.CommitProbe = (before, after, x, _) =>
                commits.Add((before, (after - before) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, x));
            dock.Collapse();
            Check(dock.IsAnimating && commits.Count == 1, "Edge dock: a slide moves the window on the same frame it starts", checks);
            var started = DateTime.UtcNow;
            while (dock.IsAnimating && DateTime.UtcNow - started < TimeSpan.FromSeconds(3)) await Task.Delay(16);
            EdgeDockController.CommitProbe = null;
            Check(!dock.IsAnimating && Math.Abs(Frame().Right - (work.Left + strip)) < 1, "Edge dock: the animated collapse settles exactly at the strip", checks);
            // Frames that visibly move (≥ 2 px) should arrive once per display refresh, not at WPF's
            // erratic render cadence (it measured ~70 fps with 60 ms gaps on a 160 Hz display).
            double framePeriodMs = 1000 / VsyncWindowSlide.RefreshRate();
            var moving = new List<double>();
            var unstalled = new List<double>();
            for (int i = 1; i < commits.Count; i++)
                if (Math.Abs(commits[i].X - commits[i - 1].X) >= 2)
                {
                    double interval = (commits[i].Ticks - commits[i - 1].Ticks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    moving.Add(interval);
                    if (commits[i - 1].SwpMs < 50) unstalled.Add(interval);
                }
            int hostSwpStalls = commits.FindAll(c => c.SwpMs >= 50).Count;
            var sample = hostSwpStalls > 0 && unstalled.Count > 0 ? unstalled : moving;
            sample.Sort();
            double median = sample.Count == 0 ? double.MaxValue : sample[sample.Count / 2];
            int minMovingFrames = hostSwpStalls > 0 ? 6 : 10;
            Check(moving.Count >= minMovingFrames && median <= framePeriodMs * 1.6,
                $"Edge dock: the slide keeps the display's frame rate (median {median:F1} ms, refresh {framePeriodMs:F1} ms, {moving.Count} moving frames, {hostSwpStalls} host SWP stalls)", checks);
            double hiddenLeft = Frame().Left;
            dock.Reveal();
            await Task.Delay(70);
            double midway = Frame().Left;
            dock.Collapse();
            started = DateTime.UtcNow;
            while (dock.IsAnimating && DateTime.UtcNow - started < TimeSpan.FromSeconds(3)) await Task.Delay(16);
            Check(midway > hiddenLeft + 1 && midway < leftShown.Left - 1 && dock.IsHidden && Math.Abs(Frame().Left - hiddenLeft) < 1,
                "Edge dock: a reveal interrupted mid-slide by a collapse continues from where it is and settles collapsed", checks);
            dock.Reveal();
            await Task.Delay(30);
            dock.Reveal(animate: false);
            Check(!dock.IsAnimating && Math.Abs(Frame().Left - leftShown.Left) < 1, "Edge dock: an immediate reveal cancels the running slide", checks);
            dock.AnimateOverride = false;
        }
        finally { dock.Dispose(); window.Close(); }
    }

    private static async Task MainWindowChecksAsync(string directory, ICollection<string> checks)
    {
        var store = new HistoryStore(Path.Combine(directory, "edge-dock-" + Guid.NewGuid().ToString("N")));
        store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false;
        store.Settings.EdgeDockEnabled = true;
        var window = new MainWindow(store, demo: true) { ShowInTaskbar = false, ShowActivated = false, Opacity = .01,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000 };
        try
        {
            window.Show(); await Idle();
            var dock = window.EdgeDock ?? throw new InvalidOperationException("Edge dock controller missing");
            var area = Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);
            var work = new Rect(area.Left, area.Top, area.Width, area.Height);
            dock.MonitorsOverride = () => new[] { new DockMonitor(work, work) };
            dock.AnimateOverride = false;
            dock.AutoTick = false;
            dock.CursorOverride = () => new Point(-100000, -100000);
            IntPtr handle = new WindowInteropHelper(window).Handle;
            var pinButton = (Button)window.FindName("DockPinButton");
            Check(pinButton.Visibility != Visibility.Visible, "Edge dock: the pin button is hidden while the shelf is not docked", checks);

            // Drag feedback: in range of an edge the window shows the accent glow on that side.
            GetWindowRect(handle, out NativeRect r0);
            int w = r0.Right - r0.Left, h = r0.Bottom - r0.Top;
            int nearTop = (int)work.Top + 6;
            Check(dock.SimulateDragAt((int)work.Left + 200, nearTop, (int)work.Left + 200 + w, nearTop + h) == DockEdge.Top,
                "Edge dock: dragging near the top reports the edge it will dock to", checks);
            await Task.Delay(250);
            double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
            double depthPx = Math.Round(DockTargetOverlay.Depth * dpi);
            Rect target = window.DockTarget.Bounds;
            Check(window.DockTarget.IsShown && window.DockTarget.Opacity > 0.5 && Math.Abs(target.Top - work.Top) < 1
                && Math.Abs(target.Height - depthPx) < 1.5 && target.Width > w * 0.8,
                $"Edge dock: while in range, a glow is drawn on the screen's top edge along the shelf ({target})", checks);
            // Overshooting the left edge: the window's own edge is off screen, the glow is on the screen edge.
            dock.SimulateDragAt((int)work.Left - 35, (int)work.Top + 200, (int)work.Left - 35 + w, (int)work.Top + 200 + h);
            await Task.Delay(250);
            target = window.DockTarget.Bounds;
            Check(dock.DragHint == DockEdge.Left && window.DockTarget.IsShown && Math.Abs(target.Left - work.Left) < 1
                && Math.Abs(target.Width - depthPx) < 1.5 && target.Height > h * 0.8,
                "Edge dock: a window dragged past the left edge still shows the glow on screen", checks);
            dock.SimulateDragAt((int)work.Left + 200, (int)work.Top + 300, (int)work.Left + 200 + w, (int)work.Top + 300 + h);
            await Task.Delay(500);
            Check(!window.DockTarget.IsShown, "Edge dock: the glow fades when the drag leaves the edge", checks);
            dock.EndSimulatedDrag();

            int docked = 0; dock.Docked += _ => docked++;
            SetWindowPos(handle, IntPtr.Zero, (int)work.Left + 200, (int)work.Top + 4, 0, 0, 0x0001 | 0x0004 | 0x0010);
            Check(dock.EvaluateDrop() == DockEdge.Top && window.Topmost, "Edge dock: a docked shelf is kept above other windows", checks);
            await Task.Delay(150);
            Check(docked == 1 && window.DockHintEdge == DockEdge.Top && ((TextBlock)window.FindName("ToastText")).Text.Contains("已吸附到上边缘"),
                "Edge dock: docking pulses the glow and says it attached", checks);
            await Task.Delay(1400);
            Check(window.DockHintEdge == DockEdge.None, "Edge dock: the attach glow fades out after the pulse", checks);
            Check(pinButton.Visibility == Visibility.Visible, "Edge dock: the pin button appears while docked", checks);

            // Pin: keeps the docked shelf expanded.
            window.SetDockPinned(true);
            Check(window.EdgeDockHoldsOpen() && store.Settings.EdgeDockPinned && (string?)pinButton.Tag == "Selected" && !window.Topmost,
                "Edge dock: pinning holds the shelf open and drops the forced topmost", checks);
            window.SetDockPinned(false);
            Check(!window.EdgeDockHoldsOpen() && !store.Settings.EdgeDockPinned && window.Topmost, "Edge dock: unpinning restores auto-hide", checks);

            // Closing/minimizing other windows or dismissing topmost popups (e.g. tray menus/apps)
            // must NEVER pull a collapsed topmost edge-docked shelf out via OS Z-order activation.
            dock.Collapse(animate: false);
            Check((GetWindowLongPtr(handle, -20).ToInt64() & 0x08000000L) != 0,
                "Edge dock: collapsed shelf enables WS_EX_NOACTIVATE to block passive OS activation", checks);
            var closingOther = new Window { Width = 200, Height = 120, Left = work.Left + 900, Top = work.Top + 500, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Opacity = .01, Title = "ClipShelf edge dock close helper" };
            closingOther.Show(); closingOther.Activate(); await Idle();
            closingOther.Close(); await Task.Delay(80); await Idle();
            Check(dock.IsHidden, "Edge dock: closing another desktop window keeps the collapsed shelf hidden", checks);

            var minimizingOther = new Window { Width = 200, Height = 120, Left = work.Left + 900, Top = work.Top + 500, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Opacity = .01, Title = "ClipShelf edge dock minimize helper" };
            minimizingOther.Show(); minimizingOther.Activate(); await Idle();
            minimizingOther.WindowState = WindowState.Minimized; await Task.Delay(80); await Idle();
            Check(dock.IsHidden, "Edge dock: minimizing another desktop window keeps the collapsed shelf hidden", checks);
            minimizingOther.Close(); await Idle();

            var trayPopup = new Window { Width = 140, Height = 140, Left = work.Left + 900, Top = work.Top + 500, WindowStyle = WindowStyle.None,
                Topmost = true, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Opacity = .01, Title = "ClipShelf tray popup helper" };
            trayPopup.Show(); trayPopup.Activate(); await Idle();
            trayPopup.Close(); await Task.Delay(80); await Idle();
            Check(dock.IsHidden, "Edge dock: dismissing a topmost tray popup keeps the collapsed shelf hidden", checks);

            // Focus: a pointer reveal makes the shelf the active window with keyboard focus.
            var other = new Window { Width = 200, Height = 120, Left = work.Left + 900, Top = work.Top + 500, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Title = "ClipShelf edge dock focus helper" };
            other.Show(); other.Activate(); await Idle();
            dock.Collapse(animate: false);
            bool otherWasActive = other.IsActive;
            int pointerReveals = 0; dock.PointerRevealed += () => pointerReveals++;
            dock.TryGetFrame(out Rect hidden);
            dock.CursorOverride = () => new Point(hidden.Left + 40, hidden.Bottom - 1);
            dock.Tick(); await Task.Delay(EdgeDockController.RevealDelay + TimeSpan.FromMilliseconds(40)); dock.Tick();
            await Idle();
            Check(otherWasActive && pointerReveals == 1 && !dock.IsHidden && window.IsActive && window.IsKeyboardFocusWithin
                && (GetWindowLongPtr(handle, -20).ToInt64() & 0x08000000L) == 0,
                "Edge dock: hovering the strip clears WS_EX_NOACTIVATE and reveals the shelf focused", checks);
            other.Close();
            dock.CursorOverride = () => new Point(-100000, -100000);

            var search = (TextBox)window.FindName("SearchBox");
            search.Text = "abc";
            Check(!window.EdgeDockHoldsOpen(), "Edge dock: QQ-style, search text does not hold the shelf open once the pointer leaves", checks);
            search.Text = "";
            await Idle();
            dock.Collapse(animate: false);
            Check(dock.IsHidden, "Edge dock: the shelf can collapse when nothing holds it", checks);
            window.ShowShelf(); await Idle();
            dock.TryGetFrame(out Rect frame);
            Check(!dock.IsHidden && Math.Abs(frame.Top - work.Top) < 1, "Edge dock: the hotkey/tray command reveals a collapsed shelf", checks);
            window.OpenSettings(); await Idle();
            Check(window.EdgeDockHoldsOpen(), "Edge dock: open settings hold the shelf open", checks);
            window.CloseSettings();
            store.Settings.EdgeDockEnabled = false;
            window.ApplyPreferences();
            Check(!dock.IsDocked && !window.Topmost && pinButton.Visibility != Visibility.Visible,
                "Edge dock: turning the setting off undocks, restores normal stacking and hides the pin", checks);
        }
        finally { window.SuppressApplicationShutdownForDiagnostics = true; window.Quit(); await Idle(); }
    }

    private static void PersistenceChecks(string directory, ICollection<string> checks)
    {
        var store = new HistoryStore(Path.Combine(directory, "edge-dock-settings"));
        Check(!store.Settings.EdgeDockEnabled && store.Settings.DockedEdge is null, "Edge dock: the setting is off by default", checks);
        store.Settings.EdgeDockEnabled = true; store.Settings.DockedEdge = "Right";
        store.Settings.WindowLeft = 1240; store.Settings.WindowTop = 0;
        store.SaveSettings();
        var reloaded = new HistoryStore(store.DirectoryPath);
        Check(reloaded.Settings.EdgeDockEnabled && reloaded.Settings.DockedEdge == "Right" && reloaded.Settings.WindowLeft == 1240,
            "Edge dock: the docked edge and expanded position survive a restart", checks);
        // The app itself saves through the deferred background writer, which copies the settings first.
        var deferred = new HistoryStore(Path.Combine(directory, "edge-dock-deferred"), deferredPersistence: true);
        deferred.Settings.EdgeDockEnabled = true; deferred.Settings.DockedEdge = "Left";
        deferred.SaveSettings();
        Check(deferred.Flush(), "Edge dock: deferred settings flush", checks);
        var deferredReload = new HistoryStore(deferred.DirectoryPath);
        Check(deferredReload.Settings.EdgeDockEnabled && deferredReload.Settings.DockedEdge == "Left",
            "Edge dock: the toggle and docked edge survive the app's deferred settings writer", checks);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rectangle);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
}
