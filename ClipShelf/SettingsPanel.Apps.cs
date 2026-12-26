using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipShelf.SyncTransport;

namespace ClipShelf;

public sealed partial class SettingsPanel
{
    /// <summary>What runs now, by file name; replaced in tests.</summary>
    internal Func<IReadOnlyDictionary<string, string>> RunningApps { get; set; } = ForegroundApp.RunningApps;
    internal Popup? AppMenu { get; private set; }
    private static readonly Dictionary<string, (string Name, ImageSource? Icon)> knownApps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The apps whose copies are never sent: each by its own icon and name; one row adds another from what is running.</summary>
    private void BuildExcludedApps(Fold fold, Action save)
    {
        List<string> Chosen() => S.SyncExcludedApps ??= new List<string>(SyncContentFilter.DefaultExcludedApps);
        var list = new StackPanel { Name = "SyncExcludedAppsList" }; fold.Inner.Children.Add(list); string? drawn = null;
        void Render()
        {
            string now = string.Join("\n", Chosen()); if (now == drawn) return;
            drawn = now; list.Children.Clear(); fold.Refresh();
            foreach (string app in Chosen().ToArray())
            {
                var remove = Button("", () => { Drop(app); }); AsCross(remove, "移除 " + Bare(app));
                var row = new DockPanel { MinHeight = 36 }; DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove); row.Children.Add(AppLine(app, null)); row.Tag = app; list.Children.Add(row);
            }
            if (Chosen().Count == 0) list.Children.Add(Note("还没有，点“添加应用”选一个"));
        }

