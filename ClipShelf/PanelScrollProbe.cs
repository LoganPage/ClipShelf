using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>What one frame of scrolling, and of selecting while scrolling, costs the UI thread. Made-up records; compare runs on one machine only.</summary>
internal static class PanelScrollProbe
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory);
        var results = new Dictionary<string, object>(); string? error = null; MainWindow? main = null;
        try
        {
            RuntimeFeatureSwitches.ClassicFixture = false; RuntimeFeatureSwitches.Configure(Array.Empty<string>());
            foreach (int count in new[] { 120, 1000 })
            {
                var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N"))); store.Settings.MaxItems = count; store.Settings.PanelStyle = PanelStyle.Quiet;
                for (int index = 0; index < count; index++)
                    store.Add(new ClipItem { Kind = index % 3 == 0 ? ClipKind.File : ClipKind.Text, Title = $"记录 {index} · 一段普通长度的内容，用来测量", Text = $"记录 {index}",
                        FilePaths = index % 3 == 0 ? new() { Path.Combine(directory, $"sample-{index}.txt") } : new(), CreatedAt = DateTimeOffset.Now.AddMinutes(-count - 200 + index) });
                main = new MainWindow(store, true) { Left = -12000, Top = -12000, Width = 400, Height = 800, ShowActivated = false }; main.Show(); await Task.Delay(1200);
                var list = main.HistoryList; var scroll = main.HistoryScroll!;

                // One frame at a time: what the app does, what WPF then lays out, and what it hands to the drawing thread.
                async Task Steps(string name, int frames, Action<int> step)
                {
                    var act = new List<double>(); var laid = new List<double>(); var whole = new List<double>(); long memory = GC.GetTotalAllocatedBytes(); var process = Process.GetCurrentProcess(); TimeSpan cpu = process.TotalProcessorTime; long begun = Stopwatch.GetTimestamp();
                    for (int frame = 0; frame < frames; frame++)
                    {
                        long at = Stopwatch.GetTimestamp(); step(frame); act.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                        main.UpdateLayout(); laid.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds - act[^1]);
                        await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded); whole.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                        await Task.Delay(4);
                    }
                    process.Refresh(); double used = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    string Of(List<double> values) { var sorted = values.OrderBy(value => value).ToArray(); return $"{sorted[sorted.Length / 2]:0.0}/{sorted[(int)(sorted.Length * .95)]:0.0}/{sorted[^1]:0.0}"; }
                    results[$"{count} {name}"] = $"act {Of(act)}  layout {Of(laid)}  frame {Of(whole)}  over 4 ms {whole.Count(value => value > 4)}, over 8 ms {whole.Count(value => value > 8)} of {frames}; mean {whole.Average():0.00}; cpu per frame {used / frames:0.0}; KB per frame {(GC.GetTotalAllocatedBytes() - memory) / 1024 / frames}; selected {list.SelectedItems.Count}, offset {scroll.VerticalOffset:0}";
                    await Task.Delay(300);
                }
                await Steps("scroll", 200, _ => list.ScrollDragBy(12)); scroll.ScrollToTop(); await Task.Delay(300);
                var edge = new Point(150, list.ActualHeight - 8);
                main.BeginRowPointer(1, new Point(150, main.ListTopInset + 60), System.Windows.Input.ModifierKeys.None, false); main.StartDragForTest(new Point(150, main.ListTopInset + 120)); await Task.Delay(500);
                await Steps("select while scrolling", 200, _ => main.AdvanceDragFrame(edge, .0163));
                await Steps("sweep over the rows in sight", 200, frame => main.AdvanceDragFrame(new Point(150, list.ActualHeight / 2 + Math.Sin(frame * .03) * (list.ActualHeight / 2 - main.ListTopInset - 40)), .006));
                main.CompleteRowPointer(edge); await Task.Delay(400);
                list.SelectAll(); scroll.ScrollToTop(); await Task.Delay(800);
                await Steps("scroll with all selected", 200, _ => list.ScrollDragBy(12));
                main.SuppressApplicationShutdownForDiagnostics = true; main.Quit(); main = null; await Task.Delay(200);
            }
            results["renderTier"] = RenderCapability.Tier >> 16;
        }
        catch (Exception exception) { error = exception.ToString(); }
        File.WriteAllText(Path.Combine(directory, "panel-scroll-results.json"), JsonSerializer.Serialize(new { passed = error is null, error, results }, new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (main is not null) { main.SuppressApplicationShutdownForDiagnostics = true; main.Quit(); }
        Application.Current.Shutdown(error is null ? 0 : 1);
    }
}
