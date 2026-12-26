using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Frame-by-frame check of the type filter crossfade. Every switch between two
/// record types is recorded at the start of each rendered frame: what each visible
/// row shows, the outgoing row copies, and the empty-state panel. A switch fails
/// when something appears or disappears at full strength in one frame, moves, or
/// does not settle.
/// </summary>
internal static class TypeFilterTransitionTests
{
    private static readonly string[] Filters = { HistoryTypeFilter.All, HistoryTypeFilter.Text, HistoryTypeFilter.File, HistoryTypeFilter.Image };
    private const double Full = .99;

    private sealed record RowFrame(Guid Id, double Y, double Opacity, double Shift);
    private sealed record Frame(double Ms, List<RowFrame> Rows, int Ghosts, double GhostMax, bool ListShown, double EmptyOpacity, bool EmptyShown);

    internal static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var defects = new List<string>(); var transitions = new List<object>(); string? error = null;
        try
        {
            if (!MotionPolicy.Allows(MotionDomain.ListLayout)) throw new InvalidOperationException("List motion is disabled on this machine (client-area animation off or high contrast)");
            await RunFixtureAsync(directory, "mixed", images: true, scrolled: false, defects, transitions);
            await RunFixtureAsync(directory, "no-images", images: false, scrolled: false, defects, transitions);
            await RunFixtureAsync(directory, "scrolled", images: true, scrolled: true, defects, transitions);
            await RunFixtureAsync(directory, "searching", images: true, scrolled: false, defects, transitions, query: "0");
        }
        catch (Exception ex) { error = ex.ToString(); }
        bool passed = error is null && defects.Count == 0;
        File.WriteAllText(Path.Combine(directory, "type-filter-transition-results.json"), JsonSerializer.Serialize(
            new { passed, defectCount = defects.Count, defects, error, transitions }, new JsonSerializerOptions { WriteIndented = true }));
        Application.Current.Shutdown(passed ? 0 : 1);
    }

    private static async Task RunFixtureAsync(string root, string name, bool images, bool scrolled, List<string> defects, List<object> transitions, string? query = null)
    {
        string data = Path.Combine(root, name);
        Directory.CreateDirectory(data);
        var store = new HistoryStore(data);
        var items = new List<ClipItem>();
        for (int index = 0; index < 24; index++)
        {
            int kind = index % 4;
            var item = kind switch
            {
                1 => new ClipItem { Kind = ClipKind.File, Title = $"文件 {index:D2}", FilePaths = new() { Path.Combine(data, $"file-{index}.txt") } },
                3 when images => new ClipItem { Kind = ClipKind.Image, Title = $"图片 {index:D2}", ImagePath = CreateImage(data, index) },
                _ => new ClipItem { Kind = ClipKind.Text, Title = $"文字 {index:D2}", Text = $"文字记录 {index:D2}" }
            };
            item.CreatedAt = DateTimeOffset.Now.AddMinutes(-index);
            items.Add(item);
        }
        foreach (ClipItem item in Enumerable.Reverse(items)) store.Add(item);
        var window = new MainWindow(store, demo: true) { Width = 760, Height = 640, Left = -12000, Top = -12000, ShowActivated = false, ShowInTaskbar = false,
            SuppressApplicationShutdownForDiagnostics = true };
        try
        {
            window.Show();
            await Idle();
            var list = (HistoryListBox)window.FindName("HistoryList");
            var exits = (Canvas)window.FindName("HistoryExitLayer");
            var historyBorder = (FrameworkElement)window.FindName("HistoryBorder");
            var empty = (FrameworkElement)window.FindName("EmptyPanel");
            if (query is not null)
            {
                ((TextBox)window.FindName("SearchBox")).Text = query;
                await window.PendingSearch; await Task.Delay(300); await Idle();
            }
            Button Button(string filter) => (Button)window.FindName(filter switch
            {
                HistoryTypeFilter.Text => "FilterTextButton", HistoryTypeFilter.File => "FilterFileButton",
                HistoryTypeFilter.Image => "FilterImageButton", _ => "FilterAllButton"
            });
            void Click(string filter) => Button(filter).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            foreach (string from in Filters)
            foreach (string to in Filters)
            {
                if (from == to) continue;
                if (scrolled && from != HistoryTypeFilter.All) continue;
                // Settle on the source type without measuring it.
                if (HistoryTypeFilter.Normalize(store.Settings.HistoryTypeFilter) != from) Click(from);
                await Task.Delay(900); await window.PendingSearch; await Task.Delay(400); await Idle();
                if (scrolled) { ScrollViewer? scroll = Find<ScrollViewer>(list); scroll?.ScrollToVerticalOffset(260); await Task.Delay(400); await Idle(); }
                string label = $"{name}: {Label(from)} → {Label(to)}";
                Frame before = Sample(list, exits, historyBorder, empty, 0);
                var frames = new List<Frame>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // A search result arrives between frames, and the list transition then
                // starts inside the next frame's own handler, possibly after this one.
                // That frame is drawn after the transition has started, so skip the
                // sample rather than record the state before it.
                EventHandler handler = (_, _) =>
                {
                    if (!window.ListTransitionStartPending) frames.Add(Sample(list, exits, historyBorder, empty, clock.Elapsed.TotalMilliseconds));
                };
                // Subscribe after the click so the sample runs after the list
                // transition's own frame handler, i.e. sees what this frame draws.
                Click(to);
                CompositionTarget.Rendering += handler;
                await Task.Delay(700);
                CompositionTarget.Rendering -= handler;
                await Task.Delay(300); await Idle();
                Frame after = Sample(list, exits, historyBorder, empty, clock.Elapsed.TotalMilliseconds);
                var found = Analyze(before, frames, after);
                foreach (string defect in found) defects.Add(label + " — " + defect);
                transitions.Add(new
                {
                    transition = label, frames = frames.Count, beforeRows = before.Rows.Count, afterRows = after.Rows.Count,
                    defects = found,
                    trace = frames.Take(12).Select(frame => new
                    {
                        ms = Math.Round(frame.Ms, 1), ghosts = frame.Ghosts, ghostMax = Math.Round(frame.GhostMax, 3),
                        listShown = frame.ListShown, empty = frame.EmptyShown ? Math.Round(frame.EmptyOpacity, 3) : 0,
                        rows = string.Join(" ", frame.Rows.Select(row => $"{row.Opacity:0.00}{(Math.Abs(row.Shift) > .01 ? $"@{row.Shift:0}" : "")}"))
                    })
                });
            }

            // Rapid switching must still end fully settled.
            Click(HistoryTypeFilter.All); await Task.Delay(900); await Idle();
            foreach (string filter in new[] { HistoryTypeFilter.Image, HistoryTypeFilter.Text, HistoryTypeFilter.File, HistoryTypeFilter.All, HistoryTypeFilter.Text })
            { Click(filter); await Task.Delay(40); }
            await Task.Delay(1000); await Idle();
            Frame settled = Sample(list, exits, historyBorder, empty, 0);
            if (settled.Rows.Any(row => row.Opacity < Full || Math.Abs(row.Shift) > .01) || settled.Ghosts > 0)
                defects.Add($"{name}: rapid switching leaves rows faded or offset, or outgoing copies behind");
        }
        finally { window.Quit(); await Task.Delay(300); MotionDriver.Current.CancelAll(); await Idle(); }
    }

    private static List<string> Analyze(Frame before, List<Frame> frames, Frame after)
    {
        var found = new List<string>();
        if (frames.Count < 3) { found.Add($"only {frames.Count} frames rendered"); return found; }
        var oldPlace = before.Rows.ToDictionary(row => row.Id, row => row.Y);
        var firstSeen = new Dictionary<Guid, RowFrame>();
        var lastOpacity = new Dictionary<Guid, double>();
        var dropped = new HashSet<Guid>();
        bool anyNew = false;
        foreach (Frame frame in frames)
        {
            foreach (RowFrame row in frame.Rows)
            {
                if (Math.Abs(row.Shift) > .5) found.Add($"row {Short(row.Id)} moves ({row.Shift:0.#} DIP) during a crossfade");
                bool stays = oldPlace.TryGetValue(row.Id, out double y) && Math.Abs(y - row.Y) < .5;
                if (!firstSeen.ContainsKey(row.Id))
                {
                    firstSeen[row.Id] = row;
                    if (!stays) anyNew = true;
                    if (!stays && row.Opacity >= Full)
                        found.Add($"row {Short(row.Id)} appears at full opacity in one frame (at {frame.Ms:0} ms)");
                }
                if (lastOpacity.TryGetValue(row.Id, out double previous) && row.Opacity < previous - .02 && dropped.Add(row.Id))
                    found.Add($"row {Short(row.Id)} flashes: opacity falls from {previous:0.00} to {row.Opacity:0.00} at {frame.Ms:0} ms");
                lastOpacity[row.Id] = row.Opacity;
            }
        }
        // The outgoing list must leave gradually: if any previous row is replaced,
        // a copy of it has to be on screen and fading, not gone at once.
        bool replaced = before.Rows.Any(row => !after.Rows.Any(next => next.Id == row.Id && Math.Abs(next.Y - row.Y) < .5));
        if (before.ListShown && replaced)
        {
            Frame first = frames[0], early = frames[Math.Min(2, frames.Count - 1)];
            if (!(early.ListShown && early.Ghosts > 0 && early.GhostMax > .3) && !(first.ListShown && first.Ghosts > 0 && first.GhostMax > .3))
                found.Add("the previous rows vanish at once instead of fading out");
        }
        // The empty-state panel crossfades with the list like any other content.
        Frame? emptyFirst = frames.FirstOrDefault(frame => frame.EmptyShown);
        if (!before.EmptyShown && emptyFirst is not null && emptyFirst.EmptyOpacity >= Full)
            found.Add($"the empty-state message appears at full strength in one frame (at {emptyFirst.Ms:0} ms)");
        if (before.EmptyShown && after.ListShown)
        {
            Frame? lastEmpty = frames.LastOrDefault(frame => frame.EmptyShown);
            if (lastEmpty is null || lastEmpty.EmptyOpacity >= Full)
                found.Add("the empty-state message disappears at once instead of fading out");
        }
        if (after.Rows.Any(row => row.Opacity < Full || Math.Abs(row.Shift) > .01)) found.Add("rows do not settle at full opacity in place");
        if (after.Ghosts > 0) found.Add("outgoing row copies remain after the transition");
        if (after.EmptyShown && after.EmptyOpacity < Full) found.Add("the empty-state message does not settle at full opacity");
        if (!after.EmptyShown && after.Rows.Count == 0) found.Add("nothing is shown after the transition");
        _ = anyNew;
        return found.Distinct().ToList();
    }

    private static Frame Sample(ListBox list, Canvas exits, FrameworkElement historyBorder, FrameworkElement empty, double ms)
    {
        var rows = new List<RowFrame>();
        bool shown = historyBorder.IsVisible;
        // What the user sees is the row's opacity times its panel's opacity.
        double panel = historyBorder.Opacity;
        if (shown)
        {
            double viewport = list.ActualHeight;
            foreach (ListBoxItem row in Descendants<ListBoxItem>(list))
            {
                if (row.DataContext is not ClipItem item || !row.IsVisible) continue;
                double shift = row.RenderTransform is TranslateTransform t ? t.Y : 0;
                double y;
                try { y = row.TranslatePoint(new Point(), list).Y - shift; } catch (InvalidOperationException) { continue; }
                if (y + row.ActualHeight <= 0 || y >= viewport) continue;
                rows.Add(new RowFrame(item.Id, Math.Round(y, 2), row.Opacity * panel, shift));
            }
            rows.Sort((left, right) => left.Y.CompareTo(right.Y));
        }
        var ghosts = shown ? exits.Children.OfType<Image>().ToList() : new List<Image>();
        return new Frame(ms, rows, ghosts.Count, ghosts.Count == 0 ? 0 : ghosts.Max(image => image.Opacity) * panel, shown,
            empty.Opacity, empty.IsVisible);
    }

    private static string Label(string filter) => filter switch
    {
        HistoryTypeFilter.Text => "文字", HistoryTypeFilter.File => "文件", HistoryTypeFilter.Image => "图片", _ => "全部"
    };

    private static string Short(Guid id) => id.ToString("N")[..6];

    private static string CreateImage(string directory, int index)
    {
        string path = Path.Combine(directory, $"image-{index:D2}.png");
        const int width = 160, height = 120;
        var pixels = new byte[width * height * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            int pixel = offset / 4, x = pixel % width, y = pixel / width;
            pixels[offset] = (byte)(x * 2 + index * 20); pixels[offset + 1] = (byte)(y * 2); pixels[offset + 2] = (byte)(index * 40); pixels[offset + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
        return path;
    }

    private static async Task Idle() => await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static T? Find<T>(DependencyObject root) where T : DependencyObject => Descendants<T>(root).FirstOrDefault();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }
}
