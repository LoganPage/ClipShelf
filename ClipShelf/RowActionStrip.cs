using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ClipShelf;

/// <summary>
/// A record's own actions. Most rows never show them, so the buttons are made on first use: a list that is rebuilt after a
/// click would otherwise spend half its time on buttons nobody sees.
/// </summary>
public sealed class RowActionStrip : StackPanel
{
    private const double ButtonWidth = 26;
    // At one font size the signs differ in ink: the copy sign is 10.5 of 12 wide, the bin 12 high. The factor makes them look alike.
    private static readonly (string Name, string Tag, string Glyph, string Tip, string Label)[] Actions =
    [
        ("RowFavoriteButton", "Favorite", "\uE734", "", ""), ("RowPinButton", "Pin", "\uE718", "", ""), ("RowPreviewButton", "Preview", "\uE890", "预览 · 空格", "预览此记录"),
        ("RowCopyButton", "Copy", "\uE8C8", "复制", "复制此记录"), ("RowDeleteButton", "Delete", "\uE74D", "删除记录", "删除此记录")
    ];

    /// <summary>What a sign's font size is multiplied by to look as large as its neighbours.</summary>
    internal static double Evenness(string? glyph) => glyph switch { "\uE890" => 1.06, "\uE718" => .97, "\uE8C8" => 1.1, "\uE74D" => .95, "\uE898" => .95, "\uE7A7" => .95, "\uE734" => .97, _ => 1 };

    public RowActionStrip() { Orientation = Orientation.Horizontal; Width = ButtonWidth * Actions.Length; RenderTransform = new System.Windows.Media.TranslateTransform(Width, 0); GiveRoom(Width); }

    /// <summary>It takes only the room its seen part needs: the title reaches to the time, and gives way as the strip slides in.</summary>
    /// <param name="away">How far the strip still is from its place.</param>
    internal void GiveRoom(double away)
    {
        double left = -Math.Round(Math.Clamp(away, 0, Width));
        if (Margin.Left != left) Margin = new Thickness(left, 0, 0, 0);
    }

    internal static Func<bool> Pressing { get; set; } = () => System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;
    internal void EnsureButtons()
    {
        if (Children.Count > 0) return;
        double size = (double)FindResource("RowActionFontSize");
        foreach (var (name, tag, glyph, tip, label) in Actions)
        {
            var button = new Button { Name = name, Tag = tag, Content = glyph };
            // The star's and the pin's words follow their record, so they come from their styles.
            button.SetResourceReference(StyleProperty, tag switch { "Pin" => "PanelRowPin", "Favorite" => "PanelRowFavorite", _ => "PanelRowAction" });
            if (tip.Length > 0) { button.ToolTip = tip; AutomationProperties.SetName(button, label); }
            if (tag == "Preview") button.SetResourceReference(ToolTipProperty, "PreviewKeyTip");
            button.FontSize = size * Evenness(glyph);
            if (tag == "Delete") button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "PanelCloseBrush"); // What takes away is red everywhere.
            // A key pressed with the mouse takes no focus: the strip stays out for as long as the keyboard is on it, so it would never go away again.
            button.PreviewGotKeyboardFocus += (_, e) => { if (Pressing()) e.Handled = true; };
            button.Click += (sender, e) => (Window.GetWindow(this) as MainWindow)?.RowAction_Click(sender, e);
            Children.Add(button);
        }
    }
}
