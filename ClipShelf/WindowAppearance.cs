using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Lets DWM own the top-level contour. The client stays rectangular: do not add a second
/// rounded clip/stroke, a window region, or a layered (AllowsTransparency) window.
/// WindowChrome must retain its nonzero glass margin to stay on WPF's DWM path.
/// A window created with <c>backdrop: true</c> shows the system Acrylic backdrop through its
/// client where <see cref="WindowBackdrop.Available"/>; otherwise it stays opaque.
/// </summary>
// Native ownership/policy: https://learn.microsoft.com/windows/apps/desktop/modernize/ui/apply-rounded-corners
// Attributes and physical border units: https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute
public sealed class WindowAppearance : IDisposable
{
    private const int ImmersiveDarkMode = 20, CornerPreference = 33, BorderColor = 34,
        CaptionColor = 35, TextColor = 36, VisibleFrameBorderThickness = 37, SystemBackdropType = 38;
    private const uint ColorDefault = 0xffffffff, ColorNone = 0xfffffffe;
    private const uint BackdropNone = 1, BackdropMica = 2;
    private const int WmDpiChanged = 0x02e0, WmThemeChanged = 0x031a, WmDwmCompositionChanged = 0x031e;
    private const int GwlStyle = -16, WsSysMenu = 0x00080000;
    private readonly Window window;
    private readonly bool backdrop;
    private readonly DependencyPropertyDescriptor? stateDescriptor;
    private HwndSource? source;
    private nint handle;
    private bool disposed, refreshQueued, forceQueued;
    private AppearanceValues? applied;
    private Color? opaqueCompositionBackground;
    private bool backdropReported;
    private sealed record AppearanceValues(uint Corners, uint Dark, uint Border, uint Caption, uint Text, bool Backdrop);

    public WindowAppearanceStatus LastStatus { get; private set; } = new();
    /// <summary>True while the system backdrop shows through the client.</summary>
    public bool BackdropActive { get; private set; }
    /// <summary>Raised when the backdrop turns on or off (system transparency, high contrast, theme).</summary>
    public event Action? BackdropChanged;

