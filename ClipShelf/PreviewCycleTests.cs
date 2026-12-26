using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>Opens and closes the preview many times in a real sample window, then quits it, watching for composition failures.</summary>
internal static class PreviewCycleTests
{
    internal static async Task RunAsync(string directory, string[] options)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(directory);
        string step = "start", at = ""; var failures = new List<string>(); string? error = null; int cycles = 0;
        void Watch(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is COMException or InvalidOperationException or ArgumentException && failures.Count < 20)
                failures.Add($"{step} {at}: {e.Exception.GetType().Name} 0x{e.Exception.HResult:X8} {e.Exception.Message} {e.Exception.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
        }
        AppDomain.CurrentDomain.FirstChanceException += Watch;
        int tier = RenderCapability.Tier >> 16; bool hardware = false;
        try
        {
            RuntimeFeatureSwitches.Configure(options);
            var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            ThemeManager.Apply(store.Settings); DemoContent.Add(store);
            var main = new MainWindow(store, true) { SuppressApplicationShutdownForDiagnostics = true };
            main.Show(); await Task.Delay(900);
            hardware = (PresentationSource.FromVisual(main) as HwndSource)?.CompositionTarget?.RenderMode == RenderMode.Default;
            foreach (string style in RuntimeFeatureSwitches.PanelLayout ? PanelStyle.All : ["classic"])
            {
                main.ApplyPanelStyle(style); await Task.Delay(300);
                at = style;
                for (int round = 0; round < 2; round++)
                {
                    step = "settings"; main.OpenSettings(); await Task.Delay(round == 0 ? 600 : 80);
                    if (RuntimeFeatureSwitches.PanelLayout) { ((SettingsPanel)main.SettingsContent.Content).ShowPage("互传与同步"); await Task.Delay(200); }
                    main.CloseSettings(); await Task.Delay(round == 0 ? 500 : 60);
                    step = "filter"; foreach (var filter in new[] { main.FilterImageButton, main.FilterTextButton, main.FilterAllButton })
                    { filter.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, filter)); await Task.Delay(round == 0 ? 350 : 50); }
                    step = "add and remove"; var added = new ClipItem { Kind = ClipKind.Text, Title = "新增", Text = "新增" + round };
                    store.Add(added); await Task.Delay(200); store.Remove(new[] { added.Id }); main.ShowStatus("提示"); await Task.Delay(300);
                }
                // Settled, interrupted while opening, and reopened while closing, for every kind of record.
                for (int index = 0; index < main.HistoryList.Items.Count; index++)
                    foreach (int hold in new[] { 700, 90, 15 })
                    {
                        at = $"{style} record {index} hold {hold}"; step = "open";
                        main.HistoryList.SelectedIndex = index; main.OpenDocumentPreview(index); await Task.Delay(hold);
                        var preview = main.OwnedWindows.OfType<PreviewWindow>().Single();
                        step = "close"; preview.Close();
                        if (hold == 90) { await Task.Delay(40); step = "reopen"; preview.ResumeFromClose(); await Task.Delay(200); step = "close again"; preview.Close(); }
                        await preview.Cleanup.WaitAsync(TimeSpan.FromSeconds(5)); step = "closed"; await Task.Delay(60); cycles++;
                        if (failures.Count > 0) throw new InvalidOperationException("The preview raised an error");
                    }
            }
            step = "lab"; at = ""; main.OpenLabWindow(); await Task.Delay(400);
            foreach (string style in PanelStyle.All) if (RuntimeFeatureSwitches.PanelLayout) { main.ChoosePanelStyle(style); await Task.Delay(120); }
            at = ""; step = "quit with the preview open"; main.OpenDocumentPreview(0); await Task.Delay(120);
            var closed = new TaskCompletionSource(); main.Closed += (_, _) => closed.TrySetResult();
            main.Quit(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(10)); await Task.Delay(200);
            if (failures.Count > 0) throw new InvalidOperationException("Quitting raised an error");
        }
        catch (Exception exception) { error = exception.Message + "\n" + exception.StackTrace; }
        AppDomain.CurrentDomain.FirstChanceException -= Watch;
        File.WriteAllText(Path.Combine(directory, "preview-cycle-results.json"), JsonSerializer.Serialize(new { passed = error is null, cycles, tier, hardware, options, failures, error },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Application.Current.Shutdown(error is null ? 0 : 1);
    }
}
