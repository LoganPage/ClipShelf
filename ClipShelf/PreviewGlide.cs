using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.UI.Composition;
using Vector = System.Windows.Vector;

namespace ClipShelf;

/// <summary>
/// From one record to the next in an open preview: the picture of the last one stays where it is, the next one comes up over it, and the
/// frame goes from the one size to the other. The real window takes its new size and content unseen underneath and changes over at the end.
/// </summary>
internal sealed class PreviewGlide : SystemStage
{
    private const int ExtendedFrameBounds = 9, CloakAttribute = 13;
    private readonly Window window;
    private readonly Pane picture, shade;
    private readonly SpriteVisual ground, last, next, cast;
    private readonly ShapeVisual rim;
    private readonly ContainerVisual stage;
    private readonly CompositionRoundedRectangleGeometry opening, line;
    private readonly CompositionSpriteShape stroke;
    private readonly CompositionNineGridBrush active, resting;
    private readonly MotionValue along = new(1, MotionTokens.PreviewTurn);
    private readonly Stopwatch clock = new();
    private CompositionDrawingSurface? lastSurface, nextSurface;
    private Rect from, to, field;
    private double lasts;
    private int turn;

    /// <summary>The real window is hidden and the picture stands for it.</summary>
    internal bool Covering { get; private set; }
    /// <summary>On the way from one size to the other.</summary>
    internal bool Moving { get; private set; }
    internal Rect From => from;
    internal Rect To => to;
    internal double Lasts => lasts;
    internal nint PictureHandle => picture.Handle;
    internal nint ShadowHandle => shade.Handle;
    internal static string? Trouble { get; private set; }

    internal static PreviewGlide? Open(Window window)
    {
        if (!DockStream.Allowed) return null;
        try { return new PreviewGlide(window); } catch (Exception error) when (error is COMException or InvalidCastException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or UnauthorizedAccessException) { Trouble = error.ToString(); return null; }
    }

    private PreviewGlide(Window window)
    {
        this.window = window; shade = new Pane(compositor); picture = new Pane(compositor);
        foreach (string name in new[] { "P", "X", "Y", "R", "B", "Side", "Foot", "Round", "Line" }) way.InsertScalar(name, 0);
        ground = compositor.CreateSpriteVisual(); last = compositor.CreateSpriteVisual(); next = compositor.CreateSpriteVisual(); cast = compositor.CreateSpriteVisual(); stage = compositor.CreateContainerVisual(); rim = compositor.CreateShapeVisual();
        opening = compositor.CreateRoundedRectangleGeometry(); line = compositor.CreateRoundedRectangleGeometry(); stroke = compositor.CreateSpriteShape(line); rim.Shapes.Add(stroke); stage.Clip = compositor.CreateGeometricClip(opening);
        foreach (var part in new[] { ground, last, next }) stage.Children.InsertAtTop(part);
        picture.Root.Children.InsertAtTop(stage); picture.Root.Children.InsertAtTop(rim); shade.Root.Children.InsertAtTop(cast); active = Shadow("active"); resting = Shadow("resting");
        Follow(opening, "Offset", "Vector2(w.X, w.Y)"); Follow(opening, "Size", "Vector2(Max(1, w.R - w.X), Max(1, w.B - w.Y))"); Follow(opening, "CornerRadius", "Vector2(w.Round, w.Round)");
        // The system draws the window's own line itself; in its picture there is black instead. Ours lies on it, all the way.
        Follow(line, "Offset", "Vector2(w.X + w.Line / 2, w.Y + w.Line / 2)"); Follow(line, "Size", "Vector2(Max(1, w.R - w.X - w.Line), Max(1, w.B - w.Y - w.Line))"); Follow(line, "CornerRadius", "Vector2(w.Round - w.Line / 2, w.Round - w.Line / 2)");
        // The last picture stays whole below, so nothing shines through while the next one comes.
        Follow(next, "Opacity", "Clamp(w.P / 0.7, 0, 1)");
        Follow(cast, "Offset", "Vector3(w.X - w.Side, w.Y - w.Side, 0)"); Follow(cast, "Size", "Vector2(w.R - w.X + 2 * w.Side, w.B - w.Y + w.Side + w.Foot)");
    }

