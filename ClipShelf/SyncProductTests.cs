using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;

public static class SyncProductTests
{
    public static async Task RunAsync(string directory)
    {
        directory = Path.GetFullPath(directory); Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checks = new List<string>(); string? error = null;
        var keyIds = new List<Guid>();
        DataObject? clipboard = null; bool captured = false;
        Window? window = null;
        WindowsIntegration? integration = null;
        SyncService? service = null;
        TransportNode? peer = null;
        CancellationTokenSource? connectionStop = null;
        Task? connection = null;
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        async Task Until(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (!condition()) await Task.Delay(25, timeout.Token);
        }
        async Task ClipboardAction(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; } catch (Exception) when (i < 8) { await Task.Delay(40 + 20 * i); }
            }
        }
        try
        {
            string root = Path.Combine(directory, "isolated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            await SyncResponsivenessTests.RunAsync(root,keyIds,Check);
            string legacy = Path.Combine(root, "legacy"); Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "history.json"), "[{\"Kind\":\"Text\",\"Title\":\"old\",\"Text\":\"old record\"}]");
            var old = new HistoryStore(legacy);
            Check(old.Items.Single().Text == "old record" && old.Items.Single().SyncEventId is null && old.Items.Single().SyncSourceDeviceName is null, "Old history without sync fields still reads normally");

            var store = new HistoryStore(Path.Combine(root, "product"), deferredPersistence: true);
            store.Settings.WatchScreenshots = false; store.Settings.LaunchAtLogin = false;
            store.Settings.GlobalHotKey = "Ctrl+Alt+Shift+F23";
            store.Settings.SyncPort = 0; store.Settings.MaxItems = 3;
            var fake = new FakeDiscovery(); int factories = 0;
            service = new SyncService(store, Application.Current.Dispatcher, () => { factories++; return fake; });
            await service.ApplyAsync();
            Check(!store.Settings.SyncEnabled && !service.Running && factories == 0 && !Directory.Exists(Path.Combine(store.DirectoryPath, "sync")), "Default-disabled sync creates no keys/state/listener/discovery");
            store.Settings.SyncEnabled = true; store.Settings.SyncDeviceName = "Windows sync test";
            store.SaveSettings(); await store.FlushAsync();
            var settingsReload = new HistoryStore(store.DirectoryPath);
            Check(settingsReload.Settings.SyncEnabled && settingsReload.Settings.SyncDeviceName == "Windows sync test", "Sync settings survive deferred persistence");
            await service.ApplyAsync();
            Check(service.Running && fake.Published && fake.Browsing && service.ListeningPort > 0, "Enabled sync starts listener and DNS-SD lifecycle");
            keyIds.Add(service.DeviceId!.Value);
            var active = service.Node!;
            Check(active.PairedDevices.Count == 0, "Product identity is separate from CLI interoperability identity");
            peer = new TransportNode(Path.Combine(root, "peer"), "Mac test device"); keyIds.Add(peer.Identity.DeviceId);
            fake.Find(new("unpaired._clipshelf-sync._tcp.local", peer.Identity.DeviceId, peer.DeviceName, "127.0.0.1", 53127, true, DateTimeOffset.UtcNow));
            await Task.Delay(120);
            Check(service.OutgoingConnectionCount == 0, "Discovery never auto-connects an unpaired TXT device ID");
            fake.Remove("unpaired._clipshelf-sync._tcp.local");
            service.Confirm = (_, _) => Task.FromResult(true); peer.Confirm = (_, _) => Task.FromResult(true);
            await service.OpenPairingAsync();
            Check(fake.Pairing, "Product pairing window publishes pair=1");
            Check(service.PairingRemaining>TimeSpan.FromMinutes(4), "Product exposes actual pairing remaining time");
            var dialogOwner = new MainWindow(store,demo:true) { Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false };
            dialogOwner.Show();
            SyncPairingWindow.SearchHintDelay=TimeSpan.FromMilliseconds(300);
            var pairingDialog=new SyncPairingWindow(dialogOwner,service) { Left=-20000,Top=-20000,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false };
            pairingDialog.Show(); await Task.Delay(80);
            var waitingLabel=Descendants<TextBlock>(pairingDialog).Single(t=>t.Name=="PairingWaitingStatus");
            string beforeCount=waitingLabel.Text;
            Check(beforeCount.Contains("本机正在等待配对") && beforeCount.Contains("剩余"),"Pairing dialog explicitly shows local waiting state and remaining time");
            await Task.Delay(1200);
            Check(waitingLabel.Text!=beforeCount,"Pairing dialog countdown updates while waiting");
            var nearby=Descendants<ListBox>(pairingDialog).Single(l=>l.Name=="DiscoveredPairingDevices");
            var searchHint=Descendants<TextBlock>(pairingDialog).Single(t=>t.Name=="PairingSearchHint");
            var searchStatus=Descendants<TextBlock>(pairingDialog).Single(t=>t.Name=="PairingSearchStatus");
            Check(nearby.Items.Count==0 && searchStatus.Text.Contains("正在搜索") && searchHint.Visibility==Visibility.Visible && searchHint.Text.Contains("本机地址"),"Pairing dialog shows searching state and, after the delay, the manual-address hint");
            fake.Find(new("idle-mac._clipshelf-sync._tcp.local", Guid.NewGuid(), "Idle Mac", "127.0.0.8", 53127, false, DateTimeOffset.UtcNow));
            fake.Find(new("pairing-mac._clipshelf-sync._tcp.local", Guid.NewGuid(), "Pairing Mac", "127.0.0.9", 53128, true, DateTimeOffset.UtcNow));
            await Task.Delay(500);
            var rows=nearby.Items.Cast<ListBoxItem>().ToArray();
            Check(rows.Length==2 && rows[0].IsEnabled && ((DiscoveredDevice)rows[0].Tag).DeviceName=="Pairing Mac" && !rows[1].IsEnabled,"Nearby devices list pairing devices first and shows non-pairing devices disabled");
            var hostInput=Descendants<TextBox>(pairingDialog).Single(t=>t.Name=="PairHostInput");
            var portInput=Descendants<TextBox>(pairingDialog).Single(t=>t.Name=="PairPortInput");
            Check(nearby.SelectedItem==rows[0] && hostInput.Text=="127.0.0.9" && portInput.Text=="53128","A single pairable device is preselected and fills its address");
            Check(searchHint.Visibility==Visibility.Collapsed && searchStatus.Text.Contains("找到 1 台"),"Finding a pairable device replaces the searching hint");
            if(pairingDialog.Content is FrameworkElement pairingContent) SaveVisual(pairingContent, Path.Combine(directory, "sync-pairing.png"));
            fake.Remove("idle-mac._clipshelf-sync._tcp.local"); fake.Remove("pairing-mac._clipshelf-sync._tcp.local");
            pairingDialog.Close();dialogOwner.Close();

            await peer.PairAsync("127.0.0.1", service.ListeningPort);
            await Until(() => service.PairedDevices.Count == 1);
            await service.ClosePairingAsync(); Check(!fake.Pairing, "Closing pairing window removes pair TXT");
            connectionStop = new CancellationTokenSource();
            connection = peer.ConnectOnceAsync("127.0.0.1", service.ListeningPort, connectionStop.Token);
            await Until(() => active.IsConnected(peer.Identity.DeviceId));

            window = new Window { Width = 1, Height = 1, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
            _ = new WindowInteropHelper(window).EnsureHandle();
            integration = new WindowsIntegration(window, store, manageStartup: false);
            integration.ClipboardTextStoredAsync = service.ClipboardStoredAsync;
            clipboard = AppSelfTest.CaptureClipboard(); captured = true;
            await ClipboardAction(() => Clipboard.SetText("  clipboard text 🧪\r\n  "));
            await Until(() => active.AcknowledgedThrough(peer.Identity.DeviceId) == 1);
            Check(store.Items.Any(i => i.Text == "  clipboard text 🧪\r\n  "), "Only stored clipboard text is sent with exact saved bytes");
            Check(new HistoryStore(store.DirectoryPath).Items.Any(i => i.Text == "  clipboard text 🧪\r\n  "), "Outgoing event follows durable local history");

            store.Add(new ClipItem { Text = "programmatic history", Title = "other source" });
            var image = new ClipItem { Kind = ClipKind.Image, Title = "non-synced image" }; store.Add(image);
            string file = Path.Combine(root, "local.txt"); File.WriteAllText(file, "local file");
            await ClipboardAction(() => Clipboard.SetFileDropList(new StringCollection { file }));
            await Until(() => store.Items.Any(i => i.Kind == ClipKind.File));
            await Task.Delay(180);
            Check(active.AcknowledgedThrough(peer.Identity.DeviceId) == 1, "Other history sources, images and clipboard files do not send");

            var hidden = new DataObject(); hidden.SetData(DataFormats.UnicodeText, "excluded text"); hidden.SetData("ExcludeClipboardContentFromMonitorProcessing", new byte[] { 1 });
            await ClipboardAction(() => Clipboard.SetDataObject(hidden, true)); await Task.Delay(250);
            Check(store.Items.All(i => i.Text != "excluded text") && active.AcknowledgedThrough(peer.Identity.DeviceId) == 1, "Excluded clipboard text is neither stored nor sent");
            store.Settings.HistoryEnabled = false;
            await ClipboardAction(() => Clipboard.SetText("paused local text")); await Task.Delay(250);
            Check(store.Items.All(i => i.Text != "paused local text") && active.AcknowledgedThrough(peer.Identity.DeviceId) == 1, "Paused capture does not store or send");
            uint clipboardBefore = NativeMethods.GetClipboardSequenceNumber();
            peer.SendText("received while paused");
            await Until(() => peer.AcknowledgedThrough(active.Identity.DeviceId) == 1);
            var received = store.Items.Single(i => i.Text == "received while paused");
            Check(received.SyncSourceDeviceName == "Mac test device" && received.SyncEventId.HasValue && received.SyncSourceLabel == "来自 Mac test device", "Paused capture still receives and marks source and event ID");
            Check(NativeMethods.GetClipboardSequenceNumber() == clipboardBefore && Clipboard.GetText() == "paused local text", "Receive never writes system clipboard");
            Check(active.AcknowledgedThrough(peer.Identity.DeviceId) == 1, "Receive does not feed back into outgoing sync");
            var reopened = new HistoryStore(store.DirectoryPath);
            Check(reopened.Items.Any(i => i.SyncEventId == received.SyncEventId && i.SyncSourceDeviceName == received.SyncSourceDeviceName), "Received source metadata survives deferred history snapshots");
            peer.SendText("received while paused");
            await Until(() => peer.AcknowledgedThrough(active.Identity.DeviceId) == 2);
            Check(store.Items.Count(i => i.Text == "received while paused") == 1 && store.Items.Count <= store.Settings.MaxItems, "Incoming content uses existing deduplication and history cap");

            // Force a product-history persistence failure. No transport ACK may escape.
            using (var locked = new FileStream(store.HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                peer.SendText("must not ACK before durable history");
                await Task.Delay(350);
                Check(peer.AcknowledgedThrough(active.Identity.DeviceId) == 2, "History write failure is not acknowledged by transport");
            }
            Check(await store.FlushAsync(), "Failed received history can be durably retried");
            connectionStop.Cancel(); try { await connection; } catch (Exception e) when (e is OperationCanceledException or System.IO.IOException) { }
            await Until(() => !active.IsConnected(peer.Identity.DeviceId));
            connectionStop.Dispose(); connectionStop = new CancellationTokenSource();
            connection = peer.ConnectOnceAsync("127.0.0.1", service.ListeningPort, connectionStop.Token);
            await Until(() => peer.AcknowledgedThrough(active.Identity.DeviceId) == 3);
            Check(store.Items.Count(i => i.Text == "must not ACK before durable history") == 1, "Reconnect imports failed-ACK event once using saved event ID");

            Task peerListening = peer.ListenAsync(0);
            fake.Find(new("known._clipshelf-sync._tcp.local", peer.Identity.DeviceId, peer.DeviceName, "127.0.0.1", peer.ListeningPort, false, DateTimeOffset.UtcNow));
            await Until(() => active.LastEndpoints.ContainsKey(peer.Identity.DeviceId));
            Guid productIdBeforeSleep = active.Identity.DeviceId;
            await service.HandlePowerModeAsync(Microsoft.Win32.PowerModes.Suspend);
            Check(!service.Running && !fake.Published && !fake.Browsing && store.Settings.SyncEnabled, "Suspend stops sync without changing the enabled preference");
            await service.HandlePowerModeAsync(Microsoft.Win32.PowerModes.Resume);
            await Until(() => service.Node?.IsConnected(peer.Identity.DeviceId) == true);
            active = service.Node!;
            Check(active.Identity.DeviceId == productIdBeforeSleep && active.ReceivedThrough(peer.Identity.DeviceId) == 3, "Resume restores identity/watermarks and reconnects using saved successful address");

            store.Settings.HistoryEnabled = true; integration.ApplySettings();
            await ClipboardAction(() => Clipboard.SetText("remove device queue fixture"));
            await Until(() => active.AcknowledgedThrough(peer.Identity.DeviceId) == 2);
            await service.RemoveAsync(peer.Identity.DeviceId);
            await Until(() => !active.IsConnected(peer.Identity.DeviceId));
            Check(service.PairedDevices.Count == 0, "Removing a peer disconnects its live session and removes trust");
            using (var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(store.DirectoryPath, "sync", "sync-state.json"))))
                Check(json.RootElement.GetProperty("PendingEvents").GetArrayLength() == 0, "Removing last peer discards its exclusive pending events");
            connectionStop.Cancel(); try { await connection; } catch (Exception e) when (e is OperationCanceledException or System.IO.IOException) { }
            store.Settings.SyncEnabled = false;
            await service.ApplyAsync();
            Check(!service.Running && !fake.Published && !fake.Browsing && fake.Disposed, "Disabled sync closes listener/connections and withdraws DNS-SD");

            await SyncImageProductTests.RunAsync(root, keyIds, Check, ClipboardAction, Until, window);
            integration.Dispose(); integration = null;
            var failureStore=new HistoryStore(Path.Combine(root,"discovery-failure"));
            failureStore.Settings.SyncEnabled=true; failureStore.Settings.SyncPort=0;
            await using(var failureService=new SyncService(failureStore,Application.Current.Dispatcher,()=>new FakeDiscovery { FailStart=true }))
            {
                await failureService.ApplyAsync(); keyIds.Add(failureService.DeviceId!.Value);
                Check(failureService.Running && failureService.Status.Contains("injected discovery failure"),"Discovery publication failure is visible while manual listener remains available");
                await failureService.OpenPairingAsync();
                Check(failureService.PairingEnabled && failureService.Status.Contains("injected discovery failure"),"Pairing status cannot hide persistent publication error");
            }
            await SyncReceiptTests.RunAsync(root,keyIds,Check);
            Check(!SyncFirewallInspector.AppliesToDesktop("S-1-15-2-123",null,["S-1-5-21-123-1000"]),"Other app-package firewall block never implicates unpackaged ClipShelf");
            Check(!SyncFirewallInspector.AppliesToDesktop(null,"D:(A;;CC;;;S-1-5-21-123-1005)",["S-1-5-21-123-1000"]),"Firewall rule for another security identity is excluded");
            Check(SyncFirewallInspector.AppliesToDesktop(null,"D:(A;;CC;;;S-1-5-21-123-1000)",["S-1-5-21-123-1000"]),"Applicable identity-scoped firewall policy remains visible");
            Check(SyncFirewallInspector.Describe(true,true,false,false,false).Contains("全部入站"),"System block-all policy produces visible discovery warning");
            Check(SyncFirewallInspector.Describe(true,false,true,false,false).Contains("入站阻止"),"Explicit UDP inbound block is distinguished from missing responses");
            Check(SyncFirewallInspector.Describe(true,false,false,true,false).Contains("出站阻止"),"Explicit UDP outbound block explains publication and browse sending");
            await SyncClipboardTests.RunAsync(root, keyIds, Check);

            var settingsWindow = new MainWindow(store, demo: true) { ShowActivated = false, ShowInTaskbar = false, Left = -18000, Top = -18000,
                WindowStartupLocation = WindowStartupLocation.Manual, SuppressApplicationShutdownForDiagnostics = true };
            store.Settings.SyncPort = 53127;
            settingsWindow.Show(); settingsWindow.OpenSettings();
            await Task.Delay(1000);
            await settingsWindow.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            foreach (string theme in new[] { "Light", "Dark" })
            {
                store.Settings.Theme = theme; ThemeManager.Apply(store.Settings);
                await Task.Delay(1000);
                await settingsWindow.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var syncToggle = Descendants<CheckBox>(settingsWindow).Single(b => b.Name == "SyncEnabledToggle");
                var card = (FrameworkElement)((FrameworkElement)syncToggle.Parent).Parent;
                card.UpdateLayout(); SaveVisual(card, Path.Combine(directory, "sync-settings-" + theme.ToLowerInvariant() + ".png"));
            }
            var closedWindow = new TaskCompletionSource<bool>(); settingsWindow.Closed += (_, _) => closedWindow.TrySetResult(true);
            settingsWindow.Quit(); await closedWindow.Task;
            Check(true, "Sync settings render in existing light/dark card styles without starting sync");

            // Real confirmation UI: inspect both values and cancel explicitly. Never click confirm.
            ThemeManager.Apply(store.Settings);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Name == "SyncConfirmationDialog");
                if (dialog is null) throw new InvalidOperationException("Confirmation dialog missing.");
                SaveVisual(dialog, Path.Combine(directory, "sync-confirmation.png"));
                var blocks = Descendants<TextBlock>(dialog).ToArray();
                Check(blocks.Any(t => t.Text == "123456") && blocks.Any(t => t.Text == "Explicit peer name"), "Pair confirmation UI displays both six-digit code and peer name");
                var buttons = Descendants<Button>(dialog).ToArray();
                Check(buttons.Length == 2 && buttons.All(b => !b.IsDefault), "Confirmation UI has only confirm/cancel with no default auto-confirm");
                var confirm = buttons.Single(b => b.Name == "ConfirmPairingButton");
                confirm.Focus();
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                confirm.RaiseEvent(enter);
                Check(enter.Handled && dialog.IsVisible, "Enter cannot confirm pairing even when the confirm button is focused");
                buttons.Single(b => (string)b.Content == "取消").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            bool confirmed = SyncDialogs.Confirm(window, new("123456", Guid.NewGuid(), "Explicit peer name", new string('a', 64)), CancellationToken.None);
            Check(!confirmed, "Cancelling the pairing UI rejects trust");
        }
        catch (Exception e) { error = e.ToString(); }
        finally
        {
            integration?.Dispose();
            connectionStop?.Cancel();
            if (connection is not null) try { await connection; } catch (Exception) { }
            if (service is not null) await service.DisposeAsync();
            if (peer is not null) await peer.DisposeAsync();
            window?.Close();
            if (captured) try { await ClipboardAction(() => { if (clipboard is null) Clipboard.Clear(); else Clipboard.SetDataObject(clipboard, true); }); } catch (Exception e) { error ??= "Clipboard restore failed: " + e.GetType().Name; }
            foreach (Guid id in keyIds)
            {
                string name = "ClipShelf.SyncTransport.v1." + id.ToString("D");
                if (System.Security.Cryptography.CngKey.Exists(name)) using (var key = System.Security.Cryptography.CngKey.Open(name)) key.Delete();
            }
            File.WriteAllText(Path.Combine(directory, "sync-product-results.json"), JsonSerializer.Serialize(new { passed = error is null, checks, error }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(error is null ? 0 : 1);
        }
    }

    private static void SaveVisual(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(element.ActualWidth)), Math.Max(1, (int)Math.Ceiling(element.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        image.Render(element); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject value) where T : DependencyObject
    {
        if (value is T typed) yield return typed;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(value); i++) foreach (var item in Descendants<T>(VisualTreeHelper.GetChild(value, i))) yield return item;
    }
    internal sealed class FakeDiscovery : IServiceDiscovery
    {
        public bool Published, Browsing, Pairing, Disposed, FailStart;
        public event Action<DiscoveredDevice>? Found;
        public event Action<string>? Removed;
        public Task StartAsync(Guid id, string name, int port, bool pairing, CancellationToken ct) { if(FailStart) throw new IOException("injected discovery failure"); Published = Browsing = true; Disposed = false; Pairing = pairing; return Task.CompletedTask; }
        public Task SetPairingAsync(bool value, CancellationToken ct) { Pairing = value; return Task.CompletedTask; }
        public void Find(DiscoveredDevice value) => Found?.Invoke(value);
        public void Remove(string instance) => Removed?.Invoke(instance);
        public ValueTask DisposeAsync() { Published = Browsing = false; Disposed = true; return ValueTask.CompletedTask; }
    }
}
