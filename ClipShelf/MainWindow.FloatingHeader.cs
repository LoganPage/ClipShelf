using System;
using System.Windows;

namespace ClipShelf;

// Windows 11 Settings scroll separation: shows a crisp 1px divider below the toolbar
// once the list scrolls past the top, with zero VisualBrush or blur overhead.
public partial class MainWindow
{
    private bool headerDividerHooked;

    private void InitializeFloatingHeader()
    {
        HistoryList.Loaded += (_, _) => AttachHeaderDividerScroll();
    }

    private void AttachHeaderDividerScroll()
    {
        if (headerDividerHooked || HistoryScroll is not { } scroll) return;
        headerDividerHooked = true;
        scroll.ScrollChanged += (_, _) => UpdateHeaderDivider();
        UpdateHeaderDivider();
    }

    private void UpdateHeaderDivider()
    {
        double offset = HistoryScroll?.VerticalOffset ?? 0;
        double target = offset <= 1 ? 0 : Math.Clamp((offset - 1) / 12.0, 0, 1);
        if (Math.Abs(HeaderDivider.Opacity - target) > 0.001)
            HeaderDivider.Opacity = target;
    }
}