    private nint Real => new WindowInteropHelper(window).Handle;
    private double Scale => System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
    private Rect Frame()
    {
        if (DwmGetWindowAttribute(Real, ExtendedFrameBounds, out var seen, Marshal.SizeOf<Bounds>()) != 0 || seen.Right <= seen.Left) GetWindowRect(Real, out seen);
        return new Rect(seen.Left, seen.Top, seen.Right - seen.Left, seen.Bottom - seen.Top);
    }
    private Rect Now { get { double at = Math.Clamp(along.Current, 0, 1); double Mix(double a, double b) => a + (b - a) * at; return new Rect(new Point(Mix(from.X, to.X), Mix(from.Y, to.Y)), new Point(Mix(from.Right, to.Right), Mix(from.Bottom, to.Bottom))); } }

    /// <summary>Puts a picture of the window over it, then hides the window. False when that cannot be done; nothing has changed then.</summary>
    internal async Task<bool> Cover()
    {
        int mine = ++turn; if (Covering) return true;
        var frame = Frame(); var taken = Capture(window, nextSurface, out var beside, frame); if (taken is null) return false;
        nextSurface = taken; from = to = frame; last.Brush = null; along.Snap(1); clock.Reset(); Lay(); /* the field first, pictures stand within it */ Show(next, taken, frame, beside); way.StopAnimation("P"); way.InsertScalar("P", 1); picture.Put(true);
        await PreviewFlight.Frames(1); if (mine != turn) return false;
        _ = DwmFlush(); Swap(true); _ = DwmFlush(); if (!Cloak(true)) { Swap(false); Leave(); return false; } _ = DwmFlush(); Aside(false);
        return Covering = true;
    }

    /// <summary>The window has its new content and size: goes there. Asked again on the way, it turns to the newest from where it is.</summary>
    internal async Task Go()
    {
        int mine = ++turn; if (!Covering) return;
        // The one coming up is to be seen first; cut off half-way it would jump to full.
        while (Moving && Ahead() < .7) { await Task.Delay(8); if (mine != turn || !Covering) return; }
        window.UpdateLayout(); await PreviewFlight.Frames(2); if (mine != turn || !Covering) return;
        _ = DwmFlush(); along.Advance(clock.Elapsed.TotalSeconds * RuntimeFeatureSwitches.MotionTimeScale); clock.Reset(); var here = Now; var frame = Frame();
        (lastSurface, nextSurface) = (nextSurface, lastSurface); last.Brush = next.Brush; last.Size = next.Size; Vector3 stood = next.Offset + new Vector3((float)field.X, (float)field.Y, 0);
        var taken = Capture(window, nextSurface, out var beside, frame); if (taken is null) { Leave(); return; }
        nextSurface = taken; from = here; to = frame; along.Snap(0); along.Retarget(1, MotionTokens.PreviewTurn); way.StopAnimation("P"); way.InsertScalar("P", 0); Lay(); last.Offset = stood - new Vector3((float)field.X, (float)field.Y, 0); Show(next, taken, frame, beside);
        lasts = Told(); Moving = true; clock.Restart(); await Task.Delay(TimeSpan.FromMilliseconds(lasts + 20)); if (mine != turn || !Covering) return;
        Moving = false; Leave();
    }

    private double Ahead() { var ghost = along.Copy(); ghost.Advance(clock.Elapsed.TotalSeconds * RuntimeFeatureSwitches.MotionTimeScale); return ghost.Current; }

    /// <summary>The window itself again, at once.</summary>
    internal void Leave()
    {
        turn++; Moving = false; if (Covering) { Aside(true); Cloak(false); _ = DwmFlush(); Swap(false); Covering = false; } else shade.Put(false);
        int mine = turn; _ = Uncover(); async Task Uncover() { await PreviewFlight.Frames(1); if (mine == turn) picture.Put(false); } // It covers the change-over.
    }

