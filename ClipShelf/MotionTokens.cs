using System;
using System.Windows;

namespace ClipShelf;

internal enum MotionDomain
{
    MicroInteraction,
    SharedIndicator,
    Overlay,
    ListLayout,
    DirectManipulation
}

internal readonly record struct MotionSpec(
    double Response,
    double Damping,
    double ValueTolerance = 0.001,
    double VelocityTolerance = 0.02,
    double Duration = 0,
    (double X1, double Y1, double X2, double Y2)? Curve = null);

/// <summary>Semantic motion values. UI code chooses intent, never an unrelated duration.</summary>
internal static class MotionTokens
{
    // Fluid and Bold replace the classic values; see RuntimeFeatureSwitches.FluidMotion.
    // Everything else, including the edge-docked window slide, always uses the shipped value.
    private static bool Fluid => RuntimeFeatureSwitches.FluidMotion;
    private static bool Bold => RuntimeFeatureSwitches.BoldMotion;

    private static readonly MotionSpec HoverShipped = new(30, 1), HoverFluid = new(34, 1);
    internal static MotionSpec Hover => Fluid ? HoverFluid : HoverShipped;
    // What a quick pointer leaves behind on the rows it passed: slow enough to be seen, about a third of a second.
    // A fold of the settings opens and closes along its whole height without overshooting.
    /// <summary>A record's actions sliding in: slow enough to be seen coming, a few pixels past its place by its own weight, and back.</summary>
    /// <summary>A record's keys going because it was unselected: under the eye, so slower than when the pointer merely leaves.</summary>
    internal static readonly MotionSpec RowPutAway = new(22, 1, .02, .2);
    internal static readonly MotionSpec RowReveal = new(24, .86, .02, .2);
    /// <summary>The keys for a whole selection coming to their places, one after another, each a little past it and back; and whatever makes room for them.</summary>
    internal static readonly MotionSpec KeyReveal = new(23, .82, .02, .2);
    internal const double KeySlide = 28;
    /// <summary>The docked shelf growing from its bar: inward first, along the edge a moment later; back the other way round, and quicker.</summary>
    internal static readonly MotionSpec DockDepthIn = new(28, 1, .0015, .03), DockLengthIn = new(23, 1, .0015, .03), DockLengthOut = new(34, 1, .004, .08), DockDepthOut = new(27, 1, .004, .08);
    /// <summary>The drawer: a little past its place and back; a small step inward before it leaves. Physical pixels.</summary>
    internal static readonly MotionSpec DrawerReveal = new(24, .72, .4, 4), DrawerWindUp = new(45, 1, .4, 4), DrawerHide = new(26, 1, .4, 4), DrawerRow = new(18, .8, .2, 2);
    /// <summary>The whole preview growing out of its record, and going back at the same pace, setting out gently. No bounce: it lands on a real window.</summary>
    internal static readonly MotionSpec FlightIn = new(19, 1, .0015, .03), FlightOut = new(19, 1, .0015, .03);
    /// <summary>An open preview from the size of one record to that of the next, the next one coming up meanwhile, 0 to 1.</summary>
    internal static readonly MotionSpec PreviewTurn = new(20, 1, .002, .03);
    /// <summary>The message box from the size of one message to that of the next, 0 to 1.</summary>
    internal static readonly MotionSpec ToastSize = new(36, 1, .002, .03);
    /// <summary>Options coming down under their switch, 0 to 1.</summary>
    internal static readonly MotionSpec Drawer = new(20, 1, .002, .03);
    /// <summary>The block of a track with choices, in widths of one choice.</summary>
    internal static readonly MotionSpec Segment = new(24, .86, .002, .03);
    internal static readonly MotionSpec Roll = new(28, 1, .004, .05);
    /// <summary>A star just lit: springs a little past its size, then rests.</summary>
    internal static readonly MotionSpec StarPop = new(22, .42, .004, .05);
    /// <summary>A menu rolling out from under its button, and back quicker.</summary>
    internal static readonly MotionSpec MenuOut = new(22, 1, .002, .04), MenuBack = new(32, 1, .006, .1);
    internal static readonly MotionSpec Fold = new(20, 1, .2, 4);
    /// <summary>
    /// Folds of the settings, over so many pixels, opening and closing alike. A long one takes longer instead of running faster: at a spring's
    /// fixed time the lines of a tall category would leap by a dozen pixels a picture, which reads as stutter.
    /// </summary>
    internal static MotionSpec SettingsFold(double pixels) => new(14, 1, 0, 0, Math.Clamp(.26 + Math.Abs(pixels) / 1000, .3, 1.1));
    internal static readonly MotionSpec HoverTrail = new(15, 1);
    private static readonly MotionSpec PressShipped = new(38, 1), PressFluid = new(44, 1);
    private static readonly MotionSpec PressBold = new(50, 1);
    internal static MotionSpec Press => Bold ? PressBold : Fluid ? PressFluid : PressShipped;
    private static readonly MotionSpec PressReleaseShipped = new(28, 0.85), PressReleaseFluid = new(26, .62);
    private static readonly MotionSpec PressReleaseBold = new(20, .48);
    internal static MotionSpec PressRelease => Bold ? PressReleaseBold : Fluid ? PressReleaseFluid : PressReleaseShipped;
    private static readonly MotionSpec SelectionShipped = new(30, 1), SelectionFluid = new(32, 1);
    internal static MotionSpec Selection => Fluid ? SelectionFluid : SelectionShipped;
    internal static readonly MotionSpec Theme = new(24, 1, 0.75, 12);
    private static readonly MotionSpec SharedIndicatorShipped = new(20, 1, 0.02, 0.1), SharedIndicatorFluid = new(20, .88, 0.02, 0.1);
    internal static MotionSpec SharedIndicator => Fluid ? SharedIndicatorFluid : SharedIndicatorShipped;
    // The type filter's stretch slide: the leading edge reaches the destination
    // quickly, the trailing edge catches up afterwards.
    private static readonly MotionSpec IndicatorLeadShipped = new(34, 1, 0.02, 0.1), IndicatorLeadFluid = new(38, .86, 0.02, 0.1);
    private static readonly MotionSpec IndicatorLeadBold = new(32, .8, 0.02, 0.1);
    internal static MotionSpec IndicatorLead => Bold ? IndicatorLeadBold : Fluid ? IndicatorLeadFluid : IndicatorLeadShipped;
    private static readonly MotionSpec IndicatorTrailShipped = new(17, 1, 0.02, 0.1), IndicatorTrailFluid = new(19, .9, 0.02, 0.1);
    private static readonly MotionSpec IndicatorTrailBold = new(13, .9, 0.02, 0.1);
    internal static MotionSpec IndicatorTrail => Bold ? IndicatorTrailBold : Fluid ? IndicatorTrailFluid : IndicatorTrailShipped;
    private static readonly MotionSpec OverlayShipped = new(34, 1, 0.01, 0.6), OverlayFluid = new(30, 1, 0.01, 0.6);
    private static readonly MotionSpec OverlayBold = new(20, 1, 0.01, 0.6);
    internal static MotionSpec Overlay => Bold ? OverlayBold : Fluid ? OverlayFluid : OverlayShipped;
    // Crisp, responsive page/sheet transition (~145 ms) that still allows live interruption/reversal.
    private static readonly MotionSpec SheetShipped = new(32, 1, 0.015, 0.8), SheetFluid = new(26, 1, 0.004, 0.2);
    private static readonly MotionSpec SheetBold = new(15, 1, 0.002, 0.05);
    /// <summary>
    /// The settings coming and going the way the big design systems write it, compared on the board of the test build; the user chose Apple's snappy one on 30 December 2026. Anything else is the way up to 2.0.1.
    /// Microsoft: Direct Entrance and Gentle Exit, or Existing Elements. Google: the slow spatial spring, or the emphasized easings. Apple: its three named springs,
    /// half a second with a bounce of 0, .15 and .3.
    /// </summary>
    internal static MotionSpec SettingsWay(string way, bool open)
    {
        static MotionSpec Timed(double seconds, double x1, double y1, double x2, double y2) => new(15, 1, .0008, .02, seconds, (x1, y1, x2, y2));
        static MotionSpec Apple(double bounce) => new(2 * Math.PI / .5, 1 - bounce, .0008, .02);
        return way switch
        {
            "WinEnter" => open ? Timed(.333, 0, 0, 0, 1) : Timed(.167, 1, 0, 1, 1),
            "WinMove" => Timed(.333, .55, .55, 0, 1),
            "GoogleSpring" => new(Math.Sqrt(300), .9, .0008, .02),
            "GoogleEase" => open ? Timed(.4, .05, .7, .1, 1) : Timed(.2, .3, 0, .8, .15),
            "AppleSmooth" => Apple(0), "AppleSnappy" => Apple(.15), "AppleBouncy" => Apple(.3),
            _ => open ? Sheet : SheetExit
        };
    }
    internal static MotionSpec Sheet => Bold ? SheetBold : Fluid ? SheetFluid : SheetShipped;
    private static readonly MotionSpec PreviewShipped = new(24, 1, 0.015, 0.6), PreviewFluid = new(26, .8, 0.004, 0.2);
    private static readonly MotionSpec PreviewBold = new(16, .76, 0.002, 0.05);
    internal static MotionSpec Preview => Bold ? PreviewBold : Fluid ? PreviewFluid : PreviewShipped;
    private static readonly MotionSpec ListLayoutShipped = new(21, 1, 0.05, 0.5), ListLayoutFluid = new(20, .84, 0.05, 0.5);
    private static readonly MotionSpec ListLayoutBold = new(15, .74, 0.05, 0.5);
    internal static MotionSpec ListLayout => Bold ? ListLayoutBold : Fluid ? ListLayoutFluid : ListLayoutShipped;
    private static readonly MotionSpec InsertShipped = new(25, 1, 0.002, 0.05), InsertFluid = new(22, .8, 0.02, 0.2);
    private static readonly MotionSpec InsertBold = new(14, .7, 0.05, 0.5);
    internal static MotionSpec Insert => Bold ? InsertBold : Fluid ? InsertFluid : InsertShipped;
    private static readonly MotionSpec RemoveShipped = new(28, 1, 0.002, 0.05), RemoveFluid = new(34, 1, 0.002, 0.05);
    private static readonly MotionSpec RemoveBold = new(15, 1, 0.004, 0.05);
    internal static MotionSpec Remove => Bold ? RemoveBold : Fluid ? RemoveFluid : RemoveShipped;
    // Type filter crossfade: both lists change together over about 250 ms.
    private static readonly MotionSpec ListCrossfadeOutShipped = new(22, 1, 0.002, 0.05), ListCrossfadeOutFluid = new(34, 1, 0.002, 0.05);
    private static readonly MotionSpec ListCrossfadeOutBold = new(17, 1, 0.004, 0.05);
    internal static MotionSpec ListCrossfadeOut => Bold ? ListCrossfadeOutBold : Fluid ? ListCrossfadeOutFluid : ListCrossfadeOutShipped;
    private static readonly MotionSpec ListCrossfadeInShipped = new(22, 1, 0.002, 0.05), ListCrossfadeInFluid = new(24, 1, 0.002, 0.05);
    private static readonly MotionSpec ListCrossfadeInBold = new(18, 1, 0.002, 0.05);
    internal static MotionSpec ListCrossfadeIn => Bold ? ListCrossfadeInBold : Fluid ? ListCrossfadeInFluid : ListCrossfadeInShipped;
    internal static readonly MotionSpec DragRelease = new(18, 0.88, 0.02, 0.1);
    internal static readonly MotionSpec Reduced = new(45, 1);
    // Edge-docked window slide, in physical pixels: reveal answers the pointer
    // quickly; collapse is a little calmer. Critically damped, so the window never
    // overshoots past the screen edge.
    internal static readonly MotionSpec EdgeDockReveal = new(28, 1, 0.4, 4);
    internal static readonly MotionSpec EdgeDockHide = new(20, 1, 0.4, 4);

