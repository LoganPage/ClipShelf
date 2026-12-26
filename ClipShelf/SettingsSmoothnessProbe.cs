using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Times the settings sheet's own interactions (open, close, toggles, theme and style
/// choices) on an isolated synthetic fixture. For each step it records how long the
/// input handler held the UI thread and the longest gap between rendering callbacks
/// while the step's motion ran.
///
/// Callback intervals are NOT displayed frames and NOT a refresh-rate guarantee.
/// The fixture has no WindowsIntegration, so hotkey, watcher and startup work that
/// a real toggle also triggers is outside these numbers.
/// </summary>
public static class SettingsSmoothnessProbe
{
    public static async Task RunAsync(string reportPath, int repeat = 1)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var samples = new List<Dictionary<string, object>>();
        string? error = null;
        try
        {
            for (int run = 0; run < Math.Clamp(repeat, 1, 20); run++) samples.Add(await OnePassAsync());
        }
        catch (Exception exception) { error = exception.ToString(); }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            var steps = samples.SelectMany(sample => sample.Keys).Distinct().ToArray();
            double Median(IEnumerable<double> values)
            {
                var sorted = values.OrderBy(value => value).ToArray();
                return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
            }
            File.WriteAllText(reportPath, JsonSerializer.Serialize(new
            {
                passed = error is null,
                error,
                renderTier = RenderCapability.Tier >> 16,
                clientAreaAnimation = SystemParameters.ClientAreaAnimation,
                summary = steps.ToDictionary(step => step, step =>
                {
                    var values = samples.Where(sample => sample.ContainsKey(step)).Select(sample => (StepResult)sample[step]).ToArray();
                    return new
                    {
                        handlerMsMedian = Median(values.Select(value => value.HandlerMs)),
                        handlerMsMax = values.Max(value => value.HandlerMs),
                        maxFrameGapMsMedian = Median(values.Select(value => value.MaxFrameGapMs)),
                        maxFrameGapMsMax = values.Max(value => value.MaxFrameGapMs),
                        uiLatencyMaxMsMedian = Median(values.Select(value => value.UiLatencyMaxMs)),
                        gapsOver25MsMedian = Median(values.Select(value => (double)value.GapsOver25Ms))
                    };
                }),
                samples,
                scope = "In-process synthetic WPF fixture, 1000 text records, no WindowsIntegration. handlerMs is the " +
                        "synchronous time of the simulated input. maxFrameGapMs is the longest interval between " +
                        "CompositionTarget.Rendering callbacks in the 700 ms after the input. Callback intervals are " +
                        "NOT displayed frames and NOT a refresh-rate guarantee."
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Application.Current?.Shutdown(error is null ? 0 : 1); }
    }

    public sealed record StepResult(double HandlerMs, double MaxFrameGapMs, int GapsOver25Ms, double UiLatencyMaxMs, int Frames);

    private static async Task<Dictionary<string, object>> OnePassAsync()
    {
        string fixture = Path.Combine(Path.GetTempPath(), "ClipShelf-settings-smoothness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        var seed = Enumerable.Range(0, 1000).Select(index => new ClipItem
        {
            Kind = ClipKind.Text,
            Text = $"独立示例记录 {index:D4} · 设置平滑度诊断，不包含你的剪贴板内容。",
            CreatedAt = DateTimeOffset.Now.AddSeconds(-index)
        }).ToArray();
        File.WriteAllText(Path.Combine(fixture, "history.json"), JsonSerializer.Serialize(seed));
        File.WriteAllText(Path.Combine(fixture, "settings.json"), "{\"MaxItems\":1000,\"Theme\":\"Light\"}");

        MainWindow? window = null;
        var results = new Dictionary<string, object>();
        try
        {
            var store = new HistoryStore(fixture, deferredPersistence: true);
            window = new MainWindow(store, demo: true) { ShowInTaskbar = false, Width = 720, Height = 572 };
            window.SuppressApplicationShutdownForDiagnostics = true;
            window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            // The product preloads the hidden settings panel at ContextIdle after first render.
            await Task.Delay(900);
            var content = (ContentControl)window.FindName("SettingsContent")!;

            async Task Step(string name, Action input)
            {
                var gaps = new List<double>();
                var latencies = new List<double>();
                long last = 0;
                TimeSpan previous = TimeSpan.MinValue;
                EventHandler handler = (_, args) =>
                {
                    if (args is not RenderingEventArgs frame || frame.RenderingTime == previous) return;
                    previous = frame.RenderingTime;
                    long now = Stopwatch.GetTimestamp();
                    if (last != 0) gaps.Add((now - last) * 1000.0 / Stopwatch.Frequency);
                    last = now;
                };
                using var sampling = new CancellationTokenSource();
                var dispatcher = window.Dispatcher;
                CompositionTarget.Rendering += handler;
                // Let the callback cadence settle so the input's own cost is not hidden in a start-up gap.
                await Task.Delay(120);
                gaps.Clear();
                var sampler = Task.Run(async () =>
                {
                    var watch = new Stopwatch();
                    while (!sampling.IsCancellationRequested)
                    {
                        watch.Restart();
                        try { await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Send, sampling.Token); }
                        catch (OperationCanceledException) { break; }
                        lock (latencies) latencies.Add(watch.Elapsed.TotalMilliseconds);
                        await Task.Delay(1);
                    }
                });
                long start = Stopwatch.GetTimestamp();
                input();
                double handlerMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                await Task.Delay(700);
                CompositionTarget.Rendering -= handler;
                sampling.Cancel();
                try { await sampler; } catch (OperationCanceledException) { }
                results[name] = new StepResult(handlerMs, gaps.Count == 0 ? 0 : gaps.Max(), gaps.Count(gap => gap > 25),
                    latencies.Count == 0 ? 0 : latencies.Max(), gaps.Count);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }

            T Named<T>(string name) where T : FrameworkElement
                => Descendants<T>(content).First(element => element.Name == name);
            void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Button Choice(string text) => Descendants<Button>(content).First(button => Equals(button.Content, text));
            CheckBox Toggle(string text) => Descendants<CheckBox>(content).First(box => Equals(box.Content, text));

            // Noise floor: the same measurement window with no input at all.
            await Step("idle", () => { });
            await Step("open-first", window.OpenSettings);
            await Step("close", window.CloseSettings);
            await Step("open-again", window.OpenSettings);
            await Step("close-again", window.CloseSettings);
            await Step("open-third", window.OpenSettings);

            results["scroll"] = await ScrollAsync(window, Descendants<SmoothScrollViewer>(content).First());

            var saveOnly = Named<CheckBox>("DeselectOnRepeatedClickToggle");
            await Step("toggle-save-only-on", () => saveOnly.IsChecked = true);
            await Step("toggle-save-only-off", () => saveOnly.IsChecked = false);
            var applying = Toggle("预热相邻记录首屏（实验性）");
            await Step("toggle-apply-on", () => applying.IsChecked = true);
            await Step("toggle-apply-off", () => applying.IsChecked = false);
            var history = Toggle("记录文本、文件和图片复制历史");
            await Step("toggle-history-off", () => history.IsChecked = false);
            await Step("toggle-history-on", () => history.IsChecked = true);

            await Step("theme-dark", () => Click(Choice("深色")));
            await Step("theme-light", () => Click(Choice("浅色")));
            await Step("close-final", window.CloseSettings);
            return results;
        }
        finally
        {
            if (window is not null)
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                window.Quit();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            try { Directory.Delete(fixture, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Wheel down then back up, staying inside the extent. Only gaps between two frames that
    // both moved count: once motion settles WPF stops presenting, and the idle callback
    // cadence falls back to a coarse timer that says nothing about scrolling.
    private static async Task<StepResult> ScrollAsync(MainWindow window, SmoothScrollViewer scroller)
    {
        var gaps = new List<double>();
        long last = 0;
        double lastOffset = scroller.VerticalOffset;
        bool previousMoved = false;
        TimeSpan previous = TimeSpan.MinValue;
        EventHandler handler = (_, args) =>
        {
            if (args is not RenderingEventArgs frame || frame.RenderingTime == previous) return;
            previous = frame.RenderingTime;
            long now = Stopwatch.GetTimestamp();
            bool moved = Math.Abs(scroller.VerticalOffset - lastOffset) > .01;
            if (moved && previousMoved && last != 0) gaps.Add((now - last) * 1000.0 / Stopwatch.Frequency);
            last = now; previousMoved = moved; lastOffset = scroller.VerticalOffset;
        };
        CompositionTarget.Rendering += handler;
        for (int index = 0; index < 24; index++)
        {
            scroller.HandleWheelDelta(index < 12 ? -120 : 120);
            await Task.Delay(60);
        }
        await Task.Delay(500);
        CompositionTarget.Rendering -= handler;
        scroller.CancelWheelMotion();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var sorted = gaps.OrderBy(gap => gap).ToArray();
        double median = sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
        // For this step: HandlerMs carries the median moving-frame gap, GapsOver25Ms the
        // count of gaps beyond 1.5x that median (a skipped presentation interval).
        return new StepResult(median, sorted.Length == 0 ? 0 : sorted[^1], sorted.Count(gap => gap > median * 1.5), 0, sorted.Length);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is not Visual && root is not System.Windows.Media.Media3D.Visual3D) yield break;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T value) yield return value;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }
}
