using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ClipShelf;

/// <summary>
/// The docked shelf growing out of a short bar at the screen edge and drawing back into it. The real window waits out of
/// sight past the edge; a clear window carries its live picture, and is itself the bar while the shelf is away.
/// </summary>
internal sealed class DockFlight : IDisposable
{
    internal const double BarLength = 96, BarDepth = 5, BarGap = 2, SwollenDepth = 9;
    private readonly Window shelf;
    private readonly Action grabbed;
    private readonly Rectangle catcher = new() { Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) }; // The gap behind the bar and its rim take a press too.
    private readonly Canvas sky = new() { ClipToBounds = true };
    // Nothing in here is laid out or redrawn on the way: the picture lies still and only the opening over it grows.
    private readonly Canvas stage = new();
    private readonly Rectangle ground = new(), picture = new(), bar = new();
    private readonly ShadowSheet shadow = new();
    internal ShadowSheet Shadow => shadow;
    private bool deep; // The shelf is the active window and casts the deeper shadow.
    private readonly Path rim = new() { StrokeThickness = 1 };
    private readonly VisualBrush live = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false };
    private readonly RectangleGeometry opening = new();
    private Vector inset; // From the frame Windows shows to the first point the shelf itself draws.
    private Window? air;
    private DockEdge edge;
    private Rect shown, seat, field, band; // Physical pixels on the screen.
    private double scale = 1, depth, length, swell;
    private int turn;
    // On the way the compositor carries the picture; the clear window only has the bar, at rest. Without a compositor it does everything itself.
    private DockStream? stream;
    private bool streaming, refused;
    private Vector beside; // From the frame Windows shows to the corner of the window as Windows counts it.
    internal DockStream? Stream => stream;
    internal bool Streaming => streaming;

    internal DockFlight(Window shelf, Action grabbed)
    {
        this.shelf = shelf; this.grabbed = grabbed;
        ground.SetResourceReference(Shape.FillProperty, "BackgroundBrush"); rim.SetResourceReference(Shape.StrokeProperty, "BorderBrush"); bar.SetResourceReference(Shape.FillProperty, "MutedBrush");
        picture.Fill = live; rim.Data = opening; stage.Clip = opening; foreach (var part in new[] { ground, picture, bar }) stage.Children.Add(part); sky.Children.Add(catcher); sky.Children.Add(stage); sky.Children.Add(rim);
        sky.MouseDown += (_, e) => { e.Handled = true; if (Away && e.ChangedButton == System.Windows.Input.MouseButton.Left) this.grabbed(); };
    }

    /// <summary>The real window is past the edge and this picture stands for it.</summary>
    internal bool Away { get; private set; }
    internal bool Running { get; private set; }
    internal double Depth => depth;
    internal Rect Now { get; private set; }
    internal Rect Seat => seat;
    internal Window? Air => air;
    internal event Action? Moved;

    /// <summary>Draws the shelf back to the bar at the bar's own remembered place. The caller's window moves away once the picture covers it.</summary>
    internal async void Hide(DockEdge edge, Rect shown, double scale, Rect bar, Rect room, Action<Action<nint, int, int>?> moveAway, bool animate)
    {
        int mine = ++turn;
        this.edge = edge; this.shown = shown; this.scale = scale; seat = bar; band = room;
        if (!Away)
        {
            depth = length = 1; swell = 0; deep = shelf.IsActive;
            if (animate && Shoot())
            {
                streaming = Running = true; stream!.Lay(edge, shown, seat, beside, scale, 0, deep); stream.Stand(1); stream.ShowPicture(); await PreviewFlight.Frames(2); if (mine != turn) return;
                Away = true; stream.Hand(true, moveAway); Go(0, MotionTokens.DockLengthOut, MotionTokens.DockDepthOut, Rest); return;
            }
            Solid(); Spread(); Draw(); Lift();
            if (animate) { Running = true; await PreviewFlight.Frames(2); if (mine != turn) return; }
            Away = true; shadow.Hand(true, moveAway);
        }
        else if (!streaming) Spread();
        if (!animate) { EndStream(); Spread(); MotionDriver.Current.Cancel(shelf, "dock-depth"); MotionDriver.Current.Cancel(shelf, "dock-length"); depth = length = 0; Rest(); return; }
        // It gets shorter first, then goes into the edge.
        Go(0, MotionTokens.DockLengthOut, MotionTokens.DockDepthOut, Rest);
    }

    internal void Show(Rect shown, Action<Action<nint, int, int>?> moveBack, bool animate)
    {
        ++turn; this.shown = shown;
        if (!Away) { Running = false; Drop(); moveBack(null); return; }
        if (!animate) { Cancel(); Away = false; moveBack(null); Drop(); return; }
        if (streaming || Shoot())
        {
            if (!streaming) { streaming = true; stream!.Lay(edge, shown, seat, beside, scale, swell, deep = true); stream.Stand(0); stream.Hand(true, mover => mover?.Invoke(0, 0, 0)); stream.ShowPicture(); Unseat(); }
            Go(1, MotionTokens.DockLengthIn, MotionTokens.DockDepthIn, () => { Away = false; stream!.Hand(false, moveBack); Leave(); }); return;
        }
        deep = true; Spread(); Draw(); Lift();
        Go(1, MotionTokens.DockLengthIn, MotionTokens.DockDepthIn, () => { Away = false; shadow.Hand(false, moveBack); Leave(); });
    }

    /// <summary>The bar follows the hand along the edge.</summary>
    internal void Slide(Rect to, Rect along)
    {
        seat = to; if (air is null) return;
        // Beyond the window it was given, that becomes as long as the edge, once.
        if (field.Contains(seat)) Draw(); else { band = Rect.Union(band, along); Field(); }
    }

    /// <summary>The bar answers a pointer at the edge before anything opens.</summary>
    internal void Swell(bool on)
    {
        if (!Away || Running || air is null) return;
        MotionDriver.Current.Animate(shelf, "dock-swell", swell, on ? 1 : 0, MotionTokens.Hover, value => { swell = value; if (!Running) Draw(); });
    }

    internal void SetVisible(bool visible)
    {
        if (!Away || air is null) return;
        if (visible) Lift(); else { air.Hide(); shadow.Window?.Hide(); }
    }

    /// <summary>Gives up at once, without moving anything.</summary>
    internal void Drop() { ++turn; Cancel(); Away = false; air?.Hide(); shadow.Hide(); Solid(); live.Visual = null; EndStream(); }

    /// <summary>Docked and at leisure: everything the first way needs is made now, not at its first steps.</summary>
    internal void Warm()
    {
        if (stream is not null || Away || Running || !DockStream.Allowed || !Shoot()) return;
        stream!.Lay(DockEdge.Right, new Rect(0, 0, 400, 400), new Rect(390, 150, 10, 96), default, 1, 0, true); stream.Stand(0); stream.Go(1, MotionTokens.DockLengthIn, MotionTokens.DockDepthIn);
    }

    /// <summary>A fresh picture of the shelf for the compositor. Once refused, the clear window does it from then on.</summary>
    private bool Shoot()
    {
        if (refused || !DockStream.Allowed || !shelf.IsVisible) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            stream ??= DockStream.Open(); if (stream is null) break;
            Vector stands = default; if (stream.Shoot(shelf, out stands, shown)) { if (!Away) beside = stands; return true; }
            stream.Dispose(); stream = null; // A display driver that went away takes everything with it.
        }
        refused = true; return false;
    }

    private void EndStream() { if (!streaming) return; streaming = false; stream?.Hide(); }
    /// <summary>The bar at rest goes once the same bar is drawn by the compositor.</summary>
    private async void Unseat() { int mine = turn; await PreviewFlight.Frames(2); if (mine == turn && streaming) air?.Hide(); }

    private void Solid() { MotionDriver.Current.Cancel(shelf, "dock-fade"); stage.Opacity = 1; }

    private void Cancel() { Running = false; foreach (string channel in new[] { "dock-depth", "dock-length", "dock-swell" }) MotionDriver.Current.Cancel(shelf, channel); }

    private void Go(double to, MotionSpec along, MotionSpec across, Action arrived)
    {
        int mine = turn, left = 2; Running = true; if (streaming) stream!.Go(to, along, across);
        async void One()
        {
            if (--left > 0 || mine != turn) return;
            if (streaming) while (stream!.Remaining > 0) { await Task.Delay(Math.Max(1, (int)stream.Remaining)); if (mine != turn) return; }
            Running = false; arrived();
        }
        void Run(string channel, double from, MotionSpec spec, Action<double> apply) { if (from == to) { MotionDriver.Current.Cancel(shelf, channel); One(); } else MotionDriver.Current.Animate(shelf, channel, from, to, spec, apply, One); }
        Run("dock-length", length, along, value => { length = value; Draw(); }); Run("dock-depth", depth, across, value => { depth = value; Draw(); });
    }

    private void Rest()
    {
        // The clear window keeps its size: given another, it would show its old picture in the wrong place for a frame.
        // Where it is clear, presses go through it to what is behind.
        MotionDriver.Current.Cancel(shelf, "dock-swell"); swell = 0; live.Visual = null;
        if (streaming) { Settle(); return; }
        Draw(); Lift();
    }

    /// <summary>The bar at rest is there before the compositor's goes.</summary>
    private async void Settle()
    {
        int mine = turn; streaming = false; Solid(); Field(); Draw(); Lift(); streaming = true; await PreviewFlight.Frames(3); if (mine == turn) EndStream();
    }

    private async void Leave()
    {
        // The words are drawn a little sharper in the real window; they pass into each other instead of jumping.
        int mine = turn; await PreviewFlight.Frames(2); if (mine != turn) return;
        if (streaming) { await Task.Delay((int)stream!.Fade()); if (mine == turn) Drop(); return; }
        MotionDriver.Current.Animate(shelf, "dock-fade", 1, 0, MotionTokens.Hover, value => stage.Opacity = Math.Clamp(value, 0, 1), () => { if (mine == turn) Drop(); });
    }

    /// <param name="place">The middle of the bar along the screen's edge, 0 to 1; none yet: the middle of the shelf.</param>
    internal static Rect SeatFor(DockEdge edge, Rect shown, Rect work, double? place, double scale)
    {
        double deep = BarDepth * scale, gap = BarGap * scale, size = BarLength * scale; bool top = edge == DockEdge.Top;
        double from = top ? work.Left : work.Top, whole = top ? work.Width : work.Height;
        double middle = place is { } kept ? from + whole * kept : top ? shown.Left + shown.Width / 2 : shown.Top + shown.Height / 2;
        // Clear of the corners, so the bar never lies in a corner of the screen.
        double low = from + 16 * scale, start = Math.Clamp(middle - size / 2, low, Math.Max(low, from + whole - 16 * scale - size));
        return edge switch
        {
            DockEdge.Top => new Rect(start, shown.Top + gap, size, deep),
            DockEdge.Left => new Rect(shown.Left + gap, start, deep, size),
            _ => new Rect(shown.Right - gap - deep, start, deep, size)
        };
    }

    private void Spread()
    {
        if (VisualTreeHelper.GetChildrenCount(shelf) == 0) { Field(); return; }
        var root = (FrameworkElement)VisualTreeHelper.GetChild(shelf, 0);
        // Asked only while the window stands in its place; past the edge the last answer holds.
        if (!Away) { var corner = root.PointToScreen(new Point()); inset = new Vector(corner.X - shown.X, corner.Y - shown.Y); if (Math.Abs(inset.X) > 20 * scale || Math.Abs(inset.Y) > 20 * scale) inset = default; }
        live.Visual = root; live.Viewbox = new Rect(root.RenderSize); picture.Width = root.ActualWidth; picture.Height = root.ActualHeight;
        if (picture.CacheMode is not BitmapCache { RenderAtScale: var kept } || kept != scale) picture.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        Field();
    }

    private void Stand() { Canvas.SetLeft(picture, (shown.X + inset.X - field.X) / scale); Canvas.SetTop(picture, (shown.Y + inset.Y - field.Y) / scale); }

    private void Field()
    {
        Rect room = seat; room.Inflate(12 * scale, 12 * scale); room.Union(shown); room.Union(band); room.Inflate(2, 2);
        // On the way it only ever gets larger.
        if (Away && field.Contains(room)) { Stand(); Draw(); return; }
        field = new Rect(Math.Floor(room.X), Math.Floor(room.Y), Math.Ceiling(room.Width), Math.Ceiling(room.Height));
        air ??= Make(sky); nint handle = new WindowInteropHelper(air).EnsureHandle();
        // Everything is in its new place before the window takes its new size.
        foreach (var part in new[] { ground, bar }) { part.Width = field.Width / scale; part.Height = field.Height / scale; }
        shadow.Stand(air, Rect.Union(shown, seat), scale); Stand(); Draw();
        SetWindowPos(handle, -1, (int)field.X, (int)field.Y, (int)field.Width, (int)field.Height, 0x10);
        air.Cursor = edge == DockEdge.Top ? System.Windows.Input.Cursors.SizeWE : System.Windows.Input.Cursors.SizeNS;
    }

    private void Draw()
    {
        double d = Math.Clamp(depth, 0, 1), l = Math.Clamp(length, 0, 1), more = swell * (SwollenDepth - BarDepth) * scale * (1 - d);
        static double Mix(double a, double b, double t) => a + (b - a) * t;
        bool top = edge == DockEdge.Top; double across = top ? l : d, down = top ? d : l;
        double x = Mix(seat.Left, shown.Left, across), right = Mix(seat.Right, shown.Right, across), y = Mix(seat.Top, shown.Top, down), bottom = Mix(seat.Bottom, shown.Bottom, down);
        if (edge == DockEdge.Top) bottom += more; else if (edge == DockEdge.Left) right += more; else x -= more;
        Now = new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
        if (streaming) { Moved?.Invoke(); return; }
        Rect own = new((x - field.X) / scale, (y - field.Y) / scale, Now.Width / scale, Now.Height / scale);
        double radius = Math.Min(8, Math.Min(own.Width, own.Height) / 2); opening.Rect = own; opening.RadiusX = opening.RadiusY = radius;
        shadow.Cast(Now, Math.Clamp((d - .1) / .9, 0, 1), deep);
        picture.Opacity = Math.Clamp((d - .12) / .5, 0, 1); bar.Opacity = Math.Clamp(1 - d / .18, 0, 1);
        // The light window has no line of its own, so this one is gone before they change over.
        rim.Opacity = (ThemeManager.IsDark ? 1 : Math.Clamp((1 - d) * 5, 0, 1)) * (1 - bar.Opacity);
        catcher.Width = seat.Width / scale + 6; catcher.Height = seat.Height / scale + 6; Canvas.SetLeft(catcher, (seat.X - field.X) / scale - 3); Canvas.SetTop(catcher, (seat.Y - field.Y) / scale - 3);
        Moved?.Invoke();
    }

    private void Lift()
    {
        if (!shelf.IsVisible) return;
        if (!air!.IsVisible) air.Show();
        SetWindowPos(new WindowInteropHelper(air).Handle, -1, (int)field.X, (int)field.Y, (int)field.Width, (int)field.Height, 0x10);
        shadow.Lift(air);
    }

    internal static Window Make(UIElement content)
    {
        // No owner: anything the shelf owns and shows holds it open.
        var made = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            Focusable = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = 1, Height = 1, Content = content, Title = "ClipShelf 贴边"
        };
        made.SourceInitialized += (_, _) => { nint handle = new WindowInteropHelper(made).Handle; SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x80 | 0x08000000); };
        return made;
    }

    public void Dispose() { Drop(); stream?.Dispose(); stream = null; shadow.Dispose(); air?.Close(); air = null; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
}

