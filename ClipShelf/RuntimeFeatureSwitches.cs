using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>Bold is the released motion. Shipped is the set released up to 1.6.0, kept as a fallback.</summary>
public enum MotionProfile { Shipped, Fluid, Bold }

public enum LayoutProfile
{
    Default,
    Grid4px,
    Compact4px
}

/// <summary>
/// Process-local diagnostic switches. Every value is deliberately off by default so a
/// normal launch uses the shipped interaction path.
/// </summary>
public static class RuntimeFeatureSwitches
{
    public static bool OpenLabOnStart { get; private set; }
    public static LayoutProfile LayoutProfile { get; private set; }
    private static MotionProfile requestedMotion = MotionProfile.Bold;
    private static bool classicLayout;
    /// <summary>Set for test runs without --lab: those suites were written against the classic window and motion.</summary>
    internal static bool ClassicFixture { get; set; }
    /// <summary>The narrow panel layout; --layout=classic brings the earlier window back.</summary>
    public static bool PanelLayout => !classicLayout && (OpenLabOnStart || !ClassicFixture);
    /// <summary>Any set newer than the classic motion.</summary>
    public static bool FluidMotion => MotionProfile != MotionProfile.Shipped;
    /// <summary>The large-movement set: page slide, preview from the row, directional filter change.</summary>
    public static bool BoldMotion => MotionProfile == MotionProfile.Bold;
    public static MotionProfile MotionProfile => OpenLabOnStart || !ClassicFixture ? requestedMotion : MotionProfile.Shipped;
    /// <summary>Slow-motion factor for inspecting motion in the dev build; 1 is real time.</summary>
    public static double MotionTimeScale { get; private set; } = 1;
    public static bool NativeWheel { get; private set; }
    public static bool InstantWheel { get; private set; }
    public static double? WheelResponse { get; private set; }
    public static double WheelPrewarmMs { get; private set; }
    /// <summary>Launch ratio override; 0 is the classic spring from rest. Null uses the shipped curve.</summary>
    public static double? WheelLaunch { get; private set; }
    public static bool ClassicWheel { get; private set; }
    public static bool SnappyWheel { get; private set; }
    public static bool BalancedWheel { get; private set; }
    public static bool SoftWheel { get; private set; }
    public static bool WheelPixelSnap { get; private set; }
    public static bool NoRowCache { get; private set; }
    public static bool LowThumbnailQuality { get; private set; }
    public static bool NoRowMotion { get; private set; }
    public static bool NoDragRender { get; private set; }
    public static bool NoMicroMotion { get; private set; }
    public static bool NoIndicatorMotion { get; private set; }
    public static bool NoOverlayMotion { get; private set; }
    public static bool NoListLayoutMotion { get; private set; }
    public static bool NoDirectMotion { get; private set; }
    public static string? ScrollDiagnosticReport { get; private set; }
    /// <summary>Diagnostics: keep the opaque window instead of the system Acrylic backdrop (--no-backdrop).</summary>
    public static bool NoBackdrop { get; private set; }
    /// <summary>Diagnostics: show a fixture in "Light" or "Dark" without touching settings (--theme=dark).</summary>
    public static string? ThemeOverride { get; private set; }

    public static bool RowMotionEnabled => !NoRowMotion;
    public static BitmapScalingMode ThumbnailBitmapScalingMode => LowThumbnailQuality
        ? BitmapScalingMode.Unspecified : BitmapScalingMode.HighQuality;