        var add = Button("添加应用", () => { }); add.Name = "SyncExcludedAppAddButton";
        // The line goes on its own and the rest closes up. The keyboard moves on first: lost with its key, it would land on the page and take that to its top.
        void Drop(string app)
        {
            var row = list.Children.OfType<DockPanel>().FirstOrDefault(one => Equals(one.Tag, app) && one.IsHitTestVisible); Chosen().RemoveAll(one => string.Equals(one, app, StringComparison.OrdinalIgnoreCase)); save();
            if (row is not null) row.IsHitTestVisible = false; var next = list.Children.OfType<DockPanel>().SkipWhile(one => one != row).Concat(list.Children.OfType<DockPanel>().Reverse()).FirstOrDefault(one => one.IsHitTestVisible);
            RestoreFocusWithoutScrolling(next?.Children.OfType<Button>().FirstOrDefault() ?? add); drawn = string.Join("\n", Chosen()); fold.Refresh();
            void Gone() { list.Children.Remove(row); if (Chosen().Count == 0) { drawn = null; Render(); } }
            if (row is null || !IsVisible || !MotionPolicy.Allows(MotionDomain.Overlay)) { Gone(); return; }
            double high = row.ActualHeight; row.MinHeight = 0; row.ClipToBounds = true; MotionDriver.Current.Animate(row, "leave", high, 0, MotionTokens.SettingsFold(high), value => { row.Height = Math.Max(0, value); row.Opacity = Math.Clamp(value / high * 1.5 - .5, 0, 1); }, Gone);
        }
        var rows = new StackPanel(); var scroll = new ScrollViewer { Content = rows, MaxHeight = 264, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var surface = new SmoothBorder { Child = scroll, Padding = new Thickness(4), BorderThickness = new Thickness(1) };
        surface.SetResourceReference(Border.CornerRadiusProperty, "OverlayCorners"); surface.SetResourceReference(Border.BackgroundProperty, "MenuSurfaceBrush"); surface.SetResourceReference(Border.BorderBrushProperty, "MenuBorderBrush"); surface.SetResourceReference(MarginProperty, "MenuRoom"); surface.SetResourceReference(EffectProperty, "MenuShadow");
        var host = new Grid { Background = Brushes.Transparent, Children = { surface } }; var popup = new Popup { Child = host, AllowsTransparency = true, Placement = PlacementMode.Custom, PlacementTarget = add }; AppMenu = popup;
        void Fill()
        {
            rows.Children.Clear(); surface.Width = add.ActualWidth; string own = Path.GetFileName(Environment.ProcessPath ?? "");
            foreach (var (app, path) in RunningApps().Where(one => !Chosen().Contains(one.Key, StringComparer.OrdinalIgnoreCase) && !string.Equals(one.Key, own, StringComparison.OrdinalIgnoreCase)))
            {
                var pick = Button("", () => { PopupToggle.Close(popup); if (!Chosen().Contains(app, StringComparer.OrdinalIgnoreCase)) { Chosen().Add(app); save(); Render(); } });
                pick.Style = (Style)owner.FindResource("FolderMenuRow"); pick.Content = AppLine(app, path); pick.MinWidth = 0; pick.MinHeight = 34; pick.Padding = new Thickness(8, 0, 8, 0); pick.HorizontalAlignment = HorizontalAlignment.Stretch; pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                AutomationProperties.SetName(pick, Bare(app)); rows.Children.Add(pick);
            }
            if (rows.Children.Count == 0) { var none = Note("没有别的正在运行的应用"); none.Margin = new Thickness(8); rows.Children.Add(none); }
        }
        KeepInWindow(popup, add, 0); var turn = new RotateTransform(); add.Click += (_, _) => { if (!popup.IsOpen) Fill(); }; PopupToggle.AttachRolling(add, popup, host, surface, scroll, open => turn.Angle = 180 * open);
        add.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && popup.IsOpen) { PopupToggle.Close(popup); e.Handled = true; } };
        fold.Inner.Children.Add(add); AsAdd(add); // As wide as the line and with an arrow at its end: the menu is this line's.
        var chevron = new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, RenderTransform = turn, RenderTransformOrigin = new Point(.5, .5) }; chevron.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); DockPanel.SetDock(chevron, Dock.Right); ((DockPanel)add.Content).Children.Insert(0, chevron); fold.Inner.Children.Add(popup);
        RefreshTarget.Add(Render); Render();
    }

    private static string Bare(string app) => app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;

    /// <summary>The app's icon and the name it goes by. Both are read from its file, aside; until then, or without one, its file name stands there.</summary>
    private static FrameworkElement AppLine(string app, string? path)
    {
        var name = new TextBlock { Text = Bare(app), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        // An app that is not on this computer has no icon to read: its own letter on its own colour tells it from the others.
        string shown = Bare(app); var ground = new SolidColorBrush(TileColours[shown.ToLowerInvariant().Aggregate(7, (sum, letter) => (sum * 31 + letter) & 0xFFFFFF) % TileColours.Length]); ground.Freeze();
        var blank = new SmoothBorder { Name = "AppLetter", Width = 16, Height = 16, CornerRadius = new CornerRadius(4), Background = ground, Child = new TextBlock { Text = shown.Length > 0 ? shown[..1].ToUpperInvariant() : "?", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var image = new Image { Width = 16, Height = 16 }; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality); var place = new Grid { Width = 20, Margin = new Thickness(0, 0, 8, 0), Children = { blank, image } };
        DockPanel.SetDock(place, Dock.Left); var line = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { place, name } }; line.ToolTip = null;
        void Put((string Name, ImageSource? Icon) known) { name.Text = known.Name; if (known.Icon is not null) { image.Source = known.Icon; blank.Visibility = Visibility.Collapsed; } }
        if (knownApps.TryGetValue(app, out var read)) Put(read); else _ = Read();
        return line;
        async Task Read()
        {
            var found = await Task.Run(() => LookUp(app, path)); if (found is not { } known) return;
            knownApps[app] = known; Put(known);
        }
    }

    private static readonly Color[] TileColours = { Color.FromRgb(0x00, 0x6B, 0xDE), Color.FromRgb(0x10, 0x89, 0x3E), Color.FromRgb(0x87, 0x64, 0xB8), Color.FromRgb(0xC2, 0x5B, 0x00), Color.FromRgb(0x03, 0x83, 0x87) };

    /// <summary>Where an app that is not running lies: by its registered path, else by what its own uninstaller says.</summary>
    private static string? Installed(string app)
    {
        foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using (var entry = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + app)) if ((entry?.GetValue(null) as string)?.Trim('"') is { Length: > 0 } path && File.Exists(path)) return path;
            foreach (string place in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var all = root.OpenSubKey(place); if (all is null) continue;
                foreach (string key in all.GetSubKeyNames())
                {
                    using var one = all.OpenSubKey(key); string icon = one?.GetValue("DisplayIcon") as string ?? "", folder = (one?.GetValue("InstallLocation") as string ?? "").Trim('"');
                    int comma = icon.LastIndexOf(','); if (comma > 0 && int.TryParse(icon[(comma + 1)..], out _)) icon = icon[..comma]; icon = icon.Trim().Trim('"');
                    if (icon.EndsWith("\\" + app, StringComparison.OrdinalIgnoreCase) && File.Exists(icon)) return icon;
                    if (folder.Length > 3 && Path.IsPathRooted(folder) && Path.Combine(folder, app) is { } inside && File.Exists(inside)) return inside;
                }
            }
        }
        return null;
    }

    private static (string, ImageSource?)? LookUp(string app, string? path)
    {
        try
        {
            path ??= Installed(app);
            if (path is null || !File.Exists(path)) return null;
            string? told = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); ImageSource? icon = null;
            using (var held = System.Drawing.Icon.ExtractAssociatedIcon(path)) if (held is not null) { icon = Imaging.CreateBitmapSourceFromHIcon(held.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); icon.Freeze(); }
            return (string.IsNullOrEmpty(told) || told.Length > 40 ? Bare(app) : told, icon);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception) { return null; }
    }
}
