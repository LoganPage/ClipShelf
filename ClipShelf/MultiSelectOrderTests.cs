using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>Isolated tests for multi-select copy/paste ordering, settings, and row order badges.</summary>
public static class MultiSelectOrderTests
{
    public static async Task RunAsync(string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;

        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            checks.Add(description);
        }

        async Task Idle() => await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        string DecodeUnicodeText(Dictionary<uint, byte[]> payload)
        {
            byte[] bytes = payload[NativeMethods.CfUnicodeText];
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        }

        string[] DecodeDropFiles(Dictionary<uint, byte[]> payload)
        {
            byte[] bytes = payload[NativeMethods.CfHDrop];
            int offset = BitConverter.ToInt32(bytes, 0);
            string raw = Encoding.Unicode.GetString(bytes, offset, bytes.Length - offset);
            return raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        try
        {
            // 1. Default and persistence normalization.
            Check(new AppSettings().MultiSelectOrder == MultiSelectOrder.Selection, "Default MultiSelectOrder is Selection");
            Check(MultiSelectOrder.Normalize(null) == MultiSelectOrder.Selection
                && MultiSelectOrder.Normalize("unknown") == MultiSelectOrder.Selection
                && MultiSelectOrder.Normalize("newestfirst") == MultiSelectOrder.NewestFirst
                && MultiSelectOrder.Normalize("oldestfirst") == MultiSelectOrder.OldestFirst,
                "MultiSelectOrder.Normalize handles defaults and case-insensitive values");

            string persistDir = Path.Combine(directory, "persist-" + Guid.NewGuid().ToString("N"));
            var persistStore = new HistoryStore(persistDir);
            persistStore.Settings.MultiSelectOrder = MultiSelectOrder.OldestFirst;
            persistStore.SaveSettings();
            Check(new HistoryStore(persistDir).Settings.MultiSelectOrder == MultiSelectOrder.OldestFirst,
                "MultiSelectOrder round-trips through settings.json");

            // 2. Build fixture window with 6 text items (index 0 = newest, index 5 = oldest).
            string storeDir = Path.Combine(directory, "fixture-" + Guid.NewGuid().ToString("N"));
            var store = new HistoryStore(storeDir);
            store.Settings.HistoryEnabled = store.Settings.WatchScreenshots = store.Settings.LaunchAtLogin = false;
            var baseTime = DateTimeOffset.Now;
            for (int i = 0; i < 6; i++)
            {
                store.Add(new ClipItem
                {
                    Kind = ClipKind.Text,
                    Title = $"Text {i}",
                    Text = $"Text {i}",
                    CreatedAt = baseTime.AddMinutes(-i)
                });
            }

            window = new MainWindow(store, demo: true)
            {
                Left = -12000,
                Top = -12000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false
            };
            window.Show();
            await window.PendingSearch;
            await Idle();

            var list = (HistoryListBox)window.FindName("HistoryList");
            ClipItem ItemAt(int index) => (ClipItem)list.Items[index];
            string[] OrderedTexts() => window.OrderedSelection().Select(item => item.Text ?? item.Title).ToArray();
            Border BadgeAt(int index)
            {
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
                return (Border)container.Template.FindName("SelectionOrderBadge", container);
            }
            TextBlock BadgeTextAt(int index)
            {
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
                return (TextBlock)container.Template.FindName("SelectionOrderText", container);
            }

            // Single selection shows no order badge.
            window.ApplyRowSelection(3, ModifierKeys.None);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 3" })
                && !ItemAt(3).HasSelectionOrder && ItemAt(3).SelectionOrder == 0
                && BadgeAt(3).Visibility == Visibility.Collapsed,
                "Single selection hides the row order badge");

            // Ctrl+click appends in click order and shows 1, 2, 3 badges.
            window.ApplyRowSelection(0, ModifierKeys.Control);
            window.ApplyRowSelection(2, ModifierKeys.Control);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 3", "Text 0", "Text 2" }),
                "Ctrl+click tracks exact selection order");
            Check(ItemAt(3).SelectionOrder == 1 && ItemAt(0).SelectionOrder == 2 && ItemAt(2).SelectionOrder == 3
                && ItemAt(1).SelectionOrder == 0 && ItemAt(4).SelectionOrder == 0 && ItemAt(5).SelectionOrder == 0,
                "ClipItem.SelectionOrder assigns 1..N to selected rows and 0 to unselected rows");
            Check(BadgeAt(3).Visibility == Visibility.Visible && BadgeTextAt(3).Text == "1"
                && BadgeAt(0).Visibility == Visibility.Visible && BadgeTextAt(0).Text == "2"
                && BadgeAt(2).Visibility == Visibility.Visible && BadgeTextAt(2).Text == "3"
                && BadgeAt(1).Visibility == Visibility.Collapsed,
                "Realized row templates render visible 1, 2, 3 order badges");
            Check(DecodeUnicodeText(WindowsIntegration.BuildClipboardPayload(window.OrderedSelection()))
                == string.Join(Environment.NewLine, "Text 3", "Text 0", "Text 2"),
                "Text clipboard payload follows selection order");

