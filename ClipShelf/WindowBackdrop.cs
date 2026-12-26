using System;
using System.Windows;
using Microsoft.Win32;

namespace ClipShelf;

/// <summary>
/// Whether the main window shows the native Windows 11 Mica backdrop (matching Windows Settings).
/// When unavailable the window falls back cleanly to the solid Fluent canvas (#F3F3F3 / #202020).
/// </summary>
// System backdrop: https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type
internal static class WindowBackdrop
{
    /// <summary>Windows 11 22H2 is the first release with DWMWA_SYSTEMBACKDROP_TYPE.</summary>
    private const int MinimumBuild = 22621;

    /// <summary>
    /// True on Windows 11 22H2+ while transparency effects are on, high contrast is off and
    /// the diagnostic switch does not disable it. Evaluated on demand: the user can change
    /// these system settings while ClipShelf runs.
    /// </summary>
    internal static bool Available =>
        !RuntimeFeatureSwitches.NoBackdrop
        && OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinimumBuild)
        && !SystemParameters.HighContrast
        && TransparencyEffectsEnabled();

    private static bool TransparencyEffectsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not int value || value != 0;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }
}
