using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Only in the build with the board: how evenly the pictures of a movement came on this very screen, one line for each.
/// It holds times and nothing else; a test in an unseen window cannot tell them.
/// </summary>
internal static class FrameLog
{
    internal static string? Folder;
    private static readonly List<double> times = new();
    private static string? name;

    internal static void Begin(string what)
    {
        if (Folder is null || !RuntimeFeatureSwitches.OpenLabOnStart) return;
        if (name is not null) End(); name = what; times.Clear(); CompositionTarget.Rendering += See;
    }

    private static void See(object? sender, EventArgs e)
    {
        double now = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds; if (times.Count == 0 || now > times[^1]) times.Add(now);
    }

    internal static void End()
    {
        if (name is null) return; CompositionTarget.Rendering -= See; string what = name; name = null; if (times.Count < 4) return;
        var steps = times.Zip(times.Skip(1), (a, b) => b - a).ToArray(); var sorted = steps.OrderBy(step => step).ToArray();
        string line = $"{DateTime.Now:MM-dd HH:mm:ss} {what}: {times.Count} frames, usual {sorted[sorted.Length / 2]:0.0} ms, longest {sorted[^1]:0.0} | {string.Join(" ", steps.Take(80).Select(step => step.ToString("0")))}";
        string path = Path.Combine(Folder!, "motion-frames.log");
        System.Threading.Tasks.Task.Run(() => { try { if (new FileInfo(path) is { Exists: true, Length: > 200_000 }) File.Delete(path); File.AppendAllText(path, line + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
    }
}
