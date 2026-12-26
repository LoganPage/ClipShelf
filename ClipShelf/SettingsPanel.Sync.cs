using System;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ClipShelf.SyncTransport;

namespace ClipShelf;

public sealed partial class SettingsPanel
{
    private void BuildSyncSection()
    {
        // Building the pure WPF controls during idle prewarm touches no keys, sockets,
        // discovery or timers (Observe() stays idle until visible), eliminating first-open stutter.
        BuildSyncSectionContent();
    }

    // sync-image-and-selective-v1 §4.2: what this device sends. Filtered content still enters local history.
    private void BuildSelectiveSync(StackPanel group)
    {
        var card = group;
        var text = Toggle("同步文本", () => S.SyncText, value => { S.SyncText = value; owner.Store.SaveSettings(); });
        text.Name = "SyncTextToggle"; card.Children.Add(text);
        var images = Toggle("同步图片", () => S.SyncImages, value => { S.SyncImages = value; owner.Store.SaveSettings(); _ = owner.ApplySyncPreferencesAsync(); });
        images.Name = "SyncImagesToggle"; card.Children.Add(images);
        Explain(card, "关闭后本机不再发出这类内容；关闭「同步图片」也不会接收图片。", "关掉后不再发出图片，也不再接收图片。");
        if (!Simple) BuildSendFilters(group);
    }

