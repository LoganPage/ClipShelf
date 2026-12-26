using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

/// <summary>--stream-probe: what the compositor really draws of the docking and how often. Everything stands far outside the screen and is never active, so nothing of it is seen.</summary>
internal static class StreamProbe
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; Directory.CreateDirectory(directory); var said = new List<string>(); Window? window = null; DockStream? stream = null;
        try
        {
            ThemeManager.Apply(new AppSettings { Theme = "Light" }); var rows = new StackPanel { Margin = new Thickness(16) }; for (int row = 0; row < 14; row++) rows.Children.Add(new TextBlock { Text = $"第 {row + 1} 条示例记录 Sample {row + 1}", FontSize = 14, Margin = new Thickness(0, 0, 0, 16) });
            window = new Window { Width = 420, Height = 560, Left = -20000, Top = 100, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.White, Content = rows }; window.Show(); await Task.Delay(400);
            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX; stream = DockStream.Open(); if (stream is null) throw new InvalidOperationException(DockStream.Trouble);
            var from = window.PointToScreen(new Point()); Rect shown = new(from.X, from.Y, window.ActualWidth * scale, window.ActualHeight * scale), seat = new(shown.Right - 7 * scale, shown.Top + 232 * scale, 5 * scale, 96 * scale);
            for (int go = 0; go < 4; go++) { var watch = Stopwatch.StartNew(); bool shot = stream.Shoot(window, out _, shown); said.Add($"picture {shot} in {watch.Elapsed.TotalMilliseconds:0.0} ms"); }
            stream.Shoot(window, out Vector beside, shown); stream.Lay(DockEdge.Right, shown, seat, beside, scale, 0, true); stream.BackShadow(); stream.Stand(1); await Task.Delay(200); Save(stream, directory, "open");
            foreach (double at in new[] { .5, .15, 0 }) { stream.Stand(at); await Task.Delay(120); Save(stream, directory, $"at-{at}"); }
            for (int run = 0; run < 3; run++)
            {
                stream.Stand(1); await Task.Delay(150); var live = stream; var times = new List<double>(); var seen = new List<int>(); bool stop = false; var clock = Stopwatch.StartNew();
                // Watched from aside. Each look asks this thread for the picture, so it must stay free, and looks are fewer than the refreshes.
                var eye = new Thread(() => { var film = new Eye(live.PictureHandle, (int)(shown.Height / 2 + FlightShadow.Reach * scale)); while (!stop) { _ = DwmFlush(); int edge = film.Edge(); times.Add(clock.Elapsed.TotalMilliseconds); seen.Add(edge); } film.Dispose(); }); eye.Start();
                await Task.Delay(60); double start = clock.Elapsed.TotalMilliseconds; stream.Go(0, MotionTokens.DockLengthOut, MotionTokens.DockDepthOut); double lasts = stream.Remaining; await Task.Delay((int)Math.Max(1, stream.Remaining) + 60); stop = true; eye.Join();
                var moved = Enumerable.Range(1, seen.Count - 1).Where(at => seen[at] != seen[at - 1]).ToArray(); var gaps = moved.Zip(moved.Skip(1), (one, next) => times[next] - times[one]).ToArray(); var looks = times.Zip(times.Skip(1), (one, next) => next - one).ToArray();
                said.Add($"told {lasts:0} ms; {moved.Length} different places over {(moved.Length > 1 ? times[moved[^1]] - times[moved[0]] : 0):0} ms, first after {(moved.Length > 0 ? times[moved[0]] - start : -1):0}; a look every {looks.Order().ElementAt(looks.Length / 2):0.0} ms; gaps {string.Join(' ', gaps.Select(gap => gap.ToString("0")))}");
                said.Add("   " + string.Join(' ', moved.Select(at => seen[at])));
            }
            // From one content and size to the next, the real window hidden meanwhile.
            var glide = PreviewGlide.Open(window) ?? throw new InvalidOperationException(PreviewGlide.Trouble); var time = Stopwatch.StartNew(); bool covered = await glide.Cover(); said.Add($"covered {covered} in {time.Elapsed.TotalMilliseconds:0} ms"); await Task.Delay(60); Save(glide.PictureHandle, glide.ShadowHandle, directory, "glide-0");
            foreach (var (wide, high, words) in new[] { (640d, 420d, "第二个画面"), (360d, 600d, "第三个画面") })
            {
                window.Content = new Border { Background = Brushes.Honeydew, Child = new TextBlock { Text = words, FontSize = 40, Margin = new Thickness(20) } }; window.Width = wide; window.Height = high; time.Restart(); var going = glide.Go(); while (!glide.Moving) await Task.Delay(1); said.Add($"set out after {time.Elapsed.TotalMilliseconds:0} ms, lasts {glide.Lasts:0}, {glide.From} to {glide.To}");
                await Task.Delay(60); Save(glide.PictureHandle, glide.ShadowHandle, directory, $"glide-{wide}-moving"); if (wide < 600) await going; else await Task.Delay(40);
            }
            await Task.Delay(60); said.Add($"covering {glide.Covering}, moving {glide.Moving}"); glide.Dispose();
        }
        catch (Exception caught) { said.Add(caught.ToString()); }
        finally { stream?.Dispose(); window?.Close(); }
        File.WriteAllLines(Path.Combine(directory, "stream.txt"), said); Application.Current.Shutdown();
    }

    private static void Save(DockStream stream, string directory, string name) => Save(stream.PictureHandle, stream.ShadowHandle, directory, name);
    private static void Save(nint picture, nint shadow, string directory, string name)
    {
        foreach (var (handle, part) in new[] { (picture, "picture"), (shadow, "shadow") })
        {
            GetWindowRect(handle, out var at); int wide = at.Right - at.Left, high = at.Bottom - at.Top; nint screen = GetDC(0), memory = CreateCompatibleDC(screen); nint bitmap = CreateCompatibleBitmap(screen, wide, high), old = SelectObject(memory, bitmap); PrintWindow(handle, memory, 2); SelectObject(memory, old);
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen); var file = new PngBitmapEncoder(); file.Frames.Add(BitmapFrame.Create(image)); using var output = File.Create(Path.Combine(directory, name + "-" + part + ".png")); file.Save(output);
        }
    }

    /// <summary>Where the picture begins in one line of its window.</summary>
    private sealed class Eye : IDisposable
    {
        private readonly nint handle, screen, memory, bitmap; private readonly int wide, row;
        internal Eye(nint handle, int row) { this.handle = handle; this.row = row; GetWindowRect(handle, out var at); wide = at.Right - at.Left; screen = GetDC(0); memory = CreateCompatibleDC(screen); bitmap = CreateCompatibleBitmap(screen, wide, at.Bottom - at.Top); SelectObject(memory, bitmap); }
        internal int Edge() { PrintWindow(handle, memory, 2); int low = 0, high = wide - 1; while (low < high) { int mid = (low + high) / 2; if ((GetPixel(memory, mid, row) & 0xFFFFFF) != 0) high = mid; else low = mid + 1; } return low; }
        public void Dispose() { DeleteDC(memory); DeleteObject(bitmap); ReleaseDC(0, screen); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint context, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint context, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint context, nint item);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint context, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint context);
}
