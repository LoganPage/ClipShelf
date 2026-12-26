using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.UI.Composition;
using Vector = System.Windows.Vector;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;

namespace ClipShelf;

/// <summary>
/// The preview growing out of its record and going back into it, drawn by the system's own compositor. It is told the whole way at once and
/// keeps the display's rate whatever the program does meanwhile, such as reading the file or making the window ready. A clear WPF window
/// is copied through the processor for every step, as large as the preview and its way together. One is made and kept for all previews.
/// </summary>
internal sealed class PreviewStream : SystemStage
{
    private const int Room = 360; // Around the way, so that a preview that takes another size while coming rarely needs a larger window.
    private static PreviewStream? kept;
    private static bool refused;
    internal static string? Trouble { get; private set; }
    private readonly Pane picture, shade;
    private readonly SpriteVisual ground, shot, cast;
    private readonly ShapeVisual rim;
    private readonly ContainerVisual body, stage;
    private readonly CompositionSpriteShape stroke;
    private readonly CompositionNineGridBrush active, resting;
    private readonly MotionValue along = new(0, MotionTokens.FlightIn);
    private readonly Stopwatch clock = new();
    private CompositionDrawingSurface? surface, spare;
    private Rect field;
    private double lasts;

    /// <summary>The one that is kept. Null where there is no compositor; the clear window does it then.</summary>
    internal static PreviewStream? Ready()
    {
        if (!DockStream.Allowed || refused) return null;
        try { return kept ??= new PreviewStream(); }
        catch (Exception error) when (error is COMException or InvalidCastException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or UnauthorizedAccessException) { Trouble = error.ToString(); refused = true; return null; }
    }
    /// <summary>A display driver that went away takes everything with it: the next one is made anew.</summary>
    internal static void Drop() { var old = kept; kept = null; try { old?.Dispose(); } catch (Exception error) when (error is COMException or InvalidOperationException) { } }

    private PreviewStream()
    {
        shade = new Pane(compositor); picture = new Pane(compositor);
        foreach (string name in new[] { "P", "X", "Y", "R", "B", "K", "Side", "Foot", "Round", "Line", "Soon", "Late", "Gone" }) way.InsertScalar(name, 0);
        ground = compositor.CreateSpriteVisual(); shot = compositor.CreateSpriteVisual(); cast = compositor.CreateSpriteVisual(); rim = compositor.CreateShapeVisual(); stage = compositor.CreateContainerVisual(); body = compositor.CreateContainerVisual();
        var opening = compositor.CreateRoundedRectangleGeometry(); var line = compositor.CreateRoundedRectangleGeometry(); stroke = compositor.CreateSpriteShape(line); rim.Shapes.Add(stroke); stage.Clip = compositor.CreateGeometricClip(opening);
        stage.Children.InsertAtTop(ground); stage.Children.InsertAtTop(shot); body.Children.InsertAtTop(stage); body.Children.InsertAtTop(rim); picture.Root.Children.InsertAtTop(body); shade.Root.Children.InsertAtTop(cast);
        active = Shadow("active"); resting = Shadow("resting");
        Follow(opening, "Offset", "Vector2(w.X, w.Y)"); Follow(opening, "Size", "Vector2(Max(1, w.R - w.X), Max(1, w.B - w.Y))"); Follow(opening, "CornerRadius", "Vector2(w.Round, w.Round)");
        Follow(line, "Offset", "Vector2(w.X + w.Line / 2, w.Y + w.Line / 2)"); Follow(line, "Size", "Vector2(Max(1, w.R - w.X - w.Line), Max(1, w.B - w.Y - w.Line))"); Follow(line, "CornerRadius", "Vector2(w.Round - w.Line / 2, w.Round - w.Line / 2)");
        // At the record it takes over from the row, so it is clear there and whole soon after.
        Follow(body, "Opacity", "Clamp(w.P * w.Soon, 0, 1) * (1 - w.Gone)"); Follow(shot, "Opacity", "Clamp((w.P - w.Late) / 0.4, 0, 1)");
        Follow(shot, "Scale", "Vector3(w.K, w.K, 1)"); Follow(shot, "Offset", "Vector3(w.X + w.Line * w.K, w.Y + w.Line * w.K, 0)");
        Follow(cast, "Opacity", "Clamp((w.P - 0.15) / 0.85, 0, 1)"); Follow(cast, "Offset", "Vector3(w.X - w.Side, w.Y - w.Side, 0)"); Follow(cast, "Size", "Vector2(w.R - w.X + 2 * w.Side, w.B - w.Y + w.Side + w.Foot)");
    }

    internal double Remaining => Math.Max(0, lasts - clock.Elapsed.TotalMilliseconds);
    internal bool InPlace => picture.InPlace;
    internal bool ShadowInPlace => shade.InPlace;
    internal nint PictureHandle => picture.Handle;
    internal nint ShadowHandle => shade.Handle;

    /// <summary>A picture of the window, hidden or not. False when there is none to be had.</summary>
    internal bool Shoot(Window window, Rect frame, double scale)
    {
        // Onto the one not seen, so that what is on its way never shows half a picture.
        var taken = Capture(window, spare, out Vector beside, frame); if (taken is null) return false;
        (surface, spare) = (taken, surface); double line = Math.Ceiling(scale); var brush = Unscaled(taken); brush.Offset = new Vector2((float)Math.Round(beside.X - line), (float)Math.Round(beside.Y - line));
        shot.Brush = brush; shot.Size = new Vector2((float)Math.Max(1, frame.Width - 2 * line), (float)Math.Max(1, frame.Height - 2 * line)); return true;
    }