    // Roles that borrow another profile in the shipped build and get their own in the dev build.
    private static readonly MotionSpec ToggleFluid = new(26, .7, 0.02, 0.2), PinTurnFluid = new(20, .58, 0.05, 0.5),
        SheetExitFluid = new(38, 1, 0.004, 0.2), PreviewExitFluid = new(38, 1, 0.004, 0.2),
        InsertFadeFluid = new(28, 1, 0.002, 0.05), AccentBarFluid = new(28, .68, 0.004, 0.05);
    private static readonly MotionSpec ToggleBold = new(18, .6, 0.02, 0.2);
    internal static MotionSpec Toggle => Bold ? ToggleBold : Fluid ? ToggleFluid : Selection;
    private static readonly MotionSpec PinTurnBold = new(16, .42, 0.05, 0.5);
    internal static MotionSpec PinTurn => Bold ? PinTurnBold : Fluid ? PinTurnFluid : Selection;
    private static readonly MotionSpec SheetExitBold = new(19, 1, 0.002, 0.05);
    internal static MotionSpec SheetExit => Bold ? SheetExitBold : Fluid ? SheetExitFluid : Sheet;
    private static readonly MotionSpec PreviewExitBold = new(20, 1, 0.002, 0.05);
    internal static MotionSpec PreviewExit => Bold ? PreviewExitBold : Fluid ? PreviewExitFluid : Preview;
    private static readonly MotionSpec InsertFadeBold = new(18, 1, 0.002, 0.05);
    internal static MotionSpec InsertFade => Bold ? InsertFadeBold : Fluid ? InsertFadeFluid : Insert;
    private static readonly MotionSpec AccentBarBold = new(17, .5, 0.004, 0.05);
    internal static MotionSpec AccentBar => Bold ? AccentBarBold : AccentBarFluid;
    internal static double PreviewScale => Bold ? .8 : Fluid ? .94 : .97;
    internal static double PreviewOffset => Bold ? 40 : Fluid ? 16 : 8;
    internal const double ExitSlide = -28;
    /// <summary>
    /// The block under a choice runs a little past its place and springs back. However many places it crosses, it goes past
    /// by the same share of one place, so a long way is damped more than a short one.
    /// </summary>
    internal static MotionSpec Glide(double places, double response = 24, double unit = 1)
    {
        const double past = .05; double way = Math.Abs(places); if (way <= past * 1.5) return new(response, 1, .002 * unit, .03 * unit);
        double ease = Math.Log(way / past); return new(response, ease / Math.Sqrt(Math.PI * Math.PI + ease * ease), .002 * unit, .03 * unit);
    }
    /// <summary>Past the place once and back to it, and there it stays: the small swings after that only look like a tremble.</summary>
    internal static Func<double, double> OneSwing(double from, double to)
    {
        int way = Math.Sign(to - from); bool past = false, back = false;
        return value => { double over = (value - to) * way; if (over > 0) past = true; else if (past) back = true; return back ? to : value; };
    }
    /// <summary>A capsule of several buttons is wide, so the same ratio would move its ends too far.</summary>
    internal static double GroupPressScale => Bold ? .955 : PressScale;
    /// <summary>Bold only: how far, as a share of the list width, a filter change slides the page.</summary>
    internal const double PageSlide = .45;
    internal const double KnobStretch = 10;
    /// <summary>A message comes a short way up and stands still at once: a spring that runs past its place reads as a tremble under small letters.</summary>
    internal static readonly MotionSpec ToastCome = new(28, 1, .05, .5), ToastFade = new(30, 1, .004, .05), ToastLeave = new(30, 1, .004, .05);
    // Dev panel layout: row actions slide in from the right edge, footer buttons rise.
    private static readonly MotionSpec PanelRevealFluid = new(28, .85, 0.02, 0.2), PanelRevealBold = new(22, .62, 0.02, 0.2);
    internal static MotionSpec PanelReveal => Bold ? PanelRevealBold : PanelRevealFluid;
    internal static double RowActionSlide => Bold ? 28 : 10;
    internal static double FooterRise => Bold ? 24 : 10;
    internal static double CrossfadeRise => Bold ? 30 : 10;
    internal static double ToastRise => FluidPanel ? 12 : 16;
    private static bool FluidPanel => Fluid;
    internal static double AccentBarRest => Bold ? 0 : .3;
    /// <summary>Delay before the nth visible row starts, capped so a full list never feels slow.</summary>
    internal static double Stagger(int index) => Bold ? Math.Clamp(index, 0, 8) * .04 : Fluid ? Math.Clamp(index, 0, 8) * .016 : 0;