            // Ctrl+click deselection renumbers remaining rows cleanly.
            window.ApplyRowSelection(0, ModifierKeys.Control);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 3", "Text 2" })
                && ItemAt(3).SelectionOrder == 1 && ItemAt(2).SelectionOrder == 2 && ItemAt(0).SelectionOrder == 0
                && BadgeAt(0).Visibility == Visibility.Collapsed && BadgeTextAt(2).Text == "2",
                "Deselecting a middle item compacts remaining selection order and badges");

            // Re-add Text 0 at the end -> [Text 3, Text 2, Text 0] for settings mode switch checks.
            window.ApplyRowSelection(0, ModifierKeys.Control);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 3", "Text 2", "Text 0" }),
                "Re-selecting an item appends it to the end of selection order");

            // 3. Settings ComboBox switches mode live and updates badges + payload order.
            window.OpenSettings();
            await Idle();
            var settingsPanel = (SettingsPanel)((ContentControl)window.FindName("SettingsContent")).Content;
            var orderCombo = FindAll<ComboBox>(settingsPanel).Single(combo => combo.Name == "MultiSelectOrderCombo");
            Check(orderCombo.SelectedIndex == 0, "Settings ComboBox defaults to Selection mode");

            orderCombo.SelectedIndex = 1; // NewestFirst
            await Idle();
            Check(store.Settings.MultiSelectOrder == MultiSelectOrder.NewestFirst
                && OrderedTexts().SequenceEqual(new[] { "Text 0", "Text 2", "Text 3" })
                && ItemAt(0).SelectionOrder == 1 && ItemAt(2).SelectionOrder == 2 && ItemAt(3).SelectionOrder == 3
                && DecodeUnicodeText(WindowsIntegration.BuildClipboardPayload(window.OrderedSelection()))
                    == string.Join(Environment.NewLine, "Text 0", "Text 2", "Text 3"),
                "Switching to NewestFirst reorders copy payload and row badges top-to-bottom");

            orderCombo.SelectedIndex = 2; // OldestFirst
            await Idle();
            Check(store.Settings.MultiSelectOrder == MultiSelectOrder.OldestFirst
                && OrderedTexts().SequenceEqual(new[] { "Text 3", "Text 2", "Text 0" })
                && ItemAt(3).SelectionOrder == 1 && ItemAt(2).SelectionOrder == 2 && ItemAt(0).SelectionOrder == 3
                && DecodeUnicodeText(WindowsIntegration.BuildClipboardPayload(window.OrderedSelection()))
                    == string.Join(Environment.NewLine, "Text 3", "Text 2", "Text 0"),
                "Switching to OldestFirst reorders copy payload and row badges chronologically oldest-to-newest");

            orderCombo.SelectedIndex = 0; // Back to Selection
            await Idle();
            window.CloseSettings();
            var settingsOverlay = (UIElement)window.FindName("SettingsOverlay");
            for (int attempt = 0; attempt < 50 && settingsOverlay.Visibility == Visibility.Visible; attempt++)
            {
                await Task.Delay(20);
                await Idle();
            }
            Check(settingsOverlay.Visibility != Visibility.Visible, "Settings overlay finishes closing");
            Check(store.Settings.MultiSelectOrder == MultiSelectOrder.Selection
                && OrderedTexts().SequenceEqual(new[] { "Text 3", "Text 2", "Text 0" }),
                "Switching back to Selection restores the remembered click order");

            // 4. Directional Shift+click (top-to-bottom vs bottom-to-top).
            window.ApplyRowSelection(1, ModifierKeys.None);
            window.ApplyRowSelection(4, ModifierKeys.Shift);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 1", "Text 2", "Text 3", "Text 4" }),
                "Shift+click downwards orders start-to-end");

            window.ApplyRowSelection(4, ModifierKeys.None);
            window.ApplyRowSelection(1, ModifierKeys.Shift);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2", "Text 1" })
                && ItemAt(4).SelectionOrder == 1 && ItemAt(3).SelectionOrder == 2
                && ItemAt(2).SelectionOrder == 3 && ItemAt(1).SelectionOrder == 4,
                "Shift+click upwards orders anchor-to-target (bottom-to-top)");

            // 5. Directional drag (upwards expansion + shrink + Ctrl+drag base preservation).
            void DragTo(int index) => window.UpdateDragSelection(new Point(120, index * 74 + 20));
            window.BeginRowPointer(4, new Point(120, 4 * 74 + 20), ModifierKeys.None);
            DragTo(2);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2" }),
                $"Upward drag orders start-to-end (actual: {string.Join(", ", OrderedTexts())})");
            DragTo(1); // incremental 1-row expansion
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2", "Text 1" }),
                $"Incremental upward drag appends the newly entered row (actual: {string.Join(", ", OrderedTexts())})");
            DragTo(2); // incremental 1-row shrink
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2" }) && ItemAt(1).SelectionOrder == 0,
                $"Incremental drag shrink removes the tail row and its badge (actual: {string.Join(", ", OrderedTexts())})");
            window.CompleteRowPointer(new Point(120, 2 * 74 + 20));

            // Ctrl+drag preserves base click order first, then appends dragged range directionally.
            window.ApplyRowSelection(0, ModifierKeys.None);
            window.ApplyRowSelection(5, ModifierKeys.Control);
            window.BeginRowPointer(3, new Point(120, 3 * 74 + 20), ModifierKeys.Control);
            DragTo(2);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 0", "Text 5", "Text 3", "Text 2" }),
                $"Ctrl+drag preserves base order and appends directional range (actual: {string.Join(", ", OrderedTexts())})");
            window.CompleteRowPointer(new Point(120, 2 * 74 + 20));

            // Shift+Up/Down keyboard navigation directional range + incremental steps.
            window.ApplyRowSelection(4, ModifierKeys.None);
            Check(await window.HandleHistoryKeyAsync(Key.Up, ModifierKeys.Shift, list), "First Shift+Up handled");
            Check(await window.HandleHistoryKeyAsync(Key.Up, ModifierKeys.Shift, list), "Second Shift+Up handled");
            Check(await window.HandleHistoryKeyAsync(Key.Up, ModifierKeys.Shift, list), "Third Shift+Up handled");
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2", "Text 1" }),
                $"Shift+Up incrementally appends items in upward selection order (actual: {string.Join(", ", OrderedTexts())})");

            Check(await window.HandleHistoryKeyAsync(Key.Down, ModifierKeys.Shift, list), "Shift+Down shrink handled");
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 4", "Text 3", "Text 2" })
                && ItemAt(1).SelectionOrder == 0,
                $"Shrinking Shift+Up range with Shift+Down removes the tail item and its badge (actual: {string.Join(", ", OrderedTexts())})");

            // Ctrl+Shift preserves earlier selection order first, then appends range directionally.
            window.ApplyRowSelection(0, ModifierKeys.None);
            window.ApplyRowSelection(5, ModifierKeys.Control);
            window.ApplyRowSelection(3, ModifierKeys.Control);
            window.ApplyRowSelection(1, ModifierKeys.Control | ModifierKeys.Shift);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 0", "Text 5", "Text 3", "Text 2", "Text 1" }),
                "Ctrl+Shift preserves existing selection order and appends the directional range");

            {
                ClipItem At(int minutes, bool pinned) => new() { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UnixEpoch.AddMinutes(minutes), IsPinned = pinned };
                var rows = new[] { At(1, true), At(9, false), At(5, false) }; var all = rows.Select(row => row.Id).ToArray();
                Check(MultiSelectOrder.OrderSelected(rows, all, all, MultiSelectOrder.NewestFirst).SequenceEqual(new[] { rows[1], rows[2], rows[0] }), "Newest first goes by time: a pinned record at the top does not become the first");
            }

            // 6. Ctrl+A and Escape clear.
            await window.HandleHistoryKeyAsync(Key.A, ModifierKeys.Control, list);
            await Idle();
            Check(OrderedTexts().SequenceEqual(new[] { "Text 0", "Text 1", "Text 2", "Text 3", "Text 4", "Text 5" })
                && ItemAt(0).SelectionOrder == 1 && ItemAt(5).SelectionOrder == 6,
                "Ctrl+A orders all visible records top-to-bottom with 1..N badges");

            await window.HandleHistoryKeyAsync(Key.Escape, ModifierKeys.None, list);
            await Idle();
            Check(window.OrderedSelection().Count == 0
                && Enumerable.Range(0, 6).All(i => ItemAt(i).SelectionOrder == 0 && BadgeAt(i).Visibility == Visibility.Collapsed),
                "Escape clears selection and removes all row badges");

            // 7. Multi-file CF_HDROP payload follows selection order.
            string fileDir = Path.Combine(directory, "files-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fileDir);
            var files = new[] { "a.txt", "b.txt", "c.txt" }.Select(name => Path.Combine(fileDir, name)).ToArray();
            foreach (var file in files) File.WriteAllText(file, Path.GetFileName(file));
            var fileItems = files.Select((path, idx) => new ClipItem
            {
                Kind = ClipKind.File,
                Title = Path.GetFileName(path),
                FilePaths = new List<string> { path },
                CreatedAt = baseTime.AddMinutes(-idx)
            }).ToArray();
            var orderedFiles = new[] { fileItems[2], fileItems[0], fileItems[1] };
            var dropPaths = DecodeDropFiles(WindowsIntegration.BuildClipboardPayload(orderedFiles));
            Check(dropPaths.SequenceEqual(new[] { files[2], files[0], files[1] }),
                "Multi-file CF_HDROP clipboard payload preserves selected order");

            // 8. Holding Ctrl/Shift (auto-repeat PreviewKeyDown) must NOT cancel active smooth wheel motion.
            for (int i = 6; i < 40; i++)
            {
                store.Add(new ClipItem
                {
                    Kind = ClipKind.Text,
                    Title = $"Text {i}",
                    Text = $"Text {i}",
                    CreatedAt = baseTime.AddMinutes(-i)
                });
            }
            window.Refresh();
            await window.PendingSearch;
            await Idle();
            var scroll = FindAll<ScrollViewer>(list).First();
            scroll.ScrollToTop();
            await Idle();
            var source = PresentationSource.FromVisual(list);
            Check(source is not null && scroll.ScrollableHeight > 200, "Expanded fixture is scrollable for Ctrl-hold wheel check");
            Check(list.HandleWheelDelta(-120), "Smooth wheel scroll starts on scrollable history list");
            if (SystemParameters.ClientAreaAnimation)
            {
                Check(list.IsWheelAnimating, "Wheel scroll enters animated state before modifier key repeats");
                foreach (var modifierKey in new[] { Key.LeftCtrl, Key.RightCtrl, Key.LeftShift, Key.RightShift })
                {
                    for (int repeat = 0; repeat < 5; repeat++)
                    {
                        list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, Environment.TickCount, modifierKey)
                        {
                            RoutedEvent = Keyboard.PreviewKeyDownEvent
                        });
                    }
                }
                Check(list.IsWheelAnimating, "Repeated Ctrl/Shift PreviewKeyDown events never cancel active smooth wheel scrolling");
                list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, Environment.TickCount, Key.Down)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });
                Check(!list.IsWheelAnimating, "Non-modifier navigation keys still cancel active smooth wheel scrolling");
            }
        }
        catch (Exception ex)
        {
            error = ex.ToString();
        }
        finally
        {
            File.WriteAllText(
                Path.Combine(directory, "multi-select-order-results.json"),
                JsonSerializer.Serialize(new { passed = error is null, checks, error }, new JsonSerializerOptions { WriteIndented = true }));
            window?.Quit();
            if (window is null) Application.Current.Shutdown(error is null ? 0 : 1);
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }
}
