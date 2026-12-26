using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace ClipShelf;

/// <summary>Corners of one main-toolbar button. Neighbouring buttons join into one pill per group.</summary>
public static class GlassSegment
{
    public static readonly DependencyProperty CornersProperty = DependencyProperty.RegisterAttached(
        "Corners", typeof(CornerRadius), typeof(GlassSegment), new FrameworkPropertyMetadata(new CornerRadius(4)));
    public static CornerRadius GetCorners(DependencyObject element) => (CornerRadius)element.GetValue(CornersProperty);
    public static void SetCorners(DependencyObject element, CornerRadius value) => element.SetValue(CornersProperty, value);
}

// Layout combining clean Windows 11 Settings solid/Mica surfaces with modern 36 DIP capsules
// (search, type filter, and two grouped action capsules [folder, settings] & [copy, pin, delete, undo]).
public partial class MainWindow
{
    private const double CapsuleHeight = 36, CapsuleRadius = 18;
    private static readonly int[] ToolbarGroupStarts = { 0, 2 };

    private void ApplyBackdropLook(bool active)
    {
        if (active) Background = Brushes.Transparent; else SetResourceReference(BackgroundProperty, "BackgroundBrush");
        var glassFrame = new Thickness(active ? -1 : 1);
        var current = WindowChrome.GetWindowChrome(this);
        if (current is not null && current.GlassFrameThickness != glassFrame)
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = current.CaptionHeight, ResizeBorderThickness = current.ResizeBorderThickness,
                GlassFrameThickness = glassFrame, CornerRadius = current.CornerRadius, UseAeroCaptionButtons = false
            });
        if (ThemeManager.Translucent == active) return;
        ThemeManager.Translucent = active;
        ThemeManager.Apply(Store.Settings);
    }

    private void InitializeGlassLayout()
    {
        if (RuntimeFeatureSwitches.OpenLabOnStart)
        {
            HeaderVersionText.Text = $"{WindowsUpdateService.CurrentVersion} dev";
            HeaderVersionText.ToolTip = "点击打开 / 关闭开发者实验板 (Ctrl+Shift+Alt+D)";
            HeaderVersionText.Cursor = System.Windows.Input.Cursors.Hand;
            WindowChrome.SetIsHitTestVisibleInChrome(HeaderVersionText, true);
            HeaderVersionText.MouseLeftButtonUp += (_, e) => { ToggleLabWindow(); e.Handled = true; };
        }
        else
        {
            HeaderVersionText.Text = WindowsUpdateService.CurrentVersion.ToString();
        }
        foreach (var filter in TypeFilterButtons()) filter.MinWidth = 62;
        var buttons = PrimaryToolbar.Children.OfType<Button>().ToArray();
        if (buttons.Length == 0) return;
        PrimaryToolbar.Children.Clear();
        StackPanel? capsule = null;
        for (int i = 0; i < buttons.Length; i++)
        {
            bool first = ToolbarGroupStarts.Contains(i), last = i == buttons.Length - 1 || ToolbarGroupStarts.Contains(i + 1);
            if (first || capsule is null)
            {
                capsule = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(i > 0 ? 8 : 0, 0, 0, 0) };
                PressableMotion.SetPressGroup(capsule, true);
                PrimaryToolbar.Children.Add(capsule);
            }
            double r = CapsuleRadius;
            GlassSegment.SetCorners(buttons[i], new CornerRadius(first ? r : 0, last ? r : 0, last ? r : 0, first ? r : 0));
            buttons[i].BorderThickness = new Thickness(first ? 1 : 0, 1, last ? 1 : 0, 1);
            buttons[i].Margin = new Thickness(0);
            buttons[i].Width = first || last ? 42 : 38;
            buttons[i].Height = CapsuleHeight;
            capsule.Children.Add(buttons[i]);
        }
    }
}