    internal static double PressScale => Bold ? .9 : Fluid ? .965 : 0.98;
    internal const double PressMinimumHold = 0.055;
    internal const double PressOffset = 0.8;
    internal static double SheetOffset => Fluid ? 20 : 8;
    internal static double SheetScale => Fluid ? .978 : 0.992;
    internal static double ListEnterOffset => Bold ? 44 : Fluid ? 18 : 8;
}

internal static class MotionPolicy
{
    internal static bool ReducedMotion => !SystemParameters.ClientAreaAnimation;
    internal static bool HighContrast => SystemParameters.HighContrast;

    internal static bool Allows(MotionDomain domain) => AllowsForPreferences(domain, ReducedMotion, HighContrast);

    internal static bool AllowsForPreferences(MotionDomain domain, bool reducedMotion, bool highContrast)
    {
        if (highContrast || reducedMotion) return false;
        return domain switch
        {
            MotionDomain.MicroInteraction => !RuntimeFeatureSwitches.NoMicroMotion,
            MotionDomain.SharedIndicator => !RuntimeFeatureSwitches.NoIndicatorMotion,
            MotionDomain.Overlay => !RuntimeFeatureSwitches.NoOverlayMotion,
            MotionDomain.ListLayout => !RuntimeFeatureSwitches.NoListLayoutMotion,
            MotionDomain.DirectManipulation => !RuntimeFeatureSwitches.NoDirectMotion,
            _ => true
        };
    }
}

