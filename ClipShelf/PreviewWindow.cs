using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ClipShelf;

public sealed partial class PreviewWindow : Window
{
    private readonly PreviewSession session;
    private readonly PreviewCacheService cache;
    private readonly IImageOcrService ocrService;
    private readonly IOcrClipboard ocrClipboard;
    private readonly bool ownsCache;
    private readonly Border card = new() { CornerRadius = new(8), Margin = new(10), RenderTransformOrigin = new(.5, .35), Opacity = 0 };
    private readonly ScaleTransform cardScale = new(MotionTokens.PreviewScale, MotionTokens.PreviewScale);
    private readonly TranslateTransform cardShift = new(0, MotionTokens.PreviewOffset);
    private readonly TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 14 };
    private readonly TextBlock pages = new() { Width = 128, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly RecordTypeIcon icon = new() { Width = 32, Height = 28, Margin = new(0, 0, 10, 0) };
    private readonly Image image = new() { Stretch = Stretch.Uniform, VerticalAlignment = Fits ? VerticalAlignment.Center : VerticalAlignment.Top };
    private readonly Image previous = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly OcrSelectionOverlay ocrSelection = new();
    private readonly TextBox textContent = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15,
        BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(18, 14, 18, 14), VerticalAlignment = VerticalAlignment.Top,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsInactiveSelectionHighlightEnabled = true, Visibility = Visibility.Collapsed };
    private readonly Grid pageLayers = new() { Margin = new(10) };
    private readonly TextBlock lineNumbers = new() { FontSize = 15, TextAlignment = TextAlignment.Right, Padding = new(12, 14, 8, 14), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly TextBlock textNotice = new() { Margin = new(14, 8, 14, 12), TextWrapping = TextWrapping.Wrap };
    private readonly Grid textPanel = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel segmentControls = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 4, 0, 12) };
    private readonly Border searchPanel = new() { Padding = new(8), CornerRadius = new(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(18), Visibility = Visibility.Collapsed };
    private readonly Border ocrLayer = new() { Padding = new(12), CornerRadius = new(8), Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16, 16, 192, 16), MaxWidth = 620 };
    private readonly TextBlock ocrStatus = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Left, Margin = new(4, 0, 4, 6) };
    private readonly TextBox ocrText = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, FontSize = 16,
        BorderThickness = new(0), Padding = new(10), MinWidth = 340, MaxWidth = 620, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Visibility = Visibility.Collapsed };
    private readonly TextBox previewSearch = new() { Width = 280, Height = 34, Padding = new(10, 5, 10, 5), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock searchStatus = new() { Width = 74, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly SmoothScrollViewer scroll = new();
    private readonly DataGrid spreadsheet = new() { Visibility = Visibility.Collapsed, IsReadOnly = true, AutoGenerateColumns = false,
        EnableRowVirtualization = true, EnableColumnVirtualization = true, HeadersVisibility = DataGridHeadersVisibility.All,
        CanUserAddRows = false, CanUserDeleteRows = false, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        RowHeaderWidth = 52, FrozenColumnCount = 0, Margin = new(12, 4, 12, 12) };
    private readonly Border loading = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16), Padding = new(14, 8, 14, 8), CornerRadius = new(8), IsHitTestVisible = false };
    private readonly TextBlock loadingText = new() { Text = "正在准备文档…" };
    private readonly Border skeleton = new() { Width = 300, Height = 400, CornerRadius = new(8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border errorLayer = new() { Padding = new(32), CornerRadius = new(8), Visibility = Visibility.Collapsed };
    private readonly TextBlock errorText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 480, TextAlignment = TextAlignment.Center };
    private readonly TextBox fileLocation = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        MaxWidth = 480, MaxHeight = 120, Margin = new(0, 14, 0, 0), BorderThickness = new(0), Background = Brushes.Transparent,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBlock warnings = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16), MaxWidth = 400, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
    private readonly TextBlock zoomLabel = new() { Width = 52, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel zoomControls = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16) };
    private readonly Button back, next, retry, searchToggle, wrapToggle, linesToggle, ocrToggle, ocrCopy, ocrCopyAll, ocrSelectAll, previousSegment, nextSegment;
    private RenderedPage? displayed;
    private TextPreviewResult? displayedText;
    private SpreadsheetPreview? displayedSpreadsheet;
    private TextPreviewViewModel? displayedTextViewModel;
    private bool updatingSearch;
    private bool ocrActive;
    private string ocrAllText = "";
    private string ocrSelectedText = "";
    private string ocrSummary = "";
    private long ocrVersion;
    private CancellationTokenSource? ocrCancellation;
    private int lastRecordIndex;
    private bool closing, finishedClose;
    private int closeTransitionVersion;
    private readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer zoomTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private double visualZoom = 1;
    private readonly TaskCompletionSource<bool> closedAndReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool IsClosing => closing;
    internal void ResumeFromClose() => ReverseClose();
    internal Task Cleanup { get; private set; } = Task.CompletedTask;
    internal Task PendingOcr { get; private set; } = Task.CompletedTask;
    internal object? PresentedContent => session.Error is not null ? errorText : displayedSpreadsheet is not null ? spreadsheet : displayedText is not null ? textContent : image;
    /// <summary>What is on the screen belongs to the current record.</summary>
    internal bool ShowsCurrent => !holding && !session.Loading && (session.Error is not null || (displayedSpreadsheet ?? displayedText ?? (object?)displayed) is { } seen && (ReferenceEquals(seen, session.Presented) || ReferenceEquals(seen, session.PresentedText) || ReferenceEquals(seen, session.PresentedSpreadsheet)));
    internal Task PendingRender => session.Pending;
    internal int FileIndex => 0;
    internal int PageIndex => session.Page;
    internal int RecordIndex => session.Index;
    internal PreviewSession Session => session;
    internal string DisplayedLocation => fileLocation.Text;
    internal TextBox TextContent { get { PourAll(); return textContent; } }
    internal TextBox PreviewSearch => previewSearch;
    internal string OcrText => ocrSelectedText.Length > 0 ? ocrSelectedText : ocrAllText;
    internal string OcrSelectedText => ocrSelectedText;
    internal int OcrWordCount => ocrSelection.WordCount;
    internal string OcrStatus => ocrStatus.Text;
    internal bool OcrButtonVisible => ocrToggle.Visibility == Visibility.Visible;
    internal TextBox OcrTextBox => ocrText;
    internal bool OcrSelectionActive => ocrActive;
    internal int OcrSelectedCount => ocrSelection.SelectedCount;
    internal void CopyOcrResult() { if (ocrSelectedText.Length > 0) CopyOcrText(); else CopyAllOcrText(); }
    internal void SelectOcrRegion(Rect normalizedRegion) => ocrSelection.SelectNormalized(normalizedRegion);
    internal void FocusOcrSurfaceForTest() => ocrSelection.Focus();
    internal bool HandleOcrShortcutForTest(Key key, ModifierKeys modifiers) => HandleOcrShortcut(key, modifiers);
    internal Rect OcrPanelBounds => BoundsInWindow(ocrLayer);
    internal Rect ZoomControlBounds => BoundsInWindow(zoomControls);
    internal void ZoomTo(double factor) => SetVisualZoom(factor);
    internal event Action<ClipItem>? RecordChanged;
    private string? ActionPath => session.Path ?? session.Current.SourcePath ?? (session.Current.FilePaths.Count > 0 ? session.Current.FilePaths[0] : null);
    internal void SetAnimationOrigin(double rowFraction) => card.RenderTransformOrigin = new Point(.5, Math.Clamp(rowFraction, .1, .9));
    /// <summary>Bold dev motion: supplies the previewed record's row on screen, so the card can grow from it and return to it.</summary>
    internal ClipItem CurrentRecord => session.Current;
    internal Func<Rect?>? RowOnScreen { get; set; }
    private PreviewFlight? flight;
    internal PreviewFlight? Flight => flight;
    private (double ScaleX, double ScaleY, double X, double Y)? RowPose()
    {
        if (!RuntimeFeatureSwitches.BoldMotion || card.ActualWidth <= 0 || card.ActualHeight <= 0
            || RowOnScreen?.Invoke() is not { } screen || VisualTreeHelper.GetParent(card) is not UIElement host) return null;
        var row = new Rect(host.PointFromScreen(screen.TopLeft), host.PointFromScreen(screen.BottomRight));
        if (row.Width <= 0 || row.Height <= 0 || !row.IntersectsWith(new Rect(host.RenderSize))) return null;
        // The card's transform origin is its own top-left corner while it morphs.
        return (row.Width / card.ActualWidth, row.Height / card.ActualHeight, row.X - card.Margin.Left, row.Y - card.Margin.Top);
    }
    public PreviewWindow(IReadOnlyList<ClipItem> items, int index) : this(items, index, null) { }
    internal PreviewWindow(IReadOnlyList<ClipItem> items, int index, PreviewCacheService? sharedCache, bool prewarmAdjacent = false,
        IImageOcrService? ocrService = null, IOcrClipboard? ocrClipboard = null)
    {
        if (items.Count == 0) throw new ArgumentException("No preview items", nameof(items));
        cache = sharedCache ?? new(); ownsCache = sharedCache is null; this.ocrService = ocrService ?? new ImageOcrService(); this.ocrClipboard = ocrClipboard ?? new OcrClipboard();
        session = new(items, index, cache, prewarmAdjacent: prewarmAdjacent); lastRecordIndex = session.Index;
        Width = Math.Min(980, Math.Max(680, SystemParameters.WorkArea.Width * 0.86));
        Height = Math.Min(760, Math.Max(480, SystemParameters.WorkArea.Height * 0.86));
        MinWidth = Fits ? LeastWidth : 620; MinHeight = Fits ? LeastHeight : 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "快速预览 · ClipShelf";
        SetResourceReference(BackgroundProperty, "BackgroundBrush"); SetResourceReference(ForegroundProperty, "TextBrush");
        FocusCuePolicy.SetIsEnabled(this, true);
        var appearance = new WindowAppearance(this);
        var cardTransforms = new TransformGroup(); cardTransforms.Children.Add(cardScale); cardTransforms.Children.Add(cardShift); card.RenderTransform = cardTransforms;
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.CornerRadiusProperty, "PreviewCardCorners");
        card.SetResourceReference(Border.BorderBrushProperty, "PreviewCardBorderBrush");
        card.SetResourceReference(Border.BorderThicknessProperty, "PreviewCardBorderThickness");
        foreach (var overlay in new[] { searchPanel, ocrLayer, loading, skeleton, errorLayer }) overlay.SetResourceReference(Border.CornerRadiusProperty, "CardCorners");
        var layout = new Grid(); layout.RowDefinitions.Add(new() { Height = new GridLength(48) }); layout.RowDefinitions.Add(new());
        var toolbar = new DockPanel { Margin = new(14, 6, 14, 6) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(pages);
        searchToggle = Button("\uE721", "在预览文本中查找（Ctrl+F）", ShowTextSearch);
        wrapToggle = Button("\uE8E9", "切换自动换行", ToggleTextWrap);
        linesToggle = Button("\uE8FD", "切换行号", ToggleLineNumbers);
        controls.Children.Add(searchToggle); controls.Children.Add(wrapToggle); controls.Children.Add(linesToggle);
        ocrToggle = Button("\uE8C8", "框选图片文字", () => PendingOcr = RunOcrAsync());
        controls.Children.Add(ocrToggle);
        back = Button("\uE76B", "上一页（←）", () => NavigatePage(-1)); next = Button("\uE76C", "下一页（→）", () => NavigatePage(1));
        controls.Children.Add(back); controls.Children.Add(next); controls.Children.Add(Button("\uE838", "在资源管理器中显示", Reveal)); controls.Children.Add(Button("\uE8BB", "关闭（Space / Esc）", Close));
        DockPanel.SetDock(controls, Dock.Right); toolbar.Children.Add(controls); toolbar.Children.Add(icon); toolbar.Children.Add(title); layout.Children.Add(toolbar);
        var content = contentHost; Grid.SetRow(content, 1); layout.Children.Add(content);
        var retained = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        retained.Children.Add(previous); pageLayers.Children.Add(retained); pageLayers.Children.Add(image);
        Panel.SetZIndex(ocrSelection, 6); pageLayers.Children.Add(ocrSelection);
        textContent.SetResourceReference(ForegroundProperty, "TextBrush"); textNotice.SetResourceReference(ForegroundProperty, "MutedBrush");
        lineNumbers.SetResourceReference(ForegroundProperty, "MutedBrush");
        textPanel.RowDefinitions.Add(new() { Height = GridLength.Auto }); textPanel.RowDefinitions.Add(new() { Height = GridLength.Auto }); textPanel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var textGrid = new Grid(); textGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); textGrid.ColumnDefinitions.Add(new());
        textGrid.Children.Add(lineNumbers); Grid.SetColumn(textContent, 1); textGrid.Children.Add(textContent); textPanel.Children.Add(textGrid);
        Grid.SetRow(textNotice, 1); textPanel.Children.Add(textNotice);
        previousSegment = TextButton("上一段", () => NavigateTextSegment(-1)); nextSegment = TextButton("下一段", () => NavigateTextSegment(1));
        segmentControls.Children.Add(previousSegment); segmentControls.Children.Add(nextSegment); Grid.SetRow(segmentControls, 2); textPanel.Children.Add(segmentControls);
        pageLayers.Children.Add(textPanel);
        scroll.Content = pageLayers; content.Children.Add(scroll);
        spreadsheet.SetResourceReference(DataGrid.BackgroundProperty, "SurfaceBrush");
        spreadsheet.LoadingRow += (_, e) => { if (e.Row.Item is SpreadsheetRow row) e.Row.Header = row.Number.ToString(); };
        for (int i = 0; i < 50; i++) spreadsheet.Columns.Add(new DataGridTextColumn { Header = ColumnName(i), Width = new DataGridLength(136),
            Binding = new Binding($"Cells[{i}]") { Mode = BindingMode.OneWay } });
        content.Children.Add(spreadsheet);
        var ocrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 580 };
        ocrStatus.SetResourceReference(ForegroundProperty, "MutedBrush"); ocrStack.Children.Add(ocrStatus);
        ocrText.SetResourceReference(ForegroundProperty, "TextBrush"); ocrText.SetResourceReference(BackgroundProperty, "SettingsCanvasBrush"); ocrStack.Children.Add(ocrText);
        var ocrButtons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 0) };
        ocrSelectAll = TextButton("全选", () => ocrSelection.SelectAll()); ocrButtons.Children.Add(ocrSelectAll);
        ocrCopy = TextButton("复制所选", CopyOcrText); ocrButtons.Children.Add(ocrCopy);
        ocrCopyAll = TextButton("复制全部", CopyAllOcrText); ocrButtons.Children.Add(ocrCopyAll);
        ocrButtons.Children.Add(TextButton("退出文字选择", CloseOcr)); ocrStack.Children.Add(ocrButtons);
        ocrLayer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); ocrLayer.Child = ocrStack; Panel.SetZIndex(ocrLayer, 18); content.Children.Add(ocrLayer);
        zoomControls.Children.Add(Button("\uE738", "缩小预览", () => SetVisualZoom(visualZoom / 1.2)));
        zoomControls.Children.Add(zoomLabel);
        zoomControls.Children.Add(Button("\uE710", "放大预览", () => SetVisualZoom(visualZoom * 1.2)));
        zoomControls.Children.Add(Button("\uE777", "重置缩放", () => SetVisualZoom(1)));
        zoomControls.SetResourceReference(Panel.BackgroundProperty, "SurfaceBrush");
        Panel.SetZIndex(zoomControls, 10); content.Children.Add(zoomControls);
        skeleton.SetResourceReference(Border.BackgroundProperty, "ActionBrush"); content.Children.Add(skeleton);
        loading.SetResourceReference(Border.BackgroundProperty, "ActionBrush"); loading.Child = loadingText; content.Children.Add(loading);
        var errorStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        warnings.SetResourceReference(ForegroundProperty, "MutedBrush"); content.Children.Add(warnings);
        if (Fits)
        {
            errorSign = new SmoothBorder { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 16) }; errorStack.Children.Add(errorSign); errorStack.Children.Add(errorTitle);
            errorText.Margin = new(0, 4, 0, 0); errorText.MaxWidth = 340; errorText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); errorText.SetResourceReference(TextBlock.FontSizeProperty, "PanelCaptionSize"); errorTitle.SetResourceReference(TextBlock.FontSizeProperty, "PanelBodySize");
        }
        errorStack.Children.Add(errorText);
        fileLocation.SetResourceReference(ForegroundProperty, "MutedBrush");
        System.Windows.Automation.AutomationProperties.SetName(fileLocation, "文件位置"); errorStack.Children.Add(fileLocation);
        var errorButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 18, 0, 0) };
        retry = TextButton("重试", () => session.Retry()); errorButtons.Children.Add(retry); errorButtons.Children.Add(errorOpen = TextButton("默认应用打开", OpenDefault)); errorButtons.Children.Add(errorReveal = TextButton("在资源管理器中显示", Reveal)); errorStack.Children.Add(errorButtons);
        errorLayer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); errorLayer.Child = errorStack; content.Children.Add(errorLayer);
        var searchLayout = new StackPanel { Orientation = Orientation.Horizontal };
        searchLayout.Children.Add(previewSearch); searchLayout.Children.Add(searchStatus);
        searchLayout.Children.Add(Button("\uE72C", "上一处（Shift+F3）", () => FindText(true)));
        searchLayout.Children.Add(Button("\uE72D", "下一处（F3）", () => FindText(false)));
        searchLayout.Children.Add(Button("\uE8BB", "关闭查找（Esc）", HideTextSearch));
        searchPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); searchPanel.Child = searchLayout; Panel.SetZIndex(searchPanel, 20); content.Children.Add(searchPanel);
        card.Child = layout; Content = card;
        if (Fits) HideZoomWhenIdle();
        session.Changed += Update;
        PreviewKeyDown += OnPreviewKey;
        PreviewKeyUp += (_, e) => { if (!previewSearch.IsKeyboardFocusWithin) e.Handled = true; };
        Loaded += (_, _) => { session.PixelDpi = VisualTreeHelper.GetDpi(this).PixelsPerInchX; session.PixelWidth = PictureDetail(VisualTreeHelper.GetDpi(this).DpiScaleX); if (flight is null) AnimateCard(true); session.Start(); Focus(); flight?.Open(() => !session.Loading && (displayed ?? displayedText ?? (object?)displayedSpreadsheet ?? session.Error) is not null); };
        SourceInitialized += (_, _) =>
        {
            flight = PreviewFlight.Prepare(this, RowOnScreen); if (flight is null) return;
            card.Opacity = 1; cardScale.ScaleX = cardScale.ScaleY = 1; cardShift.X = cardShift.Y = 0; // The window moves as a whole, its card not once more.
        };
        resizeTimer.Tick += (_, _) => { resizeTimer.Stop(); if (!closing) { session.PixelDpi = VisualTreeHelper.GetDpi(this).PixelsPerInchX; if (!Fits || PictureDetail(VisualTreeHelper.GetDpi(this).DpiScaleX) > session.PixelWidth) session.Resize((int)((ActualWidth - 70) * VisualTreeHelper.GetDpi(this).DpiScaleX), deferRender: zoomTimer.IsEnabled && Math.Abs(visualZoom - session.ZoomFactor) >= .001); } };
        zoomTimer.Tick += (_, _) => { zoomTimer.Stop(); if (resizeTimer.IsEnabled) { zoomTimer.Start(); return; } if (!closing) session.SetZoomFactor(visualZoom); };
        SizeChanged += (_, _) => { if (IsLoaded && !closing) { if (!fitting && flight is not { Landed: false }) sizedByUser = true; if (image.Visibility == Visibility.Visible) image.Width = previous.Width = PictureWidth() * visualZoom; resizeTimer.Stop(); resizeTimer.Start(); } };
        DpiChanged += (_, _) => { if (!closing) { resizeTimer.Stop(); resizeTimer.Start(); } };
        PreviewMouseWheel += OnPreviewWheel;
        previewSearch.TextChanged += (_, _) => { if (!updatingSearch && displayedTextViewModel is { } view) { view.SearchText = previewSearch.Text; FindText(false, true, focusText: false); } };
        previewSearch.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FindText(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), focusText: false); e.Handled = true; } };
        scroll.ScrollChanged += (_, _) => { if (displayedTextViewModel is { } view && textPanel.IsVisible) view.ScrollOffset = scroll.VerticalOffset; };
        image.SizeChanged += (_, _) => ocrSelection.InvalidateVisual();
        ocrSelection.SelectionChanged += OnOcrSelectionChanged;
        Closing += OnClosing; Loaded += (_, _) => _ = WarmTurn();
        Closed += (_, _) => { zoomIdle.Stop(); MotionDriver.Current.Cancel(zoomControls); flight?.Dispose(); glide?.Dispose(); glide = null; ResetOcrState(); resizeTimer.Stop(); zoomTimer.Stop(); scroll.CancelWheelMotion(); MotionDriver.Current.Cancel(card); MotionDriver.Current.Cancel(image); MotionDriver.Current.Cancel(textPanel); MotionDriver.Current.Cancel(spreadsheet); session.Changed -= Update; ocrSelection.SelectionChanged -= OnOcrSelectionChanged; PreviewKeyDown -= OnPreviewKey; PreviewMouseWheel -= OnPreviewWheel; appearance.Dispose(); image.Source = previous.Source = null; PourText(""); ocrText.Clear(); spreadsheet.ItemsSource = null; Cleanup = FinishReleaseAsync(); };
    }
    private static string ColumnName(int index) { string name = ""; for (int n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name; return name; }
    private static Button Button(string glyph, string tooltip, Action action)
    {
        var b = new Button { Content = glyph, ToolTip = tooltip, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Width = 34, Height = 34, Margin = new(2, 0, 2, 0), Padding = new(0), Style = (Style)Application.Current.FindResource("SoftButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, tooltip); b.Click += (_, _) => action(); return b;
    }
    private static Button TextButton(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new(4), Padding = new(14, 8, 14, 8), Style = (Style)Application.Current.FindResource("SoftButton") }; b.Click += (_, _) => action(); return b;
    }
    private void OnPreviewKey(object sender, KeyEventArgs e)
    {
        scroll.CancelWheelMotion();
        if (HandleOcrShortcut(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        Key key = e.Key == Key.System ? e.SystemKey : e.Key; ModifierKeys held = Keyboard.Modifiers;
        if (!KeyMap.Translate((Owner as MainWindow)?.Store.Settings, preview: true, previewSearch.IsKeyboardFocusWithin, ref key, ref held)) { e.Handled = true; return; }
        if (key == (e.Key == Key.System ? e.SystemKey : e.Key)) key = e.Key; // Alt alone stays the window's.
        if (PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Spreadsheet && session.PresentedSpreadsheet is not null && held == ModifierKeys.None && key is Key.PageDown or Key.PageUp or Key.Home or Key.End) {
            var viewer = FindScrollViewer(spreadsheet);
            if (viewer is not null) { if (key == Key.PageDown) viewer.PageDown(); else if (key == Key.PageUp) viewer.PageUp(); else if (key == Key.Home) viewer.ScrollToTop(); else viewer.ScrollToBottom(); }
            e.Handled = true; return;
        }
        if (held == ModifierKeys.Control && key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0 && session.PresentedSpreadsheet is null) {
            SetVisualZoom(key is Key.OemPlus or Key.Add ? visualZoom * 1.2 : key is Key.OemMinus or Key.Subtract ? visualZoom / 1.2 : 1);
            e.Handled = true; return;
        }
        if (previewSearch.IsKeyboardFocusWithin)
        {
            if (key == Key.Escape) { HideTextSearch(); e.Handled = true; return; }
            if (key == Key.F3 && session.PresentedTextViewModel is not null) { FindText(held.HasFlag(ModifierKeys.Shift), focusText: false); e.Handled = true; return; }
            if (held == ModifierKeys.Control && key == Key.F) { previewSearch.SelectAll(); e.Handled = true; return; }
            return;
        }
        if (key == Key.Escape && searchPanel.IsVisible) { HideTextSearch(); e.Handled = true; return; }
        if (key is Key.Space or Key.Escape) {
            if (!e.IsRepeat) { if (closing) ReverseClose(); else Close(); }
            e.Handled = true; return;
        }
        if (held == ModifierKeys.Control && key == Key.F && session.PresentedTextViewModel is not null) { ShowTextSearch(); e.Handled = true; return; }
        if (key == Key.F3 && session.PresentedTextViewModel is not null) { FindText(held.HasFlag(ModifierKeys.Shift)); e.Handled = true; return; }
        if (held == ModifierKeys.None && key is Key.Up or Key.Down) { RememberTextViewState(); session.HandleKey(key); e.Handled = true; return; }
        if (held == ModifierKeys.None && session.HandleKey(key)) { e.Handled = true; return; }
        // Selection/copy stay local to the read-only text control; never dispatch the shelf's copy command.
        if ((textContent.IsKeyboardFocusWithin || ocrText.IsKeyboardFocusWithin || fileLocation.IsKeyboardFocusWithin || previewSearch.IsKeyboardFocusWithin) && held == ModifierKeys.Control && key is Key.C or Key.A) { if (key == Key.A && textContent.IsKeyboardFocusWithin) PourAll(); return; }
        // A separate top-level window plus this boundary prevents owner shortcuts firing.
        if (key is not (Key.Tab or Key.Enter or Key.LeftAlt or Key.RightAlt or Key.System)) e.Handled = true;
    }
    private bool HandleOcrShortcut(Key key, ModifierKeys modifiers)
    {
        if (!ocrActive) return false;
        if (key == Key.Escape) { CloseOcr(); return true; }
        if (modifiers != ModifierKeys.Control || key is not (Key.C or Key.A)) return false;
        if (ocrText.IsKeyboardFocusWithin)
        {
            if (key == Key.A) ocrText.SelectAll();
            else if (ocrText.SelectionLength > 0)
                ocrStatus.Text = ocrClipboard.TrySetText(ocrText.SelectedText) ? "所选文字已复制。" : "剪贴板正被其他程序占用，请稍后重试。";
            return true;
        }
        if (key == Key.A) ocrSelection.SelectAll();
        else CopyOcrText();
        return true;
    }
    private static ScrollViewer? FindScrollViewer(DependencyObject root) {
        if (root is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
    private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || zoomControls.Visibility != Visibility.Visible) return;
        SetVisualZoom(visualZoom * Math.Pow(1.1, e.Delta / 120d)); e.Handled = true;
    }
    private void SetVisualZoom(double factor)
    {
        if (zoomControls.Visibility != Visibility.Visible) return;
        visualZoom = Math.Clamp(Math.Round(factor, 3), .5, 4);
        zoomLabel.Text = $"{visualZoom:P0}"; if (Fits) ShowZoom();
        double width = PictureWidth() * visualZoom;
        image.Width = width; previous.Width = width;
        zoomTimer.Stop(); zoomTimer.Start();
    }
    internal void NavigatePage(int delta) => session.NavigatePage(delta);
    internal bool ShowRecord(Guid id) => session.ShowRecord(id);
    internal void NavigateFile(int delta) => session.NavigateRecord(delta);
    internal void NavigateTextSegment(int delta) { RememberTextViewState(); session.NavigateTextSegment(delta); }
    internal void ToggleTextWrap()
    {
        if (session.PresentedTextViewModel is not { } view) return;
        view.WordWrap = !view.WordWrap; ApplyTextOptions(view); UpdateTextButtonState(view);
    }
    internal void ToggleLineNumbers()
    {
        if (session.PresentedTextViewModel is not { } view) return;
        view.ShowLineNumbers = !view.ShowLineNumbers; ApplyTextOptions(view); UpdateTextButtonState(view);
    }
    internal void ShowTextSearch()
    {
        if (session.PresentedTextViewModel is not { } view) return;
        searchPanel.Visibility = Visibility.Visible; updatingSearch = true; previewSearch.Text = view.SearchText; updatingSearch = false;
        previewSearch.Focus(); previewSearch.SelectAll();
    }
    internal void HideTextSearch() { searchPanel.Visibility = Visibility.Collapsed; textContent.Focus(); }
    internal bool FindText(bool backwards, bool restart = false, bool focusText = false)
    {
        if (session.PresentedTextViewModel is not { } view) return false;
        if (!ReferenceEquals(view, displayedTextViewModel)) displayedTextViewModel = view;
        bool found = view.Find(backwards, restart); searchStatus.Text = string.IsNullOrEmpty(view.SearchText) ? "" : found ? "已找到" : "无结果";
        if (found)
        {
            PourAll();
            if (focusText) textContent.Focus();
            textContent.Select(view.MatchStart, view.MatchLength);
            textContent.ScrollToLine(Math.Max(0, view.Lines.Starts.TakeWhile(start => start <= view.MatchStart).Count() - 1));
            textContent.UpdateLayout();
            Rect matchRect = textContent.GetRectFromCharacterIndex(view.MatchStart);
            if (!matchRect.IsEmpty && textContent.IsDescendantOf(pageLayers))
            {
                Point location = textContent.TranslatePoint(new Point(0, matchRect.Top), pageLayers);
                double target = Math.Max(0, location.Y - Math.Max(0, (scroll.ViewportHeight - matchRect.Height) / 2));
                scroll.ScrollToVerticalOffset(target);
            }
        }
        return found;
    }
    private void RememberTextViewState() { if (displayedTextViewModel is { } view && textPanel.IsVisible) view.ScrollOffset = scroll.VerticalOffset; }
    internal async Task RunOcrAsync()
    {
        if (PreviewFormatRegistry.FormatOf(session.Current) != PreviewFormat.Image || session.Error is not null) return;
        string? path = session.Path;
        ResetOcrState();
        ocrActive = true; long request = ++ocrVersion; Guid record = session.Current.Id;
        ocrCancellation = new CancellationTokenSource(); CancellationToken token = ocrCancellation.Token;
        ocrLayer.Visibility = Visibility.Visible; ocrText.Clear(); ocrText.Visibility = Visibility.Collapsed;
        ocrStatus.Text = "正在使用 Windows 本地识别引擎定位图片文字…";
        ocrCopy.IsEnabled = ocrCopyAll.IsEnabled = ocrSelectAll.IsEnabled = false; ocrToggle.IsEnabled = false;
        zoomControls.Visibility = Visibility.Visible;
        try
        {
            if (path is null) throw new PreviewException("MissingFile", "图片文件已移动或删除，无法提取文字。");
            ImageOcrResult result = await ocrService.RecognizeAsync(path, token);
            if (token.IsCancellationRequested || closing || request != ocrVersion || session.Current.Id != record) return;
            ocrAllText = result.Text;
            ocrSummary = result.Text.Length == 0
                ? $"未在图片中识别到文字 · {result.LanguageTag}"
                : result.WordRegions.Count > 0
                    ? $"拖动鼠标框选图片文字 · 已定位 {result.WordRegions.Count} 处 · {result.LanguageTag} · {result.Duration.TotalMilliseconds:F0} ms" + (result.Downscaled ? " · 大图已缩小后识别" : "")
                    : $"已识别文字，但当前引擎未返回文字位置 · {result.LanguageTag}";
            ocrStatus.Text = ocrSummary;
            ocrCopyAll.IsEnabled = result.Text.Length > 0;
            ocrSelectAll.IsEnabled = result.WordRegions.Count > 0;
            ocrSelection.SetWords(result.WordRegions, GetOcrImageBounds);
            if (result.Text.Length > 0 && result.WordRegions.Count == 0)
            {
                ocrSelectedText = result.Text; ocrText.Text = result.Text; ocrText.Visibility = Visibility.Visible; ocrCopy.IsEnabled = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (PreviewException error)
        {
            if (!token.IsCancellationRequested && !closing && request == ocrVersion && session.Current.Id == record)
                ocrStatus.Text = error.Message;
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && !closing && request == ocrVersion && session.Current.Id == record)
                ocrStatus.Text = "文字提取没有完成，请重试。";
        }
        finally
        {
            if (request == ocrVersion) ocrToggle.IsEnabled = true;
        }
    }
    private void CopyOcrText()
    {
        if (ocrSelectedText.Length == 0) return;
        ocrStatus.Text = ocrClipboard.TrySetText(ocrSelectedText) ? "所选文字已复制。" : "剪贴板正被其他程序占用，请稍后重试。";
    }
    private void CopyAllOcrText()
    {
        if (ocrAllText.Length == 0) return;
        ocrStatus.Text = ocrClipboard.TrySetText(ocrAllText) ? "全部识别文字已复制。" : "剪贴板正被其他程序占用，请稍后重试。";
    }
    private void OnOcrSelectionChanged(string text)
    {
        ocrSelectedText = text;
        ocrText.Text = text;
        ocrText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ocrCopy.IsEnabled = text.Length > 0;
        if (!ocrActive) return;
        ocrStatus.Text = text.Length > 0 ? $"已选中 {ocrSelection.SelectedCount} 处文字 · 可按 Ctrl+C 复制" : ocrSummary;
    }
    private Rect GetOcrImageBounds()
    {
        if (image.Source is not { } source || image.ActualWidth <= 0 || image.ActualHeight <= 0 || source.Width <= 0 || source.Height <= 0)
            return Rect.Empty;
        Point origin = image.TranslatePoint(new Point(0, 0), ocrSelection);
        double scale = Math.Min(image.ActualWidth / source.Width, image.ActualHeight / source.Height);
        double width = source.Width * scale, height = source.Height * scale;
        return new Rect(origin.X + (image.ActualWidth - width) / 2, origin.Y + (image.ActualHeight - height) / 2, width, height);
    }
    private Rect BoundsInWindow(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return Rect.Empty;
        try { return element.TransformToAncestor(this).TransformBounds(new Rect(element.RenderSize)); }
        catch (InvalidOperationException) { return Rect.Empty; }
    }
    private void CloseOcr() { ResetOcrState(); Update(); }
    private void ResetOcrState()
    {
        ocrVersion++; ocrCancellation?.Cancel(); ocrCancellation?.Dispose(); ocrCancellation = null;
        ocrActive = false; ocrAllText = ocrSelectedText = ocrSummary = ""; ocrSelection.Clear();
        ocrLayer.Visibility = Visibility.Collapsed; ocrText.Clear(); ocrCopy.IsEnabled = ocrCopyAll.IsEnabled = ocrSelectAll.IsEnabled = false; ocrToggle.IsEnabled = true;
    }
    private void Update()
    {
        using var timing = PreviewMetrics.Measure("bitmap-submit");
        if (closing || holding) return;
        if (TurnsFirst()) return;
        if (lastRecordIndex != session.Index) { ResetOcrState(); lastRecordIndex = session.Index; visualZoom = 1; zoomTimer.Stop(); RecordChanged?.Invoke(session.Current); }
        title.Text = session.Current.Kind == ClipKind.File && session.Path is { } path ? Path.GetFileName(path) : session.Current.DisplayTitle;
        icon.Item = session.Current; icon.SetResourceReference(RecordTypeIcon.PaletteProperty, "TextBrush");
        back.IsEnabled = session.Count > 0 && session.Page > 0; next.IsEnabled = session.Count > 0 && (!session.CountFinal || session.Page < session.Count - 1);
        bool textMode = session.Error is null && PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Text;
        bool sheetMode = session.Error is null && PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Spreadsheet;
        bool imageMode = session.Error is null && PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Image;
        Visibility unused = Fits ? Visibility.Collapsed : Visibility.Hidden; if (Fits) { pages.Width = double.NaN; pages.Margin = new(8, 0, 8, 0); pages.Visibility = session.Error is null ? Visibility.Visible : unused; title.Text = string.Join(" ", title.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); }
        ocrToggle.Visibility = imageMode ? Visibility.Visible : unused;
        zoomControls.Visibility = session.Error is null && !textMode && !sheetMode && PreviewFormatRegistry.Supports(session.Current) ? Visibility.Visible : Visibility.Collapsed;
        zoomLabel.Text = $"{visualZoom:P0}";
        searchToggle.Visibility = wrapToggle.Visibility = linesToggle.Visibility = textMode ? Visibility.Visible : unused;
        back.Visibility = next.Visibility = textMode || Fits && (imageMode || session.Error is not null) ? unused : Visibility.Visible;
        if (!textMode) searchPanel.Visibility = Visibility.Collapsed;
        if (!session.Loading) pages.Text = session.Error is not null ? "— / —" : session.PresentedSpreadsheet is { } table ? $"{table.SheetIndex + 1} / {table.SheetCount} 工作表" : session.PresentedText is { } textResult ? textResult.IsFile && textResult.IsLarge ? $"第 {textResult.SegmentIndex + 1} 段" : textResult.IsFile || Fits ? "文本" : "文字" :
            session.Presented is { } shown ? PreviewFormatRegistry.FormatOf(session.Current) == PreviewFormat.Image ? "图片" : session.CountFinal ? $"第 {shown.Page + 1} / {session.Count} 页" : $"第 {shown.Page + 1} 页" : "— / —";
        loading.Visibility = session.Loading ? Visibility.Visible : Visibility.Collapsed;
        loadingText.Text = session.LoadingStatus;
        if (session.Loading) { previousSegment.IsEnabled = false; nextSegment.IsEnabled = false; }
        skeleton.Visibility = displayed is null && displayedText is null && displayedSpreadsheet is null && session.Loading ? Visibility.Visible : Visibility.Collapsed;
        errorLayer.Visibility = session.Error is null ? Visibility.Collapsed : Visibility.Visible;
        errorText.Text = session.Error?.Message ?? ""; retry.Visibility = session.Error?.Code == "Unsupported" ? Visibility.Collapsed : Visibility.Visible;
        if (Fits && session.Error is { } problem) ExplainError(problem.Code, problem.Message);
        fileLocation.Text = ActionPath is { } location ? "文件位置：" + location : "";
        fileLocation.Visibility = session.Error is not null && fileLocation.Text.Length > 0 && (!Fits || session.Error.Code == "MissingFile") ? Visibility.Visible : Visibility.Collapsed;
        warnings.Text = session.PresentedSpreadsheet is { } sh ? "近似预览" + (sh.Truncated ? " · 仅显示前 500 行 / 50 列" : "") + (sh.MissingFormulaCache ? " · 部分公式结果未保存" : "") + (sh.HasUnsupportedLayout ? " · 部分排版未还原" : "") : session.Presented?.IsApproximate == true ? "近似预览" + (session.Presented.Warnings?.Length > 0 ? " · " + string.Join("、", session.Presented.Warnings) : "") : "";
        warnings.Visibility = session.Error is null && !session.Loading && warnings.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (session.Error is not null && !session.Loading) Fit();
        if (session.Error is not null || (session.Loading && session.Presented?.Quality != PreviewQuality.Thumbnail)) return;
        if (session.PresentedSpreadsheet is { } sheet) {
            if (ReferenceEquals(displayedSpreadsheet, sheet)) return;
            displayedSpreadsheet = sheet; displayedText = null; displayedTextViewModel = null; displayed = null;
            image.Source = previous.Source = null; image.Visibility = Visibility.Collapsed; textPanel.Visibility = Visibility.Collapsed;
            scroll.Visibility = Visibility.Collapsed; spreadsheet.ItemsSource = sheet.Rows; spreadsheet.Visibility = Visibility.Visible;
            title.Text = Path.GetFileName(session.Path) + " · " + sheet.SheetName;
            Fit(); FadeContent(spreadsheet, "spreadsheet-content");
            return;
        }
        spreadsheet.Visibility = Visibility.Collapsed; scroll.Visibility = Visibility.Visible;
        if (session.PresentedText is { } text) {
            if (ReferenceEquals(displayedText, text) && ReferenceEquals(displayedTextViewModel, session.PresentedTextViewModel)) return;
            scroll.CancelWheelMotion(); image.Visibility = Visibility.Collapsed; image.Source = previous.Source = null; displayed = null; displayedSpreadsheet = null;
            displayedTextViewModel = session.PresentedTextViewModel; PourText(text.Text); textContent.Visibility = textPanel.Visibility = Visibility.Visible; displayedText = text;
            textNotice.Text = text.Notice.Length > 0 ? text.Notice : text.Truncated ? "文字较长，快速预览仅显示当前安全范围；原记录内容完整保留。" : text.Text.Length == 0 ? (text.IsFile ? "文件为空。" : "这条文字记录没有内容。") : "";
            textNotice.Visibility = textNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            previousSegment.IsEnabled = text.HasPrevious; nextSegment.IsEnabled = text.HasNext;
            segmentControls.Visibility = text.IsLarge ? Visibility.Visible : Visibility.Collapsed;
            if (displayedTextViewModel is { } view) { ApplyTextOptions(view); UpdateTextButtonState(view); updatingSearch = true; previewSearch.Text = view.SearchText; updatingSearch = false; }
            Dispatcher.BeginInvoke(new Action(() => { double back = displayedTextViewModel?.ScrollOffset ?? 0; if (back > 0) PourAll(); scroll.ScrollToVerticalOffset(back); }), DispatcherPriority.Loaded);
            Fit(); FadeContent(textPanel, "text-content");
            return;
        }
        if (session.Presented is not { } page || ReferenceEquals(displayed, page)) return;
        // Only the content changes. Hold the last decoded frame until a valid new page arrives.
        scroll.CancelWheelMotion(); bool changedPage = displayed is null || displayed.DocumentId != page.DocumentId || displayed.Page != page.Page;
        previous.Source = image.Source; image.Source = page.Image; displayed = page; Know(page);
        image.Width = previous.Width = PictureWidth() * visualZoom;
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        if (changedPage) scroll.ScrollToTop();
        displayedText = null; displayedTextViewModel = null; displayedSpreadsheet = null; textPanel.Visibility = Visibility.Collapsed; PourText(""); image.Visibility = Visibility.Visible; Fit();
        image.Opacity = 0;
        // On the way in the content is part of the picture and does not fade in once more.
        if (!MotionPolicy.Allows(MotionDomain.Overlay) || flight is { Landed: false } || glide is { Covering: true }) { MotionDriver.Current.Cancel(image, "image-content"); image.Opacity = 1; previous.Source = null; }
        else MotionDriver.Current.Animate(image, "image-content", 0, 1, MotionTokens.Selection, value => image.Opacity = value,
            () => { if (ReferenceEquals(displayed, page)) previous.Source = null; });
    }
    private void FadeContent(UIElement element, string channel)
    {
        MotionDriver.Current.Cancel(element, channel);
        if (!MotionPolicy.Allows(MotionDomain.Overlay) || flight is { Landed: false } || glide is { Covering: true }) { element.Opacity = 1; return; }
        element.Opacity = .18;
        MotionDriver.Current.Animate(element, channel, element.Opacity, 1, MotionTokens.Selection, value => element.Opacity = value);
    }
    private void ApplyTextOptions(TextPreviewViewModel view)
    {
        textContent.FontFamily = view.Result.Monospace ? new FontFamily("Cascadia Mono, Consolas") : new FontFamily("Segoe UI Variable Text, Segoe UI");
        lineNumbers.FontFamily = textContent.FontFamily;
        textContent.TextWrapping = view.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        scroll.HorizontalScrollBarVisibility = view.WordWrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ShowLineNumbers(view.Lines.Numbers(view.Result.FirstLineNumber)); lineNumbers.Visibility = view.ShowLineNumbers ? Visibility.Visible : Visibility.Collapsed;
    }
    private void UpdateTextButtonState(TextPreviewViewModel view)
    {
        wrapToggle.Opacity = view.WordWrap ? 1 : .55; linesToggle.Opacity = view.ShowLineNumbers ? 1 : .55;
        wrapToggle.ToolTip = view.WordWrap ? "自动换行：已开启" : "自动换行：已关闭";
        linesToggle.ToolTip = view.ShowLineNumbers ? "行号：已显示" : "行号：已隐藏";
    }
    private void Reveal()
    {
        string? path = ActionPath;
        if (path is null) return;
        try { var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true }; start.Arguments = "/select,\"" + Path.GetFullPath(path).Replace("\"", "") + "\""; Process.Start(start); }
        catch { errorText.Text = "无法在资源管理器中定位此路径。"; if (Fits) ExplainError("MissingFile", errorText.Text); errorLayer.Visibility = Visibility.Visible; }
    }
    private void OpenDefault() {
        if (ActionPath is not { } path || (!File.Exists(path) && !Directory.Exists(path))) { errorText.Text = "文件已移动或删除，无法打开。"; if (Fits) ExplainError("MissingFile", errorText.Text); errorLayer.Visibility = Visibility.Visible; return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { errorText.Text = "默认应用无法打开此文件。"; if (Fits) ExplainError("NoApp", errorText.Text); errorLayer.Visibility = Visibility.Visible; }
    }
    private void AnimateCard(bool opening, Action? completed = null)
    {
        double opacity = opening ? 1 : 0;
        double scale = opening ? 1 : MotionTokens.PreviewScale;
        double shift = opening ? 0 : MotionTokens.PreviewOffset;
        double scaleX = scale, scaleY = scale, shiftX = 0;
        if (MotionPolicy.Allows(MotionDomain.Overlay) && RowPose() is { } pose)
        {
            bool fresh = opening && !MotionDriver.Current.HasChannels(card) && card.Opacity == 0;
            // Moving the origin is invisible only while the card is hidden or at rest.
            if (fresh || !opening && !MotionDriver.Current.HasChannels(card)) card.RenderTransformOrigin = new Point();
            if (fresh) { cardScale.ScaleX = pose.ScaleX; cardScale.ScaleY = pose.ScaleY; cardShift.X = pose.X; cardShift.Y = pose.Y; }
            if (!opening && card.RenderTransformOrigin == new Point()) (scaleX, scaleY, shiftX, shift) = pose;
        }
        if (!MotionPolicy.Allows(MotionDomain.Overlay))
        {
            MotionDriver.Current.Cancel(card);
            TransitionCache.End(card);
            card.Opacity = opacity; cardScale.ScaleX = cardScale.ScaleY = scale; cardShift.X = 0; cardShift.Y = shift;
            completed?.Invoke();
            return;
        }
        MotionSpec spec = opening ? MotionTokens.Preview : MotionTokens.PreviewExit;
        // Compose the card from one bitmap while it moves; the settled card renders live.
        TransitionCache.Begin(card);
        void Settled() { if (!MotionDriver.Current.HasChannels(card)) TransitionCache.End(card); }
        MotionDriver.Current.Animate(card, "preview-scale-x", cardScale.ScaleX, scaleX, spec, value => cardScale.ScaleX = value, Settled);
        MotionDriver.Current.Animate(card, "preview-scale-y", cardScale.ScaleY, scaleY, spec, value => cardScale.ScaleY = value, Settled);
        if (cardShift.X != shiftX || MotionDriver.Current.HasChannel(card, "preview-shift-x"))
            MotionDriver.Current.Animate(card, "preview-shift-x", cardShift.X, shiftX, spec, value => cardShift.X = value, Settled);
        MotionDriver.Current.Animate(card, "preview-shift", cardShift.Y, shift, spec, value => cardShift.Y = value, Settled);
        MotionDriver.Current.Animate(card, "preview-opacity", card.Opacity, opacity, spec, value => card.Opacity = value,
            () => { Settled(); completed?.Invoke(); });
    }
    private void ReverseClose()
    {
        if (!closing || finishedClose) return;
        closing = false;
        closeTransitionVersion++;
        Update();
        if (flight is not null) flight.Return(); else AnimateCard(true);
        Focus();
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (finishedClose) return;
        e.Cancel = true; if (closing) return;
        // Callers awaiting Cleanup after requesting Close must also await the exit
        // animation and Closed event, not observe the initial CompletedTask.
        Cleanup = closedAndReleased.Task;
        closing = true; ResetOcrState();
        int version = ++closeTransitionVersion;
        // A card closed before it has moved finishes at once, while the window is still answering this event and may not close.
        bool answering = true;
        holding = false; glide?.Leave();
        if (flight is not null) { flight.Close(Finish); return; }
        AnimateCard(false, () => { if (answering) Dispatcher.BeginInvoke(Finish); else Finish(); });
        answering = false;
        void Finish()
        {
            if (!closing || version != closeTransitionVersion) return;
            session.Cancel(); finishedClose = true; Close();
        }
    }
    private async Task FinishReleaseAsync()
    {
        try { await ReleaseAsync(); closedAndReleased.TrySetResult(true); }
        catch (Exception error) { closedAndReleased.TrySetException(error); throw; }
    }
    private async Task ReleaseAsync() { try { await PendingOcr; } catch (OperationCanceledException) { } await session.DisposeAsync(); displayed = null; displayedText = null; if (ownsCache) cache.Dispose(); }
    internal async Task CloseAndReleaseAsync()
    {
        flight?.Dispose(); MotionDriver.Current.Cancel(card); session.Cancel(); closing = finishedClose = true; Close(); await Cleanup;
    }
}