    /// <summary>What is never sent, to a computer or to a phone.</summary>
    private void BuildSendFilters(StackPanel group)
    {
        var card = group; void Save() { owner.Store.SaveSettings(); }
        var sensitive = Toggle("不发送疑似敏感内容", () => S.SyncSkipSensitive, value => { S.SyncSkipSensitive = value; Save(); });
        sensitive.Name = "SyncSkipSensitiveToggle"; card.Children.Add(sensitive);
        Explain(card, "例如私钥、访问令牌、银行卡号。只影响发出，内容仍保存在本机历史中。");
        var codes = Toggle("不发送纯数字验证码", () => S.SyncSkipNumericCodes, value => { S.SyncSkipNumericCodes = value; Save(); });
        codes.Name = "SyncSkipNumericCodesToggle"; card.Children.Add(codes);
        var excluded = Simple ? AddFold(group, "不同步的应用", () => $"{S.SyncExcludedApps?.Count ?? SyncContentFilter.DefaultExcludedApps.Count()} 个") : null;
        if (excluded is not null) card = excluded.Inner; else card.Children.Add(new TextBlock { Text = "不同步来自以下应用的内容", Margin = new Thickness(0, 10, 0, 4) });
        if (excluded is not null) { BuildExcludedApps(excluded, Save); return; }
        var list = new StackPanel { Name = "SyncExcludedAppsList" }; card.Children.Add(list);
        var picker = new ComboBox { Name = "SyncExcludedAppPicker", MinWidth = 170, MaxWidth = 250, IsEditable = false,
            ItemsSource = new object[] { new ComboBoxItem { Content = "展开以选择运行中应用", IsEnabled = false } } };
        bool pickerLoaded = false;
        void RefreshPickerItems()
        {
            pickerLoaded = true;
            S.SyncExcludedApps ??= new System.Collections.Generic.List<string>(SyncContentFilter.DefaultExcludedApps);
            string[] candidates = ForegroundApp.RunningWindowedApps()
                .Where(a => !S.SyncExcludedApps.Contains(a, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length > 0) picker.ItemsSource = candidates;
            else picker.ItemsSource = new object[] { new ComboBoxItem { Content = "暂无可添加的运行中应用", IsEnabled = false } };
        }
        string? renderedSignature = null;
        void Render()
        {
            S.SyncExcludedApps ??= new System.Collections.Generic.List<string>(SyncContentFilter.DefaultExcludedApps);
            string signature = string.Join("\n", S.SyncExcludedApps);
            if (signature == renderedSignature) return;
            renderedSignature = signature;
            list.Children.Clear();
            foreach (string app in S.SyncExcludedApps.ToArray())
            {
                var remove = Button("删除", () => { S.SyncExcludedApps.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase)); Save(); Render(); if (pickerLoaded) RefreshPickerItems(); });
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) }; DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove); row.Children.Add(new TextBlock { Text = app, VerticalAlignment = VerticalAlignment.Center }); list.Children.Add(row);
            }
            if (S.SyncExcludedApps.Count == 0) list.Children.Add(Note("列表为空"));
            if (pickerLoaded) RefreshPickerItems();
        }
        // Added from running apps only; no free-form identifiers (§7).
        picker.DropDownOpened += (_, _) => RefreshPickerItems();
        var add = Button("添加", () =>
        {
            S.SyncExcludedApps ??= new System.Collections.Generic.List<string>(SyncContentFilter.DefaultExcludedApps);
            if (picker.SelectedItem is not string app || S.SyncExcludedApps.Contains(app, StringComparer.OrdinalIgnoreCase)) return;
            S.SyncExcludedApps.Add(app); Save(); picker.SelectedItem = null; Render();
        });
        add.Name = "SyncExcludedAppAddButton";
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        addRow.Children.Add(picker); add.Margin = new Thickness(8, 0, 0, 0); addRow.Children.Add(add);
        card.Children.Add(addRow);
        Explain(card, "从正在运行的应用中选择。复制时这些应用在前台，文本和图片都不发送。");
        refreshControls.Add(Render);
        Render();
    }

    private void BuildSyncSectionContent()
    {
        var section = Section("同步");
        var card = Card(section);
        var toggle = Toggle(Say("与局域网内已配对设备同步", "和配对的电脑同步"), () => S.SyncEnabled, value =>
        { S.SyncEnabled = value; owner.Store.SaveSettings(); _ = owner.ApplySyncPreferencesAsync(); });
        toggle.Name = "SyncEnabledToggle"; card.Children.Add(toggle);
        Explain(card, "同步默认关闭。收到的文本和图片进入历史；暂停记录仍可接收。",
            "和同一网络里配对过的电脑直接互传，收到的进入历史，暂停记录时也能收。第一次打开时，Windows 问到网络访问，只允许可信的专用网络。连不上可以手动输入对方地址。");
        card = OptionsOf(card, () => S.SyncEnabled);
        var autoClipboard = Toggle(Say("收到后自动写入剪贴板", "收到后写入剪贴板"), () => S.SyncWriteReceivedToClipboard, value =>
        { S.SyncWriteReceivedToClipboard = value; owner.Store.SaveSettings(); });
        autoClipboard.Name = "SyncWriteReceivedToClipboardToggle";
        card.Children.Add(autoClipboard);
        Explain(card, "默认关闭。开启后，新收到的文本或图片会替换剪贴板原有内容，不会再次记录或回传。", "新收到的内容会替换剪贴板里原有的，不会再记录或传回去。");
        BuildSelectiveSync(card);
        var name = new TextBox { Name = "SyncDeviceNameInput", Text = S.SyncDeviceName, MinWidth = 170, MaxWidth = 250, MaxLength = 256 };
        AsPlainInput(name);
        name.LostKeyboardFocus += (_, _) =>
        {
            try
            {
                _ = new UTF8Encoding(false, true).GetBytes(name.Text);
                if (name.Text.EnumerateRunes().Count() is < 1 or > 128) throw new ArgumentException();
                if (S.SyncDeviceName == name.Text) return;
                S.SyncDeviceName = name.Text; owner.Store.SaveSettings(); _ = owner.ApplySyncPreferencesAsync();
            }
            catch (ArgumentException) { name.Text = S.SyncDeviceName; owner.ShowStatus("设备名称需要 1–128 个字符。"); }
        };
        var more = Simple ? AddFold(card, "名称和端口") : null; var advanced = more?.Inner ?? card;
        advanced.Children.Add(Row("本机名称", name));
        var port = new TextBox { Name = "SyncPortInput", Text = S.SyncPort.ToString(), Width = 86, MaxLength = 5 };
        AsPlainInput(port);
        port.LostKeyboardFocus += (_, _) =>
        {
            if (!int.TryParse(port.Text, out int number) || number is < 1 or > 65535) { port.Text = S.SyncPort.ToString(); return; }
            if (S.SyncPort == number) return;
            S.SyncPort = number; owner.Store.SaveSettings(); _ = owner.ApplySyncPreferencesAsync();
        };
        advanced.Children.Add(Row("监听端口", port));
        var status = HideWhen(Note("同步已关闭"), "同步已关闭"); status.Name = "SyncStatusText"; card.Children.Add(status);
        var publication=Note("发布：未运行");publication.Name="SyncPublicationStatusText";advanced.Children.Add(publication);
        var browsing=Note("浏览：未运行");browsing.Name="SyncBrowseStatusText";advanced.Children.Add(browsing);
        var network=Note("网络诊断：同步已关闭");network.Name="SyncNetworkStatusText";advanced.Children.Add(network);
        var pair = Button("配对新设备…", () => _ = owner.ShowSyncPairingAsync()); pair.Name = "PairNewDeviceButton";
        pair.HorizontalAlignment = HorizontalAlignment.Left; card.Children.Add(pair); AsRow(pair, "\uE76C");
        var peers = new StackPanel { Name = "SyncPairedDevices", Margin = new Thickness(0, Simple ? 0 : 8, 0, 0) }; card.Children.Add(peers);
        if (!Simple) card.Children.Add(Note("首次开启监听时，如 Windows 提示网络访问，请仅允许你信任的专用局域网。若连接失败，可手动输入对端地址。"));
        if (more is not null) { card.Children.Remove(more.Whole); card.Children.Add(more.Whole); } // What is seldom needed comes last.
        AsOptions(card); BuildPhoneLinkCard(section);
        if (Simple)
        {
            // Both ways of sending go by these, so they stand by themselves, and can be set before anything is sent.
            var filters = Card(section); var frame = (Border)filters.Parent; section.Children.Remove(frame); BuildSendFilters(filters); section.Children.Add(frame); GreyWhile(filters, () => !S.SyncEnabled && !S.PhoneLinkEnabled);
        }
        (Guid Id,string Name,bool Connected)[]? renderedPeers=null;
        void Refresh()
        {
            if(!IsVisible)return;
            publication.Text=owner.Sync?.PublicationStatus ?? "发布：未运行";
            browsing.Text=owner.Sync?.BrowseStatus ?? "浏览：未运行";
            network.Text=owner.Sync?.NetworkStatus ?? "网络诊断：同步已关闭";
            status.Text = owner.Sync?.Status ?? "同步已关闭"; pair.IsEnabled = S.SyncEnabled && owner.Sync?.Running == true;
            if (!name.IsKeyboardFocusWithin) name.Text = S.SyncDeviceName;
            if (!port.IsKeyboardFocusWithin) port.Text = S.SyncPort.ToString();
            var devices=owner.Sync?.PairedDevices ?? Array.Empty<PairedDevice>();
            var nextPeers=devices.Select(device=>(Id:device.DeviceId,Name:device.DeviceName,Connected:owner.Sync?.IsConnected(device.DeviceId)==true)).ToArray();
            if(renderedPeers is not null && renderedPeers.SequenceEqual(nextPeers))return;
            renderedPeers=nextPeers;
            peers.Children.Clear();
            foreach (var device in devices)
            {
                var label = new TextBlock { Text = device.DeviceName + (owner.Sync?.IsConnected(device.DeviceId) == true ? " · 已连接" : " · 未连接"),
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center };
                var remove = Button("移除", async () =>
                {
                    try { if (owner.Sync is not null) await owner.Sync.RemoveAsync(device.DeviceId); }
                    catch (Exception error) { owner.ShowStatus("设备未能移除（" + error.GetType().Name + "）"); }
                });
                AsCross(remove, "移除 " + device.DeviceName); var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) }; DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove); row.Children.Add(label); peers.Children.Add(row);
            }
        }
        bool observing=false;
        void Observe()
        {
            if(!IsVisible)return;
            if(!observing) { owner.SyncChanged+=Refresh; observing=true; }
            Refresh();
        }
        void Unobserve() { if(observing) { owner.SyncChanged-=Refresh; observing=false; } }
        Loaded+=(_,_)=>Observe();
        Unloaded+=(_,_)=>Unobserve();
        IsVisibleChanged+=(_,_)=>{if(IsVisible)Observe();else Unobserve();};
        refreshControls.Add(Refresh);Observe();
    }
}