/// <summary>Elapsed-time spring state used by the WPF driver and deterministic tests.</summary>
internal sealed class MotionValue
{
    internal double Current { get; private set; }
    internal double Velocity { get; private set; }
    internal double Target { get; private set; }
    internal MotionSpec Spec { get; private set; }
    internal bool IsActive { get; private set; }

    internal MotionValue(double value, MotionSpec spec)
    {
        Current = Target = value;
        Spec = spec;
    }

    private double start, spent;

    /// <summary>The way covered after a share of the time: soon up to speed, an even pace, a longer braking. The pace is 1.33 of the mean; a spring's is 2.6.</summary>
    internal static double Glide(double share)
    {
        const double up = .15, down = .35, pace = 1 / (1 - (up + down) / 2); share = Math.Clamp(share, 0, 1);
        return share < up ? pace * share * share / (2 * up) : share <= 1 - down ? pace * (share - up / 2) : 1 - pace * (1 - share) * (1 - share) / (2 * down);
    }

    /// <summary>The way covered after a share of the time on a cubic-bezier, as the design systems write their easings.</summary>
    internal static double Bezier((double X1, double Y1, double X2, double Y2) curve, double share)
    {
        share = Math.Clamp(share, 0, 1); static double At(double a, double b, double t) => 3 * a * t * (1 - t) * (1 - t) + 3 * b * t * t * (1 - t) + t * t * t;
        if (share is 0 or 1) return share; double low = 0, high = 1;
        for (int turn = 0; turn < 40; turn++) { double middle = (low + high) / 2; if (At(curve.X1, curve.X2, middle) < share) low = middle; else high = middle; }
        return At(curve.Y1, curve.Y2, (low + high) / 2);
    }

