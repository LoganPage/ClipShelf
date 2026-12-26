using System;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// Bold dev motion for settings: the page slides in from the right while the shelf slides
/// back and dims, all driven by one interruptible progress channel. The shipped and fluid
/// sets never create this state; <see cref="RestSettingsSlide"/> is then a no-op.
/// </summary>
public partial class MainWindow
{
    private const string SettingsSlideChannel = "settings-slide";
    private double? settingsSlide;

    private static bool SlidesSettings => RuntimeFeatureSwitches.BoldMotion && MotionPolicy.Allows(MotionDomain.Overlay);

    private void SlideSettings(bool open, bool fromHidden, Action completed)
    {
        double from = fromHidden ? 0 : settingsSlide ?? 1;
        if (settingsSlide is null)
        {
            // Take over from any fade the other sets left running.
            MotionDriver.Current.Cancel(SettingsOverlay);
            SettingsCard.Opacity = SettingsCardScale.ScaleX = SettingsCardScale.ScaleY = 1;
            SettingsCardShift.Y = 0;
        }
        ApplySettingsSlide(from);
        TransitionCache.Begin(SettingsCard);
        MotionDriver.Current.Animate(SettingsOverlay, SettingsSlideChannel, from, open ? 1 : 0, open ? MotionTokens.Sheet : MotionTokens.SheetExit,
            ApplySettingsSlide, () =>
            {
                if (open) { RestSettingsSlide(); TransitionCache.End(SettingsCard); }
                completed();
            });
    }

    private System.Collections.Generic.IEnumerable<FrameworkElement> SettingsSlideParts()
    {
        yield return HeaderPanel; yield return HistoryHost;
    }

    private void ApplySettingsSlide(double progress)
    {
        settingsSlide = progress;
        double width = Math.Max(1, ActualWidth);
        SettingsBackdrop.Opacity = 0;
        SettingsCardShift.X = (1 - progress) * width;
        foreach (FrameworkElement part in SettingsSlideParts())
        {
            if (part.RenderTransform is not TranslateTransform { IsFrozen: false } shift) part.RenderTransform = shift = new TranslateTransform();
            shift.X = -progress * width * .3;
            part.Opacity = 1 - .7 * progress;
        }
    }

    private void RestSettingsSlide()
    {
        if (settingsSlide is null) return;
        settingsSlide = null;
        MotionDriver.Current.Cancel(SettingsOverlay, SettingsSlideChannel);
        SettingsBackdrop.Opacity = 1;
        SettingsCardShift.X = 0;
        foreach (FrameworkElement part in SettingsSlideParts())
        {
            part.ClearValue(RenderTransformProperty);
            part.ClearValue(OpacityProperty);
        }
    }
}