    // Of two calls the system shows the first a frame before the second: hiding the window and bringing its shadow would leave two shadows or
    // none for that long. Moved in one batch they change together; the window is hidden, or shown again, while it stands aside unseen.
    private const int Away = 20000;
    private bool aside;
    private void Swap(bool cover)
    {
        GetWindowRect(Real, out var at); nint batch = BeginDeferWindowPos(2); batch = shade.Join(batch, cover, picture.Handle);
        if (batch != 0 && aside != cover) batch = DeferWindowPos(batch, Real, 0, at.Left, at.Top + (cover ? Away : -Away), 0, 0, 0x1 | 0x4 | 0x10); if (batch != 0 && EndDeferWindowPos(batch)) aside = cover;
    }
    private void Aside(bool on) { if (aside == on) return; GetWindowRect(Real, out var at); if (SetWindowPos(Real, 0, at.Left, at.Top + (on ? Away : -Away), 0, 0, 0x1 | 0x4 | 0x10)) aside = on; }

    private void Show(SpriteVisual part, CompositionDrawingSurface surface, Rect frame, Vector beside)
    {
        // Only what lies within the window's line: the rest of its rectangle is seen through on the screen and black in the picture.
        double line = Math.Ceiling(Scale); var brush = Unscaled(surface); brush.Offset = new Vector2((float)Math.Round(beside.X - line), (float)Math.Round(beside.Y - line)); part.Brush = brush;
        part.Size = new Vector2((float)Math.Max(1, frame.Width - 2 * line), (float)Math.Max(1, frame.Height - 2 * line)); part.Offset = new Vector3((float)Math.Round(frame.X + line - field.X), (float)Math.Round(frame.Y + line - field.Y), 0);
    }

    private void Lay()
    {
        double scale = Scale, side = FlightShadow.Reach * scale, foot = FlightShadow.ReachBelow * scale; Rect all = Rect.Union(from, to);
        field = new Rect(new Point(Math.Floor(all.Left - side), Math.Floor(all.Top - side)), new Point(Math.Ceiling(all.Right + side), Math.Ceiling(all.Bottom + foot))); picture.Fit(field); shade.Fit(field);
        ground.Size = rim.Size = new Vector2((float)field.Width, (float)field.Height); ground.Brush = Solid("BackgroundBrush"); stroke.StrokeBrush = Solid("BorderBrush"); float thick = (float)Math.Ceiling(scale); stroke.StrokeThickness = thick; way.InsertScalar("Line", thick);
        var shadow = window.IsActive ? active : resting; shadow.SetInsetScales((float)(scale / 2)); cast.Brush = shadow;
        foreach (var (name, value) in new[] { ("Side", side), ("Foot", foot), ("Round", 8 * scale) }) way.InsertScalar(name, (float)value);
        void Between(string name, double a, double b) => Follow(way, name, FormattableString.Invariant($"Lerp({a:0.###}, {b:0.###}, Clamp(w.P, 0, 1))"));
        Between("X", from.Left - field.X, to.Left - field.X); Between("Y", from.Top - field.Y, to.Top - field.Y); Between("R", from.Right - field.X, to.Right - field.X); Between("B", from.Bottom - field.Y, to.Bottom - field.Y);
    }

    private double Told()
    {
        const double step = 1d / 120; var ghost = along.Copy(); var points = new System.Collections.Generic.List<double> { ghost.Current }; while (ghost.IsActive && points.Count < 400) points.Add(ghost.Advance(step)); points[^1] = 1; if (points.Count < 2) points.Add(1);
        double time = (points.Count - 1) * step * 1000 / Math.Max(.01, RuntimeFeatureSwitches.MotionTimeScale); var told = compositor.CreateScalarKeyFrameAnimation(); var even = compositor.CreateLinearEasingFunction();
        for (int at = 0; at < points.Count; at++) told.InsertKeyFrame((float)at / (points.Count - 1), (float)points[at], even);
        told.Duration = TimeSpan.FromMilliseconds(time); way.StartAnimation("P", told); return time;
    }

    private bool Cloak(bool on) { uint value = on ? 1u : 0; return DwmSetWindowAttribute(Real, CloakAttribute, ref value, sizeof(uint)) == 0 || PreviewFlight.Rehearsal; }

    public override void Dispose() { turn++; if (aside) Aside(false); if (Covering) { Cloak(false); Covering = false; } picture.Dispose(); shade.Dispose(); lastSurface?.Dispose(); nextSurface?.Dispose(); base.Dispose(); }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Bounds value, int size);
}
