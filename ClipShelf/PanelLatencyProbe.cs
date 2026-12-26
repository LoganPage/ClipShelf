using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// How long a click holds the panel's UI thread, and how even the frames after it are. Runs on made-up records.
/// Callback gaps are not displayed frames; compare runs on the same machine only.
/// </summary>
internal static class PanelLatencyProbe
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory);
        var results = new Dictionary<string, object>(); string? error = null; MainWindow? main = null;
        try
        {
            RuntimeFeatureSwitches.ClassicFixture = false; RuntimeFeatureSwitches.Configure(Array.Empty<string>());
            var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            for (int index = 0; index < 120; index++)
                store.Add(new ClipItem { Kind = index % 3 == 0 ? ClipKind.File : ClipKind.Text, Title = $"记录 {index} · 一段普通长度的内容，用来测量", Text = $"记录 {index}",
                    FilePaths = index % 3 == 0 ? new() { Path.Combine(directory, $"sample-{index}.txt") } : new(), CreatedAt = DateTimeOffset.Now.AddMinutes(-200 + index) });
            main = new MainWindow(store, true) { Left = -12000, Top = -12000, ShowActivated = false }; main.Show(); await Task.Delay(1200);
            var buttons = new[] { main.FilterTextButton, main.FilterFileButton, main.FilterAllButton };

            async Task Measure(string name, int rounds, Action<int> act)
            {
                var held = new List<double>(); var first = new List<double>(); var worst = new List<double>(); var stalls = new List<int>();
                for (int round = 0; round < rounds; round++)
                {
                    var frames = new List<long>(); EventHandler tick = (_, _) => frames.Add(Stopwatch.GetTimestamp());
                    long start = Stopwatch.GetTimestamp(); CompositionTarget.Rendering += tick;
                    act(round); held.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    await Task.Delay(650); CompositionTarget.Rendering -= tick;
                    var gaps = frames.Prepend(start).Zip(frames, (a, b) => (b - a) * 1000d / Stopwatch.Frequency).ToArray();
                    if (gaps.Length == 0 || round == 0) continue; // The first round pays for one-time loading.
                    first.Add(gaps[0]); worst.Add(gaps.Skip(1).DefaultIfEmpty().Max()); stalls.Add(gaps.Skip(1).Count(gap => gap > 25));
                }
                double Median(List<double> values) => Math.Round(values.OrderBy(value => value).ElementAtOrDefault(values.Count / 2), 1);
                results[name] = new { handlerMs = Median(held.Skip(1).ToList()), firstFrameMs = Median(first), longestLaterGapMs = Median(worst), laterGapsOver25ms = stalls.DefaultIfEmpty().Average(), all = worst.Select(value => Math.Round(value)).ToArray() };
            }
            await Measure("filter", 10, round => buttons[round % 3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(900);
            await Measure("select", 10, round => main.HistoryList.SelectedIndex = 1 + round % 5);
            await Measure("new record", 8, round => store.Add(new ClipItem { Kind = ClipKind.Text, Title = $"新记录 {round}", Text = $"新记录 {round}", CreatedAt = DateTimeOffset.Now }));

            // The way back to the top, from the far end and with a record chosen there.
            var scroll = main.HistoryScroll!; var panel = main.HistoryList;
            foreach (bool chosen in new[] { false, true })
            {
                scroll.ScrollToBottom(); await Task.Delay(300); panel.UnselectAll();
                if (chosen) { panel.SelectedIndex = panel.Items.Count - 1; await Task.Delay(300); scroll.ScrollToVerticalOffset(scroll.VerticalOffset - scroll.ViewportHeight * 3); await Task.Delay(300); }
                double from = scroll.VerticalOffset; var moves = new List<WheelDiagnosticMove>(); Action<WheelDiagnosticMove> note = moves.Add; panel.DiagnosticWheelMove += note; long begun = Stopwatch.GetTimestamp();
                main.ScrollPanelToTop(); while (panel.IsGliding && Stopwatch.GetElapsedTime(begun).TotalSeconds < 4) await Task.Delay(20);
                double took = Stopwatch.GetElapsedTime(begun).TotalMilliseconds; await Task.Delay(100); panel.DiagnosticWheelMove -= note;
                var steps = moves.Prepend(new WheelDiagnosticMove(begun, from, true)).Zip(moves, (a, b) => a.Offset - b.Offset).ToArray();
                double[] places = moves.Select(move => Math.Round(move.Offset)).ToArray();
                if (scroll.VerticalOffset > 0 || steps.Any(step => step < -.01) || steps.Max() > from * .12) error = $"back to top: ended at {scroll.VerticalOffset}, from {from}, steps {string.Join(' ', steps.Select(step => step.ToString("0")))}";
                results[chosen ? "to top, record chosen" : "to top"] = new { from, viewport = scroll.ViewportHeight, milliseconds = Math.Round(took), frames = moves.Count, largestStep = Math.Round(steps.Max()), places = string.Join(' ', places.Where((_, index) => index % Math.Max(1, places.Length / 20) == 0)) };
            }

            // Where a filter change spends its time.
            var parts = new Dictionary<string, List<double>>(); void Time(string part, Action action) { long at = Stopwatch.GetTimestamp(); action(); (parts.TryGetValue(part, out var list) ? list : parts[part] = new()).Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds); }
            var overlay = new Canvas(); var transition = new VisibleRowLayoutTransition();
            for (int round = 0; round < 6; round++)
            {
                Time("copies of the rows", () => transition.CaptureCrossfade(main.HistoryList, overlay)); transition.ClearExits(overlay); transition.Cancel(main.HistoryList);
                foreach (string kind in new[] { "cached", "uncached" })
                {
                    var records = new List<CachedHistoryRow>(); void Walk(DependencyObject at) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++) { var child = VisualTreeHelper.GetChild(at, i); if (child is CachedHistoryRow record) records.Add(record); else Walk(child); } } Walk(main.HistoryList);
                    var kept = records.Select(record => record.CacheMode).ToArray(); if (kind == "uncached") foreach (var record in records) record.CacheMode = null;
                    Time($"one row's copy, {kind}", () => { var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(400, 44, 96, 96, PixelFormats.Pbgra32); bitmap.Render(records[2]); bitmap.Freeze(); });
                    for (int i = 0; i < records.Count; i++) records[i].CacheMode = kept[i];
                }
                Time("save settings", store.SaveSettings);
                Time("rebuild all rows", () => { main.HistoryList.ResetVirtualizedContainers(); main.HistoryList.UpdateLayout(); });
                await Task.Delay(250);
            }
            results["parts"] = parts.ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.OrderBy(value => value).ElementAt(pair.Value.Count / 2), 1));
            results["renderTier"] = RenderCapability.Tier >> 16;
        }
        catch (Exception exception) { error = exception.ToString(); }
        File.WriteAllText(Path.Combine(directory, "panel-latency-results.json"), JsonSerializer.Serialize(new { passed = error is null, error, results }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        main?.Close(); Application.Current.Shutdown(error is null ? 0 : 1);
    }
}
