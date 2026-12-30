using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// The dev build's narrow panel. It rearranges the shipped window's own controls, so commands,
/// shortcuts and tooltips are the same objects; without --lab nothing here runs. Two looks share
/// that arrangement and can be switched while the window is open (<see cref="ApplyPanelStyle"/>).
/// </summary>
public partial class MainWindow
{
    internal const double PanelWidth = 400, PanelHeight = 560;
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    /// <summary>Must equal the HistoryRowHeight resource: scrolling, paging and drag selection are computed from it.</summary>
    internal double PanelRowHeight { get; private set; } = 44;
    private readonly Dictionary<string, BrushAlias> panelAliases = new();
    private string? panelStyle;
    /// <summary>The list reaches under the header; its rows start and end this far inside it.</summary>
    internal double ListTopInset { get; private set; }
    internal double ListBottomInset { get; private set; }
    private Grid? panelTopRow, panelFilters;
    private StackPanel? panelButtons;
    private Button? panelSettings, panelSearch;
    internal Button? panelClose;
    private GlassHeader? panelGlass;
    internal PanelTuning Tuning { get; private set; } = new();
    private bool panelSearchOpen;
    private double panelSearchShown;
    private Button? panelFavorite;
    private FrameworkElement[] panelActions = [];
    private FrameworkElement[] panelTop = [];
    private Button? panelUpdate;
    private ScrollViewer? panelDayScroll;
    private VirtualizingStackPanel? panelRows;
    private double panelClipOffset = -1;

    /// <summary>The quiet list all in white: no cards at all, in the settings neither.</summary>
    internal bool FlatGround => panelStyle != PanelStyle.Cards && Tuning.Ground == "Plain";
    /// <summary>The window and its settings always lie on one ground, so opening them does not turn it another colour.</summary>
    /// <summary>The settings look the same beside the quiet list and the cards.</summary>
    internal bool FlatSettings => Tuning.Ground == "Plain";
    internal string SettingsGround => FlatSettings ? "SettingsCardBrush" : "BackgroundBrush";
    internal string PageGround => FlatGround ? "SettingsCardBrush" : "BackgroundBrush";
    /// <summary>What the quiet records lie on together.</summary>
    private readonly SmoothBorder recordSheet = new() { Name = "RecordSheet", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 16, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed, RenderTransform = new TranslateTransform() };
    private int sheetCount = -1;

