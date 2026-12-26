using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Opens and closes the preview as one piece. The real window loads unseen (cloaked) while a clear window above carries its live
/// picture from the record to its place; then they change over. The preview itself never becomes a layered window.
/// </summary>
internal sealed class PreviewFlight : IDisposable
{
    private const int TransitionsDisabled = 3, ExtendedFrameBounds = 9, CloakAttribute = 13;
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(80); // For the content; a slow one arrives on the way.
    /// <summary>Tests without a desktop compositor: go on although nothing can be cloaked.</summary>
    internal static bool Rehearsal { get; set; }

    private readonly Window window;
    private readonly Func<Rect?> row;
    private readonly Canvas sky = new();
    private readonly Border frame = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    private readonly Canvas face = new();
    private readonly Rectangle picture = new();
    private readonly VisualBrush live = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false };
    private readonly ScaleTransform zoom = new();
    private readonly RectangleGeometry edge = new() { RadiusX = 8, RadiusY = 8 };
    private readonly ShadowSheet shadow = new();
    internal ShadowSheet Shadow => shadow;
    private Rect origin; // The clear window on the screen, in pixels.
    private double unit = 1, way; // Way: how far the motion itself is; Progress is what is seen of it.
    private bool leaving; // Set out from the window: it starts gently. Kept when it turns round, so nothing jumps.
    private Window? air;
    private Rect start, end;
    private bool fromRow, disposed;
    private int turn;
    // On the way the system's compositor carries the picture; without one the clear window does it all.
    private PreviewStream? stream;
    internal bool Streaming => stream is not null;
    private Rect startSeen, endSeen; // The same two places in pixels on the screen.

    internal double Progress { get; private set; }
    /// <summary>The real window is the one seen.</summary>
    internal bool Landed { get; private set; }
    internal Window? Air => air;
    internal Rect Start => start;
    internal Rect End => end;
    internal Rect Now { get; private set; }
    internal event Action? Moved;

    private PreviewFlight(Window window, Func<Rect?> row)
    {
        this.window = window; this.row = row;
        frame.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush"); frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        picture.Fill = live; face.RenderTransform = zoom; face.Children.Add(picture); frame.Child = face; frame.Clip = edge; sky.Children.Add(frame);
    }

    /// <summary>Hides the window before its first frame. Null where this cannot be done; the card then moves inside its window as before.</summary>
    internal static PreviewFlight? Prepare(Window window, Func<Rect?>? row)
    {
        if (row is null || !RuntimeFeatureSwitches.PanelLayout || !RuntimeFeatureSwitches.BoldMotion || !MotionPolicy.Allows(MotionDomain.Overlay)
            || window.Owner is not { IsVisible: true }) return null;
        var flight = new PreviewFlight(window, row);
        if (!flight.Cloak(true)) return null;
        uint off = 1; DwmSetWindowAttribute(flight.Handle, TransitionsDisabled, ref off, sizeof(uint));
        return flight;
    }

    private nint Handle => new WindowInteropHelper(window).Handle;
    private bool Cloak(bool on)
    {
        uint value = on ? 1u : 0; return DwmSetWindowAttribute(Handle, CloakAttribute, ref value, sizeof(uint)) == 0 || Rehearsal;
    }

    internal async void Open(Func<bool> ready)
    {
        int mine = ++turn; long began = Stopwatch.GetTimestamp();
        try
        {
            while (!ready() && Stopwatch.GetElapsedTime(began) < Patience) await Task.Delay(8);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (mine != turn || disposed) return;
            await Frames(1); if (mine != turn || disposed) return; // Its first picture has to be drawn before it can be taken.
            if (Stream(0)) { stream!.Show(); stream.ShowShadow(); Fly(1, Land); return; }
            Place(); shadow.Hand(true, mover => mover?.Invoke(0, 0, 0)); Apply(0); Lift();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (mine == turn && !disposed) Fly(1, Land);
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException) { if (!disposed) Land(); }
    }

    internal async void Close(Action gone)
    {
        int mine = ++turn;
        if (!Landed) { Fly(0, gone); return; }
        try
        {
            if (Stream(1))
            {
                stream!.Show(); await Frames(1); if (mine != turn || disposed) return;
                Landed = false; leaving = true; way = Progress = 1; stream.Cover(Handle, () => Cloak(true)); Fly(0, gone); return;
            }
            Place(); Progress = 1; MotionDriver.Current.Cancel(window, "flight-fade"); Apply(1); Lift();
            // The picture must be on the screen before the window under it goes.
            await Frames(2);
            if (mine != turn || disposed) return;
            // The system's shadow goes with the window; ours stands in from the same moment.
            Landed = false; leaving = true; way = 1; shadow.Hand(true, mover => { mover?.Invoke(0, 0, 0); Cloak(true); }); Fly(0, gone);
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException) { if (!disposed) gone(); }
    }

    /// <summary>The window took the size of its content while on the way.</summary>
    internal void Refit()
    {
        if (Landed || disposed) return;
        if (stream is not null) { Measure(); if (stream.Shoot(window, endSeen, unit)) stream.Lay(startSeen, endSeen, fromRow, unit, true); Apply(Progress); return; }
        if (air is not { IsVisible: true }) return;
        Place(); Apply(Progress);
    }

    /// <summary>Opened again on its way out.</summary>
    internal void Return()
    {
        turn++;
        if (stream is null && air is null) { Land(); return; }
        if (Landed) Clear(); else Fly(1, Land);
    }

    private void Fly(double to, Action arrived)
    {
        if (way == to) { window.Dispatcher.BeginInvoke(arrived); return; }
        int mine = turn; double Seen(double value) => leaving ? 1 - (1 - value) * Math.Abs(1 - value) : value; var spec = to > 0 ? MotionTokens.FlightIn : MotionTokens.FlightOut; stream?.Go(to, spec, Seen);
        MotionDriver.Current.Animate(window, "flight", way, to, spec, value => { way = value; Apply(Seen(value)); }, async () =>
        {
            while (stream is { Remaining: > 0 } ours) { await Task.Delay(Math.Max(1, (int)ours.Remaining)); if (mine != turn || disposed) return; }
            if (mine == turn && !disposed) arrived(); });
    }

    private void Land()
    {
        Landed = true; leaving = false; way = Progress = 1; if (stream is not null) { stream.Uncover(Handle, () => Cloak(false)); Clear(); return; }
        shadow.Hand(false, mover => { mover?.Invoke(0, 0, 0); Cloak(false); }); Clear();
    }

    private void Clear()
    {
        if (stream is not null) { int mine = turn; _ = Fade(); return; async Task Fade() { await Frames(1); if (mine != turn || stream is null) return; await Task.Delay(stream.Fade()); if (mine == turn) LeaveStream(); } }
        if (air is null) return;
        // The window is already there underneath; its shadow and title settle in as the picture goes.
        MotionDriver.Current.Animate(window, "flight-fade", frame.Opacity, 0, MotionTokens.Hover, value => frame.Opacity = value, () => { if (Landed) { air?.Hide(); shadow.Hide(); live.Visual = null; } });
    }

    internal void Apply(double at)
    {
        Progress = at; double p = Math.Clamp(at, 0, 1);
        double Mix(double a, double b) => a + (b - a) * p;
        var place = new Rect(Mix(start.X, end.X), Mix(start.Y, end.Y), Math.Max(1, Mix(start.Width, end.Width)), Math.Max(1, Mix(start.Height, end.Height)));
        Now = place; if (stream is not null) { Moved?.Invoke(); return; }
        Canvas.SetLeft(frame, place.X); Canvas.SetTop(frame, place.Y); frame.Width = place.Width; frame.Height = place.Height;
        edge.Rect = new Rect(place.Size); zoom.ScaleX = zoom.ScaleY = place.Width / end.Width;
        // At the record it takes over from the row, so it is clear there and whole soon after.
        frame.Opacity = fromRow ? Math.Clamp(p / .25, 0, 1) : p; picture.Opacity = fromRow ? Math.Clamp((p - .05) / .4, 0, 1) : 1;
        Shade(); Moved?.Invoke();
    }

    /// <summary>Grows with the window and is as deep as the system's when that takes over; the two are never seen together.</summary>
    private void Shade() => shadow.Cast(new Rect(origin.X + Now.X * unit, origin.Y + Now.Y * unit, Now.Width * unit, Now.Height * unit), Math.Clamp((Progress - .15) / .85, 0, 1), !Landed || window.IsActive);

    /// <summary>Takes a picture of the window and has everything stand at one end of the way. False where the clear window has to do it.</summary>
    private bool Stream(double at)
    {
        LeaveStream(); if (PreviewStream.Ready() is not { } ours) return false;
        try { Measure(); if (!ours.Shoot(window, endSeen, unit)) { PreviewStream.Drop(); return false; } ours.Stand(at); ours.Lay(startSeen, endSeen, fromRow, unit, at == 0 || window.IsActive); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { PreviewStream.Drop(); return false; }
        stream = ours; Apply(at); return true;
    }
    private void LeaveStream() { stream?.Hide(); stream = null; }

    /// <summary>Measures where the window and the record are now, in units from the corner of both.</summary>
    private Rect Measure()
    {
        if (DwmGetWindowAttribute(Handle, ExtendedFrameBounds, out var bounds, Marshal.SizeOf<Bounds>()) != 0 || bounds.Right <= bounds.Left) GetWindowRect(Handle, out bounds);
        var whole = new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        Rect? record = row(); fromRow = record is { Width: > 0, Height: > 0 };
        var small = new Rect(whole.X + whole.Width * .03, whole.Y + whole.Height * .03, whole.Width * .94, whole.Height * .94);
        Rect first = fromRow ? record!.Value : small, field = Rect.Union(first, whole); Rect way = field; field.Inflate(2, 2);
        field = new Rect(Math.Floor(field.X), Math.Floor(field.Y), Math.Ceiling(field.Width), Math.Ceiling(field.Height));
        double dpi = VisualTreeHelper.GetDpi(window).DpiScaleX; origin = field; unit = dpi; startSeen = first; endSeen = whole;
        Rect Own(Rect screen) => new((screen.X - field.X) / dpi, (screen.Y - field.Y) / dpi, screen.Width / dpi, screen.Height / dpi);
        start = Own(first); end = Own(whole); return way;
    }

    private void Place()
    {
        Rect way = Measure(), field = origin, whole = endSeen; double dpi = unit;
        air ??= Make();
        nint sheet = new WindowInteropHelper(air).EnsureHandle();
        air.Left = field.X / dpi; air.Top = field.Y / dpi; air.Width = field.Width / dpi; air.Height = field.Height / dpi;
        SetWindowPos(sheet, 0, (int)field.X, (int)field.Y, (int)field.Width, (int)field.Height, 0x10);
        shadow.Stand(air, way, dpi);
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0); Point corner = root.PointToScreen(new Point());
        live.Visual = root; live.Viewbox = new Rect(root.RenderSize); picture.Width = root.ActualWidth; picture.Height = root.ActualHeight;
        // The frame's own line takes one unit on each side.
        Canvas.SetLeft(picture, (corner.X - whole.X) / dpi - 1); Canvas.SetTop(picture, (corner.Y - whole.Y) / dpi - 1);
    }

    private Window Make()
    {
        var made = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Focusable = false, IsHitTestVisible = false, WindowStartupLocation = WindowStartupLocation.Manual, Owner = window.Owner, Topmost = window.Owner?.Topmost == true, Content = sky, Title = ""
        };
        // Clicks go through it, and it never takes the focus.
        made.SourceInitialized += (_, _) => { nint sheet = new WindowInteropHelper(made).Handle; SetWindowLong(sheet, -20, GetWindowLong(sheet, -20) | 0x20 | 0x80 | 0x08000000); };
        return made;
    }

    private void Lift()
    {
        if (!air!.IsVisible) air.Show();
        SetWindowPos(new WindowInteropHelper(air).Handle, 0, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // On top, without the focus.
        shadow.Lift(air);
    }

    internal static Task Frames(int count)
    {
        var done = new TaskCompletionSource(); TimeSpan last = TimeSpan.MinValue;
        void Next(object? sender, EventArgs e)
        {
            if (e is RenderingEventArgs { RenderingTime: var now }) { if (now == last) return; last = now; }
            if (--count >= 0) return;
            CompositionTarget.Rendering -= Next; done.TrySetResult();
        }
        CompositionTarget.Rendering += Next; return done.Task;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; turn++; MotionDriver.Current.Cancel(window, "flight"); MotionDriver.Current.Cancel(window, "flight-fade"); LeaveStream(); live.Visual = null; shadow.Dispose(); air?.Close(); air = null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Bounds value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
}
