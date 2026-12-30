using System;
using System.IO;
using System.Text.Json;

namespace ClipShelf;

/// <summary>
/// The looks of the panel, kept beside the history. Size, corners, glass, dwell and the looks of filter and choices are settings of the user's in every
/// build; the others are switched on the experiment board of the test build alone, and are decided elsewhere (Decided).
/// </summary>
internal sealed record PanelTuning
{
    internal static readonly (string Value, string Label)[] Filters = [("Raised", "白块"), ("Blue", "蓝块"), ("Plain", "无框")];
    internal static readonly (string Value, string Label)[] Switches = [("Follow", "跟随圆角"), ("Capsule", "胶囊")];
    /// <summary>The quiet list: white all over like the file manager, or a light grey window with its records on one white sheet.</summary>
    internal static readonly (string Value, string Label)[] Grounds = [("Plain", "全白"), ("Sheet", "灰底白卡")];
    internal static readonly (string Value, string Label)[] Buttons = [("Fill", "灰底"), ("Outline", "描边"), ("Text", "只有字")];
    internal static readonly (double Value, string Label)[] Radii = [(6, "6"), (8, "8"), (10, "10"), (15, "胶囊")];
    internal static readonly (string Value, string Label)[] Glasses = [("Clear", "通透"), ("Standard", "标准"), ("Dense", "厚实")];
    internal static readonly (double Value, string Label)[] Sizes = [(13, "13 / 11"), (14, "14 / 12"), (15, "15 / 13")];
    internal static readonly (string Value, string Label)[] Fonts = [
        ("Noto Sans SC, Microsoft YaHei UI", "思源黑体"), ("Segoe UI Variable Text, Segoe UI, Noto Sans SC, Microsoft YaHei UI", "思源混排"), ("Segoe UI Variable Text, Segoe UI, SimHei, Microsoft YaHei UI", "黑体混排"),
        ("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI", "雅黑混排"), ("Microsoft YaHei UI", "全用雅黑"), ("DengXian, Microsoft YaHei UI", "等线"),
    ];
    /// <summary>The chosen letters. Noto Sans SC comes with the app, in the weights Medium and Bold only: the plain weight is drawn with Medium.</summary>
    internal static System.Windows.Media.FontFamily Face(string font) => new(new Uri(AppContext.BaseDirectory), font.Replace("Noto Sans SC", "./Fonts/#Noto Sans SC"));

    internal static readonly (string Value, string Label)[] Texts = [("Sharp", "锐利"), ("Bold", "锐利加粗"), ("Soft", "柔和")];

    internal static readonly (string Value, string Label)[] OnTopIcons = [("Layers", "最上一层"), ("Window", "窗口上移")];

    internal static readonly (string Value, string Label)[] Docks = [("Slide", "直进直出"), ("Grow", "长出来"), ("Drawer", "抽屉惯性")];

    /// <summary>Where the bar was dragged to along the screen's sides or its top, 0 to 1; both sides share one height.</summary>
    public double? BarSide { get; init; }
    public double? BarTop { get; init; }
    public string Dock { get => dock; init => dock = value == "GrowGlow" ? "Grow" : value; }
    private readonly string dock = "Slide";
    public double Dwell { get; init; } = 300;
    /// <summary>Whether the experiment board stays above other windows.</summary>
    public bool BoardOnTop { get; init; } = true;
    public string OnTopIcon { get; init; } = "Layers";
    /// <summary>How the settings come and go; <see cref="MotionTokens.SettingsWay"/>.</summary>
    public string SettingsWay { get; init; } = "AppleSnappy";
    internal static readonly (string Value, string Label)[] SettingsWays = [("Own", "原来"), ("WinEnter", "微软 进出"), ("WinMove", "微软 平移"), ("GoogleSpring", "谷歌 弹簧"), ("GoogleEase", "谷歌 强调"), ("AppleSmooth", "苹果 平滑"), ("AppleSnappy", "苹果 利落"), ("AppleBouncy", "苹果 弹跳")];
    public string Text { get; init; } = "Sharp";
    public string Filter { get => filter; init => filter = Framed(value); }
    private readonly string filter = "Raised", choice = "Raised";
    private static string Framed(string look) => look == "Outline" ? "Raised" : look; // A look that is no longer offered.
    /// <summary>One of several in the settings, in the same looks as the filter.</summary>
    public string Choice { get => choice; init => choice = Framed(value); }
    public string Ground { get; init; } = "Plain";
    public string Switch { get; init; } = "Follow";
    public string Button { get; init; } = "Fill";
    /// <summary>Where a drag over several records says how many: "Follow" goes ahead of the hand, "Bottom" stays where all messages are.</summary>
    public string DragHint { get; init; } = "Follow";
    internal static readonly (string Value, string Label)[] DragHints = [("Follow", "跟随方向"), ("Bottom", "始终在底部")];
    /// <summary>The keys for the whole selection come with the second chosen record; otherwise they always stand there, grey while nothing is chosen.</summary>
    public bool KeysWhenSeveral { get; init; } = true;
    /// <summary>How a record's own keys come and go: "Slide" out from its end, or "Fade" where they stand.</summary>
    public string RowKeys { get; init; } = "Slide";
    internal static readonly (string Value, string Label)[] RowKeyWays = [("Slide", "滑出"), ("Fade", "淡入淡出")];
    public double Radius { get; init; } = 8;
    public string Glass { get; init; } = "Standard";
    public double BodySize { get; init; } = 14;
    public string Font { get; init; } = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI";