    /// <summary>From the record to the window, in pixels on the screen.</summary>
    internal void Lay(Rect from, Rect to, bool row, double scale, bool front)
    {
        Rect all = Rect.Union(from, to); double side = FlightShadow.Reach * scale, foot = FlightShadow.ReachBelow * scale; var needed = new Rect(new Point(all.Left - side, all.Top - side), new Point(all.Right + side, all.Bottom + foot));
        if (!picture.InPlace || !field.Contains(needed)) { needed.Inflate(Room, Room); field = new Rect(Math.Floor(needed.X), Math.Floor(needed.Y), Math.Ceiling(needed.Width), Math.Ceiling(needed.Height)); picture.Fit(field); shade.Fit(field); }
        ground.Size = rim.Size = new Vector2((float)field.Width, (float)field.Height); ground.Brush = Solid("BackgroundBrush"); stroke.StrokeBrush = Solid("BorderBrush"); float thick = (float)Math.Ceiling(scale); stroke.StrokeThickness = thick;
        var shadow = front ? active : resting; shadow.SetInsetScales((float)(scale / 2)); cast.Brush = shadow;
        foreach (var (name, value) in new[] { ("Side", side), ("Foot", foot), ("Round", 8 * scale), ("Line", (double)thick), ("Soon", row ? 4d : 1), ("Late", row ? .05 : -1) }) way.InsertScalar(name, (float)value);
        void Between(string name, double a, double b) => Follow(way, name, FormattableString.Invariant($"Lerp({a:0.###}, {b:0.###}, Clamp(w.P, 0, 1))"));
        Between("X", from.Left - field.X, to.Left - field.X); Between("Y", from.Top - field.Y, to.Top - field.Y); Between("R", from.Right - field.X, to.Right - field.X); Between("B", from.Bottom - field.Y, to.Bottom - field.Y); Between("K", from.Width / to.Width, 1);
    }

    internal void Stand(double at) { clock.Reset(); lasts = 0; along.Snap(at); way.StopAnimation("P"); way.InsertScalar("P", (float)at); way.StopAnimation("Gone"); way.InsertScalar("Gone", 0); }

    /// <summary>Goes there from where it is and as fast as it is going.</summary>
    /// <param name="seen">What is seen of each point of the motion.</param>
    internal void Go(double to, MotionSpec spec, Func<double, double> seen)
    {
        const double step = 1d / 120; double spent = clock.Elapsed.TotalSeconds * RuntimeFeatureSwitches.MotionTimeScale; if (spent > 0) along.Advance(spent);
        along.Retarget(to, spec); var ghost = along.Copy(); var points = new List<double> { ghost.Current }; while (ghost.IsActive && points.Count < 400) points.Add(ghost.Advance(step)); points[^1] = to; if (points.Count < 2) points.Add(to);
        lasts = (points.Count - 1) * step * 1000 / Math.Max(.01, RuntimeFeatureSwitches.MotionTimeScale); var told = compositor.CreateScalarKeyFrameAnimation(); var even = compositor.CreateLinearEasingFunction();
        for (int at = 0; at < points.Count; at++) told.InsertKeyFrame((float)at / (points.Count - 1), (float)seen(points[at]), even);
        told.Duration = TimeSpan.FromMilliseconds(lasts); way.StartAnimation("P", told); clock.Restart();
    }

    internal void Show() => picture.Put(true);
    internal void ShowShadow() => shade.Put(true, picture.Handle);

    // Of two calls the system shows the first a frame before the second. So the window and our shadow change places in one batch, and the
    // window is hidden, or made visible again, while it stands aside where nobody sees it.
    private const int Away = 20000;
    private static void Shift(nint window, int by) { GetWindowRect(window, out var at); SetWindowPos(window, 0, at.Left, at.Top + by, 0, 0, 0x1 | 0x4 | 0x10); }
    private void Swap(nint window, bool cover)
    {
        GetWindowRect(window, out var at); nint batch = shade.Join(BeginDeferWindowPos(2), cover, picture.Handle);
        batch = DeferWindowPos(batch, window, 0, at.Left, at.Top + (cover ? Away : -Away), 0, 0, 0x1 | 0x4 | 0x10); EndDeferWindowPos(batch);
    }
    /// <summary>The window goes from sight, our shadow comes. The picture already lies over it.</summary>
    internal void Cover(nint window, Action hide) { _ = DwmFlush(); Swap(window, true); _ = DwmFlush(); hide(); _ = DwmFlush(); Shift(window, -Away); }
    /// <summary>The window itself again, under the picture.</summary>
    internal void Uncover(nint window, Action show) { Shift(window, Away); show(); _ = DwmFlush(); Swap(window, false); }

    /// <summary>What may have changed in the real window passes into view instead of jumping. In milliseconds.</summary>
    internal int Fade() { var fade = compositor.CreateScalarKeyFrameAnimation(); fade.InsertKeyFrame(0, 0); fade.InsertKeyFrame(1, 1); fade.Duration = TimeSpan.FromMilliseconds(90); way.StartAnimation("Gone", fade); return 100; }
    internal void Hide() { clock.Reset(); lasts = 0; picture.Put(false); shade.Put(false); }

    public override void Dispose() { picture.Dispose(); shade.Dispose(); surface?.Dispose(); spare?.Dispose(); base.Dispose(); }
}
