using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

/// <summary>The dev motion set, its isolation from the shipped build, and the demo window.</summary>
internal static class MotionDemoTests
{
    internal static async Task RunAsync(string directory)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Directory.CreateDirectory(directory);
        var checks = new List<string>(); var failed = new List<string>(); string? error = null; Window? window = null;
        void Check(bool condition, string name) { if (condition) checks.Add(name); else failed.Add(name); } // All failures of a run are reported together; any one fails it.
        try
        {
            var shipped = new Dictionary<string, MotionSpec>
            {
                ["Hover"] = new(30, 1), ["Press"] = new(38, 1), ["PressRelease"] = new(28, .85), ["Selection"] = new(30, 1),
                ["SharedIndicator"] = new(20, 1, .02, .1), ["IndicatorLead"] = new(34, 1, .02, .1), ["IndicatorTrail"] = new(17, 1, .02, .1),
                ["Overlay"] = new(34, 1, .01, .6), ["Sheet"] = new(32, 1, .015, .8), ["SheetExit"] = new(32, 1, .015, .8),
                ["Preview"] = new(24, 1, .015, .6), ["PreviewExit"] = new(24, 1, .015, .6), ["ListLayout"] = new(21, 1, .05, .5),
                ["Insert"] = new(25, 1, .002, .05), ["InsertFade"] = new(25, 1, .002, .05), ["Remove"] = new(28, 1, .002, .05),
                ["ListCrossfadeOut"] = new(22, 1, .002, .05), ["ListCrossfadeIn"] = new(22, 1, .002, .05),
                ["Toggle"] = new(30, 1), ["PinTurn"] = new(30, 1)
            };
            MotionSpec Token(string name) => (MotionSpec)typeof(MotionTokens).GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            void CheckShipped(string launch)
            {
                Check(!RuntimeFeatureSwitches.FluidMotion && shipped.All(pair => Token(pair.Key) == pair.Value)
                    && MotionTokens.PressScale == .98 && MotionTokens.SheetOffset == 8 && MotionTokens.SheetScale == .992
                    && MotionTokens.ListEnterOffset == 8 && MotionTokens.PreviewScale == .97 && MotionTokens.PreviewOffset == 8
                    && MotionTokens.Stagger(5) == 0 && RuntimeFeatureSwitches.MotionTimeScale == 1, launch + " uses exactly the shipped motion values");
            }
            RuntimeFeatureSwitches.Configure(Array.Empty<string>()); CheckShipped("A classic test fixture");
            RuntimeFeatureSwitches.SetMotionProfile(MotionProfile.Bold); RuntimeFeatureSwitches.SetMotionTimeScale(.2); CheckShipped("A classic test fixture, even when asked for the new set,");
            RuntimeFeatureSwitches.Configure(["--lab", "--motion-profile=shipped"]); CheckShipped("--lab --motion-profile=shipped");

            RuntimeFeatureSwitches.ClassicFixture = false;
            RuntimeFeatureSwitches.Configure(Array.Empty<string>());
            Check(RuntimeFeatureSwitches.PanelLayout && RuntimeFeatureSwitches.BoldMotion && !RuntimeFeatureSwitches.OpenLabOnStart, "A normal launch uses the panel layout and bold motion without the lab");
            RuntimeFeatureSwitches.Configure(["--layout=classic", "--motion-profile=shipped"]);
            Check(!RuntimeFeatureSwitches.PanelLayout, "--layout=classic brings the earlier window back"); CheckShipped("--motion-profile=shipped");
            RuntimeFeatureSwitches.ClassicFixture = true;

            var toast = new Border { Width = 80, Height = 20, Visibility = Visibility.Collapsed };
            window = new Window { Width = 200, Height = 100, Left = -12000, Top = -12000, ShowInTaskbar = false, ShowActivated = false, Content = toast };
            window.Show();
            RuntimeFeatureSwitches.Configure(Array.Empty<string>());
            ToastMotion.Show(toast);
            Check(toast.Visibility == Visibility.Visible && toast.Opacity == 1 && !MotionDriver.Current.HasChannels(toast), "The shipped toast appears at once");
            ToastMotion.Hide(toast);
            Check(toast.Visibility == Visibility.Collapsed && !MotionDriver.Current.HasChannels(toast), "The shipped toast disappears at once");

            RuntimeFeatureSwitches.Configure(["--lab"]);
            Check(RuntimeFeatureSwitches.BoldMotion, "--lab turns the bold motion set on");
            foreach (var profile in new[] { MotionProfile.Fluid, MotionProfile.Bold })
            {
            RuntimeFeatureSwitches.SetMotionProfile(profile);
            foreach (string name in shipped.Keys)
            {
                var motion = new MotionValue(0, Token(name)); motion.Retarget(1, Token(name));
                double time = 0, peak = 0, near = 0;
                while (motion.IsActive && time < 2) { motion.Advance(1d / 240); time += 1d / 240; peak = Math.Max(peak, motion.Current); if (Math.Abs(1 - motion.Current) > .02) near = time; }
                Check(!motion.IsActive && near < (profile == MotionProfile.Bold ? .6 : .4) && peak < 1.25, $"{profile} {name} is within 2% in {near * 1000:F0} ms, overshoot {(peak - 1) * 100:F1}%");
            }
            }
            Check(MotionTokens.Stagger(100) <= .33, "A full screen of rows adds at most 330 ms of stagger");

            ToastMotion.Show(toast); ToastMotion.Hide(toast); ToastMotion.Show(toast);
            await WaitFor(() => !MotionDriver.Current.HasChannels(toast));
            Check(toast.Visibility == Visibility.Visible && toast.Opacity == 1, "A toast shown again while leaving stays visible");
            ToastMotion.Hide(toast); await WaitFor(() => toast.Visibility == Visibility.Collapsed);
            Check(toast.Opacity == 1 && !MotionDriver.Current.HasChannels(toast), "A finished toast leaves no channel or stale opacity");

            toast.Visibility = Visibility.Visible;
            double held = 0; var timer = Stopwatch.StartNew(); double startedAt = -1;
            MotionDriver.Current.Animate(toast, "delay", 0, 1, MotionTokens.Press, value => { held = value; if (startedAt < 0) startedAt = timer.Elapsed.TotalMilliseconds; }, delay: .15);
            await WaitFor(() => !MotionDriver.Current.HasChannels(toast));
            Check(held == 1 && startedAt >= 100, $"A staggered channel holds its start value first ({startedAt:F0} ms)");
            window.Close(); window = null;

            ThemeManager.Apply(new AppSettings { Theme = "Light" });
            var demo = new MotionDemoWindow { Left = -12000, Top = -12000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            window = demo; demo.Show();
            for (int index = 0; index < demo.Scenes.Count; index++)
            {
                Task run = demo.PlayAsync(index);
                await Task.Delay(index == 3 ? 620 : index is 2 or 4 ? 420 : 370);
                Capture(demo, Path.Combine(directory, $"scene-{index + 1}-moving.png"));
                await run;
                await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
                Capture(demo, Path.Combine(directory, $"scene-{index + 1}-settled.png"));
                Check(!MotionDriver.Current.IsRendering, $"Scene {index + 1} plays and releases the render loop");
                if (index == demo.Scenes.Count - 1)
                {
                    ThemeManager.Apply(new AppSettings { Theme = "Dark" }); await Task.Delay(600);
                    Capture(demo, Path.Combine(directory, "dark.png"));
                }
                if (index == 3) Check(demo.Rows.Count == 4 && Descendants<ListBoxItem>(demo).All(row => row.Opacity == 1
                    && (row.RenderTransform as TranslateTransform)?.Y is null or 0), "List scene ends with every row at rest");
            }
            Task first = demo.PlayAsync(3); await Task.Delay(300); Task second = demo.PlayAsync(7); await first;
            Check(!second.IsCompleted, "Starting another scene stops the one playing"); demo.Close(); await second;
            window = null;
            Check(true, "Closing the demo mid-scene is clean");

            // The real main window in dev mode, on a throwaway store and without clipboard integration.
            var store = new HistoryStore(Path.Combine(directory, "store-" + Guid.NewGuid().ToString("N")));
            DemoContent.Add(store);
            new PanelTuning().Save(store.DirectoryPath); // These checks walk from one fixed look through all others, whatever the app starts with.
            var main = new MainWindow(store, true) { Left = -12000, Top = -12000, ShowActivated = false };
            window = main; main.Show(); await Task.Delay(400);
            main.OpenLabWindow(); main.OpenMotionDemo(); await Task.Delay(300);
            var lab = Application.Current.Windows.OfType<LabWindow>().Single();
            Capture(lab, Path.Combine(directory, "lab.png"));
            {
                var keep = Descendants<CheckBox>(lab).Single(part => part.Name == "BoardOnTopToggle"); Check(lab.Topmost && keep.IsChecked == true && lab.ResizeMode == ResizeMode.CanMinimize && lab.ShowInTaskbar, "The board starts on top and can be minimised");
                keep.IsChecked = false; Check(!lab.Topmost && !PanelTuning.Load(store.DirectoryPath).BoardOnTop, "It need not stay on top, and that is kept"); keep.IsChecked = true; Check(lab.Topmost, "and may again");
                lab.WindowState = WindowState.Minimized; await Task.Delay(120); main.OpenLabWindow(); await Task.Delay(120); Check(lab.WindowState == WindowState.Normal && lab.IsVisible, "Opened again, a minimised board comes back");
            }
            {
                // Each way the settings can come and go ends where it should, keeps no trace, and is marked on the board.
                foreach (var (way, label) in PanelTuning.SettingsWays)
                {
                    var key = Descendants<Button>(lab).Single(button => Equals(button.Content, label)); key.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(1000);
                    Check(main.SettingsOverlay.IsVisible && main.SettingsCardShift.X == 0 && main.Tuning.SettingsWay == way && Equals(key.Tag, "Selected"), $"Settings way {way}: open and in place, marked on the board");
                    await Task.Delay(1200); Check(!main.SettingsOverlay.IsVisible && main.HistoryHost.RenderTransform.Value.OffsetX == 0, $"Settings way {way}: closed again, the shelf in its place");
                }
                var usual = Descendants<Button>(lab).Single(button => Equals(button.Content, "苹果 利落")); main.ShowSettingsWay("AppleSnappy"); await Task.Delay(2200); Check(Equals(usual.Tag, "Selected") && PanelTuning.Decided.SettingsWay == "AppleSnappy" && PanelTuning.Decided.WithoutBoard().SettingsWay == "AppleSnappy", "The way the user chose is back, and every build starts with it");
            }
            async Task Settle() { await Task.Delay(120); await WaitFor(() => MotionDriver.Current.ActiveCount == 0); }
            Check(main.Width == MainWindow.PanelWidth && main.Height == MainWindow.PanelHeight && main.HistoryList.ActualWidth <= main.ActualWidth, "Dev mode opens as the narrow panel");
            ListBoxItem[] LiveRows() => Descendants<ListBoxItem>(main.HistoryList).Where(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0).ToArray();
            async Task Idle() { await Task.Delay(80); await WaitFor(() => MotionDriver.Current.ActiveCount == 0); }
            string picture = Path.Combine(directory, "fixture.png"); Capture(main, picture);
            store.Add(new ClipItem { Kind = ClipKind.Image, Title = "窗口截图.png", ImagePath = picture, SourcePath = picture });
            foreach (string style in PanelStyle.All)
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    ThemeManager.Apply(new AppSettings { Theme = theme }); main.ApplyPanelStyle(style); store.Settings.PanelStyle = style;
                    main.HistoryList.UnselectAll(); await Task.Delay(500); await Idle(); string name = Path.Combine(directory, $"look-{style}-{theme}");
                    var heights = LiveRows().Select(row => row.ActualHeight).Distinct().ToArray();
                    Check(heights.Length == 1 && Math.Abs(heights[0] - main.PanelRowHeight) < .01, $"{style}: rows match the height that scrolling and dragging assume ({string.Join(", ", heights)})");
                    Check(main.TypeFilterBar.IsVisible && main.TypeFilterSelection.ActualWidth > 40, $"{style}: the sliding type filter is there");
                    Check(LiveRows().Where(row => row.DataContext is ClipItem { Kind: not ClipKind.Image }).All(row => Descendants<RecordTypeIcon>(row).Single() is { IsVisible: true, Opacity: 1, ActualWidth: > 30 })
                        && LiveRows().Select(row => ((ClipItem)row.DataContext).Kind).Distinct().Count() == 3, $"{style}: every text and file record carries its type icon");
                    var pictures = LiveRows().Where(row => row.DataContext is ClipItem { Kind: ClipKind.Image }).ToArray();
                    Check(pictures.Length > 0 && pictures.All(row => Descendants<Image>(row).Single(image => image.Name == "Thumbnail") is { IsVisible: true, Source: not null }), $"{style}: pictures show their thumbnail");
                    PanelMotion.SetRevealed(Descendants<StackPanel>(LiveRows()[4]).Single(part => part.Name == "RowActions"), true); await Idle();
                    Capture(main, name + ".png");
                    main.HistoryList.SelectedIndex = 2; await Idle(); await Task.Delay(150); Capture(main, name + "-one.png");
                    main.HistoryList.SelectedItems.Add(main.HistoryList.Items[3]); await Idle(); await Task.Delay(150); Capture(main, name + "-two.png");
                    main.OpenSettings(); await Task.Delay(700); await Idle(); Capture(main, name + "-settings.png");
                    var panel = (SettingsPanel)main.SettingsContent.Content;
                    if (theme == "Dark")
                        foreach (var title in new[] { "监听文件夹", "数据与清理" })
                        { panel.ShowPage(title); panel.OpenFolds(true); await Task.Delay(90); await Idle(); Capture(main, $"{name}-page-{(title == "监听文件夹" ? "folders" : "data")}.png"); panel.ResetPages(); await Idle(); }
                    if (theme == "Light")
                        foreach (var (title, index) in panel.PageTitles.Select((title, index) => (title, index)))
                        {
                            panel.ShowPage(title); await Task.Delay(90); await Idle();
                            if (style == PanelStyle.Quiet || index is 0 or 6) Capture(main, Path.Combine(directory, $"page-{style}-{index}.png"));
                            var clipped = Descendants<FrameworkElement>(panel).Where(element => element.IsVisible && element is TextBlock or Control && element.ActualWidth > 0
                                && element.TranslatePoint(new Point(element.ActualWidth, 0), panel).X > panel.ActualWidth + 1).Select(element => $"{element.GetType().Name} {(element as TextBlock)?.Text ?? element.Name}").ToArray();
                            Check(clipped.Length == 0, $"{style}: every control on {title} fits " + string.Join(" | ", clipped.Take(5)));
                            var uneven = Descendants<Border>(panel).Where(border => border.Name == "SettingsGroupCard" && border.IsVisible).SelectMany(border => ((StackPanel)border.Child).Children.OfType<FrameworkElement>()).Where(line => line.IsVisible && line is CheckBox or Grid { ColumnDefinitions.Count: 2 }
                                && Math.Abs(line.ActualHeight + line.Margin.Top + line.Margin.Bottom - (line is Grid { RowDefinitions.Count: 2 } two && two.RowDefinitions[0].Height.Value == 32 ? 68 : 32)) > .6) /* options under their label: that line, and one for them */.Select(line => $"{(line as CheckBox)?.Content ?? Descendants<TextBlock>(line).First().Text} {line.ActualHeight}+{line.Margin}").ToArray();
                            Check(uneven.Length == 0, $"{style}: the lines of {title} keep one rhythm {string.Join(" | ", uneven)}");
                            foreach (var lines in Descendants<Border>(panel).Where(border => border.Name == "SettingsGroupCard" && border.IsVisible).Select(border => ((StackPanel)border.Child).Children.OfType<FrameworkElement>().Where(line => line.IsVisible).ToArray()))
                                for (int at = 1; at + 1 < lines.Length; at++)
                                {
                                    if (lines[at] is not TextBlock { FontSize: 12 } note || lines[at - 1] is TextBlock or StackPanel || lines[at + 1] is TextBlock) continue;
                                    double Y(FrameworkElement part, double inside) => part.TranslatePoint(new Point(0, inside), panel).Y; var above = Descendants<TextBlock>(lines[at - 1]).First(); var below = Descendants<TextBlock>(lines[at + 1]).First();
                                    double near = Y(note, 0) - Y(above, above.ActualHeight), far = Y(below, 0) - Y(note, note.ActualHeight); Check(near < 5 && far >= 12, $"{style}: on {title} a note stands by the line it explains ({note.Text}: {near:0.#} above, {far:0.#} below)");
                                }
                            // Small print is what this page had too much of: closed, a page may keep two short lines of it.
                            string[] small = Descendants<TextBlock>(panel).Where(text => text.IsVisible && text.TextWrapping == TextWrapping.Wrap && text.FontSize <= 12 && text.Parent is not Grid && text.TemplatedParent is not CheckBox && VisualTreeHelper.GetParent(text) is not ContentPresenter { TemplatedParent: CheckBox } && text.Text.Length > 0).Select(text => text.Text).ToArray();
                            Check(small.Length <= 2 && small.All(text => text.Length <= 24), $"{style}: {title} explains itself without paragraphs ({string.Join(" | ", small)})");
                            Check(Descendants<CheckBox>(panel).Where(toggle => toggle.IsVisible).All(toggle => toggle.Template.FindName("knob", toggle) is FrameworkElement { RenderTransform: TranslateTransform shift }
                                && shift.X == (toggle.IsChecked == true ? 20 : 0)), $"{style}: toggles on {title} show their real state");
                            var groups = Descendants<Border>(panel).Where(border => border.Name == "SettingsGroupCard" && border.IsVisible).ToArray();
                            double start = main.FlatSettings ? 44 : 16, last = main.FlatSettings ? 24 : 16; /* On a white page a category has no card; what it holds stands 20 in, beside its rail. */ Check(groups.All(border => Math.Abs(border.TranslatePoint(new Point(), main).X - start) < 1.01 && Math.Abs(main.ActualWidth - last - border.TranslatePoint(new Point(border.ActualWidth, 0), main).X) < 1.01), $"{style}: groups on {title} keep both key lines");
                            panel.OpenFolds(true); await Task.Delay(60); await Idle();
                            {
                                // The same two levels as the records: what is read in the body size, what goes with it (values, small names, words on keys) in the lesser one.
                                var inside = Descendants<Border>(panel).First(part => part.Name == "SettingsGround" && part.IsVisible); string muted = main.FindResource("MutedBrush").ToString()!;
                                bool Key(DependencyObject part) { for (DependencyObject? up = part; up is not null && up != inside; up = VisualTreeHelper.GetParent(up)) if (up is TextBox || up is Button { Content: not Panel } || up is Button { Name: { } name } && name.StartsWith("PanelStyle")) return true; return false; }
                                // What is open has a bold name on every level.
                                bool Opened(DependencyObject part) { for (DependencyObject? up = part; up is not null && up != inside; up = VisualTreeHelper.GetParent(up)) if (up is Button && AutomationProperties.GetItemStatus(up) == "已展开") return true; return false; }
                                bool Below(DependencyObject part, string name) { for (DependencyObject? up = part; up is not null && up != inside; up = VisualTreeHelper.GetParent(up)) if (up is FrameworkElement { Name: { } own } && own == name) return true; return false; }
                                var odd = Descendants<TextBlock>(inside).Where(text => text.IsVisible && text.Text.Length > 0 && !text.FontFamily.Source.Contains("Icons") && !(text.Name == "PhoneLinkGuideText") && !(text.Parent is FilterLabel.ChoiceWords words && text == words.Heavy) /* a chosen option is bold */ && !Below(text, "PhoneLinkGuide") && !Below(text, "AppLetter") /* the letter on an app's sign is a picture */ && (text.FontWeight != FontWeights.Normal && !Opened(text) && text.Name != "GroupLabel" /* the name over a group is heavier than its lines */ || !(text.Foreground.ToString() == muted && !text.IsEnabled && !Key(text) ? new[] { main.Tuning.BodySize, main.Tuning.CaptionSize } /* in a line that cannot be used now both its name and its value are grey */ : new[] { Key(text) || text.Foreground.ToString() == muted ? main.Tuning.CaptionSize : main.Tuning.BodySize }).Contains(text.FontSize))).Select(text => $"{text.Text} {text.FontSize} {text.FontWeight}").ToArray();
                                Check(odd.Length == 0, $"{style}: the words of {title} keep to the two levels of the records ({string.Join(" | ", odd.Take(14))})");
                            }
                            if (style == PanelStyle.Quiet) Capture(main, Path.Combine(directory, $"page-open-{index}.png"));
                            var cut = Descendants<FrameworkElement>(panel).Where(element => element.IsVisible && element is TextBlock or Control && element.ActualWidth > 0
                                && element.TranslatePoint(new Point(element.ActualWidth, 0), panel).X > panel.ActualWidth + 1).Select(element => $"{element.GetType().Name} {(element as TextBlock)?.Text ?? element.Name}").ToArray();
                            Check(cut.Length == 0, $"{style}: every control on {title} fits with its folds open " + string.Join(" | ", cut.Take(5)));
                            Check(Descendants<CheckBox>(panel).Where(toggle => toggle.IsVisible).All(toggle => toggle.Template.FindName("knob", toggle) is FrameworkElement { RenderTransform: TranslateTransform shift }
                                && shift.X == (toggle.IsChecked == true ? 20 : 0)), $"{style}: folded toggles on {title} show their real state");
                            Check(Descendants<Border>(panel).First(part => part.Name == "SettingsGround" && part.IsVisible).Background.ToString() == (main.FlatSettings ? Brushes.Transparent.ToString() : main.FindResource("SettingsCardBrush").ToString()) && main.SettingsCard.Background == main.FindResource(main.FlatSettings ? "SettingsCardBrush" : "BackgroundBrush"), $"{style}: the settings have the same ground beside either list, and an open category is a white card, or nothing on a white page"); Check(panel.PageTitle == title && panel.PageTitles.All(name => Descendants<Button>(panel).Any(button => button.IsVisible && AutomationProperties.GetName(button) == name)), $"{style}: {title} opens in the list itself"); panel.ResetPages(); Check(panel.PageTitle is null, $"{style}: and closes"); await Idle();
                        }
                    main.CloseSettings(); await Task.Delay(400); await Idle();
                }
            // The panel shows the zone above the first slot, so a container the list has retired must never be seen there.
            string Strays()
            {
                var list = main.HistoryList; var viewer = Descendants<ScrollViewer>(list).First(); double first = main.ListTopInset - viewer.VerticalOffset;
                return string.Join(" | ", Descendants<ListBoxItem>(list).Where(row => row.IsVisible && row.Opacity > 0).Select(row => (row, index: list.ItemContainerGenerator.IndexFromContainer(row), y: row.TranslatePoint(new Point(), list).Y))
                    .Where(entry => entry.index < 0 || entry.y + entry.row.ActualHeight > 0 && entry.y < list.ActualHeight && ( Math.Abs(entry.y - (first + entry.index * main.PanelRowHeight)) > 1))
                    .Where(entry => { if (entry.index < 0) return true; var middle = entry.row.TranslatePoint(new Point(entry.row.ActualWidth / 2, entry.row.ActualHeight / 2), list); return middle.Y > 0 && list.InputHitTest(middle) is DependencyObject over && entry.row.IsAncestorOf(over); })
                    .Select(entry => $"{entry.index}@{entry.y:0}"));
            }
            {
                var viewer = Descendants<ScrollViewer>(main.HistoryList).First(); int serial = 0; var added = new List<ClipItem>();
                async Task Probe(string when) { await Idle(); await Task.Delay(120); string strays = Strays(); if (strays.Length > 0) Capture(main, Path.Combine(directory, "strays-" + when + ".png")); Check(strays.Length == 0, $"No retired record is left after {when} (offset {viewer.VerticalOffset:0}: {strays})"); }
                ClipItem Fresh() { var item = new ClipItem { Kind = ClipKind.Text, Title = "新记录 " + ++serial, Text = "fresh " + serial, CreatedAt = DateTimeOffset.Now }; added.Add(item); store.Add(item); return item; }
                await Probe("start");
                viewer.ScrollToTop(); await Idle(); var lost = LiveRows()[0]; var place = lost.RenderTransform; lost.RenderTransform = new TranslateTransform(0, -main.PanelRowHeight); await Task.Delay(60);
                Check(!Descendants<ListBoxItem>(main.HistoryList).Any(row => main.HistoryList.InputHitTest(new Point(150, main.ListTopInset - 20)) is DependencyObject over && row.IsAncestorOf(over)), "A misplaced record cannot show above the first record's place");
                lost.RenderTransform = place; await Idle();
                for (int i = 0; i < 6; i++) { Fresh(); await Task.Delay(60); }
                await Probe("adding at the top");
                viewer.ScrollToEnd(); await Idle(); viewer.ScrollToTop(); await Probe("scrolling down and back");
                Fresh(); await Probe("adding after a scroll");
                viewer.ScrollToVerticalOffset(main.PanelRowHeight * 2); await Idle(); Fresh(); Fresh(); await Probe("adding while scrolled"); viewer.ScrollToTop(); await Probe("returning to the top");
                main.HistoryList.SelectedIndex = 0; await Idle(); Fresh(); await Probe("adding with a selection");
                main.FilterTextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(500); await Probe("filtering");
                main.FilterAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(500); await Probe("showing all again");
                main.Hide(); Fresh(); Fresh(); await Task.Delay(100); main.Show(); await Task.Delay(400); await Probe("adding while hidden");
                store.Remove(added.Select(item => item.Id)); await Task.Delay(200); await Probe("deleting"); main.HistoryList.UnselectAll();
            }
            // Header, footer and search of the glass panel, on a list long enough to scroll.
            Check(PanelStyle.Normalize("Command") == PanelStyle.Quiet && PanelStyle.All.Length == 2, "A saved command look opens as the quiet list");
            var filler = Enumerable.Range(1, 24).Select(index => new ClipItem { Kind = ClipKind.Text, Title = $"第 {index} 条较早的记录，用来检查滚动时文字怎样经过顶部和底部", Text = $"filler {index}", CreatedAt = DateTimeOffset.Now.AddDays(-2) }).ToArray();
            foreach (var item in filler) store.Add(item);
            foreach (string style in PanelStyle.All)
                foreach (var theme in new[] { "Light", "Dark" })
                {
                    bool translucent = ThemeManager.Translucent; ThemeManager.Translucent = true; var background = main.Background; main.Background = Brushes.Transparent;
                    ThemeManager.Apply(new AppSettings { Theme = theme }); main.ApplyPanelStyle(style); store.Settings.PanelStyle = style; main.HistoryList.UnselectAll(); await Task.Delay(500); await Idle();
                    var scroll = Descendants<ScrollViewer>(main.HistoryList).First(); string name = Path.Combine(directory, $"glass-{style}-{theme}");
                    double RowTop(int index) => ((UIElement)main.HistoryList.ItemContainerGenerator.ContainerFromIndex(index)).TranslatePoint(new Point(), main.HistoryList).Y;
                    double Left(FrameworkElement part) => part.TranslatePoint(new Point(), main).X; double Right(FrameworkElement part) => Left(part) + part.ActualWidth;
                    var search = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button) == "搜索"); var gear = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button).Contains("设置"));
                    scroll.ScrollToTop(); await Task.Delay(100); await Idle();
                    Check( Right(main.TypeFilterBar) < Left(search) && Left(gear) - Right(search) > 30 && Math.Abs(Right(gear) - Left(main.AlwaysOnTopButton)) < 2 && Right(gear) <= Left(main.AlwaysOnTopButton) + .5, $"{style}: filters, search, settings and window buttons follow each other on the first line");
                    Check(search.ActualHeight == main.TypeFilterBar.ActualHeight && search.Background.ToString() == main.TypeFilterBar.Background.ToString() && GlassSegment.GetCorners(search) == main.TypeFilterBar.CornerRadius, $"{style}: the search button wears the filters' frame");
                    main.HistoryList.SelectedIndex = 1; await Idle(); var line = (FrameworkElement)main.HeaderPanel.Parent; double from = Left(line) + 16, to = Right(line) - 16;
                    var box = (Border)LiveRows()[1].Template.FindName("RowBg", LiveRows()[1]); main.OpenPanelSearch(); await Idle(); var words = Descendants<TextBlock>(main.FilterAllButton).First(); var source = Descendants<TextBlock>(main.FolderFilterButton).First(text => text.Text.StartsWith("全部"));
                    Check(new[] { Left(main.TypeFilterBar), Left(main.FolderFilterButton), Left(main.SearchBorder), Left(box) }.All(x => Math.Abs(x - from) < .6) && Math.Abs(Right(box) - to) < .6, $"{style}: filters, source, search and the selected record stand on the key lines ({from}: {Left(main.TypeFilterBar)}, {Left(main.FolderFilterButton)}, {Left(main.SearchBorder)}, {Left(box)}; {to}: {Right(box)})");
                    Check(Math.Abs(Left(words) - Left(source)) < .3 && !Descendants<TextBlock>(main.FolderFilterButton).First().IsVisible, $"{style}: both 全部 start together, without a folder ({Left(words)}, {Left(source)})");
                    Capture(main, name + "-lines.png"); main.HistoryList.Focus(); main.SearchBox.Text = "x"; main.SearchBox.Text = ""; await Task.Delay(250); await Idle(); main.HistoryList.UnselectAll();
                    Check( main.TypeFilterSelection.ActualHeight >= main.TypeFilterBar.ActualHeight - 2.1, $"{style}: the source starts the second line, and the chosen filter fills its frame");
                    double headerBottom = main.HeaderPanel.TranslatePoint(new Point(0, main.HeaderPanel.ActualHeight), main.HistoryList).Y;
                    Check(Math.Abs(RowTop(0) - main.ListTopInset) < .6 && headerBottom <= RowTop(0), $"{style}: at the top the first record is clear of the header (header {headerBottom}, row {RowTop(0)})");
                    Capture(main, name + "-top.png");
                    scroll.ScrollToVerticalOffset(main.PanelRowHeight * 3.4); await Task.Delay(150); await Idle();
                    Check(LiveRows().Any(row => row.TranslatePoint(new Point(), main.HistoryList).Y is var y && y < main.ListTopInset - 5 && y > -main.PanelRowHeight), $"{style}: records pass under the header");
                    Capture(main, name + "-down.png");
                    {
                        // At the screen's own scale: the captures above are drawn at 100 percent, where a line of one screen pixel can fall away.
                        double scale = VisualTreeHelper.GetDpi(main).DpiScaleX; var whole = (FrameworkElement)main.Content; var sharp = new RenderTargetBitmap((int)(whole.ActualWidth * scale), (int)(whole.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); sharp.Render(whole);
                        var ends = Descendants<GlassHeader>(main).First(part => part.IsVisible).Line; double lies = ends.TranslatePoint(new Point(0, ends.ActualHeight), whole).Y * scale; var column = new byte[16]; sharp.CopyPixels(new Int32Rect((int)(3 * scale), (int)Math.Round(lies) - 2, 1, 4), column, 4, 0);
                        var hair = ((SolidColorBrush)main.FindResource("BorderBrush")).Color; int drawn = Enumerable.Range(0, 4).Count(at => Math.Abs(column[at * 4 + 1] - hair.G) < 3 && column[at * 4 + 3] == 255);
                        Check(drawn == 1, $"{style}: the hairline is one pixel of the screen, from the window's edge on ({string.Join(' ', Enumerable.Range(0, 4).Select(at => column[at * 4 + 1]))}, {hair.G})");
                    }
                    var filterCentre = main.FilterTextButton.TranslatePoint(new Point(main.FilterTextButton.ActualWidth / 2, main.FilterTextButton.ActualHeight / 2), main);
                    Check(main.InputHitTest(filterCentre) is DependencyObject over && main.HeaderPanel.IsAncestorOf(over), $"{style}: the header, not the records below it, takes the pointer");
                    var toTop = Descendants<Button>(main.TypeFilterRow).Single(button => AutomationProperties.GetName(button) == "回到顶部");
                    Check(toTop.IsVisible, $"{style}: away from the top there is a way back");
                    double[] way = Enumerable.Range(0, 61).Select(step => HistoryListBox.GlideOffset(5000, step / 60d)).ToArray(), speeds = way.Zip(way.Skip(1), (a, b) => a - b).ToArray();
                    Check(way[0] == 5000 && way[60] == 0 && speeds.Zip(speeds.Skip(1), (a, b) => a > b).All(slower => slower), $"{style}: the way back starts where the list is, fastest at once and slower all the way");
                    if (name.EndsWith("Quiet-Light", StringComparison.Ordinal))
                    {
                        // The way back comes from below and goes down again; the keys for the selection follow the same choice as a record's own.
                        var usually = main.Tuning; double stood = scroll.VerticalOffset; var place = (FrameworkElement)toTop.Parent; var keys = (FrameworkElement)main.CopyButton.Parent;
                        async Task<(double X, double Y)> Farthest(FrameworkElement part, Action act)
                        {
                            double x = 0, y = 0; EventHandler look = (_, _) => { if (part.RenderTransform is TranslateTransform at && part.Visibility == Visibility.Visible) { x = Math.Max(x, Math.Abs(at.X)); y = Math.Max(y, at.Y); } };
                            CompositionTarget.Rendering += look; act(); await Task.Delay(500); await Idle(); CompositionTarget.Rendering -= look; return (x, y);
                        }
                        foreach (string way2 in new[] { "Slide", "Fade" })
                        {
                            main.ChoosePanelTuning(usually with { RowKeys = way2 }); await Task.Delay(200); await Idle(); bool fades = way2 == "Fade";
                            var down = await Farthest(place, () => scroll.ScrollToTop()); var up = await Farthest(place, () => scroll.ScrollToVerticalOffset(stood));
                            Check(down.X < .5 && up.X < .5 && (fades ? down.Y < .5 && up.Y < .5 : down.Y > 8 && up.Y > 8) && toTop.IsVisible, $"{way2}: the way back rises from below and sinks again, or fades in place, as all keys do ({up}, {down})");
                            var come = await Farthest(keys, () => { main.HistoryList.SelectedIndex = 4; main.HistoryList.SelectedItems.Add(main.HistoryList.Items[5]); }); bool there = main.CopyButton.IsVisible; var go = await Farthest(keys, () => main.HistoryList.UnselectAll());
                            Check(there && !main.CopyButton.IsVisible && (fades ? come.X < .5 && go.X < .5 : come.X > 8 && go.X > 4) && come.Y < .5 && go.Y < .5, $"{way2}: the keys for the selection come and go as the records' own do ({come}, {go})");
                        }
                        main.ChoosePanelTuning(usually); await Task.Delay(300); ToastMotion.Hide(main.Toast); await Task.Delay(300); await Idle();
                        // The keys come with the drag, record by record.
                        main.BeginRowPointer(3, new Point(150, main.ListTopInset + main.PanelRowHeight * .5), ModifierKeys.None); main.StartDragForTest(new Point(150, main.ListTopInset + main.PanelRowHeight * 3.5)); await Task.Delay(200); await Idle();
                        RowActionStrip[] Chosen() => Descendants<RowActionStrip>(main.HistoryList).Where(strip => strip.IsVisible && PanelMotion.GetSelected(strip)).ToArray();
                        int during = Chosen().Count(PanelMotion.GetRevealed), chosenRows = Chosen().Length; main.CompleteRowPointer(new Point(150, main.ListTopInset + main.PanelRowHeight * 3.5)); await Task.Delay(500); await Idle();
                        Check(chosenRows > 1 && during == chosenRows && Chosen().All(PanelMotion.GetRevealed), $"Records passed by a drag show their keys while it goes on ({during} of {chosenRows})"); main.HistoryList.UnselectAll(); scroll.ScrollToVerticalOffset(stood); await Task.Delay(300); ToastMotion.Hide(main.Toast); await Task.Delay(400); await Idle();
                    }
                    toTop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(900); await Idle();
                    Check(scroll.VerticalOffset < 1 && !toTop.IsVisible && main.HistoryList.SelectedItems.Count == 0, $"{style}: it returns to the first record, then leaves ({scroll.VerticalOffset})");
                    scroll.ScrollToVerticalOffset(main.PanelRowHeight * 2.6); main.HistoryList.SelectedIndex = 5; await Task.Delay(300); await Idle();
                    Check(!main.CopyButton.IsVisible && main.Toast.Visibility != Visibility.Visible, $"{style}: one selected record keeps the second line clear; it shows its own actions");
                    if (name.EndsWith("Quiet-Light", StringComparison.Ordinal))
                    {
                        var usual = main.Tuning; main.ChoosePanelTuning(usual with { KeysWhenSeveral = false }); await Task.Delay(300); await Idle(); bool one = main.CopyButton.IsVisible && main.CopyButton.IsEnabled; main.HistoryList.UnselectAll(); await Task.Delay(300); await Idle(); Capture(main, name + "-keys-stay.png");
                        Check(one && main.CopyButton.IsVisible && !main.CopyButton.IsEnabled && !main.DeleteButton.IsEnabled, $"{style}: by choice the keys for the selection always stand there, grey while nothing is chosen"); main.ChoosePanelTuning(usual); await Task.Delay(300); await Idle(); Check(!main.CopyButton.IsVisible, $"{style}: and leave again"); main.HistoryList.SelectedIndex = 5; await Task.Delay(300); await Idle();
                    }
                    main.HistoryList.SelectedItems.Add(main.HistoryList.Items[6]); await Task.Delay(300); await Idle(); Capture(main, name + "-several.png");
                    Check(ToastWords(main) == "已选 2 条" && System.Windows.Documents.TextElement.GetForeground(ToastNumber(main)).ToString() == main.FindResource("AccentBrush").ToString(), $"{style}: how many are selected floats in from below, its number blue ({ToastWords(main)})");
                    var star = Descendants<Button>(main.TypeFilterRow).Single(button => AutomationProperties.GetName(button).Contains("收藏"));
                    Check(toTop.IsVisible && Math.Abs(Right(toTop) - Left(star)) < 1 && Math.Abs(Right(star) - Left(main.PinButton)) < 1 && Descendants<Button>(main.TypeFilterRow).Single(button => AutomationProperties.GetName(button) == "预览选中的 2 条记录") is var eye && Math.Abs(Right(main.PinButton) - Left(eye)) < 1 && Math.Abs(Right(eye) - Left(main.CopyButton)) < 1 && Left(main.CopyButton) < Left(main.DeleteButton), $"{style}: back to top, then favorite, pin, preview, copy, delete");
                    Check(main.CopyButton.IsVisible && Right(main.FolderFilterButton) < Left(main.CopyButton) && Right(main.DeleteButton) <= main.ActualWidth - 7, $"{style}: a selection brings its actions to the end of the second line");
                    main.OfferUpdateForTest(new Version(9, 9, 9)); await Idle(); var offer = Descendants<Button>(main.TypeFilterRow).Single(button => button.Name == "PanelUpdateButton");
                    Check(offer.IsVisible && AutomationProperties.GetName(offer).StartsWith("有新版 9.9.9") && Descendants<UpdateRing>(offer).Single().Shown == "Arrow" && Right(main.FolderFilterButton) <= Left(offer) && Right(offer) <= Left(toTop), $"{style}: a new version is offered beside the source, clear of the actions"); Capture(main, name + "-update.png");
                    main.OfferUpdateForTest(new Version(9, 9, 9), 42); await Idle(); await Task.Delay(400); await Idle(); Check(AutomationProperties.GetName(offer).StartsWith("下载中 42%") && Math.Abs(Descendants<UpdateRing>(offer).Single().Filled - .42) < .01, $"{style}: then it says how far it is"); main.OfferUpdateForTest(null); await Idle(); Check(!offer.IsVisible, $"{style}: without a new version nothing stands there");
                    var lineTwo = Descendants<TextBlock>(main.TypeFilterRow).Where(text => text.IsVisible && Words(text) is { Length: > 0 } words && words[0] < '\uE000').Select(Words).ToArray();
                    Check(lineTwo.SequenceEqual(new[] { "全部来源" }), $"{style}: the second line names only the source ({string.Join(" | ", lineTwo)})");
                    var strip = Descendants<StackPanel>(LiveRows().First(row => row.TranslatePoint(new Point(), main).Y > 200)).Single(part => part.Name == "RowActions"); PanelMotion.SetRevealed(strip, true);
                    await Task.Delay(70); Capture(main, name + "-reveal.png"); await Idle();
                    var bar = Descendants<System.Windows.Controls.Primitives.ScrollBar>(main.HistoryList).First(part => part.Orientation == Orientation.Vertical); double barCentre = Left(bar) + bar.ActualWidth / 2;
                    if (style == PanelStyle.Quiet)
                    {
                        var time = Descendants<TextBlock>(LiveRows().First(row => !row.IsSelected && !strip.IsDescendantOf(row))).Single(part => part.Name == "TimeText");
                        Check(((Grid)strip.Parent).ClipToBounds && Math.Abs(Right((Grid)strip.Parent) - Right(time)) < .6, "Quiet: the row's actions are cut at the time's last pixel");
                        Check(Math.Abs(barCentre - (to + main.ActualWidth) / 2) < 1.6, $"Quiet: the scroll bar runs midway between the records and the window's edge ({to}, {barCentre}, {main.ActualWidth})");
                    }
                    Capture(main, name + "-panes.png");
                    var drag = new Point(120, main.ListTopInset + main.PanelRowHeight * 1.5); int under = (int)((drag.Y - main.ListTopInset + scroll.VerticalOffset) / main.PanelRowHeight);
                    var hit = Descendants<ListBoxItem>(main.HistoryList).Single(row => row.TranslatePoint(new Point(), main.HistoryList).Y is var y && y <= drag.Y && y + row.ActualHeight > drag.Y && main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0);
                    main.BeginRowPointer(under, drag, ModifierKeys.None); main.UpdateDragSelection(drag);
                    Check(main.HistoryList.ItemContainerGenerator.IndexFromContainer(hit) == under && main.HistoryList.SelectedItems.Count == 1 && ReferenceEquals(main.HistoryList.SelectedItem, hit.DataContext), $"{style}: a drag selects the record under the pointer");
                    main.CompleteRowPointer(drag); main.HistoryList.UnselectAll();
                    if (name.EndsWith("Quiet-Light", StringComparison.Ordinal))
                    {
                        // Dragging up, the count stands in the header's second line; down, or by choice, at the bottom.
                        Point At(double rows) => new(120, main.ListTopInset + main.PanelRowHeight * rows); var kept = main.Tuning; await Task.Delay(500);
                        async Task Drag(double to, bool top, string shot) { int at = (int)((At(2.5).Y - main.ListTopInset + scroll.VerticalOffset) / main.PanelRowHeight); main.BeginRowPointer(at, At(2.5), ModifierKeys.None); main.StartDragForTest(At(to)); await Task.Delay(450); await Idle();
                            double middle = main.Toast.TranslatePoint(new Point(0, main.Toast.ActualHeight / 2), main.TypeFilterRow).Y, end = main.Toast.TranslatePoint(new Point(main.Toast.ActualWidth, 0), main).X, begin = main.Toast.TranslatePoint(new Point(), main).X; if (shot != "") Capture(main, name + shot);
                            Check(main.Toast.IsVisible && ToastWords(main).StartsWith("已选 ") && main.ToastAtTop == top && top == (Math.Abs(middle - main.TypeFilterRow.ActualHeight / 2) < 1) && (!top || begin >= Right(main.FolderFilterButton) && end <= Left(toTop.IsVisible ? toTop : star)), $"{style}: dragging {(to < 2.5 ? "up" : "down")} says how many {(top ? "in the header's second line" : "at the bottom")} ({ToastWords(main)}, {begin:0} to {end:0})"); }
                        await Drag(.5, true, "-drag-up.png"); await Drag(3.5, false, ""); main.AdvanceDragFrame(At(.5), .001); await Task.Delay(300); Check(main.ToastAtTop, "Turning upwards in the middle of a drag takes the count along"); main.AdvanceDragFrame(At(3.5), .001); await Task.Delay(300); Check(!main.ToastAtTop, "and downwards again"); main.CompleteRowPointer(At(3.5)); main.HistoryList.UnselectAll(); await Task.Delay(400);
                        main.ChoosePanelTuning(kept with { DragHint = "Bottom" }); await Drag(.5, false, ""); main.CompleteRowPointer(At(.5)); main.HistoryList.UnselectAll(); main.ChoosePanelTuning(kept); await Task.Delay(400);
                    }
                    scroll.ScrollToEnd(); await Task.Delay(150); await Idle(); int last = main.HistoryList.Items.Count - 1;
                    Check(RowTop(last) + main.PanelRowHeight <= main.HistoryList.ActualHeight - main.ListBottomInset + 1, $"{style}: the last record ends inside the window");
                    main.SearchBox.Text = "";
                    {
                        Check(!main.SearchBorder.IsVisible && main.TypeFilterBar.IsVisible, $"{style}: search takes no space");
                        main.OpenPanelSearch(); await Task.Delay(45); Capture(main, name + "-opening.png"); main.SearchBox.Text = "较早"; await Task.Delay(300); await main.PendingSearch; await Idle();
                        Check(main.SearchBorder.IsVisible && !main.TypeFilterBar.IsVisible && main.HistoryList.Items.Count == filler.Length, $"{style}: search opens in the filters' place and filters the list");
                        Capture(main, name + "-search.png");
                        main.SearchBox.Text = ""; await Task.Delay(200); await Idle();
                        Check(!main.SearchBorder.IsVisible && main.TypeFilterBar.IsVisible && main.HistoryList.Items.Count == last + 1, $"{style}: emptying the search puts it away again");
                    }
                    scroll.ScrollToTop(); ThemeManager.Translucent = translucent; main.Background = background;
                }
            // DESIGN.md: text keeps at least 4.5:1 against every ground it is read on.
            double Contrast(string text, string ground)
            {
                double Light(string key) { var color = ((SolidColorBrush)main.FindResource(key)).Color; double Part(byte value) { double part = value / 255d; return part <= .04045 ? part / 12.92 : Math.Pow((part + .055) / 1.055, 2.4); } return .2126 * Part(color.R) + .7152 * Part(color.G) + .0722 * Part(color.B); }
                double one = Light(text), two = Light(ground); return (Math.Max(one, two) + .05) / (Math.Min(one, two) + .05);
            }
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(new AppSettings { Theme = theme }); await Settle();
                var weak = new[] { ("TextBrush", "SettingsCardBrush"), ("MutedBrush", "SettingsCardBrush"), ("TextBrush", "SelectedBrush"), ("TextBrush", "PanelRowSelectedBrush"), ("SettingsSecondaryBrush", "PanelRowSelectedBrush"), ("TextBrush", "PanelRowHoverBrush"), ("MutedBrush", "PanelRowHoverBrush"), ("TextBrush", "BackgroundBrush"), ("MutedBrush", "BackgroundBrush"), ("PanelCloseBrush", "BackgroundBrush"), ("SettingsSecondaryBrush", "PanelControlBrush"), ("TextBrush", "PanelTrackBrush"), ("TextBrush", "PanelControlBrush"), ("TextBrush", "PanelThumbBrush"), ("AccentBrush", "SettingsCardBrush"), ("AccentBrush", "BackgroundBrush"), ("PanelCloseBrush", "SettingsCardBrush") }
                    .Select(pair => (pair, value: Contrast(pair.Item1, pair.Item2))).Where(entry => entry.value < 4.5).ToArray();
                var faint = new[] { ("PanelCloseBrush", "PanelRowSelectedBrush"), ("PanelDoneBrush", "BackgroundBrush"), ("AccentBrush", "SettingsCardBrush") }.Where(pair => Contrast(pair.Item1, pair.Item2) < 3).ToArray(); // Signs and shapes, not words.
                Check(faint.Length == 0, $"{theme}: coloured signs are clear on their grounds " + string.Join(", ", faint));
                double sheet = Contrast("BackgroundBrush", "SettingsCardBrush"), field = Contrast("PanelControlBrush", "SettingsCardBrush"), bar = Contrast("ScrollThumbBrush", "SettingsCardBrush"), words = Contrast("MutedBrush", "SettingsCardBrush");
                Check(sheet >= 1.08 && field >= 1.2 && bar < 2 && words < 6.2, $"{theme}: grounds stand apart and what only accompanies steps back (card {sheet:0.00}, field {field:0.00}, scroll bar {bar:0.00}, quiet words {words:0.00})");
                double passed = Contrast("PanelRowHoverBrush", "SettingsCardBrush"), picked = Contrast("PanelRowSelectedBrush", "SettingsCardBrush"); Check(passed >= 1.1 && picked >= passed + .1, $"{theme}: a record under the pointer and a chosen one are two depths of blue ({passed:0.00}, {picked:0.00})");
                Check(weak.Length == 0, $"{theme}: text is legible on every ground " + string.Join(", ", weak.Select(entry => $"{entry.pair} {entry.value:0.00}")));
            }
            // Every choice on the experiment board changes the window at once and survives a restart.
            ThemeManager.Apply(new AppSettings { Theme = "Light" }); main.ApplyPanelStyle(PanelStyle.Quiet); var defaults = main.Tuning; await Settle();
            var tunedScroll = Descendants<ScrollViewer>(main.HistoryList).First(); tunedScroll.ScrollToVerticalOffset(main.PanelRowHeight * 3.4);
            async Task Look(string file, PanelTuning tuning) { main.ChoosePanelTuning(tuning); await Task.Delay(120); await Idle(); Capture(main, Path.Combine(directory, "tune-" + file + ".png")); }
            foreach (var (value, _) in PanelTuning.Grounds)
            {
                // The quiet list on its sheet, and all in white; the settings lie on the same ground either way.
                await Look("ground-" + value, defaults with { Ground = value }); var sheet = Descendants<Border>(main.HistoryBorder).Single(part => part.Name == "RecordSheet"); bool flat = value == "Plain"; string page = main.FindResource(flat ? "SettingsCardBrush" : "BackgroundBrush").ToString()!;
                Check(sheet.IsVisible == !flat && main.WindowFrame.Background.ToString() == page && main.SettingsCard.Background.ToString() == page && main.SettingsBackdrop.Background.ToString() == page, $"Ground {value}: window and settings are one colour");
                foreach (double at in new[] { 0d, main.PanelRowHeight * 3.4, 1e6 })
                {
                    tunedScroll.ScrollToVerticalOffset(at); await Task.Delay(120); await Idle(); if (flat) continue; double Y(FrameworkElement part, double y) => part.TranslatePoint(new Point(0, y), main.HistoryList).Y; var last = LiveRows().OrderBy(row => Y(row, 0)).Last(); bool end = main.HistoryList.ItemContainerGenerator.IndexFromContainer(last) == main.HistoryList.Items.Count - 1;
                    Check((at > 0 ? Y(sheet, 0) < main.ListTopInset - 4 : Math.Abs(Y(sheet, 0) - main.ListTopInset + 4) < .6) && (end ? Math.Abs(Y(sheet, sheet.ActualHeight) - Y(last, last.ActualHeight) - 4) < 1 : Y(sheet, sheet.ActualHeight) >= main.HistoryList.ActualHeight), $"The white sheet lies under all records and goes with them ({at:0}: {Y(sheet, 0):0.0} to {Y(sheet, sheet.ActualHeight):0.0})");
                }
                tunedScroll.ScrollToVerticalOffset(0); await Task.Delay(120); await Idle(); Capture(main, Path.Combine(directory, $"ground-{value}-top.png"));
                main.OpenSettings(); await Task.Delay(300); await Idle(); var pages = (SettingsPanel)main.SettingsContent.Content; pages.ShowPage("记录与选择"); pages.OpenFolds(true); await Task.Delay(300); await Idle(); Capture(main, Path.Combine(directory, $"ground-{value}-settings.png")); pages.ResetPages(); main.CloseSettings(); await Task.Delay(400); await Idle();
            }
            main.ChoosePanelTuning(defaults); tunedScroll.ScrollToVerticalOffset(main.PanelRowHeight * 3.4); await Idle();
            foreach (var (value, _) in PanelTuning.Texts) await Look("text-" + value, defaults with { Text = value });
            foreach (var (value, _) in PanelTuning.Filters) await Look("filter-" + value, defaults with { Filter = value });
            {
                static bool Clear(Brush? brush) => brush is null || brush is SolidColorBrush { Color.A: 0 };
                foreach (string theme in new[] { "Dark", "Light" })
                {
                    ThemeManager.Apply(new AppSettings { Theme = theme }); await Look("plain-" + theme, defaults with { Filter = "Plain" });
                    var glass = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button) == "搜索");
                    Check(Clear(main.TypeFilterBar.Background) && Clear(glass.Background) && main.TypeFilterBar.BorderThickness.Left == 0 && glass.BorderThickness.Left == 0 && !Clear(main.TypeFilterSelectionSurface.Background), $"{theme}: without frames only the chosen filter has a ground");
                    main.OpenPanelSearch(); main.SearchBox.Focus(); await Task.Delay(60); Capture(main, Path.Combine(directory, $"tune-plain-{theme}-opening.png")); await Task.Delay(250); await Idle(); Capture(main, Path.Combine(directory, $"tune-plain-{theme}-search.png"));
                    Check(main.SearchBorder.IsVisible && Clear(main.SearchBorder.BorderBrush) && !Clear(main.SearchBorder.Background), $"{theme}: its open search box is a fill without a line");
                    main.HistoryList.Focus(); main.SearchBox.Text = "x"; main.SearchBox.Text = ""; await Task.Delay(250); await Idle();
                }
                await Look("filter-back", defaults with { Filter = "Outline" }); Check(main.Tuning.Filter == "Raised" && !Clear(main.TypeFilterBar.Background), "The look with a line is gone; who had it gets the usual one"); Check(Clear(main.SearchBorder.BorderBrush) && !Clear(main.SearchBorder.Background), "The open search box is a fill without a line in every look");
            }
            foreach (var (value, _) in PanelTuning.Radii) { await Look("radius-" + value, defaults with { Radius = value }); Check(main.TypeFilterBar.CornerRadius.TopLeft == value, $"Filter radius {value} applies at once"); }
            foreach (var (value, _) in PanelTuning.OnTopIcons) await Look("ontop-" + value, defaults with { OnTopIcon = value });
            var closing = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button) == "关闭"); Color Cross() => ((SolidColorBrush)System.Windows.Documents.TextElement.GetForeground(Descendants<HeavySign>(closing).Single())).Color;
            Check(Cross() == Color.FromRgb(0xD8, 0x23, 0x1A), $"The cross is red at rest ({Cross()})");
            store.Settings.AlwaysOnTop = false; main.AlwaysOnTopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Idle(); Capture(main, Path.Combine(directory, "tune-ontop-on.png"));
            Check(main.AlwaysOnTopButton.Foreground.ToString() == main.FindResource("AccentBrush").ToString() && ((SolidColorBrush)main.AlwaysOnTopButton.Background).Color.A == 0, "Staying on top shows a blue sign without a ground"); main.AlwaysOnTopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            {
                var button = main.FolderFilterButton; var menu = main.FolderFilterPopup;
                void Press() => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Press(); Click(); await Task.Delay(250); Check(menu.IsOpen, "A click opens the source menu");
                // Only the button and presses elsewhere close it, never Windows by itself, so nothing is closed before the click is heard.
                Check(menu.StaysOpen, "Windows does not close the menu on the press"); Check(main.MenuGlass is { Below: not null } sheet && sheet.Strength == main.Tuning.GlassLook.Tint && sheet.BlurRadius == main.Tuning.GlassLook.Blur, "The source menu lies on the glass chosen in the settings"); Press(); await Task.Delay(300); Check(menu.IsOpen, "The press alone leaves it"); Click(); await Task.Delay(400); Check(!menu.IsOpen, "A second click on its button puts the menu away, however long the press");
                {
                    var face = main.FolderFilterPopupSurface; var heights = new List<double>(); void Note(object? s, EventArgs e) => heights.Add(face.ActualHeight); Click(); double room = main.FolderFilterPopupHost.ActualHeight; face.LayoutUpdated += Note; await Task.Delay(60); Capture(main, Path.Combine(directory, "source-menu-under.png"));
                    { var part = main.FolderFilterPopupHost; var shot = new RenderTargetBitmap((int)Math.Ceiling(part.ActualWidth), (int)Math.Ceiling(part.ActualHeight), 96, 96, PixelFormats.Pbgra32); shot.Render(part); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot)); using var file = File.Create(Path.Combine(directory, "source-menu-rolling.png")); png.Save(file); }
                    await Settle(); face.LayoutUpdated -= Note; double whole = face.ActualHeight;
                    Check(heights.Distinct().Count() > 3 && heights.Zip(heights.Skip(1), (a, b) => b - a).All(more => more >= -.6) && heights[0] < whole * .6 && Math.Abs(main.FolderFilterPopupHost.ActualHeight - room) < 1, $"The menu rolls out from under its button, its window staying one size ({heights[0]:0} to {whole:0}, {heights.Distinct().Count()} steps)");
                    { var part = main.FolderFilterPopupHost; var shot = new RenderTargetBitmap((int)Math.Ceiling(part.ActualWidth), (int)Math.Ceiling(part.ActualHeight), 96, 96, PixelFormats.Pbgra32); shot.Render(part); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot)); using var file = File.Create(Path.Combine(directory, "source-menu-open.png")); png.Save(file); }
                    Click(); await Task.Delay(30); bool rolling = menu.IsOpen; Click(); await Settle(); Check(rolling && menu.IsOpen && Math.Abs(face.ActualHeight - whole) < 1, "Clicked again while it rolls back, it turns round");
                    for (int fast = 0; fast < 7; fast++) Click(); await Settle(); await Task.Delay(60); Check(!menu.IsOpen, "Seven quick clicks from open end closed");
                    Click(); await Settle(); Button Choice(string name) => Descendants<Button>(face).First(part => AutomationProperties.GetName(part) == name); string[] single = ["全部来源", "仅剪贴板"]; { var amounts = Descendants<TextBlock>(face).Where(part => int.TryParse(part.Text, out int _)).ToArray(); Check(amounts.Length >= 3 && amounts.All(part => part.Opacity == 1), "A source without records shows its 0 as clearly as any other number"); } string[] folders = Descendants<Button>(face).Select(AutomationProperties.GetName).Where(name => !single.Contains(name) && name.Length > 0 && !name.Contains("重置")).ToArray(); Check(folders.Length > 0, "There are folders to choose from: " + string.Join(" | ", folders));
                    async Task Take(string name) { Choice(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(); await Task.Delay(60); }
                    await Take(folders[0]); Check(menu.IsOpen && store.Settings.HistoryFolderFilters.Count == 1, "A press anywhere on a folder's row marks it and the menu stays"); Check(Choice(folders[0]).Tag is null && Choice("全部来源").Tag is null, "Mark and name are lit, not the row"); { bool Inked(string name) => Descendants<TextBlock>(Choice(name)).First(part => part.Text == name).Foreground.ToString() == main.FindResource("FilterSelectedTextBrush").ToString(); Border Mark(string name) => Descendants<Border>(Choice(name)).Single(part => part is { Width: 16, Height: 16 }); Check(Inked(folders[0]) && !Inked("全部来源") && new[] { "全部来源", "仅剪贴板", folders[0] }.All(name => Mark(name).IsVisible) && Mark("全部来源").CornerRadius.TopLeft == 8 && Mark(folders[0]).CornerRadius.TopLeft == 4 && new[] { "全部来源", "仅剪贴板", folders[0] }.All(name => (Descendants<TextBlock>(Choice(name)).First(part => part.Text == name).FontWeight == FontWeights.Bold) == (name == folders[0])), "The chosen name is bold; a ring where one replaces the others, a box where several go together, both at the end"); } { double Left(string name) => Descendants<TextBlock>(Choice(name)).First(part => part.Text == name).TranslatePoint(new Point(), face).X; Check(new[] { "全部来源", "仅剪贴板", folders[0] }.Select(Left).Distinct().Count() == 1, "All names begin on one line"); var part = main.FolderFilterPopupHost; var shot = new RenderTargetBitmap((int)Math.Ceiling(part.ActualWidth), (int)Math.Ceiling(part.ActualHeight), 96, 96, PixelFormats.Pbgra32); shot.Render(part); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot)); using var file = File.Create(Path.Combine(directory, "source-menu-marked.png")); png.Save(file); } await Take(folders[0]); Check(menu.IsOpen && store.Settings.HistoryFolderFilters.Count == 0, "Again: unmarked, all sources"); await Take(folders[0]);
                    Choice("全部来源").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(); await Task.Delay(60); Check(!menu.IsOpen && store.Settings.HistoryFolderFilters.Count == 0, "All sources chosen, the menu goes"); Click(); await Settle();
                    {
                        var sizes = new List<double>(); bool waited = true; EventHandler look = (_, _) => { if (!menu.IsOpen) return; sizes.Add(main.FolderFilterPopupSurface.ActualHeight); waited &= store.Settings.HistoryFolderFilters.Count == 0; };
                        CompositionTarget.Rendering += look; Choice("仅剪贴板").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(); CompositionTarget.Rendering -= look; double most = sizes.Max(); int between = sizes.Where(height => height > 20 && height < most - 2).Distinct().Count();
                        Check(waited && between >= 3, $"Chosen from, the menu rolls back before the list changes ({between} steps between, list waited: {waited})");
                    }
                    await Settle(); await Task.Delay(60); Check(!menu.IsOpen && store.Settings.HistoryFolderFilters.Count == 1 && main.FolderFilterButtonText.Text == "仅剪贴板", "A row chooses that source alone, and the menu goes");
                    main.ApplyFolderFilterSelection(new List<string>()); await Settle();
                    Click(); await Settle(); await Take("管理监听文件夹"); await Task.Delay(500); Check(!menu.IsOpen && main.SettingsOverlay.IsVisible && ((SettingsPanel)main.SettingsContent.Content).PageTitle == "监听文件夹", "Its last line leads straight to the folders' own page"); main.CloseSettings(); await Task.Delay(500); await Settle();
                    var lit = store.Settings.Theme; store.Settings.Theme = "Dark"; ThemeManager.Apply(store.Settings); Click(); await Settle(); { var part = main.FolderFilterPopupHost; var shot = new RenderTargetBitmap((int)Math.Ceiling(part.ActualWidth), (int)Math.Ceiling(part.ActualHeight), 96, 96, PixelFormats.Pbgra32); shot.Render(part); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot)); using var file = File.Create(Path.Combine(directory, "source-menu-dark.png")); png.Save(file); } Click(); await Settle(); store.Settings.Theme = lit; ThemeManager.Apply(store.Settings); await Settle();
                }
                Press(); Click(); await Task.Delay(250); Check(menu.IsOpen, "The next click opens it again"); menu.IsOpen = false; await Task.Delay(250);
                {
                    // Presses go through the window as WPF routes them, also after the menu has lost the mouse and notices nothing by itself.
                    double atX = main.Left, atY = main.Top; main.Left = main.Top = 60; await Settle(); IntPtr home = new System.Windows.Interop.WindowInteropHelper(main).Handle;
                    async Task Down(UIElement part) { part.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent }); await Task.Delay(260); await Idle(); }
                    async Task Open() { Press(); Click(); await Task.Delay(260); System.Windows.Input.Mouse.Capture(null); await Idle(); Check(menu.IsOpen, "The menu is open and has lost the mouse"); }
                    Point rest = ((UIElement)VisualTreeHelper.GetParent(button)).TranslatePoint((Point)VisualTreeHelper.GetOffset(button), main); double ScreenX(TextBlock word) => word.PointToScreen(new Point()).X; double Laid(Visual part) { double x = 0; for (DependencyObject? up = part; up is Visual visual && up != main; up = VisualTreeHelper.GetParent(up)) x += VisualTreeHelper.GetOffset(visual).X; return x; } /* the press above still holds the button shrunk; its place in the layout is what the eye sees at rest */ double atRest = main.PointToScreen(new Point(Laid(main.FolderFilterButtonText), 0)).X, offType = Laid(main.FolderFilterButtonText) - Laid(Descendants<TextBlock>(main.FilterAllButton).First()), under = rest.Y + button.ActualHeight; // Its place in the layout, whether or not a press has shrunk it.
                    await Open(); var face = main.FolderFilterPopupSurface; Point corner = main.PointFromScreen(face.PointToScreen(new Point())); double leftGap = corner.X - rest.X, topGap = corner.Y - under;
                    double off = (ScreenX(Descendants<TextBlock>(face).First(word => word.Text == "仅剪贴板")) - face.PointToScreen(new Point()).X) / VisualTreeHelper.GetDpi(main).DpiScaleX;
                    Check(Math.Abs(off - 13) < .6 /* line, inset, and the plate under the pointer has room before the word */ && Math.Abs(offType) < .6 && Math.Abs(leftGap) < .6 && corner.X >= 4 && Math.Abs(topGap - 4) < 1, $"The menu begins where the filters begin, its names stand off the plate's end, the button's word on the filters' line ({off:0.00}, {offType:0.00}; edge {leftGap:0.0}, {topGap:0.0})");
                    await Down(face); Check(menu.IsOpen, "A press inside the menu keeps it"); await Down(button); Click(); await Task.Delay(260); Check(!menu.IsOpen, "A press and click on its button put the menu away");
                    foreach (var (part, where) in new (UIElement, string)[] { (LiveRows()[3], "a record"), (main.FilterTextButton, "another button"), (main.HeaderPanel, "the empty header") }) { await Open(); await Down(part); Check(!menu.IsOpen, $"A press on {where} puts the menu away"); }
                    {
                        // Another program comes in front: the menu rolls back, and the click that returns does its work at once.
                        await Open(); main.HandleApplicationDeactivated(); double shown = face.ActualHeight; Check(menu.IsOpen, "Losing the focus, the menu does not vanish"); await Task.Delay(260); await Idle(); Check(!menu.IsOpen, "it rolls back");
                        main.HistoryList.UnselectAll(); var front = new Window { Width = 80, Height = 60, Left = main.Left + main.Width + 20, Top = main.Top, ShowInTaskbar = false }; front.Show(); front.Activate(); await Settle(); bool behind = !main.IsActive;
                        SendMessage(home, 0x21, (int)home, 0x02010001); var target = LiveRows()[2]; foreach (var kind in new[] { UIElement.PreviewMouseDownEvent, UIElement.MouseDownEvent }) target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = kind });
                        Check(behind && target.IsSelected, $"The first click on a panel that was not in use selects its record (behind {behind}, selected {target.IsSelected})"); main.CompleteRowPointer(new Point(-1, -1));
                        // Another window over it: the first press only brings the panel forward.
                        main.HistoryList.UnselectAll(); var cover = new System.Windows.Interop.WindowInteropHelper(front).Handle; int Ask(int message = 0x0201) => (int)SendMessage(home, 0x21, (int)home, message << 16 | 1);
                        int beside = Ask(); front.Left = main.Left + 40; front.Top = main.Top + 40; front.Activate(); await Settle(); int ownOver = Ask(); main.CoversForTest = window => window == cover; Point Middle(FrameworkElement key) => key.PointToScreen(new Point(key.ActualWidth / 2, key.ActualHeight / 2)); main.PressedAtForTest = Middle(LiveRows()[2]); int over = Ask(), right = Ask(0x0204);
                        int[] keys = new FrameworkElement[] { Descendants<Button>(main.HeaderPanel).Single(key => AutomationProperties.GetName(key) == "设置"), main.AlwaysOnTopButton, main.panelClose! }.Select(key => { main.PressedAtForTest = Middle(key); return Ask(); }).ToArray(); main.PressedAtForTest = Middle(main.FilterTextButton); int filter = Ask(); main.PressedAtForTest = Middle(LiveRows()[2]);
                        Check(keys.All(answer => answer != 2) && filter == 2, $"Settings, keep on top and close work at the first press even then; the filter does not ({string.Join(' ', keys)}, {filter})"); front.Left = main.Left + main.ActualWidth + 20; await Settle(); int aside = Ask();
                        front.Left = main.Left + 40; await Settle(); main.Activate(); await Settle(); bool raised = main.IsActive; int used = Ask(); main.CoversForTest = null; main.PressedAtForTest = null;
                        Check(over == 2 && right == 2 && beside != 2 && ownOver != 2 && aside != 2 && raised && used != 2, $"Covered by another program's window, the first press only brings the panel forward; beside one, under its own, or in use it does its work (beside {beside}, own {ownOver}, over {over} {right}, aside {aside}, in use {used})"); front.Close(); main.Activate(); await Settle(); main.HistoryList.UnselectAll(); await Settle();
                    }
                    await Open(); SendMessage(home, 0xA1, 2, 0); var gone = System.Diagnostics.Stopwatch.StartNew(); await Task.Delay(260); bool early = !menu.IsOpen; await Idle(); Check(!menu.IsOpen, $"So does a press where the window is moved ({(early ? "within" : "after")} 260 ms, seen at {gone.ElapsedMilliseconds})");
                    main.HistoryList.UnselectAll(); main.Left = atX; main.Top = atY; await Settle();
                }
                {
                    main.ShowPanelLock(true, false); await Task.Delay(60); Capture(main, Path.Combine(directory, "lock-turning.png")); await Settle(); Capture(main, Path.Combine(directory, "lock-open.png"));
                    Check(main.DockPinButton.IsVisible && !main.panelClose!.IsVisible && main.AlwaysOnTopButton.IsVisible && ((UIElement)main.DockPinButton.Parent).Opacity == 1, "At a screen edge the lock stands where the cross was, and the on-top button stays");
                    main.ShowPanelLock(true, true); await Settle(); Capture(main, Path.Combine(directory, "lock-closed.png")); double place = main.DockPinButton.TranslatePoint(new Point(), main).X;
                    main.ShowPanelLock(false, false); main.ShowPanelLock(true, false); main.ShowPanelLock(false, false); await Settle(); Check(!main.DockPinButton.IsVisible && main.panelClose.IsVisible && ((UIElement)main.panelClose.Parent).Opacity == 1 && Math.Abs(main.panelClose.TranslatePoint(new Point(), main).X - place) < .6, "Away from it the cross is back in the same place, also after quick changes");
                }
                Click(); await Task.Delay(100); Check(menu.IsOpen, "The keyboard opens it too"); Click(); await Settle(); await Task.Delay(60); Check(!menu.IsOpen, "and closes it");
                string Ink(string key) => main.FindResource(key).ToString()!;
                {
                    var pdf = new RecordTypeIcon { Item = new ClipItem { Kind = ClipKind.File, Title = "a.pdf", FilePaths = { "C:\\a.pdf" } }, Width = 52, Height = 40 }; pdf.Measure(new Size(52, 40)); pdf.Arrange(new Rect(0, 0, 52, 40));
                    var bitmap = new RenderTargetBitmap(52, 40, 96, 96, PixelFormats.Pbgra32); bitmap.Render(pdf); var dot = new byte[4]; bitmap.CopyPixels(new Int32Rect(26, 2, 1, 1), dot, 4, 0);
                    Check(dot[3] == 255, $"A type icon's ground lets nothing through, so choosing a record does not change its colour ({dot[3]})");
                }
                { Check(Ink("RowPinnedForeground") == Ink("AccentBrush") && Ink("FilterSelectedTextBrush") == Ink("AccentBrush") && main.panelClose!.Foreground.ToString() == Ink("PanelCloseBrush"), "One blue and one red everywhere"); }
                Check(Descendants<FrameworkElement>(main).Where(part => ToolTipService.GetToolTip(part) is not null).ToArray() is { Length: > 5 } told && told.All(part => ToolTipService.GetInitialShowDelay(part) == 3000 && ToolTipService.GetBetweenShowDelay(part) == 0), "What a thing is, is told after the pointer has rested on it for three seconds");
                { var heavy = Descendants<HeavySign>(main).ToArray(); Check(heavy.Length >= 3 && heavy.All(sign => Math.Abs(sign.Thickness - HeavySign.Line) < .02), $"The window's signs have lines as thick as the lock and the layers ({string.Join(" ", heavy.Select(sign => sign.Thickness.ToString("0.00")))})"); }
                Check(button.FontSize < main.FilterAllButton.FontSize && button.Foreground.ToString() == Ink("MutedBrush") && main.CopyButton.FontSize < main.AlwaysOnTopButton.FontSize && (double)main.FindResource("RowActionFontSize") * RowActionStrip.Evenness("\uE8C8") < main.CopyButton.FontSize && main.CopyButton.Foreground.ToString() == Ink("MutedBrush"), "Signs rank by size: the window's, then the selection's, then a record's own; the second line is quieter than the first");
                var signs = Descendants<Button>(main.TypeFilterRow).Where(part => part != button && part.Name != "PanelUpdateButton").ToArray();
                Check(signs.Length == 6 && signs.All(part => Descendants<TextBlock>(part).All(sign => sign.Foreground.ToString() == Ink(part == main.DeleteButton ? "PanelCloseBrush" : "MutedBrush"))) && signs.All(part => Math.Abs(part.FontSize / RowActionStrip.Evenness(Descendants<TextBlock>(part).First().Text) - 14) < .01) && !Descendants<System.Windows.Shapes.Path>(main.TypeFilterRow).Any(), "Its signs share one font, size and colour");
            }
            await Look("radius-free", defaults with { Radius = 12.3 }); Check(main.TypeFilterBar.CornerRadius.TopLeft == 12.3, "Any radius applies");
            foreach (var (value, _) in PanelTuning.Glasses) await Look("glass-" + value, defaults with { Glass = value });
            foreach (var (value, _) in PanelTuning.Sizes)
            {
                await Look("size-" + value, defaults with { BodySize = value });
                var sizes = Descendants<TextBlock>(main.HeaderPanel).Concat(Descendants<TextBlock>(main.HistoryList)).Where(text => text.IsVisible && text.Text.Length > 0 && text.Text[0] < '\uE000').Select(text => (text.FontSize, text.FontFamily.Source, text.FontWeight)).Distinct().ToArray();
                int heavy = Descendants<TextBlock>(main.HeaderPanel).Count(text => text.IsVisible && text.Opacity > 0 && text.FontWeight == FontWeights.SemiBold);
                Check(sizes.Length == 4 && heavy == 1 && sizes.All(size => size.FontSize == value || size.FontSize == value - 2 || size.FontSize == value + 2) && sizes.Select(size => size.Item2).Distinct().Count() == 1 && sizes.All(size => size.FontWeight == FontWeights.Normal || size.FontWeight == FontWeights.SemiBold && size.FontSize == value + 2) && Descendants<CachedHistoryRow>(main.HistoryList).All(row => row.CacheMode is null), $"The panel's text uses one font and three sizes, each following the setting, of all only the chosen filter in bold; records are drawn like the first line ({string.Join(" | ", sizes)})");
            }
            { var plain = Descendants<TextBlock>(main).Where(text => text.IsVisible && text.Text.Length > 0 && !text.FontFamily.Source.Contains("Icons") && RenderOptions.GetClearTypeHint(text) != ClearTypeHint.Enabled).Select(text => text.Text).ToArray(); Check(plain.Length == 0 && RenderOptions.GetClearTypeHint(main.ToastText) == ClearTypeHint.Enabled && main.Toast.Effect is null, $"Every text keeps its fine edges, the records' and the message's too ({string.Join(", ", plain)})"); }
            for (int font = 0; font < PanelTuning.Fonts.Length; font++) await Look("font-" + font, defaults with { Font = PanelTuning.Fonts[font].Value });
            {
                string empty = Path.Combine(store.DirectoryPath, "no-look-yet"); Directory.CreateDirectory(empty); Check(PanelTuning.Load(empty) == PanelTuning.Decided && PanelTuning.Decided is { Filter: "Plain", Choice: "Plain", Radius: 6, BodySize: 13, RowKeys: "Fade", KeysWhenSeveral: false, DragHint: "Bottom", Dwell: 200, Dock: "Grow", Text: "Sharp" }, "A new user starts with the look settled on the board");
                async Task<List<double>> Watch(Func<double> at, Action act) { var seen = new List<double>(); EventHandler see = (_, _) => seen.Add(at()); CompositionTarget.Rendering += see; act(); await Task.Delay(900); await Idle(); CompositionTarget.Rendering -= see; return seen; }
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                foreach (string look in new[] { "Plain", "Raised" })
                {
                    await Look("glide-look", defaults with { Filter = look, Choice = look }); Click(main.FilterAllButton); await Task.Delay(900); await Idle();
                    double each = main.FilterTextButton.ActualWidth; double Left() => ((TranslateTransform)main.TypeFilterSelection.RenderTransform).X; double Wide() => main.TypeFilterSelection.Width;
                    var run = await Watch(() => Left() + Wide() / 2 - each / 2, () => Click(main.FilterTextButton)); Check(run.Max() > each * 1.01 && run.Max() < each * 1.1 && Math.Abs(Left() - each) < .6 && Math.Abs(Wide() - each) < .6, $"{look}: the filter's block runs a little past the next place and springs back ({run.Max() / each:0.00})");
                    var ends = await Watch(() => Left() < -.01 ? -1000 : Wide(), () => Click(main.FilterAllButton)); Check(ends.Min() > each * .75 && ends.Min() < each * .99 && Math.Abs(Left()) < .6 && Math.Abs(Wide() - each) < .6, $"{look}: at the end of the bar it is pressed together, never drawn past it ({ends.Min() / each:0.00})");
                    main.OpenSettings(); await Task.Delay(500); await Idle(); var page = (SettingsPanel)main.SettingsContent.Content; page.ShowPage("数据与清理"); await Task.Delay(500); await Idle();
                    var days = Descendants<Button>(page).Where(part => part.IsVisible && Equals(part.Tag, "Segment") && part.Content is "7 天" or "30 天" or "90 天").ToArray(); var slider = (SegmentSlider)((FrameworkElement)days[0].Parent).Tag;
                    Click(days[0]); await Task.Delay(900); var slid = await Watch(() => slider.At, () => Click(days[1])); Check(slid.Max() > 1.01 && slid.Max() < 1.1 && slider.At == 1, $"{look}: the settings' block does the same ({slid.Max():0.00})");
                    var wall = await Watch(() => ((TranslateTransform)slider.Block.RenderTransform).X + slider.Block.Width, () => Click(days[2])); Check(wall.Max() <= ((FrameworkElement)days[0].Parent).ActualWidth + .01 && slider.At == 2, look + ": and stays inside its track at the end");
                    Check(days.Append(main.FilterTextButton).All(part => !PressableMotion.GetIsEnabled(part) && PressableMotion.ScaleOf(part) is null), look + ": the names themselves do not swell or shrink"); Click(days[1]); await Task.Delay(300);
                    var clear = Descendants<Button>(page).Single(part => part.Name == "ClearHistoryButton"); var whole = (FrameworkElement)((FrameworkElement)clear.Parent).Parent; double lineHeight = whole.ActualHeight; Click(clear); await Task.Delay(900); await Idle();
                    var heights = await Watch(() => whole.ActualHeight, () => Click(Descendants<Button>(whole).Single(part => part.Name == "AskingBack"))); double step = heights.Zip(heights.Skip(1), (a, b) => a - b).LastOrDefault(change => change != 0); Check(whole.ActualHeight == lineHeight && Math.Abs(step) <= 1.01, $"{look}: a question taken back closes to the very height of its line, without a last jump ({step:0.0})");
                    main.CloseSettings(); await Task.Delay(500); await Idle();
                }
                Check(RuntimeFeatureSwitches.WheelLaunch is null && WheelScrollMotion.AppLaunchRatio == 0, "The wheel starts softly from rest, the classic way, without anything chosen on the board");
                var pressing = RowActionStrip.Pressing; main.HistoryList.Focus(); var stays = System.Windows.Input.Keyboard.FocusedElement; RowActionStrip.Pressing = () => true;
                foreach (var key in new[] { main.CopyButton, main.PinButton, main.DeleteButton, main.FilterTextButton }) key.Focus();
                Check(stays is not null && ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, stays), "A key pressed with the mouse leaves the keyboard in the list, so the space key shows the preview and never presses the key again"); RowActionStrip.Pressing = pressing;
                ThemeManager.Apply(new AppSettings { Theme = "Light" }); main.ChoosePanelTuning(defaults); await Settle();
            }
            Check(new[] { 400, 700 }.All(weight => new Typeface(PanelTuning.Face("Noto Sans SC"), FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal).TryGetGlyphTypeface(out var face) && face.FontUri.LocalPath.EndsWith(weight == 400 ? "Medium.otf" : "Bold.otf", StringComparison.OrdinalIgnoreCase)), "The letters that come with the app are found, one file for each weight");
            main.ChoosePanelTuning(defaults with { Radius = 9.4, Dwell = 420 }); // Not the defaults, so remembering shows.
            Check(PanelTuning.Load(store.DirectoryPath) == main.Tuning && main.Tuning != defaults, "The chosen look is remembered"); main.ChoosePanelTuning(defaults); tunedScroll.ScrollToTop(); await Settle();
            store.Remove(filler.Select(item => item.Id).ToArray()); ThemeManager.Apply(new AppSettings { Theme = "Light" }); await Settle();
            main.OpenSettings(); await Task.Delay(400); await Idle(); ((SettingsPanel)main.SettingsContent.Content).ShowPage("外观"); await Idle();
            foreach (string style in new[] { PanelStyle.Quiet, PanelStyle.Cards })
            {
                Descendants<Button>(main.SettingsContent).Single(button => button.Name == "PanelStyle" + style).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(100); await Idle();
                Check(store.Settings.PanelStyle == style && LiveRows().Length > 0 && LiveRows().All(row => row.ActualHeight == main.PanelRowHeight && row.Opacity == 1), $"{style}: choosing it in settings applies at once and is saved");
            }
            static bool Tuned(Button button) => new[] { "字号：", "圆角：", "顶栏玻璃：", "筛选样式：", "选择样式：" }.Any(AutomationProperties.GetName(button).StartsWith);
            Check(Descendants<Button>(main.SettingsContent).Where(button => button.IsVisible && AutomationProperties.GetItemStatus(button) is "已选择" or "未选择" && !Tuned(button) /* these have a check of their own below */).ToArray() is { Length: 5 } picks
                && picks.All(pick => Descendants<FilterLabel.ChoiceWords>(pick).Single() is var words && words.Plain.Foreground.ToString() == main.FindResource("TextBrush").ToString() && words.Heavy.Foreground.ToString() == main.FindResource("FilterSelectedTextBrush").ToString() && words.Heavy.Opacity == (AutomationProperties.GetItemStatus(pick) == "已选择" ? 1 : 0)) && picks.All(pick => pick.BorderThickness == default)
                && picks.All(pick => Equals(pick.Tag, "Segment"))
                && picks.Where(pick => AutomationProperties.GetItemStatus(pick) == "已选择").ToArray() is { Length: 2 } ones && ones.All(on => on is { Parent: Panel { Tag: SegmentSlider slid } track } && slid.At == track.Children.IndexOf(on) && slid.Block.Background == main.FindResource("PanelThumbBrush")), "Choices in settings show the chosen one by its ground and by bold blue words, without a line around it");
            {
                var over = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                foreach (var pick in Descendants<Button>(main.SettingsContent).Where(button => button.IsVisible && AutomationProperties.GetItemStatus(button) is "已选择" or "未选择").ToArray())
                {
                    string Ground() => ((Border)pick.Template.FindName("bd", pick)).Background.ToString(); bool chosen = AutomationProperties.GetItemStatus(pick) == "已选择"; string rest = Ground();
                    pick.SetValue(over, true); string under = Ground(); pick.SetValue(over, false);
                    Check(chosen == (under == rest) && Ground() == rest, $"Under the pointer only a choice not yet made changes (chosen {chosen}: {rest} to {under})");
                }
            }
            {
                var panel = (SettingsPanel)main.SettingsContent.Content; double high = main.Height; main.Height = 420; panel.ResetPages(); await Settle(); var view = Descendants<SmoothScrollViewer>(panel).Single();
                Button Line(string title) => Descendants<Button>(panel).Single(button => button.IsVisible && AutomationProperties.GetName(button) == title); void Click(string title) => Line(title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                double left = Line("外观").TranslatePoint(new Point(), panel).X; Check(panel.PageTitles.All(title => Math.Abs(Line(title).TranslatePoint(new Point(), panel).X - left) < .6 && Math.Abs(Line(title).ActualWidth - Line("外观").ActualWidth) < .6 && Line(title).ActualHeight == 44), "Lines that open in place and lines that lead to a page stand alike"); if (main.FlatSettings) { double sign = Descendants<TextBlock>(Line("外观")).First().TranslatePoint(new Point(), main).X; Check(Math.Abs(left - 16) < .6 && Math.Abs(sign - 24) < 1.1, $"As in the list, what lights up stands on the 16 line and its sign 8 further in ({left}, {sign})"); }
                Click("窗口与启动"); await Task.Delay(60); Capture(main, Path.Combine(directory, "inline-moving.png")); await Settle(); Click("更新与检查"); await Settle();
                var last = Descendants<Button>(panel).Single(button => button.Name == "CheckForUpdatesButton"); double foot = last.TranslatePoint(new Point(0, last.ActualHeight), view).Y;
                Check(last.IsVisible && foot <= view.ViewportHeight + .5 && Line("更新与检查").TranslatePoint(new Point(), view).Y >= SettingsPanel.HeaderInset, $"What opens at the lower edge is brought into view ({foot} of {view.ViewportHeight})"); Capture(main, Path.Combine(directory, "inline-low.png"));
                {
                    // Open, a line and what it holds are one card; closed, a line has none.
                    var sheets = Descendants<Border>(panel).Where(part => part.Name == "FoldSheet").ToArray(); Border Sheet(string title) => sheets.Single(part => part.IsAncestorOf(Line(title)) || ((Grid)part.Parent).IsAncestorOf(Line(title)) && ReferenceEquals(((StackPanel)((Grid)part.Parent).Children[1]).Children[0], Line(title)));
                    var sheet = Sheet("更新与检查"); var ground = Descendants<Border>((Grid)sheet.Parent).First(part => part.Name == "SettingsGround"); double top = sheet.TranslatePoint(new Point(), Line("更新与检查")).Y, foot2 = sheet.TranslatePoint(new Point(0, sheet.ActualHeight), ground).Y - ground.ActualHeight;
                    Check(sheet.Opacity == 1 && Math.Abs(top) < 1.1 && Math.Abs(foot2) < .6 && sheet.ActualWidth == ground.ActualWidth && sheet.Background == ground.Background && Sheet("外观").Opacity == 0, $"An open line and what it holds are one card ({top}, {foot2})");
                    Check(Descendants<Border>(panel).Where(part => part.Name == "SettingsGround" && part.IsVisible).GroupBy(part => part.Background.ToString()).Count() <= 2, "Whatever opens inside a category keeps its one ground");
                }
                Click("数据与清理"); await Settle(); Check(last.IsVisible && Line("数据与清理").TranslatePoint(new Point(), view).Y >= SettingsPanel.HeaderInset, "Another category opens beside those that are open"); Click("数据与清理"); await Settle();
                Check(last.IsVisible, "and closing it leaves them as they were");
                main.Height = high; panel.ShowPage("外观"); await Settle();
            }
            {
                var panel = (SettingsPanel)main.SettingsContent.Content; var had = main.Tuning; panel.ShowPage("外观"); panel.UpdateLayout(); await Settle();
                Button Pick(string name) => Descendants<Button>(panel).Single(button => AutomationProperties.GetName(button) == name); bool Chosen(string name) => AutomationProperties.GetItemStatus(Pick(name)) == "已选择";
                async Task Take(string name) { Pick(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(); }
                await Take("字号：大"); await Take("圆角：小"); await Take("顶栏玻璃：通透"); Capture(main, Path.Combine(directory, "look-settings.png")); panel.ShowPage("记录与选择"); await Settle(); await Take("功能键出现：慢"); Capture(main, Path.Combine(directory, "look-dwell.png"));
                Check(main.Tuning == had with { BodySize = 15, Radius = 6, Glass = "Clear", Dwell = 400 } && PanelTuning.Load(store.DirectoryPath) == main.Tuning && PanelMotion.Dwell == 400 && (double)main.FindResource("PanelBodySize") == 15, "Size, corners, glass and dwell are set in the settings, apply at once and are remembered");
                panel.ShowPage("外观"); await Settle(); foreach (var (look, label) in PanelTuning.Filters) foreach (string theme in new[] { "Light", "Dark" })
                {
                    ThemeManager.Apply(new AppSettings { Theme = theme }); await Take("筛选样式：" + label); await Take("选择样式：" + label); var chosen = Descendants<Button>(panel).Single(button => button.Name == "PanelStyle" + store.Settings.PanelStyle); var block = ((SegmentSlider)((Panel)chosen.Parent).Tag).Block;
                    Check(main.Tuning.Filter == look && main.Tuning.Choice == look && PanelTuning.Load(store.DirectoryPath) == main.Tuning && block.Background == main.FindResource(look == "Raised" ? "PanelThumbBrush" : "SelectedBrush") && main.TypeFilterSelectionSurface.Background == block.Background && Math.Abs(block.ActualHeight - chosen.ActualHeight) < .6, $"{theme}, {label}: set in the settings, the filter, the choices and the list's style all wear it"); Capture(main, Path.Combine(directory, $"style-{look}-{theme}.png"));
                }
                main.ChoosePanelTuning(main.Tuning with { Filter = had.Filter, Choice = had.Choice }); await Settle();
                main.ChoosePanelTuning(main.Tuning with { Radius = 9.4, Dwell = 210, BodySize = 13 }); await Settle(); Check(Chosen("圆角：大") && !Chosen("圆角：小") && Chosen("功能键出现：快") && Chosen("字号：小") && Chosen("顶栏玻璃：通透"), "What the board changes shows in the settings, at the nearest step");
                var plain = (main.Tuning with { Filter = "Plain", Choice = "Raised", Dock = "Drawer", BarTop = .3 }).WithoutBoard(); Check(plain is { Filter: "Plain", Choice: "Raised", Dock: "Grow", Glass: "Clear", BodySize: 13, Radius: 9.4, Dwell: 210, BarTop: .3 }, "Without the board the settings are kept and the rest is as decided");
                main.ChoosePanelTuning(had); await Settle(); panel.ShowPage("外观"); await Settle();
            }
            store.Settings.SyncEnabled = true; ((SettingsPanel)main.SettingsContent.Content).RefreshFromSettings(); // In the settings alone: its options are there only while it is on.
            double tall = main.Height; main.Height = 420; await Settle(); // Low enough that a page has to scroll.
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(new AppSettings { Theme = theme }); var panel = (SettingsPanel)main.SettingsContent.Content; panel.ShowPage("互传与同步"); await Settle(); Descendants<SmoothScrollViewer>(panel).Single().ScrollToTop(); await Settle();
                var page = Descendants<SmoothScrollViewer>(panel).Single(); var glass = Descendants<GlassHeader>(panel).Single();
                Check(!glass.IsVisible, $"{theme}: nothing lies under the settings header at the top of a page");
                Check(page.ScrollableHeight > 30, $"{theme}: the page is long enough to scroll ({page.ScrollableHeight})");
                page.ScrollToVerticalOffset(30); main.ShowStatus("已吸附到上边缘 · 鼠标移开后自动收起"); await Settle();
                Check(glass.Line.IsVisible && glass.Line.ActualHeight is > .2 and <= 1 && Math.Abs(glass.Line.TranslatePoint(new Point(0, glass.Line.ActualHeight), glass).Y - glass.ActualHeight) < .1, $"{theme}: a hairline ends the header while something lies under it"); Check(glass.IsVisible && glass.Opacity == 1 && Descendants<System.Windows.Shapes.Rectangle>(glass).Single().Effect is System.Windows.Media.Effects.BlurEffect blur && blur.Radius == main.Tuning.GlassLook.Blur, $"{theme}: a settings page scrolls under the same glass as the records");
                var under = Descendants<CheckBox>(panel).First(toggle => toggle.IsVisible); page.ScrollToVerticalOffset(page.ScrollableHeight); await Idle(); under.BringIntoView(); await Settle();
                Check(under.TranslatePoint(new Point(), page).Y >= SettingsPanel.HeaderInset - .5, $"{theme}: a control brought into view stops below the settings header");
                page.ScrollToVerticalOffset(30); await Settle();
                Check(Descendants<CheckBox>(panel).Where(toggle => toggle.IsVisible).All(toggle => ((Border)toggle.Template.FindName("track", toggle)).BorderThickness == default), $"{theme}: switches have no outline"); Check(Descendants<CheckBox>(panel).Where(toggle => toggle is { IsVisible: true, IsChecked: true, IsEnabled: true }).ToArray() is { Length: > 0 } ons && ons.All(toggle => ((Border)toggle.Template.FindName("track", toggle)).Background.ToString() == main.FindResource("AccentBrush").ToString()), $"{theme}: a switch that is on has the full blue of a chosen record's number, never a pale one that reads as disabled");
                Capture(main, Path.Combine(directory, $"settings-glass-{theme}.png"));
            }
            main.Height = tall; await Settle();
            {
                var panel = (SettingsPanel)main.SettingsContent.Content; var kept = store.Settings.WatchedFolders;
                string[] places = new[] { "收件一", "收件二" }.Select(name => Directory.CreateDirectory(Path.Combine(directory, name)).FullName).ToArray();
                bool watching = store.Settings.WatchScreenshots; store.Settings.WatchScreenshots = true; store.Settings.WatchedFolders = places.Select(place => new WatchedFolder { Path = place }).ToList(); panel.RefreshFromSettings(); panel.ShowPage("监听文件夹"); await Settle();
                Capture(main, Path.Combine(directory, "folders-closed.png"));
                Button Head(string title) => Descendants<Button>(panel).Single(button => button.IsVisible && AutomationProperties.GetName(button) == title);
                Border Part(string title) => (Border)((StackPanel)Head(title).Parent).Children[1];
                void Click(string title) => Head(title).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Click("收件一"); await Task.Delay(70); double early = Part("收件一").ActualHeight; await Settle(); double whole = Part("收件一").ActualHeight;
                Check(early < whole - 20 && whole > 200, $"A folder's options unfold ({early} of {whole})");
                {
                    var rail = Descendants<Border>(Part("收件一")).First(part => part.Name == "BelongsRail"); var ground = Descendants<Border>(Part("收件一")).First(part => part.Name == "SettingsGround"); var named = Descendants<TextBlock>(Head("收件一")).First(part => part.Text == "收件一"); double Left(FrameworkElement part) => part.TranslatePoint(new Point(), panel).X;
                    Check(rail.IsVisible && rail.ActualHeight > whole - 24 && ground.Background is SolidColorBrush { Color.A: 0 } && Math.Abs(Left((FrameworkElement)ground.Child) - Left(named)) < 1 && Left(rail) < Left(named) - 12, $"What a folder holds stands under its name, along a rail, on the category's own ground ({rail.ActualHeight:0} of {whole:0}, {Left(rail):0.#}, {Left(named):0.#})");
                    store.Settings.WatchedFolders[1].Enabled = false; panel.RefreshFromSettings(); await Settle(); var said = Descendants<TextBlock>(Head("收件二")).First(part => part.Text == "已停用"); Check(said.Foreground.ToString() == main.FindResource("PanelCloseBrush").ToString(), "A folder switched off says so in red"); Capture(main, Path.Combine(directory, "folders-off.png"));
                    store.Settings.WatchedFolders[1].Enabled = true; panel.RefreshFromSettings(); await Settle(); Check(!Descendants<TextBlock>(Head("收件二")).Any(part => part.Text == "已停用"), "and no longer once it is on");
                } Capture(main, Path.Combine(directory, "folders-open.png"));
                { var typed = Descendants<TextBox>(Part("收件一")).First(box => box.IsVisible); var line = (Grid)VisualTreeHelper.GetParent(typed); double middle = typed.TranslatePoint(new Point(0, typed.ActualHeight / 2), line).Y; Check(Math.Abs(middle - line.ActualHeight / 2) < 1, $"A value to type stands level with its label ({middle} of {line.ActualHeight})"); }
                Click("收件二"); await Task.Delay(70); Capture(main, Path.Combine(directory, "folders-moving.png")); await Settle();
                Check(new[] { "收件一", "收件二" }.All(name => Part(name).IsVisible && Math.Abs(Part(name).ActualHeight - whole) < 1), "Several folders can be open at once");
                Click("收件二"); await Task.Delay(40); Click("收件二"); await Settle(); Check(Part("收件二").IsVisible && Part("收件二").Opacity == 1 && Math.Abs(Part("收件二").ActualHeight - whole) < 1, "A fold changed on the way ends whole");
                panel.ShowPage("监听文件夹"); panel.OpenFolds(true); await Settle(); Check(!Descendants<ComboBox>(panel).Any(box => box.IsVisible) && Descendants<Button>(panel).Count(part => part.IsVisible && Equals(part.Tag, "Segment")) == 6, "A few short options stand in one track, all in sight, not in a list"); Capture(main, Path.Combine(directory, "segments-folder.png")); panel.ShowPage("互传与同步"); panel.OpenFolds(true); await Settle();
                // Hints are really opened, and measured where they stand on the screen.
                double homeX = main.Left, homeY = main.Top; main.Left = main.Top = 60; await Settle();
                ToolTipEventArgs Opening() => (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { true }, null)!;
                int hints = 0;
                async Task Hints(FrameworkElement root, string where)
                {
                    foreach (var target in Descendants<FrameworkElement>(root).Where(part => part.IsVisible && part.IsEnabled && ToolTipService.GetToolTip(part) is string).ToArray())
                    {
                        var spot = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), main); if (spot.Y < 0 || spot.Y > main.ActualHeight) continue;
                        // The event Windows' own service raises on the control; then a hint with the place this left on it.
                        target.RaiseEvent(Opening()); Check(ToolTipService.GetPlacement(target) == System.Windows.Controls.Primitives.PlacementMode.Relative && ReferenceEquals(ToolTipService.GetPlacementTarget(target), main), $"{where}: the hint {ToolTipService.GetToolTip(target)} is given a place in the window");
                        var tip = new ToolTip { Content = ToolTipService.GetToolTip(target), Placement = ToolTipService.GetPlacement(target), PlacementTarget = ToolTipService.GetPlacementTarget(target), HorizontalOffset = ToolTipService.GetHorizontalOffset(target), VerticalOffset = ToolTipService.GetVerticalOffset(target), IsOpen = true }; tip.UpdateLayout();
                        var surface = (Border)tip.Template.FindName("TipSurface", tip); Point low = main.PointFromScreen(surface.PointToScreen(new Point())), high = main.PointFromScreen(surface.PointToScreen(new Point(surface.ActualWidth, surface.ActualHeight)));
                        Check(low.X >= 0 && low.Y >= 0 && high.X <= main.ActualWidth && high.Y <= main.ActualHeight, $"{where}: the hint {tip.Content} really opens inside the window ({low} – {high}, window {main.ActualWidth} × {main.ActualHeight})");
                        tip.IsOpen = false; hints++; await Idle();
                    }
                }
                foreach (string title in panel.PageTitles) { panel.ShowPage(title); await Settle(); await Hints(panel, title); }
                panel.ShowPage("数据与清理"); await Settle();
                foreach (var input in Descendants<TextBox>(panel).Where(box => box.IsVisible))
                {
                    double end = main.ActualWidth - (main.FlatSettings ? 24 : 16); input.Focus(); await Idle(); var frame = (Border)input.Template.FindName("InputBorder", input);
                    Check(frame.Background == main.FindResource("PanelThumbBrush") && frame.ActualHeight == 28 && frame.TranslatePoint(new Point(frame.ActualWidth, 0), main).X <= end + .6 && frame.ActualWidth is >= 64 and < 100, $"A value to type is a field that is seen, and ends at the key line ({frame.ActualWidth}, {frame.TranslatePoint(new Point(frame.ActualWidth, 0), main).X} of {end})");
                    Capture(main, Path.Combine(directory, "input-typing.png"));
                    panel.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent }); await Idle();
                    Check(!input.IsKeyboardFocused, "A click elsewhere ends the typing");
                    foreach (Point at in new[] { new Point(2, 14), new Point(input.ActualWidth - 2, 14), new Point(input.ActualWidth / 2, 2), new Point(input.ActualWidth / 2, input.ActualHeight - 2) }) Check(input.InputHitTest(at) is not null, $"The field takes a press up to its very edge ({at})");
                }
                main.CloseSettings(); await Task.Delay(400); await Settle(); main.HistoryList.SelectedIndex = 1; await Settle(); await Hints(main, "主窗口"); Check(hints > 12, $"Real hints were opened ({hints})");
                main.HistoryList.UnselectAll(); main.Left = homeX; main.Top = homeY; main.OpenSettings(); await Task.Delay(400); await Settle();
                store.Settings.WatchedFolders = kept; store.Settings.WatchScreenshots = watching; store.Settings.SyncEnabled = false; panel.RefreshFromSettings();
            }
            foreach (var (value, _) in PanelTuning.Glasses) { main.ChoosePanelTuning(main.Tuning with { Glass = value }); await Idle(); Check(Descendants<System.Windows.Shapes.Rectangle>(Descendants<GlassHeader>(main.SettingsContent).Single()).Single().Effect is System.Windows.Media.Effects.BlurEffect { Radius: var now } && now == main.Tuning.GlassLook.Blur, $"The settings header follows the chosen glass {value}"); }
            main.ShowStatus("设置里的提示"); await Settle(); Check(ReferenceEquals(Descendants<GlassPane>(main.Toast).Single().Below, main.SettingsContent), "Over the settings the message shows the settings through its glass"); ToastMotion.Hide(main.Toast); await Settle();
            main.ChoosePanelTuning(defaults); ThemeManager.Apply(new AppSettings { Theme = "Light" }); ((SettingsPanel)main.SettingsContent.Content).ShowPage("外观"); await Settle();
            Capture(main, Path.Combine(directory, "choice.png")); ThemeManager.Apply(new AppSettings { Theme = "Dark" }); await Settle(); Capture(main, Path.Combine(directory, "choice-dark.png")); ThemeManager.Apply(new AppSettings { Theme = "Light" }); await Settle(); main.CloseSettings(); await Task.Delay(400); await Idle();
            main.ApplyPanelStyle(PanelStyle.Quiet); store.Settings.PanelStyle = PanelStyle.Quiet; store.Remove(new[] { store.Items.Single(item => item.Title == "窗口截图.png").Id });
            main.HistoryList.UnselectAll(); await Task.Delay(400); await Idle();
            var rowParts = Descendants<StackPanel>(LiveRows()[3]).ToDictionary(part => part.Name);
            void Shot(string name) => Capture(main, Path.Combine(directory, $"fuse-{name}.png"));
            PanelMotion.SetRevealed(rowParts["RowActions"], true); await Task.Delay(45); Shot("1-hover-moving");
            Check(rowParts["RowActions"].Opacity is > 0 and < 1, "Row actions slide in instead of popping"); await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
            Shot("2-hover");
            Check(rowParts["RowActions"].Opacity == 1 && rowParts["RowInfo"].Opacity == 0 && rowParts["RowActions"].RenderTransform.Value.IsIdentity, "Row actions settle exactly in place");
            PanelMotion.SetRevealed(rowParts["RowActions"], false); await Task.Delay(30); PanelMotion.SetRevealed(rowParts["RowActions"], true); await Task.Delay(30);
            rowParts["RowActions"].ClearValue(PanelMotion.RevealedProperty); await Task.Delay(60); await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
            Check(rowParts["RowActions"].Opacity == 0 && rowParts["RowInfo"].Opacity == 1 && rowParts["RowInfo"].RenderTransform.Value.IsIdentity, "An interrupted hover returns to the time");
            main.HistoryList.UnselectAll(); await Task.Delay(60); await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
            Check(!main.CopyButton.IsVisible && !main.DeleteButton.IsVisible, "Footer actions leave when nothing is selected");
            main.HistoryList.SelectedIndex = 1; main.HistoryList.SelectedItems.Add(main.HistoryList.Items[2]); await Task.Delay(90); Shot("3-footer-moving"); await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
            Check(main.CopyButton.IsVisible && main.DeleteButton.IsVisible && main.CopyButton.IsEnabled && ((UIElement)main.CopyButton.Parent).Opacity == 1, "Footer actions arrive with a selection");
            main.HistoryList.UnselectAll(); main.HistoryList.SelectedIndex = 2; main.HistoryList.UnselectAll(); main.HistoryList.SelectedIndex = 0; main.HistoryList.SelectedItems.Add(main.HistoryList.Items[1]);
            await Task.Delay(60); await WaitFor(() => MotionDriver.Current.ActiveCount == 0);
            Check(main.CopyButton.IsVisible && ((UIElement)main.DeleteButton.Parent).Opacity == 1, "Rapid selection changes end with the actions shown");
            main.HistoryList.UnselectAll(); main.Hide(); await Task.Delay(100); main.ShowShelf(); await Task.Delay(110); Shot("4-open-moving");
            await WaitFor(() => MotionDriver.Current.ActiveCount == 0); Shot("5-open");
            Check(Descendants<ListBoxItem>(main.HistoryList).Where(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0)
                .All(row => row.Opacity == 1 && row.RenderTransform.Value.IsIdentity), "Rows of a reopened panel end at rest");
            main.HistoryList.UnselectAll();
            main.CloseLabWindow();
            Check(!Application.Current.Windows.OfType<MotionDemoWindow>().Any(), "Closing the lab panel closes the demo");
            main.OpenSettings(); await Task.Delay(130);
            Check(main.SettingsCardShift.X > 5 && main.HistoryHost.RenderTransform.Value.OffsetX < -5 && main.HistoryHost.Opacity == 1 && main.SettingsBackdrop.Opacity is > .05 and < .71, "Settings slide in while the shelf recedes under a veil");
            Capture(main, Path.Combine(directory, "main-settings-moving.png")); main.CloseSettings(); await Settle();
            main.OpenSettings(); await Task.Delay(60); main.CloseSettings(); await Task.Delay(40); main.OpenSettings(); await Settle();
            Check(main.SettingsOverlay.Visibility == Visibility.Visible && main.SettingsCard.Opacity == 1 && main.SettingsCardScale.ScaleX == 1
                && main.SettingsCardShift.Y == 0 && !TransitionCache.IsActive(main.SettingsCard), "Interrupted settings motion settles fully open and releases its bitmap");
            Check(main.HistoryHost.Opacity == 1 && main.HeaderPanel.Opacity == 1 && main.SettingsCardShift.X == 0, "The shelf is back at rest behind the settled settings page");
            main.CloseSettings(); await Settle();
            Check(main.SettingsOverlay.Visibility == Visibility.Collapsed, "Settings close completes in dev mode");
            main.FilterTextButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(110);
            Capture(main, Path.Combine(directory, "main-filter-moving.png")); await Settle();
            main.FilterAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Settle();
            // Containers the virtualized list has let go of (index -1) wait off-screen; only live rows count.
            Check(main.HistoryExitLayer.Children.Count == 0 && Descendants<ListBoxItem>(main.HistoryList)
                .Where(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0).All(row => row.Opacity == 1
                && (row.RenderTransform as TranslateTransform)?.X is null or 0), "Paging between filters leaves every row in place");
            main.HistoryList.SelectedIndex = 1; await Settle();
            main.OpenDocumentPreview(1); await Task.Delay(140);
            var preview = main.OwnedWindows.OfType<PreviewWindow>().Single(); var card = (Border)preview.Content;
            Capture(preview, Path.Combine(directory, "preview-moving.png"));
            Check((preview.Flight is not null || card.RenderTransformOrigin == new Point()) && preview.RowOnScreen?.Invoke() is not null, "Preview grows from the selected row");
            await Settle();
            Check(card.Opacity == 1 && card.RenderTransform.Value.IsIdentity && !TransitionCache.IsActive(card), "Preview settles at its exact normal size and place");
            preview.Close(); await preview.Cleanup; await Settle();
            Check(!main.OwnedWindows.OfType<PreviewWindow>().Any(), "Preview returns to its row and closes");
            int before = store.Items.Count;
            store.Add(new ClipItem { Kind = ClipKind.Text, Title = "新增", Text = "新增" }); await Settle();
            main.HistoryList.SelectedIndex = 0; await Settle();
            store.Remove(new[] { store.Items[0].Id }); await Settle();
            Check(store.Items.Count == before && Descendants<ListBoxItem>(main.HistoryList).Where(row => main.HistoryList.ItemContainerGenerator.IndexFromContainer(row) >= 0).All(row => row.Opacity == 1
                && (row.RenderTransform as TranslateTransform)?.Y is null or 0), "Rows rest at full strength after add, select and remove");
            {
                double wide = main.Width; bool docked = main.DockPinButton.IsVisible;
                foreach (bool dock in new[] { false, true })
                {
                    main.ShowPanelLock(dock, false); await Idle();
                    main.Width = 100; main.HistoryList.SelectedIndex = 1; main.HistoryList.SelectedItems.Add(main.HistoryList.Items[2]); await Task.Delay(150); await Idle();
                    var row = LiveRows().First(row => row.TranslatePoint(new Point(), main).Y > 150); var strip = Descendants<StackPanel>(row).Single(part => part.Name == "RowActions"); PanelMotion.SetRevealed(strip, true); await Idle();
                    double Edge(FrameworkElement part) => part.TranslatePoint(new Point(part.ActualWidth, 0), main).X;
                    var gear = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button).Contains("设置")); var search = Descendants<Button>(main.HeaderPanel).Single(button => AutomationProperties.GetName(button) == "搜索");
                    Capture(main, Path.Combine(directory, $"narrow-{dock}.png")); double room = gear.TranslatePoint(new Point(), main).X - Edge(search);
                    Check(room >= 12 && Edge(row) <= main.ActualWidth && Edge(strip) <= main.ActualWidth - 8 && main.DeleteButton.IsVisible && Edge(main.DeleteButton) <= main.ActualWidth, $"At the smallest width ({main.ActualWidth}) nothing is cut and the buttons stand apart (room {room:0}, row {Edge(row):0}, actions {Edge(strip):0})");
                    PanelMotion.SetRevealed(strip, false); main.HistoryList.UnselectAll(); main.Width = wide; await Idle();
                }
                main.ShowPanelLock(docked, false); await Idle();
                {
                    main.HistoryList.Items.Refresh(); await Settle(); var row = LiveRows()[3]; var strip = Descendants<RowActionStrip>(row).Single(); var title = Descendants<TextBlock>(row).Single(part => part.Name == "TitleText");
                    double whole = strip.Width, slack = title.ActualWidth; int made = -1; var seen = new List<double>(); bool level = true;
                    Check(strip.Children.Count == 0 && ((TranslateTransform)strip.RenderTransform).X == whole, "Actions never shown wait outside, not in their place");
                    void Frame(object? sender, EventArgs e) { if (strip.Children.Count > 0 && made < 0 && !PanelMotion.GetRevealed(strip)) made = 1; double x = ((TranslateTransform)strip.RenderTransform).X; if (strip.Opacity > 0) { seen.Add(x); level &= Math.Abs(-strip.Margin.Left - Math.Clamp(x, 0, whole)) <= .5; } }
                    CompositionTarget.Rendering += Frame; PanelMotion.SetHovered(strip, true); await Task.Delay((int)PanelMotion.Dwell + 60); Capture(main, Path.Combine(directory, "keys-sliding.png")); await Settle(); await Settle(); CompositionTarget.Rendering -= Frame;
                    double leap = seen.Prepend(whole).Zip(seen, (before, after) => before - after).Max();
                    Check(made == 1, "The buttons are ready before the slide begins"); Check(level, "The title gives way exactly as far as the actions have come");
                    Check(seen.Count > 5 && seen[^1] == 0 && leap < whole * .4, $"The first time too, the actions slide in without a leap ({seen.Count} frames, largest {leap:0} of {whole}: {string.Join(' ', seen.Take(12).Select(x => x.ToString("0")))})");
                    Check(seen.Min() is < -.2 and > -3, $"They go a little past their place and come back ({seen.Min():0.0})");
                    PanelMotion.SetHovered(strip, false); await Settle(); Check(strip.Opacity == 0 && strip.Margin.Left == -whole && Math.Abs(title.ActualWidth - slack) < 1, "Gone, they leave the title its room");
                }
                var passing = Descendants<StackPanel>(LiveRows()[2]).Single(part => part.Name == "RowActions");
                PanelMotion.SetHovered(passing, true); await Task.Delay(80); PanelMotion.SetHovered(passing, false); await Task.Delay(400);
                Check(!PanelMotion.GetRevealed(passing) && !passing.IsHitTestVisible, "A pointer that only passes over a record leaves its actions hidden and out of reach");
                PanelMotion.SetHovered(passing, true); await Task.Delay(450); await Idle();
                Check(PanelMotion.GetRevealed(passing) && passing is { Opacity: 1, IsHitTestVisible: true }, "A pointer that stays brings them"); PanelMotion.SetHovered(passing, false); await Idle();
                main.HistoryList.UnselectAll(); await Idle(); var chosen = LiveRows()[1]; var keys = Descendants<StackPanel>(chosen).Single(part => part.Name == "RowActions"); bool early = PanelMotion.GetRevealed(keys);
                chosen.IsSelected = true; Check(!early && PanelMotion.GetRevealed(keys) && keys.IsHitTestVisible, "Selecting a record brings its actions at once, without a dwell");
                PanelMotion.SetHovered(keys, true); PanelMotion.SetHovered(keys, false); Check(PanelMotion.GetRevealed(keys), "They stay while it is selected, wherever the pointer goes");
                chosen.IsSelected = false; Check(!PanelMotion.GetRevealed(keys), "They leave with the selection"); await Idle();
                {
                    // The whole click: while the button is down the window holds the mouse, and the row learns of the pointer again only after the release.
                    bool repeat = store.Settings.DeselectOnRepeatedClick; store.Settings.DeselectOnRepeatedClick = true; var over = PanelMotion.PointerOver; PanelMotion.PointerOver = part => ReferenceEquals(part, keys);
                    foreach (bool late in new[] { true, false })
                    {
                        chosen.IsSelected = true; PanelMotion.SetHovered(keys, true); await Idle(); Point spot = chosen.TranslatePoint(new Point(20, chosen.ActualHeight / 2), main.HistoryList); int at = main.HistoryList.ItemContainerGenerator.IndexFromContainer(chosen);
                        var path = new List<double>(); EventHandler follow = (_, _) => path.Add(((TranslateTransform)keys.RenderTransform).X); main.BeginRowPointer(at, spot, ModifierKeys.None); if (late) PanelMotion.SetHovered(keys, false); Check(PanelMotion.GetRevealed(keys), "Pressed, a selected record keeps its keys");
                        CompositionTarget.Rendering += follow; main.CompleteRowPointer(spot); if (late) PanelMotion.SetHovered(keys, true); await Task.Delay((int)PanelMotion.Dwell + 200); await Idle(); CompositionTarget.Rendering -= follow;
                        double width = keys.ActualWidth, leap = path.Zip(path.Skip(1), (one, next) => Math.Abs(next - one)).DefaultIfEmpty(width).Max(); int steps = path.Count(x => x > 1 && x < width - 1); bool oneWay = path.Zip(path.Skip(1), (one, next) => next >= one - .01).All(right => right);
                        Check(!chosen.IsSelected && keys.Opacity == 0 && !PanelMotion.GetRevealed(keys) && oneWay && steps >= 5 && leap < width * .4, $"Unselected by a click, the keys slide away once and stay away (pointer noticed {(late ? "late" : "all along")}: {steps} steps, largest {leap / width:0.00}, one way {oneWay})");
                        PanelMotion.SetHovered(keys, false); PanelMotion.SetHovered(keys, true); await Task.Delay((int)PanelMotion.Dwell + 150); await Idle(); Check(PanelMotion.GetRevealed(keys), "Left and come back, the pointer brings them again"); PanelMotion.SetHovered(keys, false); await Idle();
                    }
                    PanelMotion.PointerOver = over; store.Settings.DeselectOnRepeatedClick = repeat;
                    {
                        // The keyboard brings the keys and holds them; a press with the mouse must not, or they stay after the pointer has left.
                        main.HistoryList.UnselectAll(); await Idle(); var strip = (RowActionStrip)keys; PanelMotion.SetRevealed(strip, true); await Settle(); var star = Descendants<Button>(strip).Single(part => part.Name == "RowFavoriteButton"); var pressing = RowActionStrip.Pressing;
                        RowActionStrip.Pressing = () => true; star.Focus(); await Idle(); Check(!star.IsKeyboardFocused && !PanelMotion.GetFocused(strip), "A record's key pressed with the mouse takes no focus, so the keys go when the pointer does");
                        RowActionStrip.Pressing = () => false; star.Focus(); await Idle(); Check(star.IsKeyboardFocused == PanelMotion.GetFocused(strip), $"With the keyboard on it they stay (focus {star.IsKeyboardFocused})");
                        RowActionStrip.Pressing = pressing; main.HistoryList.Focus(); await Idle(); PanelMotion.SetRevealed(strip, false); await Settle();
                        var mark = Descendants<Grid>(main.HistoryList).First(part => part.Name == "PinMark"); Check(Descendants<TextBlock>(mark).Select(part => part.Text).SequenceEqual(new[] { "\uE718", "\uE841" }), "The small pin has its needle too"); Check(Descendants<TextBlock>(mark).All(part => part.Foreground.ToString() == main.FindResource("TextBrush").ToString()), "and is as black as the pin among the keys");
                    }
                }
                {
                    var row = LiveRows()[2]; var record = Descendants<CachedHistoryRow>(row).Single(); var strip = Descendants<StackPanel>(row).Single(part => part.Name == "RowActions"); var cached0 = record.CacheMode;
                    PanelMotion.SetRevealed(strip, true); await Idle(); var shown = record.CacheMode; PanelMotion.SetRevealed(strip, false); await Idle();
                    Check(cached0 is null || (!ReferenceEquals(cached0, shown) && record.CacheMode is not null && !ReferenceEquals(shown, record.CacheMode)), $"The row's picture is taken anew once its actions have come or gone ({(cached0 is null ? "no cache here" : "cached")})");
                    PanelMotion.SetRevealed(strip, true); await Idle(); PanelMotion.SetRevealed(strip, false); await Task.Delay(20); double midway = strip.Opacity;
                    row.ContentTemplate = new DataTemplate(); row.UpdateLayout(); await Task.Delay(60);
                    Check(midway is > 0 and < 1 && strip.Opacity == 0, $"Actions torn away midway still end hidden ({midway:0.00}, {strip.Opacity:0.00})"); row.ClearValue(ContentControl.ContentTemplateProperty); main.HistoryList.Items.Refresh(); await Idle();
                    Border Hover(int index) => (Border)LiveRow(index).Template.FindName("RowHover", LiveRow(index)); ListBoxItem LiveRow(int index) => (ListBoxItem)main.HistoryList.ItemContainerGenerator.ContainerFromIndex(index);
                    SelectionRowMotion.Trail(main.HistoryList, 0, 4); double[] lit = [Hover(0).Opacity, Hover(1).Opacity, Hover(3).Opacity]; Shot("hover-trail"); await Idle();
                    Check(lit[0] >= .4 && lit[1] > lit[0] && lit[2] > lit[1] && Enumerable.Range(0, 4).All(index => Hover(index).Opacity == 0), "A quick pointer lights every row it passed, the latest the most, and all fade");
                    foreach (int index in new[] { 0, 1, 2, 3 }) LiveRow(index).IsSelected = true; await Idle(); Shot("multi-badges");
                    var marked = LiveRow(1); var number = (Border)marked.Template.FindName("SelectionOrderBadge", marked);
                    if (main.PanelRowHeight < 60)
                    {
                        var lead = Descendants<Grid>(marked).Single(part => part.Name == "Lead"); Point corner = number.TranslatePoint(new Point(number.ActualWidth, 0), lead);
                        Check(number.IsVisible && lead.Opacity == 1 && Math.Abs(corner.X - lead.ActualWidth) < 8 && corner.Y is < 0 and > -10, $"The number sits on the corner of the picture, which stays ({corner})");
                    }
                    main.HistoryList.UnselectAll(); await Idle();
                    Button Key(int index, string name) { foreach (var part in Descendants<RowActionStrip>(LiveRow(index))) { part.EnsureButtons(); part.UpdateLayout(); } return Descendants<Button>(LiveRow(index)).Single(part => part.Name == name); }
                    Check(Descendants<RowActionStrip>(LiveRow(3)).Single() is { ActualWidth: > 100 } && LiveRows().Any(row => Descendants<Button>(row).All(part => !part.Name.StartsWith("Row"))), "A row makes its action buttons only when they are first wanted");
                    {
                        main.HistoryList.UnselectAll(); await Task.Delay(400); await Idle(); double Words(int index) => Descendants<TextBlock>(LiveRow(index)).Single(part => part.Name == "TitleText") is var title ? title.TranslatePoint(new Point(title.ActualWidth, 0), LiveRow(index)).X : 0;
                        double Time(int index) => Descendants<TextBlock>(LiveRow(index)).Single(part => part.Name == "TimeText").TranslatePoint(new Point(), LiveRow(index)).X; double rest = Words(3), time = Time(3), room = ((ColumnDefinition)Descendants<CachedHistoryRow>(LiveRow(3)).Single().ColumnDefinitions[2]).ActualWidth;
                        LiveRow(3).IsSelected = true; await Task.Delay(500); await Idle(); double busy = Words(3); LiveRow(3).IsSelected = false; await Task.Delay(500); await Idle();
                        Check(room < 100 && busy <= rest && Math.Abs(Words(3) - rest) < .6, $"The actions take the title's room only while they show (column {room}, title ends {rest}, {busy} beside its actions, time {time})");
                    }
                    Key(1, "RowPreviewButton"); void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PreviewWindow[] Open() => main.OwnedWindows.OfType<PreviewWindow>().Where(window => window is { IsVisible: true, IsClosing: false }).ToArray();
                    string[] order = Descendants<Button>(LiveRow(1)).Select(part => part.Name).Where(name => name.StartsWith("Row")).ToArray();
                    Check(order.SequenceEqual(new[] { "RowFavoriteButton", "RowPinButton", "RowPreviewButton", "RowCopyButton", "RowDeleteButton" }), "A record's keys are favorite, pin, preview, copy, delete, as for the selection");
                    {
                        var usual = main.Tuning; main.ChoosePanelTuning(usual with { RowKeys = "Fade" }); LiveRow(3).IsSelected = false; await Task.Delay(400); await Idle(); var keys3 = Descendants<RowActionStrip>(LiveRow(3)).Single(); double Off() => ((TranslateTransform)keys3.RenderTransform).X;
                        async Task<(double Opacity, double X)[]> Watch(bool on) { var seen = new List<(double, double)>(); LiveRow(3).IsSelected = on; for (int look = 0; look < 40; look++) { seen.Add((keys3.Opacity, Off())); await Task.Delay(8); } return seen.ToArray(); }
                        var comes = await Watch(true); var goes = await Watch(false);
                        Check(comes.All(one => one.X == 0) && comes.Any(one => one.Opacity is > .05 and < .95) && comes[^1].Opacity > .99 && goes.Where(one => one.Opacity > .05).All(one => one.X == 0) && goes.Any(one => one.Opacity is > .05 and < .95) && goes[^1].Opacity < .01 && Off() == keys3.Width, $"By choice a record's keys fade where they stand and leave no room behind ({comes[0]}, {comes[^1]}, {goes[^1]}, {Off()})");
                        main.ChoosePanelTuning(usual); await Task.Delay(200); await Idle();
                    }
                    {
                        string shelf = Path.Combine(directory, "favorite-store"); if (Directory.Exists(shelf)) Directory.Delete(shelf, true);
                        var keep = new HistoryStore(shelf); keep.SetMaxItems(3); void Put(string text) => keep.Add(new ClipItem { Text = text, Title = text, CreatedAt = DateTimeOffset.Now }); ClipItem? Find(string text) => keep.Items.FirstOrDefault(item => item.Text == text);
                        Put("star"); Find("star")!.CreatedAt = DateTimeOffset.Now.AddDays(-200); keep.ToggleFavorite([Find("star")!.Id]); foreach (int n in Enumerable.Range(0, 6)) Put("n" + n);
                        Check(Find("star") is { IsFavorite: true } && keep.Items.Count == 4 && Find("n2") is null && Find("n3") is not null, "A favorite outlives the limit and takes no place in it");
                        keep = new HistoryStore(shelf); Check(Find("star") is { IsFavorite: true }, "It is still a favorite after a restart");
                        Put("star"); Check(Find("star") is { IsFavorite: true } && keep.Items.Count == 4, "Copied again it stays a favorite"); Find("star")!.CreatedAt = DateTimeOffset.Now.AddDays(-200);
                        keep.SetMaxItems(1); keep.SetMaxItems(3); Check(Find("star") is not null && keep.Items.Count == 2, "A lower limit leaves it"); Put("m1"); Put("m2");
                        keep.ToggleFavorite([Find("star")!.Id]); Check(Find("star") is { IsFavorite: false } && keep.Items.Count == 4, "Letting it go removes nothing, though it is old and the list is full");
                        keep = new HistoryStore(shelf); Check(Find("star") is not null, "Nor does the next start remove it"); Put("m3"); Check(Find("star") is not null && keep.Items.Count == 3, "The next record pushes out those kept longer, not the one just let go");
                        Put("m4"); Put("m5"); Put("m6"); Check(Find("star") is null, "Later it goes in its turn, like any record");
                        keep.ToggleFavorite([Find("m5")!.Id]); keep.Clear(); Check(keep.Items.Single().Text == "m5", "Clearing the history leaves favorites");
                        keep.Remove([Find("m5")!.Id]); Check(keep.Items.Count == 0 && keep.UndoDelete() == 1 && Find("m5")!.IsFavorite, "Deleting one by hand works and can be undone");
                    }
                    {
                        void Tap(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Tap(main.FilterFavoriteButton); await Task.Delay(500); await Idle(); Check(main.HistoryList.Items.Count == 0 && main.EmptyTitle.Text == "还没有收藏", "The favorites filter starts empty and says so"); Capture(main, Path.Combine(directory, "favorite-empty.png"));
                        Tap(main.FilterAllButton); await Task.Delay(500); await Idle(); var starred = (ClipItem)LiveRow(1).DataContext; Tap(Key(1, "RowFavoriteButton")); await Task.Delay(40); Capture(main, Path.Combine(directory, "star-pop.png")); await Settle(); int all = store.Items.Count; Check(Descendants<FrameworkElement>(LiveRow(1)).Where(part => part.Name is "StarFill" or "StarMark").All(part => part.RenderTransform.Value.IsIdentity), "The star rests at its own size");
                        Check(starred.IsFavorite && Descendants<TextBlock>(LiveRow(1)).Single(part => part.Name == "StarMark")is { Visibility: Visibility.Visible, Foreground: SolidColorBrush { Color: { R: > 200, G: > 150, B: < 100 } } } && Descendants<LineSign>(Key(1, "RowFavoriteButton")).Single(part => part.IsVisible).Glyph == "\uE735" && AutomationProperties.GetName(Key(1, "RowFavoriteButton")) == "取消收藏此记录", "The star key marks its record with a solid yellow star");
                        LiveRow(1).IsSelected = true; await Task.Delay(400); await Idle(); Capture(main, Path.Combine(directory, "favorite-row.png")); main.HistoryList.UnselectAll();
                        Tap(main.FilterFavoriteButton); await Task.Delay(500); await Idle(); Check(main.HistoryList.Items.Count == 1 && ReferenceEquals(main.HistoryList.Items[0], starred), "The favorites filter shows it alone");
                        double marker = main.TypeFilterSelection.TranslatePoint(new Point(main.TypeFilterSelection.ActualWidth / 2, 0), main).X, segment = main.FilterFavoriteButton.TranslatePoint(new Point(main.FilterFavoriteButton.ActualWidth / 2, 0), main).X;
                        Check(Math.Abs(marker - segment) < 1 && segment > main.FilterImageButton.TranslatePoint(new Point(), main).X, $"Favorites stand right of images, under the marker ({marker}, {segment})"); Capture(main, Path.Combine(directory, "favorite-filter.png"));
                        Tap(Key(0, "RowFavoriteButton")); await Task.Delay(500); await Idle(); Check(main.HistoryList.Items.Count == 0 && store.Items.Count == all && store.Items.Contains(starred), "Letting it go takes it out of this filter only; the record stays");
                        Tap(main.FilterAllButton); await Task.Delay(500); await Idle();
                    }
                    var one = (ClipItem)LiveRow(1).DataContext; var two = (ClipItem)LiveRow(2).DataContext;
                    Press(Key(1, "RowPreviewButton")); await Task.Delay(500); Check(Open().Length == 1 && Open()[0].CurrentRecord.Id == one.Id, "The preview key opens its record");
                    Press(Key(2, "RowPreviewButton")); await Task.Delay(400); Check(Open().Length == 1 && Open()[0].CurrentRecord.Id == two.Id && main.HistoryList.SelectedItem == (object)LiveRow(2).DataContext, "On another record it moves the same preview there");
                    Press(Key(2, "RowPreviewButton")); await Task.Delay(700); await Idle(); Check(Open().Length == 0, "On the record already shown it closes the preview");
                    {
                        var frame = new Size(main.ActualWidth, main.ActualHeight); int tips = 0;
                        main.HistoryList.SelectedIndex = 1; await Idle();
                        foreach (var target in Descendants<FrameworkElement>(main).Where(part => part.IsVisible && ToolTipService.GetToolTip(part) is string))
                        {
                            var tip = new ToolTip { Content = ToolTipService.GetToolTip(target) }; tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); tips++;
                            Rect place = MainWindow.TipPlace(tip.DesiredSize, target.TransformToAncestor(main).TransformBounds(new Rect(target.RenderSize)), frame); place.Inflate(-12, -12);
                            Check(place.Left >= 0 && place.Top >= 0 && place.Right <= frame.Width && place.Bottom <= frame.Height, $"The hint {tip.Content} stays inside the window ({place})");
                            Check(tip.FontFamily.Source == main.FontFamily.Source && tip.FontSize == main.Tuning.CaptionSize, $"The hint {tip.Content} has the chosen font");
                        }
                        Check(tips > 8, $"Hints were checked ({tips})");
                    }
                    bool Filled(int index) => Descendants<LineSign>(Key(index, "RowPinButton")).Single(part => part.Name == "PinFill").IsVisible;
                    main.HistoryList.UnselectAll(); await Idle(); int loose = Enumerable.Range(0, 4).First(index => !((ClipItem)LiveRow(index).DataContext).IsPinned); Guid id = ((ClipItem)LiveRow(loose).DataContext).Id;
                    int Where() => Enumerable.Range(0, main.HistoryList.Items.Count).First(index => ((ClipItem)main.HistoryList.Items[index]).Id == id);
                    bool hollow = !Filled(loose); Press(Key(loose, "RowPinButton")); await Task.Delay(500); await Idle(); main.HistoryList.ScrollIntoView(main.HistoryList.Items[Where()]); await Idle(); LiveRow(Where()).IsSelected = true; await Idle(); Shot("pinned");
                    var pin = Key(Where(), "RowPinButton"); Check(hollow && Filled(Where()) && pin.Foreground.ToString() == main.FindResource("TextBrush").ToString() && Key(Where(), "RowCopyButton").Foreground.ToString() == main.FindResource("TextBrush").ToString() && !Descendants<TextBlock>(main.PinButton).Any(part => part.Name == "PinFill"), "A pinned record's pin is filled; on a chosen record it is black like its neighbours; the selection's pin never is filled");
                    Press(pin); await Task.Delay(500); await Idle(); main.HistoryList.UnselectAll(); await Idle();
                }
                // Rows are reused while scrolling, also in the middle of their actions' motion.
                var roll = Descendants<ScrollViewer>(main.HistoryList).First(); var chance = new Random(7); var strays = new List<string>();
                for (int round = 0; round < 60; round++)
                {
                    var rows = LiveRows(); var row = rows[chance.Next(rows.Length)]; var strip = Descendants<StackPanel>(row).Single(part => part.Name == "RowActions");
                    if (round % 3 == 0) { PanelMotion.SetHovered(strip, true); PanelMotion.SetRevealed(strip, true); await Task.Delay(chance.Next(10, 160)); PanelMotion.SetHovered(strip, false); PanelMotion.SetRevealed(strip, false); }
                    else { row.IsSelected = true; await Task.Delay(chance.Next(10, 160)); main.HistoryList.UnselectAll(); }
                    await Task.Delay(chance.Next(0, 50)); roll.ScrollToVerticalOffset(chance.NextDouble() * roll.ScrollableHeight);
                    if (round % 6 != 5) continue;
                    await Task.Delay(60); await Idle();
                    for (double y = 0; ; y += roll.ViewportHeight / 2)
                    {
                        roll.ScrollToVerticalOffset(y); await Task.Delay(30); await Idle();
                        foreach (var live in LiveRows())
                        {
                            var part = Descendants<StackPanel>(live).Single(child => child.Name == "RowActions"); var time = Descendants<TextBlock>(live).Single(child => child.Name == "TimeText");
                            if (!live.IsSelected && (part.Opacity > 0 || part.IsHitTestVisible || time.Opacity < 1)) strays.Add($"{round}: {part.Opacity:0.00} {part.IsHitTestVisible} {PanelMotion.GetRevealed(part)} time {time.Opacity:0.00}");
                        }
                        if (y >= roll.ScrollableHeight) break;
                    }
                }
                Check(strays.Count == 0, $"However rows are reused, only selected records keep their actions ({strays.Count}: {string.Join("; ", strays.Take(6))})");
                roll.ScrollToVerticalOffset(0); await Task.Delay(100); await Idle();
            }
            {
                // Any mix of new, removed, pinned and trimmed records, filters and scrolling, at the store's limit.
                main.ChoosePanelTuning(defaults); store.SetMaxItems(40); var random = new Random(7); var viewer = Descendants<ScrollViewer>(main.HistoryList).First(); viewer.ScrollToTop(); await Idle();
                var found = new List<string>(); var trail = new Queue<string>(); int serial = 0;
                for (int step = 0; step < 160; step++)
                {
                    var items = store.Items.ToArray(); string act;
                    switch (random.Next(9))
                    {
                        case 0 or 1: store.Add(new ClipItem { Kind = ClipKind.Text, Title = "混合 " + ++serial, Text = "mix " + serial, CreatedAt = DateTimeOffset.Now }); act = "add"; break;
                        case 2: store.Remove(items.Take(random.Next(1, 4)).Select(item => item.Id)); act = "remove top"; break;
                        case 3: store.TogglePinned([items[random.Next(Math.Min(6, items.Length))].Id]); act = "pin"; break;
                        case 4: var again = items[random.Next(items.Length)]; store.Add(new ClipItem { Kind = ClipKind.Text, Title = again.Title, Text = again.Text ?? "again " + ++serial, CreatedAt = DateTimeOffset.Now }); act = "copy again"; break;
                        case 5: viewer.ScrollToVerticalOffset(random.Next(0, 900)); act = "scroll"; break;
                        case 6: viewer.ScrollToTop(); act = "top"; break;
                        case 7: (random.Next(2) == 0 ? main.FilterTextButton : main.FilterAllButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); act = "filter"; break;
                        default: if (main.IsVisible) { main.Hide(); store.Add(new ClipItem { Kind = ClipKind.Text, Title = "隐藏 " + ++serial, Text = "hid " + serial, CreatedAt = DateTimeOffset.Now }); } main.Show(); act = "hide, add, show"; break;
                    }
                    trail.Enqueue(act); if (trail.Count > 6) trail.Dequeue();
                    await Task.Delay(random.Next(3) == 0 ? 15 : 60); if (random.Next(2) == 0) continue;
                    await Idle(); string strays = Strays();
                    if (strays.Length > 0) { if (found.Count == 0) Capture(main, Path.Combine(directory, "strays.png")); found.Add($"step {step} offset {viewer.VerticalOffset:0} [{string.Join(", ", trail)}]: {strays}"); if (found.Count > 5) break; }
                }
                Check(found.Count == 0, "No retired record ever shows over or between the others\n" + string.Join("\n", found));
            }
            Check(store.Settings.CloseToTray && !main.ClosesToTray, "Closing the dev sample window exits instead of hiding it without a tray icon");
            // Intended change: every message floats in from below; the second line keeps the source and the count.
            main.HistoryList.UnselectAll(); string Red() => main.FindResource("PanelCloseBrush").ToString()!; string Blue() => main.FindResource("AccentBrush").ToString()!; Button Undo() => Descendants<Button>(main.Toast).Single();
            main.ShowStatus("已复制"); await Settle(); Check(main.Toast.Visibility == Visibility.Visible && main.Toast.Opacity == 1 && ToastWords(main) == "已复制" && !Undo().IsVisible, "A message lifts in and settles"); Capture(main, Path.Combine(directory, "status.png"));
            main.ShowStatus("新截图已收录并复制"); await Settle(); Check(ToastWords(main) == "已收录 1 张截图" && System.Windows.Documents.TextElement.GetForeground(ToastNumber(main)).ToString() == Blue(), "A new screenshot is counted in blue");
            main.ShowStatus("新截图已收录并复制"); await Settle(); Check(ToastWords(main) == "已收录 2 张截图", "The next one soon after is added to it");
            {
                var pane = Descendants<GlassPane>(main.Toast).Single(); var defaultsNow = main.Tuning; double size = main.Toast.ActualWidth;
                Rect Under() { var place = pane.TransformToVisual(main.HistoryList).TransformBounds(new Rect(pane.RenderSize)); place.Inflate(pane.BlurRadius, pane.BlurRadius); return place; }
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    ThemeManager.Apply(new AppSettings { Theme = theme });
                    foreach (var (value, _) in PanelTuning.Glasses)
                    {
                        main.ChoosePanelTuning(main.Tuning with { Glass = value }); main.ShowStatus("恢复了 2 条记录"); await Settle(); Capture(main, Path.Combine(directory, $"toast-glass-{theme}-{value}.png"));
                        Check(main.Toast.IsVisible && pane.BlurRadius == main.Tuning.GlassLook.Blur && pane.Strength == main.Tuning.GlassLook.Tint && ReferenceEquals(pane.Below, main.HistoryList) && pane.Seen == Under(), $"The message is the chosen glass {value} over the records at its place ({pane.Seen}, {Under()})");
                    }
                }
                ToastMotion.Push(main.Toast, 9); Check(pane.Seen == Under(), "The glass follows the message as it is moved"); main.ReleasePanelToast(9);
                ThemeManager.Apply(new AppSettings { Theme = "Light" }); main.ChoosePanelTuning(defaultsNow); ToastMotion.Hide(main.Toast); await Settle(); Check(pane.Below is null, "Hidden, it draws nothing"); main.ShowStatus("新截图已收录并复制"); main.ShowStatus("新截图已收录并复制"); await Settle();
                var number = ToastNumber(main); main.ShowStatus("新截图已收录并复制"); await Task.Delay(50); Capture(main, Path.Combine(directory, "number-rolling.png")); Check(ReferenceEquals(number, ToastNumber(main)) && number.Value == 3 && MotionDriver.Current.HasChannels(number), "Only the number rolls to its new value"); await Settle();
                {
                    var seen = new List<double>(); EventHandler see = (_, _) => seen.Add(number.Shown); CompositionTarget.Rendering += see; int until = number.Value + 9; while (number.Value < until) { main.ShowStatus("新截图已收录并复制"); await Task.Delay(40); }
                    await Task.Delay(500); CompositionTarget.Rendering -= see; var steps = seen.Zip(seen.Skip(1), (a, b) => b - a).ToArray(); Check(steps.All(step => step >= -.02) && steps.Max() < 1.6 && number.Shown == until, $"Counts that come quickly make one movement that never starts over (largest step {steps.Max():0.00}, {steps.Min():0.00})");
                }
                ToastMotion.Push(main.Toast, 8); main.ReleasePanelToast(8); await Settle(); Check(main.Toast is { Visibility: Visibility.Visible, Opacity: 1 }, "Pushed only a little, the message springs back");
                ToastMotion.Push(main.Toast, 40); Capture(main, Path.Combine(directory, "toast-pushed.png")); main.ReleasePanelToast(40); await Settle(); Check(main.Toast.Visibility != Visibility.Visible, "Pushed down, it leaves at once");
                main.ShowStatus("新截图已收录并复制"); await Settle(); Check(ToastWords(main) == "已收录 1 张截图" && main.Toast.Opacity == 1, "The next message arrives whole");
            } Capture(main, Path.Combine(directory, "toast-shot.png"));
            main.ShowStatus("新图片已收录：IMG 3 张.png"); Check(ToastWords(main) == "已收录 1 张图片", "Another kind starts its own count");
            int stock = store.Items.Count; main.HistoryList.SelectedIndex = 1; main.HistoryList.SelectedItems.Add(main.HistoryList.Items[2]); await Idle(); main.DeleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(500); await Idle();
            Check(store.Items.Count == stock - 2 && ToastWords(main) == "已删除 2 条" && System.Windows.Documents.TextElement.GetForeground(ToastNumber(main)).ToString() == Red() && Undo().IsVisible && Undo().Foreground.ToString() == Red(), "Deleting is counted in red, with a red undo beside it"); Capture(main, Path.Combine(directory, "toast-deleted.png"));
            Undo().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(400); await Idle(); Check(store.Items.Count == stock && ToastWords(main) == "已恢复 2 条" && !Undo().IsVisible, "It brings them back"); main.HistoryList.UnselectAll();
            await Task.Delay(3600); await Idle(); Check(main.Toast.Visibility != Visibility.Visible, "A message leaves by itself");
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(new AppSettings { Theme = theme }); var look = main.Tuning; main.ChoosePanelTuning(PanelTuning.Decided); await Settle(); double steps = 0, last = double.NaN; EventHandler see = (_, _) => { if (main.Toast.RenderTransform is TranslateTransform at) { if (at.Y < -.01 || at.Y > last + .01) steps++; last = at.Y; } };
                CompositionTarget.Rendering += see; main.ShowStatus("已复制 3 条记录"); await Task.Delay(700); CompositionTarget.Rendering -= see; Capture(main, Path.Combine(directory, $"toast-ink-{theme}.png"));
                Check(steps == 0 && last == 0 && ToastWords(main) == "已复制 3 条" && main.Toast.ActualHeight <= 34 && ((Border)main.ToastPlate).Background.ToString() == main.FindResource("InkBrush").ToString() && System.Windows.Documents.TextElement.GetForeground(ToastNumber(main)).ToString() == main.FindResource("AccentBrush").ToString(), $"{theme}: the message comes up without going back and forth, a small solid plate ({steps}, {main.Toast.ActualHeight:0.0}, {ToastWords(main)})");
                foreach (var one in MainWindow.ToastSamples.Where(one => one.Name is "删除（带撤回）" or "快捷键被占" or "没保存" or "多选（往上拖）" or "退出前没保存")) { main.ShowToastSample(one); await Task.Delay(500); Capture(main, Path.Combine(directory, $"toast-ink-{Array.IndexOf(MainWindow.ToastSamples, one)}-{theme}.png")); }
                main.ShowStatus("已复制"); await Task.Delay(400); main.ChoosePanelTuning(look); ToastMotion.Hide(main.Toast); await Settle();
            }
            ThemeManager.Apply(new AppSettings { Theme = "Light" }); await Settle();
            main.ShowStatus("历史记录尚未保存，已暂缓退出。请检查磁盘空间后重试。"); await Settle(); Check(main.Toast.Visibility == Visibility.Visible && main.Toast.TranslatePoint(new Point(), main).X >= 15, "A long message stays inside the window"); Capture(main, Path.Combine(directory, "toast.png"));
            main.Hide(); window = null;
        }
        catch (Exception exception) { error = exception.ToString(); }
        finally
        {
            if (failed.Count > 0) error = string.Join("\n", failed.Select(name => "FAILED " + name)) + "\n" + error;
            MotionDriver.Current.CancelAll(); window?.Close(); RuntimeFeatureSwitches.Configure(Array.Empty<string>());
            File.WriteAllText(Path.Combine(directory, "motion-demo-results.json"), JsonSerializer.Serialize(new
            { passed = error is null, checks, error, scope = "In-memory samples in an off-screen window; no history, clipboard or displayed FPS claim." },
                new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(error is null ? 0 : 1);
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < 3000) await Task.Delay(10);
        if (!condition()) throw new TimeoutException("Motion did not settle");
    }

    internal static void Capture(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen()) context.DrawRectangle(window.Background, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        bitmap.Render(back); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private static string Words(TextBlock line) => line.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Any() ? string.Concat(line.Inlines.Select(part => part is System.Windows.Documents.Run run ? run.Text : $"{((RollingNumber)((System.Windows.Documents.InlineUIContainer)part).Child).Value}")) : line.Text;
    private static string ToastWords(MainWindow main) => Words(main.ToastText);
    private static RollingNumber ToastNumber(MainWindow main) => Descendants<RollingNumber>(main.Toast).Single();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr first, IntPtr second);

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }
}