    /// <summary>What goes with the text, and the first line above it: both follow the chosen size at every step.</summary>
    internal double CaptionSize => Math.Max(11, BodySize - 2);
    internal double LeadSize => BodySize + 2;
    /// <summary>One glass for all of it: both headers, the message box and the source menu. Words stand on it, so those below must not stay as grey smudges: they are blurred until only their colour is left.</summary>
    internal (double Blur, double Tint) GlassLook => Glass switch { "Clear" => (29, .76), "Dense" => (45, .94), _ => (36, .86) };
    /// <summary>What the user picks in the settings: a few steps each. A value set finer on the board counts as the nearest step.</summary>
    internal static readonly (double Value, string Label)[] SizeSteps = [(13, "小"), (14, "标准"), (15, "大")];
    internal static readonly (double Value, string Label)[] RadiusSteps = [(6, "小"), (8, "标准"), (10, "大"), (15, "胶囊")];
    internal static readonly (double Value, string Label)[] DwellSteps = [(200, "快"), (300, "标准"), (400, "慢")];
    internal static string Nearest((double Value, string Label)[] steps, double value) { var best = steps[0]; foreach (var step in steps) if (Math.Abs(step.Value - value) < Math.Abs(best.Value - value)) best = step; return best.Label; }

    /// <summary>The look the user settled on, as it stood on the board on 29 December 2026; the start of every build.</summary>
    internal static readonly PanelTuning Decided = new() { Text = "Sharp", Font = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI", Filter = "Plain", Choice = "Plain", Radius = 6, BodySize = 13, RowKeys = "Fade", KeysWhenSeveral = false, DragHint = "Bottom", Dwell = 200, Dock = "Grow" };
    /// <summary>Without the board only what can be set there again is taken over: the settings of the panel and where the bar was dragged to.</summary>
    internal PanelTuning WithoutBoard() => Decided with { Filter = Filter, Choice = Choice, BodySize = BodySize, Radius = Radius, Glass = Glass, Dwell = Dwell, DragHint = DragHint, KeysWhenSeveral = KeysWhenSeveral, RowKeys = RowKeys, BarSide = BarSide, BarTop = BarTop };

    private static string PathIn(string directory) => Path.Combine(directory, "panel-tuning.json");

    internal static PanelTuning Load(string directory)
    {
        bool board = RuntimeFeatureSwitches.OpenLabOnStart; PanelTuning kept = Decided;
        try { if (File.Exists(PathIn(directory))) kept = JsonSerializer.Deserialize<PanelTuning>(File.ReadAllText(PathIn(directory))) ?? kept; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { /* The usual look. */ }
        return board ? kept : kept.WithoutBoard();
    }

    internal void Save(string directory)
    {
        try { File.WriteAllText(PathIn(directory), JsonSerializer.Serialize(this)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* The look still applies until the next start. */ }
    }
}
