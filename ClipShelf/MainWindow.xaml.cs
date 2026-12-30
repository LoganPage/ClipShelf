using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ClipShelf;

public partial class MainWindow : Window
{
    internal bool SuppressApplicationShutdownForDiagnostics { get; set; }
    public HistoryStore Store { get; }
    public WindowsIntegration? Integration { get; private set; }
    private readonly bool demo;
    private readonly WindowAppearance windowAppearance;
    internal WindowAppearanceStatus NativeAppearanceStatus => windowAppearance.LastStatus;
    internal bool BackdropActive => windowAppearance.BackdropActive;
    private Forms.NotifyIcon? tray;
    private List<ClipItem> visible = new();
    private readonly ObservableCollection<ClipItem> displayed = new();
    private readonly VisibleRowLayoutTransition rowLayoutTransition = new();
    private ScrollViewer? historyScroll;
    internal ScrollViewer? HistoryScroll => historyScroll ??= Descendant<ScrollViewer>(HistoryList);
    private CancellationTokenSource? searchCancellation;
    internal Task PendingSearch { get; private set; } = Task.CompletedTask;
    private bool refreshPending, refreshQueued, resetScroll, suppressViewportCompensation, resetFilterContainers;
    private int rangeStart = -1, rangeEnd = -1;
    private double RowHeight => RuntimeFeatureSwitches.PanelLayout ? PanelRowHeight : 74;
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool dragRendering;
    private bool typeFilterAnimationActive, typeFilterResizePending;
    private int typeFilterAnimationVersion;
    private int settingsTransitionVersion;
    private bool settingsClosing;
    private readonly FrameClock dragClock = new();
    private bool quitting, refreshing, dragging, pointerDown, suppressDragRelease;
    private Point downPoint;
    private int anchor = -1, downIndex = -1;
    private int dragReleaseVersion;
    private long interactionVersion;
    private sealed record RangeSelectionBase(IReadOnlyList<Guid> Order, HashSet<Guid> Ids);
    private RangeSelectionBase? dragBaseSelection, keyboardRangeBase, cachedRangeBase;
    private readonly List<Guid> selectionOrder = new();
    private readonly List<ClipItem> badgedItems = new();
    private readonly Dictionary<ClipItem, int> nextBadgeOrders = new();
    private bool updatingSelectionOrder, selectionChangedDuringOrderUpdate;
    private Guid? focusedId, anchorId;
    private IInputElement? settingsReturnFocus;
    private PreviewWindow? preview;
    private readonly PreviewCacheService previewCache = new();
    private static readonly int showMessage = RegisterWindowMessage("ClipShelf.Windows.Show");
    private static readonly int quitMessage = RegisterWindowMessage("ClipShelf.Windows.Quit");
    public MainWindow(HistoryStore store, bool demo = false)
    {
        Store = store; this.demo = demo;
        // Predict the backdrop so the first frame already uses the matching palette;
        // WindowAppearance confirms or corrects it once the window has a handle.
        ThemeManager.Translucent = WindowBackdrop.Available;
        ThemeManager.Apply(store.Settings);
        InitializeComponent();
        Title = RuntimeFeatureSwitches.OpenLabOnStart
            ? $"ClipShelf {WindowsUpdateService.CurrentVersion} dev"
            : $"ClipShelf {WindowsUpdateService.CurrentVersion}";
        Topmost = store.Settings.AlwaysOnTop;
        FocusCuePolicy.SetIsEnabled(this, true);
        windowAppearance = new WindowAppearance(this, backdrop: true);
        windowAppearance.BackdropChanged += () => ApplyBackdropLook(windowAppearance.BackdropActive);
        ApplyBackdropLook(ThemeManager.Translucent);
        InitializeGlassLayout();
        InitializePanelLayout();
        HistoryList.ItemsSource = displayed;
        InitializeHistoryInteraction();
        InitializeFolderFilter();
        InitializeDayChange();
        InitializeFloatingHeader();
        // Start compact; resizing remains available for the current run. Existing
        // persisted dimensions are retained for compatibility, not startup sizing.
        Width = Math.Min(RuntimeFeatureSwitches.PanelLayout ? PanelWidth : AppSettings.DefaultWindowWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Min(RuntimeFeatureSwitches.PanelLayout ? PanelHeight : AppSettings.DefaultWindowHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        UpdateIcon();
        store.Changed += StoreChanged;
        toastTimer.Tick += (_, _) => EndToast();
        InitializeEdgeDock();
        SourceInitialized += (_, _) => { InitializeNative(); RestoreSavedPosition(); RestoreEdgeDock(); };
        Closing += OnClosing;
        SystemEvents.UserPreferenceChanged += SystemAppearanceChanged;
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(() => {
            if (quitting || SettingsContent.Content is not null) return;
            SettingsContent.Content = new SettingsPanel(this);
            Dispatcher.BeginInvoke(PrewarmSettingsLayout, DispatcherPriority.ContextIdle);
        }, DispatcherPriority.ContextIdle);
        UpdateTypeFilterButtons();
        RefreshFolderFilterUi();
        UpdateAlwaysOnTopButton(animate: false);
        Loaded += (_, _) => PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
        TypeFilterBar.SizeChanged += (_, _) =>
        {
            if (typeFilterAnimationActive) typeFilterResizePending = true;
            else PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
        };
        Refresh();
    }
    private void InitializeNative()
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(MessageHook);
        if (!demo) ConnectIntegration();
        else return;
        InitializeTray();
    }
    private void RestoreSavedPosition()
    {
        if (demo || Store.Settings.WindowLeft is not double savedLeft || Store.Settings.WindowTop is not double savedTop) return;
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out NativeRect current)) return;
        var workAreas = Forms.Screen.AllScreens.Select(screen => new Rect(screen.WorkingArea.Left, screen.WorkingArea.Top,
            screen.WorkingArea.Width, screen.WorkingArea.Height)).ToArray();
        if (!WindowPositionPolicy.IsReachable(savedLeft, savedTop, Math.Max(1, current.Right - current.Left), workAreas)) return;
        // CenterScreen has already selected a safe initial monitor by SourceInitialized; this final native move
        // overrides only the position and leaves the deliberately fixed startup size untouched.
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(savedLeft), (int)Math.Round(savedTop), 0, 0,
            0x0001 | 0x0004 | 0x0010); // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
    }

    internal void SaveWindowPosition()
    {
        if (demo) return;
        // A docked shelf may be collapsed off screen; persist its expanded position.
        if (edgeDock?.ShownWindowOrigin() is Point docked)
        { Store.Settings.WindowLeft = docked.X; Store.Settings.WindowTop = docked.Y; return; }
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (WindowState == WindowState.Normal && GetWindowRect(handle, out NativeRect current))
        {
            Store.Settings.WindowLeft = current.Left;
            Store.Settings.WindowTop = current.Top;
            return;
        }
        if (RestoreBounds.IsEmpty || !double.IsFinite(RestoreBounds.Left) || !double.IsFinite(RestoreBounds.Top)) return;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        Point device = target.TransformToDevice.Transform(new Point(RestoreBounds.Left, RestoreBounds.Top));
        Store.Settings.WindowLeft = device.X;
        Store.Settings.WindowTop = device.Y;
    }
    internal void ConnectIntegration(bool manageStartup = true)
    {
        Integration = new WindowsIntegration(this, Store, manageStartup);
        Integration.ShowRequested += ShowShelf; Integration.Status += ShowStatus;
        Integration.WatchedFoldersChanged += () => (SettingsContent.Content as SettingsPanel)?.RefreshWatchedFolders();
        AttachSyncCapture();
        if (Store.Settings.SyncEnabled) _ = ApplySyncPreferencesAsync();
        if (Store.Settings.PhoneLinkEnabled) _ = ApplyPhoneLinkAsync();
        if (Integration.LastHotKeyError is string error) ShowStatus(error);
    }
    private IntPtr MessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == showMessage) { ShowShelf(); handled = true; }
        else if (msg == quitMessage) { Quit(); handled = true; }
        else if (msg == 0x0021 && OnlyBringsForward(hwnd, lParam.ToInt64())) { handled = true; return 2; } // MA_ACTIVATEANDEAT
        else if (msg == 0x0021) activationClickPending = !RuntimeFeatureSwitches.PanelLayout && !IsActive && (lParam.ToInt64() & 0xffff) == 1 && ((lParam.ToInt64() >> 16) & 0xffff) == 0x0201; // Only client-area left-button activation. In the panel the first click does what it does in a window in use.
        else if (msg == 0x001C && wParam == IntPtr.Zero) HandleApplicationDeactivated();
        return IntPtr.Zero;
    }
    public static void SignalExistingInstance() => PostMessage(new IntPtr(0xffff), showMessage, IntPtr.Zero, IntPtr.Zero);
    public static void QuitExistingInstance() => PostMessage(new IntPtr(0xffff), quitMessage, IntPtr.Zero, IntPtr.Zero);
    public void ShowShelf()
    {
        CloseTrayContextMenu();
        interactionVersion++;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        bool docked = edgeDock?.IsDocked == true;
        IntPtr shelf = new WindowInteropHelper(this).Handle;
        if (docked && shelf != IntPtr.Zero) RememberReturnFocus(shelf);
        bool opening = !IsVisible;
        Show();
        if (opening && !docked) PlayPanelEntrance();
        // A collapsed, edge-docked shelf clears WS_EX_NOACTIVATE and slides back in before activation.
        edgeDock?.Reveal();
        Activate();
        // A docked shelf may be off screen and topmost; make sure it really takes the keyboard.
        if (docked && shelf != IntPtr.Zero) ForceForeground(shelf);
        if (Store.Settings.AlwaysOnTop || edgeDock?.IsDocked == true && !Store.Settings.EdgeDockPinned) Topmost = true;
        else { Topmost = true; Topmost = false; }
        RestoreHistoryFocus();
    }
    public void ApplyPreferences(bool appearanceOnly = false)
    {
        Store.SaveSettings(); ThemeManager.Apply(Store.Settings); windowAppearance.Refresh(); UpdateIcon();
        if (!Store.Settings.EdgeDockEnabled) edgeDock?.Undock();
        ApplyTopmost();
        if (!appearanceOnly) { Integration?.ApplySettings(); if (Store.Settings.SyncEnabled || Sync is not null) _ = ApplySyncPreferencesAsync(); }
        RefreshFolderFilterUi();
        if (!appearanceOnly) Refresh();
        UpdateAlwaysOnTopButton(animate: false);
        UpdateActions();
    }
    private void SystemAppearanceChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() => { ThemeManager.Apply(Store.Settings); windowAppearance.Refresh(); });
    public void UpdateIcon() { var icon = ThemeManager.Icon(Store.Settings.AppIcon); if (!ReferenceEquals(AppImage.Source, icon)) { AppImage.Source = icon; Icon = icon; } }
    private void StoreChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(StoreChanged); return; }
        refreshPending = true;
        if (pointerDown || dragging || refreshQueued || quitting) return;
        refreshQueued = true;
        Dispatcher.BeginInvoke(() => { refreshQueued = false; if (!pointerDown && !dragging && refreshPending && !quitting) Refresh(); }, DispatcherPriority.Background);
    }
    public void Refresh()
    {
        if (HistoryList is null) return;
        if (pointerDown || dragging) { refreshPending = true; return; }
        refreshPending = false;
        searchCancellation?.Cancel(); searchCancellation?.Dispose(); searchCancellation = null;
        string query = SearchBox.Text;
        string typeFilter = HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter);
        var folderOptions = CurrentFolderOptions();
        HistoryFolderFilter.ApplySourceFolderLabels(Store.Items, folderOptions);
        var activeFolderKeys = ActiveFolderFilterKeys(folderOptions);
        RefreshFolderFilterUi();
        if (string.IsNullOrWhiteSpace(query))
        {
            var matched = activeFolderKeys.Count == 0
                ? HistoryTypeFilter.Filter(Store.Items, typeFilter)
                : Store.Items.Where(item => HistoryTypeFilter.Matches(item, typeFilter)
                    && HistoryFolderFilter.Matches(item, activeFolderKeys, folderOptions)).ToList();
            ApplyVisible(matched, query);
            PendingSearch = Task.CompletedTask;
            return;
        }
        searchCancellation = new CancellationTokenSource();
        PendingSearch = SearchAsync(Store.Items.ToArray(), query, typeFilter, activeFolderKeys, folderOptions, searchCancellation.Token);
    }
    private async Task SearchAsync(ClipItem[] snapshot, string query, string typeFilter,
        IReadOnlyList<string> activeFolderKeys, IReadOnlyList<HistoryFolderFilter.FolderOption> folderOptions, CancellationToken cancellation)
    {
        try
        {
            // A short, cancellable coalescing window avoids indexing each intermediate keystroke.
            await Task.Delay(60, cancellation);
            var work = Task.Run(() => SearchMatcher.Filter(snapshot, query, cancellation,
                item => HistoryTypeFilter.Matches(item, typeFilter)
                    && HistoryFolderFilter.Matches(item, activeFolderKeys, folderOptions)), cancellation);
            _ = ShowSearchProgressAsync(work, cancellation);
            var matches = await work;
            if (cancellation.IsCancellationRequested || quitting) return;
            if (pointerDown || dragging) { refreshPending = true; return; }
            ApplyVisible(matches, query);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Trace.TraceError("Search failed: {0}", ex.GetType().Name); if (!cancellation.IsCancellationRequested) ShowStatus("搜索暂时没有完成，请重试。"); }
    }
    private async Task ShowSearchProgressAsync(Task work, CancellationToken cancellation)
    {
        await Task.WhenAny(work, Task.Delay(180, cancellation));
        if (!work.IsCompleted && !cancellation.IsCancellationRequested && !quitting) ShowStatus("正在搜索…");
    }
    private void ApplyVisible(List<ClipItem> next, string query)
    {
        HistoryList.CancelWheelMotion();
        var rowMotion = rowLayoutTransition.Capture(HistoryList,
            enabled: !pointerDown && !dragging && !HistoryList.IsWheelAnimating);
        bool typeFilterChange = resetFilterContainers;
        bool keepViewportOffset = suppressViewportCompensation;
        suppressViewportCompensation = false;
        var selected = HistoryList.SelectedItems.Cast<ClipItem>().Select(x => x.Id).ToHashSet();
        int previousFocus = focusedId is Guid focusId ? visible.FindIndex(item => item.Id == focusId) : -1;
        bool hadRowFocus = IsHistoryContentOrigin(Keyboard.FocusedElement as DependencyObject);
        var scroll = HistoryScroll;
        double offset = scroll?.VerticalOffset ?? 0;
        int topIndex = Math.Clamp((int)(offset / RowHeight), 0, Math.Max(0, visible.Count - 1));
        Guid? topId = !keepViewportOffset && !resetScroll && visible.Count > 0 ? visible[topIndex].Id : null;
        refreshing = true;
        try
        {
            var wanted = next.Select(x => x.Id).ToHashSet();
            for (int i = displayed.Count - 1; i >= 0; i--) if (!wanted.Contains(displayed[i].Id)) displayed.RemoveAt(i);
            for (int i = 0; i < next.Count; i++)
            {
                if (i < displayed.Count && displayed[i].Id == next[i].Id) { if (!ReferenceEquals(displayed[i], next[i])) displayed[i] = next[i]; continue; }
                int oldIndex = -1;
                for (int j = i + 1; j < displayed.Count; j++) if (displayed[j].Id == next[i].Id) { oldIndex = j; break; }
                if (oldIndex >= 0) { displayed.Move(oldIndex, i); if (!ReferenceEquals(displayed[i], next[i])) displayed[i] = next[i]; }
                else displayed.Insert(i, next[i]);
            }
            visible = next;
            if (resetFilterContainers)
            {
                resetFilterContainers = false;
                HistoryList.ResetVirtualizedContainers();
            }
            updatingSelectionOrder = true;
            try
            {
                HistoryList.ReplaceSelection(visible.Where(x => selected.Contains(x.Id)).ToArray());
                selectionOrder.RemoveAll(id => !selected.Contains(id) || !wanted.Contains(id));
            }
            finally { updatingSelectionOrder = false; }
            ResetRangeCache();
            if (focusedId is Guid oldFocus && !wanted.Contains(oldFocus))
                focusedId = next.Count == 0 ? null : next[Math.Clamp(previousFocus, 0, next.Count - 1)].Id;
            if (anchorId is Guid oldAnchor && !wanted.Contains(oldAnchor)) anchorId = focusedId;
            anchor = anchorId is Guid currentAnchor ? next.FindIndex(item => item.Id == currentAnchor) : -1;
            if (keepViewportOffset)
                scroll?.ScrollToVerticalOffset(offset);
            else if (topId is Guid id && next.FindIndex(x => x.Id == id) is int newTop && newTop >= 0)
                scroll?.ScrollToVerticalOffset(newTop * RowHeight + offset % RowHeight);
            else if (resetScroll) scroll?.ScrollToTop();
            resetScroll = false;
        }
        finally { refreshing = false; }
        bool empty = visible.Count == 0;
        SetEmptyState(empty, animate: typeFilterChange);
        bool hasHistory = Store.Items.Count > 0;
        bool typeFiltered = HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter) != HistoryTypeFilter.All;
        bool folderFiltered = ActiveFolderFilterKeys(cachedFolderOptions).Count > 0;
        if (RuntimeFeatureSwitches.PanelLayout) { if (empty) ShowPanelEmpty(query); }
        else if (!hasHistory)
        {
            EmptyTitle.Text = "还没有历史记录";
            EmptyDetail.Text = "复制文本、文件或图片后，会显示在这里。";
        }
        else if (!string.IsNullOrWhiteSpace(query))
        {
            EmptyTitle.Text = "没有匹配的记录";
            EmptyDetail.Text = folderFiltered && typeFiltered ? "当前关键词、文件夹与类型筛选没有共同匹配的记录。"
                : folderFiltered ? "当前关键词与所选文件夹没有共同匹配的记录。"
                : typeFiltered ? "当前关键词与类型筛选没有共同匹配的记录。"
                : "换个关键词，试试文本、文件名或拼音。";
        }
        else if (HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter) == HistoryTypeFilter.Favorite)
        {
            EmptyTitle.Text = folderFiltered ? "所选来源没有收藏" : "还没有收藏";
            EmptyDetail.Text = "点记录上的星标即可收藏，收藏的记录会一直保留。";
        }
        else if (folderFiltered && typeFiltered)
        {
            EmptyTitle.Text = "所选文件夹下没有此类型的记录";
            EmptyDetail.Text = "切换类型到“全部”，或选择其他文件夹。";
        }
        else if (folderFiltered)
        {
            EmptyTitle.Text = "所选文件夹暂无记录";
            EmptyDetail.Text = "切换到“全部来源”，或等待该文件夹收录新内容。";
        }
        else
        {
            EmptyTitle.Text = "没有此类型的记录";
            EmptyDetail.Text = "切换到“全部”，或复制一条该类型的内容。";
        }
        UpdateActions();
        rowLayoutTransition.Play(HistoryList, rowMotion, crossfade: typeFilterChange);
        if (hadRowFocus && IsActive && !pointerDown && !dragging
            && SettingsOverlay.Visibility != Visibility.Visible) RestoreHistoryFocus(scrollIntoView: false);
    }
    internal bool ListTransitionStartPending => rowLayoutTransition.StartPending;
    private bool emptyStateShown;
    /// <summary>
    /// Shows the list panel or the empty-state message. On a type switch the two
    /// crossfade like the rows do: the whole panel, with the outgoing row copies
    /// inside it, fades against the message instead of one replacing the other.
    /// </summary>
    private void SetEmptyState(bool empty, bool animate)
    {
        const string channel = "empty-crossfade";
        var driver = MotionDriver.Current;
        bool changed = empty != emptyStateShown;
        emptyStateShown = empty;
        bool running = driver.HasChannel(HistoryBorder, channel) || driver.HasChannel(EmptyPanel, channel);
        if (!animate || !IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.ListLayout) || !changed && !running)
        {
            driver.Cancel(HistoryBorder, channel); driver.Cancel(EmptyPanel, channel);
            HistoryBorder.Opacity = 1; EmptyPanel.Opacity = 1;
            EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            HistoryBorder.Visibility = empty ? Visibility.Hidden : Visibility.Visible;
            if (empty) rowLayoutTransition.ClearExits(HistoryExitLayer);
            return;
        }
        if (!changed) return;
        if (!running) { HistoryBorder.Opacity = empty ? 1 : 0; EmptyPanel.Opacity = empty ? 0 : 1; }
        HistoryBorder.Visibility = Visibility.Visible;
        EmptyPanel.Visibility = Visibility.Visible;
        // The panel's own fade carries the outgoing rows; fading their copies as
        // well would empty the panel before it has faded.
        if (empty) rowLayoutTransition.HoldExits(HistoryExitLayer);
        void Settled()
        {
            if (driver.HasChannel(HistoryBorder, channel) || driver.HasChannel(EmptyPanel, channel)) return;
            HistoryBorder.Opacity = 1; EmptyPanel.Opacity = 1;
            EmptyPanel.Visibility = emptyStateShown ? Visibility.Visible : Visibility.Collapsed;
            HistoryBorder.Visibility = emptyStateShown ? Visibility.Hidden : Visibility.Visible;
            if (emptyStateShown) rowLayoutTransition.ClearExits(HistoryExitLayer);
        }
        driver.Animate(HistoryBorder, channel, HistoryBorder.Opacity, empty ? 0 : 1, MotionTokens.ListCrossfadeIn,
            value => HistoryBorder.Opacity = value, Settled);
        driver.Animate(EmptyPanel, channel, EmptyPanel.Opacity, empty ? 1 : 0, MotionTokens.ListCrossfadeIn,
            value => EmptyPanel.Opacity = value, Settled);
    }
    private List<ClipItem> Selected()
    {
        var selected = HistoryList.SelectedItems.Cast<ClipItem>().Select(item => item.Id).ToHashSet();
        return MultiSelectOrder.OrderSelected(visible, selected, selectionOrder, Store.Settings.MultiSelectOrder);
    }
    internal IReadOnlyList<ClipItem> OrderedSelection() => Selected();
    internal void RefreshSelectionPresentation() => UpdateActions();
    private RangeSelectionBase CaptureRangeSelectionBase()
    {
        var selected = HistoryList.SelectedItems.Cast<ClipItem>().Select(item => item.Id).ToHashSet();
        var orderedIds = MultiSelectOrder.OrderSelected(visible, selected, selectionOrder, MultiSelectOrder.Selection)
            .Select(item => item.Id).ToList();
        return new RangeSelectionBase(orderedIds, orderedIds.ToHashSet());
    }
    private void UpdateSelectionBadges()
    {
        if (HistoryList.SelectedItems.Count <= 1)
        {
            for (int i = 0; i < badgedItems.Count; i++) badgedItems[i].SelectionOrder = 0;
            badgedItems.Clear();
            return;
        }
        var ordered = Selected();
        nextBadgeOrders.Clear();
        if (ordered.Count > 1)
        {
            for (int i = 0; i < ordered.Count; i++) nextBadgeOrders[ordered[i]] = i + 1;
        }
        for (int i = 0; i < badgedItems.Count; i++)
        {
            var previous = badgedItems[i];
            if (!nextBadgeOrders.ContainsKey(previous)) previous.SelectionOrder = 0;
        }
        badgedItems.Clear();
        if (nextBadgeOrders.Count == 0) return;
        foreach (var (item, order) in nextBadgeOrders)
        {
            item.SelectionOrder = order;
            badgedItems.Add(item);
        }
    }
    internal IReadOnlyList<ClipItem> RowItems(ClipItem item) => new[] { item };
    private void UpdateActions()
    {
        UpdateSelectionBadges();
        int count = HistoryList.SelectedItems.Count;
        CopyButton.IsEnabled = PinButton.IsEnabled = DeleteButton.IsEnabled = count > 0;
        SelectionCountText.Text = $"已选 {count} 条";
        SelectionCountText.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Hidden;
        AutomationProperties.SetName(SelectionCountText, SelectionCountText.Text);
        string pinGesture = HistoryShortcutPolicy.IsReserved(Store.Settings.PinHotKey) ? "" : Store.Settings.PinHotKey;
        bool allPinned = count > 0 && HistoryList.SelectedItems.Cast<ClipItem>().All(item => item.IsPinned);
        PinButton.Tag = null;
        if (!RuntimeFeatureSwitches.PanelLayout) PinButton.SetResourceReference(ForegroundProperty, "TextBrush");
        foreach (var (button, verb, shortcut) in new[] { (CopyButton, "复制", KeyMap.Shown(Store.Settings, "Copy")), (PinButton, "置顶 / 取消置顶", pinGesture), (DeleteButton, "删除", KeyMap.Shown(Store.Settings, "Delete")) })
        {
            string action = count > 0 ? $"{verb}选中的 {count} 条记录" : $"{verb}选中记录";
            button.ToolTip = action + (string.IsNullOrEmpty(shortcut) ? "" : " · " + shortcut);
            AutomationProperties.SetName(button, action);
        }
        if (allPinned)
        {
            string action = $"取消置顶选中的 {count} 条记录";
            PinButton.ToolTip = action + (string.IsNullOrEmpty(pinGesture) ? "" : " · " + pinGesture);
            AutomationProperties.SetName(PinButton, action);
        }
        UndoDeleteButton.IsEnabled = Store.CanUndoDelete;
        UndoDeleteButton.ToolTip = Store.CanUndoDelete ? $"撤销最近一次删除 · Ctrl+Z（可撤销 {Store.UndoDeleteCount} 次）" : "没有可撤销的删除";
        AutomationProperties.SetName(UndoDeleteButton, "撤销最近一次删除");
        UpdatePanelRecordBar(count);
    }
    private void History_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectionChangedDuringOrderUpdate = true;
        if (!updatingSelectionOrder)
        {
            foreach (var removed in e.RemovedItems.OfType<ClipItem>()) selectionOrder.Remove(removed.Id);
            foreach (var added in e.AddedItems.OfType<ClipItem>())
                if (!selectionOrder.Contains(added.Id)) selectionOrder.Add(added.Id);
        }
        ResetRangeCache();
        if (!refreshing) UpdateActions();
    }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (HistoryList is null) return; ClearSelectionState(); suppressViewportCompensation = false; resetScroll = true; SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Refresh(); }
    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Clear(); RestoreHistoryFocus(); }
    private void TypeFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string requested }) return;
        string filter = HistoryTypeFilter.Normalize(requested);
        if (filter == Store.Settings.HistoryTypeFilter) return;
        int previousIndex = FilterIndex(Store.Settings.HistoryTypeFilter);
        // Whole-list crossfade: every visible row leaves a copy that fades out in
        // place while the new list fades in underneath; nothing moves.
        rowLayoutTransition.CaptureCrossfade(HistoryList, HistoryExitLayer, direction: FilterIndex(filter) - previousIndex);
        PrepareTypeFilterBorderTransition(filter);
        Store.Settings.HistoryTypeFilter = filter;
        // Writing the file can wait until the click has been shown.
        if (RuntimeFeatureSwitches.PanelLayout) Dispatcher.BeginInvoke(Store.SaveSettings, DispatcherPriority.Background); else Store.SaveSettings();
        UpdateTypeFilterButtons();
        suppressViewportCompensation = false;
        resetScroll = true;
        resetFilterContainers = true;
        Refresh();
        PositionTypeFilterSelection(animate: true, previousIndex: previousIndex);
    }
    private IEnumerable<Button> TypeFilterButtons() => new[] { FilterAllButton, FilterTextButton, FilterFileButton, FilterImageButton, FilterFavoriteButton };
    private void ClearTypeFilterBorderOverrides()
    {
        foreach (var button in TypeFilterButtons()) button.ClearValue(BorderBrushProperty);
    }
    private void PrepareTypeFilterBorderTransition(string filter)
    {
        ClearTypeFilterBorderOverrides();
        if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation) return;
        TypeFilterButtons().ElementAt(FilterIndex(filter)).SetValue(BorderBrushProperty, Brushes.Transparent);
    }
    private void UpdateTypeFilterButtons()
    {
        string selected = HistoryTypeFilter.Normalize(Store.Settings.HistoryTypeFilter);
        foreach (var (button, value, label) in new[] { (FilterAllButton, HistoryTypeFilter.All, "全部"), (FilterTextButton, HistoryTypeFilter.Text, "文本"),
            (FilterFileButton, HistoryTypeFilter.File, "文件"), (FilterImageButton, HistoryTypeFilter.Image, "图片"), (FilterFavoriteButton, HistoryTypeFilter.Favorite, "收藏") })
        {
            bool active = selected == value;
            button.Tag = active ? "Selected" : null;
            AutomationProperties.SetName(button, active ? $"{label}记录，已选择" : $"筛选{label}记录");
        }
    }
    private static int FilterIndex(string filter) => HistoryTypeFilter.Normalize(filter) switch
    {
        HistoryTypeFilter.Text => 1,
        HistoryTypeFilter.File => 2,
        HistoryTypeFilter.Image => 3,
        HistoryTypeFilter.Favorite => 4,
        _ => 0
    };
    private void PositionTypeFilterSelection(bool animate, int previousIndex)
    {
        if (TypeFilterSelection.RenderTransform is not TranslateTransform shift || TypeFilterBar.ActualWidth <= 0) return;
        ClearTypeFilterBorderOverrides();
        // Segments divide the bar's inner width; Glass draws a one-DIP rim around it.
        double width = Math.Max(0, TypeFilterBar.ActualWidth - TypeFilterBar.BorderThickness.Left - TypeFilterBar.BorderThickness.Right) / TypeFilterSegments.Columns;
        int targetIndex = FilterIndex(Store.Settings.HistoryTypeFilter);
        double targetLeft = targetIndex * width, targetRight = targetLeft + width;
        // Each edge is its own channel, so an interrupted move continues from the
        // presented, possibly stretched, shape.
        double currentLeft = shift.X;
        double currentRight = double.IsNaN(TypeFilterSelection.Width) ? currentLeft + width : currentLeft + TypeFilterSelection.Width;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        if (!animate || !IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.SharedIndicator))
        {
            MotionDriver.Current.Cancel(TypeFilterSelection);
            indicatorLeft = targetLeft; indicatorRight = targetRight; ApplyTypeFilterIndicator();
            typeFilterAnimationActive = false;
            typeFilterResizePending = false;
            return;
        }
        TypeFilterButtons().ElementAt(targetIndex).SetValue(BorderBrushProperty, Brushes.Transparent);
        int animationVersion = ++typeFilterAnimationVersion;
        typeFilterAnimationActive = true;
        // Stretch slide: the edge facing the destination leads on a quick
        // spring, the other edge follows on a slower one, so the surface reaches
        // out, then gathers back to one segment wide.
        bool movingRight = targetLeft > currentLeft;
        MotionSpec leftSpec = movingRight ? MotionTokens.IndicatorTrail : MotionTokens.IndicatorLead;
        MotionSpec rightSpec = movingRight ? MotionTokens.IndicatorLead : MotionTokens.IndicatorTrail;
        if (RuntimeFeatureSwitches.PanelLayout && width > 0)
        {
            double places = Math.Max(Math.Abs(targetLeft - currentLeft), Math.Abs(targetRight - currentRight)) / width; MotionSpec lead = MotionTokens.Glide(places, 26, width), trail = MotionTokens.Glide(places, 21, width);
            leftSpec = movingRight ? trail : lead; rightSpec = movingRight ? lead : trail;
        }
        indicatorLeft = currentLeft; indicatorRight = currentRight;
        void Settled()
        {
            if (animationVersion != typeFilterAnimationVersion || MotionDriver.Current.HasChannels(TypeFilterSelection)) return;
            ClearTypeFilterBorderOverrides();
            typeFilterAnimationActive = false;
            if (!typeFilterResizePending) return;
            typeFilterResizePending = false;
            PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
        }
        Func<double, double> leftSwing = value => value, rightSwing = leftSwing; if (RuntimeFeatureSwitches.PanelLayout) { leftSwing = MotionTokens.OneSwing(currentLeft, targetLeft); rightSwing = MotionTokens.OneSwing(currentRight, targetRight); }
        MotionDriver.Current.Animate(TypeFilterSelection, "filter-left", currentLeft, targetLeft, leftSpec,
            value => { indicatorLeft = leftSwing(value); ApplyTypeFilterIndicator(); }, Settled);
        MotionDriver.Current.Animate(TypeFilterSelection, "filter-right", currentRight, targetRight, rightSpec,
            value => { indicatorRight = rightSwing(value); ApplyTypeFilterIndicator(); }, Settled);
    }
    private double indicatorLeft, indicatorRight;
    private void ApplyTypeFilterIndicator()
    {
        if (TypeFilterSelection.RenderTransform is not TranslateTransform shift) return;
        // Width only re-measures this one decorative border; the bar's size
        // comes from the buttons, so nothing else is laid out again.
        // At an end of the bar there is nowhere to run to: there the block is pressed together and springs open.
        double inner = TypeFilterBar.ActualWidth - TypeFilterBar.BorderThickness.Left - TypeFilterBar.BorderThickness.Right; bool walled = RuntimeFeatureSwitches.PanelLayout && inner > 0;
        double left = walled ? Math.Max(0, indicatorLeft) : indicatorLeft, right = walled ? Math.Min(inner, indicatorRight) : indicatorRight;
        shift.X = left; TypeFilterSelection.Width = Math.Max(0, right - left);
        if (!RuntimeFeatureSwitches.PanelLayout) return;
        double each = Math.Max(1, (TypeFilterBar.ActualWidth - TypeFilterBar.BorderThickness.Left - TypeFilterBar.BorderThickness.Right) / TypeFilterSegments.Columns); int place = 0;
        foreach (var filter in TypeFilterButtons()) { double start = each * place++; FilterLabel.Cover(filter, Math.Clamp((Math.Min(indicatorRight, start + each) - Math.Max(indicatorLeft, start)) / each, 0, 1)); }
    }
    internal FrameworkElement? FilteredListAnimationTarget()
    {
        FrameworkElement? presenter = Descendant<ScrollContentPresenter>(HistoryList);
        if (CanOwnFilterAnimation(presenter)) return presenter;
        FrameworkElement? items = Descendant<ItemsPresenter>(HistoryList);
        return CanOwnFilterAnimation(items) ? items : null;
    }

    private static bool CanOwnFilterAnimation(FrameworkElement? element) => element is not null
        && (element.ReadLocalValue(RenderTransformProperty) == DependencyProperty.UnsetValue
            || element.RenderTransform is TranslateTransform);
    private void AlwaysOnTop_Click(object sender, RoutedEventArgs e)
    {
        Store.Settings.AlwaysOnTop = !Store.Settings.AlwaysOnTop;
        ApplyTopmost();
        Store.SaveSettings();
        UpdateAlwaysOnTopButton(animate: true);
    }
    private void UpdateAlwaysOnTopButton(bool animate)
    {
        if (AlwaysOnTopButton is null) return;
        AlwaysOnTopButton.Tag = Store.Settings.AlwaysOnTop ? "Selected" : null;
        AlwaysOnTopButton.ToolTip = Store.Settings.AlwaysOnTop ? "取消总在最前" : "总在最前";
        AutomationProperties.SetName(AlwaysOnTopButton, Store.Settings.AlwaysOnTop ? "总在最前，已开启" : "总在最前，已关闭");
        bool panel = RuntimeFeatureSwitches.PanelLayout;
        if (panel)
        {
            // Another sign there, which lies on the selection's blue while the window stays on top.
            ShowPanelSwitch(AlwaysOnTopButton, Store.Settings.AlwaysOnTop);
            return;
        }
        double target = Store.Settings.AlwaysOnTop ? 0 : 35;
        double current = AlwaysOnTopPinRotation.Angle;
        AlwaysOnTopPinRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        if (!animate || !IsLoaded || !IsVisible || !MotionPolicy.Allows(MotionDomain.MicroInteraction) || Math.Abs(current - target) < .01)
        { AlwaysOnTopPinRotation.Angle = target; return; }
        MotionDriver.Current.Animate(AlwaysOnTopButton, "pin-angle", current, target, MotionTokens.PinTurn,
            value => AlwaysOnTopPinRotation.Angle = value);
    }
    private async void Copy_Click(object sender, RoutedEventArgs e) => await CopyItems(Selected());
    private void TogglePinnedItems(IEnumerable<Guid> ids)
    {
        var targets = ids.ToHashSet();
        if (targets.Count == 0 || !Store.Items.Any(item => targets.Contains(item.Id))) return;
        suppressViewportCompensation = true;
        Store.TogglePinned(targets);
    }
    private void ToggleFavoriteItems(IEnumerable<Guid> ids)
    {
        var targets = ids.ToHashSet(); var items = Store.Items.Where(item => targets.Contains(item.Id)).ToArray();
        if (items.Length == 0) return;
        bool favorite = items.Any(item => !item.IsFavorite);
        suppressViewportCompensation = true;
        Store.ToggleFavorite(targets);
        if (favorite) Dispatcher.BeginInvoke(() => { foreach (var item in items) if (HistoryList.ItemContainerGenerator.ContainerFromItem(item) is { } row) PanelMotion.PopStar(row); }, DispatcherPriority.Loaded);
        ShowStatus(favorite ? "已收藏" : "已取消收藏，记录仍保留");
    }
    private void Pin_Click(object sender, RoutedEventArgs e) => TogglePinnedItems(Selected().Select(x => x.Id));
    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelection();
    private void DeleteSelection()
    {
        DeleteHistoryItems(Selected());
    }
    public void ClearHistory() { Integration?.CancelPendingCaptures(); WindowsIntegration.ClearPasteStaging(); Store.Clear(); UpdateActions(); }
    public void ConfirmClearHistory()
    {
        if (RuntimeFeatureSwitches.PanelLayout) { OpenSettingsPage("数据与清理"); (SettingsContent.Content as SettingsPanel)?.AskToClear(); return; }
        int favorites = Store.Items.Count(item => item.IsFavorite), leaving = Store.Items.Count - favorites;
        if (leaving == 0) { if (favorites > 0) ShowStatus("只剩收藏的记录，没有可清空的"); return; }
        if (MessageBox.Show(this, $"清空全部 {leaving} 条历史记录？\n此操作不能撤销；原始文件和截图将继续保留。" + (favorites > 0 ? $"\n{favorites} 条收藏的记录会留下。" : ""), "清空全部历史", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
        { ClearHistory(); ShowStatus("已清空全部历史记录"); }
    }
    internal async void RowAction_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: ClipItem item } button) return;
        switch (button.Tag as string) {
            case "Pin": TogglePinnedItems(new[] { item.Id }); break;
            case "Favorite": ToggleFavoriteItems(new[] { item.Id }); break;
            case "Delete": DeleteHistoryItems(new[] { item }); break;
            case "Copy": await CopyItems(RowItems(item)); break;
            case "Preview": PreviewRecord(item); break;
        }
    }
    private async Task CopyItems(IReadOnlyList<ClipItem> items)
    {
        if (items.Count == 0) return;
        if (Integration is null) { ShowStatus("界面预览模式"); return; }
        if (await Integration.CopyAsync(items)) ShowStatus(items.Count > 1 ? $"已复制 {items.Count} 条记录" : "已复制");
    }
    public void ShowStatus(string text)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ShowStatus(text)); return; }
        if (toastUndo is not null)
        {
            if (Integration?.LastHotKeyError is { } taken && taken == text)
            {
                // While a new one is being tried in the settings, the answer stands beside it there.
                if (SettingsOverlay.Visibility != Visibility.Visible) ShowProblem($"快捷键 {Store.Settings.GlobalHotKey} 已被占用", "更改", () => { problem = null; EndToast(); OpenSettingsPage("快捷键设置"); }, () => Integration?.LastHotKeyError is null);
                return;
            }
            ShowPanelToast(text); return;
        }
        ToastText.Text = text; ToastMotion.Show(Toast); toastTimer.Stop(); toastTimer.Start();
    }
    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        // Holding Ctrl/Shift generates ~30 Hz key-repeat events; bare modifiers never trigger commands.
        if (HistoryListBox.IsModifierKey(key)) return;
        if (key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt))
        {
            ToggleLabWindow();
            e.Handled = true;
            return;
        }
        var work = HandleHistoryKeyAsync(key, Keyboard.Modifiers,
            e.OriginalSource as DependencyObject ?? Keyboard.FocusedElement as DependencyObject);
        // Recognized asynchronous commands must stop routing before their first await.
        if (!work.IsCompleted) e.Handled = true;
        e.Handled |= await work;
    }
    private void MoveSelection(int delta, bool extend)
    {
        NavigateHistory(delta < 0 ? Key.Up : Key.Down, extend ? ModifierKeys.Shift : ModifierKeys.None);
    }
    private void ClearSelectionState()
    {
        updatingSelectionOrder = true;
        selectionChangedDuringOrderUpdate = false;
        try
        {
            selectionOrder.Clear();
            HistoryList.UnselectAll();
        }
        finally { updatingSelectionOrder = false; }
        if (!refreshing && !selectionChangedDuringOrderUpdate) UpdateSelectionBadges();
        ResetRangeCache(); keyboardRangeBase = null;
        anchor = -1; anchorId = focusedId = null;
    }
    private void CollapseSelection(int index)
    {
        if (index < 0 || index >= visible.Count) { ClearSelectionState(); return; }
        updatingSelectionOrder = true;
        selectionChangedDuringOrderUpdate = false;
        try
        {
            selectionOrder.Clear();
            selectionOrder.Add(visible[index].Id);
            HistoryList.ReplaceSelection(new[] { visible[index] });
        }
        finally { updatingSelectionOrder = false; }
        if (!refreshing && !selectionChangedDuringOrderUpdate) UpdateSelectionBadges();
        anchor = index; anchorId = focusedId = visible[index].Id;
    }
    private static T? Ancestor<T>(DependencyObject? child) where T : DependencyObject
    { while (child is not null) { if (child is T result) return result; child = child is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child); } return null; }
    private void History_MouseDown(object sender, MouseButtonEventArgs e)
    {
        suppressDragRelease = false;
        if (activationPointer) { pendingDeselectId = null; e.Handled = true; return; }
        if (Ancestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null) return;
        var container = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not ClipItem item) { ClearSelectionState(); HistoryList.Focus(); return; }
        int index = visible.IndexOf(item);
        if (index < 0) return;
        if (Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null) return;
        BeginRowPointer(index, e.GetPosition(HistoryList), Keyboard.Modifiers, activationPointer);
        FocusHistoryItem(index, scrollIntoView: false);
        // The outer surface exclusively owns this gesture. Capturing the ListBox
        // would also start WPF's native auto-selection/scroll timer, which can
        // collapse our range to one row between custom drag updates.
        if (!HistoryBorder.CaptureMouse()) EndDrag();
        e.Handled = true;
    }
    private void ApplyRowClick(int index, bool useModifiers)
    {
        ApplyRowSelection(index, useModifiers ? Keyboard.Modifiers : ModifierKeys.None);
    }
    private void History_MouseMove(object sender, MouseEventArgs e)
    {
        if (!pointerDown) return;
        if (e.LeftButton != MouseButtonState.Pressed || !HistoryBorder.IsMouseCaptured) { EndDrag(); return; }
        var point = e.GetPosition(HistoryList);
        if (!dragging && (point - downPoint).Length < 6) return;
        if (!dragging) { pendingDeselectId = null; dragging = PanelMotion.Holding = true; StartDragFrames(); UpdateDragSelection(point); }
        else if (RuntimeFeatureSwitches.NoDragRender) UpdateDragSelection(point);
        // Coalesce high-polling-rate mouse packets to the next display frame.
        e.Handled = true;
    }
    /// <summary>What the mouse does once it has moved far enough, for tests without a mouse.</summary>
    internal void StartDragForTest(Point point) { pendingDeselectId = null; dragging = PanelMotion.Holding = true; UpdateDragSelection(point); }
    internal void UpdateDragSelection(Point point)
    {
        var scroll = HistoryScroll;
        double offset = scroll?.VerticalOffset ?? 0;
        int index = Math.Clamp((int)Math.Floor((point.Y - ListTopInset + offset) / RowHeight), 0, Math.Max(0, visible.Count - 1));
        SelectDragged(index);
    }
    /// <summary>Every way a drag goes on passes here, so its direction is always the present one.</summary>
    private void SelectDragged(int index)
    {
        bool up = index < downIndex; if (up != dragsUp) { dragsUp = up; toastSelection = 0; }
        SelectRangeWithBase(downIndex, index, dragBaseSelection);
    }
    private void History_DragMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Captured input routes to the surface, not the child list. Preserve
        // immediate wheel scrolling during selection without starting inertia.
        if (e.Handled || !pointerDown || !HistoryBorder.IsMouseCaptured) return;
        pendingDeselectId = null;
        if (!HistoryList.HandleWheelDelta(e.Delta, directInput: true)) return;
        if (dragging) UpdateDragSelection(e.GetPosition(HistoryList));
        e.Handled = true;
    }
    private void StartDragFrames()
    {
        if (RuntimeFeatureSwitches.NoDragRender) return;
        if (dragRendering) return;
        dragRendering = true; dragClock.Start();
        CompositionTarget.Rendering += RenderDragFrame;
    }
    private void StopDragFrames()
    {
        if (!dragRendering) return;
        CompositionTarget.Rendering -= RenderDragFrame; dragRendering = false;
    }
    private void RenderDragFrame(object? sender, EventArgs e)
    {
        if (!dragClock.TryAdvance(e, out double elapsed)) return;
        if (!dragging || !IsVisible || !HistoryBorder.IsMouseCaptured || Mouse.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        AdvanceDragFrame(Mouse.GetPosition(HistoryList), Math.Clamp(elapsed, 0, .05));
    }
    private void AutoScrollDragAt(Point point)
        => AdvanceDragFrame(point, .03); // Deterministic input for isolated regression fixtures.
    internal void AdvanceDragFrame(Point point, double seconds)
    {
        if (!dragging) return;
        int direction = point.Y < ListTopInset + 30 ? -1 : point.Y > HistoryList.ActualHeight - ListBottomInset - 30 ? 1 : 0;
        double offset = direction == 0 ? HistoryScroll?.VerticalOffset ?? 0 : HistoryList.ScrollDragBy(direction * (22 / .03) * Math.Clamp(seconds, 0, .05));
        int index = Math.Clamp((int)Math.Floor((point.Y - ListTopInset + offset) / RowHeight), 0, Math.Max(0, visible.Count - 1));
        SelectDragged(index);
    }
    private void SelectRange(int start, int end)
    {
        SelectRangeWithBase(start, end, null);
    }
    private void SelectRangeWithBase(int start, int end, RangeSelectionBase? originalSelection)
    {
        if (visible.Count == 0) return;
        start = Math.Clamp(start, 0, visible.Count - 1); end = Math.Clamp(end, 0, visible.Count - 1);
        if (rangeStart == start && rangeEnd == end && ReferenceEquals(cachedRangeBase, originalSelection)) return;
        int first = Math.Min(start, end), last = Math.Max(start, end);
        // A moving endpoint normally changes one row. Do not rebuild/hash the
        // entire selected range for that row, especially during edge scrolling.
        updatingSelectionOrder = true;
        selectionChangedDuringOrderUpdate = false;
        try
        {
            if (rangeStart == start && ReferenceEquals(cachedRangeBase, originalSelection) && Math.Abs(rangeEnd - end) == 1)
            {
                int oldFirst = Math.Min(start, rangeEnd), oldLast = Math.Max(start, rangeEnd);
                int changedFirst = Math.Min(rangeEnd, end), changedLast = Math.Max(rangeEnd, end);
                for (int i = changedFirst; i <= changedLast; i++)
                {
                    bool before = i >= oldFirst && i <= oldLast, after = i >= first && i <= last;
                    if (before == after || originalSelection?.Ids.Contains(visible[i].Id) == true) continue;
                    if (after)
                    {
                        if (!selectionOrder.Contains(visible[i].Id)) selectionOrder.Add(visible[i].Id);
                        HistoryList.SelectedItems.Add(visible[i]);
                    }
                    else
                    {
                        selectionOrder.Remove(visible[i].Id);
                        HistoryList.SelectedItems.Remove(visible[i]);
                    }
                }
            }
            else
            {
                var nextOrder = MultiSelectOrder.BuildRangeOrder(visible, start, end, originalSelection?.Order);
                selectionOrder.Clear();
                selectionOrder.AddRange(nextOrder);
                HistoryList.ReplaceSelection(originalSelection is null ? visible.GetRange(first, last - first + 1)
                    : visible.Where((item, index) => (index >= first && index <= last) || originalSelection.Ids.Contains(item.Id)).ToArray());
            }
        }
        finally { updatingSelectionOrder = false; }
        if (!refreshing && !selectionChangedDuringOrderUpdate) UpdateSelectionBadges();
        rangeStart = start; rangeEnd = end; cachedRangeBase = originalSelection;
        anchor = start; anchorId = visible[start].Id; focusedId = visible[end].Id;
    }
    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); if (child is T found) return found; if (Descendant<T>(child) is T nested) return nested; } return null; }
    private void History_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (CompleteRowPointer(e.GetPosition(HistoryList)))
        { e.Handled = true; if (IsActive) RestoreHistoryFocus(scrollIntoView: false); }
    }
    private void History_LostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, HistoryBorder) && (pointerDown || dragging)) EndDrag();
    }
    private void EndDrag(bool applyPending = true)
    {
        bool wasDragging = dragging; pointerDown = dragging = PanelMotion.Holding = false; dragBaseSelection = null; pendingDeselectId = null;
        StopDragFrames(); if (HistoryBorder.IsMouseCaptured) HistoryBorder.ReleaseMouseCapture();
        if (wasDragging)
        {
            // Only the release event of this gesture is guarded. The next intentional click is immediate.
            suppressDragRelease = true; int version = ++dragReleaseVersion;
            Dispatcher.BeginInvoke(() => { if (version == dragReleaseVersion) suppressDragRelease = false; }, DispatcherPriority.Input);
        }
        if (applyPending && refreshPending && !quitting) Refresh();
    }
    private void TogglePreview()
    {
        // Keep the reference until Closed. The preview exit is interruptible, so a
        // second Space may reverse the close while this is still the live window.
        if (preview?.IsVisible == true)
        {
            if (preview.IsClosing) preview.ResumeFromClose();
            else preview.Close();
            return;
        }
        OpenSelectionPreview(Selected());
    }
    private void Folder_Click(object sender, RoutedEventArgs e) => ChooseFolder();
    /// <summary>Adds a watched folder, or replaces <paramref name="replacing"/> with the one picked.</summary>
    public void ChooseFolder(string? replacing = null)
    {
        var folders = Store.Settings.EffectiveWatchedFolders();
        string? start = replacing ?? folders.LastOrDefault()?.Path;
        var dialog = new OpenFolderDialog { Title = replacing is null ? "选择要监听的文件夹" : "更换监听的文件夹", Multiselect = false };
        if (Directory.Exists(start)) dialog.InitialDirectory = start;
        if (dialog.ShowDialog(this) != true) return;
        AddWatchedFolder(dialog.FolderName, replacing);
    }
    internal void AddWatchedFolder(string folder, string? replacing = null)
    {
        if (WatchedFolder.NormalizePath(folder) is not { } path) return;
        var list = Store.Settings.EditableWatchedFolders();
        bool Same(WatchedFolder candidate, string other) => string.Equals(WatchedFolder.NormalizePath(candidate.Path), WatchedFolder.NormalizePath(other), StringComparison.OrdinalIgnoreCase);
        if (!list.Any(candidate => Same(candidate, path)))
        {
            // The Windows screenshot folder keeps the earlier behaviour; a folder added on purpose
            // (often Downloads) takes images without taking over the clipboard, as on the Mac.
            bool screenshots = WatchedFolder.NormalizePath(WindowsIntegration.DefaultScreenshotFolder) is { } system
                && string.Equals(system, path, StringComparison.OrdinalIgnoreCase);
            var rule = new WatchedFolder { Path = path, Content = WatchedFolder.Images, CopyToClipboard = screenshots };
            int index = replacing is null ? -1 : list.FindIndex(candidate => Same(candidate, replacing));
            if (index >= 0) { rule = list[index].Clone(); rule.Path = path; list[index] = rule; }
            else if (list.Count < WatchedFolder.Maximum) list.Add(rule);
            else list[^1] = rule;
        }
        else if (replacing is not null && !string.Equals(WatchedFolder.NormalizePath(replacing), path, StringComparison.OrdinalIgnoreCase))
        {
            list.RemoveAll(candidate => Same(candidate, replacing));
        }
        Store.Settings.MirrorFirstWatchedFolder(); Store.Settings.WatchScreenshots = true;
        ApplyPreferences();
        if (SettingsContent.Content is SettingsPanel panel) panel.RefreshFromSettings();
    }
    internal void RemoveWatchedFolder(string folder)
    {
        string? normalized = WatchedFolder.NormalizePath(folder);
        Store.Settings.EditableWatchedFolders().RemoveAll(candidate =>
            string.Equals(WatchedFolder.NormalizePath(candidate.Path) ?? candidate.Path, normalized ?? folder, StringComparison.OrdinalIgnoreCase));
        Store.Settings.MirrorFirstWatchedFolder();
        ApplyPreferences();
        if (SettingsContent.Content is SettingsPanel panel) panel.RefreshFromSettings();
    }
    // A collapsed overlay is never measured, so the first open would apply every settings
    // template and format all of its text on the click path. Lay the sheet out once while
    // idle, at the size the overlay will give it; the overlay itself stays collapsed.
    private void PrewarmSettingsLayout()
    {
        if (quitting || SettingsOverlay.Visibility != Visibility.Collapsed || SettingsOverlay.Parent is not FrameworkElement host
            || host.ActualWidth <= 0 || host.ActualHeight <= 0) return;
        var size = new Size(host.ActualWidth, host.ActualHeight);
        SettingsCard.Measure(size);
        SettingsCard.Arrange(new Rect(size));
        if (RuntimeFeatureSwitches.PanelLayout && SettingsContent.Content is SettingsPanel panel) WarmPage(panel, 0);
    }
    /// <summary>What lies folded away has no controls yet; made on the click they would hold up the first pictures of its unfolding. One category at a time, while nothing else goes on.</summary>
    private void WarmPage(SettingsPanel panel, int index) => Dispatcher.BeginInvoke(() =>
    {
        if (quitting || SettingsOverlay.Visibility != Visibility.Collapsed) return;
        if (index == panel.PageTitles.Count) { PrepareSourceMenu(); return; }
        var size = SettingsCard.RenderSize; panel.WarmPage(index, () => { SettingsCard.Measure(size); SettingsCard.Arrange(new Rect(size)); }); WarmPage(panel, index + 1);
    }, DispatcherPriority.ApplicationIdle);
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    public void OpenSettings()
    {
        if (SettingsOverlay.Visibility == Visibility.Visible && !settingsClosing) { EnsureSettingsFocus(); return; }
        HistoryList.CancelWheelMotion();
        interactionVersion++;
        if (SettingsOverlay.Visibility != Visibility.Visible) settingsReturnFocus = Keyboard.FocusedElement;
        if (SettingsContent.Content is not SettingsPanel) SettingsContent.Content = new SettingsPanel(this);
        ((SettingsPanel)SettingsContent.Content).RefreshFromSettings();
        bool firstShow = SettingsOverlay.Visibility != Visibility.Visible;
        if (firstShow) ((SettingsPanel)SettingsContent.Content).ResetPages();
        SettingsOverlay.Visibility = Visibility.Visible;
        settingsClosing = false;
        int version = ++settingsTransitionVersion;
        if (firstShow)
        {
            SettingsBackdrop.Opacity = SettingsCard.Opacity = 0;
            SettingsCardScale.ScaleX = SettingsCardScale.ScaleY = MotionTokens.SheetScale;
            SettingsCardShift.Y = MotionTokens.SheetOffset;
        }
        if (SlidesSettings) SlideSettings(open: true, firstShow, () => { if (version != settingsTransitionVersion || settingsClosing) return; EnsureSettingsFocus(); LoadSyncCatalogForSettings(); });
        else if (!MotionPolicy.Allows(MotionDomain.Overlay))
        {
            MotionDriver.Current.Cancel(SettingsOverlay);
            RestSettingsSlide();
            TransitionCache.End(SettingsCard);
            SettingsBackdrop.Opacity = SettingsCard.Opacity = 1;
            SettingsCardScale.ScaleX = SettingsCardScale.ScaleY = 1;
            SettingsCardShift.Y = 0;
        }
        else
        {
            RestSettingsSlide();
            TransitionCache.Begin(SettingsCard);
            Action settled = ReleaseSettledSettingsCache;
            MotionDriver.Current.Animate(SettingsOverlay, "settings-backdrop", SettingsBackdrop.Opacity, 1, MotionTokens.Overlay, value => SettingsBackdrop.Opacity = value, settled);
            MotionDriver.Current.Animate(SettingsOverlay, "settings-opacity", SettingsCard.Opacity, 1, MotionTokens.Sheet, value => SettingsCard.Opacity = value, settled);
            MotionDriver.Current.Animate(SettingsOverlay, "settings-scale-x", SettingsCardScale.ScaleX, 1, MotionTokens.Sheet, value => SettingsCardScale.ScaleX = value, settled);
            MotionDriver.Current.Animate(SettingsOverlay, "settings-scale-y", SettingsCardScale.ScaleY, 1, MotionTokens.Sheet, value => SettingsCardScale.ScaleY = value, settled);
            MotionDriver.Current.Animate(SettingsOverlay, "settings-shift", SettingsCardShift.Y, 0, MotionTokens.Sheet, value => SettingsCardShift.Y = value,
                () => { settled(); if (version == settingsTransitionVersion && !settingsClosing) EnsureSettingsFocus(); });
        }
        // Defer sync catalog loading off the click frame so opening settings never stalls pointer feedback.
        if (!SlidesSettings) Dispatcher.BeginInvoke(() => { if (!quitting && SettingsOverlay.Visibility == Visibility.Visible && !settingsClosing) LoadSyncCatalogForSettings(); }, DispatcherPriority.Background);
        // Let the normal layout pass finish; never force a full settings layout on the click path.
        int request = ++settingsFocusRequest;
        Dispatcher.BeginInvoke(() => { if (request == settingsFocusRequest) EnsureSettingsFocus(); }, DispatcherPriority.Loaded);
    }
    public void CloseSettings()
    {
        if (SettingsOverlay.Visibility != Visibility.Visible || settingsClosing) return;
        interactionVersion++;
        settingsFocusRequest++;
        settingsClosing = true;
        int version = ++settingsTransitionVersion;
        if (!MotionPolicy.Allows(MotionDomain.Overlay)) { FinishCloseSettings(version); return; }
        if (SlidesSettings) { SlideSettings(open: false, fromHidden: false, () => FinishCloseSettings(version)); return; }
        RestSettingsSlide();
        TransitionCache.Begin(SettingsCard);
        MotionDriver.Current.Animate(SettingsOverlay, "settings-backdrop", SettingsBackdrop.Opacity, 0, MotionTokens.Overlay, value => SettingsBackdrop.Opacity = value);
        MotionDriver.Current.Animate(SettingsOverlay, "settings-scale-x", SettingsCardScale.ScaleX, MotionTokens.SheetScale, MotionTokens.SheetExit, value => SettingsCardScale.ScaleX = value);
        MotionDriver.Current.Animate(SettingsOverlay, "settings-scale-y", SettingsCardScale.ScaleY, MotionTokens.SheetScale, MotionTokens.SheetExit, value => SettingsCardScale.ScaleY = value);
        MotionDriver.Current.Animate(SettingsOverlay, "settings-shift", SettingsCardShift.Y, MotionTokens.SheetOffset, MotionTokens.SheetExit, value => SettingsCardShift.Y = value);
        MotionDriver.Current.Animate(SettingsOverlay, "settings-opacity", SettingsCard.Opacity, 0, MotionTokens.SheetExit, value => SettingsCard.Opacity = value,
            () => FinishCloseSettings(version));
    }
    private void FinishCloseSettings(int version)
    {
        if (version != settingsTransitionVersion || !settingsClosing) return;
        MotionDriver.Current.Cancel(SettingsOverlay);
        RestSettingsSlide();
        TransitionCache.End(SettingsCard);
        SettingsOverlay.Visibility = Visibility.Collapsed; Integration?.RegisterHotKey(Store.Settings.GlobalHotKey);
        if (settingsReturnFocus is DependencyObject previous && IsWithin(previous, HistoryList)) RestoreHistoryFocus();
        else if (settingsReturnFocus is UIElement { IsVisible: true, IsEnabled: true } control) control.Focus();
        else RestoreHistoryFocus();
        settingsReturnFocus = null;
        settingsClosing = false;
    }
    // The open transition is composed from one bitmap; the settled sheet renders live again.
    private void ReleaseSettledSettingsCache()
    {
        if (!settingsClosing && !MotionDriver.Current.HasChannels(SettingsOverlay)) TransitionCache.End(SettingsCard);
    }
    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, SettingsOverlay) || ReferenceEquals(e.OriginalSource, SettingsBackdrop)
            || ReferenceEquals(e.OriginalSource, SettingsShadow)) CloseSettings();
    }
    private void Card_MouseDown(object sender, MouseButtonEventArgs e) { e.Handled = true; }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void HideToTray() { HandleApplicationDeactivated(hiding: true); SaveWindowPosition(); Store.SaveSettings(); Hide(); }
    // The dev build's sample window has no tray icon to come back from, so closing it exits.
    internal bool ClosesToTray => Store.Settings.CloseToTray && !(demo && RuntimeFeatureSwitches.OpenLabOnStart);
    private void PutAway()
    {
        // Closed once more from the taskbar, a window that is already down there goes to the tray.
        if (RuntimeFeatureSwitches.PanelLayout && Store.Settings is { CloseToTray: true, CloseToTaskbar: true } && WindowState != WindowState.Minimized) { HandleApplicationDeactivated(hiding: true); SaveWindowPosition(); Store.SaveSettings(); WindowState = WindowState.Minimized; }
        else if (ClosesToTray) HideToTray(); else Quit();
    }
    private void Hide_Click(object sender, RoutedEventArgs e) => PutAway();
    private void OnClosing(object? sender, CancelEventArgs e) { if (!quitting) { e.Cancel = true; PutAway(); } }
    public async void Quit()
    {
        if (quitting) return;
        CloseLabWindow();
        if (!UpdateInstalling) updateCancellation?.Cancel();
        quitting = true; IsEnabled = false;
        CloseTrayContextMenu();
        searchCancellation?.Cancel(); searchCancellation?.Dispose(); searchCancellation = null;
        Integration?.Dispose(); Integration = null;
        await DisposeProductSyncAsync();
        if (!RestoreBounds.IsEmpty && double.IsFinite(RestoreBounds.Width) && double.IsFinite(RestoreBounds.Height)
            && RestoreBounds.Width > 0 && RestoreBounds.Height > 30)
        {
            Store.Settings.WindowWidth = RestoreBounds.Width;
            Store.Settings.WindowHeight = RestoreBounds.Height - 30;
        }
        SaveWindowPosition(); Store.SaveSettings();
        bool saved = await Store.FlushAsync();
        if (saved) saved = Store.Flush();
        if (!saved)
        {
            if (UpdateInstalling || pendingUpdateStage is not null)
                UpdateExitFailed("历史尚未保存，已暂缓安装。请检查磁盘空间后重试。");
            // Keep unsaved snapshots and the app available for retry instead of silently losing data.
            quitting = false; IsEnabled = true; if (!demo) ConnectIntegration(); Refresh();
            ShowShelf(); ShowSaveProblem("历史记录尚未保存，已暂缓退出。请检查磁盘空间后重试。", leaving: true); return;
        }
        if (pendingUpdateStage is { } stage)
        {
            try { await WindowsUpdateService.LaunchInstallerAsync(stage); }
            catch { quitting = false; IsEnabled = true; if (!demo) ConnectIntegration(); UpdateExitFailed("安装助手未能启动，已保留当前版本。请重试。"); return; }
        }
        updateCancellation?.Cancel(); DropReadyUpdate(); updates.Dispose();
        Store.Changed -= StoreChanged; SystemEvents.UserPreferenceChanged -= SystemAppearanceChanged;
        toastTimer.Stop(); dayTimer.Stop(); StopDragFrames(); DisposeTray();
        if (preview is { } activePreview) await activePreview.CloseAndReleaseAsync();
        MotionDriver.Current.CancelAll();
        previewCache.Dispose(); Close();
        if (!SuppressApplicationShutdownForDiagnostics) Application.Current.Shutdown();
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
}
