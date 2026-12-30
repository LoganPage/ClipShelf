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
        // Turned round on its way it keeps its speed, which a curve of a fixed time cannot do.
        var way = MotionTokens.SettingsWay(Tuning.SettingsWay, open); if (way.Duration > 0 && from != (open ? 0 : 1)) way = open ? MotionTokens.Sheet : MotionTokens.SheetExit;
        ApplySettingsSlide(from); FrameLog.Begin($"settings {(open ? "in" : "out")} {Tuning.SettingsWay}");
        TransitionCache.Begin(SettingsCard);
        MotionDriver.Current.Animate(SettingsOverlay, SettingsSlideChannel, from, open ? 1 : 0, way,
            ApplySettingsSlide, () =>
            {
                FrameLog.End();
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
        // A veil of the page's own colour over the shelf. Fading the shelf itself would have every record drawn into a layer of its own for each picture.
        // Where a springy page runs past its place, its own ground lies behind it, not the shelf.
        SettingsBackdrop.Opacity = progress >= 1 ? 1 : .7 * Math.Max(progress, 0);
        // On whole pixels of the screen: letters laid between two are drawn anew at every step, which looks like a tremble where the page comes to rest.
        double dots = VisualTreeHelper.GetDpi(this).DpiScaleX; double OnPixel(double value) => Math.Round(value * dots) / dots;
        SettingsCardShift.X = OnPixel((1 - progress) * width);
        foreach (FrameworkElement part in SettingsSlideParts())
        {
            if (part.RenderTransform is not TranslateTransform { IsFrozen: false } shift) part.RenderTransform = shift = new TranslateTransform();
            shift.X = OnPixel(-Math.Clamp(progress, 0, 1) * width * .3);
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
        }
    }
}
