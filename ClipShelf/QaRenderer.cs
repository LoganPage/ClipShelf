using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipShelf;

public static class QaRenderer
{
    public static async Task RunAsync(string output, string? visualStyle = null)
    {
        Directory.CreateDirectory(output);
        var store = new HistoryStore(Path.Combine(Path.GetTempPath(), "ClipShelf-render-" + Guid.NewGuid().ToString("N")));
        DemoContent.Add(store); store.Settings.Theme = "Light";
        await Task.WhenAll(store.Items.Where(item => item.ImagePath is not null).Select(item => ThumbnailLoader.LoadAsync(item.ImagePath!)));
        var window = new MainWindow(store, demo: true) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000, ShowActivated = false };
        window.Show();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(output, "clipshelf-light.png"));
        store.Settings.Theme = "Dark"; window.ApplyPreferences();
        await WaitForThemeTransitionAsync(window);
        Capture(window, Path.Combine(output, "clipshelf-dark.png"));
        window.OpenSettings();
        await Task.Delay(220);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(output, "clipshelf-settings-dark.png"));
        var settings = (ContentControl)window.FindName("SettingsContent");
        var scroll = FindScroll(settings);
        scroll?.ScrollToVerticalOffset(580);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(output, "clipshelf-settings-history-dark.png"));
        scroll?.ScrollToEnd();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(output, "clipshelf-settings-shortcuts-dark.png"));
        store.Settings.Theme = "Light"; window.ApplyPreferences();
        await WaitForThemeTransitionAsync(window);
        window.OpenSettings();
        await Task.Delay(220);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Capture(window, Path.Combine(output, "clipshelf-settings-light.png"));
        window.Quit();
    }
    // Captures the real on-screen window, so DWM effects (acrylic, rounded frame) are included.
    // The window is shown briefly at the top-left of the primary work area.
    public static async Task RunLiveAsync(string output, string? visualStyle = null)
    {
        Directory.CreateDirectory(output);
        var store = new HistoryStore(Path.Combine(Path.GetTempPath(), "ClipShelf-render-" + Guid.NewGuid().ToString("N")));
        // Older filler records first, so the demo set stays on top and the list can scroll.
        for (int i = 8; i >= 1; i--) store.Add(new ClipItem { Text = $"示例记录 {i}：复制的文字会按时间排在这里。" });
        DemoContent.Add(store); store.Settings.Theme = "Light";
        await Task.WhenAll(store.Items.Where(item => item.ImagePath is not null).Select(item => ThumbnailLoader.LoadAsync(item.ImagePath!)));
        var area = SystemParameters.WorkArea;
        var window = new MainWindow(store, demo: true) { WindowStartupLocation = WindowStartupLocation.Manual, Left = area.Left + 80, Top = area.Top + 60, Topmost = true };
        window.Show(); window.Activate();
        foreach (string theme in new[] { "Light", "Dark" })
        {
            store.Settings.Theme = theme; window.ApplyPreferences(appearanceOnly: true);
            await WaitForThemeTransitionAsync(window);
            window.Activate(); await Task.Delay(900);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CaptureScreen(window, Path.Combine(output, $"clipshelf-live-{theme.ToLowerInvariant()}.png"));
            // Scrolled: under Glass the records pass beneath the floating header.
            var scroll = FindScroll((DependencyObject)window.FindName("HistoryList"));
            scroll?.ScrollToVerticalOffset(110);
            await Task.Delay(400); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CaptureScreen(window, Path.Combine(output, $"clipshelf-live-{theme.ToLowerInvariant()}-scrolled.png"));
            scroll?.ScrollToTop();
        }
        window.Quit();
    }
    private static void CaptureScreen(Window window, string path)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var r)) return;
        using var bitmap = new System.Drawing.Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) graphics.CopyFromScreen(r.Left, r.Top, 0, 0, bitmap.Size);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    private static async Task WaitForThemeTransitionAsync(Window window)
    {
        for (int attempt = 0; ThemeTransition.ActiveCount > 0 && attempt < 20; attempt++)
            await Task.Delay(25);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }
    private static ScrollViewer? FindScroll(DependencyObject obj)
    {
        if (obj is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++) if (FindScroll(VisualTreeHelper.GetChild(obj, i)) is ScrollViewer found) return found;
        return null;
    }
    private static void Capture(Window window, string path)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