    private void ApplyGrounds()
    {
        WindowFrame.SetResourceReference(Border.BackgroundProperty, PageGround); SettingsBackdrop.SetResourceReference(Border.BackgroundProperty, SettingsGround); SettingsCard.SetResourceReference(Border.BackgroundProperty, SettingsGround);
        panelAliases["card"].Follow(FlatGround ? "GlassHighlightBrush" : "SettingsCardBrush"); recordSheet.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); recordSheet.SetResourceReference(Border.CornerRadiusProperty, "RowCorners");
        sheetCount = -1; LaySheet();
    }

    /// <summary>The sheet goes with its records, 4 past the first and the last; only as much of it is laid as can be seen.</summary>
    private void LaySheet()
    {
        int count = HistoryList.Items.Count; bool shown = panelStyle == PanelStyle.Quiet && !FlatGround && count > 0; recordSheet.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown) { MotionDriver.Current.Cancel(recordSheet); sheetCount = count; return; }
        double offset = HistoryScroll?.VerticalOffset ?? 0, start = ListTopInset - 4 - offset, room = Math.Max(HistoryList.ActualHeight, 1), top = Math.Max(start, -40), bottom = Math.Min(start + count * PanelRowHeight + 8, room + 40);
        ((TranslateTransform)recordSheet.RenderTransform).Y = top; double height = Math.Max(0, bottom - top); bool changed = sheetCount > 0 && sheetCount != count; sheetCount = count;
        if (changed && IsVisible && MotionPolicy.Allows(MotionDomain.Overlay) && Math.Abs(recordSheet.ActualHeight - height) > 1) MotionDriver.Current.Animate(recordSheet, "sheet", recordSheet.ActualHeight, height, MotionTokens.Fold, value => recordSheet.Height = Math.Max(0, value));
        else if (!MotionDriver.Current.HasChannels(recordSheet)) recordSheet.Height = height;
        else if (!changed && Math.Abs(recordSheet.Height - height) > 1 && offset != sheetOffset) { MotionDriver.Current.Cancel(recordSheet); recordSheet.Height = height; } // Scrolled meanwhile.
        sheetOffset = offset;
    }
    private double sheetOffset;

    private void InitializePanelLayout()
    {
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        MinWidth = 340; MinHeight = 400; ((Grid)HistoryList.Parent).Children.Insert(0, recordSheet); HistoryList.SizeChanged += (_, _) => LaySheet();
        Tuning = PanelTuning.Load(Store.DirectoryPath);
        var aliases = new Grid { Visibility = Visibility.Collapsed };
        ((Grid)HistoryHost.Parent).Children.Add(aliases);
        void Alias(string name, ResourceDictionary target, string key, string source)
        { var alias = new BrushAlias(target, key, source); panelAliases[name] = alias; aliases.Children.Add(alias); }
        // Blue is kept for selection: the chosen filter is told apart by weight and position.
        Alias("filter", TypeFilterBar.Resources, "FilterSelectedLabelBrush", "TextBrush");
        Alias("filter-hover", TypeFilterBar.Resources, "FilterHoverBrush", "PanelRowHoverBrush");
        PressableMotion.SetPressGroup(TypeFilterBar, false); foreach (var filter in TypeFilterButtons()) { PressableMotion.SetIsEnabled(filter, false); KeepFocusInList(filter); } // What answers is the block that slides to it.
        Alias("card", HistoryList.Resources, "RowCardBrush", "SettingsCardBrush");
        Alias("selected", HistoryList.Resources, "RowSelectedBrush", "PanelRowSelectedBrush");
        Alias("search", SearchBorder.Resources, "MutedBrush", "SettingsSecondaryBrush"); // The box is darker than the list, so its hint is too.
        Alias("icon", HistoryList.Resources, "RowActionForeground", "MutedBrush");
        HistoryList.Resources["RowCardBorderBrush"] = HistoryList.Resources["RowSelectedBorderBrush"] = Brushes.Transparent;
        Alias("hover", HistoryList.Resources, "RowHoverBrush", "PanelRowHoverBrush"); // Two depths of one blue: paler under the pointer, deeper when chosen.

        var tools = PrimaryToolbar.Children.OfType<StackPanel>().SelectMany(capsule => capsule.Children.OfType<Button>()).ToArray();
        foreach (var button in tools)
        {
            ((Panel)button.Parent).Children.Remove(button);
            StylePanelButton(button);
        }
        PrimaryToolbar.Visibility = Visibility.Collapsed;
        panelSettings = tools[1];
        PinButton.ContentTemplate = null; PinButton.Content = "\uE718"; // Acts on the whole selection, so it never shows one record's state.
        BuildPanelHeader();
        BuildPanelRecordBar();
        BuildPanelEmpty();
        ApplyPanelStyle(Store.Settings.PanelStyle);
        Loaded += (_, _) => { AttachPanelDay(); PlayPanelEntrance(); };
    }

    internal static void StylePanelButton(Button button)
    {
        button.Width = button.Height = 28; button.BorderThickness = new Thickness(0); button.Background = Brushes.Transparent; button.FontSize = 14;
        button.SetResourceReference(ForegroundProperty, "TextBrush");
        GlassSegment.SetCorners(button, new CornerRadius(6)); button.Template = (ControlTemplate)Application.Current.FindResource("PanelKeyTemplate");
    }

    private void PlayPanelEntrance()
    {
        if (RuntimeFeatureSwitches.PanelLayout) rowLayoutTransition.PlayEntrance(HistoryList);
    }

    // ---- Looks -------------------------------------------------------------------------------

    /// <summary>The user's choice, from settings or the lab: applied at once, saved, and shown in both places.</summary>
    internal void ChoosePanelStyle(string style)
    {
        Store.Settings.PanelStyle = PanelStyle.Normalize(style); Store.SaveSettings();
        ApplyPanelStyle(style);
        (SettingsContent.Content as SettingsPanel)?.RefreshFromSettings();
        labWindow?.RefreshState();
    }

    /// <summary>Applies one of the looks; the record at the top of the list stays there.</summary>
    internal void ApplyPanelStyle(string? requested)
    {
        if (!RuntimeFeatureSwitches.PanelLayout || panelTopRow is null) return;
        string style = PanelStyle.Normalize(requested);
        if (style == panelStyle) return;
        bool first = panelStyle is null, cards = style == PanelStyle.Cards;
        int top = first ? 0 : (int)Math.Round((HistoryScroll?.VerticalOffset ?? 0) / PanelRowHeight);
        if (!first) rowLayoutTransition.Cancel(HistoryList);
        panelStyle = style;
        PanelRowHeight = cards ? 96 : 44;
        ListTopInset = 80; ListBottomInset = 8;
        foreach (var (key, value) in new (string, object)[]
        {
            // Boxes stand on the 16-pixel key lines: filters, source and records on the left, records on the right.
            ("PageHeaderMargin", new Thickness(16, 8, 9, 0)),
            ("SearchRowMargin", new Thickness(0)), ("SearchInnerPadding", new Thickness(8, 0, 2, 0)),
            ("FilterRowMargin", new Thickness(-8, 8, 0, 0)),
            ("HistoryHostMargin", new Thickness(cards ? 16 : 4, 0, 0, 0)),
            ("HistoryItemsMargin", new Thickness(0, ListTopInset, 0, ListBottomInset)), ("HistoryBarMargin", new Thickness(0, ListTopInset, 1, ListBottomInset)),
            ("RowSurfaceMargin", cards ? new Thickness(0, 4, 16, 4) : new Thickness(12, 1, 16, 1)),
            ("RowCardMargin", cards ? new Thickness(0, 4, 16, 4) : new Thickness(12, 1, 16, 1)),
            ("RowContentMargin", cards ? new Thickness(12, 0, 24, 0) : new Thickness(20, 0, 20, 0)),
            ("HistoryRowHeight", PanelRowHeight),
            ("OrderBadgeWidth", cards ? 18d : 32d), ("OrderBadgeHeight", 18d), ("OrderBadgeMargin", cards ? new Thickness(12, 14, 0, 0) : new Thickness(29, 3, 0, 0)), ("RowSelectedBarWidth", 0d),
            ("RowActionFontSize", 12d), ("FilterSelectionInset", new Thickness(0)), ("RowCardCorners", new CornerRadius(cards ? 10 : 8)),
            ("ToastMargin", new Thickness(16)), ("ToastPadding", new Thickness(12, 6, 12, 7)),
            ("SettingsBarMargin", new Thickness(2, SettingsPanel.HeaderInset, 0, 3)),
            ("SettingsSectionMargin", new Thickness(0)), ("SettingsCardPadding", new Thickness(12, 8, 12, 8)), ("SettingsLabelFontSize", Tuning.BodySize), ("ToggleWholeRow", false), ("ToggleStateVisibility", Visibility.Collapsed),
            ("SettingsCardMargin", new Thickness(0, 0, 0, 12)), ("SettingsRowMargin", new Thickness(0)), ("SettingsControlColumnWidth", 132d),
        }) Resources[key] = value;


        // One line for the filters, search and window; one for the source, the count and the selected records' actions.
        SearchBorder.Height = TypeFilterBar.Height = 28; TypeFilterRow.Height = 28;
        SearchBorder.BorderThickness = new Thickness(1);
        foreach (var filter in TypeFilterButtons()) filter.MinWidth = 44;
        FilterFavoriteButton.Visibility = Visibility.Visible; TypeFilterSegments.Columns = 5;
        ApplyPanelTuning();
        HeaderDivider.Visibility = Visibility.Collapsed;
        panelGlass!.SetInsets(ListTopInset, ListBottomInset, cards ? 16 : 4);

        HistoryList.ItemTemplate = (DataTemplate)FindResource("Panel" + style + "Row");
        StylePanelFolderButton();
        (SettingsContent.Content as SettingsPanel)?.ApplyPanelLook();
        UpdatePanelRecordBar(HistoryList.SelectedItems.Count);
        if (first) return;
        HistoryList.UpdateLayout();
        HistoryScroll?.ScrollToVerticalOffset(top * PanelRowHeight);
        UpdatePanelScroll();
        Dispatcher.BeginInvoke(() =>
        {
            PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
            rowLayoutTransition.PlayEntrance(HistoryList);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>A choice on the experiment board: applied at once and remembered for the next start.</summary>
    internal void ChoosePanelTuning(PanelTuning tuning)
    {
        Tuning = tuning; tuning.Save(Store.DirectoryPath); ApplyPanelTuning(); edgeDock?.StyleChanged();
        UpdateLayout(); PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
        labWindow?.RefreshState(); UpdateActions();
    }

    /// <summary>
    /// Drawn as browsers and the system's own apps do: smooth outlines with the fine edges of ClearType. Forced onto whole pixels, slanted strokes turn into stairs that show even on a 4K screen;
    /// plain grey edges look washed out. Only below one and a half, where a stroke is a single pixel wide, do letters lie on whole pixels.
    /// </summary>
    private void FitText(double scale)
    {
        bool sharp = Tuning.Text != "Soft"; var fitting = sharp && scale < 1.5 ? TextFormattingMode.Display : TextFormattingMode.Ideal; var edges = sharp ? TextRenderingMode.ClearType : TextRenderingMode.Grayscale;
        Application.Current.Resources["TextFitting"] = fitting; Application.Current.Resources["TextEdges"] = edges; TextOptions.SetTextFormattingMode(this, fitting); TextOptions.SetTextRenderingMode(this, edges);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); if (panelFilters is not null) FitText(newDpi.DpiScaleX); }

    private void ApplyPanelTuning()
    {
        PanelMotion.Dwell = Tuning.Dwell; PanelMotion.Fades = Tuning.RowKeys == "Fade"; ApplyGrounds();
        // Two sizes only: what is read, and what describes it.
        foreach (var (key, value) in new (string, object)[]
        {
            ("PanelBodySize", Tuning.BodySize), ("PanelCaptionSize", Tuning.CaptionSize), ("SearchInputFontSize", Tuning.BodySize), ("FilterButtonFontSize", Tuning.LeadSize),
            ("SearchCorners", new CornerRadius(Tuning.Radius)), ("FilterCorners", new CornerRadius(Tuning.Radius)),
            ("RowCorners", new CornerRadius(panelStyle == PanelStyle.Cards ? 10 : Tuning.Radius)),
            ("CaptionButtonCorners", new CornerRadius(Math.Min(Tuning.Radius, 14))), ("FilterSelectionCorners", new CornerRadius(Tuning.Radius)),
        }) Resources[key] = value;
        // As in the list: what lights up stands on the 16 lines, words and signs 8 further in. White cards on grey are such plates themselves.
        double inside8 = FlatSettings ? 24 : 16; Resources["SettingsHeaderMargin"] = new Thickness(inside8 - 8, 8, 8, 4); Resources["SettingsBodyMargin"] = new Thickness(inside8, SettingsPanel.HeaderInset + 4, inside8, 24);
        Application.Current.Resources["UiFont"] = PanelTuning.Face(Tuning.Font); Application.Current.Resources["ToolTipFontSize"] = Tuning.CaptionSize; Application.Current.Resources["ToolTipMaxWidth"] = 320d; SetResourceReference(FontFamilyProperty, "UiFont"); // The window itself would keep the system font.
        (SettingsContent.Content as SettingsPanel)?.ApplyPanelLook(); DressEmptyKeys(); Resources["SettingsLabelFontSize"] = Tuning.BodySize;
        FolderFilterButton.FontSize = Tuning.CaptionSize; if (panelUpdate is not null) panelUpdate.FontSize = Tuning.CaptionSize;
        Dispatcher.BeginInvoke(AlignPanelText, DispatcherPriority.Loaded);

        // Rows are drawn with ClearType, but behind a backdrop WPF silently softens everything else, so the same black
        // looked like two. The ground here is opaque: ask for the sharp kind everywhere.
        bool sharp = Tuning.Text != "Soft";
        // The hint does not pass through a clip, a mask or an opacity, so every part that may start such a layer asks again.
        TypeFilterBar.ClipToBounds = false;
        foreach (UIElement part in new UIElement[] { WindowFrame, HeaderPanel, SettingsCard, HistoryBorder, HistoryList }.Concat(PanelParts(HeaderPanel))) RenderOptions.SetClearTypeHint(part, sharp ? ClearTypeHint.Enabled : ClearTypeHint.Auto);
        FitText(VisualTreeHelper.GetDpi(this).DpiScaleX);
        CachedHistoryRow.SharpText = sharp; SetValue(CrispText.OnProperty, sharp);
        foreach (var row in PanelRows(HistoryList)) row.RefreshTextLook();
        // The first line leads by weight too: two sizes more alone are hardly seen.
        Resources["PanelLeadWeight"] = Tuning.Text == "Bold" ? FontWeights.Bold : FontWeights.SemiBold;
        Resources["PanelBodyWeight"] = Tuning.Text == "Bold" ? FontWeights.SemiBold : FontWeights.Normal;

        bool raised = Tuning.Filter == "Raised", plain = Tuning.Filter == "Plain";
        string track = plain ? "PanelNoBrush" : "PanelTrackBrush"; Resources["PanelNoBrush"] = Brushes.Transparent;
        TypeFilterBar.BorderThickness = default;
        TypeFilterBar.SetResourceReference(Border.BackgroundProperty, track);
        // The search button wears the same frame, so its box seems to unfold from it.
        panelSearch!.BorderThickness = default;
        panelSearch.SetResourceReference(BackgroundProperty, track); GlassSegment.SetCorners(panelSearch, new CornerRadius(Tuning.Radius));
        // Without frames the search is one more sign of the first line. Its open box is a plain fill in every look: the caret shows where one types.
        panelSearch.FontSize = plain ? 16 : 14;
        SearchBorder.SetResourceReference(Border.BackgroundProperty, "PanelControlBrush"); SearchBorder.BorderBrush = Brushes.Transparent;
        // What appears behind any other header button under the pointer has the chosen corners too.
        foreach (var button in PanelParts(HeaderPanel).OfType<Button>().Where(button => button != panelSearch && !TypeFilterButtons().Contains(button))) GlassSegment.SetCorners(button, new CornerRadius(Math.Min(Tuning.Radius, 14)));
        // Colour fringes help letters, but on thin line icons they show as blue and orange edges.
        foreach (var part in PanelParts(HeaderPanel))
            if (part is Button { FontFamily: var face } && face.Source.Contains("Icons") || part is TextBlock { FontFamily: var own } && own.Source.Contains("Icons")) TextOptions.SetTextRenderingMode(part, TextRenderingMode.Grayscale);
        AlwaysOnTopButton.Content = PanelIcon(Tuning.OnTopIcon);
        TypeFilterSelectionSurface.BorderThickness = new Thickness(raised ? 1 : 0); TypeFilterSelectionSurface.SetResourceReference(Border.BorderBrushProperty, "PanelThumbLineBrush");
        panelAliases["filter-hover"].Follow(raised ? "PanelWashBrush" : "PanelRowHoverBrush");
        TypeFilterSelectionSurface.SetResourceReference(Border.BackgroundProperty, raised ? "PanelThumbBrush" : "SelectedBrush");
        panelGlass!.SetLook(PageGround, Tuning.GlassLook.Blur, Tuning.GlassLook.Tint);
        DressMenuGlass(); toastGlass!.SetLook("InkBrush", Tuning.GlassLook.Blur, Tuning.GlassLook.Tint, Math.Max(0, Tuning.Radius - 1)); DressToast();
    }

    internal const int TipDelay = 3000;
    private static bool tipsWatched;
    // The event is raised on the control alone and never reaches the window, so it is caught for every control.
    private static void WatchTips()
    {
        if (tipsWatched) return;
        tipsWatched = true;
        // Only a pointer that really rests asks what a thing is; and each thing is asked anew, not in passing after the first.
        ToolTipService.InitialShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(TipDelay)); ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(0));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler(KeepTipInside));
    }

    /// <summary>A hint belongs to its window: it opens under its control, or above where there is no room, and never crosses the window's edge.</summary>
    private static void KeepTipInside(object sender, ToolTipEventArgs e)
    {
        if (!RuntimeFeatureSwitches.PanelLayout || sender is not FrameworkElement target || GetWindow(target) is not { } window || PresentationSource.FromVisual(target) is null || PresentationSource.FromVisual(window) is null) return;
        object? content = ToolTipService.GetToolTip(target); bool own = content is ToolTip;
        if (content is null || content is System.Windows.UIElement && !own) return;
        var probe = content as ToolTip ?? new ToolTip { Content = content };
        if (probe.IsOpen) return;
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Rect place = TipPlace(probe.DesiredSize, new Rect(window.PointFromScreen(target.PointToScreen(new Point())), window.PointFromScreen(target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight)))), new Size(window.ActualWidth, window.ActualHeight));
        ToolTipService.SetPlacement(target, System.Windows.Controls.Primitives.PlacementMode.Relative); ToolTipService.SetPlacementTarget(target, window);
        ToolTipService.SetHorizontalOffset(target, place.X); ToolTipService.SetVerticalOffset(target, place.Y);
    }

    /// <summary>Where a hint of this size goes; its outer 12 pixels are only shadow.</summary>
    internal static Rect TipPlace(Size tip, Rect target, Size window)
    {
        const double shadow = 12, gap = 4, edge = 8;
        double x = Math.Clamp(target.Left + target.Width / 2 - tip.Width / 2, edge - shadow, Math.Max(edge - shadow, window.Width - edge + shadow - tip.Width));
        double below = target.Bottom + gap - shadow, y = below + tip.Height - shadow <= window.Height - edge ? below : target.Top - gap + shadow - tip.Height;
        return new Rect(new Point(x, Math.Max(edge - shadow, y)), tip);
    }

    /// <summary>The words of the source button, and the search box's glass, start where the first filter's word starts.</summary>
    private void AlignPanelText()
    {
        if (Descendant<TextBlock>(FilterAllButton) is not { ActualWidth: > 0 } word) return;
        double start = Math.Round(word.TranslatePoint(new Point(), TypeFilterBar).X, 2);
        FolderFilterButton.Padding = new Thickness(start, 0, 8, 0); ((FrameworkElement)FolderFilterButton.Parent).Margin = new Thickness(8, 0, 0, 0);
        // The menu begins where the bar of filters begins, and is as wide as its names ask for.
        FolderFilterPopup.HorizontalOffset = (double)FindResource("SourceMenuShiftX"); FolderFilterPopupSurface.Padding = new Thickness(MenuInset); builtMenu = null;
        var glass = (TextBlock)((Grid)SearchBorder.Child).Children[0];
        double bearing = new FormattedText(glass.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(IconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            glass.FontSize, Brushes.Black, 1).BuildGeometry(new Point()).Bounds.Left;
        Resources["SearchInnerPadding"] = new Thickness(Math.Max(0, start - 1 - bearing), 0, 2, 0);
    }

    /// <summary>The panel's own signs, drawn on one 16 grid with one line weight, in their button's colour.</summary>
    private static FrameworkElement PanelIcon(string kind)
    {
        string outline = kind switch
        {
            "Shackle" => "M5.2,7 V5 A2.8,2.8 0 0 1 10.8,5 V7",
            "LockBody" => "M4.5,7 H11.5 A1.3,1.3 0 0 1 12.8,8.3 V12.7 A1.3,1.3 0 0 1 11.5,14 H4.5 A1.3,1.3 0 0 1 3.2,12.7 V8.3 A1.3,1.3 0 0 1 4.5,7 Z",
            "Window" => "M3.5,2.5 H12.5 A1.5,1.5 0 0 1 14,4 V12 A1.5,1.5 0 0 1 12.5,13.5 H3.5 A1.5,1.5 0 0 1 2,12 V4 A1.5,1.5 0 0 1 3.5,2.5 Z M2,5.5 H14 M5.5,10.7 L8,8.2 L10.5,10.7",
            _ => "M8,2 L14,5.4 L8,8.8 L2,5.4 Z M2,8.4 L8,11.8 L14,8.4 M2,11 L8,14.4 L14,11"
        };
        var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(outline), StrokeThickness = 1.15, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 16, Height = 16, IsHitTestVisible = false, LayoutTransform = new ScaleTransform(1.125, 1.125) };
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return path;
    }

    /// <summary>A window switch that is on shows it by its blue sign alone, without a ground.</summary>
    private readonly Grid dockPlace = new();
    private Border? lockSlot, closeSlot;
    private RotateTransform? shackle;
    private bool lockShown;

    private void BuildPanelLock()
    {
        // Open, the shackle has turned up about its right leg; locking brings it down.
        shackle = new RotateTransform(ShackleOpen, 10.8, 7); var bow = PanelIcon("Shackle"); bow.RenderTransform = shackle; bow.RenderTransformOrigin = new Point();
        DockPinButton.Content = new Grid { Children = { bow, PanelIcon("LockBody") } };
        DockPinButton.Visibility = Visibility.Collapsed; lockSlot!.Opacity = 0;
    }

    private const double ShackleOpen = 26;

    /// <summary>At a screen edge the cross turns into the lock, and back when the shelf leaves it. Staying on top is another matter and keeps its key.</summary>
    internal void ShowPanelLock(bool docked, bool locked)
    {
        if (shackle is null) return;
        bool animate = IsLoaded && IsVisible && MotionPolicy.Allows(MotionDomain.MicroInteraction);
        double angle = locked ? 0 : ShackleOpen;
        if (!animate) { MotionDriver.Current.Cancel(DockPinButton, "shackle"); shackle.Angle = angle; }
        else if (Math.Abs(shackle.Angle - angle) > .01) MotionDriver.Current.Animate(DockPinButton, "shackle", shackle.Angle, angle, MotionTokens.PinTurn, value => shackle.Angle = value);
        if (lockShown == docked) return;
        lockShown = docked;
        Turn(lockSlot!, docked, -40); Turn(closeSlot!, !docked, 40);

        void Turn(Border slot, bool shown, double away)
        {
            var button = (Button)slot.Child; var parts = ((TransformGroup)slot.RenderTransform).Children; var scale = (ScaleTransform)parts[0]; var turn = (RotateTransform)parts[1];
            button.IsHitTestVisible = shown; if (shown) button.Visibility = Visibility.Visible;
            void Place(double at) { slot.Opacity = Math.Clamp(at, 0, 1); scale.ScaleX = scale.ScaleY = .5 + .5 * at; turn.Angle = away * (1 - at); }
            void Rest() { if (!shown && lockShown == (slot == lockSlot)) return; if (!shown) button.Visibility = Visibility.Collapsed; }
            if (!animate) { MotionDriver.Current.Cancel(slot); Place(shown ? 1 : 0); Rest(); return; }
            MotionDriver.Current.Animate(slot, "dock-swap", slot.Opacity, shown ? 1 : 0, shown ? MotionTokens.PanelReveal : MotionTokens.Hover, Place, Rest);
        }
    }

    private static void ShowPanelSwitch(Button button, bool on) =>
        button.SetResourceReference(ForegroundProperty, on ? "AccentBrush" : "TextBrush");

    /// <summary>Glides to the first record. It starts from where the list is, and a chosen record is not brought into view first.</summary>
    internal void ScrollPanelToTop()
    {
        if (HistoryScroll is not { } scroll) return;
        HistoryList.Focus();
        if (!MotionPolicy.Allows(MotionDomain.SharedIndicator) || !HistoryList.GlideToTop()) scroll.ScrollToTop();
    }

    private static IEnumerable<UIElement> PanelParts(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<UIElement>()) { yield return child; foreach (var inner in PanelParts(child)) yield return inner; }
    }

    private static IEnumerable<CachedHistoryRow> PanelRows(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is CachedHistoryRow row) yield return row; else foreach (var inner in PanelRows(child)) yield return inner;
        }
    }

    private void StylePanelFolderButton()
    {
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        bool filtered = Store.Settings.HistoryFolderFilters is { Count: > 0 };
        FolderFilterButton.BorderThickness = new Thickness(0);
        if (!filtered)
        {
            FolderFilterButton.Background = Brushes.Transparent;
            FolderFilterButton.SetResourceReference(ForegroundProperty, "MutedBrush");
        }
    }

    // ---- Header ------------------------------------------------------------------------------

    private void BuildPanelHeader()
    {
        HeaderTitleRow.Visibility = Visibility.Collapsed;
        HeaderPanel.Children.Remove(SearchBorder);
        panelTopRow = new Grid();
        HeaderPanel.Children.Insert(0, panelTopRow);
        panelTopRow.ColumnDefinitions.Add(new ColumnDefinition());
        panelTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Search is a button beside the filters; its box grows out of that button and takes their place.
        panelSearch = new Button { Style = (Style)FindResource("ToolbarButton"), Content = new HeavySign("\uE721"), ToolTip = "搜索 · 也可以直接打字", Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(panelSearch, "搜索"); StylePanelButton(panelSearch); panelSearch.Width = 30; panelSearch.Height = 28;
        panelSearch.Click += (_, _) => { OpenPanelSearch(); SearchBox.Focus(); };
        panelFilters = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        for (int column = 0; column < 2; column++) panelFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TypeFilterRow.Children.Remove(TypeFilterBar); TypeFilterBar.SizeChanged += (_, _) => Dispatcher.BeginInvoke(AlignPanelText, DispatcherPriority.Loaded);
        ((Grid)FolderFilterButton.Content).Children[0].Visibility = Visibility.Collapsed; SearchPlaceholder.Margin = new Thickness(6, 0, 0, 0); // The caret stands clear of the hint.
        Grid.SetColumn(panelSearch, 1); Grid.SetColumnSpan(SearchBorder, 2); SearchBorder.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (UIElement part in new UIElement[] { TypeFilterBar, panelSearch, SearchBorder }) panelFilters.Children.Add(part);
        panelTopRow.Children.Add(panelFilters);

        panelButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(panelButtons, 1); panelTopRow.Children.Add(panelButtons);
        panelClose = CaptionButtonsPanel.Children.OfType<Button>().Last();
        foreach (var button in new[] { panelSettings!, AlwaysOnTopButton, DockPinButton, panelClose })
        {
            if (button.Parent is Panel parent) parent.Children.Remove(button);
            button.Width = 28; button.Height = 28; button.MinWidth = 0; button.Margin = new Thickness(0);
            if (button != DockPinButton && button != panelClose) { panelButtons.Children.Add(button); continue; }
            // Both share one place: at a screen edge the shelf puts itself away, and the lock says whether it may.
            if (button == DockPinButton) panelButtons.Children.Add(dockPlace);
            var slot = new SmoothBorder { Child = button, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new RotateTransform() } } };
            dockPlace.Children.Add(slot); if (button == DockPinButton) lockSlot = slot; else closeSlot = slot;
        }
        BuildPanelLock();
        panelClose.Style = (Style)FindResource("PanelCloseButton"); // Plain text content would take the app's text colour, not the button's.
        panelClose.Content = new HeavySign("\uE8BB"); panelSettings!.Content = new HeavySign("\uE713"); // As heavy as the lock and the layers beside them.
        WatchTips();
        // The window stops shrinking while the settings button still stands clear of the search, however many buttons show.
        void Fit(object sender, SizeChangedEventArgs e) => MinWidth = Math.Max(340, Math.Ceiling(panelFilters!.ActualWidth + panelButtons!.ActualWidth + HeaderPanel.Margin.Left + HeaderPanel.Margin.Right + 2 + 16));
        panelFilters.SizeChanged += Fit; panelButtons.SizeChanged += Fit;
        panelSettings!.FontSize = AlwaysOnTopButton.FontSize = DockPinButton.FontSize = 16; panelClose.FontSize = 12; // The window's own buttons lead.
        foreach (UIElement part in new UIElement[] { panelFilters, panelButtons, TypeFilterRow }) WindowChrome.SetIsHitTestVisibleInChrome(part, true);

        var searchGrid = (Grid)SearchBorder.Child;
        searchGrid.ColumnDefinitions[2].Width = new GridLength(0);
        ((TextBlock)searchGrid.Children[0]).FontSize = 14;
        searchGrid.Children.OfType<Button>().Single().ToolTip = "清除并收起搜索 · Esc";
        ApplyPanelSearch(0);

        foreach (var filter in TypeFilterButtons()) { filter.Padding = new Thickness(4, 0, 4, 2); /* Chinese letters lie low in their line; so their middle is that of the plate and of the signs beside them. */ filter.SetResourceReference(FontWeightProperty, "PanelLeadWeight"); filter.ContentTemplate = FilterLabel.Template; }
        FolderFilterButtonText.FontWeight = FontWeights.Normal;
        FolderFilterButton.Height = 28; FolderFilterButton.MaxWidth = 150; FolderFilterButton.Padding = new Thickness(6, 0, 6, 0);
        GlassSegment.SetCorners(FolderFilterButton, new CornerRadius(6));
        var source = (FrameworkElement)FolderFilterButton.Parent; Grid.SetColumn(source, 0);
        HeaderPanel.MouseLeftButtonDown += DragPanel;

        // Typing over the list searches too.
        PreviewTextInput += (_, e) =>
        {
            if (panelSearchOpen || SettingsOverlay.Visibility == Visibility.Visible || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase
                || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
            OpenPanelSearch(); SearchBox.Focus(); SearchBox.Text = e.Text; SearchBox.CaretIndex = SearchBox.Text.Length; e.Handled = true;
        };
        SearchBox.LostKeyboardFocus += (_, _) => { if (SearchBox.Text.Length == 0) ShowPanelSearch(false); };
        SearchBox.TextChanged += (_, _) => { if (SearchBox.Text.Length == 0 && !SearchBox.IsKeyboardFocused) ShowPanelSearch(false); };

        // The list lies under the header, so records pass behind its glass.
        Grid.SetRow(HistoryHost, 0); Grid.SetRowSpan(HistoryHost, 2);
    }

    private void ShowPanelSearch(bool open)
    {
        if (panelFilters is null || panelSearchOpen == open) return;
        panelSearchOpen = open;
        if (open) SearchPlaceholder.Text = HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter) switch
        { HistoryTypeFilter.Text => "在文本中搜索", HistoryTypeFilter.File => "在文件中搜索", HistoryTypeFilter.Image => "在图片中搜索", HistoryTypeFilter.Favorite => "在收藏中搜索", _ => "搜索" };
        if (!IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.SharedIndicator)) { MotionDriver.Current.Cancel(SearchBorder); ApplyPanelSearch(open ? 1 : 0); return; }
        MotionDriver.Current.Animate(SearchBorder, "panel-search", panelSearchShown, open ? 1 : 0, MotionTokens.Selection, ApplyPanelSearch, () => ApplyPanelSearch(panelSearchOpen ? 1 : 0));
    }

    /// <summary>0: only the button. 1: the box reaches from the button's right edge to the left end of the filters.</summary>
    private void ApplyPanelSearch(double shown)
    {
        panelSearchShown = shown = Math.Clamp(shown, 0, 1);
        double full = TypeFilterBar.ActualWidth + 38;
        SearchBorder.Width = 30 + Math.Max(0, full - 30) * shown;
        SearchBorder.Opacity = Math.Min(1, shown * 5); TypeFilterBar.Opacity = 1 - shown;
        // Hidden while it opens, the box could not take the keyboard, so it is there from the first frame.
        SearchBorder.Visibility = shown > 0 || panelSearchOpen ? Visibility.Visible : Visibility.Collapsed;
        TypeFilterBar.Visibility = shown < 1 ? Visibility.Visible : Visibility.Hidden;
        panelSearch!.Visibility = shown < .2 ? Visibility.Visible : Visibility.Hidden;
    }

    internal void OpenPanelSearch() { if (panelFilters is null || panelSearchOpen) return; ShowPanelSearch(true); SearchBorder.Visibility = Visibility.Visible; SearchBorder.UpdateLayout(); }

    /// <summary>Clears and puts away the search; false when it was not open.</summary>
    private bool ClosePanelSearch()
    {
        if (!panelSearchOpen) return false;
        SearchBox.Clear(); ShowPanelSearch(false); RestoreHistoryFocus();
        return true;
    }

    // ---- Scrolling ------------------------------------------------------------------------------

    private void AttachPanelDay()
    {
        if (panelDayScroll is not null || HistoryScroll is not { } scroll) return;
        panelDayScroll = scroll;
        scroll.ScrollChanged += (_, _) => UpdatePanelScroll();
        UpdatePanelScroll();
    }

    private void UpdatePanelScroll()
    {
        double offset = HistoryScroll?.VerticalOffset ?? 0;
        panelGlass?.SetOffset(offset); LaySheet();
        PanelMotion.Present(panelTop, offset > PanelRowHeight, rises: true);
        // The list may keep a container it has retired just above the first record. Usually that is outside the viewport,
        // but here records show through the header, so nothing is ever drawn or clicked above the first record's place.
        if (panelRows is null || !panelRows.IsDescendantOf(HistoryList)) panelRows = HistoryScroll is { } scroll ? Descendant<VirtualizingStackPanel>(scroll) : null;
        if (panelRows is not null && panelClipOffset != Math.Min(offset, ListTopInset))
        {
            panelClipOffset = Math.Min(offset, ListTopInset);
            var clip = new RectangleGeometry(new Rect(-10000, -panelClipOffset, 20000, 20000)); clip.Freeze(); panelRows.Clip = clip;
        }
    }

    // ---- Source, count and actions -------------------------------------------------------------

    private Button? panelPreview;

    /// <summary>
    /// A key pressed with the mouse leaves the keyboard where it was. With the focus on it, the next press of the space key would
    /// press it again, copying once more where a preview was meant.
    /// </summary>
    private static void KeepFocusInList(Button key) => key.PreviewGotKeyboardFocus += (_, e) => { if (RowActionStrip.Pressing()) e.Handled = true; };

    private void BuildPanelRecordBar()
    {
        // Only while there is something to update to; it leads to the page of the settings where that is done.
        panelUpdate = new Button { Name = "PanelUpdateButton", Style = (Style)FindResource("FolderMenuRow"), Visibility = Visibility.Collapsed, MinHeight = 28, Height = 28, Width = 28, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0), HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, ContentTemplate = null };
        AutomationProperties.SetLiveSetting(panelUpdate, AutomationLiveSetting.Polite);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(panelUpdate, true);
        Grid.SetColumn(panelUpdate, 1); TypeFilterRow.Children.Add(panelUpdate); BuildUpdateKey();
        // The press response owns each button's own transform, so the motion moves a slot around it.
        static FrameworkElement Slot(Button button) { KeepFocusInList(button); return new SmoothBorder { Child = button }; }
        panelFavorite = new Button { Style = (Style)FindResource("ToolbarButton"), Content = "\uE734", Margin = new Thickness(0) };
        StylePanelButton(panelFavorite); panelFavorite.Click += (_, _) => ToggleFavoriteItems(Selected().Select(item => item.Id));
        // The same keys in the same order as a record's own.
        panelPreview = new Button { Style = (Style)FindResource("ToolbarButton"), Content = "\uE890", Margin = new Thickness(0) };
        StylePanelButton(panelPreview); panelPreview.Click += (_, _) => TogglePreview(); // As the space key does.
        panelActions = new[] { panelFavorite, PinButton, panelPreview, CopyButton, DeleteButton }.Select(Slot).ToArray();
        var top = new Button { Style = (Style)FindResource("ToolbarButton"), Content = "\uE898", ToolTip = "回到顶部", Margin = new Thickness(0) };
        AutomationProperties.SetName(top, "回到顶部"); StylePanelButton(top); top.Click += (_, _) => ScrollPanelToTop(); panelTop = [Slot(top)];
        // Three ranks by size: the window's signs 16, these for the whole selection 14, a record's own 12. These stay quiet until the pointer is on them.
        foreach (var button in new[] { top, panelFavorite, PinButton, panelPreview, CopyButton, DeleteButton })
        {
            button.FontSize = 14 * RowActionStrip.Evenness(button.Content as string); bool takes = button == DeleteButton;
            button.SetResourceReference(ForegroundProperty, takes ? "PanelCloseBrush" : "MutedBrush");
            if (!takes) { button.MouseEnter += (_, _) => button.SetResourceReference(ForegroundProperty, "TextBrush"); button.MouseLeave += (_, _) => button.SetResourceReference(ForegroundProperty, "MutedBrush"); }
            if (button.Content is not string glyph) continue;
            var sign = new TextBlock { Text = glyph }; button.Content = sign;
            sign.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = button });
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var slot in panelTop.Concat(panelActions)) actions.Children.Add(slot);
        Grid.SetColumn(actions, 2); TypeFilterRow.Children.Add(actions);
        // They come out from behind the right edge and from below; to the left nothing cuts them off.
        var opening = new RectangleGeometry(); actions.Clip = opening; actions.SizeChanged += (_, _) => opening.Rect = new Rect(-1000, 0, 1000 + actions.ActualWidth, actions.ActualHeight);
        panelGlass = new GlassHeader(HistoryList, HistoryBorder);
        HistoryHost.Children.Add(panelGlass);
        // Messages float in from below, on the panel's own surface.
        Toast.SetResourceReference(Border.BackgroundProperty, "SettingsCardBrush"); Toast.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        ToastText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        BuildPanelToast();
    }

    /// <summary>Without a title bar, any empty part of the header moves the window.</summary>
    private void DragPanel(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || e.LeftButton != MouseButtonState.Pressed || WindowState != WindowState.Normal) return;
        e.Handled = true;
        DragMove();
    }

    private void UpdatePanelRecordBar(int selected)
    {
        if (panelFavorite is null) return;
        string favorite = (selected > 0 && HistoryList.SelectedItems.Cast<ClipItem>().All(item => item.IsFavorite) ? "取消收藏" : "收藏") + $"选中的 {selected} 条记录";
        panelFavorite.IsEnabled = selected > 0; panelFavorite.ToolTip = favorite; AutomationProperties.SetName(panelFavorite, favorite);
        string look = $"预览选中的 {selected} 条记录"; panelPreview!.IsEnabled = selected > 0; panelPreview.ToolTip = look + " · " + KeyMap.Shown(Store.Settings, "Preview"); AutomationProperties.SetName(panelPreview, look);
        // One record shows its own actions; these are for several at once.
        PanelMotion.Present(panelActions, selected > 1 || !Tuning.KeysWhenSeveral);
        ToastSelection(selected);
    }
}
