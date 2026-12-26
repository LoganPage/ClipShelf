using System;
using System.Windows.Threading;

namespace ClipShelf;

// Row times read "今天" / "昨天": they are refreshed when the day changes, at midnight
// while the app runs and on activation after the computer slept through it.
public partial class MainWindow
{
    private readonly DispatcherTimer dayTimer = new();
    private DateTime labelDay = DateTime.Today;

    private void InitializeDayChange()
    {
        dayTimer.Tick += (_, _) => RefreshDayLabels();
        Activated += (_, _) => RefreshDayLabels();
        ScheduleDayTimer();
    }

    private void ScheduleDayTimer()
    {
        dayTimer.Stop();
        DateTime now = DateTime.Now;
        TimeSpan delay = now.Date.AddDays(1) - now + TimeSpan.FromSeconds(1);
        dayTimer.Interval = delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
        dayTimer.Start();
    }

    private void RefreshDayLabels()
    {
        if (quitting) return;
        ScheduleDayTimer();
        if (DateTime.Today == labelDay) return;
        labelDay = DateTime.Today;
        foreach (var item in Store.Items) item.RefreshTimeLabel();
    }
}