    internal void Retarget(double target, MotionSpec spec)
    {
        if (!double.IsFinite(target)) return;
        Target = target;
        Spec = spec; start = Current; spent = 0;
        IsActive = Math.Abs(Target - Current) > spec.ValueTolerance || Math.Abs(Velocity) > spec.VelocityTolerance;
    }

    /// <summary>Replaces the current velocity, for input that starts motion with its own speed.</summary>
    internal void Launch(double velocity)
    {
        if (!double.IsFinite(velocity)) return;
        Velocity = velocity;
        IsActive = Math.Abs(Target - Current) > Spec.ValueTolerance || Math.Abs(Velocity) > Spec.VelocityTolerance;
    }

    internal void Snap(double value)
    {
        Current = Target = value;
        Velocity = 0;
        IsActive = false;
    }

    /// <summary>One that can run ahead without moving this.</summary>
    internal MotionValue Copy() => (MotionValue)MemberwiseClone();

    internal double Advance(double elapsedSeconds)
    {
        if (!IsActive || !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0) return Current;
        // Very long dispatcher stalls should settle rather than replaying invisible intermediate frames.
        elapsedSeconds = Math.Min(elapsedSeconds, 1);
        if (Spec.Duration > 0)
        {
            spent += elapsedSeconds; double before = Current; Current = start + (Target - start) * (Spec.Curve is { } curve ? Bezier(curve, spent / Spec.Duration) : Glide(spent / Spec.Duration)); Velocity = (Current - before) / elapsedSeconds;
            if (spent >= Spec.Duration) Snap(Target);
            return Current;
        }
        double response = Math.Max(0.01, Spec.Response);
        double damping = Math.Clamp(Spec.Damping, 0.05, 1);
        double x = Current - Target;
        if (damping >= 0.9995)
        {
            double coefficient = Velocity + response * x;
            double decay = Math.Exp(-response * elapsedSeconds);
            double nextX = (x + coefficient * elapsedSeconds) * decay;
            Velocity = (Velocity - response * coefficient * elapsedSeconds) * decay;
            Current = Target + nextX;
        }
        else
        {
            double wd = response * Math.Sqrt(1 - damping * damping);
            double a = x;
            double b = (Velocity + damping * response * x) / wd;
            double angle = wd * elapsedSeconds;
            double cosine = Math.Cos(angle), sine = Math.Sin(angle);
            double wave = a * cosine + b * sine;
            double derivative = -a * wd * sine + b * wd * cosine;
            double decay = Math.Exp(-damping * response * elapsedSeconds);
            Current = Target + decay * wave;
            Velocity = decay * (derivative - damping * response * wave);
        }
        if (!double.IsFinite(Current) || !double.IsFinite(Velocity))
        {
            Snap(Target);
            return Current;
        }
        if (Math.Abs(Target - Current) <= Spec.ValueTolerance && Math.Abs(Velocity) <= Spec.VelocityTolerance)
            Snap(Target);
        return Current;
    }
}
