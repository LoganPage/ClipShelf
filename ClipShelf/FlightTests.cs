using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static ClipShelf.MotionDemoTests;

namespace ClipShelf;

/// <summary>What flies: the preview growing from its record, fitted to its content, and the docked shelf growing from its bar.</summary>
internal static class FlightTests
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(directory);
        var checks = new List<string>(); var failed = new List<string>(); string? error = null; MainWindow? shelf = null;
        void Check(bool condition, string name) { if (condition) checks.Add(name); else failed.Add(name); }
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]);
            var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false; store.Settings.PanelStyle = PanelStyle.Quiet; store.Settings.Theme = "Light";
            ThemeManager.Apply(store.Settings); DemoContent.Add(store);
            new PanelTuning().Save(store.DirectoryPath); // These checks walk from one fixed look through all others, whatever the app starts with.
            var main = shelf = new MainWindow(store, true) { SuppressApplicationShutdownForDiagnostics = true };
            main.Show(); await Task.Delay(700);
            async Task Idle() => await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            async Task Settle() { await Task.Delay(40); for (int wait = 0; wait < 300 && MotionDriver.Current.ActiveCount > 0; wait++) await Task.Delay(10); await Idle(); }
            ListBoxItem[] LiveRows() => Descendants<ListBoxItem>(main.HistoryList).Where(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0).OrderBy(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row)).ToArray();
            ListBoxItem LiveRow(int index) => (ListBoxItem)main.HistoryList.ItemContainerGenerator.ContainerFromIndex(index);
            {
                DockStream.Allowed = false; PreviewFlight.Rehearsal = true; var place = new List<(double P, Rect At)>(); main.OpenDocumentPreview(1); var sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); var fly = sheet.Flight!;
                Check(fly is { Landed: false }, "The preview loads unseen"); var shades = new List<double>(); fly.Moved += () => { place.Add((fly.Progress, fly.Now)); shades.Add(fly.Shadow.Strength); }; await Task.Delay(190); if (fly.Air is { IsVisible: true } aloft) Capture(aloft, Path.Combine(directory, "preview-flight.png")); await Settle(); await Settle();
                Rect RowNow(int index) { var one = LiveRow(index); var tl = one.PointToScreen(new Point()); return new Rect(tl, one.PointToScreen(new Point(one.ActualWidth, one.ActualHeight))); }
                Check(fly.Landed && fly.Air is { IsVisible: false } && place.Count > 5 && place[0].P == 0 && place[^1].At == fly.End && Math.Abs(fly.Start.Height * VisualTreeHelper.GetDpi(main).DpiScaleY - RowNow(1).Height) < 1.5, $"It grows from its record to the window's own place and hands over ({place.Count} frames)"); Check(shades[0] == 0 && shades.Max() > .98 && shades.Zip(shades.Skip(1), (a, b) => b - a).All(step => step is >= 0 and < .4) && fly.Shadow.Strength == 0, "Its shadow deepens with it and is gone the moment the window casts its own");
                Check(place.Zip(place.Skip(1), (a, b) => b.P - a.P).All(step => step is >= 0 and < .35), $"Without a leap or a step back ({string.Join(' ', place.Take(12).Select(one => one.P.ToString("0.00")))})");
                { var watch = System.Diagnostics.Stopwatch.StartNew(); for (int step = 0; step < 60; step++) { fly.Apply(step / 60d); fly.Air!.UpdateLayout(); } fly.Apply(1); double each = watch.Elapsed.TotalMilliseconds / 60; Check(each < 4, $"A step of the way costs the interface little ({each:0.00} ms)"); File.WriteAllText(Path.Combine(directory, "flight-cost.txt"), each.ToString("0.000")); }
                place.Clear(); sheet.Close(); await Task.Delay(110); Check(fly.Shadow.Strength > 0, "Closing, the shadow goes back with it"); Check(sheet.IsVisible && sheet.IsClosing && fly is { Landed: false, Progress: > 0 and < 1 }, $"Closing carries the whole window back ({fly.Progress:0.00})"); double turned = fly.Progress; sheet.ResumeFromClose(); await Settle(); await Settle();
                Check(fly is { Landed: true, Progress: 1 } && !sheet.IsClosing && sheet.IsVisible && turned > 0, "Pressed again on the way, it turns round and stays"); 
                sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); Check(!sheet.IsVisible && !main.OwnedWindows.OfType<Window>().Any(one => one.IsVisible && one is not LabWindow), "Closed, nothing of it is left");
                main.OpenDocumentPreview(0); sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); Check(!sheet.IsVisible, "Closed before it was seen, it just goes");
                double dpi = VisualTreeHelper.GetDpi(main).DpiScaleX; var sizes = new List<Size>();
                foreach (var item in main.HistoryList.Items.Cast<ClipItem>().ToArray())
                {
                    int at = main.HistoryList.Items.IndexOf(item); main.HistoryList.ScrollIntoView(item); await Idle(); main.OpenDocumentPreview(at); sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); await Task.Delay(300); await Settle(); sizes.Add(sheet.RenderSize);
                    Capture(sheet, Path.Combine(directory, $"preview-fit-{at}.png"));
                    if (sheet.Session.Presented is { } page && item.Kind == ClipKind.Image)
                    {
                        Rect seen = sheet.PictureBounds; double own = page.Image.PixelWidth / dpi;
                        Check(seen.Width <= own + 1 && seen.Bottom <= sheet.ActualHeight && seen.Right <= sheet.ActualWidth && (seen.Width > own - 2 || sheet.ActualHeight > 500 || sheet.ActualWidth > 700), $"A picture is seen whole, not enlarged ({seen}, own width {own}, window {sheet.RenderSize})");
                    }
                    Check(!sheet.SizedByUser, "Its size is its own doing"); sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5));
                }
                Check(sizes.Distinct().Count() > 2 && sizes.Min(size => size.Height) < 420, $"The window is as large as what it shows ({string.Join(" | ", sizes)})");
                // The usual way: the system's compositor carries the picture.
                DockStream.Allowed = true;
                {
                    async Task Rest() { for (int wait = 0; wait < 300 && (fly.Streaming || !fly.Landed); wait++) await Task.Delay(10); await Settle(); }
                    main.HistoryList.ScrollIntoView(main.HistoryList.Items[1]); await Idle(); main.OpenDocumentPreview(1); sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); fly = sheet.Flight!; double most = 0; bool back = false; fly.Moved += () => { back |= fly.Progress < most - .001; most = Math.Max(most, fly.Progress); };
                    for (int wait = 0; wait < 100 && !fly.Streaming; wait++) await Task.Delay(10); var ours = PreviewStream.Ready(); Check(ours is not null && fly is { Streaming: true, Landed: false } && ours.InPlace && ours.ShadowInPlace && fly.Air is not { IsVisible: true }, $"The preview comes through the system's compositor ({PreviewStream.Trouble})");
                    await Rest(); Check(fly is { Landed: true, Streaming: false, Progress: 1 } && !back && !ours!.InPlace && !ours.ShadowInPlace && sheet.IsVisible, "and hands over to the window itself, nothing left lying over it");
                    var stood = sheet.PointToScreen(new Point()); sheet.Close(); for (int wait = 0; wait < 50 && !fly.Streaming; wait++) await Task.Delay(10); await Task.Delay(90); Check(fly is { Streaming: true, Landed: false, Progress: > 0 and < 1 } && sheet.IsClosing, $"It goes back the same way ({fly.Progress:0.00})"); Check(sheet.PointToScreen(new Point()) == stood, "The hidden window stands where it stood");
                    sheet.ResumeFromClose(); await Rest(); Check(fly is { Landed: true, Streaming: false } && !sheet.IsClosing && sheet.IsVisible && sheet.PointToScreen(new Point()) == stood, "Turned round on the way, it stays in its place");
                    sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); Check(!sheet.IsVisible && !ours!.InPlace && !ours.ShadowInPlace, "Closed, nothing of it is left");
                    main.OpenDocumentPreview(0); sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); await Settle(); Check(!sheet.IsVisible && !ours!.InPlace, "Closed before it was seen, it just goes");
                }
                PreviewFlight.Rehearsal = false; main.HistoryList.UnselectAll(); await Settle();
            }
            {
                var dock = main.EdgeDock!; bool allowed = store.Settings.EdgeDockEnabled; double atX = main.Left, atY = main.Top; var look = main.Tuning; store.Settings.EdgeDockEnabled = true; double unit = VisualTreeHelper.GetDpi(main).DpiScaleX;
                DockStream.Allowed = false; // First the way without a compositor, then the usual one.
                var screen = new Rect(0, 0, 1600 * unit, 900 * unit); dock.MonitorsOverride = () => new[] { new DockMonitor(screen, screen) }; dock.AutoTick = false; Point pointer = new(800 * unit, 300 * unit); dock.CursorOverride = () => pointer; dock.AnimateOverride = true;
                foreach (var (side, x, y) in new[] { (DockEdge.Left, 0d, 100d), (DockEdge.Right, 1600 - main.ActualWidth, 100d), (DockEdge.Top, 300d, 0d) })
                {
                    main.ChoosePanelTuning(look with { Dock = "Grow" }); main.Left = x; main.Top = y; await Settle();
                    Check(dock.EvaluateDrop() == side && main.DockTarget.IsShown, $"{side}: caught, the line that marked the place is seen"); await Settle(); await Task.Delay(300); await Settle(); Check(!main.DockTarget.IsShown, $"{side}: and goes");
                    Rect home = dock.ShownFrame; dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); var fly = dock.Flight!;
                    {
                        // Two copies on the edge: focus that one gives up as it slides in must not call the other out.
                        var anotherShelf = main.AnotherShelf; int woken = 0; EventHandler woke = (_, _) => woken++; var other = new Window { Width = 200, Height = 120, ShowInTaskbar = false }; other.Show(); other.Activate(); await Settle(); main.Activated += woke;
                        main.AnotherShelf = _ => true; main.Activate(); await Settle(); Check(woken > 0 && dock.IsHidden, $"{side}: focus handed on by another shelf leaves this one in ({woken})");
                        Check(!MainWindow.TakesFocus(new System.Windows.Interop.WindowInteropHelper(main).Handle) && MainWindow.TakesFocus(new System.Windows.Interop.WindowInteropHelper(other).Handle), $"{side}: put away, it is no place another shelf hands its focus to");
                        main.AnotherShelf = _ => false; Check(dock.Declines?.Invoke() == false, $"{side}: focus from any other window is a wish to open it"); main.AnotherShelf = anotherShelf; main.Activated -= woke; other.Close(); await Settle(); if (!dock.IsHidden) { dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); }
                    }
                    dock.TryGetFrame(out Rect gone); Check(fly.Away && !fly.Running && fly.Air is { IsVisible: true } && !gone.IntersectsWith(screen) && fly.Now == fly.Seat && Math.Max(fly.Seat.Width, fly.Seat.Height) < 100 * unit && home.Contains(fly.Seat), $"{side}: away, only a short bar is left ({fly.Now}, window {gone})");
                    Check(!main.OwnedWindows.Cast<Window>().Contains(fly.Air), $"{side}: the bar does not hold the shelf open"); Capture(fly.Air!, Path.Combine(directory, $"dock-{side}-bar.png"));
                    Point Edge(double along) => side == DockEdge.Left ? new(0, along) : side == DockEdge.Right ? new(home.Right - 1, along) : new(along, 0); double from = side == DockEdge.Top ? fly.Seat.Left : fly.Seat.Top, to = side == DockEdge.Top ? fly.Seat.Right : fly.Seat.Bottom; var clock = DateTime.UtcNow; dock.Clock = () => clock; bool silent = true; foreach (double beside in new[] { from - 12 * unit, to + 12 * unit, (side == DockEdge.Top ? home.Left : home.Top) + 5 }) { pointer = Edge(beside); dock.Tick(); clock += TimeSpan.FromMilliseconds(300); dock.Tick(); silent &= dock.IsHidden; } Check(silent, $"{side}: beside the bar the edge opens nothing"); pointer = Edge((from + to) / 2); dock.Tick(); clock += TimeSpan.FromMilliseconds(200);
                    var way = new List<Rect>(); var deep = new List<double>(); void Note() { way.Add(fly.Now); if (fly.Away) deep.Add(fly.Shadow.Strength); } Check(fly.Shadow.Strength == 0, $"{side}: the bar casts no shadow"); fly.Moved += Note; dock.Tick(); await Task.Delay(70); if (fly.Air is { IsVisible: true } part) Capture(part, Path.Combine(directory, $"dock-{side}-growing.png")); await Settle(); await Task.Delay(300); await Settle(); fly.Moved -= Note;
                    dock.TryGetFrame(out Rect back); Check(!fly.Away && fly.Air is { IsVisible: false } && Math.Abs(back.Left - home.Left) < 1.5 && Math.Abs(back.Top - home.Top) < 1.5, $"{side}: the bar opens it, back in its place ({back} of {home})"); Check(deep.Max() > .97 && deep.Zip(deep.Skip(1), (a, b) => b - a).All(step => step is > -.01 and < .4) && fly.Shadow.Strength == 0, $"{side}: the shadow deepens with the shelf and is handed over at once ({string.Join(' ', deep.Select(one => one.ToString("0.00")))})");
                    Check(Math.Abs((side == DockEdge.Top ? fly.Seat.Left + fly.Seat.Width / 2 - home.Left - home.Width / 2 : fly.Seat.Top + fly.Seat.Height / 2 - home.Top - home.Height / 2)) < 1.5, $"{side}: the bar stands at the middle of the shelf, wherever the pointer left");
                main.OpenLabWindow(); await Settle(); Check(!main.EdgeDockHoldsOpen(), $"{side}: the board does not hold the shelf open"); foreach (var board in Application.Current.Windows.OfType<LabWindow>().ToArray()) board.Close(); await Settle();
                // Opened by the pointer, which is gone again before the shelf has grown.
                dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); var inside = pointer; dock.Tick(); clock += TimeSpan.FromMilliseconds(60); dock.Tick(); bool opened = !dock.IsHidden; pointer = new(800 * unit, 800 * unit); dock.Tick(); clock += TimeSpan.FromMilliseconds(200); dock.Tick();
                Check(opened && dock.IsHidden, $"{side}: the edge answers in 60 ms, and a pointer that left at once closes it in 200 ms"); await Settle(); await Task.Delay(300); await Settle(); Check(fly.Away && fly.Now == fly.Seat, $"{side}: and it is the bar again");
                pointer = inside; dock.Tick(); clock += TimeSpan.FromMilliseconds(60); dock.Tick(); await Settle(); await Task.Delay(300); await Settle(); Check(!fly.Away, $"{side}: open once more");
                {
                    // What the taskbar sends the window in use when its button is pressed.
                    nint own = new System.Windows.Interop.WindowInteropHelper(main).Handle; void Taskbar() => SendMessage(own, 0x0112, 0xF020, 0); async Task Still() { await Settle(); await Task.Delay(300); await Settle(); }
                    Taskbar(); bool goes = dock.IsHidden && dock.IsAnimating && main.WindowState == WindowState.Normal; Taskbar(); bool goesOn = dock.IsHidden; await Still();
                    Check(goes && goesOn && dock.IsHidden && fly.Away && fly.Now == fly.Seat && main.WindowState == WindowState.Normal, $"{side}: the taskbar's button draws the open shelf back to the edge instead of minimising it");
                    Taskbar(); await Still(); Check(!dock.IsHidden && !fly.Away && main.WindowState == WindowState.Normal, $"{side}: pressed again, it comes out");
                    main.OpenSettings(); await Still(); Taskbar(); await Still(); dock.Tick(); await Still(); Check(dock.IsHidden && main.WindowState == WindowState.Normal, $"{side}: open settings do not call it out again"); dock.Reveal(); await Still(); main.CloseSettings(); await Still();
                    main.SetDockPinned(true); Taskbar(); await Still(); Check(main.WindowState == WindowState.Minimized, $"{side}: locked open, it is minimised like any window"); main.WindowState = WindowState.Normal; await Still(); main.SetDockPinned(false); await Still();
                    // Win+D minimises every window, but the bar stays on the screen.
                    pointer = new(800 * unit, 800 * unit); if (!dock.IsHidden) dock.Collapse(); await Still(); main.WindowState = WindowState.Minimized; await Still(); bool alone = dock.IsHidden && fly.Air is { IsVisible: true };
                    dock.Tick(); pointer = inside; dock.Tick(); clock += TimeSpan.FromMilliseconds(60); dock.Tick(); await Still(); dock.TryGetFrame(out Rect again);
                    Check(alone && !dock.IsHidden && !fly.Away && main.WindowState == WindowState.Normal && Math.Abs(again.Left - home.Left) < 1.5 && Math.Abs(again.Top - home.Top) < 1.5, $"{side}: minimised with all windows, the bar still opens the shelf ({alone}, {main.WindowState}, {again} of {home})");
                }
                {
                    // The lock and staying on top are two things: neither key moves the other.
                    void Press(System.Windows.Controls.Button key) => key.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); bool top = store.Settings.AlwaysOnTop; store.Settings.AlwaysOnTop = false;
                    Check(main.DockPinButton.IsVisible && main.AlwaysOnTopButton.IsVisible, $"{side}: docked, both keys are there"); Press(main.DockPinButton); Check(store.Settings.EdgeDockPinned && !store.Settings.AlwaysOnTop && !main.Topmost, $"{side}: the lock only keeps it open");
                    Press(main.AlwaysOnTopButton); Check(store.Settings.EdgeDockPinned && store.Settings.AlwaysOnTop && main.Topmost, $"{side}: on top as well, still locked"); Press(main.DockPinButton); Check(!store.Settings.EdgeDockPinned && store.Settings.AlwaysOnTop && main.Topmost, $"{side}: unlocked, still on top");
                    Press(main.AlwaysOnTopButton); Check(!store.Settings.EdgeDockPinned && !store.Settings.AlwaysOnTop && main.Topmost, $"{side}: with both off its strip still lies above other windows"); store.Settings.AlwaysOnTop = top; ToastMotion.Hide(main.Toast);
                }
                {
                    // The picture against the window it stands for: at the change-over nothing may move.
                    dock.Collapse(); await Task.Delay(1); fly = dock.Flight!; Rect full = dock.ShownFrame; var pane = Descendants<System.Windows.Shapes.Rectangle>(fly.Air!).Single(part => part.Fill is VisualBrush); var skin = (FrameworkElement)VisualTreeHelper.GetChild(main, 0);
                    if (!fly.Away) { Point stands = pane.PointToScreen(new Point()), real = skin.PointToScreen(new Point()); Check((stands - real).Length < 1, $"{side}: the picture lies exactly on the window ({stands}, {real})"); }
                    await Settle(); await Task.Delay(300); await Settle(); var spots = new List<Point>(); void Look() { if (pane.IsVisible) spots.Add(pane.PointToScreen(new Point())); } fly.Moved += Look; dock.Reveal(); await Settle(); await Task.Delay(300); await Settle(); fly.Moved -= Look; Check(spots.Count > 4 && spots.All(spot => (spot - spots[^1]).Length < .01), $"{side}: on the way the picture itself lies still ({spots.Count})");
                }
                {
                    // Dragged along the edge: rested, then drawn out of the open shelf, then into a corner.
                    bool held = true; dock.PressedOverride = () => held; double Mid(Rect part) => side == DockEdge.Top ? part.Left + part.Width / 2 : part.Top + part.Height / 2; Rect start = dock.ShownFrame;
                    dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); double at = Mid(fly.Seat); pointer = Edge(at); dock.Grab(); pointer = Edge(at + 90 * unit); dock.FollowHand(); Check(Math.Abs(Mid(fly.Now) - at - 90 * unit) < 1.5 && dock.IsHidden, $"{side}: the bar follows the hand");
                    held = false; dock.FollowHand(); await Settle(); Check(dock.ShownFrame == start && Math.Abs(Mid(fly.Seat) - at - 90 * unit) < 2, $"{side}: and the shelf's own place stays");
                    async Task Rested() { await Settle(); await Task.Delay(300); await Settle(); } async Task Touch() { pointer = new(800 * unit, 800 * unit); dock.Tick(); pointer = Edge(Mid(fly.Seat)); dock.Tick(); clock += TimeSpan.FromMilliseconds(60); dock.Tick(); await Rested(); dock.Tick(); }
                    dock.Tick(); clock += TimeSpan.FromMilliseconds(300); dock.Tick(); Check(dock.IsHidden, $"{side}: let go, it does not open under the resting pointer"); await Touch();
                    dock.TryGetFrame(out back); Check(!dock.IsHidden && (back.TopLeft - start.TopLeft).Length < 2, $"{side}: touched again, the shelf opens where it was docked ({back} of {start})");
                    held = true; pointer = Edge(at + 90 * unit); dock.Grab(); pointer = Edge(at); dock.FollowHand(); Check(dock.IsHidden, $"{side}: pressed and moved at its place on the open shelf, the bar comes out again"); await Rested(); dock.FollowHand(); held = false; dock.FollowHand(); Check(Math.Abs(Mid(fly.Seat) - at) < 2 && dock.ShownFrame == start, $"{side}: and goes back by itself");
                    // Far from the shelf: the bar is still what opens it, still there to be taken, and the way over does not close it.
                    double end = (side == DockEdge.Top ? 1600 : 900) * unit; held = true; pointer = Edge(Mid(fly.Seat)); dock.Grab(); pointer = Edge(end + 500); dock.FollowHand(); held = false; dock.FollowHand(); Rect corner = fly.Seat; Check(screen.Contains(corner) && !start.Contains(corner) && Math.Abs(Mid(corner) - end) < 80 * unit && dock.ShownFrame == start, $"{side}: the bar goes to the far corner alone ({corner})"); await Touch();
                    clock += TimeSpan.FromMilliseconds(500); dock.Tick(); clock += TimeSpan.FromMilliseconds(500); dock.Tick(); Check(!dock.IsHidden && dock.HandleShown, $"{side}: open, with the pointer still on the bar, it stays, and so does the bar");
                    pointer = Edge((Mid(corner) + (side == DockEdge.Top ? start.Right : start.Bottom)) / 2); dock.Tick(); clock += TimeSpan.FromMilliseconds(500); dock.Tick(); Check(!dock.IsHidden, $"{side}: nor does it close on the way over"); pointer = new(start.Left + start.Width / 2, start.Top + start.Height / 2); dock.Tick(); pointer = new(800 * unit, 890 * unit); if (start.Contains(pointer)) pointer = new(1590 * unit, 890 * unit); dock.Tick(); clock += TimeSpan.FromMilliseconds(200); dock.Tick(); Check(dock.IsHidden && !dock.HandleShown, $"{side}: left, it closes"); await Rested(); Check((fly.Seat.TopLeft - corner.TopLeft).Length < 2, $"{side}: into the bar in its corner");
                    // Docked again somewhere else on this edge.
                    dock.Undock(); await Settle(); if (side == DockEdge.Top) main.Left = 40; else main.Top = 30; await Settle(); dock.EvaluateDrop(); await Rested(); Rect moved = dock.ShownFrame; dock.Collapse(); await Rested(); Check((moved.TopLeft - start.TopLeft).Length > 20 && (fly.Seat.TopLeft - corner.TopLeft).Length < 2, $"{side}: docked elsewhere, the bar is still where it was put ({moved}, {fly.Seat})");
                    var kept = PanelTuning.Load(store.DirectoryPath); Check((side == DockEdge.Top ? kept.BarTop : kept.BarSide) is > .8, $"{side}: and after a restart");
                    pointer = new(800 * unit, 890 * unit); dock.Undock(); await Settle(); main.Left = x; main.Top = y; await Settle(); main.ChoosePanelTuning(look with { Dock = "Grow" }); dock.EvaluateDrop(); await Rested(); dock.PressedOverride = null; Check(!dock.HandleShown, $"{side}: with the bar inside the shelf there is no second one");
                }
                Check(way.Count > 4 && way.Zip(way.Skip(1), (a, b) => b.Width * b.Height - a.Width * a.Height).All(more => more >= -1), $"{side}: it only grows on the way ({way.Count})");
                    dock.Collapse(); await Task.Delay(120); dock.Reveal(); await Settle(); await Task.Delay(300); await Settle(); dock.TryGetFrame(out back); Check(!fly.Away && !dock.IsAnimating && Math.Abs(back.Left - home.Left) < 1.5 && Math.Abs(back.Top - home.Top) < 1.5, $"{side}: turned round on the way it is whole again");
                    dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); main.ChoosePanelTuning(look with { Dock = "Drawer" }); await Settle(); dock.TryGetFrame(out back); Check(!fly.Away && !dock.IsHidden && Math.Abs(back.Left - home.Left) < 1.5, $"{side}: another look on the board brings it back first");
                    dock.Collapse(); await Task.Delay(700); await Settle(); dock.TryGetFrame(out gone); Rect left = Rect.Intersect(gone, screen); Check(dock.IsHidden && Math.Abs(Math.Min(left.Width, left.Height) - Math.Round(4 * unit)) < 1.5, $"{side}: the drawer leaves its strip ({left})");
                    dock.Reveal(); await Task.Delay(700); await Settle(); dock.TryGetFrame(out back); Check(Math.Abs(back.Left - home.Left) < 1.5 && Math.Abs(back.Top - home.Top) < 1.5 && LiveRows().All(row => row.RenderTransform.Value.IsIdentity), $"{side}: and comes back with its records in place");
                    main.ChoosePanelTuning(look with { Dock = "Grow" }); dock.Collapse(); await Settle(); await Task.Delay(300); await Settle(); dock.Undock(); await Settle(); dock.TryGetFrame(out back); Check(!dock.IsDocked && fly.Air is not { IsVisible: true } && screen.IntersectsWith(back), $"{side}: undocked while away it is an ordinary window in view"); pointer = new(800 * unit, 300 * unit);
                }
                {
                    DockStream.Allowed = true; async Task Rested() { await Settle(); await Task.Delay(400); await Settle(); } Rect Window() { dock.TryGetFrame(out Rect at); return at; } main.ChoosePanelTuning(look with { Dock = "Grow" });
                    foreach (var (side, x, y) in new[] { (DockEdge.Left, 0d, 100d), (DockEdge.Right, 1600 - main.ActualWidth, 100d), (DockEdge.Top, 300d, 0d) })
                    {
                        dock.Undock(); await Settle(); main.Left = x; main.Top = y; await Settle(); dock.EvaluateDrop(); await Rested(); Rect home = dock.ShownFrame; dock.Collapse(); await Task.Delay(130); var fly = dock.Flight!; var stream = fly.Stream;
                        Check(stream is not null && fly is { Streaming: true, Running: true, Away: true } && stream.InPlace && stream.ShadowInPlace && fly.Air is not { IsVisible: true } && !Window().IntersectsWith(screen), $"{side}: the compositor carries it, no clear window is drawn on the way ({DockStream.Trouble})"); if (stream is null) break;
                        await Rested(); Check(fly is { Streaming: false, Away: true, Running: false } && !stream.InPlace && !stream.ShadowInPlace && fly.Air is { IsVisible: true } && fly.Now == fly.Seat, $"{side}: at rest it is the bar again, and the compositor has nothing in view");
                        dock.Reveal(); await Task.Delay(130); Check(fly is { Streaming: true, Away: true } && stream.InPlace && fly.Air is { IsVisible: false }, $"{side}: and out again"); await Rested(); Check(fly is { Streaming: false, Away: false } && !stream.InPlace && !stream.ShadowInPlace && (Window().TopLeft - home.TopLeft).Length < 1.5, $"{side}: the window stands in its place ({Window()} of {home})");
                        dock.Collapse(); await Task.Delay(110); dock.Reveal(); await Rested(); Check(fly is { Streaming: false, Away: false, Running: false } && !stream.InPlace && (Window().TopLeft - home.TopLeft).Length < 1.5, $"{side}: turned round on the way"); dock.Collapse(); dock.Reveal(); await Rested(); Check(!fly.Away && !stream.InPlace && !stream.ShadowInPlace && (Window().TopLeft - home.TopLeft).Length < 1.5, $"{side}: turned round before it left");
                        dock.Collapse(); await Task.Delay(110); dock.Undock(); await Rested(); Check(!dock.IsDocked && !stream.InPlace && !stream.ShadowInPlace && fly.Air is not { IsVisible: true } && screen.IntersectsWith(Window()), $"{side}: let go on the way, nothing of the picture is left behind");
                    }
                }
                store.Settings.EdgeDockEnabled = allowed; dock.Clock = () => DateTime.UtcNow; dock.AutoTick = true; dock.MonitorsOverride = null; dock.CursorOverride = null; dock.AnimateOverride = null; main.ChoosePanelTuning(look); main.Left = atX; main.Top = atY; ToastMotion.Hide(main.Toast); await Settle();
            }
            Check(checks.Count > 30, "Everything here was really looked at");
        }
        catch (Exception exception) { error = exception.Message + "\n" + exception.StackTrace; }
        if (failed.Count > 0) error = string.Join("\n", failed.Select(name => "FAILED " + name)) + "\n" + error;
        File.WriteAllText(Path.Combine(directory, "flight-results.json"), JsonSerializer.Serialize(new { passed = error is null, checks, error }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        try { shelf?.Quit(); } catch (InvalidOperationException) { }
        Application.Current.Shutdown(error is null ? 0 : 1);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
