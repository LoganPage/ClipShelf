using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ClipShelf;

/// <summary>
/// --edge-dock-motion-test: measures the real collapse/reveal slide of a full-size shelf on this
/// display — frame cadence against the display refresh, per-frame step, and SetWindowPos cost.
/// </summary>
internal static class EdgeDockMotionProbe
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(directory);
        object? report = null; string? error = null; bool passed = false;
        var store = new HistoryStore(Path.Combine(directory, "probe-" + Guid.NewGuid().ToString("N")));
        store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false;
        store.Settings.EdgeDockEnabled = true;
        for (int i = 0; i < 20; i++) store.Add(new ClipItem { Title = $"吸附动画测量记录 {i + 1:D2}", Text = $"Edge dock motion probe {i}", CreatedAt = DateTimeOffset.Now.AddSeconds(-i) });
        var window = new MainWindow(store, demo: true) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 200, Top = 200 };
        try
        {
            window.Show();
            await Task.Delay(800);
            var dock = window.EdgeDock ?? throw new InvalidOperationException("no controller");
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var work = new Rect(area.Left, area.Top, area.Width, area.Height);
            dock.MonitorsOverride = () => new[] { new DockMonitor(work, work) };
            dock.AnimateOverride = true;
            dock.AutoTick = false; // only the probe moves the shelf
            dock.CursorOverride = () => new Point(-100000, -100000);
            IntPtr handle = new WindowInteropHelper(window).Handle;
            SetWindowPos(handle, IntPtr.Zero, (int)work.Left + 300, (int)work.Top + 4, 0, 0, 0x15);
            dock.AnimateOverride = false; dock.EvaluateDrop(); dock.AnimateOverride = true;
            await Task.Delay(300);

            double refreshHz = RefreshRate();
            var runs = new List<object>();
            var allIntervals = new List<double>();
            for (int run = 0; run < 3; run++)
            {
                foreach (bool collapse in new[] { true, false })
                {
                    var frames = new List<(long Before, long After, int X, int Y)>();
                    EdgeDockController.CommitProbe = (b, a, x, y) => frames.Add((b, a, x, y));
                    long start = Stopwatch.GetTimestamp();
                    if (collapse) dock.Collapse(); else dock.Reveal();
                    var deadline = DateTime.UtcNow.AddSeconds(3);
                    while (dock.IsAnimating && DateTime.UtcNow < deadline) await Task.Delay(5);
                    EdgeDockController.CommitProbe = null;
                    await Task.Delay(250);
                    if (frames.Count < 2) continue;
                    double ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                    var intervals = frames.Zip(frames.Skip(1), (p, n) => ms(n.Before - p.Before)).ToArray();
                    var steps = frames.Zip(frames.Skip(1), (p, n) => Math.Abs(n.Y - p.Y)).ToArray();
                    var calls = frames.Select(f => ms(f.After - f.Before)).ToArray();
                    allIntervals.AddRange(intervals);
                    runs.Add(new
                    {
                        kind = collapse ? "collapse" : "reveal",
                        frames = frames.Count,
                        durationMs = Math.Round(ms(frames[^1].Before - start), 1),
                        meanIntervalMs = Math.Round(intervals.Average(), 2),
                        p95IntervalMs = Math.Round(Percentile(intervals, .95), 2),
                        maxIntervalMs = Math.Round(intervals.Max(), 2),
                        maxStepPx = steps.Max(),
                        meanSetWindowPosMs = Math.Round(calls.Average(), 3),
                        maxSetWindowPosMs = Math.Round(calls.Max(), 3),
                        distancePx = Math.Abs(frames[^1].Y - frames[0].Y),
                        firstFrameDelayMs = Math.Round(ms(frames[0].Before - start), 2),
                        intervalsMs = intervals.Select(i => Math.Round(i, 1)).ToArray(),
                        setWindowPosMs = calls.Select(c => Math.Round(c, 1)).ToArray()
                    });
                }
            }
            double frameMs = 1000 / refreshHz;
            report = new { refreshHz = Math.Round(refreshHz, 2), dpiScale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX,
                effectiveFps = Math.Round(1000 / allIntervals.Average(), 1),
                longFramesOver1_5x = allIntervals.Count(i => i > frameMs * 1.5), totalIntervals = allIntervals.Count, runs };
            passed = true;
        }
        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
        finally { EdgeDockController.CommitProbe = null; window.SuppressApplicationShutdownForDiagnostics = true; window.Quit(); }
        await Task.Delay(300);
        File.WriteAllText(Path.Combine(directory, "edge-dock-motion-results.json"),
            JsonSerializer.Serialize(new { passed, error, report }, new JsonSerializerOptions { WriteIndented = true }));
        Application.Current.Shutdown(passed ? 0 : 1);
    }

    private static double Percentile(double[] values, double p)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];
    }

    internal static double RefreshRate()
    {
        var info = new DwmTimingInfo { cbSize = (uint)Marshal.SizeOf<DwmTimingInfo>() };
        if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 && info.rateRefresh.uiDenominator != 0)
            return (double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator;
        return 60;
    }

    [StructLayout(LayoutKind.Sequential)] private struct UnsignedRatio { public uint uiNumerator, uiDenominator; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DwmTimingInfo
    {
        public uint cbSize; public UnsignedRatio rateRefresh; public ulong qpcRefreshPeriod; public UnsignedRatio rateCompose;
        public ulong qpcVBlank, cRefresh; public uint cDXRefresh; public ulong qpcCompose, cFrame; public uint cDXPresent;
        public ulong cRefreshFrame, cFrameSubmitted; public uint cDXPresentSubmitted; public ulong cFrameConfirmed; public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed; public uint cDXRefreshConfirmed; public ulong cFramesLate; public uint cFramesOutstanding;
        public ulong cFrameDisplayed, qpcFrameDisplayed, cRefreshFrameDisplayed, cFrameComplete, qpcFrameComplete, cFramePending, qpcFramePending,
            cFramesDisplayed, cFramesComplete, cFramesPending, cFramesAvailable, cFramesDropped, cFramesMissed, cRefreshNextDisplayed,
            cRefreshNextPresented, cRefreshesDisplayed, cRefreshesPresented, cRefreshStarted, cPixelsReceived, cPixelsDrawn, cBuffersEmpty;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
