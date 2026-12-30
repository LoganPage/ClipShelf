using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace ClipShelf;

public partial class App : Application
{
    private Mutex? instance;
    private HistoryStore? activeStore;
    private string? expectedTestReport;
    private string? testUnhandledError;
    private ScrollDiagnosticsSession? scrollDiagnostics;
    private string? diagnosticDataDirectory;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RuntimeFeatureSwitches.Configure(e.Args);
        expectedTestReport = ExpectedTestReport(e.Args);
        RuntimeFeatureSwitches.ClassicFixture = expectedTestReport is not null;
        if (expectedTestReport is not null)
            DispatcherUnhandledException += (_, args) => { testUnhandledError = args.Exception.ToString(); args.Handled = true; Shutdown(1); };
        if (e.Args.Length == 3 && e.Args[0] == "--test-report-guard-probe")
        {
            if (e.Args[2] == "false") File.WriteAllText(e.Args[1], "{\"passed\":false,\"error\":\"Deliberate guard probe\"}");
            if (e.Args[2] == "malformed") File.WriteAllText(e.Args[1], "not a JSON report");
            Shutdown(0);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--sync-test") { await SyncProductTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--phone-link-test") { await PhoneLinkTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--cleanup-test") { await CacheCleanupTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--tooltip-test") { await ToolTipPresentationTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--update-test") { await WindowsUpdateTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--native-preview-test") { await NativePreviewTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--text-preview-test") { await TextFilePreviewTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--ocr-test") { await ImageOcrTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--window-position-test") { await WindowPositionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--stream-probe") { await StreamProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--grow-pace-test") { await GrowPaceProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--edge-dock-motion-test") { await EdgeDockMotionProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--runtime-switch-test") { await RuntimeFeatureSwitchTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--preview-cycle-test") { await PreviewCycleTests.RunAsync(e.Args[1], e.Args[2..]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--panel-scroll-test") { await PanelScrollProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--panel-latency-test") { await PanelLatencyProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--handover-probe") { if (e.Args.Length == 3 && e.Args[2] == "fold") await HandoverProbe.FoldAsync(e.Args[1]); else if (e.Args.Length == 3 && e.Args[2].StartsWith("turn")) await HandoverProbe.TurnAsync(e.Args[1], e.Args[2] == "turn-look"); else await HandoverProbe.RunAsync(e.Args[1], e.Args.Length == 3); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--switch-test") { await SwitchTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--empty-test") { await EmptyTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--flight-test") { await FlightTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--motion-demo-test") { await MotionDemoTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--motion-test") { await MotionSystemTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--type-filter-test") { await HistoryTypeFilterTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--type-filter-transition-test") { await TypeFilterTransitionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--native-preview-benchmark") { await NativePreviewBenchmark.RunAsync(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--theme-transition-test") { await ThemeTransitionTests.Run(e.Args[1]); return; }
        if (e.Args.Length == 2 && e.Args[0] == "--preview-interaction-test") { await PreviewInteractionTests.Run(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--common-preview-test") { await CommonPreviewTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--file-record-test") { await FileRecordTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--file-preview-test") { await FilePreviewTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--file-preview-demo") { FilePreviewTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--settings-demo") { SettingsExperienceTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--copy-only-test") { await CopyOnlyTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--multi-select-order-test") { await MultiSelectOrderTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--copy-only-demo") { CopyOnlyTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Contains("--quit")) { ClipShelf.MainWindow.QuitExistingInstance(); Shutdown(); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--render-live") { await QaRenderer.RunLiveAsync(e.Args[1], e.Args.Length > 2 ? e.Args[2] : null); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--render-qa") { await QaRenderer.RunAsync(e.Args[1], e.Args.Length > 2 ? e.Args[2] : null); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--ui-performance-test") { await UiPerformanceTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--layout-test") { await LayoutRegressionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--interaction-test") { await WindowsInteractionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--presentation-test") { await FluentPresentationTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--settings-test") { await SettingsExperienceTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--tray-test") { await TrayInteractionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--tray-popup-test") { await TrayInteractionTests.RunPopupAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--drag-demo") { DragSelectionTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--drag-test") { await DragSelectionTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--focus-test") { await FocusCueTests.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--focus-demo") { FocusCueTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--tray-demo") { TrayInteractionTests.RunDemo(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--scroll-render-test") { await ScrollRenderingProbe.RunAsync(e.Args[1]); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--multi-scroll-test") { await ScrollRenderingProbe.RunAsync(e.Args[1], multiSelection: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fine-scroll-test") { await ScrollRenderingProbe.RunAsync(e.Args[1], fineWheel: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--preview-scroll-test") { await ScrollRenderingProbe.RunAsync(e.Args[1], previewStress: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-test") { await SmoothnessProbe.RunAsync(e.Args[1], variant: e.Args.ElementAtOrDefault(2)); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-multi-test") { await SmoothnessProbe.RunAsync(e.Args[1], multiSelection: true, variant: e.Args.ElementAtOrDefault(2)); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-fine-test") { await SmoothnessProbe.RunAsync(e.Args[1], fineWheel: true, variant: e.Args.ElementAtOrDefault(2)); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-up-test") { await SmoothnessProbe.RunAsync(e.Args[1], direction: ScrollProbeDirection.Up); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-resume-test") { await SmoothnessProbe.RunAsync(e.Args[1], pauseBeforeMeasurement: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-settings-test") { await SmoothnessProbe.RunAsync(e.Args[1], settings: true, pauseBeforeMeasurement: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-settings-interaction-test") { await SettingsSmoothnessProbe.RunAsync(e.Args[1], int.TryParse(e.Args.ElementAtOrDefault(2), out int settingsRepeat) ? settingsRepeat : 1); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-undo-up-test") { await SmoothnessProbe.RunAsync(e.Args[1], direction: ScrollProbeDirection.Up, undoBeforeMeasurement: true); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-filtered-pin-test")
        {
            int repeat = int.TryParse(e.Args.ElementAtOrDefault(3), out int requestedRepeat) ? requestedRepeat : 1;
            ScrollProbeMode mode = Enum.TryParse(e.Args.ElementAtOrDefault(4), true, out ScrollProbeMode requestedMode)
                ? requestedMode : ScrollProbeMode.Directional;
            await SmoothnessProbe.RunAsync(e.Args[1], scenario: e.Args.ElementAtOrDefault(2) ?? "filtered-pinned", repeat: repeat, mode: mode);
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--smoothness-regression-test") { await SmoothnessRegressionTests.RunAsync(e.Args[1]); return; }
        if (expectedTestReport is null) DispatcherUnhandledException += (_, args) =>
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipShelf");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), DateTimeOffset.Now + " " + args.Exception.GetType().Name + $" 0x{args.Exception.HResult:X8} {WindowsUpdateService.CurrentVersion} {RuntimeFeatureSwitches.MotionProfile}\n" + args.Exception.StackTrace + "\n");
            MessageBox.Show("操作没有完成。请重试；详细错误已保存在本地 error.log。", "ClipShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        if (e.Args.Contains("--self-test"))
        {
            await AppSelfTest.RunAsync();
            return;
        }
        string? dataDir = null;
        int di = Array.IndexOf(e.Args, "--data-dir");
        if (di >= 0 && di + 1 < e.Args.Length) dataDir = Path.GetFullPath(e.Args[di + 1]);
        bool demo = e.Args.Contains("--demo");
        if (demo) dataDir = Path.Combine(Path.GetTempPath(), "ClipShelf-demo-" + Guid.NewGuid().ToString("N"));
        if (RuntimeFeatureSwitches.ScrollDiagnosticReport is not null)
        {
            string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipShelf");
            diagnosticDataDirectory = Path.Combine(Path.GetTempPath(), "ClipShelf-scroll-diag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(diagnosticDataDirectory);
            foreach (string name in new[] { "history.json", "settings.json" })
            {
                string input = Path.Combine(source, name), output = Path.Combine(diagnosticDataDirectory, name);
                if (File.Exists(input)) File.Copy(input, output);
            }
            dataDir = diagnosticDataDirectory;
        }
        string defaultDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipShelf")));
        string? normalizedDataDir = dataDir is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));
        bool isDefaultDataDir = normalizedDataDir is null || string.Equals(normalizedDataDir, defaultDir, StringComparison.OrdinalIgnoreCase);
        string mutexName = "Local\\ClipShelf.Windows." + (isDefaultDataDir ? "Default" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalizedDataDir!.ToUpperInvariant()))).Substring(0, 16));
        instance = new Mutex(true, mutexName, out bool first);
        if (!first)
        {
            ClipShelf.MainWindow.SignalExistingInstance();
            Shutdown();
            return;
        }
        var store = new HistoryStore(dataDir, deferredPersistence: true);
        activeStore = store; FrameLog.Folder = normalizedDataDir;
        if (demo) DemoContent.Add(store);
        var window = new MainWindow(store, demo);
        store.PersistenceFailed += error => window.ShowSaveProblem(error);
        SessionEnding += (_, _) => { window.SaveWindowPosition(); store.SaveSettings(); window.Integration?.Dispose(); store.Flush(); };
        MainWindow = window;
        window.Show();
        if (RuntimeFeatureSwitches.OpenLabOnStart && !e.Args.Contains("--no-lab-window")) window.OpenLabWindow();
        if (RuntimeFeatureSwitches.OpenLabOnStart && e.Args.Contains("--motion-demo"))
        {
            // Tells this window apart from another dev window that is already open.
            window.Title += " · 动效演示";
            window.OpenMotionDemo();
        }
        if (RuntimeFeatureSwitches.ScrollDiagnosticReport is string diagnosticReport)
        {
            scrollDiagnostics = new ScrollDiagnosticsSession(window, diagnosticReport);
            window.ShowStatus("滚动诊断已开启 · Ctrl+Shift+F12 保存最近 20 秒");
        }
        if (e.Args.Contains("--background")) window.Hide();
        if (!demo) window.EnableAutomaticUpdateChecks();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if (expectedTestReport is { } report)
        {
            bool passed = false, validReport = false;
            try
            {
                if (File.Exists(report))
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(report));
                    if (json.RootElement.TryGetProperty("passed", out var value) &&
                        value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    { validReport = true; passed = value.ValueKind == JsonValueKind.True; }
                }
            }
            catch (Exception error) { testUnhandledError ??= error.ToString(); }
            if (!passed || testUnhandledError is not null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(report)!);
                    if (!validReport || passed)
                        File.WriteAllText(report, JsonSerializer.Serialize(new { passed = false,
                            error = testUnhandledError ?? "Test report was not produced or was invalid." }));
                }
                catch (Exception) { /* The requested path itself may be inaccessible; the exit code still fails. */ }
                e.ApplicationExitCode = 1;
                Environment.ExitCode = 1;
            }
        }
        if (MainWindow is ClipShelf.MainWindow shelf) shelf.CancelSyncOnExit();
        scrollDiagnostics?.Dispose();
        activeStore?.Flush();
        try { instance?.ReleaseMutex(); } catch (ApplicationException) { }
        instance?.Dispose();
        if (diagnosticDataDirectory is string temporary)
        {
            try { Directory.Delete(temporary, recursive: true); } catch { }
        }
        base.OnExit(e);
    }

    private static string? ExpectedTestReport(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            int index = Array.IndexOf(args, "--test-report");
            return Path.GetFullPath(index >= 0 && index + 1 < args.Length
                ? args[index + 1] : Path.Combine(AppContext.BaseDirectory, "self-test-results.json"));
        }
        if (args.Length < 2) return null;
        if (args[0] == "--test-report-guard-probe") return Path.GetFullPath(args[1]);
        string? file = args[0] switch
        {
            "--sync-test" => "sync-product-results.json",
            "--phone-link-test" => "phone-link-results.json",
            "--cleanup-test" => "cleanup-tests.json", "--tooltip-test" => "results.json",
            "--update-test" => "update-tests.json", "--native-preview-test" or "--preview-interaction-test" => "native-preview-results.json",
            "--text-preview-test" => "text-preview-results.json", "--ocr-test" => "ocr-results.json", "--window-position-test" => "window-position-results.json", "--edge-dock-motion-test" => "edge-dock-motion-results.json", "--native-preview-benchmark" => "benchmark.json",
            "--runtime-switch-test" => "runtime-switch-results.json",
            "--switch-test" => "switch-results.json",
            "--empty-test" => "empty-results.json",
            "--flight-test" => "flight-results.json",
            "--motion-demo-test" => "motion-demo-results.json",
            "--panel-latency-test" => "panel-latency-results.json",
            "--panel-scroll-test" => "panel-scroll-results.json",
            "--preview-cycle-test" => "preview-cycle-results.json",
            "--motion-test" => "motion-system-results.json",
            "--type-filter-test" => "type-filter-results.json",
            "--type-filter-transition-test" => "type-filter-transition-results.json",
            "--common-preview-test" or "--file-preview-test" => "file-preview-results.json",
            "--file-record-test" => "file-record-results.json", "--copy-only-test" => "copy-only-results.json",
            "--multi-select-order-test" => "multi-select-order-results.json",
            "--layout-test" => "layout-regression-results.json", "--presentation-test" => "presentation-results.json",
            "--settings-test" => "settings-results.json", "--tray-test" => "tray-results.json",
            "--tray-popup-test" => "tray-popup-results.json", "--drag-test" => "drag-selection-results.json",
            "--focus-test" => "focus-results.json", _ => null
        };
        if (file is not null) return Path.GetFullPath(Path.Combine(args[1], file));
        return args[0] is "--theme-transition-test" or "--ui-performance-test" or "--interaction-test" or
            "--scroll-render-test" or "--multi-scroll-test" or "--fine-scroll-test" or "--preview-scroll-test" or
            "--smoothness-test" or "--smoothness-multi-test" or "--smoothness-fine-test" or
            "--smoothness-up-test" or "--smoothness-resume-test" or "--smoothness-settings-test" or
            "--smoothness-settings-interaction-test" or "--smoothness-undo-up-test" or "--smoothness-filtered-pin-test" or "--smoothness-regression-test"
            ? Path.GetFullPath(args[1]) : null;
    }
}
