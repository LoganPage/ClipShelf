using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Vector = System.Windows.Vector;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;

namespace ClipShelf;

/// <summary>
/// The way of the docked shelf into its bar and out of it, carried by the system's own compositor. It is told the whole way at once and
/// keeps the display's rate by itself, whatever the program does meanwhile. A clear WPF window is copied through the processor for
/// every step and cannot follow a fast display. The picture and the shadow are two windows, for the change-over with the real one.
/// </summary>
internal sealed class DockStream : SystemStage
{
    /// <summary>Set off by a test that looks at the older way, which remains for where there is no compositor.</summary>
    internal static bool Allowed { get; set; } = true;
    /// <summary>Why there is none, for the measuring probe.</summary>
    internal static string? Trouble { get; private set; }
    private readonly Pane picture, shade;
    private readonly SpriteVisual ground, shot, bar, cast;
    private readonly ShapeVisual rim;
    private readonly ContainerVisual stage;
    private readonly CompositionRoundedRectangleGeometry opening, line;
    private readonly CompositionSpriteShape stroke;
    private readonly CompositionNineGridBrush[] shadows;
    private readonly MotionValue depth = new(1, MotionTokens.DockDepthOut), length = new(1, MotionTokens.DockLengthOut);
    private readonly Stopwatch clock = new();
    private CompositionDrawingSurface? surface;
    private Rect field;
    private double lasts;

    internal static DockStream? Open()
    {
        if (!Allowed) return null;
        try { return new DockStream(); } catch (Exception error) when (error is COMException or InvalidCastException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or ArgumentException or UnauthorizedAccessException) { Trouble = error.ToString(); return null; }
    }

    private DockStream()
    {
        shade = new Pane(compositor); picture = new Pane(compositor);
        foreach (string name in new[] { "D", "L", "W", "X", "Y", "R", "B", "Side", "Foot", "Round", "Dark" }) way.InsertScalar(name, 0);
        ground = compositor.CreateSpriteVisual(); shot = compositor.CreateSpriteVisual(); bar = compositor.CreateSpriteVisual(); cast = compositor.CreateSpriteVisual(); stage = compositor.CreateContainerVisual(); rim = compositor.CreateShapeVisual();
        opening = compositor.CreateRoundedRectangleGeometry(); line = compositor.CreateRoundedRectangleGeometry(); stroke = compositor.CreateSpriteShape(line); rim.Shapes.Add(stroke); stage.Clip = compositor.CreateGeometricClip(opening);
        foreach (var part in new[] { ground, shot, bar }) stage.Children.InsertAtTop(part);
        picture.Root.Children.InsertAtTop(stage); picture.Root.Children.InsertAtTop(rim); shade.Root.Children.InsertAtTop(cast);
        shadows = [Shadow("active"), Shadow("resting")];
        const string at = "Vector2(w.X, w.Y)", size = "Vector2(Max(1, w.R - w.X), Max(1, w.B - w.Y))", lit = "Clamp(1 - w.D / 0.18, 0, 1)";
        foreach (var shape in new[] { opening, line }) { Follow(shape, "Offset", at); Follow(shape, "Size", size); Follow(shape, "CornerRadius", "Vector2(1, 1) * Min(w.Round, Min(w.R - w.X, w.B - w.Y) / 2)"); }
        Follow(shot, "Opacity", "Clamp((w.D - 0.12) / 0.5, 0, 1)"); Follow(bar, "Opacity", lit); Follow(rim, "Opacity", $"Max(w.Dark, Clamp((1 - w.D) * 5, 0, 1)) * (1 - {lit})");
        Follow(cast, "Opacity", "Clamp((w.D - 0.1) / 0.9, 0, 1)"); Follow(cast, "Offset", "Vector3(w.X - w.Side, w.Y - w.Side, 0)"); Follow(cast, "Size", "Vector2(w.R - w.X + 2 * w.Side, w.B - w.Y + w.Side + w.Foot)");
    }