    public WindowAppearance(Window window, bool backdrop = false)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.Dispatcher.VerifyAccess();
        this.window = window;
        this.backdrop = backdrop;
        // WPF defers the native state change (and StateChanged) while a window is hidden.
        // Observe the requested state as well, so the next show already has the right contour.
        stateDescriptor = DependencyPropertyDescriptor.FromProperty(Window.WindowStateProperty, typeof(Window));
        stateDescriptor?.AddValueChanged(window, StateChanged);
        window.SourceInitialized += SourceInitialized;
        window.StateChanged += StateChanged;
        window.Activated += StateChanged;
        window.Deactivated += StateChanged;
        window.Closed += WindowClosed;
        if (new WindowInteropHelper(window).Handle != 0) Initialize();
    }

    /// <summary>Call after the application updates its theme resources. Does not alter system settings.</summary>
    public void Refresh()
    {
        window.Dispatcher.VerifyAccess();
        Apply(force: false);
    }

    private void SourceInitialized(object? sender, EventArgs args) => Initialize();

    private void Initialize()
    {
        if (disposed || source is not null) return;
        handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(MessageHook);
        Apply(force: true);
    }

    private void StateChanged(object? sender, EventArgs args) => QueueRefresh(force: false);

    private nint MessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // In particular, do not handle WM_SIZE/WM_WINDOWPOSCHANGED, call SetWindowRgn,
        // change WindowChrome, or request SWP_FRAMECHANGED during a live resize.
        if (message is WmDpiChanged or WmThemeChanged or WmDwmCompositionChanged) QueueRefresh(force: true);
        return 0;
    }

    private void QueueRefresh(bool force)
    {
        if (disposed) return;
        forceQueued |= force;
        if (refreshQueued) return;
        refreshQueued = true;
        window.Dispatcher.BeginInvoke(() => {
            refreshQueued = false;
            bool applyForce = forceQueued; forceQueued = false;
            if (!disposed) Apply(applyForce);
        }, DispatcherPriority.Background);
    }

    private void Apply(bool force)
    {
        if (disposed || handle == 0) return;
        bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        int compositionResult;
        bool composition;
        try { compositionResult = DwmIsCompositionEnabled(out composition); }
        catch (DllNotFoundException) { compositionResult = unchecked((int)0x80004001); composition = false; }
        catch (EntryPointNotFoundException) { compositionResult = unchecked((int)0x80004001); composition = false; }
        if (!supported || compositionResult != 0 || !composition)
        {
            // Windows 10 and unsupported sessions retain the normal system frame/shape.
            // There is deliberately no manually rounded fallback to reintroduce double contours.
            applied = null;
            SetBackdrop(false);
            LastStatus = new WindowAppearanceStatus { Supported = supported, CompositionResult = compositionResult,
                CompositionEnabled = composition, ApplyCount = LastStatus.ApplyCount };
            return;
        }

        bool highContrast = SystemParameters.HighContrast;
        bool useBackdrop = backdrop && WindowBackdrop.Available;
        var values = new AppearanceValues(
            window.WindowState == WindowState.Maximized ? 1u : 2u,
            !highContrast && ThemeManager.IsDark ? 1u : 0u,
            // The system's shadow is as dark at its edge as our line, so together they blur into one grey rim. White stands clean without it; dark needs the line.
            highContrast ? ColorDefault : RuntimeFeatureSwitches.PanelLayout && !ThemeManager.IsDark ? ColorNone : ResourceColor("BorderBrush"),
            // A caption colour would paint over the backdrop in the extended frame.
            highContrast ? ColorDefault : useBackdrop ? ColorNone : ResourceColor("BackgroundBrush"),
            highContrast ? ColorDefault : ResourceColor("TextBrush"),
            useBackdrop);
        if (!force && applied == values) return;

        // The system chooses its own radius and physical-pixel border at this window's DPI.
        // Maximized windows use square corners; restored/snapped policy is otherwise DWM's.
        int cornerResult = Set(CornerPreference, values.Corners);
        int darkResult = Set(ImmersiveDarkMode, values.Dark);
        int borderResult = Set(BorderColor, values.Border);
        int captionResult = Set(CaptionColor, values.Caption);
        int textResult = Set(TextColor, values.Text);
        int thicknessResult = DwmGetWindowAttribute(handle, VisibleFrameBorderThickness, out uint thickness, sizeof(uint));
        int backdropResult = backdrop ? Set(SystemBackdropType, useBackdrop ? BackdropMica : BackdropNone) : 0;
        applied = values;
        SetBackdrop(useBackdrop && backdropResult == 0);
        LastStatus = new WindowAppearanceStatus
        {
            Supported = true, CompositionResult = compositionResult, CompositionEnabled = true,
            CornerPreference = values.Corners, DarkMode = values.Dark != 0,
            BorderColor = values.Border, CornerResult = cornerResult, DarkModeResult = darkResult,
            BorderColorResult = borderResult, CaptionColorResult = captionResult, TextColorResult = textResult,
            VisibleBorderThicknessResult = thicknessResult,
            VisibleBorderThicknessPixels = thicknessResult == 0 ? thickness : null,
            ApplyCount = LastStatus.ApplyCount + 1
        };
    }

    private void SetBackdrop(bool active)
    {
        if (source?.CompositionTarget is { } target)
        {
            opaqueCompositionBackground ??= target.BackgroundColor;
            target.BackgroundColor = active ? Colors.Transparent : opaqueCompositionBackground.Value;
        }
        if (handle != 0 && backdrop)
        {
            // DWM draws its own caption buttons on an extended frame; ClipShelf draws its own.
            // They only appear while the window has a system menu, so drop it with the backdrop.
            int style = GetWindowLong(handle, GwlStyle);
            int next = active ? style & ~WsSysMenu : style | WsSysMenu;
            if (next != style) SetWindowLong(handle, GwlStyle, next);
        }
        // The first outcome is always reported: the window predicted it before it had a handle,
        // and a backdrop DWM refuses (no composition, an unsupported session) must still fall back.
        if (BackdropActive == active && backdropReported) return;
        backdropReported = true;
        BackdropActive = active;
        BackdropChanged?.Invoke();
    }

    private uint ResourceColor(string key)
    {
        if (window.TryFindResource(key) is not SolidColorBrush brush) return ColorDefault;
        var color = (Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty);
        return (uint)(color.R | (color.G << 8) | (color.B << 16));
    }

    private int Set(int attribute, uint value) => DwmSetWindowAttribute(handle, attribute, ref value, sizeof(uint));

    private void WindowClosed(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        if (disposed) return;
        window.Dispatcher.VerifyAccess();
        disposed = true;
        stateDescriptor?.RemoveValueChanged(window, StateChanged);
        window.SourceInitialized -= SourceInitialized;
        window.StateChanged -= StateChanged;
        window.Activated -= StateChanged;
        window.Deactivated -= StateChanged;
        window.Closed -= WindowClosed;
        source?.RemoveHook(MessageHook); source = null; handle = 0;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out uint value, int size);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
}

/// <summary>Last native request/results for diagnostics; accepting a corner hint is not proof of visible rounding.</summary>
public sealed record WindowAppearanceStatus
{
    public bool Supported { get; init; }
    public int? CompositionResult { get; init; }
    public bool CompositionEnabled { get; init; }
    public uint? CornerPreference { get; init; }
    public bool? DarkMode { get; init; }
    public uint? BorderColor { get; init; }
    public int? CornerResult { get; init; }
    public int? DarkModeResult { get; init; }
    public int? BorderColorResult { get; init; }
    public int? CaptionColorResult { get; init; }
    public int? TextColorResult { get; init; }
    public int? VisibleBorderThicknessResult { get; init; }
    public uint? VisibleBorderThicknessPixels { get; init; }
    public int ApplyCount { get; init; }
}
