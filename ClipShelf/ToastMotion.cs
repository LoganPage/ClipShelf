using System;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>Toast presence. The shipped build switches it at once; the dev build lifts it in and lets it fade.</summary>
internal static class ToastMotion
{
    internal static void Show(FrameworkElement toast)
    {
        bool fresh = toast.Visibility != Visibility.Visible;
        toast.Visibility = Visibility.Visible;
        if (!Animates(toast)) { Rest(toast); return; }
        TranslateTransform shift = Shift(toast);
        if (fresh) { toast.Opacity = 0; shift.Y = Side(toast) * MotionTokens.ToastRise; }
        MotionDriver.Current.Animate(toast, "toast-y", shift.Y, 0, MotionTokens.ToastCome, value => shift.Y = Whole(toast, value));
        MotionDriver.Current.Animate(toast, "toast-opacity", toast.Opacity, 1, MotionTokens.ToastFade, value => toast.Opacity = value);
    }

    internal static void Hide(FrameworkElement toast)
    {
        if (toast.Visibility != Visibility.Visible) return;
        if (!Animates(toast) || !toast.IsVisible) { toast.Visibility = Visibility.Collapsed; Rest(toast); return; }
        TranslateTransform shift = Shift(toast);
        MotionDriver.Current.Animate(toast, "toast-y", shift.Y, (Side(toast) > 0 ? Math.Max(shift.Y, 0) : Math.Min(shift.Y, 0)) + Side(toast) * MotionTokens.ToastRise / 2, MotionTokens.ToastLeave, value => shift.Y = Whole(toast, value));
        MotionDriver.Current.Animate(toast, "toast-opacity", toast.Opacity, 0, MotionTokens.ToastLeave, value => toast.Opacity = value,
            () => { toast.Visibility = Visibility.Collapsed; Rest(toast); });
    }

    /// <summary>Follows the hand: freely down, hardly up.</summary>
    internal static void Push(FrameworkElement toast, double distance)
    {
        MotionDriver.Current.Cancel(toast);
        Shift(toast).Y = distance > 0 ? distance : distance * .15; toast.Opacity = Math.Clamp(1 - Math.Max(0, distance) / 90, .25, 1);
    }

    /// <summary>On whole pixels only: between two of them the letters are drawn anew each frame and seem to shake.</summary>
    private static double Whole(FrameworkElement toast, double value) { double scale = VisualTreeHelper.GetDpi(toast).DpiScaleY; return Math.Round(value * scale) / scale; }

    /// <summary>Words in the header's line only fade: they belong to it and come from nowhere.</summary>
    private static int Side(FrameworkElement toast) => toast.VerticalAlignment == VerticalAlignment.Top ? 0 : 1;

    private static bool Animates(FrameworkElement toast) => RuntimeFeatureSwitches.FluidMotion && toast.IsLoaded
        && MotionPolicy.Allows(MotionDomain.Overlay);

    private static void Rest(FrameworkElement toast)
    {
        // Nothing to undo unless the dev build has animated this toast.
        if (toast.RenderTransform is not TranslateTransform { IsFrozen: false } shift) return;
        MotionDriver.Current.Cancel(toast);
        shift.Y = 0; toast.Opacity = 1;
    }

    private static TranslateTransform Shift(FrameworkElement toast)
    {
        if (toast.RenderTransform is TranslateTransform { IsFrozen: false } existing) return existing;
        var shift = new TranslateTransform(); toast.RenderTransform = shift; return shift;
    }
}