/// <summary>The bar beside the open shelf, when it was put where the shelf does not reach: still there to be taken and moved.</summary>
internal sealed class BarHandle(Action grabbed) : IDisposable
{
    private Window? window;
    private Rect at;
    internal bool IsShown => window is { IsVisible: true };

    internal void Show(DockEdge edge, Rect seat, double scale)
    {
        if (IsShown && at == seat) return;
        if (window is null)
        {
            var bar = new Border { Margin = new Thickness(3) }; bar.SetResourceReference(Border.BackgroundProperty, "MutedBrush"); bar.CornerRadius = new CornerRadius(DockFlight.BarDepth / 2);
            var sky = new Border { Child = bar, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) }; sky.MouseLeftButtonDown += (_, e) => { e.Handled = true; grabbed(); };
            window = DockFlight.Make(sky);
        }
        at = seat; Rect room = seat; room.Inflate(3 * scale, 3 * scale); window.Cursor = edge == DockEdge.Top ? System.Windows.Input.Cursors.SizeWE : System.Windows.Input.Cursors.SizeNS;
        nint handle = new WindowInteropHelper(window).EnsureHandle(); void Set() => SetWindowPos(handle, -1, (int)Math.Round(room.X), (int)Math.Round(room.Y), (int)Math.Round(room.Width), (int)Math.Round(room.Height), 0x10);
        Set(); if (!window.IsVisible) { window.Show(); Set(); }
    }

    internal void Hide() { if (IsShown) window!.Hide(); }
    public void Dispose() { window?.Close(); window = null; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