    internal bool Running => clock.IsRunning && Remaining > 0;
    /// <summary>Milliseconds until the compositor is there.</summary>
    internal double Remaining => Math.Max(0, lasts - clock.Elapsed.TotalMilliseconds);
    internal nint PictureHandle => picture.Handle;
    internal nint ShadowHandle => shade.Handle;
    /// <summary>Puts white behind the shadow, to look at it in a probe.</summary>
    internal void BackShadow() { var back = compositor.CreateSpriteVisual(); back.Brush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)); back.Size = new Vector2(5000, 5000); shade.Root.Children.InsertAtBottom(back); }
    internal bool InPlace => picture.InPlace;
    internal bool ShadowInPlace => shade.InPlace;

    /// <summary>Takes a picture of the shelf, wherever that stands. False when there is none to be had: then the older way is gone.</summary>
    internal bool Shoot(Window shelf, out Vector beside, Rect frame)
    {
        var taken = Capture(shelf, surface, out beside, frame); if (taken is null) return false;
        if (taken != surface || shot.Brush is null) { shot.Brush = Unscaled(taken); shot.Size = new Vector2((float)taken.Size.Width, (float)taken.Size.Height); }
        surface = taken; return true;
    }

    /// <summary>Where everything lies, in pixels on the screen.</summary>
    internal void Lay(DockEdge edge, Rect shown, Rect seat, Vector beside, double scale, double swell, bool deep)
    {
        double side = FlightShadow.Reach * scale, foot = FlightShadow.ReachBelow * scale; Rect all = Rect.Union(shown, seat); field = new Rect(new Point(Math.Floor(all.Left - side), Math.Floor(all.Top - side)), new Point(Math.Ceiling(all.Right + foot), Math.Ceiling(all.Bottom + foot)));
        picture.Fit(field); shade.Fit(field); var whole = new Vector2((float)field.Width, (float)field.Height); ground.Size = bar.Size = rim.Size = whole; shot.Offset = new Vector3((float)Math.Round(shown.X + beside.X - field.X), (float)Math.Round(shown.Y + beside.Y - field.Y), 0);
        ground.Brush = Solid("BackgroundBrush"); bar.Brush = Solid("MutedBrush"); stroke.StrokeBrush = Solid("BorderBrush"); stroke.StrokeThickness = (float)scale;
        var shadow = shadows[deep ? 0 : 1]; shadow.SetInsetScales((float)(scale / 2)); cast.Brush = shadow;
        void Put(string name, double value) => way.InsertScalar(name, (float)value);
        Put("Side", side); Put("Foot", foot); Put("Round", 8 * scale); Put("Dark", ThemeManager.IsDark ? 1 : 0); Put("W", swell * (DockFlight.SwollenDepth - DockFlight.BarDepth) * scale);
        string across = edge == DockEdge.Top ? "L" : "D", down = edge == DockEdge.Top ? "D" : "L"; const string more = " w.W * (1 - w.D)";
        string Mix(double from, double to, string by) => FormattableString.Invariant($"Lerp({from:0.###}, {to:0.###}, Clamp(w.{by}, 0, 1))");
        Follow(way, "X", Mix(seat.Left - field.X, shown.Left - field.X, across) + (edge == DockEdge.Right ? " -" + more : "")); Follow(way, "R", Mix(seat.Right - field.X, shown.Right - field.X, across) + (edge == DockEdge.Left ? " +" + more : ""));
        Follow(way, "Y", Mix(seat.Top - field.Y, shown.Top - field.Y, down)); Follow(way, "B", Mix(seat.Bottom - field.Y, shown.Bottom - field.Y, down) + (edge == DockEdge.Top ? " +" + more : ""));
    }

    /// <summary>Stands still at one end.</summary>
    internal void Stand(double at) { clock.Reset(); lasts = 0; depth.Snap(at); length.Snap(at); foreach (string name in new[] { "D", "L" }) { way.StopAnimation(name); way.InsertScalar(name, (float)at); } stage.StopAnimation("Opacity"); stage.Opacity = 1; }

    /// <summary>Goes there from where it is and as fast as it is going.</summary>
    internal void Go(double to, MotionSpec along, MotionSpec across)
    {
        double spent = clock.Elapsed.TotalSeconds * RuntimeFeatureSwitches.MotionTimeScale; if (spent > 0) { depth.Advance(spent); length.Advance(spent); }
        lasts = Math.Max(Tell("D", depth, to, across), Tell("L", length, to, along)); clock.Restart();
    }

    private double Tell(string name, MotionValue value, double to, MotionSpec spec)
    {
        const double step = 1d / 120; value.Retarget(to, spec); var ghost = value.Copy(); var points = new List<double> { ghost.Current }; while (ghost.IsActive && points.Count < 400) points.Add(ghost.Advance(step)); points[^1] = to; if (points.Count < 2) points.Add(to);
        double lasts = (points.Count - 1) * step * 1000 / Math.Max(.01, RuntimeFeatureSwitches.MotionTimeScale); var told = compositor.CreateScalarKeyFrameAnimation(); var even = compositor.CreateLinearEasingFunction();
        for (int at = 0; at < points.Count; at++) told.InsertKeyFrame((float)at / (points.Count - 1), (float)points[at], even);
        told.Duration = TimeSpan.FromMilliseconds(lasts); way.StartAnimation(name, told); return lasts;
    }

    internal void ShowPicture() { picture.Put(true); }
    /// <summary>The shadow and the real window change places in the same refresh, under the picture.</summary>
    internal void Hand(bool ours, Action<Action<nint, int, int>?> window) => window((real, x, y) =>
    {
        // One batch: the system never shows one of the two moves without the other.
        _ = DwmFlush(); nint both = shade.Join(BeginDeferWindowPos(2), ours, picture.Handle);
        if (real != 0) both = DeferWindowPos(both, real, 0, x, y, 0, 0, 0x1 | 0x4 | 0x10);
        EndDeferWindowPos(both);
    });
    /// <summary>What may have changed in the real window passes into view instead of jumping.</summary>
    internal double Fade() { var fade = compositor.CreateScalarKeyFrameAnimation(); fade.InsertKeyFrame(0, 1); fade.InsertKeyFrame(1, 0); fade.Duration = TimeSpan.FromMilliseconds(90); stage.StartAnimation("Opacity", fade); return 100; }
    internal void Hide() { clock.Reset(); lasts = 0; picture.Put(false); shade.Put(false); }

    public override void Dispose() { picture.Dispose(); shade.Dispose(); surface?.Dispose(); base.Dispose(); }
}
