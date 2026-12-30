using System.Windows.Media.Effects;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ClipShelf;

public static class ThemeManager
{
    private static readonly BitmapSource?[] icons = new BitmapSource?[4];
    public static bool IsDark { get; private set; }
    /// <summary>
    /// The main window shows the system backdrop (see <see cref="WindowBackdrop"/>): its window,
    /// card and control surfaces become translucent glass. Other windows keep opaque surfaces.
    /// </summary>
    internal static bool Translucent { get; set; }
    private static bool initialized;
    private static bool animate;
    // Every write to the application dictionary walks all live element trees. A theme or
    // style choice replaces dozens of entries, so Apply publishes them as one change; an
    // Apply that alters nothing (most settings toggles) never opens a batch.
    private static bool applying, batching;
    internal static void Publish(string name, object value)
    {
        var resources = Application.Current.Resources;
        if (applying && !batching) { resources.BeginInit(); batching = true; }
        resources[name] = value;
    }
    public static void Apply(AppSettings settings)
    {
        applying = true;
        try { ApplyCore(settings); }
        finally
        {
            applying = false;
            if (batching) { batching = false; Application.Current.Resources.EndInit(); }
        }
    }
    private static void ApplyCore(AppSettings settings)
    {
        settings.AppIcon = 2;
        using var reg = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        string theme = RuntimeFeatureSwitches.ThemeOverride ?? settings.Theme;
        bool nextDark = theme == "Dark" || (theme == "System" && reg?.GetValue("AppsUseLightTheme") is int value && value == 0);
        animate = initialized && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        IsDark = nextDark;
        var colors = new Dictionary<string, (string light, string dark)> {
            ["ScrollThumbBrush"]=("#C4C7CC","#626872"),["ScrollThumbHoverBrush"]=("#858B94","#959DA9"),["ScrollThumbDragBrush"]=("#555D68","#CBD1D9"),
            ["BackgroundBrush"]=("#F6F7F9","#131519"),["SurfaceBrush"]=("#FFFFFF","#202329"),["SearchBrush"]=("#FFFFFF","#1B1D21"),["SettingsBrush"]=("#FFFFFF","#1E2127"),
            ["TextBrush"]=("#242830","#EEF0F5"),["MutedBrush"]=("#737985","#A4ABB7"),["BorderBrush"]=("#D6D9E0","#383D47"),["ActionBrush"]=("#E9EBEF","#404552"),["HoverBrush"]=("#DCE2EA","#515A69"),["AccentBrush"]=("#2870DB","#82B9FF"),
            ["MenuSurfaceBrush"]=("#FAFAFA","#282828"),["MenuBorderBrush"]=("#D6D9E0","#383D47"),["MenuHoverBrush"]=("#EDEDED","#383838"),["MenuDividerBrush"]=("#D6D9E0","#383D47"),
            ["SettingsCanvasBrush"]=("#F3F3F3","#202020"),["SettingsCardBrush"]=("#FFFFFF","#2B2B2B"),["SettingsStrokeBrush"]=("#D6D9E0","#383D47"),["SettingsControlBrush"]=("#FFFFFF","#353535"),["SettingsHoverBrush"]=("#F4F4F4","#404040"),["SettingsSecondaryBrush"]=("#606060","#BFBFBF"),["ToggleOffBrush"]=("#EFEFEF","#303030"),["ToggleKnobBrush"]=("#606060","#D5D5D5"),["OnAccentBrush"]=("#FFFFFF","#18283A"),
            ["TextTileBrush"]=("#E6F2FA","#1F3842"),["TextTileForeground"]=("#1A526B","#7AD6E6"),["FileTileBrush"]=("#E8F5EB","#213D2E"),["FileTileForeground"]=("#1F6133","#73DBAB"),["ImageTileBrush"]=("#FAF0E0","#423324"),["ImageTileForeground"]=("#8F4D0A","#F5C26B"),
            ["BrandTextBrush"]=("#242830","#EEF0F5"),["SectionTitleBrush"]=("#242830","#EEF0F5"),
            ["ScrimBrush"]=("#40000000","#40000000"),
            ["ToastBrush"]=("#242830","#EEF0F5"),["ToastTextBrush"]=("#FFFFFF","#202329"),["ToastBorderBrush"]=("#00FFFFFF","#00FFFFFF"),
            ["SearchFocusBorderBrush"]=("#D6D9E0","#383D47"),["FilterBarBrush"]=("#E9EBEF","#404552"),["FilterSelectionBrush"]=("#FFFFFF","#1B1D21"),["FilterSelectionBorderBrush"]=("#D6D9E0","#383D47"),["FilterSelectedTextBrush"]=("#2870DB","#82B9FF"),
            ["RowHoverBrush"]=("#00FFFFFF","#00FFFFFF"),["RowSelectedBrush"]=("#E8EFF7","#283544"),
            ["SelectionBadgeBrush"]=("#E8EFF7","#283544"),["SelectionBadgeTextBrush"]=("#242830","#EEF0F5"),["EmptyIconBrush"]=("#737985","#A4ABB7"),["EmptyIconTileBrush"]=("#00FFFFFF","#00FFFFFF"),
            ["PreviewCardBorderBrush"]=("#00FFFFFF","#00FFFFFF"),
            ["GlassShadowBrush"]=("#00000000","#00000000"),["GlassHighlightBrush"]=("#00FFFFFF","#00FFFFFF"),
            ["RowCardBrush"]=("#00FFFFFF","#00FFFFFF"),["RowCardBorderBrush"]=("#00FFFFFF","#00FFFFFF")
        };
        foreach (var pair in FluentPalette) colors[pair.Key] = pair.Value;
        if (RuntimeFeatureSwitches.PanelLayout)
        {
            // What only accompanies steps back: quieter words, and a scroll bar that waits for the pointer.
            colors["MutedBrush"] = ("#6B6B6B", "#A6A6A6"); colors["ScrollThumbBrush"] = ("#CDD3DC", "#4E4E4E");
            colors["TextTileBrush"] = ("#DCEBFF", "#1F3347"); colors["TextTileForeground"] = ("#006BDE", "#7CC4FA"); colors["FileTileBrush"] = ("#DDF5E3", "#1E3A28"); colors["FileTileForeground"] = ("#10931C", "#6CCB5F"); colors["ImageTileBrush"] = ("#FFEFD0", "#3F301E"); colors["ImageTileForeground"] = ("#C77700", "#FCE100");
            // All that floats, box, menu or tip, is one material: a step lighter than the page in the dark, under a line one sees through.
            colors["MenuSurfaceBrush"] = colors["InkBrush"]; colors["MenuBorderBrush"] = colors["MenuDividerBrush"] = colors["InkLineBrush"]; colors["MenuHoverBrush"] = ("#12000000", "#1AFFFFFF");
            // Plain greys and deep colours make a light window look dull: its greys are light with a breath of blue, its blue is a clear one.
            colors["BackgroundBrush"] = ("#F3F5F9", "#202020"); colors["AccentBrush"] = colors["FilterSelectedTextBrush"] = colors["SearchFocusBorderBrush"] = colors["SelectionBadgeTextBrush"] = ("#006BDE", "#60CDFF");
        }
        colors["SearchSurfaceBrush"] = colors["SearchBrush"];
        // Keep cards and capsules crisp solid Windows 11 Settings surfaces over Mica — never muddy translucent glass.
        bool decorated = !SystemParameters.HighContrast;
        foreach (var pair in colors) Set(pair.Key, IsDark ? pair.Value.dark : pair.Value.light);
        // Selection colour is a stable Windows 11 Fluent 2 design token.
        // In the panel all that is chosen is this blue, as in the file manager; a record under the pointer is a paler one (PanelRowHoverBrush).
        Set("SelectedBrush", RuntimeFeatureSwitches.PanelLayout ? IsDark ? "#1B456F" : "#CCE8FF" : IsDark ? "#263B52" : "#E5F1FB");
        ApplyGeometry();
        ApplyFluentBrushes(decorated);
        // On: the full blue of a chosen record's number. Its pale ground made a switch look disabled.
        var all = Application.Current.Resources;
        SetResource("ToggleOnBrush", all["AccentBrush"]); SetResource("ToggleOnKnobBrush", all["OnAccentBrush"]);
        SetResource("ToggleKnobLineBrush", Brushes.Transparent); SetResource("ToggleKnobLine", 0d);
        initialized = true;
    }
    // Windows 11 Settings (WinUI 3 / Fluent Design 2) clean solid palette over native Mica:
    // #F3F3F3 / #202020 canvas, crisp opaque #FFFFFF / #2B2B2B cards and capsules, 1px hairlines,
    // and native Windows accent blue (#005FB8 Light / #60CDFF Dark). Zero translucent glass or sheen.
    private static readonly Dictionary<string, (string light, string dark)> FluentPalette = new() {
        ["ScrollThumbBrush"]=("#B8B8B8","#636363"),["ScrollThumbHoverBrush"]=("#8A8A8A","#949494"),["ScrollThumbDragBrush"]=("#606060","#C2C2C2"),
        ["BackgroundBrush"]=("#F3F3F3","#202020"),["SurfaceBrush"]=("#FFFFFF","#2B2B2B"),["SearchBrush"]=("#FFFFFF","#2C2C2C"),["SettingsBrush"]=("#F9F9F9","#282828"),
        ["TextBrush"]=("#1A1A1A","#FFFFFF"),["MutedBrush"]=("#5D5D5D","#B3B3B3"),["BorderBrush"]=("#E5E5E5","#363636"),["ActionBrush"]=("#EDEDED","#383838"),["HoverBrush"]=("#F0F0F0","#363636"),["AccentBrush"]=("#005FB8","#60CDFF"),
        ["MenuSurfaceBrush"]=("#FCFCFC","#2C2C2C"),["MenuBorderBrush"]=("#E5E5E5","#363636"),["MenuHoverBrush"]=("#F0F0F0","#383838"),["MenuDividerBrush"]=("#E5E5E5","#363636"),
        ["SettingsCanvasBrush"]=("#F3F3F3","#202020"),["SettingsCardBrush"]=("#FFFFFF","#2B2B2B"),["SettingsStrokeBrush"]=("#E5E5E5","#363636"),["SettingsControlBrush"]=("#FFFFFF","#363636"),["SettingsHoverBrush"]=("#F6F6F6","#404040"),["SettingsSecondaryBrush"]=("#5D5D5D","#B3B3B3"),["ToggleOffBrush"]=("#F3F3F3","#2C2C2C"),["ToggleKnobBrush"]=("#5D5D5D","#D0D0D0"),["OnAccentBrush"]=("#FFFFFF","#000000"),
        ["TextTileBrush"]=("#EDF5FC","#1F3347"),["TextTileForeground"]=("#005FB8","#7CC4FA"),["FileTileBrush"]=("#ECF7EE","#1E3A28"),["FileTileForeground"]=("#107C10","#6CCB5F"),["ImageTileBrush"]=("#FDF4E7","#3F301E"),["ImageTileForeground"]=("#9D5D00","#FCE100"),
        ["BrandTextBrush"]=("#1A1A1A","#FFFFFF"),["SectionTitleBrush"]=("#1A1A1A","#FFFFFF"),
        ["ScrimBrush"]=("#33000000","#66000000"),
        ["InkBrush"]=("#FFFFFF","#3A3A3A"),["InkLineBrush"]=("#1A16305A","#1FFFFFFF"),
        ["ToastBrush"]=("#202020","#F3F3F3"),["ToastTextBrush"]=("#FFFFFF","#1A1A1A"),["ToastBorderBrush"]=("#1FFFFFFF","#1F000000"),
        ["SearchFocusBorderBrush"]=("#005FB8","#60CDFF"),["SearchRimBrush"]=("#DFDFDF","#3A3A3A"),
        ["FilterBarBrush"]=("#E8E8E8","#2A2A2A"),["FilterSelectionBrush"]=("#FFFFFF","#3C3C3C"),["FilterSelectionBorderBrush"]=("#DEDEDE","#4A4A4A"),["FilterSelectedTextBrush"]=("#005FB8","#60CDFF"),
        ["RowHoverBrush"]=("#FAFAFA","#323232"),["RowSelectedBrush"]=("#EBF3FC","#24374D"),["RowSelectedBorderBrush"]=("#45005FB8","#5860CDFF"),
        ["SelectionBadgeBrush"]=("#E5F1FB","#24374D"),["SelectionBadgeTextBrush"]=("#005FB8","#99D6FF"),["EmptyIconBrush"]=("#6E6E6E","#9E9E9E"),["EmptyIconTileBrush"]=("#0D000000","#14FFFFFF"),
        ["PreviewCardBorderBrush"]=("#E5E5E5","#363636"),
        ["GlassShadowBrush"]=("#00000000","#00000000"),["GlassHighlightBrush"]=("#00FFFFFF","#00FFFFFF"),
        ["RowCardBrush"]=("#FFFFFF","#2B2B2B"),["RowCardBorderBrush"]=("#E5E5E5","#353535"),
        ["PanelCloseBrush"]=("#D8231A","#FF7B6E"),["PanelDangerBrush"]=("#D8231A","#D8231A"),["PanelStarBrush"]=("#FFB400","#FFC83D"),["PanelDoneBrush"]=("#10931C","#6CCB5F"),["PanelWashBrush"]=("#16000000","#1AFFFFFF"),["PanelRowSelectedBrush"]=("#CCE8FF","#2A4866"),["PanelRowHoverBrush"]=("#E5F3FF","#303A45"),["PanelControlBrush"]=("#E6EAF0","#3C3C3C"),["PanelTrackBrush"]=("#E6EAF0","#363636"),["PanelThumbBrush"]=("#FFFFFF","#4C4C4C"),["PanelThumbLineBrush"]=("#CDD3DC","#5E5E5E")
    };
    // Static, frozen brushes only: zero runtime allocations on settings toggles or scroll.
    private static readonly Dictionary<string, Brush> fluentBrushes = new();
    private static Brush Shared(string name, Func<Brush> create)
    {
        string key = (IsDark ? "dark:" : "light:") + name;
        if (!fluentBrushes.TryGetValue(key, out var brush)) fluentBrushes[key] = brush = create();
        return brush;
    }
    private static void ApplyFluentBrushes(bool decorated)
    {
        var resources = Application.Current.Resources;
        Brush clear = Brushes.Transparent;
        object Alias(string key) => resources[key] ?? clear;
        // Solid, crisp Win11 capsule surfaces and hairlines — frozen brushes so theme transitions never leave unfrozen aliases.
        SetResource("GlassRimBrush", Shared("capsule-rim", () => Frozen(Parse(IsDark ? "#3A3A3A" : "#DFDFDF"))));
        SetResource("GlassWellRimBrush", Shared("well-rim", () => Frozen(Parse(IsDark ? "#363636" : "#E5E5E5"))));
        SetResource("GlassBodyBrush", Shared("capsule-body", () => Frozen(Parse(IsDark ? "#2B2B2B" : "#FFFFFF"))));
        SetResource("FilterPillBrush", Alias("FilterSelectionBrush"));
        SetResource("FilterPillRimBrush", decorated ? Alias("FilterSelectionBorderBrush") : clear);
        SetResource("FilterButtonBorderBrush", clear);
        SetResource("FilterSelectedLabelBrush", Alias("FilterSelectedTextBrush"));
        SetResource("FilterHoverBrush", Shared("filter-hover", () => Frozen(Parse(IsDark ? "#12FFFFFF" : "#0A000000"))));
        // Native Windows 11 Mica shows cleanly through Transparent; opaque fallback uses solid #F3F3F3 / #202020.
        SetResource("GlassWindowBrush", Translucent ? clear : Alias("BackgroundBrush"));
        // Record actions: clean Windows 11 subtle icon glyphs, brightening on hover/selection.
        SetResource("RowActionBrush", clear);
        SetResource("RowActionForeground", Alias("MutedBrush"));
        SetResource("RowPinnedForeground", RuntimeFeatureSwitches.PanelLayout ? Alias("AccentBrush") : Shared("pinned", () => Frozen(Parse(IsDark ? "#60CDFF" : "#005FB8"))));
        SetResource("RowActionRestOpacity", 0.55d);
        // Keyboard focus without selection shows a neutral marker, not accent blue.
        SetResource("RowFocusMarkerBrush", Alias("MutedBrush"));
    }
    /// <summary>What floats in the panel layout has one wide, faint shadow straight below it, and enough room that nothing cuts it off.</summary>
    private static void ApplyFloating()
    {
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        // One light above, three layers: each lies lower, is softer and wider than the one before. Not black: grey haze on white looks like dirt.
        double deep = IsDark ? 2.6 : 1; Effect Layer(double down, double blur, double strength) { var one = new DropShadowEffect { BlurRadius = blur, ShadowDepth = down, Direction = 270, Opacity = strength * deep, Color = Parse(IsDark ? "#000000" : "#16305A") }; one.Freeze(); return one; }
        SetResource("TipShadow", Layer(2, 8, .14)); SetResource("MenuShadow", Layer(6, 22, .18)); // One layer for what stands in a window of its own, in the same light and colour.
        SetResource("ToastNearShadow", Layer(1, 2, .10)); SetResource("ToastShadow", Layer(4, 10, .08)); SetResource("ToastFarShadow", Layer(8, 24, .12));
        SetResource("TipRoom", new Thickness(12)); SetResource("MenuRoom", new Thickness(20, 16, 20, 28)); SetResource("MenuShiftX", -12d); SetResource("MenuShiftY", -8d); SetResource("SourceMenuOuterRoom", new Thickness(0)); SetResource("SourceMenuRoom", new Thickness(20, 16, 20, 28)); // A pop-up is placed without its outermost margin, so the room for the shadow lies one level in.
        SetResource("SourceMenuShiftX", -20d); SetResource("SourceMenuShiftY", -12d);
        // Switches are plain filled shapes: grey or blue ground, white knob, no outline.
        SetResource("ToggleRim", new Thickness(0)); SetResource("ToggleKnobMargin", new Thickness(2, 0, 2, 0)); SetResource("ToggleKnobSize", 16d);
        SetResource("ToggleOffBrush", Frozen(Parse(IsDark ? "#4A4A4A" : "#DADDE2"))); SetResource("ToggleKnobBrush", Brushes.White);
    }
    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);
    private static Brush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    // Unified corner system across main window, settings, and preview:
    // 8 DIP controls & overlays, 12 DIP cards, 18 DIP capsules, 0 DIP full-bleed window sheets.
    private static void ApplyGeometry()
    {
        ApplyFloating();
        SetResource("ControlCorners", new CornerRadius(8)); SetResource("ToggleCorners", new CornerRadius(10)); SetResource("ToggleKnobRadius", 8d);
        SetResource("OverlayCorners", new CornerRadius(8));
        SetResource("CardCorners", new CornerRadius(12));
        SetResource("SearchCorners", new CornerRadius(18));
        SetResource("ToastCorners", new CornerRadius(18));
        SetResource("PreviewCardCorners", new CornerRadius(12));
        SetResource("RowCorners", new CornerRadius(12));
        SetResource("ListCorners", new CornerRadius(0));
        SetResource("SheetCorners", new CornerRadius(0));
        SetResource("FilterCorners", new CornerRadius(18));
        SetResource("FilterSelectionCorners", new CornerRadius(15));
        SetResource("ToolbarButtonCorners", new CornerRadius(18));
        SetResource("FilterSelectionInset", new Thickness(3));
        SetResource("FilterBarBorderThickness", new Thickness(1));
        SetResource("ToolbarButtonBorderThickness", new Thickness(1));
        SetResource("ToolbarButtonMargin", new Thickness(0));
        // Rounded record cards with crisp vertical separation and 12 DIP scrollbar gutter.
        SetResource("RowCardCorners", new CornerRadius(12));
        SetResource("RowCardBorderThickness", new Thickness(1));
        SetResource("RowActionWidth", 32d);
        SetResource("RowActionFontSize", 14d);
        SetResource("CaptionButtonCorners", new CornerRadius(0));
        SetResource("ToastBorderThickness", new Thickness(1));
        SetResource("PreviewCardBorderThickness", new Thickness(1));
        ApplyLayoutProfile(RuntimeFeatureSwitches.LayoutProfile);
    }
    private static void ApplyLayoutProfile(LayoutProfile profile)
    {
        switch (profile)
        {
            case LayoutProfile.Grid4px:
                // 4px spatial grid experimental profile: aligned 8px/12px/16px rhythm, integer font scale, & 800px settings max-width.
                SetResource("PageHeaderMargin", new Thickness(16, 4, 16, 0));
                SetResource("SearchRowMargin", new Thickness(0, 8, 0, 0));
                SetResource("SearchInnerPadding", new Thickness(12, 0, 8, 0));
                SetResource("FilterRowMargin", new Thickness(0, 8, 0, 0));
                SetResource("HistoryHostMargin", new Thickness(16, 8, 4, 8));
                SetResource("RowSurfaceMargin", new Thickness(0, 4, 12, 4));
                SetResource("RowCardMargin", new Thickness(0, 4, 12, 4));
                SetResource("RowContentMargin", new Thickness(12, 0, 12, 0));
                SetResource("RowActionMargin", new Thickness(0, 0, 4, 0));
                SetResource("RowTileColumnWidth", new GridLength(56));
                SetResource("HistoryRowHeight", 72d);
                SetResource("HistoryRowTitleFontSize", 14d);
                SetResource("HistoryRowMetaFontSize", 12d);
                SetResource("SearchInputFontSize", 14d);
                SetResource("FilterButtonFontSize", 13d);
                SetResource("BrandTitleFontSize", 15d);
                SetResource("HeaderVersionFontSize", 12d);
                SetResource("EmptyIconPadding", new Thickness(16));
                SetResource("ToolTipPadding", new Thickness(12, 8, 12, 8));
                SetResource("SoftButtonPadding", new Thickness(12, 8, 12, 8));
                SetResource("InputPadding", new Thickness(8, 6, 8, 6));
                SetResource("ComboMinHeight", 32d);
                SetResource("MenuItemMinHeight", 32d);
                SetResource("MenuItemPadding", new Thickness(12, 6, 12, 6));
                SetResource("MenuSeparatorMargin", new Thickness(8, 4, 8, 4));
                SetResource("ToastMargin", new Thickness(16));
                SetResource("ToastPadding", new Thickness(16, 8, 16, 8));
                SetResource("EmptyDetailMargin", new Thickness(0, 8, 0, 0));
                SetResource("SettingsContentMaxWidth", 800d);
                SetResource("SettingsHeaderMargin", new Thickness(16, 12, 16, 12));
                SetResource("SettingsBodyMargin", new Thickness(16, 4, 16, 24));
                SetResource("SettingsSectionMargin", new Thickness(0, 20, 0, 0));
                SetResource("SettingsCardPadding", new Thickness(16, 12, 16, 12));
                SetResource("SettingsCardMargin", new Thickness(0, 0, 0, 8));
                SetResource("SettingsRowMargin", new Thickness(0, 4, 0, 4));
                SetResource("SettingsLabelFontSize", 14d);
                SetResource("SettingsControlColumnWidth", 184d);
                break;
            case LayoutProfile.Compact4px:
                // 4px compact density experimental profile for power users.
                SetResource("PageHeaderMargin", new Thickness(16, 4, 16, 0));
                SetResource("SearchRowMargin", new Thickness(0, 8, 0, 0));
                SetResource("SearchInnerPadding", new Thickness(12, 0, 8, 0));
                SetResource("FilterRowMargin", new Thickness(0, 8, 0, 0));
                SetResource("HistoryHostMargin", new Thickness(16, 8, 4, 8));
                SetResource("RowSurfaceMargin", new Thickness(0, 2, 12, 2));
                SetResource("RowCardMargin", new Thickness(0, 2, 12, 2));
                SetResource("RowContentMargin", new Thickness(12, 0, 12, 0));
                SetResource("RowActionMargin", new Thickness(0, 0, 4, 0));
                SetResource("RowTileColumnWidth", new GridLength(52));
                SetResource("HistoryRowHeight", 60d);
                SetResource("HistoryRowTitleFontSize", 13d);
                SetResource("HistoryRowMetaFontSize", 11d);
                SetResource("SearchInputFontSize", 13d);
                SetResource("FilterButtonFontSize", 12d);
                SetResource("BrandTitleFontSize", 14d);
                SetResource("HeaderVersionFontSize", 11d);
                SetResource("EmptyIconPadding", new Thickness(12));
                SetResource("ToolTipPadding", new Thickness(8, 6, 8, 6));
                SetResource("SoftButtonPadding", new Thickness(12, 6, 12, 6));
                SetResource("InputPadding", new Thickness(8, 4, 8, 4));
                SetResource("ComboMinHeight", 28d);
                SetResource("MenuItemMinHeight", 28d);
                SetResource("MenuItemPadding", new Thickness(8, 4, 8, 4));
                SetResource("MenuSeparatorMargin", new Thickness(8, 4, 8, 4));
                SetResource("ToastMargin", new Thickness(16));
                SetResource("ToastPadding", new Thickness(12, 8, 12, 8));
                SetResource("EmptyDetailMargin", new Thickness(0, 8, 0, 0));
                SetResource("SettingsContentMaxWidth", 720d);
                SetResource("SettingsHeaderMargin", new Thickness(16, 8, 16, 8));
                SetResource("SettingsBodyMargin", new Thickness(16, 4, 16, 16));
                SetResource("SettingsSectionMargin", new Thickness(0, 16, 0, 0));
                SetResource("SettingsCardPadding", new Thickness(12, 8, 12, 8));
                SetResource("SettingsCardMargin", new Thickness(0, 0, 0, 4));
                SetResource("SettingsRowMargin", new Thickness(0, 2, 0, 2));
                SetResource("SettingsLabelFontSize", 13d);
                SetResource("SettingsControlColumnWidth", 168d);
                break;
            default:
                // Exact shipped geometry (zero regression baseline).
                SetResource("PageHeaderMargin", new Thickness(16, 4, 16, 0));
                SetResource("SearchRowMargin", new Thickness(0, 8, 0, 0));
                SetResource("SearchInnerPadding", new Thickness(14, 0, 10, 0));
                SetResource("FilterRowMargin", new Thickness(0, 10, 0, 0));
                SetResource("HistoryHostMargin", new Thickness(16, 10, 4, 8));
                SetResource("RowSurfaceMargin", new Thickness(0, 3, 12, 3));
                SetResource("RowCardMargin", new Thickness(0, 3, 12, 3));
                SetResource("RowContentMargin", new Thickness(12, 0, 14, 0));
                SetResource("RowActionMargin", new Thickness(0, 0, 2, 0));
                SetResource("RowTileColumnWidth", new GridLength(54));
                SetResource("HistoryRowHeight", 74d);
                SetResource("HistoryRowTitleFontSize", 14d);
                SetResource("HistoryRowMetaFontSize", 11.5d);
                SetResource("SearchInputFontSize", 13.5d);
                SetResource("FilterButtonFontSize", 12.5d);
                SetResource("BrandTitleFontSize", 14.5d);
                SetResource("HeaderVersionFontSize", 11.5d);
                SetResource("EmptyIconPadding", new Thickness(14));
                SetResource("ToolTipPadding", new Thickness(10, 7, 10, 7));
                SetResource("SoftButtonPadding", new Thickness(12, 7, 12, 7));
                SetResource("InputPadding", new Thickness(8, 5, 8, 5));
                SetResource("ComboMinHeight", 29d);
                SetResource("MenuItemMinHeight", 34d);
                SetResource("MenuItemPadding", new Thickness(10, 6, 10, 6));
                SetResource("MenuSeparatorMargin", new Thickness(8, 5, 8, 5));
                SetResource("ToastMargin", new Thickness(18));
                SetResource("ToastPadding", new Thickness(16, 10, 16, 10));
                SetResource("EmptyDetailMargin", new Thickness(0, 7, 0, 0));
                SetResource("SettingsContentMaxWidth", double.PositiveInfinity);
                SetResource("SettingsHeaderMargin", new Thickness(16, 12, 16, 10));
                SetResource("SettingsBodyMargin", new Thickness(16, 4, 16, 20));
                SetResource("SettingsSectionMargin", new Thickness(0, 20, 0, 0));
                SetResource("SettingsCardPadding", new Thickness(18, 14, 18, 14));
                SetResource("SettingsCardMargin", new Thickness(0, 0, 0, 4));
                SetResource("SettingsRowMargin", new Thickness(0, 5, 0, 5));
                SetResource("SettingsLabelFontSize", 13.5d);
                SetResource("SettingsControlColumnWidth", 165d);
                break;
        }
    }
    private static void SetResource(string name, object value)
    {
        var resources = Application.Current.Resources;
        if (!Equals(resources[name], value)) Publish(name, value);
    }
    private static void Set(string name, string color)
    {
        try {
            var parsed = (Color)ColorConverter.ConvertFromString(color);
            ThemeTransition.Set(name, parsed, animate);
        } catch (FormatException) { }
    }
    public static BitmapSource Icon(int choice)
    {
        int index = 1; // One identity across the window, shell and tray.
        if (icons[index] is BitmapSource icon) return icon;
        var source = new BitmapImage(); source.BeginInit(); source.CacheOption = BitmapCacheOption.OnLoad;
        source.UriSource = new Uri($"pack://application:,,,/Assets/AppIcon{index + 1}.png");
        source.EndInit(); source.Freeze();
        // The shared Mac artwork has a 38 px transparent safe area on its 512 px
        // canvas. Windows already supplies the taskbar spacing: retaining both
        // makes the tile about 15% smaller than neighboring app icons. Keep a
        // 2 px antialiasing guard while giving every choice the same optical size.
        // generate-icons.ps1 uses this same 36/440 crop for the installed ICO.
        var cropped = new CroppedBitmap(source, new Int32Rect(36, 36, 440, 440));
        cropped.Freeze();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen()) drawing.DrawImage(cropped, new Rect(0, 0, 256, 256));
        var rendered = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual); rendered.Freeze();
        icons[index] = rendered; return rendered;
    }
}

public sealed class ClipImageConverter : IValueConverter
{
    private static readonly Dictionary<string, BitmapImage> cache = new(StringComparer.OrdinalIgnoreCase);
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || !File.Exists(path)) return null;
        if (cache.TryGetValue(path, out var cached)) return cached;
        try {
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 156; image.UriSource = new Uri(Path.GetFullPath(path)); image.EndInit(); image.Freeze();
            if (cache.Count > 150) cache.Clear();
            cache[path] = image; return image;
        } catch (Exception ex) when (ex is IOException or NotSupportedException or System.IO.FileFormatException) { return null; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
