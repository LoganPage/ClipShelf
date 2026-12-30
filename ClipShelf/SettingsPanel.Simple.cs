using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace ClipShelf;

/// <summary>
/// The panel's settings say what a control does in its own label and nothing more. What an explanation still has to
/// offer sits in the control's tooltip, seldom-used options sit in a fold, and a status shows only when it says something.
/// The classic window keeps its texts.
/// </summary>
public sealed partial class SettingsPanel
{
    private static bool Simple => RuntimeFeatureSwitches.PanelLayout;
    private static string Say(string classic, string simple) => Simple ? simple : classic;

    /// <summary>A paragraph below the last control; in the panel behind the small i after its name.</summary>
    private void Explain(StackPanel card, string text, string? simple = null)
    {
        if (!Simple) card.Children.Add(Note(text)); else Explained(card.Children.OfType<FrameworkElement>().Last(), simple ?? text);
    }

    private T Explained<T>(T control, string text) where T : FrameworkElement
    {
        if (control is CheckBox toggle) toggle.Tag = AboutSign(Equals(toggle.Content, null) ? "" : toggle.Content.ToString()!, text);
        else if (control is Grid { Children: var parts } && parts.OfType<TextBlock>().FirstOrDefault() is { } label)
        {
            parts.Remove(label); label.VerticalAlignment = VerticalAlignment.Center; var line = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = label.Margin }; label.Margin = default;
            var sign = AboutSign(label.Text, text); DockPanel.SetDock(sign, Dock.Right); line.Children.Add(sign); line.Children.Add(label); parts.Insert(0, line);
        }
        else { control.ToolTip = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 }; }
        AutomationProperties.SetHelpText(control, text); return control;
    }

    private System.Windows.Controls.Primitives.Popup? openAbout;
    internal System.Windows.Controls.Primitives.Popup? OpenAbout => openAbout is { IsOpen: true } ? openAbout : null;

    /// <summary>The small i after a name: a press shows what there is to know, a press anywhere else, Esc or scrolling puts it away.</summary>
    private Grid AboutSign(string name, string text)
    {
        var button = Button("\uE946", () => { }); button.Name = "AboutSign"; button.FontWeight = FontWeights.Normal; button.FontFamily = IconFont; button.FontSize = 14; button.Width = button.Height = 24; button.MinWidth = button.MinHeight = 0; button.Padding = default; button.BorderThickness = default;
        button.Background = System.Windows.Media.Brushes.Transparent; button.SetResourceReference(ForegroundProperty, "MutedBrush"); button.SetResourceReference(ContentControl.ContentTemplateProperty, "PanelSign"); button.VerticalAlignment = VerticalAlignment.Center;
        // So small a sign needs no plate under the pointer: it turns darker, and stays so while its words are out.
        button.Resources["SettingsHoverBrush"] = System.Windows.Media.Brushes.Transparent; void Ink(bool dark) => button.SetResourceReference(ForegroundProperty, dark ? "TextBrush" : "MutedBrush");
        AutomationProperties.SetName(button, name + "：说明");
        var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Normal, LineHeight = 20 }; words.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize"); words.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var surface = new SmoothBorder { Child = words, Padding = new Thickness(12), MaxWidth = 284, BorderThickness = new Thickness(1) };
        surface.SetResourceReference(Border.CornerRadiusProperty, "CardCorners"); surface.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); surface.SetResourceReference(Border.BorderBrushProperty, "SettingsStrokeBrush"); surface.SetResourceReference(MarginProperty, "MenuRoom"); surface.SetResourceReference(EffectProperty, "MenuShadow");
        var popup = new System.Windows.Controls.Primitives.Popup { Child = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { surface } }, AllowsTransparency = true, Placement = System.Windows.Controls.Primitives.PlacementMode.Custom, PlacementTarget = button };
        KeepInWindow(popup, button);
        popup.Opened += (_, _) => { openAbout = popup; Ink(true); }; popup.Closed += (_, _) => Ink(button.IsMouseOver); button.MouseEnter += (_, _) => Ink(true); button.MouseLeave += (_, _) => Ink(popup.IsOpen); PopupToggle.AttachRolling(button, popup, (Grid)popup.Child, surface, words, _ => { }); // It closes itself on nothing, so a second press finds it open and puts it away.
        button.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && popup.IsOpen) { PopupToggle.Close(popup); e.Handled = true; } };
        return new Grid { Margin = new Thickness(4, 0, 0, 0), Children = { button, popup } };
    }

    /// <summary>In the panel a status line is there only while it has news.</summary>
    private static TextBlock HideWhen(TextBlock status, params string[] idle)
    {
        if (!Simple) return status;
        status.MinHeight = 0;
        var style = new Style(typeof(TextBlock), (Style)Application.Current.FindResource(typeof(TextBlock)));
        foreach (string text in idle.Append(""))
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }, Value = text };
            trigger.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed)); style.Triggers.Add(trigger);
        }
        status.Style = style; return status;
    }

    /// <summary>In the panel an action is a whole line, not a framed button; red is for what takes something away.</summary>
    private void AsRow(Button button, string glyph = "", bool danger = false)
    {
        if (!Simple) return;
        var name = new TextBlock { Text = button.Content as string ?? "", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, danger ? "PanelCloseBrush" : "TextBrush");
        var sign = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        sign.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); DockPanel.SetDock(sign, Dock.Right);
        var line = new DockPanel(); line.Children.Add(sign); line.Children.Add(name);
        if (button.Content is string text) AutomationProperties.SetName(button, text);
        button.Style = (Style)owner.FindResource("FolderMenuRow"); button.Content = line; button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.MinWidth = 0; button.MinHeight = 36; button.Padding = new Thickness(8, 0, 8, 0); button.Margin = new Thickness(-8, 0, -8, 0);
        button.SetResourceReference(FontSizeProperty, "PanelBodySize");
        if (button.Parent is StackPanel { Orientation: Orientation.Horizontal } buttons) { buttons.Orientation = Orientation.Vertical; buttons.Margin = new Thickness(0); }
    }

    private static void SetText(Button button, string text)
    {
        if (button.Content is DockPanel line) { ((TextBlock)line.Children[1]).Text = text; AutomationProperties.SetName(button, text); } else button.Content = text;
    }

    /// <summary>A small cross at the end of a listed item instead of a word on every line.</summary>
    private static void AsCross(Button button, string name)
    {
        if (!Simple) return;
        var cross = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 12 }; cross.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        button.Content = cross; button.Width = button.Height = button.MinHeight = 28; button.Padding = new Thickness(0); button.Margin = new Thickness(0, 0, -8, 0);
        button.Background = System.Windows.Media.Brushes.Transparent; button.BorderThickness = new Thickness(0);
        button.ToolTip = name; AutomationProperties.SetName(button, name);
    }

    /// <summary>Height of the header; the page starts below it and scrolls under it.</summary>
    internal const double HeaderInset = 44;
    private GlassHeader? glass;
    private FrameworkElement? toTop;

    /// <summary>The same header as the main window's: the page runs under the same glass.</summary>
    private Grid LayUnderGlass(FrameworkElement header, ScrollViewer scroller)
    {
        var layers = new Grid();
        glass = new GlassHeader(scroller, layers); glass.SetInsets(HeaderInset, 0);
        // Its whole band takes the pointer, so nothing under the glass can be clicked.
        var band = new SmoothBorder { Child = header, Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
        layers.Children.Add(scroller); layers.Children.Add(glass); layers.Children.Add(band);
        scroller.ScrollChanged += (_, e) => { if (!ReferenceEquals(e.OriginalSource, scroller)) return; glass.SetOffset(scroller.VerticalOffset); if (toTop is not null) PanelMotion.Present([toTop], scroller.VerticalOffset > 44, rises: true); if (e.VerticalChange != 0 && OpenAbout is { } about) about.IsOpen = false; };
        // A control reached with the keyboard stops below the header, not under it.
        body.RequestBringIntoView += (_, e) =>
        {
            if (e.Handled || e.TargetObject is not FrameworkElement target || !body.IsAncestorOf(target)) return;
            var place = e.TargetRect.IsEmpty ? new Rect(target.RenderSize) : e.TargetRect;
            double top = target.TranslatePoint(place.TopLeft, scroller).Y;
            if (top >= HeaderInset || scroller.VerticalOffset <= 0) return;
            e.Handled = true; scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - HeaderInset - 4));
        };
        return layers;
    }

    /// <summary>Under its button, or above it where there is no room, and never past the window.</summary>
    private void KeepInWindow(System.Windows.Controls.Primitives.Popup popup, Button button, double inset = 12)
    {
        popup.CustomPopupPlacementCallback = (size, _, _) =>
        {
            var room = (Thickness)FindResource("MenuRoom"); double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX, wide = size.Width / scale - room.Left - room.Right, high = size.Height / scale - room.Top - room.Bottom;
            var window = Window.GetWindow(this); Rect spot = popup.PlacementRectangle.IsEmpty ? new Rect(button.RenderSize) : popup.PlacementRectangle; Point at = popup.PlacementTarget.TranslatePoint(spot.TopLeft, window);
            double x = Math.Clamp(at.X - inset, 8, Math.Max(8, window.ActualWidth - 8 - wide)), y = at.Y + spot.Height + 4; bool above = y + high > window.ActualHeight - 8; if (above) y = Math.Max(8, at.Y - 4 - high); popup.SetValue(PopupToggle.AboveProperty, above);
            return [new(new Point((x - room.Left - at.X) * scale, (y - room.Top - at.Y) * scale), System.Windows.Controls.Primitives.PopupPrimaryAxis.None)];
        };
    }

    private readonly List<(Border Track, SegmentSlider Slider)> segmentTracks = new();

    /// <summary>Choices of one kind stand in one track; the chosen one lies on a block that slides to it.</summary>
    private Border SegmentTrack(System.Windows.Controls.Primitives.UniformGrid segments)
    {
        var slider = new SegmentSlider(segments, segments.Columns); segments.Tag = slider;
        var segmentTrack = new SmoothBorder { Child = new Grid { Children = { slider.Block, segments } }, Padding = new Thickness(2), Margin = new Thickness(0, 12, 0, 0) };
        segmentTrack.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners");
        segmentTracks.RemoveAll(old => old.Track.Parent is null); segmentTracks.Add((segmentTrack, slider)); FitSegments(); return segmentTrack;
    }

    /// <summary>A few short, fixed options are all in sight; a list is for many, long or changing ones.</summary>
    private Grid SegmentRow(string label, string[] titles, string[] values, Func<string> current, Action<string> change)
    {
        var parts = new UniformGridCompat(titles.Length); var buttons = new Button[titles.Length];
        void Show() { for (int i = 0; i < buttons.Length; i++) ShowChoice(buttons[i], values[i] == current()); }
        for (int i = 0; i < titles.Length; i++)
        {
            string value = values[i]; var button = buttons[i] = Button(titles[i], () => { if (current() != value) change(value); Show(); });
            button.Tag = "Segment"; button.MinHeight = button.MinWidth = 0; button.Height = 24; button.Padding = new Thickness(8, 0, 8, 2); button.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); button.FontWeight = FontWeights.Normal;
            AutomationProperties.SetName(button, label + "：" + titles[i]); parts.Children.Add(button);
        }
        var track = SegmentTrack(parts); track.Margin = default; track.VerticalAlignment = VerticalAlignment.Center; Show(); RefreshTarget.Add(Show); return Row(label, track);
    }

    private BrushAlias? choiceHover, pictureHover;
    private readonly ResourceDictionary pictureLook = new();

    /// <summary>The block inside follows the track's corner, smaller by the space between them.</summary>
    private void FitSegments()
    {
        string look = owner.Tuning.Choice; bool raised = look == "Raised", plain = look == "Plain";
        choiceHover?.Follow(raised ? "PanelWashBrush" : "PanelRowHoverBrush"); // Where the chosen one is blue, one under the pointer is a paler blue, as in the lists.
        foreach (var (track, slider) in segmentTracks)
        {
            if (TryFindResource("ControlCorners") is CornerRadius corner) ((FrameworkElement)track.Child).Resources["ControlCorners"] = new CornerRadius(Math.Max(0, corner.TopLeft - 2));
            if (plain) track.Background = System.Windows.Media.Brushes.Transparent; else track.SetResourceReference(Border.BackgroundProperty, "PanelControlBrush");
            track.Padding = new Thickness(2);
            slider.Block.BorderThickness = new Thickness(raised ? 1 : 0); slider.Block.SetResourceReference(Border.BorderBrushProperty, "PanelThumbLineBrush"); slider.Block.SetResourceReference(Border.BackgroundProperty, raised ? "PanelThumbBrush" : "SelectedBrush");
            foreach (var button in ((Grid)track.Child).Children.OfType<Panel>().Single().Children.OfType<Button>()) ShowChoice(button, AutomationProperties.GetItemStatus(button) == "已选择");
        }
    }

    private readonly List<(Button Button, bool Danger, bool Plain)> framed = new();
    /// <summary>A button with a frame of its own follows the look chosen on the board.</summary>
    private Button Framed(Button button, bool danger = false, bool? plain = null)
    {
        bool bare = plain ?? danger; if (Simple) { button.SetResourceReference(FontSizeProperty, "PanelCaptionSize"); button.FontWeight = FontWeights.Normal; framed.Add((button, danger, bare)); PanelButtonLook.Dress(button, owner.Tuning.Button, danger, bare); }
        return button;
    }

    /// <summary>A chosen picture looks like a chosen record: light blue ground, no line around it; the words keep their colour. In a track the block slides under the chosen words.</summary>
    private void ShowChoice(Button button, bool chosen)
    {
        button.Tag ??= "Picture"; // The template keeps the chosen one as it is under the pointer.
        PressableMotion.SetIsEnabled(button, false); // What answers is the block that slides to it.
        button.BorderThickness = new Thickness(0); bool segment = Equals(button.Tag, "Segment"); // The ground alone tells, as in the filter.
        if (segment) { button.Background = System.Windows.Media.Brushes.Transparent; if (chosen && button.Parent is Panel { Tag: SegmentSlider slider } row) slider.Choose(row.Children.IndexOf(button)); }
        else { if (!button.Resources.MergedDictionaries.Contains(pictureLook)) button.Resources.MergedDictionaries.Add(pictureLook); button.SetResourceReference(BackgroundProperty, chosen ? "SelectedBrush" : "SettingsControlBrush"); }
        button.SetResourceReference(ForegroundProperty, "TextBrush");
        if (button.Content is string) button.SetResourceReference(ContentControl.ContentTemplateProperty, "PanelSign"); // Plain words would keep the app's text colour.
        if (segment && button.Content is string) button.ContentTemplate = FilterLabel.Choice;
        if (button.Content is Panel { Children: var parts } host && !parts.OfType<FilterLabel.ChoiceWords>().Any() && parts.OfType<TextBlock>().LastOrDefault() is { } name) if (segment) FilterLabel.ChoiceWords.Replace(host, name); else name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        AutomationProperties.SetItemStatus(button, chosen ? "已选择" : "未选择");
    }

    /// <summary>Buttons, lists and inputs share one ground, clear enough to be seen in the dark theme. Their line has the same colour, so it shows only around an open list.</summary>
    private void ShareControlLook(Panel host)
    {
        var aliases = new Grid { Visibility = Visibility.Collapsed };
        foreach (string key in new[] { "ActionBrush", "SearchBrush", "SettingsControlBrush", "BorderBrush", "SettingsStrokeBrush" }) aliases.Children.Add(new BrushAlias(Resources, key, "PanelControlBrush"));
        aliases.Children.Add(new BrushAlias(Resources, "HoverBrush", "PanelControlBrush")); // The usual one is the ground of an open category.
        aliases.Children.Add(new BrushAlias(Resources, "MenuHoverBrush", "PanelWashBrush")); // Seen on the page and on an open card alike.
        aliases.Children.Add(new BrushAlias(Resources, "SettingsHoverBrush", "PanelThumbLineBrush"));
        DockPanel.SetDock(aliases, Dock.Top); host.Children.Insert(0, aliases);
    }

    private sealed record Fold(StackPanel Whole, StackPanel Inner, Button Head, TextBlock Title, Action Refresh, Action<bool> Open, Func<bool> Opened, Action<double> Reach, Action Lessen, Action<bool> Warm);
    private readonly System.Collections.Generic.List<Fold> folds = new();

    /// <summary>The name over a list of things that belong together: heavier than what it names, never paler.</summary>
    private static TextBlock Caption(string text)
    {
        var caption = new TextBlock { Name = "GroupLabel", Text = text, Margin = new Thickness(0, 16, 0, 4), FontWeight = FontWeights.SemiBold };
        caption.SetResourceReference(TextBlock.FontSizeProperty, "PanelBodySize"); caption.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); return caption;
    }

    /// <summary>A value typed in place is as wide as its words. Enter, or a click anywhere else, ends the typing.</summary>
    private void AsPlainInput(TextBox input)
    {
        if (!Simple) return;
        input.Width = double.NaN; input.MinWidth = 64; // As wide as its words, but always a field.
        AimAt(input);
        input.AddHandler(KeyDownEvent, new System.Windows.Input.KeyEventHandler((_, e) => { if (e.Key == System.Windows.Input.Key.Enter) EndTyping(); }), true);
    }

    private void EndTyping()
    {
        if (System.Windows.Input.Keyboard.FocusedElement is TextBox typed && IsAncestorOf(typed)) Focus();
    }

    private readonly List<(Drawer Drawer, Action<bool> Turn)> drawers = new();

    /// <summary>What only counts while a switch is on is there only while it is on.</summary>
    private Drawer DrawerFor(FrameworkElement content, Func<bool> on, bool keepInView = true)
    {
        var drawer = new Drawer { Child = content, Visibility = Visibility.Collapsed }; bool open = false; Leaving? leaving = null;
        void Rest() { drawer.Shown = open ? 1 : 0; drawer.Opacity = 1; drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed; }
        void Turn(bool animate)
        {
            if (on() == open) return;
            open = !open; drawer.Visibility = Visibility.Visible;
            if (open && IsLoaded) { drawer.UpdateLayout(); foreach (var toggle in Inside<CheckBox>(content)) MoveToggleKnob(toggle, false); } // Hidden, a switch has no template yet.
            leaving?.End(); leaving = null;
            if (!animate || !IsVisible || !MotionPolicy.Allows(MotionDomain.Overlay)) { MotionDriver.Current.Cancel(drawer); Rest(); return; }
            if (!open && drawer.ActualHeight > 0)
            {
                double whole = drawer.ActualHeight / Math.Max(drawer.Shown, .001); var going = leaving = new Leaving(this, drawer, drawer.ActualHeight);
                MotionDriver.Current.Animate(drawer, "drawer", going.Start / whole, 0, MotionTokens.SettingsFold(going.Start), value => { drawer.Shown = value; drawer.Opacity = Math.Clamp(value * 1.5, 0, 1); going.Step(drawer.Shown * whole); }, () => { Rest(); going.End(); });
                return;
            }
            double was = drawer.Shown, all = Math.Max(content.DesiredSize.Height, 1), high = all, end = !open ? 0 : keepInView ? Math.Max(was, InSight(drawer, drawer, all) / all) : 1; high *= Math.Abs(end - was);
            MotionDriver.Current.Animate(drawer, "drawer", was, end, MotionTokens.SettingsFold(high), value => { drawer.Shown = value; drawer.Opacity = Math.Clamp(value * 1.5, 0, 1); if (open && keepInView) KeepInView(drawer); }, () => { Rest(); if (open && keepInView) KeepInView(drawer); });
        }
        drawers.Add((drawer, Turn)); Turn(false); RefreshTarget.Add(() => Turn(false)); return drawer;
    }

    /// <summary>What belongs to a line stands under it, set in, along a thin rail that starts at the line; the ground stays the same.</summary>
    private const double Indent = 16, SignColumn = 28;
    private static SmoothBorder Rail(double left)
    {
        var rail = new SmoothBorder { Name = "BelongsRail", Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(left, 0, 0, 14) /* near the line it belongs to; it ends with the last words, well before the next line */, IsHitTestVisible = false }; rail.SetResourceReference(Border.BackgroundProperty, "PanelThumbLineBrush"); return rail;
    }

    /// <summary>The options of a switch stand set in under it.</summary>
    private StackPanel OptionsOf(StackPanel card, Func<bool> on)
    {
        if (!Simple) return card;
        var inner = new StackPanel(); var ground = new SmoothBorder { Name = "SettingsGround", Child = inner, Padding = new Thickness(Indent, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8) };
        var drawer = DrawerFor(new SmoothBorder { Child = new Grid { Children = { Rail(0), ground } }, Padding = new Thickness(8, 0, 8, 0) }, on); drawer.Margin = new Thickness(-8, 0, -8, 0); card.Children.Add(drawer); return inner;
    }

    /// <summary>Options under a switch are a size smaller; a fold among them opens on the page's own ground, to be told from theirs.</summary>
    private void AsOptions(StackPanel inner)
    {
        if (!Simple) return;
        foreach (var part in inner.Children.OfType<FrameworkElement>()) if (part is CheckBox or Grid) part.MinHeight = 32;
        foreach (var button in Inside<Button>(inner).Where(button => button.Content is DockPanel)) button.MinHeight = 32;
        foreach (var fold in folds.Where(fold => inner.IsAncestorOf(fold.Whole) || Inside<Button>(inner).Contains(fold.Head)))
        {
            fold.Head.MinHeight = 32; foreach (var row in fold.Inner.Children.OfType<FrameworkElement>()) if (row is CheckBox or Grid) row.MinHeight = 32;
        }
    }

    private void FollowSwitches() { foreach (var (_, turn) in drawers.ToArray()) turn(true); foreach (var fold in folds) fold.Refresh(); foreach (var follow in followers) follow(); }

    /// <summary>Inside a fold: the switch that counts, then smaller options, then, below a line and in grey, what is done to the whole.</summary>
    private static void AsLesser(StackPanel content, StackPanel actions)
    {
        foreach (var toggle in Inside<CheckBox>(content)) toggle.MinHeight = 32;
        foreach (var row in content.Children.OfType<Drawer>().Select(drawer => drawer.Child).OfType<StackPanel>().Prepend(content).SelectMany(part => part.Children.OfType<Grid>())) row.MinHeight = 32;
        var line = new SmoothBorder { Height = 1, Margin = new Thickness(0, 8, 0, 8) }; line.SetResourceReference(Border.BackgroundProperty, "PanelControlBrush");
        content.Children.Insert(content.Children.IndexOf(actions), line);
        foreach (var button in actions.Children.OfType<Button>())
        {
            button.MinHeight = 32; button.SetResourceReference(FontSizeProperty, "PanelCaptionSize");
            if (button.Content is DockPanel { Children: var parts } && button != actions.Children[^1]) ((TextBlock)parts[1]).SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        }
    }

    /// <summary>A whole category opened in place: its options are smaller than the line that names it.</summary>
    private static void AsLesser(StackPanel content)
    {
        foreach (var card in Inside<Border>(content).Where(border => border.Name == "SettingsGroupCard").Select(border => (StackPanel)border.Child))
            foreach (var part in card.Children.OfType<FrameworkElement>())
                if (part is CheckBox or Grid) part.MinHeight = 32;
        foreach (var button in Inside<Button>(content).Where(button => button.Content is DockPanel)) button.MinHeight = 32;
    }

    private static TextBlock LeadSign(string glyph, string brush)
    {
        var sign = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 16, Width = 28, VerticalAlignment = VerticalAlignment.Center };
        sign.SetResourceReference(TextBlock.ForegroundProperty, brush); return sign;
    }

    /// <summary>An action that adds to the list above it: blue, its plus in the column of the list's signs.</summary>
    private void AsAdd(Button button)
    {
        if (!Simple) return;
        AsRow(button, "\uE710"); var line = (DockPanel)button.Content; line.Children.RemoveAt(0);
        var sign = LeadSign("\uE710", "AccentBrush"); DockPanel.SetDock(sign, Dock.Left); line.Children.Insert(0, sign);
        ((TextBlock)line.Children[1]).SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
    }

    /// <summary>What was switched off by hand is said in red: nothing comes from there.</summary>
    private const string Disabled = "已停用";

    /// <summary>One line that opens to the options behind it. Open, its name is bold and one card holds it together with its options.</summary>
    private Fold AddFold(StackPanel card, string title, Func<string>? summary = null, string? glyph = null, Action? opening = null, Action? closed = null)
    {
        var name = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var about = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.Normal };
        about.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize"); about.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var turn = new System.Windows.Media.RotateTransform();
        var chevron = new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, RenderTransform = turn, RenderTransformOrigin = new Point(.5, .5) };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var line = new Grid();
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        if (glyph is not null) line.Children.Add(LeadSign(glyph, "MutedBrush"));
        Grid.SetColumn(name, 1); Grid.SetColumn(about, 2); Grid.SetColumn(chevron, 3);
        line.Children.Add(name); line.Children.Add(about); line.Children.Add(chevron);
        // The hover ground reaches 8 past the text on both sides, so the text itself stays in line with the other rows.
        var head = new Button { Content = line, Style = (Style)owner.FindResource("FolderMenuRow"), MinHeight = 36 };
        head.SetResourceReference(FontSizeProperty, "PanelBodySize"); AutomationProperties.SetName(head, title);
        var inner = new StackPanel();
        // Its ground is as wide as the head's, so controls inside keep the right key line of the page.
        var ground = new SmoothBorder { Name = "SettingsGround", Child = inner };
        ground.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); ground.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners");
        var rail = Rail(glyph is null ? 0 : 7); rail.Visibility = Visibility.Collapsed; // Under the middle of the sign, where there is one.
        var window = new SmoothBorder { Child = new Grid { Children = { rail, ground } }, Visibility = Visibility.Collapsed, ClipToBounds = true };
        // Open, the line that names it and what it holds are one card: the same ground lies under both.
        var sheet = new SmoothBorder { Name = "FoldSheet", Opacity = 0, IsHitTestVisible = false }; sheet.SetResourceReference(Border.CornerRadiusProperty, "ControlCorners"); sheet.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Border.Background)) { Source = ground });
        void Lay(double height, double shown) { sheet.Opacity = shown; sheet.Margin = new Thickness(ground.Margin.Left, 0, ground.Margin.Right, Math.Min(ground.Margin.Bottom, height)); }
        var whole = new StackPanel { Children = { new Grid { Children = { sheet, new StackPanel { Children = { head, window } } } } } }; card.Children.Add(whole);
        Leaving? leaving = null; double reach = 1; bool opened = false, lesser = false; // The name of whatever is open is bold, at every depth.
        // How far the card goes past the words, which stay where they are.
        void Reach(double by)
        {
            head.Padding = window.Padding = new Thickness(by, 0, by, 0); head.Margin = window.Margin = new Thickness(-by, 0, -by, 0);
            bool led = lesser || owner.FlatSettings; /* Without a card the rail alone says what belongs here. */ double set = !led ? 0 : !lesser ? 20 /* as little as shows it, so lines keep their room */ : glyph is null ? Indent : SignColumn; rail.Margin = new Thickness(rail.Margin.Left, 0, 0, lesser ? 14 : 28); rail.Visibility = led ? Visibility.Visible : Visibility.Collapsed;
            ground.Padding = new Thickness(by + set, lesser ? 0 : 8, by, lesser ? 0 : 8); ground.Margin = new Thickness(-by, 0, -by, lesser ? 8 : 12); Lay(opened ? double.MaxValue : 0, opened ? 1 : 0);
        }
        Reach(8);
        void Refresh() { about.Text = summary?.Invoke() ?? ""; about.SetResourceReference(TextBlock.ForegroundProperty, about.Text == Disabled ? "PanelCloseBrush" : "MutedBrush"); }
        void Open(bool open) => Turn(open, false);
        void Turn(bool open, bool animate)
        {
            if (opened == open && !animate) return;
            opened = open; leaving?.End(); leaving = null;
            if (open) { name.FontWeight = FontWeights.SemiBold; opening?.Invoke(); } else name.ClearValue(TextBlock.FontWeightProperty);
            if (glyph is not null && line.Children[0] is TextBlock lead) lead.FontWeight = open ? FontWeights.Bold : FontWeights.Normal; // The sign goes with its name.
            AutomationProperties.SetItemStatus(head, open ? "已展开" : "已折叠");
            double from = window.IsVisible ? window.ActualHeight : 0, angle = open ? 180 : 0;
            window.Visibility = Visibility.Visible;
            if (open && IsLoaded)
            {
                window.Height = double.NaN; window.UpdateLayout(); // A switch that was hidden has no template yet, so its knob is placed now.
                foreach (var toggle in Inside<CheckBox>(inner)) MoveToggleKnob(toggle, false);
            }
            if (!animate || !IsVisible || !MotionPolicy.Allows(MotionDomain.Overlay)) { MotionDriver.Current.Cancel(window); turn.Angle = angle; Rest(); return; }
            bool rested = !MotionDriver.Current.HasChannel(window, "fold"); double to = open ? InSight(window, whole, window.ActualHeight) : 0;
            window.Height = from; window.UpdateLayout(); var going = leaving = open ? null : new Leaving(this, window, from); double begin = going?.Start ?? from; if (open) reach = Math.Max(to, 1); else if (rested) reach = Math.Max(begin, 1);
            MotionDriver.Current.Animate(window, "fold", begin, to, MotionTokens.SettingsFold(to - begin), at => { window.Height = Math.Max(0, at); window.Opacity = Math.Clamp(window.Height / reach * 1.5, 0, 1); sheet.Opacity = window.Opacity; Lay(window.Height, sheet.Opacity); if (open) KeepInView(whole); else going!.Step(window.Height); }, () => { Rest(); going?.End(); if (open) KeepInView(whole); });
            MotionDriver.Current.Animate(window, "fold-turn", turn.Angle, angle, MotionTokens.SettingsFold(to - begin), value => turn.Angle = value);
        }
        void Rest() { window.Height = double.NaN; window.Opacity = 1; window.Visibility = opened ? Visibility.Visible : Visibility.Collapsed; Lay(opened ? double.MaxValue : 0, opened ? 1 : 0); if (!opened) closed?.Invoke(); }
        var fold = new Fold(whole, inner, head, name, Refresh, Open, () => opened, Reach, () => lesser = true, on => { if (opened) return; window.Height = on ? 0 : double.NaN; window.Visibility = on ? Visibility.Visible : Visibility.Collapsed; });
        head.Click += (_, _) => Turn(!opened, true);
        folds.Add(fold); Refresh(); return fold;
    }

    /// <summary>
    /// What closes on a scrolled page. Only the part in sight is folded, the page goes along in the same motion to where it will
    /// end, and it keeps its length until then: left to itself it would first stand still and then be pulled back step by step.
    /// </summary>
    private sealed class Leaving
    {
        private static Leaving? last;
        private readonly SmoothScrollViewer? page; private readonly Border? room; private readonly double full, from, to; private bool over;
        internal double Start { get; }

        internal Leaving(SettingsPanel panel, FrameworkElement part, double height)
        {
            Start = full = height; last = this;
            if (panel.body.Parent is not SmoothScrollViewer { ScrollableHeight: > 0 } scroller || !part.IsVisible || height <= 0) return;
            scroller.CancelWheelMotion(); page = scroller; from = scroller.VerticalOffset; to = Math.Clamp(scroller.ExtentHeight - height - scroller.ViewportHeight, 0, from);
            Start = Math.Clamp(scroller.ViewportHeight - part.TranslatePoint(new Point(), scroller).Y, 1, height); room = new Border { IsHitTestVisible = false }; panel.body.Children.Add(room); Step(Start);
        }

        internal void Step(double height)
        {
            if (over || page is null) return;
            room!.Height = Math.Max(0, full - height); if (last == this) page.PlaceAt(to + (from - to) * Math.Clamp(height / Start, 0, 1));
        }

        internal void End() { if (over) return; over = true; if (room?.Parent is Panel holder) holder.Children.Remove(room); }
    }

    /// <summary>How much of what opens will be in sight once the page has moved up for it. Only that is unrolled, as only that is rolled up again: both ways are then equally long and equally quick.</summary>
    private double InSight(FrameworkElement part, FrameworkElement whole, double height)
    {
        if (body.Parent is not ScrollViewer scroller || !part.IsVisible) return height;
        double at = part.TranslatePoint(new Point(), scroller).Y, top = whole.TranslatePoint(new Point(), scroller).Y, move = Math.Max(0, Math.Min(at + height + 8 - scroller.ViewportHeight, top - HeaderInset - 4));
        return Math.Clamp(scroller.ViewportHeight - (at - move) + 8, 1, height);
    }

    /// <summary>What opens below the edge draws the page up with it, but never its own name out of sight.</summary>
    private void KeepInView(FrameworkElement whole)
    {
        var scroller = (ScrollViewer)body.Parent; if (!whole.IsVisible) return; scroller.UpdateLayout();
        double top = whole.TranslatePoint(new Point(), scroller).Y, over = top + whole.ActualHeight + 8 - scroller.ViewportHeight, move = Math.Min(over, top - HeaderInset - 4);
        if (move > .5) scroller.ScrollToVerticalOffset(scroller.VerticalOffset + move);
    }

    private void RefreshFolds() { foreach (var fold in folds) fold.Refresh(); }
    /// <summary>Opens or closes what lies folded inside the open category.</summary>
    internal void OpenFolds(bool open) { foreach (var page in pages.Where(page => page.Fold.Opened())) foreach (var fold in folds.Where(fold => fold != page.Fold && Holds(page.Content, fold.Whole))) fold.Open(open); }

    private static bool Holds(DependencyObject outer, DependencyObject? part)
    {
        for (; part is not null; part = LogicalTreeHelper.GetParent(part)) if (part == outer) return true;
        return false;
    }

    /// <summary>Only an open category is a card. What opens inside it keeps that one ground and is set in along its rail: grounds that take turns by depth only make one dizzy.</summary>
    private void LayGrounds()
    {
        if (home is null) return;
        foreach (var ground in Inside<Border>(home).Where(border => border.Name == "SettingsGround"))
        {
            int depth = 0; for (var up = LogicalTreeHelper.GetParent(ground); up is not null; up = LogicalTreeHelper.GetParent(up)) if (up is Border { Name: "SettingsGround" }) depth++;
            if (depth == 0 && !owner.FlatSettings) ground.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); else ground.Background = System.Windows.Media.Brushes.Transparent;
            if (folds.FirstOrDefault(fold => fold.Inner == ground.Child) is not { } fold) continue;
            if (depth == 0) { fold.Reach(owner.FlatSettings ? 8 : 12); continue; } // Without a card, what lights up stands on the window's own line.
            fold.Lessen(); fold.Reach(8);
            fold.Head.MinHeight = 32;
        }
    }
}
