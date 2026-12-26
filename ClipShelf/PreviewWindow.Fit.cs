using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// In the panel layout the preview is as large as what it shows: a picture is seen whole and never enlarged, a short text gets a small
/// window, a document a readable page. A size the user drags is kept until the preview closes.
/// </summary>
public sealed partial class PreviewWindow
{
    private const double SideRoom = 70, LeastWidth = 480, LeastHeight = 240, MostWidth = 1200, ReadingWidth = 860, Long = 2.6;
    private static bool Fits => RuntimeFeatureSwitches.PanelLayout;
    private readonly Grid contentHost = new() { ClipToBounds = true, Margin = new(10, 0, 10, 10) };
    private Size natural; // What the picture takes at its own size; empty for pages, which are as wide as the window.
    private int fittedRecord = -1;
    private bool fitting, sizedByUser;
    internal bool SizedByUser => sizedByUser;
    internal Rect PictureBounds => image.IsVisible ? BoundsInWindow(image) : Rect.Empty;

    /// <summary>The width of the picture before the user's zoom.</summary>
    private double PictureWidth()
    {
        double room = Math.Max(240, ActualWidth - SideRoom);
        if (!Fits || natural.Width <= 0) return room;
        double width = Math.Min(Math.Max(1, ActualWidth - SideRoom), natural.Width), high = contentHost.ActualHeight - 22;
        return natural.Height > natural.Width * Long || high <= 0 ? width : Math.Min(width, high * natural.Width / natural.Height);
    }

    /// <summary>Pictures are decoded for the largest window they may get, so a small window does not make the next one coarse.</summary>
    private int PictureDetail(double dpi) => Fits ? Math.Clamp((int)((Math.Max(Most().Width, ActualWidth) - SideRoom) * dpi), 480, 2400) : Math.Clamp((int)((ActualWidth - SideRoom) * dpi), 480, 1800);

    private Size Most()
    {
        Rect area = Area(); return new(Math.Min(MostWidth, area.Width * .86), area.Height * .88);
    }

