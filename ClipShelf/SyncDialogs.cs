using System;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;

internal static class SyncDialogs
{
    internal static Window Shell(Window owner, string title, double width = 440)
    {
        var window = new Window { Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        window.SetResourceReference(Window.BackgroundProperty, "SettingsCardBrush");
        window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
        return window;
    }
    internal static Button Action(string title, RoutedEventHandler click)
    {
        var b = new Button { Content = title, MinWidth = 86, Margin = new Thickness(6, 0, 0, 0), Style = (Style)Application.Current.FindResource("SettingsButton") };
        b.Click += click; return b;
    }
    internal static bool Confirm(Window owner, PairingPrompt prompt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var window = Shell(owner, "确认配对数字");
        window.Name = "SyncConfirmationDialog";
        var body = new StackPanel { Margin = new Thickness(24) }; window.Content = body;
        body.Children.Add(new TextBlock { Text = prompt.PeerName, Name = "PairingPeerName", FontSize = 18, TextWrapping = TextWrapping.Wrap, MaxHeight = 90 });
        body.Children.Add(new TextBlock { Text = "请在两台设备上核对下列数字，完全一致后再确认。", Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = prompt.Code, Name = "PairingCode", FontSize = 38, FontFamily = new FontFamily("Consolas"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 20) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Action("取消", (_, _) => window.DialogResult = false); cancel.IsCancel = true;
        var confirm = Action("确认", (_, _) => window.DialogResult = true); confirm.Name = "ConfirmPairingButton"; confirm.IsDefault = false;
        window.PreviewKeyDown += (_, e) =>
        {
            // IsDefault=false alone still lets a focused WPF button accept Enter.
            // Pairing requires an explicit click/Invoke, never keyboard activation.
            if (e.Key == Key.Enter || (e.Key == Key.Space && confirm.IsKeyboardFocusWithin)) e.Handled = true;
        };
        buttons.Children.Add(cancel); buttons.Children.Add(confirm); body.Children.Add(buttons);
        using var registration = ct.Register(() => window.Dispatcher.BeginInvoke(() => { if (window.IsVisible) window.Close(); }));
        // No default/automatic confirmation and no bypass option. Closing also rejects.
        return window.ShowDialog() == true;
    }
}

internal sealed class SyncPairingWindow : Window
{
    // After this long with no device in pairing mode, explain the manual route.
    internal static TimeSpan SearchHintDelay { get; set; } = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource closed = new();
    internal SyncPairingWindow(MainWindow owner, SyncService service)
    {
        Owner = owner; Title = "配对新设备"; Width = 470; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "SettingsCardBrush"); SetResourceReference(ForegroundProperty, "TextBrush");
        var body = new StackPanel { Margin = new Thickness(24) }; Content = body;
        TextBlock Muted(string name, Thickness margin)
        {
            var text = new TextBlock { Name = name, TextWrapping = TextWrapping.Wrap, Margin = margin };
            text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return text;
        }
        body.Children.Add(new TextBlock { Text = "附近的设备", FontSize = 16 });
        var search = Muted("PairingSearchStatus", new Thickness(0, 4, 0, 8)); body.Children.Add(search);
        var discovered = new ListBox { Name = "DiscoveredPairingDevices", MinHeight = 56, MaxHeight = 180, Background = Brushes.Transparent,
            BorderThickness = new Thickness(1), Padding = new Thickness(2), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        discovered.SetResourceReference(Control.BorderBrushProperty, "SettingsStrokeBrush");
        discovered.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(discovered, ScrollBarVisibility.Disabled);
        body.Children.Add(discovered);
        var hint = Muted("PairingSearchHint", new Thickness(0, 8, 0, 0)); hint.Visibility = Visibility.Collapsed; body.Children.Add(hint);

        body.Children.Add(new TextBlock { Text = "手动配对", FontSize = 14, Margin = new Thickness(0, 18, 0, 0) });
        var local = Muted("LocalPairingAddress", new Thickness(0, 4, 0, 0)); body.Children.Add(local);
        body.Children.Add(new TextBlock { Text = "也可以填写对方设备的局域网地址和端口：", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var host = new TextBox { Name = "PairHostInput", Margin = new Thickness(0, 6, 0, 8), MinWidth = 220 };
        var port = new TextBox { Name = "PairPortInput", Text = "53127", Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(new TextBlock { Text = "主机地址" }); body.Children.Add(host); body.Children.Add(new TextBlock { Text = "端口" }); body.Children.Add(port);
        var waiting = new TextBlock { Name = "PairingWaitingStatus", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) }; body.Children.Add(waiting);
        var note = new TextBlock { Text = "正在开启本机配对模式…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 16) }; body.Children.Add(note);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; body.Children.Add(buttons);
        var cancel = SyncDialogs.Action("取消", (_, _) => Close()); cancel.IsCancel = true; buttons.Children.Add(cancel);
        Button? pair = null;
        string? localError = null;
        bool manualInput = false, updatingSelection = false;
        var initialPeers = service.PairedDevices.Select(p => p.DeviceId).ToHashSet();
        async Task StartPairing()
        {
            if (string.IsNullOrWhiteSpace(host.Text) || !int.TryParse(port.Text, out int number) || number is < 1 or > 65535)
            { localError = "请选择附近的设备，或填写有效的主机地址和端口。"; note.Text = localError; return; }
            localError = null;
            pair!.IsEnabled = false;
            try { await service.PairAsync(host.Text.Trim(), number, closed.Token); if (IsVisible) DialogResult = true; }
            catch (OperationCanceledException) { if (IsVisible) { localError = "配对已取消或超时。"; note.Text = localError; } }
            catch (Exception error) { if (IsVisible) { localError = "配对未完成（" + error.GetType().Name + "）。请核对地址或重新开启对端配对模式。"; note.Text = localError; } }
            finally { pair.IsEnabled = true; }
        }
        pair = SyncDialogs.Action("连接并配对", async (_, _) => await StartPairing()); pair.Name = "StartPairingButton"; buttons.Children.Add(pair);

        host.TextChanged += (_, _) => { if (!updatingSelection) { manualInput = true; localError = null; updatingSelection = true; discovered.SelectedItem = null; updatingSelection = false; } };
        port.TextChanged += (_, _) => { if (!updatingSelection) { manualInput = true; localError = null; updatingSelection = true; discovered.SelectedItem = null; updatingSelection = false; } };
        discovered.SelectionChanged += (_, _) =>
        {
            if (updatingSelection) return;
            if ((discovered.SelectedItem as ListBoxItem)?.Tag is DiscoveredDevice device)
            {
                updatingSelection = true;
                host.Text = device.Host; port.Text = device.Port.ToString();
                manualInput = false; localError = null;
                updatingSelection = false;
            }
        };
        discovered.MouseDoubleClick += async (_, _) => { if ((discovered.SelectedItem as ListBoxItem)?.Tag is DiscoveredDevice && pair.IsEnabled) await StartPairing(); };

        // Devices without pair=1 stay listed but disabled, so a visible peer that has not opened
        // pairing is not mistaken for a discovery failure.
        static ListBoxItem Item(DiscoveredDevice device)
        {
            var name = new TextBlock { Text = device.DeviceName, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            var detail = new TextBlock { Text = device.Pairing ? "可配对 · " + device.Host : "未开启配对 · 请在该设备上打开「配对新设备」",
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var content = new StackPanel { Margin = new Thickness(6, 5, 6, 5), Opacity = device.Pairing ? 1 : 0.6 };
            content.Children.Add(name); content.Children.Add(detail);
            var item = new ListBoxItem { Content = content, Tag = device, IsEnabled = device.Pairing };
            AutomationProperties.SetName(item, device.DeviceName + (device.Pairing ? "，可配对" : "，未开启配对"));
            return item;
        }
        int pairable = 0;
        void Refresh()
        {
            if (IsVisible && service.PairedDevices.Any(p => !initialPeers.Contains(p.DeviceId)))
            {
                try { DialogResult = true; } catch (InvalidOperationException) { Close(); }
                return;
            }
            var selected = ((discovered.SelectedItem as ListBoxItem)?.Tag as DiscoveredDevice)?.DeviceId;
            var devices = service.DiscoveredDevices.GroupBy(d => d.DeviceId).Select(g => g.OrderByDescending(d => d.SeenAtUtc).First())
                .OrderByDescending(d => d.Pairing).ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var items = devices.Select(Item).ToArray();
            updatingSelection = true;
            discovered.ItemsSource = items;
            updatingSelection = false;
            pairable = devices.Count(d => d.Pairing);
            var keep = items.FirstOrDefault(i => i.IsEnabled && ((DiscoveredDevice)i.Tag).DeviceId == selected);
            // One pairable device and nothing typed manually: preselect it so a single click pairs.
            keep ??= pairable == 1 && selected is null && !manualInput && string.IsNullOrWhiteSpace(host.Text) ? items.First(i => i.IsEnabled) : null;
            discovered.SelectedItem = keep;
        }
        var started = DateTime.UtcNow;
        var countdown = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        void Tick()
        {
            var elapsed = DateTime.UtcNow - started;
            string address = service.LocalAddresses.Count == 0 ? "暂无可用的局域网地址" : string.Join("、", service.LocalAddresses);
            local.Text = "本机地址：" + address + " · 端口 " + service.ListeningPort;
            search.Text = pairable > 0 ? $"找到 {pairable} 台可配对设备，选中后点击「连接并配对」" : $"正在搜索附近正在配对的设备… {(int)elapsed.TotalSeconds} 秒";
            bool showHint = pairable == 0 && elapsed >= SearchHintDelay;
            hint.Visibility = showHint ? Visibility.Visible : Visibility.Collapsed;
            if (showHint) hint.Text = "仍未找到？请确认对方已打开「配对新设备」并连接同一个局域网。也可以在对方设备上手动填写本机地址 " + address + "、端口 " + service.ListeningPort + "。";
            var left = service.PairingRemaining;
            waiting.Text = service.PairingEnabled ? "本机正在等待配对 · 剩余 " + left.ToString(@"mm\:ss") : "本机配对窗口已关闭，请关闭此窗口后重新开启。";
            if (service.PairingEnabled && localError is null) note.Text = service.Status;
        }
        countdown.Tick += (_, _) => Tick();
        Loaded += async (_, _) =>
        {
            service.Changed += Refresh; Refresh(); Tick(); countdown.Start();
            try { await service.OpenPairingAsync(); Tick(); }
            catch (Exception error) { note.Text = "配对模式未能开启（" + error.Message + "）"; }
        };
        Closed += (_, _) => { countdown.Stop(); service.Changed -= Refresh; closed.Cancel(); };
    }
}
