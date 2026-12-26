using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ClipShelf;

public partial class MainWindow
{
    private Guid? pendingDeselectId;
    private bool activationClickPending, activationPointer;
    private ContextMenu? historyContextMenu;
    private sealed record HistoryMenuCommand(MenuItem Item, string Gesture, Action Execute);
    private readonly ConditionalWeakTable<ContextMenu, List<HistoryMenuCommand>> historyMenuCommands = new();

    private void InitializeHistoryInteraction()
    {
        PreviewMouseDown += (_, e) => { activationPointer = activationClickPending; activationClickPending = false; interactionVersion++; HistoryList.CancelWheelMotion();
            if (IsWithin(e.OriginalSource as DependencyObject, HistoryList))
            { rowLayoutTransition.Cancel(HistoryList); rowLayoutTransition.ClearExits(HistoryExitLayer); } };
        PreviewMouseWheel += (_, e) => { interactionVersion++;
            if (IsWithin(e.OriginalSource as DependencyObject, HistoryList))
            { rowLayoutTransition.Cancel(HistoryList); rowLayoutTransition.ClearExits(HistoryExitLayer); } };
        GotKeyboardFocus += (_, e) => { interactionVersion++; KeepFocusInsideSettings(e); };
        Activated += (_, _) => { interactionVersion++; EnsureSettingsFocus(); };
        Deactivated += (_, _) => { interactionVersion++; if (!RuntimeFeatureSwitches.PanelLayout) HistoryList.CancelWheelMotion(); };
        IsVisibleChanged += (_, _) => interactionVersion++;
        HistoryList.GotKeyboardFocus += (_, e) => {
            // The actual container is authoritative, including Tab and accessibility focus.
            if (Ancestor<ListBoxItem>(e.NewFocus as DependencyObject)?.DataContext is ClipItem item)
                focusedId = item.Id;
        };
        HistoryList.PreviewMouseRightButtonDown += (_, e) => {
            if (Ancestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null) return;
            var row = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (row?.DataContext is ClipItem item)
            {
                int index = visible.IndexOf(item);
                if (!HistoryList.SelectedItems.Contains(item)) CollapseSelection(index);
                FocusHistoryItem(index, scrollIntoView: false);
            }
            e.Handled = true;
        };
        HistoryList.PreviewMouseRightButtonUp += (_, e) => {
            if (Ancestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null) return;
            OpenHistoryContextMenu(Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as ClipItem, keyboard: false);
            e.Handled = true;
        };
        PreviewKeyUp += (_, _) => {
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != (ModifierKeys.Control | ModifierKeys.Shift))
                keyboardRangeBase = null;
        };
    }

    internal void HandleApplicationDeactivated(bool hiding = false)
    {
        // Another program in front leaves the panel in sight: what moves comes to its end as ever, and only a press under way is given up.
        if (RuntimeFeatureSwitches.PanelLayout && !hiding && IsVisible && WindowState != WindowState.Minimized)
        {
            PopupToggle.Close(FolderFilterPopup); FocusCuePolicy.Reset(this); interactionVersion++; EndDrag(); return;
        }
        if (FolderFilterPopup?.IsOpen == true) FolderFilterPopup.IsOpen = false;
        FocusCuePolicy.Reset(this); interactionVersion++; HistoryList.CancelWheelMotion(); EndDrag();
        rowLayoutTransition.Cancel(HistoryList);
        rowLayoutTransition.ClearExits(HistoryExitLayer);
        PositionTypeFilterSelection(animate: false, previousIndex: FilterIndex(Store.Settings.HistoryTypeFilter));
        if (SettingsOverlay.Visibility == Visibility.Visible && settingsClosing)
        {
            // A hidden owner stops receiving composition frames. Complete the pending exit now
            // so reopening the window cannot inherit a half-closed sheet or stale input state.
            FinishCloseSettings(settingsTransitionVersion);
        }
        else if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            MotionDriver.Current.Cancel(SettingsOverlay);
            TransitionCache.End(SettingsCard);
            SettingsBackdrop.Opacity = SettingsCard.Opacity = SettingsShadow.Opacity = 1;
            SettingsCardScale.ScaleX = SettingsCardScale.ScaleY = 1; SettingsCardShift.Y = 0;
        }
    }

    private void ResetRangeCache() { rangeStart = rangeEnd = -1; cachedRangeBase = null; }

    internal void ApplyRowSelection(int index, ModifierKeys modifiers)
    {
        interactionVersion++;
        if (index < 0 || index >= visible.Count) return;
        keyboardRangeBase = null;
        bool ctrl = modifiers.HasFlag(ModifierKeys.Control), shift = modifiers.HasFlag(ModifierKeys.Shift);
        int start = anchorId is Guid id ? visible.FindIndex(item => item.Id == id) : -1;
        if (shift)
        {
            if (start < 0) start = focusedId is Guid focused ? visible.FindIndex(item => item.Id == focused) : index;
            if (start < 0) start = index;
            SelectRangeWithBase(start, index, ctrl ? CaptureRangeSelectionBase() : null);
        }
        else if (ctrl)
        {
            var item = visible[index];
            if (HistoryList.SelectedItems.Contains(item)) HistoryList.SelectedItems.Remove(item);
            else HistoryList.SelectedItems.Add(item);
            anchor = index; anchorId = focusedId = item.Id;
        }
        else if (CanDeselectOnClick(index, modifiers))
        {
            updatingSelectionOrder = true;
            try
            {
                selectionOrder.Clear();
                HistoryList.ReplaceSelection(Array.Empty<ClipItem>());
            }
            finally { updatingSelectionOrder = false; }
            if (!refreshing) UpdateSelectionBadges();
            // A cleared selection still has a useful keyboard position and Shift anchor.
            anchor = index; anchorId = focusedId = visible[index].Id;
        }
        else CollapseSelection(index);
    }

    private bool CanDeselectOnClick(int index, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.None && Store.Settings.DeselectOnRepeatedClick
        && index >= 0 && index < visible.Count && HistoryList.SelectedItems.Count == 1
        && HistoryList.SelectedItems.Contains(visible[index]);

    internal void BeginRowPointer(int index, Point point, ModifierKeys modifiers, bool activationOnly = false)
    {
        HistoryList.CancelWheelMotion();
        if (index < 0 || index >= visible.Count) return;
        // Take the snapshot before Ctrl+click toggles its starting row.
        dragBaseSelection = modifiers.HasFlag(ModifierKeys.Control) ? CaptureRangeSelectionBase() : null;
        pointerDown = true; dragging = false; suppressDragRelease = false;
        downIndex = index; downPoint = point;
        if (activationOnly) { pendingDeselectId = null; pointerDown = false; interactionVersion++; return; }
        // Resolve a repeat click on release so starting a drag never clears the
        // selected row for one frame. Capture loss/cancel must never commit it.
        pendingDeselectId = CanDeselectOnClick(index, modifiers) ? visible[index].Id : null;
        if (pendingDeselectId is null) ApplyRowSelection(index, modifiers);
        else { interactionVersion++; keyboardRangeBase = null; }
    }

    internal bool CompleteRowPointer(Point point)
    {
        if (dragging) AdvanceDragFrame(point, 0); // Commit the final pointer position even between display frames.
        bool wasDragging = dragging || suppressDragRelease;
        Guid? candidate = pointerDown && !wasDragging ? pendingDeselectId : null;
        bool withinList = point.X >= 0 && point.X < HistoryList.ActualWidth
            && point.Y >= 0 && point.Y < HistoryList.ActualHeight;
        int releasedIndex = withinList ? (int)Math.Floor((point.Y - ListTopInset + (HistoryScroll?.VerticalOffset ?? 0)) / RowHeight) : -1;
        bool releasedOnCandidate = candidate is not null && releasedIndex >= 0 && releasedIndex < visible.Count
            && visible[releasedIndex].Id == candidate;
        EndDrag();
        // EndDrag may apply a queued history update: resolve the stable identity
        // again and cancel if selection or preferences changed in the meantime.
        int index = releasedOnCandidate ? visible.FindIndex(item => item.Id == candidate) : -1;
        bool deselected = CanDeselectOnClick(index, ModifierKeys.None);
        if (deselected) ApplyRowSelection(index, ModifierKeys.None);
        return wasDragging || deselected;
    }

    private int FocusedHistoryIndex()
    {
        int index = focusedId is Guid id ? visible.FindIndex(item => item.Id == id) : -1;
        return index >= 0 ? index : visible.FindIndex(item => HistoryList.SelectedItems.Contains(item));
    }

    private void RestoreHistoryFocus(bool scrollIntoView = true)
    {
        if (SettingsOverlay.Visibility == Visibility.Visible) { EnsureSettingsFocus(); return; }
        int index = FocusedHistoryIndex();
        if (index >= 0) FocusHistoryItem(index, scrollIntoView);
        else HistoryList.Focus();
    }

    private void FocusHistoryItem(int index, bool scrollIntoView = true)
    {
        if (scrollIntoView) HistoryList.CancelWheelMotion();
        if (index < 0 || index >= visible.Count) return;
        var item = visible[index]; focusedId = item.Id;
        if (scrollIntoView) { HistoryList.ScrollIntoView(item); HistoryList.UpdateLayout(); }
        var container = HistoryList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem;
        if (container is null) return;
        if (ReferenceEquals(Keyboard.FocusedElement, container)) return;
        // Focusing a WPF ListBoxItem can trigger native selection behavior; preserve our
        // explicit selection, especially Ctrl+arrows and the Ctrl+Space focus-only case.
        var selection = HistoryList.SelectedItems.Cast<ClipItem>().ToArray();
        var orderSnapshot = selectionOrder.ToArray();
        container.Focus();
        if (!selection.ToHashSet().SetEquals(HistoryList.SelectedItems.Cast<ClipItem>()))
        {
            updatingSelectionOrder = true;
            try
            {
                selectionOrder.Clear();
                selectionOrder.AddRange(orderSnapshot);
                HistoryList.ReplaceSelection(selection);
            }
            finally { updatingSelectionOrder = false; }
            if (!refreshing) UpdateSelectionBadges();
        }
    }

    private void NavigateHistory(Key key, ModifierKeys modifiers)
    {
        if (visible.Count == 0) return;
        int current = FocusedHistoryIndex();
        int page = Math.Max(1, (int)((HistoryScroll?.ViewportHeight ?? RowHeight) / RowHeight));
        if (current < 0)
        {
            int first = Math.Clamp((int)((HistoryScroll?.VerticalOffset ?? 0) / RowHeight), 0, visible.Count - 1);
            int last = Math.Clamp((int)Math.Ceiling(((HistoryScroll?.VerticalOffset ?? 0) + (HistoryScroll?.ViewportHeight ?? RowHeight)) / RowHeight) - 1, first, visible.Count - 1);
            current = key is Key.Up or Key.PageUp ? last + 1 : first - 1;
        }
        int index = key switch {
            Key.Home => 0, Key.End => visible.Count - 1,
            Key.PageUp => current - page, Key.PageDown => current + page,
            Key.Up => current - 1, _ => current + 1
        };
        index = Math.Clamp(index, 0, visible.Count - 1);
        bool ctrl = modifiers.HasFlag(ModifierKeys.Control), shift = modifiers.HasFlag(ModifierKeys.Shift);
        if (shift)
        {
            int start = anchorId is Guid id ? visible.FindIndex(item => item.Id == id) : -1;
            if (start < 0) start = Math.Clamp(current, 0, visible.Count - 1);
            if (ctrl) keyboardRangeBase ??= CaptureRangeSelectionBase();
            else keyboardRangeBase = null;
            SelectRangeWithBase(start, index, keyboardRangeBase);
        }
        else
        {
            keyboardRangeBase = null;
            if (!ctrl) CollapseSelection(index);
        }
        FocusHistoryItem(index);
    }

    private static bool IsWithin(DependencyObject? item, DependencyObject parent)
    {
        while (item is not null)
        {
            if (ReferenceEquals(item, parent)) return true;
            item = item is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
        }
        return false;
    }

    private bool IsHistoryContentOrigin(DependencyObject? origin) => IsWithin(origin, HistoryList)
        && Ancestor<ButtonBase>(origin) is null && Ancestor<TextBoxBase>(origin) is null
        && Ancestor<ScrollBar>(origin) is null;

    internal static bool IsContextMenuGesture(Key key, ModifierKeys modifiers) =>
        (key == Key.Apps && modifiers == ModifierKeys.None) || (key == Key.F10 && modifiers == ModifierKeys.Shift);

    private static bool MatchesShortcut(Key key, ModifierKeys modifiers, string shortcut)
    {
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0) return false;
        string value = (modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "")
            + (modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "")
            + (modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "")
            + (modifiers.HasFlag(ModifierKeys.Windows) ? "Win+" : "")
            + new KeyConverter().ConvertToInvariantString(key);
        return string.Equals(value, shortcut, StringComparison.OrdinalIgnoreCase);
    }

    private void CancelDragForKey()
    {
        if (pointerDown || dragging) EndDrag(applyPending: false);
    }

    internal async Task<bool> HandleHistoryKeyAsync(Key key, ModifierKeys modifiers, DependencyObject? origin)
    {
        if (HistoryListBox.IsModifierKey(key)) return false;
        interactionVersion++;
        if (quitting) return false;
        // The key of another action's former place does nothing in the list; anywhere else it is an ordinary key.
        if (!SettingsOverlay.IsVisible && !KeyMap.Translate(Store.Settings, preview: false, Ancestor<TextBoxBase>(origin) is not null, ref key, ref modifiers)) return IsHistoryContentOrigin(origin);
        if (preview?.IsVisible == true)
        {
            if (key == Key.Space && modifiers == ModifierKeys.None && IsHistoryContentOrigin(origin)) { TogglePreview(); return true; }
            return true;
        }
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape && modifiers == ModifierKeys.None && Ancestor<TextBox>(origin)?.Tag as string != "ShortcutRecorder")
            {
                if (SettingsContent.Content is SettingsPanel panel && panel.TryCloseShortcutHelp()) return true;
                if (SettingsContent.Content is SettingsPanel pages && pages.CancelAsking()) return true;
                CloseSettings(); return true;
            }
            return false;
        }
        if (MatchesShortcut(key, modifiers, Store.Settings.SearchHotKey)) { CancelDragForKey(); OpenPanelSearch(); SearchBox.Focus(); SearchBox.SelectAll(); return true; }
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            CancelDragForKey();
            if (TryCloseFolderFilterPopup()) return true;
            if (ClosePanelSearch()) return true;
            if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Clear();
            else if (HistoryList.SelectedItems.Count > 0) ClearSelectionState();
            else HideToTray();
            return true;
        }
        bool searchOrigin = IsWithin(origin, SearchBox);
        if (searchOrigin)
        {
            // Let TextBox own every editing shortcut, including Ctrl+Z and Shift+Home/End.
            if (modifiers != ModifierKeys.None || key is not (Key.Up or Key.Down)) return false;
            if (!await WaitForSearchForKey()) return true;
            NavigateHistory(key, modifiers);
            return true;
        }
        if (Ancestor<TextBoxBase>(origin) is not null) return false;
        if (key == Key.Z && modifiers == ModifierKeys.Control) { CancelDragForKey(); UndoHistoryDelete(); return true; }
        if (IsContextMenuGesture(key, modifiers) && IsWithin(origin, HistoryList))
        {
            var item = Ancestor<ListBoxItem>(origin)?.DataContext as ClipItem;
            item ??= visible.FirstOrDefault(clip => clip.Id == focusedId) ?? Selected().FirstOrDefault();
            OpenHistoryContextMenu(item, keyboard: true); return true;
        }
        // In particular, Enter/Space must reach an actual focused Button unchanged.
        if (!IsHistoryContentOrigin(origin)) return false;
        if (Ancestor<ListBoxItem>(origin)?.DataContext is ClipItem focusedItem) focusedId = focusedItem.Id;
        if (!HistoryShortcutPolicy.IsReserved(Store.Settings.ClearSelectionHotKey) && MatchesShortcut(key, modifiers, Store.Settings.ClearSelectionHotKey)) { CancelDragForKey(); ClearSelectionState(); return true; }
        if (!HistoryShortcutPolicy.IsReserved(Store.Settings.PinHotKey) && MatchesShortcut(key, modifiers, Store.Settings.PinHotKey)) { CancelDragForKey(); TogglePinnedItems(Selected().Select(item => item.Id)); return true; }
        if ((modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return false;
        if (key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CancelDragForKey();
            if (await WaitForSearchForKey()) NavigateHistory(key, modifiers);
            return true;
        }
        if (modifiers == ModifierKeys.Control)
        {
            if (key == Key.A)
            {
                CancelDragForKey();
                updatingSelectionOrder = true;
                try
                {
                    selectionOrder.Clear();
                    selectionOrder.AddRange(visible.Select(item => item.Id));
                    HistoryList.SelectAll();
                }
                finally { updatingSelectionOrder = false; }
                UpdateActions();
                int index = Math.Max(0, FocusedHistoryIndex());
                if (visible.Count > 0) { anchor = index; anchorId = visible[index].Id; FocusHistoryItem(index); }
                return true;
            }
            if (key == Key.C) { CancelDragForKey(); await CopyItems(Selected()); return true; }
            if (key == Key.Space)
            {
                CancelDragForKey();
                int index = FocusedHistoryIndex();
                if (index >= 0) { ApplyRowSelection(index, ModifierKeys.Control); FocusHistoryItem(index); }
                return true;
            }
        }
        if (modifiers != ModifierKeys.None) return false;
        if (key == Key.Space) { CancelDragForKey(); TogglePreview(); return true; }
        if (key == Key.Delete) { CancelDragForKey(); DeleteSelection(); return true; }
        return false;
    }

    private async Task<bool> WaitForSearchForKey()
    {
        var pending = PendingSearch;
        var focus = Keyboard.FocusedElement;
        long version = interactionVersion;
        bool visibleAtStart = IsVisible, activeAtStart = IsActive, enabledAtStart = IsEnabled;
        var settingsAtStart = SettingsOverlay.Visibility;
        var stateAtStart = WindowState;
        await pending;
        // Compare before/after, not against "active=true": isolated/off-screen fixtures
        // are valid too, but a delayed key must never follow the user into a new context.
        return pending == PendingSearch && !quitting && interactionVersion == version
            && ReferenceEquals(Keyboard.FocusedElement, focus)
            && IsVisible == visibleAtStart && IsActive == activeAtStart && IsEnabled == enabledAtStart
            && SettingsOverlay.Visibility == settingsAtStart && WindowState == stateAtStart;
    }

    private void DeleteHistoryItems(IReadOnlyList<ClipItem> items)
    {
        var ids = items.Select(item => item.Id).ToHashSet();
        int count = Store.Items.Count(item => ids.Contains(item.Id));
        if (count == 0) return;
        rowLayoutTransition.CaptureExits(HistoryList, ids, HistoryExitLayer);
        Store.Remove(ids); UpdateActions();
        // The panel's message carries an undo button.
        ShowStatus($"已删除 {count} 条记录" + (RuntimeFeatureSwitches.PanelLayout ? "" : " · Ctrl+Z 撤销"));
    }

    private void UndoDelete_Click(object sender, RoutedEventArgs e) => UndoHistoryDelete();
    private void UndoHistoryDelete()
    {
        if (!Store.CanUndoDelete) return;
        int restored = Store.UndoDelete(); UpdateActions();
        ShowStatus(restored == 0 ? "该批记录已存在或历史已满，未恢复记录" : $"已恢复 {restored} 条记录" + (RuntimeFeatureSwitches.PanelLayout ? "" : "；已有内容和新记录优先保留"));
    }

    internal ContextMenu BuildHistoryContextMenu(ClipItem? item)
    {
        HistoryList.CancelWheelMotion();
        interactionVersion++;
        if (item is not null && visible.Contains(item))
        {
            if (!HistoryList.SelectedItems.Contains(item)) CollapseSelection(visible.IndexOf(item));
            focusedId = item.Id;
        }
        var menu = new ContextMenu { Style = (Style)FindResource("FluentContextMenu") };
        var commands = new List<HistoryMenuCommand>(); historyMenuCommands.Add(menu, commands);
        menu.PreviewKeyDown += (_, e) => {
            if (HandleHistoryMenuKey(menu, e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        };
        AutomationProperties.SetName(menu, item is null ? "历史记录空白区域菜单" : $"所选 {HistoryList.SelectedItems.Count} 条记录的操作");
        MenuItem Add(string text, string gesture, string glyph, Action action, bool enabled = true, bool shortcutPriority = false)
        {
            var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var entry = new MenuItem { Header = text, InputGestureText = KeyMap.Commands.FirstOrDefault(own => own.List && own.Usual == gesture) is { } own && (own.Name != "Preview" || Store.Settings.ActionKeys?.ContainsKey("Preview") == true) ? KeyMap.Shown(Store.Settings, own.Name) : gesture, IsEnabled = enabled,
                Icon = icon, Style = (Style)FindResource("FluentMenuItem") };
            AutomationProperties.SetName(entry, text);
            entry.Click += (_, _) => { menu.IsOpen = false; action(); };
            var command = new HistoryMenuCommand(entry, gesture, action);
            if (shortcutPriority) commands.Insert(0, command); else commands.Add(command);
            menu.Items.Add(entry); return entry;
        }
        if (item is not null)
        {
            var items = Selected().ToArray(); string count = items.Length > 1 ? $" {items.Length} 条记录" : "";
            Add("复制" + count, "Ctrl+C", "\uE8C8", async () => await CopyItems(items), items.Length > 0);
            Add("预览", "Space", "\uE890", () => OpenSelectionPreview(items), items.Length > 0);
            string pinGesture = HistoryShortcutPolicy.IsReserved(Store.Settings.PinHotKey) ? "" : Store.Settings.PinHotKey;
            Add((items.All(clip => clip.IsPinned) ? "取消置顶" : "置顶") + count, pinGesture, "\uE718",
                () => TogglePinnedItems(items.Select(clip => clip.Id)), items.Length > 0, shortcutPriority: true);
            if (RuntimeFeatureSwitches.PanelLayout)
                Add((items.All(clip => clip.IsFavorite) ? "取消收藏" : "收藏") + count, "", "\uE734", () => ToggleFavoriteItems(items.Select(clip => clip.Id)), items.Length > 0);
            Add("删除" + count, "Delete", "\uE74D", () => DeleteHistoryItems(items), items.Length > 0);
            menu.Items.Add(new Separator { Style = (Style)FindResource("FluentMenuSeparator") });
        }
        Add("撤销删除", "Ctrl+Z", "\uE7A7", UndoHistoryDelete, Store.CanUndoDelete);
        if (item is null) Add("清空全部历史记录…（不可撤销）", "", "\uE74D", ConfirmClearHistory, Store.Items.Count > 0);
        return menu;
    }

    internal bool HandleHistoryMenuKey(ContextMenu menu, Key key, ModifierKeys modifiers)
    {
        if (!KeyMap.Translate(Store.Settings, preview: false, typing: false, ref key, ref modifiers)) return false;
        // ContextMenu is a separate popup route; use exactly the menu's captured targets.
        // Enter/Space activate the highlighted menu item; navigation remains native.
        if (key is Key.Enter or Key.Space or Key.Up or Key.Down or Key.Left or Key.Right or Key.Escape) return false;
        if (!historyMenuCommands.TryGetValue(menu, out var commands)) return false;
        var command = commands.FirstOrDefault(candidate => candidate.Gesture switch {
            "Space" => false,
            "Delete" => key == Key.Delete && modifiers == ModifierKeys.None,
            "" => false,
            _ => MatchesShortcut(key, modifiers, candidate.Gesture)
        });
        if (command is null) return false;
        if (!command.Item.IsEnabled) return true;
        menu.IsOpen = false; command.Execute(); return true;
    }

    private void OpenHistoryContextMenu(ClipItem? item, bool keyboard)
    {
        EndDrag();
        if (historyContextMenu is not null) historyContextMenu.IsOpen = false;
        var menu = BuildHistoryContextMenu(item);
        menu.PlacementTarget = item is null ? HistoryList : HistoryList.ItemContainerGenerator.ContainerFromItem(item) as UIElement ?? HistoryList;
        menu.Placement = keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint;
        historyContextMenu = menu; menu.IsOpen = true;
    }

    // Several selected, as on the Mac: the preview opens on the newest of them and
    // ↑/↓ step only between the selected records, newest to oldest, keeping the selection.
    private void OpenSelectionPreview(IReadOnlyList<ClipItem> selected)
    {
        if (selected.Count == 0) return;
        if (selected.Count == 1) { OpenDocumentPreview(visible.IndexOf(selected[0])); return; }
        OpenPreview(selected.OrderByDescending(item => item.IsPinned).ThenByDescending(item => item.CreatedAt).ToArray(), 0, keepSelection: true);
    }

    /// <summary>A record's own preview button: opens it, moves an open preview to it, or closes the preview that already shows it.</summary>
    internal void PreviewRecord(ClipItem item)
    {
        int index = visible.FindIndex(candidate => candidate.Id == item.Id);
        if (index < 0) return;
        if (preview is { IsVisible: true } open)
        {
            if (open.CurrentRecord.Id == item.Id) { TogglePreview(); return; }
            if (open.IsClosing) open.ResumeFromClose();
            if (open.ShowRecord(item.Id)) { open.Activate(); return; }
            preview = null; open.Close(); // It holds other records, such as an earlier selection.
        }
        // Among several selected records the selection stays; otherwise the previewed record becomes the selected one.
        if (HistoryList.SelectedItems.Count > 1 && HistoryList.SelectedItems.Contains(visible[index]))
        {
            var selected = HistoryList.SelectedItems.Cast<ClipItem>().OrderByDescending(one => one.IsPinned).ThenByDescending(one => one.CreatedAt).ToArray();
            OpenPreview(selected, Array.FindIndex(selected, one => one.Id == item.Id), keepSelection: true); return;
        }
        CollapseSelection(index); OpenDocumentPreview(index);
    }

    internal void OpenDocumentPreview(int index)
    {
        if (index < 0 || index >= visible.Count) return;
        OpenPreview(visible.ToArray(), index, keepSelection: false);
    }

    private void OpenPreview(ClipItem[] items, int index, bool keepSelection)
    {
        if (preview?.IsVisible == true) { if (preview.IsClosing) preview.ResumeFromClose(); preview.Activate(); return; }
        var window = new PreviewWindow(items, index, previewCache, RuntimeFeatureSwitches.PanelLayout || Store.Settings.PrewarmAdjacentPreview) { Owner = this };
        if (keepSelection) focusedId = items[index].Id;
        if (HistoryList.ItemContainerGenerator.ContainerFromItem(items[index]) is FrameworkElement row)
            window.SetAnimationOrigin(row.TranslatePoint(new Point(0, row.ActualHeight / 2), this).Y / Math.Max(1, ActualHeight));
        window.RowOnScreen = () =>
        {
            if (!HistoryList.IsVisible || HistoryList.ItemContainerGenerator.ContainerFromItem(window.CurrentRecord) is not FrameworkElement { IsVisible: true } current) return null;
            var box = new Rect(current.TranslatePoint(new Point(), HistoryList), current.RenderSize);
            box.Intersect(new Rect(HistoryList.RenderSize));
            return box.IsEmpty || box.Height < 4 ? null : new Rect(HistoryList.PointToScreen(box.TopLeft), HistoryList.PointToScreen(box.BottomRight));
        };
        window.RecordChanged += item => {
            int current = visible.FindIndex(candidate => candidate.Id == item.Id);
            if (current < 0) return;
            // Preview owns keyboard focus. Update only the shelf's logical/visual
            // selection and viewport; focusing the row would steal arrow keys back.
            if (keepSelection) focusedId = item.Id; else CollapseSelection(current);
            HistoryList.ScrollIntoView(visible[current]);
        };
        preview = window;
        window.Closed += (_, _) => {
            if (ReferenceEquals(preview, window)) preview = null;
            Dispatcher.BeginInvoke(new Action(() => { if (IsActive && !quitting) RestoreHistoryFocus(false); }));
        };
        window.Show();
    }
}
