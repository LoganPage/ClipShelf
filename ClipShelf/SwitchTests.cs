using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>Going from one record to the next in an open preview: how long until the next one is really there, whatever its kind.</summary>
internal static class SwitchTests
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory);
        var checks = new List<string>(); var failed = new List<string>(); var log = new List<string>(); string? error = null; Window? owner = null;
        void Check(bool condition, string name) { if (condition) checks.Add(name); else failed.Add(name); }
        try
        {
            RuntimeFeatureSwitches.Configure(["--lab"]); ThemeManager.Apply(new AppSettings { Theme = "Light" }); PreviewFlight.Rehearsal = true;
            owner = new Window { Width = 400, Height = 560, Left = 900, Top = 100 }; owner.Show();
            string own = Path.Combine(directory, "probe.json"); ClipItem[] items = File.Exists(own) ? JsonSerializer.Deserialize<ClipItem[]>(File.ReadAllText(own), new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })! : Mixed(directory);
            // The longest thing the screen's own thread did in a step, by its name.
            string slowest = ""; double longest = 0; var starts = new Dictionary<DispatcherOperation, double>(); var hooks = Dispatcher.CurrentDispatcher.Hooks; var about = typeof(DispatcherOperation).GetProperty("Name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            hooks.OperationStarted += (_, e) => starts[e.Operation] = ScreenBeat.Now - SystemStage.Redrawn; // Drawn once more only for want of a desktop: not counted.
            hooks.OperationCompleted += (_, e) => { if (starts.Remove(e.Operation, out double at) && ScreenBeat.Now - SystemStage.Redrawn - at is var took && took > longest) { longest = took; slowest = $"{about?.GetValue(e.Operation)} {took:0}"; } };
            // The next record is there when the first drawing pass with it is done. Asked from the loop below, which only gets its turn when
            // nothing else is waiting, the answer came up to 330 ms late while the thread was busy drawing and nothing was missing on the screen.
            PreviewWindow? watched = null; double drawn = 0;
            hooks.OperationCompleted += (_, e) => { if (drawn == 0 && e.Operation.Priority == DispatcherPriority.Render && watched is { ShowsCurrent: true }) drawn = ScreenBeat.Now; };
            foreach (var (label, pause) in new[] { ("steady", 500), ("quick", 120), ("back", 300) })
            {
                using var cache = new PreviewCacheService(Path.Combine(directory, "cache-" + label)); var sheet = new PreviewWindow(items, label == "back" ? items.Length - 1 : 0, cache, true) { Owner = owner, RowOnScreen = () => new Rect(910, 200, 380, 44) };
                sheet.Show(); await Task.Delay(1200); double worst = 0, worstPaged = 0, held = 0;
                for (int step = 1; step < items.Length; step++)
                {
                    var stops = GC.GetTotalPauseDuration(); int big = GC.CollectionCount(2); var used = Process.GetCurrentProcess().TotalProcessorTime; int stages = PreviewMetrics.Snapshot().Count(); double stuck = 0, lastSeen = 0; longest = 0; slowest = ""; watched = null; drawn = 0; double from = ScreenBeat.Now; var watch = Stopwatch.StartNew(); sheet.NavigateFile(label == "back" ? -1 : 1); watched = sheet; double call = watch.Elapsed.TotalMilliseconds;
                    while (!sheet.ShowsCurrent && watch.ElapsedMilliseconds < 5000) { await Dispatcher.Yield(DispatcherPriority.Background); double seen = watch.Elapsed.TotalMilliseconds; stuck = Math.Max(stuck, seen - lastSeen); lastSeen = seen; }
                    double asked = watch.Elapsed.TotalMilliseconds; await sheet.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); double idle = watch.Elapsed.TotalMilliseconds; double there = drawn > 0 ? drawn - from : idle; held = Math.Max(held, longest);
                    var item = sheet.CurrentRecord; log.Add($"{label} {step}: {item.Kind}{Path.GetExtension(PreviewFormatRegistry.PathOf(item))} length {item.Text?.Length} call {call:0} there {there:0} idle {idle:0} {sheet.Session.Error?.Code} {sheet.ActualWidth:0}x{sheet.ActualHeight:0} | screen stuck {stuck:0} in {slowest}, asked {asked:0}, memory stop {(GC.GetTotalPauseDuration() - stops).TotalMilliseconds:0} ({GC.CollectionCount(2) - big} full), processor {(Process.GetCurrentProcess().TotalProcessorTime - used).TotalMilliseconds:0}; {string.Join(" ", PreviewMetrics.Snapshot().Skip(stages).Where(one => one.Milliseconds > 8).Select(one => $"{one.Stage} {one.Milliseconds:0}"))}"); File.AppendAllText(Path.Combine(directory, "log.txt"), log[^1] + "\n"); if (PreviewFormatRegistry.FormatOf(item) is PreviewFormat.Pdf or PreviewFormat.Word or PreviewFormat.PowerPoint) worstPaged = Math.Max(worstPaged, there); else worst = Math.Max(worst, there);
                    await Task.Delay(pause);
                }
                Check(held < 100, $"{label}: nothing holds the screen's own thread longer than {held:0} ms");
                Check(worst < 250, $"{label}: the slowest next record is there after {worst:0} ms"); Check(worstPaged < 700, $"{label}: the slowest next document is there after {worstPaged:0} ms"); if (label == "steady") { while (sheet.Pouring) await Task.Delay(30); Check(sheet.TextContent.Text == items[^1].Text, "A long text is whole in the end"); }
                await sheet.CloseAndReleaseAsync();
            }
        }
        catch (Exception caught) { error = caught.ToString(); }
        finally { owner?.Close(); }
        if (failed.Count > 0) error = string.Join("\n", failed) + "\n" + error;
        File.WriteAllLines(Path.Combine(directory, "stages.txt"), PreviewMetrics.Snapshot().GroupBy(one => one.Stage).Select(group => $"{group.Key}: {group.Count()} times, middle {group.Select(one => one.Milliseconds).Order().ElementAt(group.Count() / 2):0}, most {group.Max(one => one.Milliseconds):0}")); File.WriteAllText(Path.Combine(directory, "switch-results.json"), JsonSerializer.Serialize(new { passed = error is null, checks, log, error })); Application.Current.Shutdown(error is null ? 0 : 1);
    }

    internal static ClipItem[] Mixed(string directory)
    {
        var list = new List<ClipItem>(); string At(string name) => Path.Combine(directory, name); ClipItem Of(string path) => new() { Kind = ClipKind.File, Title = Path.GetFileName(path), FilePaths = { path }, CreatedAt = DateTimeOffset.Now };
        var pixels = new byte[2400 * 1500 * 4]; new Random(1).NextBytes(pixels); var noisy = BitmapSource.Create(2400, 1500, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 2400 * 4);
        for (int n = 0; n < 2; n++)
        {
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(noisy)); using (var file = File.Create(At($"p{n}.png"))) png.Save(file);
            File.WriteAllText(At($"t{n}.txt"), string.Join("\n", Enumerable.Range(0, n == 1 ? 3000 : 12).Select(line => $"第 {line} 行 some words"))); File.WriteAllText(At($"d{n}.json"), "{ \"a\": 1 }"); File.WriteAllBytes(At($"u{n}.xyz"), [1, 2]);
            FilePreviewTests.MakePdf(At($"f{n}.pdf"), 30); NativePreviewTests.Docx(At($"w{n}.docx"), 400, true); NativePreviewTests.Pptx(At($"s{n}.pptx"), 12);
            list.AddRange([Of(At($"f{n}.pdf")), Of(At($"w{n}.docx")), Of(At($"s{n}.pptx")), Of(At($"p{n}.png")), new ClipItem { Text = "短文本 " + n, Title = "短文本", CreatedAt = DateTimeOffset.Now }, Of(At($"t{n}.txt")), Of(At($"p{n}.png")), Of(At($"u{n}.xyz")), Of(At($"d{n}.json")), new ClipItem { Text = string.Concat(Enumerable.Repeat("很长的一段文本。", 2500)), Title = "长文本", CreatedAt = DateTimeOffset.Now }]);
        }
        return list.ToArray();
    }
}
