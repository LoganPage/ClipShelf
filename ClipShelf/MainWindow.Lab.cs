using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

public partial class MainWindow
{
    private LabWindow? labWindow;
    private readonly List<Guid> labSeededIds = new();
    private string? labFixtureDirectory;
    private int labSequence;

    internal bool IsKeylinesVisible => GridOverlay.ShowKeylines;
    internal bool IsGrid4pxVisible => GridOverlay.ShowGrid4px;
    internal int LabSeededCount => labSeededIds.Count;

    internal void ToggleLabWindow()
    {
        if (labWindow is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            labWindow.Close();
            return;
        }
        OpenLabWindow();
    }

    internal void OpenLabWindow()
    {
        if (labWindow is not null)
        {
            labWindow.RefreshState(); if (labWindow.WindowState == WindowState.Minimized) labWindow.WindowState = WindowState.Normal;
            labWindow.PositionBesideOwner();
            labWindow.Activate();
            return;
        }
        var panel = new LabWindow(this);
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(labWindow, panel)) labWindow = null;
        };
        labWindow = panel;
        panel.Show();
    }

    internal void KeepBoardOnTop(bool value) { Tuning = Tuning with { BoardOnTop = value }; Tuning.Save(Store.DirectoryPath); }

    private int settingsShown;
    /// <summary>From the board: takes this way for the settings and shows it once there and once back.</summary>
    internal async void ShowSettingsWay(string way)
    {
        Tuning = Tuning with { SettingsWay = way }; Tuning.Save(Store.DirectoryPath); labWindow?.RefreshState(); int mine = ++settingsShown;
        bool shown = SettingsOverlay.IsVisible; if (shown) CloseSettings(); else OpenSettings();
        await System.Threading.Tasks.Task.Delay(1100); if (mine != settingsShown || !IsVisible || SettingsOverlay.IsVisible == shown) return;
        if (shown) OpenSettings(); else CloseSettings();
    }

    private MotionDemoWindow? motionDemo;
    internal void OpenMotionDemo()
    {
        if (!RuntimeFeatureSwitches.OpenLabOnStart) return;
        if (motionDemo is not null) { motionDemo.Activate(); return; }
        motionDemo = new MotionDemoWindow { Owner = this };
        motionDemo.ProfileChanged += () => labWindow?.RefreshState();
        motionDemo.Closed += (_, _) => motionDemo = null;
        motionDemo.Show();
    }
    internal void RefreshMotionDemo() => motionDemo?.RefreshState();

    internal void CloseLabWindow()
    {
        motionDemo?.Close();
        if (labWindow is null) return;
        var panel = labWindow;
        labWindow = null;
        try { panel.Close(); } catch { }
    }

    internal void SetGridOverlay(bool? keylines, bool? grid4px)
    {
        if (keylines.HasValue) GridOverlay.ShowKeylines = keylines.Value;
        if (grid4px.HasValue) GridOverlay.ShowGrid4px = grid4px.Value;
        GridOverlay.Refresh();
    }

    internal void ApplyLabAppearance()
    {
        ApplyPreferences(appearanceOnly: true);
        GridOverlay.Refresh();
        labWindow?.RefreshState();
    }

    internal int SeedLabItems(int textCount, int fileCount, int imageCount)
    {
        textCount = Math.Clamp(textCount, 0, 500);
        fileCount = Math.Clamp(fileCount, 0, 200);
        imageCount = Math.Clamp(imageCount, 0, 100);
        int total = textCount + fileCount + imageCount;
        if (total == 0) return 0;

        string fixtureDir = EnsureLabFixtureDirectory();
        DateTimeOffset now = DateTimeOffset.Now;
        int added = 0;

        string[] textTemplates =
        {
            "https://github.com/LoganPage/ClipShelf/issues/{0}",
            "ClipShelf 栅格化布局测试文本 #{0}：检查中英文混排、行高与截断省略号效果。",
            "多行文本示例 #{0}\n第二行用于验证 MaxHeight 与 19 DIP 行高对齐是否自然。\n第三行会被省略号截断。",
            "SELECT id, kind, created_at FROM clip_items WHERE batch = {0} ORDER BY created_at DESC;"
        };
        string[] fileExtensions = { ".txt", ".md", ".json", ".csv", ".log" };
        Color[] imagePalettes =
        {
            Color.FromRgb(40, 112, 219),
            Color.FromRgb(16, 124, 16),
            Color.FromRgb(157, 93, 0),
            Color.FromRgb(135, 76, 191),
            Color.FromRgb(0, 130, 114),
            Color.FromRgb(196, 43, 28)
        };

        for (int i = 0; i < textCount; i++)
        {
            int seq = ++labSequence;
            string body = string.Format(CultureInfo.InvariantCulture, textTemplates[i % textTemplates.Length], seq);
            var item = new ClipItem
            {
                Kind = ClipKind.Text,
                Title = body,
                Text = body,
                CreatedAt = now.AddSeconds(-(total - added))
            };
            Store.Add(item);
            labSeededIds.Add(item.Id);
            added++;
        }

        for (int i = 0; i < fileCount; i++)
        {
            int seq = ++labSequence;
            string ext = fileExtensions[i % fileExtensions.Length];
            string fileName = $"LabSample-{seq:D3}{ext}";
            string filePath = Path.Combine(fixtureDir, fileName);
            File.WriteAllText(filePath, $"ClipShelf Lab File Fixture #{seq}\nCreated: {now:O}\nType: {ext}\n");
            var item = new ClipItem
            {
                Kind = ClipKind.File,
                Title = fileName,
                FilePaths = new List<string> { filePath },
                SourcePath = filePath,
                CreatedAt = now.AddSeconds(-(total - added))
            };
            Store.Add(item);
            labSeededIds.Add(item.Id);
            added++;
        }

        for (int i = 0; i < imageCount; i++)
        {
            int seq = ++labSequence;
            Color accent = imagePalettes[i % imagePalettes.Length];
            var item = new ClipItem
            {
                Kind = ClipKind.Image,
                Title = $"Lab截图-{seq:D3}.png",
                CreatedAt = now.AddSeconds(-(total - added))
            };
            item.ImagePath = Store.ImagePathFor(item.Id);
            item.SourcePath = item.ImagePath;
            RenderLabImage(item.ImagePath, accent, seq);
            Store.Add(item);
            labSeededIds.Add(item.Id);
            added++;
        }

        ShowStatus($"实验板已填充 {textCount} 条文本、{fileCount} 条文件、{imageCount} 条图片");
        labWindow?.RefreshState();
        return added;
    }

    internal int ClearLabSeededItems()
    {
        if (labSeededIds.Count == 0) return 0;
        int count = labSeededIds.Count;
        var ids = new List<Guid>(labSeededIds);
        labSeededIds.Clear();
        Store.Remove(ids);
        CleanupLabFixtures();
        ShowStatus($"已清除本次实验板填充的 {count} 条测试记录");
        labWindow?.RefreshState();
        return count;
    }

    private string EnsureLabFixtureDirectory()
    {
        if (labFixtureDirectory is null)
        {
            labFixtureDirectory = Path.Combine(Path.GetTempPath(), $"ClipShelf-lab-{Environment.ProcessId}-{Guid.NewGuid():N}");
        }
        Directory.CreateDirectory(labFixtureDirectory);
        return labFixtureDirectory;
    }

    private void CleanupLabFixtures()
    {
        if (labFixtureDirectory is null) return;
        string dir = labFixtureDirectory;
        labFixtureDirectory = null;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    private static void RenderLabImage(string outputPath, Color accent, int index)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var bg = new SolidColorBrush(Color.FromRgb(236, 240, 246));
        var accentBrush = new SolidColorBrush(accent);
        var lineBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(bg, null, new Rect(0, 0, 320, 200));
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(20, 18, 280, 164), 12, 12);
            dc.DrawRoundedRectangle(accentBrush, null, new Rect(36, 34, 40, 40), 8, 8);
            dc.DrawRoundedRectangle(lineBrush, null, new Rect(90, 40, 140, 12), 4, 4);
            dc.DrawRoundedRectangle(lineBrush, null, new Rect(90, 60, 96, 10), 4, 4);
            for (int row = 0; row < 3; row++)
                dc.DrawRoundedRectangle(lineBrush, null, new Rect(36, 94 + row * 24, 240 - row * 32, 12), 4, 4);

            var label = new FormattedText($"#{index:D3}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 14, Brushes.White, 1.0);
            dc.DrawText(label, new Point(36 + (40 - label.Width) / 2, 34 + (40 - label.Height) / 2));
        }

        var bitmap = new RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }
}
