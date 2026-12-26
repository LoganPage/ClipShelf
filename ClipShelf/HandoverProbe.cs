using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Run by hand on a real desktop, never with the other tests: films the changes between a flying picture and its window on a white ground,
/// one row and one column of the screen, frame by frame, with made-up records.
/// </summary>
internal static class HandoverProbe
{
    internal static async Task RunAsync(string directory, bool dockOnly = false)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory); string? error = null; Window? ground = null; MainWindow? main = null;
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]); var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false; store.Settings.PanelStyle = PanelStyle.Quiet; store.Settings.Theme = "Light"; store.Settings.AlwaysOnTop = true; store.Settings.EdgeDockEnabled = true;
            ThemeManager.Apply(store.Settings); DemoContent.Add(store); var work = SystemParameters.WorkArea;
            ground = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.White, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Left = work.Left, Top = work.Top, Width = work.Width, Height = work.Height }; ground.Show();
            main = new MainWindow(store, true) { SuppressApplicationShutdownForDiagnostics = true, Topmost = true }; main.Show(); main.Width = 420; main.Height = 560; main.Left = work.Left + 500; main.Top = work.Top + 200; main.Activate(); await Task.Delay(900);
            double unit = VisualTreeHelper.GetDpi(main).DpiScaleX; int wide = (int)(work.Width * unit), high = (int)(work.Height * unit);
            if (!dockOnly) using (var film = new Film(directory, "preview", (int)(work.Left * unit), (int)(work.Top * unit), wide, high, (int)(high * .52), (int)(wide * .5)))
            {
                for (int turn = 0; turn < 4; turn++) {
                main.OpenDocumentPreview(1); var sheet = main.OwnedWindows.OfType<PreviewWindow>().Single(); sheet.Flight!.Moved += () => film.Note($"p {sheet.Flight.Progress:0.000}"); await Until(() => sheet.Flight is { Landed: true }); film.Note("landed"); await Task.Delay(700);
                GetWindowRect(new WindowInteropHelper(sheet).Handle, out var at); film.Note($"rect {at.Left} {at.Top} {at.Right} {at.Bottom}"); film.Note("close"); sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); film.Note("gone"); await Task.Delay(300); }
            }
            var dock = main.EdgeDock!; main.ChoosePanelTuning(main.Tuning with { Dock = "Grow" }); Point pointer = new(work.Left * unit + 300, 300); dock.CursorOverride = () => pointer; dock.AutoTick = false; main.Left = work.Right - main.ActualWidth; await Task.Delay(300);
            if (dock.EvaluateDrop() != DockEdge.Right) throw new InvalidOperationException("not docked"); await Task.Delay(900); Rect home = dock.ShownFrame;
            if (dockOnly)
            {
                var said = new List<string>(); using var beat = new ScreenBeat((int)(home.Left + 40), (int)(home.Top + 40));
                double quiet = ScreenBeat.Now; await Task.Delay(400); said.Add("still: " + beat.Between(quiet, ScreenBeat.Now));
                // Every picture of the screen, at points just outside the shelf's edge: only its shadow is there.
                beat.Look = ((int)home.Left - 64, (int)(home.Top + home.Height * .6)); DockStream.Allowed = true;
                { for (int turn = 0; turn < 3; turn++) foreach (bool close in new[] { true, false }) {
                    double from = ScreenBeat.Now; if (close) dock.Collapse(); else { dock.Reveal(); main.Activate(); } await Until(() => dock.Flight is { Running: false } fly && fly.Away == close); double to = ScreenBeat.Now; await Task.Delay(close ? 200 : 330); said.Add($"{(close ? "close" : "open")}: " + beat.Between(from, to));
                    lock (beat.Beats) { var seen = beat.Seen.Where(one => close ? one.At >= from && one.At <= from + 140 : one.At >= to - 60 && one.At <= to + 190).ToArray(); string last = ""; foreach (var one in seen) { string now = $"{one.Line[60]},{one.Line[44]},{one.Line[14]}"; if (now != last) said.Add($"      {one.At - (close ? from : to),6:0.0}  {now}"); last = now; } } } }
                File.WriteAllLines(Path.Combine(directory, "beat.txt"), said);
            }
            if (!dockOnly) using (var film = new Film(directory, "dock", (int)(work.Left * unit), (int)(work.Top * unit), wide, high, (int)(home.Top + home.Height * .6), (int)(home.Left + home.Width / 2)))
            {
                film.Note($"rect {home.Left} {home.Top} {home.Right} {home.Bottom}"); for (int turn = 0; turn < 3; turn++) { film.Note("close"); dock.Collapse(); await Task.Delay(900); film.Note("open"); dock.Reveal(); main.Activate(); await Until(() => dock.Flight is { Away: false }); film.Note("landed"); await Task.Delay(700); }
            }
        }
        catch (Exception caught) { error = caught.ToString(); }
        finally { try { main?.Quit(); } catch (InvalidOperationException) { } ground?.Close(); }
        File.WriteAllText(Path.Combine(directory, "handover.txt"), error ?? "done"); Application.Current.Shutdown(error is null ? 0 : 1);
    }

    /// <summary>Films categories of the settings closing: the strip with their signs, every picture the screen shows.</summary>
    internal static async Task FoldAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory); string? error = null; MainWindow? main = null;
        static IEnumerable<T> Parts<T>(DependencyObject root) where T : DependencyObject { for (int at = 0; at < VisualTreeHelper.GetChildrenCount(root); at++) { var child = VisualTreeHelper.GetChild(root, at); if (child is T part) yield return part; foreach (var inner in Parts<T>(child)) yield return inner; } }
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]); var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false; store.Settings.PanelStyle = PanelStyle.Quiet; store.Settings.Theme = "Light"; ThemeManager.Apply(store.Settings); DemoContent.Add(store); var work = SystemParameters.WorkArea;
            main = new MainWindow(store, true) { SuppressApplicationShutdownForDiagnostics = true, Topmost = true }; main.Show(); main.Width = 420; main.Left = work.Left + 500; main.Top = work.Top + 40; main.Height = 420; await Task.Delay(500);
            main.OpenSettings(); await Task.Delay(700); var panel = Parts<SettingsPanel>(main).First(); var glass = Parts<GlassHeader>(panel).First(); var scroller = Parts<SmoothScrollViewer>(panel).First(part => part.Name == "SettingsScroller");
            System.Windows.Controls.Button Head(string title) => Parts<System.Windows.Controls.Button>(panel).First(part => part.IsVisible && System.Windows.Automation.AutomationProperties.GetName(part) == title);
            using var output = new BinaryWriter(new BufferedStream(File.Create(Path.Combine(directory, "fold.film")), 1 << 24)); var notes = new List<string>();
            foreach (var (name, tall, clear) in new[] { ("short", 420d, false), ("short-noglass", 420d, true), ("middle", 640d, false), ("tall", Math.Min(1000, work.Height - 60), false) }) foreach (string title in new[] { "外观", "互传与同步" }) for (int turn = 0; turn < 2; turn++)
            {
                main.Height = tall; glass.Opacity = 1; foreach (UIElement part in glass.Children) part.Visibility = clear ? Visibility.Collapsed : Visibility.Visible;
                panel.ShowPage(title); await Task.Delay(350); scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + Head(title).TranslatePoint(new Point(), scroller).Y - 90)); await Task.Delay(200);
                GetWindowRect(new WindowInteropHelper(main).Handle, out var at); double unit = VisualTreeHelper.GetDpi(main).DpiScaleX; int x = (int)Head(title).PointToScreen(new Point(4, 0)).X, wide = (int)(28 * unit), high = at.Bottom - at.Top; bool done = false; var pictures = new List<(double At, byte[] Line)>(); var ticks = new List<double>(); var clock = Stopwatch.StartNew();
                var thread = new Thread(() =>
                {
                    nint screen = GetDC(0), memory = CreateCompatibleDC(screen); var head = new Head { Size = 40, Width = wide, Height = -high, Planes = 1, Bits = 32 }; nint bitmap = CreateDIBSection(memory, ref head, 0, out nint bits, 0, 0), old = SelectObject(memory, bitmap); var pixels = new byte[wide * high * 4];
                    while (!Volatile.Read(ref done)) { _ = DwmFlush(); BitBlt(memory, 0, 0, wide, high, screen, x, at.Top, 0x00CC0020); GdiFlush(); Marshal.Copy(bits, pixels, 0, pixels.Length); var green = new byte[high]; for (int row = 0; row < high; row++) { int least = 255; for (int column = 0; column < wide; column++) least = Math.Min(least, pixels[(row * wide + column) * 4 + 1]); green[row] = (byte)least; } pictures.Add((clock.Elapsed.TotalMilliseconds, green)); }
                    SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen);
                }) { IsBackground = true }; if (turn == 0) thread.Start(); /* the second time only the app's own pace, without a recorder that may slow it */ EventHandler tick = (_, _) => ticks.Add(clock.Elapsed.TotalMilliseconds); CompositionTarget.Rendering += tick; await Task.Delay(60); double pressed = clock.Elapsed.TotalMilliseconds;
                Head(title).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(500); CompositionTarget.Rendering -= tick; Volatile.Write(ref done, true); if (turn == 0) thread.Join(2000);
                notes.Add($"{name}|{title}|{turn}|{high}|{pictures.Count}|{pressed:0.0}|{string.Join(" ", ticks.Select(time => time.ToString("0.0")))}"); foreach (var (time, line) in pictures) { output.Write(time); output.Write(line); }
            }
            File.WriteAllLines(Path.Combine(directory, "fold.notes"), notes);
        }
        catch (Exception caught) { error = caught.ToString(); }
        finally { main?.Close(); }
        File.WriteAllText(Path.Combine(directory, "handover.txt"), error ?? "done"); Application.Current.Shutdown(error is null ? 0 : 1);
    }

    /// <summary>Films a preview going from record to record, first one at a time, then pressed quickly.</summary>
    internal static async Task TurnAsync(string directory, bool look)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory); string? error = null; Window? ground = null;
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]); ThemeManager.Apply(new AppSettings { Theme = "Light" }); var items = SwitchTests.Mixed(directory); var work = SystemParameters.WorkArea;
            ground = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.White, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Left = work.Left, Top = work.Top, Width = work.Width, Height = work.Height }; ground.Show();
            using var cache = new PreviewCacheService(Path.Combine(directory, "cache")); var sheet = new PreviewWindow(items, 0, cache, true) { Owner = ground, RowOnScreen = () => new Rect(work.Left + 100, work.Top + 200, 380, 44) }; sheet.Show(); await Task.Delay(1500);
            double unit = VisualTreeHelper.GetDpi(sheet).DpiScaleX; int wide = (int)(work.Width * unit), high = (int)(work.Height * unit); GetWindowRect(new WindowInteropHelper(sheet).Handle, out var first);
            using (var film = new Film(directory, "turn", (int)(work.Left * unit), (int)(work.Top * unit), wide, high, (first.Top + first.Bottom) / 2 - (int)(work.Top * unit) - 40, 0))
            {
                int going = 0, seen = 0; Bounds place = first; void Look(string name) { if (look) Grab(place, Path.Combine(directory, name)); } string stood = ""; void Watch(object? s, EventArgs e) { if (going != seen && sheet.Glide is { Covering: true, Moving: false }) { seen = going; Look($"{going}-covered.png"); } string now = $"{sheet.Glide?.Covering} {sheet.Glide?.Moving} {sheet.ShowsCurrent}"; if (now != stood) film.Note("state " + now); stood = now; }
                CompositionTarget.Rendering += Watch; film.Note("glide " + (sheet.Glide is not null) + " " + PreviewGlide.Trouble);
                for (int step = 1; step < items.Length; step++) { var item = items[step]; GetWindowRect(new WindowInteropHelper(sheet).Handle, out place); Look($"{step}-before.png"); going = step; await Task.Delay(60); film.Note($"turn {step} {item.Title}"); sheet.NavigateFile(1); await Task.Delay(1000); GetWindowRect(new WindowInteropHelper(sheet).Handle, out var at); film.Note($"rest {at.Left} {at.Top} {at.Right} {at.Bottom}"); await Task.Delay(100); }
                film.Note("quick"); for (int step = 1; step < items.Length; step++) { film.Note("press"); sheet.NavigateFile(-1); await Task.Delay(90); } await Task.Delay(1200); film.Note("end"); CompositionTarget.Rendering -= Watch;
            }
            sheet.Close(); await sheet.Cleanup.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception caught) { error = caught.ToString(); }
        finally { ground?.Close(); }
        File.WriteAllText(Path.Combine(directory, "handover.txt"), error ?? "done"); Application.Current.Shutdown(error is null ? 0 : 1);
    }

    private static void Grab(Bounds at, string path)
    {
        int wide = at.Right - at.Left, high = at.Bottom - at.Top; nint screen = GetDC(0), memory = CreateCompatibleDC(screen); var head = new Head { Size = 40, Width = wide, Height = -high, Planes = 1, Bits = 32 }; nint bitmap = CreateDIBSection(memory, ref head, 0, out nint bits, 0, 0), old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, wide, high, screen, at.Left, at.Top, 0x00CC0020); GdiFlush(); var pixels = new byte[wide * high * 4]; Marshal.Copy(bits, pixels, 0, pixels.Length); SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(wide, high, 96, 96, PixelFormats.Bgr32, null, pixels, wide * 4))); using var file = File.Create(path); png.Save(file);
    }

    private static async Task Until(Func<bool> done) { var watch = Stopwatch.StartNew(); while (!done() && watch.ElapsedMilliseconds < 4000) await Task.Delay(2); }

    private sealed class Film : IDisposable
    {
        private readonly List<(double At, string Words)> notes = new(); private readonly Stopwatch clock = Stopwatch.StartNew(); private readonly Thread thread; private volatile bool done; private readonly string path;
        internal Film(string directory, string name, int left, int top, int wide, int high, int row, int column)
        {
            path = Path.Combine(directory, name); File.WriteAllText(path + ".size", $"{left} {top} {wide} {high} {row} {column}");
            thread = new Thread(() =>
            {
                nint screen = GetDC(0), memory = CreateCompatibleDC(screen); var head = new Head { Size = 40, Width = wide + high, Height = -1, Planes = 1, Bits = 32 }; nint bitmap = CreateDIBSection(memory, ref head, 0, out nint bits, 0, 0), old = SelectObject(memory, bitmap); var line = new byte[(wide + high) * 4];
                using var output = new BinaryWriter(new BufferedStream(File.Create(path + ".film"), 1 << 24));
                while (!done) { _ = DwmFlush(); BitBlt(memory, 0, 0, wide, 1, screen, left, top + row, 0x00CC0020);  GdiFlush(); Marshal.Copy(bits, line, 0, line.Length); output.Write(clock.Elapsed.TotalMilliseconds); for (int at = 1; at < wide * 4; at += 4) output.Write(line[at]); }
                SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen);
            }) { IsBackground = true }; thread.Start();
        }
        internal void Note(string words) => notes.Add((clock.Elapsed.TotalMilliseconds, words));
        public void Dispose() { done = true; thread.Join(2000); File.WriteAllLines(path + ".notes", notes.Select(note => $"{note.At:0.0} {note.Words}")); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Head { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint context, ref Head head, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint context, nint item);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint mode);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint context);
}