    public static void Configure(IEnumerable<string> arguments)
    {
        Reset();
        string[] args = arguments.ToArray();
        NativeWheel = args.Contains("--wheel=native", StringComparer.OrdinalIgnoreCase);
        InstantWheel = args.Contains("--wheel=instant", StringComparer.OrdinalIgnoreCase);
        WheelPixelSnap = args.Contains("--wheel-pixel-snap", StringComparer.OrdinalIgnoreCase);
        NoRowCache = args.Contains("--no-row-cache", StringComparer.OrdinalIgnoreCase);
        NoBackdrop = args.Contains("--no-backdrop", StringComparer.OrdinalIgnoreCase);
        OpenLabOnStart = args.Contains("--lab", StringComparer.OrdinalIgnoreCase);
        classicLayout = args.Contains("--layout=classic", StringComparer.OrdinalIgnoreCase);
        requestedMotion = args.Contains("--motion-profile=shipped", StringComparer.OrdinalIgnoreCase) ? MotionProfile.Shipped
            : args.Contains("--motion-profile=fluid", StringComparer.OrdinalIgnoreCase) ? MotionProfile.Fluid : MotionProfile.Bold;
        string? layout = args.FirstOrDefault(argument => argument.StartsWith("--layout=", StringComparison.OrdinalIgnoreCase))?[9..];
        LayoutProfile = string.Equals(layout, "grid4px", StringComparison.OrdinalIgnoreCase) ? LayoutProfile.Grid4px
            : string.Equals(layout, "compact", StringComparison.OrdinalIgnoreCase) || string.Equals(layout, "compact4px", StringComparison.OrdinalIgnoreCase) ? LayoutProfile.Compact4px
            : LayoutProfile.Default;
        string? theme = args.FirstOrDefault(argument => argument.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase))?[8..];
        ThemeOverride = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "Dark"
            : string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? "Light" : null;
        LowThumbnailQuality = args.Contains("--thumbnail-quality=low", StringComparer.OrdinalIgnoreCase);
        NoRowMotion = args.Contains("--no-row-motion", StringComparer.OrdinalIgnoreCase);
        NoDragRender = args.Contains("--no-drag-render", StringComparer.OrdinalIgnoreCase);
        bool noMotion = args.Contains("--motion=off", StringComparer.OrdinalIgnoreCase);
        NoMicroMotion = noMotion || args.Contains("--motion-micro=off", StringComparer.OrdinalIgnoreCase);
        NoIndicatorMotion = noMotion || args.Contains("--motion-indicator=off", StringComparer.OrdinalIgnoreCase);
        NoOverlayMotion = noMotion || args.Contains("--motion-overlay=off", StringComparer.OrdinalIgnoreCase);
        NoListLayoutMotion = noMotion || args.Contains("--motion-list=off", StringComparer.OrdinalIgnoreCase);
        NoDirectMotion = noMotion || args.Contains("--motion-direct=off", StringComparer.OrdinalIgnoreCase);
        foreach (string argument in args)
        {
            if (argument.Equals("--wheel=snappy", StringComparison.OrdinalIgnoreCase))
                ApplyPreset(response: 90, prewarmMs: 90, snappy: true);
            else if (argument.Equals("--wheel=balanced", StringComparison.OrdinalIgnoreCase))
                ApplyPreset(response: 65, prewarmMs: 60, balanced: true);
            else if (argument.Equals("--wheel=soft", StringComparison.OrdinalIgnoreCase))
                ApplyPreset(response: 45, prewarmMs: 0, soft: true);
            else if (argument.Equals("--wheel=classic", StringComparison.OrdinalIgnoreCase))
            {
                ApplyPreset(response: WheelScrollMotion.DefaultResponseFrequency, prewarmMs: 0);
                ClassicWheel = true;
            }
        }
        foreach (string argument in args)
        {
            if (argument.StartsWith("--wheel-response=", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(argument[17..], NumberStyles.Float, CultureInfo.InvariantCulture, out double response)
                && response is >= 1 and <= 240)
                WheelResponse = response;
            if (argument.StartsWith("--wheel-prewarm=", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(argument[16..], NumberStyles.Float, CultureInfo.InvariantCulture, out double prewarm)
                && prewarm is >= 0 and <= 500)
                WheelPrewarmMs = prewarm;
            if (argument.StartsWith("--wheel-launch=", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(argument[15..], NumberStyles.Float, CultureInfo.InvariantCulture, out double launch)
                && launch is >= 0 and <= 1)
                WheelLaunch = launch;
        }
        int diagnostic = Array.FindIndex(args, argument => argument.Equals("--scroll-diag", StringComparison.OrdinalIgnoreCase));
        if (diagnostic >= 0 && diagnostic + 1 < args.Length)
            ScrollDiagnosticReport = System.IO.Path.GetFullPath(args[diagnostic + 1]);
    }

    internal static void Reset()
    {
        OpenLabOnStart = false; LayoutProfile = LayoutProfile.Default;
        requestedMotion = MotionProfile.Bold; MotionTimeScale = 1;
        NoBackdrop = false; ThemeOverride = null;
        NativeWheel = InstantWheel = WheelPixelSnap = NoRowCache = LowThumbnailQuality = NoRowMotion = NoDragRender = false;
        NoMicroMotion = NoIndicatorMotion = NoOverlayMotion = NoListLayoutMotion = NoDirectMotion = false;
        WheelResponse = null; WheelPrewarmMs = 0; WheelLaunch = null;
        SnappyWheel = BalancedWheel = SoftWheel = ClassicWheel = false;
        ScrollDiagnosticReport = null;
    }

    private static void ApplyPreset(double response, double prewarmMs, bool snappy = false, bool balanced = false, bool soft = false)
    {
        // The prompt-41 presets were specified on the spring from rest; keep their meaning.
        WheelResponse = response; WheelPrewarmMs = prewarmMs; WheelLaunch = 0;
        SnappyWheel = snappy; BalancedWheel = balanced; SoftWheel = soft; ClassicWheel = false;
    }

    internal static void SetMotionProfile(MotionProfile value) { if (OpenLabOnStart) requestedMotion = value; }
    internal static void SetMotionTimeScale(double value) => MotionTimeScale = OpenLabOnStart ? Math.Clamp(value, .1, 1) : 1;
    internal static void SetLayoutProfile(LayoutProfile profile) => LayoutProfile = profile;
    internal static void SetThemeOverride(string? theme) => ThemeOverride = theme is "Light" or "Dark" ? theme : null;
    internal static void SetNoBackdrop(bool value) => NoBackdrop = value;
    internal static void SetAllMotionOff(bool off)
    {
        NoRowMotion = off;
        NoMicroMotion = off;
        NoIndicatorMotion = off;
        NoOverlayMotion = off;
        NoListLayoutMotion = off;
        NoDirectMotion = off;
    }
    internal static void SetWheelMode(string? mode)
    {
        NativeWheel = InstantWheel = ClassicWheel = SnappyWheel = BalancedWheel = SoftWheel = false;
        WheelResponse = null; WheelPrewarmMs = 0; WheelLaunch = null;
        if (string.Equals(mode, "native", StringComparison.OrdinalIgnoreCase)) NativeWheel = true;
        else if (string.Equals(mode, "quick", StringComparison.OrdinalIgnoreCase)) WheelLaunch = WheelScrollMotion.DefaultLaunchRatio;
        else if (string.Equals(mode, "snappy", StringComparison.OrdinalIgnoreCase)) ApplyPreset(response: 90, prewarmMs: 90, snappy: true);
        else if (string.Equals(mode, "balanced", StringComparison.OrdinalIgnoreCase)) ApplyPreset(response: 65, prewarmMs: 60, balanced: true);
        else if (string.Equals(mode, "soft", StringComparison.OrdinalIgnoreCase)) ApplyPreset(response: 45, prewarmMs: 0, soft: true);
        else if (string.Equals(mode, "classic", StringComparison.OrdinalIgnoreCase)) { ApplyPreset(response: WheelScrollMotion.DefaultResponseFrequency, prewarmMs: 0); ClassicWheel = true; }
    }
    internal static void ResetLabOverrides()
    {
        bool openLab = OpenLabOnStart;
        Reset();
        OpenLabOnStart = openLab;
    }

    internal static object Snapshot() => new
    {
        layoutProfile = LayoutProfile.ToString(),
        nativeWheel = NativeWheel, instantWheel = InstantWheel, wheelResponse = WheelResponse,
        wheelPrewarmMs = WheelPrewarmMs, wheelLaunch = WheelLaunch,
        wheelPreset = SnappyWheel ? "snappy" : BalancedWheel ? "balanced" : SoftWheel ? "soft" : ClassicWheel ? "classic" : null,
        wheelPixelSnap = WheelPixelSnap, noRowCache = NoRowCache,
        lowThumbnailQuality = LowThumbnailQuality, noRowMotion = NoRowMotion, noDragRender = NoDragRender,
        noMicroMotion = NoMicroMotion, noIndicatorMotion = NoIndicatorMotion, noOverlayMotion = NoOverlayMotion,
        noListLayoutMotion = NoListLayoutMotion, noDirectMotion = NoDirectMotion
    };
}
