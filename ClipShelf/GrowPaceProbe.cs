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

/// <summary>--grow-pace-test: how evenly the docked shelf takes its steps into its bar and out of it, against the display's own refresh.</summary>
internal static class GrowPaceProbe
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory); string? error = null; var runs = new List<object>(); MainWindow? main = null; double hz = EdgeDockMotionProbe.RefreshRate();
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]); var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false; store.Settings.PanelStyle = PanelStyle.Quiet; store.Settings.Theme = "Light"; store.Settings.EdgeDockEnabled = true;
            ThemeManager.Apply(store.Settings); DemoContent.Add(store); main = new MainWindow(store, true) { SuppressApplicationShutdownForDiagnostics = true }; main.Show(); await Task.Delay(700);
            var dock = main.EdgeDock!; double unit = VisualTreeHelper.GetDpi(main).DpiScaleX; var screen = new Rect(0, 0, SystemParameters.PrimaryScreenWidth * unit, SystemParameters.PrimaryScreenHeight * unit);
            dock.MonitorsOverride = () => [new DockMonitor(screen, screen)]; dock.AutoTick = false; dock.CursorOverride = () => new Point(300, 300); dock.AnimateOverride = true; main.ChoosePanelTuning(main.Tuning with { Dock = "Grow" });
            main.Width = 420; main.Height = 560; main.Left = screen.Width / unit - 420; main.Top = 200; await Task.Delay(300); if (dock.EvaluateDrop() != DockEdge.Right) throw new InvalidOperationException("not docked"); await Task.Delay(900);
            dock.Collapse(); await Task.Delay(900); dock.Reveal(); await Task.Delay(1000);
            for (int run = 0; run < 5; run++) foreach (bool collapse in new[] { true, false })
            {
                var at = new List<double>(); var watch = Stopwatch.StartNew(); void Step() { double now = watch.Elapsed.TotalMilliseconds; if (at.Count == 0 || now - at[^1] > 1.5) at.Add(now); }
                var flight = dock.Flight!; flight.Moved += Step; if (collapse) dock.Collapse(); else dock.Reveal(); double call = watch.Elapsed.TotalMilliseconds;
                while (dock.IsAnimating && watch.ElapsedMilliseconds < 3000) await Task.Delay(5);
                flight.Moved -= Step; await Task.Delay(500); var gaps = at.Zip(at.Skip(1), (one, next) => Math.Round(next - one, 1)).ToArray();
                runs.Add(new { kind = collapse ? "collapse" : "reveal", streamed = flight.Stream is not null, call = Math.Round(call, 1), frames = at.Count, overMs = Math.Round(at[^1] - at[0]), late = gaps.Count(gap => gap > 1500 / hz), gaps = string.Join(" ", gaps) });
            }
        }
        catch (Exception caught) { error = caught.ToString(); }
        try { main?.Quit(); } catch (InvalidOperationException) { }
        File.WriteAllText(Path.Combine(directory, "grow-pace-results.json"), JsonSerializer.Serialize(new { passed = error is null, hz, error, trouble = DockStream.Trouble, runs }, new JsonSerializerOptions { WriteIndented = true })); Application.Current.Shutdown(error is null ? 0 : 1);
    }
}