    /// <summary>Notes the picture's own size; true when it is one the window can follow.</summary>
    private void Know(RenderedPage page)
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        natural = PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Image ? new Size(page.Image.PixelWidth / dpi, page.Image.PixelHeight / dpi) : default;
    }

    /// <summary>Once per record, when its content is there.</summary>
    private void Fit()
    {
        if (!Fits || !IsLoaded || closing || sizedByUser || WindowState != WindowState.Normal || fittedRecord == session.Index) return;
        if (session.Presented is { Quality: PreviewQuality.Thumbnail } && session.Error is null) return; // Its size says nothing about the real one.
        Size most = Most(); double chromeWide = ActualWidth - contentHost.ActualWidth, chromeHigh = ActualHeight - contentHost.ActualHeight;
        if (contentHost.ActualWidth <= 0) return;
        double width, height;
        if (session.Error is not null) (width, height) = (580, 380);
        else if (displayedSpreadsheet is { } sheet) (width, height) = (chromeWide + 24 + 52 + 136 * Math.Max(3, sheet.ColumnCount) + 20, chromeHigh + 16 + 32 * (sheet.Rows.Count + 1) + 40);
        else if (displayedText is { } text)
        {
            var view = displayedTextViewModel; int longest = 0, run = 0, lines = 1;
            foreach (char letter in text.Text) { if (letter == '\n') { lines++; run = 0; } else longest = Math.Max(longest, run += letter > 0x2E80 ? 2 : 1); }
            double wide = lines > 1 || longest > 0 ? longest * (view?.Result.Monospace == true ? 8.9 : 8.2) : 0;
            width = chromeWide + 20 + 36 + 24 + (view?.ShowLineNumbers == true ? 48 : 0) + wide;
            width = Math.Clamp(width, LeastWidth, Math.Min(ReadingWidth, most.Width)); height = most.Height;
            // Only a text that may be short is worth laying out twice.
            if (text.Text.Length < 6000 && lines < 80) { Give(width, ActualHeight); textPanel.UpdateLayout(); height = chromeHigh + 20 + textPanel.DesiredSize.Height + 8; }
        }
        else if (displayed is { } page)
        {
            double room = most.Width - SideRoom, tall = most.Height - chromeHigh - 22, ratio = page.Image.PixelHeight / (double)Math.Max(1, page.Image.PixelWidth);
            if (natural.Width > 0)
            {
                bool strip = ratio > Long; // A long screenshot is read from the top, not shrunk to a thread.
                double seen = Math.Min(natural.Width, strip ? Math.Min(room, 640) : Math.Min(room, tall / ratio));
                (width, height) = (seen + SideRoom, chromeHigh + 22 + seen * ratio);
            }
            else { double seen = ratio > 1 ? Math.Min(room, ReadingWidth - SideRoom) : Math.Min(room, tall / ratio); (width, height) = (seen + SideRoom, chromeHigh + 22 + seen * ratio); }
        }
        else return;
        fittedRecord = session.Index;
        Give(Math.Clamp(width, Math.Min(LeastWidth, most.Width), most.Width), Math.Clamp(height, Math.Min(LeastHeight, most.Height), most.Height));
        if (image.IsVisible) { previous.Source = null; image.Width = previous.Width = PictureWidth() * visualZoom; }
        flight?.Refit();
    }

    /// <summary>Resizes about the window's own middle and keeps it on its screen.</summary>
    private void Give(double width, double height)
    {
        nint handle = new WindowInteropHelper(this).Handle; if (handle == 0 || !GetWindowRect(handle, out var now)) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; Rect area = Area(); area.Scale(dpi, dpi);
        double wide = Math.Round(width * dpi), high = Math.Round(height * dpi), x = (now.Left + now.Right - wide) / 2, y = (now.Top + now.Bottom - high) / 2;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - wide)); y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - high));
        fitting = true;
        try { using (PreviewMetrics.Measure("window-size")) SetWindowPos(handle, 0, (int)x, (int)y, (int)wide, (int)high, 0x4 | 0x10); using (PreviewMetrics.Measure("window-layout")) UpdateLayout(); }
        finally { fitting = false; }
    }

    private readonly System.Windows.Threading.DispatcherTimer zoomIdle = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private bool zoomShown;

    /// <summary>A window no larger than its picture has no free corner: the zoom keys come with the pointer and leave when it rests.</summary>
    private void HideZoomWhenIdle()
    {
        zoomControls.Opacity = 0; zoomControls.IsHitTestVisible = false; Point last = default;
        contentHost.MouseMove += (_, e) => { var now = e.GetPosition(this); if (now == last) return; last = now; ShowZoom(); };
        contentHost.MouseLeave += (_, _) => { if (!zoomControls.IsKeyboardFocusWithin) TurnZoom(false); };
        zoomControls.GotKeyboardFocus += (_, _) => ShowZoom();
        zoomIdle.Tick += (_, _) => { if (!zoomControls.IsMouseOver && !zoomControls.IsKeyboardFocusWithin) TurnZoom(false); };
    }
    private void ShowZoom() { TurnZoom(true); zoomIdle.Stop(); zoomIdle.Start(); }
    private void TurnZoom(bool on)
    {
        if (!on) zoomIdle.Stop();
        if (zoomShown == on) return;
        zoomShown = on; zoomControls.IsHitTestVisible = on;
        MotionDriver.Current.Animate(zoomControls, "zoom-fade", zoomControls.Opacity, on ? 1 : 0, MotionTokens.Hover, value => zoomControls.Opacity = Math.Clamp(value, 0, 1));
    }

    private Rect Area()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; var info = new Screen { Size = Marshal.SizeOf<Screen>() };
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return SystemParameters.WorkArea;
        return new Rect(info.Work.Left / dpi, info.Work.Top / dpi, (info.Work.Right - info.Work.Left) / dpi, (info.Work.Bottom - info.Work.Top) / dpi);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Edges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Screen { public int Size; public Edges All, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Edges bounds);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint fallback);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref Screen info);
}
