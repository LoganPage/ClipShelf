using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipShelf;

internal static class HistoryTypeFilterTests
{
    internal static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checks = new List<string>(); string? error = null; MainWindow? window = null;
        void Check(bool success, string name) { if (!success) throw new InvalidOperationException(name); checks.Add(name); }
        try
        {
            string data = Path.Combine(directory, "data");
            var store = new HistoryStore(data);
            var textAlpha = new ClipItem { Kind = ClipKind.Text, Title = "项目 Alpha", Text = "项目 Alpha" };
            var textBeta = new ClipItem { Kind = ClipKind.Text, Title = "备忘 Beta", Text = "备忘 Beta" };
            var fileAlpha = new ClipItem { Kind = ClipKind.File, Title = "Alpha 文件", FilePaths = new() { Path.Combine(directory, "alpha.txt") } };
            var image = new ClipItem { Kind = ClipKind.Image, Title = "示例图片", ImagePath = Path.Combine(directory, "image.png") };
            store.Add(textAlpha); store.Add(textBeta); store.Add(fileAlpha); store.Add(image);
            window = new MainWindow(store, demo: true) { Width = 900, Height = 720, Left = -12000, Top = -12000, ShowActivated = false, ShowInTaskbar = false };
            window.Show(); await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var list = (HistoryListBox)window.FindName("HistoryList");
            var search = (TextBox)window.FindName("SearchBox");
            var emptyTitle = (TextBlock)window.FindName("EmptyTitle");
            var historyBorder = (FrameworkElement)window.FindName("HistoryBorder");
            var transitionOverlay = (FrameworkElement)window.FindName("HistoryTransitionOverlay");
            var filterSelection = (FrameworkElement)window.FindName("TypeFilterSelection");
            Button Filter(string name) => (Button)window.FindName(name);
            void Click(string name) => Filter(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ClipItem[] Visible() => list.Items.Cast<ClipItem>().ToArray();
            async Task Idle() => await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            async Task KeyboardActivate(string name)
            {
                Button button = Filter(name); button.Focus(); await Idle();
                PresentationSource source = PresentationSource.FromVisual(button) ?? throw new InvalidOperationException("Missing presentation source");
                button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
                button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
                await Idle();
            }

            Check(Visible().Length == 4, "All filter initially shows every record");
            Check(transitionOverlay.Visibility == Visibility.Hidden && transitionOverlay.Opacity == 0,
                "Filtering starts without a full-list flash layer");
            var changes = (System.Collections.Specialized.INotifyCollectionChanged)list.ItemsSource;
            int resets = 0;
            changes.CollectionChanged += (_, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
            Click("FilterFileButton");
            Check(Visible().Length == 1 && Visible()[0].Kind == ClipKind.File, "File filter shows only file records");
            Check(list.VirtualizedContainerResetCount == 1,
                "Changing record type clears stale visual containers exactly once");
            Check(ReferenceEquals(Filter("FilterFileButton").ReadLocalValue(Control.BorderBrushProperty), Brushes.Transparent),
                "Destination filter border stays hidden while the shared surface is moving");
            var contentHost = Descendants<ScrollContentPresenter>(list).First();
            var indicatorShift = (TranslateTransform)filterSelection.RenderTransform;
            Rect frameFirst = BoundsInWindow(historyBorder, window);
            double indicatorFirst = indicatorShift.X;
            Check(contentHost.ReadLocalValue(UIElement.RenderTransformProperty) == DependencyProperty.UnsetValue,
                "Type filtering creates no horizontal or vertical history transform");
            await Task.Delay(55); Rect frameMiddle = BoundsInWindow(historyBorder, window);
            double indicatorMiddle = indicatorShift.X;
            await Task.Delay(900); await Idle();
            Rect frameFinal = BoundsInWindow(historyBorder, window);
            Check(!MotionPolicy.Allows(MotionDomain.SharedIndicator)
                || new[] { indicatorFirst, indicatorMiddle, indicatorShift.X }.Distinct().Count() >= 2,
                "Type selection uses an interruptible shared indicator with intermediate values");
            Check(contentHost.ReadLocalValue(UIElement.RenderTransformProperty) == DependencyProperty.UnsetValue
                && Math.Abs(contentHost.Opacity - 1) < .01 && Math.Abs(transitionOverlay.Opacity) < .01
                && transitionOverlay.Visibility == Visibility.Hidden,
                "History filtering never flashes a full-list overlay or leaves a residual layer");
            Check(historyBorder.ReadLocalValue(UIElement.RenderTransformProperty) == DependencyProperty.UnsetValue
                && Math.Abs(historyBorder.Opacity - 1) < .01
                && Near(frameFirst, frameMiddle) && Near(frameFirst, frameFinal),
                "History frame, border, rounded corners and scrollbar remain stationary during filtering");
            Check(new[] { "FilterAllButton", "FilterTextButton", "FilterFileButton", "FilterImageButton" }
                .All(name => ReferenceEquals(Filter(name).ReadLocalValue(Control.BorderBrushProperty), DependencyProperty.UnsetValue)),
                "Filter transition clears every temporary border override after settling");
            Check(resets == 0, "Animated filtering never resets the displayed collection");
            Click("FilterAllButton");
            Check(Visible().Length == 4, "Returning to All is equivalent to no type filter");
            list.ReplaceSelection(new[] { textAlpha, fileAlpha });
            Click("FilterTextButton");
            Check(Visible().Length == 2 && Visible().All(item => item.Kind == ClipKind.Text), "Text filter shows only text records");
            Check(list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItems[0], textAlpha), "Filtering removes hidden selections and preserves visible selections");
            search.Text = "Alpha"; await window.PendingSearch;
            Check(Visible().Length == 1 && Visible()[0].Id == textAlpha.Id, "Type filter and keyword search use AND semantics");
            search.Clear(); await window.PendingSearch;
            Check(Visible().Length == 2 && Visible().All(item => item.Kind == ClipKind.Text), "Clearing the query keeps the active type filter");

            Click("FilterImageButton");
            Check(Visible().Length == 1 && Visible()[0].Kind == ClipKind.Image, "Image filter works on the empty-query fast path");
            store.Remove(new[] { image.Id }); Click("FilterAllButton"); Click("FilterImageButton");
            Check(Visible().Length == 0 && emptyTitle.Text == "没有此类型的记录", "Type-only empty state is distinct from empty history");
            Check(transitionOverlay.Visibility == Visibility.Hidden && Math.Abs(transitionOverlay.Opacity) < .01,
                "Empty filter results do not play a transition");
            Click("FilterAllButton"); search.Text = "绝不匹配"; await window.PendingSearch;
            Check(Visible().Length == 0 && emptyTitle.Text == "没有匹配的记录", "Search empty state is distinct from type filtering");
            search.Clear(); store.Clear(); window.Refresh();
            Check(Visible().Length == 0 && emptyTitle.Text == "还没有历史记录", "Empty history has its own message");

            for (int i = 0; i < 72; i++) store.Add(new ClipItem {
                Kind = i % 3 == 0 ? ClipKind.File : i % 3 == 1 ? ClipKind.Image : ClipKind.Text,
                Title = $"滚动筛选 Alpha {i:D2}", Text = $"Alpha {i:D2}",
                FilePaths = i % 3 == 0 ? new() { Path.Combine(directory, $"scroll-{i:D2}.txt") } : new(),
                ImagePath = i % 3 == 1 ? Path.Combine(directory, $"scroll-{i:D2}.png") : null
            });
            Click("FilterAllButton"); window.Refresh(); await Idle();
            var scroll = Descendants<ScrollViewer>(list).First();
            scroll.ScrollToVerticalOffset(700); await Idle();
            Check(scroll.VerticalOffset > 0, "Long filter fixture can be scrolled away from the top");
            await KeyboardActivate("FilterFileButton");
            Check(StoreFilter(window) == HistoryTypeFilter.File && scroll.VerticalOffset == 0, "Keyboard filter change returns the list to the top");
            scroll.ScrollToVerticalOffset(350); await Idle(); double repeatedOffset = scroll.VerticalOffset;
            await KeyboardActivate("FilterFileButton");
            Check(repeatedOffset > 0 && Math.Abs(scroll.VerticalOffset - repeatedOffset) < .01, "Keyboard activation of the selected filter preserves scroll position");
            int resetCountAfterRepeatedFilter = list.VirtualizedContainerResetCount;
            await KeyboardActivate("FilterFileButton");
            Check(list.VirtualizedContainerResetCount == resetCountAfterRepeatedFilter,
                "Reactivating the current type does not rebuild visual containers");
            search.Text = "Alpha"; await window.PendingSearch; await Idle();
            Check(scroll.VerticalOffset == 0, "Keyword search still resets the filtered list to the top");
            scroll.ScrollToVerticalOffset(250); await Idle();
            await KeyboardActivate("FilterImageButton"); await Task.Delay(100); await window.PendingSearch; await Idle();
            Check(StoreFilter(window) == HistoryTypeFilter.Image && scroll.VerticalOffset == 0,
                $"Changing type while a keyword is active also returns to the top (filter={StoreFilter(window)}, offset={scroll.VerticalOffset:0.###})");
            search.Clear(); await window.PendingSearch;

            Click("FilterFileButton"); store.Flush();
            var reloaded = new HistoryStore(data);
            Check(reloaded.Settings.HistoryTypeFilter == HistoryTypeFilter.File, "Selected type filter persists across restart");
            string invalid = Path.Combine(directory, "invalid"); Directory.CreateDirectory(invalid);
            File.WriteAllText(Path.Combine(invalid, "settings.json"), "{\"HistoryTypeFilter\":\"Unknown\"}");
            Check(new HistoryStore(invalid).Settings.HistoryTypeFilter == HistoryTypeFilter.All, "Unknown persisted filter falls back to All");
            Check(Filter("FilterFileButton").Tag as string == "Selected", "Selected segment exposes a visual and accessibility state");
            var topmost = (Button)window.FindName("AlwaysOnTopButton");
            var topmostRotation = (RotateTransform)window.FindName("AlwaysOnTopPinRotation");
            Check(Math.Abs(topmostRotation.Angle - 35) < .01, "Always-on-top starts as a tilted pin when disabled");
            topmost.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await store.FlushAsync();
            Check(window.Topmost && store.Settings.AlwaysOnTop && topmost.Tag as string == "Selected",
                "Always-on-top applies immediately and exposes its active state");
            await Task.Delay(90);
            Check(!SystemParameters.ClientAreaAnimation || topmostRotation.Angle is > 0 and < 35,
                "Always-on-top pin exposes an interruptible intermediate rotation");
            var settleOn = System.Diagnostics.Stopwatch.StartNew();
            while (Math.Abs(topmostRotation.Angle) >= .01 && settleOn.ElapsedMilliseconds < 1500) await Task.Delay(25);
            Check(Math.Abs(topmostRotation.Angle) < .01, "Always-on-top pin settles vertically when enabled");
            Check(new HistoryStore(data).Settings.AlwaysOnTop, "Always-on-top survives a settings reload");
            topmost.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!window.Topmost && !store.Settings.AlwaysOnTop, "Always-on-top can be switched off without affecting the window");
            var settleOff = System.Diagnostics.Stopwatch.StartNew();
            while (Math.Abs(topmostRotation.Angle - 35) >= .01 && settleOff.ElapsedMilliseconds < 1500) await Task.Delay(25);
            Check(Math.Abs(topmostRotation.Angle - 35) < .01, "Always-on-top pin returns to its tilted disabled angle");

            // Watched-folder classification & multi-select dropdown filtering.
            await RunFolderFilterChecksAsync(directory, checks, Check);
        }
        catch (Exception ex) { error = ex.ToString(); }
        File.WriteAllText(Path.Combine(directory, "type-filter-results.json"), JsonSerializer.Serialize(new { passed = error is null, checks, error }, new JsonSerializerOptions { WriteIndented = true }));
        if (window is not null) window.Quit(); else Application.Current.Shutdown(error is null ? 0 : 1);
    }

    private static async Task RunFolderFilterChecksAsync(string directory, ICollection<string> checks, Action<bool, string> check)
    {
        // 1. Disambiguation labels for duplicate leaf names (including CrossDevice).
        var sampleFolders = new List<WatchedFolder>
        {
            new() { Path = @"E:\SampleFolders\Pictures\Screenshots", Content = WatchedFolder.Files },
            new() { Path = @"C:\SampleFolders\CrossDevice\Phone A (1)\storage\Pictures\Screenshots", Content = WatchedFolder.Files },
            new() { Path = @"C:\SampleFolders\CrossDevice\Phone A (1)\storage\DCIM\Camera", Content = WatchedFolder.Images },
            new() { Path = @"E:\SampleFolders\下载", Content = WatchedFolder.Files, IncludeSubfolders = true }
        };
        var labels = HistoryFolderFilter.BuildOptions(sampleFolders);
        check(labels.Count == 4
            && labels[0].Label == "Screenshots (E:)"
            && labels[1].Label == "Screenshots (Phone A (1))"
            && labels[2].Label == "Camera"
            && labels[3].Label == "下载",
            $"Folder filter disambiguates colliding names cleanly ({string.Join(", ", labels.Select(l => l.Label))})");

        sampleFolders[1].Name = "手机截图"; sampleFolders[1].Enabled = false; sampleFolders[2].Name = "下载";
        var named = HistoryFolderFilter.BuildOptions(sampleFolders).Select(option => option.Label).ToArray();
        check(named.SequenceEqual(["Screenshots", "手机截图", "下载 #2", "下载"]), $"Custom folder names replace the folder's own, stay unique, and remain for switched-off folders ({string.Join(", ", named)})");

        // 2. End-to-end dropdown UI + multi-select filtering + type/search composition + folder removal pruning.
        string folderData = Path.Combine(directory, "folder-filter-data");
        string pcShots = Path.Combine(directory, "PC", "Pictures", "Screenshots");
        string phoneShots = Path.Combine(directory, "CrossDevice", "Phone A (1)", "storage", "Pictures", "Screenshots");
        string phoneCam = Path.Combine(directory, "CrossDevice", "Phone A (1)", "storage", "DCIM", "Camera");
        string downloads = Path.Combine(directory, "Downloads");
        string downloadsSub = Path.Combine(downloads, "sub");
        Directory.CreateDirectory(pcShots); Directory.CreateDirectory(phoneShots);
        Directory.CreateDirectory(phoneCam); Directory.CreateDirectory(downloadsSub);

        var store = new HistoryStore(folderData);
        store.Settings.WatchScreenshots = false;
        store.Settings.WatchedFolders = new List<WatchedFolder>
        {
            new() { Path = pcShots, Content = WatchedFolder.Files },
            new() { Path = phoneShots, Content = WatchedFolder.Files },
            new() { Path = phoneCam, Content = WatchedFolder.Images },
            new() { Path = downloads, Content = WatchedFolder.Files, IncludeSubfolders = true }
        };

        var clipText = new ClipItem { Kind = ClipKind.Text, Title = "普通剪贴板文字 Alpha", Text = "普通剪贴板文字 Alpha" };
        var pcImg = new ClipItem { Kind = ClipKind.Image, Title = "pc-shot.png", SourcePath = Path.Combine(pcShots, "pc-shot.png"), ImagePath = Path.Combine(folderData, "pc.png") };
        var phoneImg = new ClipItem { Kind = ClipKind.Image, Title = "Screenshot_phone.jpg", SourcePath = Path.Combine(phoneShots, "Screenshot_phone.jpg"), ImagePath = Path.Combine(folderData, "phone.png") };
        var camImg = new ClipItem { Kind = ClipKind.Image, Title = "海边日落.jpg", SourcePath = Path.Combine(phoneCam, "海边日落.jpg"), ImagePath = Path.Combine(folderData, "cam.png") };
        var dlFile = new ClipItem { Kind = ClipKind.File, Title = "Alpha-report.pdf", FilePaths = new() { Path.Combine(downloadsSub, "Alpha-report.pdf") }, SourcePath = Path.Combine(downloadsSub, "Alpha-report.pdf") };
        var dlImg = new ClipItem { Kind = ClipKind.Image, Title = "dl-banner.png", SourcePath = Path.Combine(downloadsSub, "dl-banner.png"), ImagePath = Path.Combine(folderData, "dl.png") };
        store.Add(clipText); store.Add(pcImg); store.Add(phoneImg); store.Add(camImg); store.Add(dlFile); store.Add(dlImg);

        var window = new MainWindow(store, demo: true) { Width = 760, Height = 610, Left = -12000, Top = -12000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            async Task Idle() { await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
            await Idle();

            var list = (HistoryListBox)window.FindName("HistoryList");
            var search = (TextBox)window.FindName("SearchBox");
            var dropdownButton = (Button)window.FindName("FolderFilterButton");
            var dropdownText = (TextBlock)window.FindName("FolderFilterButtonText");
            var headerPanel = (StackPanel)window.FindName("FolderFilterHeaderPanel");
            var foldersPanel = (StackPanel)window.FindName("FolderFilterFoldersPanel");
            var footerPanel = (StackPanel)window.FindName("FolderFilterFooterPanel");
            var foldersScroll = (ScrollViewer)window.FindName("FolderFilterFoldersScroll");
            var popupHost = (FrameworkElement)window.FindName("FolderFilterPopupHost");
            var popupSurface = (Border)window.FindName("FolderFilterPopupSurface");
            ClipItem[] Visible() => list.Items.Cast<ClipItem>().ToArray();
            void ClickType(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            IEnumerable<Button> PopupButtons() => headerPanel.Children.OfType<Button>()
                .Concat(foldersPanel.Children.OfType<Button>())
                .Concat(footerPanel.Children.OfType<Button>());
            void ClickPopupOption(string optionName)
            {
                window.RebuildFolderFilterPopup();
                var btn = PopupButtons().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == optionName);
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void LayoutPopup()
            {
                popupHost.Measure(new Size(340, 640));
                popupHost.Arrange(new Rect(popupHost.DesiredSize));
                popupHost.UpdateLayout();
            }

            // Source folder labels in row subtitles.
            check(clipText.SourceFolderLabel is null && !clipText.MetaLabel.Contains("Screenshots"),
                "Ordinary clipboard records keep their clean subtitle with no folder label");
            check(phoneImg.SourceFolderLabel == "Screenshots (Phone A (1))" && phoneImg.MetaLabel.Contains("Screenshots (Phone A (1))"),
                "Phone screenshot row subtitle displays disambiguated folder label");
            check(pcImg.SourceFolderLabel == "Screenshots (PC)" && camImg.SourceFolderLabel == "Camera" && dlFile.SourceFolderLabel == "Downloads",
                "PC screenshot, camera photo, and nested watched-folder file resolve to their owner folders");

            // Default dropdown state & Fluent 2 popup geometry / alignment checks.
            check(dropdownButton.Visibility == Visibility.Visible && dropdownText.Text == "全部来源" && Visible().Length == 6,
                "Dropdown capsule is visible and starts at All sources");
            window.RebuildFolderFilterPopup();
            LayoutPopup();
            var optionRows = headerPanel.Children.OfType<Button>().Concat(foldersPanel.Children.OfType<Button>()).ToArray();
            var labelLefts = optionRows.Select(btn =>
            {
                var title = ((Grid)btn.Content).Children.OfType<TextBlock>().First();
                return title.TransformToAncestor(popupSurface).Transform(new Point(0, 0)).X;
            }).ToArray();
            var countRights = optionRows.Select(btn =>
            {
                var count = ((Grid)btn.Content).Children.OfType<TextBlock>().Last();
                return count.TransformToAncestor(popupSurface).Transform(new Point(count.ActualWidth, 0)).X;
            }).ToArray();
            check(labelLefts.Length == 6 && labelLefts.Max() - labelLefts.Min() < 0.5,
                $"All folder popup row labels align strictly on the same left column (spread={labelLefts.Max() - labelLefts.Min():0.##})");
            check(optionRows.All(btn => ((Grid)btn.Content).Children[0] is Border { Width: 16, Height: 16 }),
                "Every selectable popup row including All sources renders a consistent 16x16 checkbox box");
            check(countRights.Length == 6 && countRights.Max() - countRights.Min() < 0.5,
                $"All folder popup row counts right-align cleanly (spread={countRights.Max() - countRights.Min():0.##})");
            var selectedRowBorder = optionRows[0].Template.FindName("RowSurface", optionRows[0]) as Border;
            check(selectedRowBorder is not null && ReferenceEquals(selectedRowBorder.Background, Application.Current.FindResource("SelectedBrush")),
                "Selected popup row uses SelectedBrush tint instead of opaque white SearchBrush");
            check(foldersScroll.ComputedVerticalScrollBarVisibility == Visibility.Collapsed,
                "Popup shows no unnecessary vertical scrollbar for 4 watched folders");
            var manageBtn = footerPanel.Children.OfType<Button>().Single();
            var manageRect = manageBtn.TransformToAncestor(popupSurface).TransformBounds(new Rect(new Point(), manageBtn.RenderSize));
            check(manageRect.Height >= 33.5 && manageRect.Bottom <= popupSurface.ActualHeight - 3.0,
                "Footer manage-folders menu row renders unclipped inside the popup surface");

            // Render Light & Dark screenshots (default + multi-selected) for visual verification.
            await SavePopupSnapshotAsync(window, popupHost, store, "Light", Path.Combine(directory, "folder-popup-light-all.png"));
            await SavePopupSnapshotAsync(window, popupHost, store, "Dark", Path.Combine(directory, "folder-popup-dark-all.png"));

            // Toggle two folders directly through the popup rows (multi-select).
            ClickPopupOption("Screenshots (Phone A (1))"); await Idle();
            check(Visible().Length == 1 && Visible()[0].Id == phoneImg.Id && dropdownText.Text == "Screenshots (Phone A (1))",
                "Selecting one watched folder shows its label on the capsule and filters to its records");
            ClickPopupOption("Camera"); await Idle();
            check(Visible().Length == 2 && Visible().Any(i => i.Id == phoneImg.Id) && Visible().Any(i => i.Id == camImg.Id) && dropdownText.Text == "已选 2 项",
                "Selecting a second watched folder combines both and summarizes count on the capsule");

            await SavePopupSnapshotAsync(window, popupHost, store, "Light", Path.Combine(directory, "folder-popup-light-multi.png"));
            await SavePopupSnapshotAsync(window, popupHost, store, "Dark", Path.Combine(directory, "folder-popup-dark-multi.png"));
            store.Settings.Theme = "System"; ThemeManager.Apply(store.Settings);
            await Task.Delay(250); await Idle();

            // Composes with keyword search.
            search.Text = "海边日落"; await window.PendingSearch; await Idle();
            check(Visible().Length == 1 && Visible()[0].Id == camImg.Id,
                $"Multi-select folder filter + keyword search use AND semantics (visible={string.Join(",", Visible().Select(i => i.Title))})");
            search.Clear(); await window.PendingSearch; await Idle();

            // Reset via "全部来源" option, then test folder + type sub-filters (All / Text / File / Image).
            ClickPopupOption("全部来源"); await Idle();
            check(Visible().Length == 6 && dropdownText.Text == "全部来源", "All sources option clears active folder selections");
            ClickPopupOption("Downloads"); await Idle();
            check(Visible().Length == 2, "Selecting Downloads shows both its file and image records");
            ClickType("FilterFileButton"); await Idle();
            check(Visible().Length == 1 && Visible()[0].Id == dlFile.Id, "Folder filter + File type filter intersect cleanly");
            ClickType("FilterImageButton"); await Idle();
            check(Visible().Length == 1 && Visible()[0].Id == dlImg.Id, "Folder filter + Image type filter intersect cleanly");
            ClickType("FilterTextButton"); await Idle();
            check(Visible().Length == 0 && ((TextBlock)window.FindName("EmptyTitle")).Text == "所选文件夹下没有此类型的记录",
                "Folder + Text empty state clearly explains why no records match");
            ClickType("FilterAllButton"); await Idle();

            // ClipboardOnly scope.
            ClickPopupOption("全部来源"); ClickPopupOption("仅剪贴板"); await Idle();
            check(Visible().Length == 1 && Visible()[0].Id == clipText.Id && dropdownText.Text == "仅剪贴板",
                "ClipboardOnly scope isolates ordinary clipboard records from watched folders");

            // Persistence across restart + pruning when a watched folder is removed.
            ClickPopupOption("Camera"); await Idle();
            store.Flush();
            var reloaded = new HistoryStore(folderData);
            check(reloaded.Settings.HistoryFolderFilters.Count == 2
                && reloaded.Settings.HistoryFolderFilters.Contains(HistoryFolderFilter.ClipboardOnly),
                "Multi-select HistoryFolderFilters persist across restart");

            window.ApplyFolderFilterSelection(new List<string> { phoneCam }); await Idle();
            window.RemoveWatchedFolder(phoneCam); await Idle();
            check(dropdownText.Text == "全部来源" && Visible().Length == 6 && store.Settings.HistoryFolderFilters.Count == 0,
                "Removing the currently filtered watched folder prunes stale selection and restores All sources");
        }
        finally { window.Close(); }
    }

    private static async Task SavePopupSnapshotAsync(MainWindow window, FrameworkElement popupHost, HistoryStore store, string theme, string path)
    {
        store.Settings.Theme = theme;
        ThemeManager.Apply(store.Settings);
        // Let ThemeTransition surface cross-fade settle so snapshots reflect the target theme cleanly.
        await Task.Delay(250);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        window.RebuildFolderFilterPopup();
        popupHost.Measure(new Size(340, 640));
        popupHost.Arrange(new Rect(popupHost.DesiredSize));
        popupHost.UpdateLayout();

        const double scale = 1.5;
        int width = Math.Max(1, (int)Math.Ceiling((popupHost.ActualWidth + 16) * scale));
        int height = Math.Max(1, (int)Math.Ceiling((popupHost.ActualHeight + 16) * scale));
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen())
        {
            var bg = (Brush)Application.Current.FindResource("BackgroundBrush");
            dc.DrawRectangle(bg, null, new Rect(0, 0, popupHost.ActualWidth + 16, popupHost.ActualHeight + 16));
            dc.PushTransform(new TranslateTransform(8, 8));
            dc.DrawRectangle(new VisualBrush(popupHost), null, new Rect(0, 0, popupHost.ActualWidth, popupHost.ActualHeight));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(backdrop);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static string StoreFilter(MainWindow window) => HistoryTypeFilter.Normalize(window.Store.Settings.HistoryTypeFilter);

    private static Rect BoundsInWindow(FrameworkElement element, Window window) =>
        element.TransformToAncestor(window).TransformBounds(new Rect(new Point(), element.RenderSize));

    private static bool Near(Rect left, Rect right) => Math.Abs(left.X - right.X) < .01
        && Math.Abs(left.Y - right.Y) < .01 && Math.Abs(left.Width - right.Width) < .01
        && Math.Abs(left.Height - right.Height) < .01;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }
}
