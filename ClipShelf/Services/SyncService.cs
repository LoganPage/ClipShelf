using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ClipShelf.SyncTransport;
using Microsoft.Win32;

namespace ClipShelf;

// Created lazily: the disabled path has no key access, sockets, discovery, timers or power subscriptions.
public sealed partial class SyncService : IAsyncDisposable
{
    private readonly HistoryStore store;
    private readonly Dispatcher dispatcher;
    private readonly Func<IServiceDiscovery> discoveryFactory;
    private readonly SemaphoreSlim changes = new(1);
    private readonly object viewGate = new();
    private readonly Dictionary<string, DiscoveredDevice> discovered = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Dial> dials = new();
    private readonly HashSet<string> rejectedEndpoints = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? running;
    private TransportNode? node;
    private IServiceDiscovery? discovery;
    private Task? listening, maintenance;
    private IReadOnlyList<PairedDevice> offlinePeers = Array.Empty<PairedDevice>();
    private string currentName = "";
    private int currentPort;
    private bool powerSubscribed;
    private string? discoveryWarning;
    private string status = "同步已关闭";
    public event Action? Changed;
    public event Action? HistoryImported;
    public event Action? HistoryImporting;
    public Func<string, CancellationToken, Task<bool>>? WriteReceivedClipboardAsync { get; set; }
    public Func<byte[], CancellationToken, Task<bool>>? WriteReceivedImageAsync { get; set; }
    internal SyncFilterSettings Filter => new(store.Settings.SyncText, store.Settings.SyncImages, store.Settings.SyncSkipSensitive,
        store.Settings.SyncSkipNumericCodes, store.Settings.SyncExcludedApps ?? new List<string>(SyncContentFilter.DefaultExcludedApps));
    // Last reason a capture was not sent (rule name only, never the content). For diagnostics and tests.
    internal string? LastSkipReason { get; private set; }
    public ConfirmPairing Confirm { get; set; } = (_, _) => Task.FromResult(false);
    private string networkStatus="网络诊断：同步已关闭";
    private DateTimeOffset firewallChecked;
    internal TransportNode? Node => node;
    internal int OutgoingConnectionCount => dials.Count;

    public SyncService(HistoryStore store, Dispatcher dispatcher) : this(store, dispatcher, () => new WindowsDnsSd()) { }
    internal SyncService(HistoryStore store, Dispatcher dispatcher, Func<IServiceDiscovery> discoveryFactory)
    { this.store = store; this.dispatcher = dispatcher; this.discoveryFactory = discoveryFactory; }

    private void SetStatus(string text) { lock (viewGate) status = text; Notify(); }
    internal Task RefreshCatalogAsync() => RunOnWorker(RefreshCatalogCoreAsync);
    private async Task RefreshCatalogCoreAsync()
    {
        await changes.WaitAsync();
        try
        {
            if (node is not null) return;
            try { offlinePeers = TransportCatalog.ReadPeers(Path.Combine(store.DirectoryPath, "sync")); }
            catch (Exception error) { SetStatus("无法读取配对列表（" + error.GetType().Name + "）"); }
        }
        finally { changes.Release(); }
    }

    public Task ApplyAsync() => RunOnWorker(ApplyCoreAsync);
    private async Task ApplyCoreAsync()
    {
        await changes.WaitAsync();
        try
        {
            if (!store.Settings.SyncEnabled) { SetStatus("正在关闭同步…"); await StopCore(); return; }
            // §1: toggling image sync reconnects existing sessions so the new Hello takes effect.
            if (node is not null && currentName == store.Settings.SyncDeviceName && currentPort == store.Settings.SyncPort) { node.ImageSyncEnabled = store.Settings.SyncImages; return; }
            await StopCore();
            SetStatus("正在开启同步…");
            currentName = store.Settings.SyncDeviceName; currentPort = store.Settings.SyncPort;
            running = new CancellationTokenSource();
            var ct = running.Token;
            try
            {
                node = await Task.Run(() => new TransportNode(Path.Combine(store.DirectoryPath, "sync"), currentName), ct);
                var active = node;
                active.Confirm = (prompt, token) => Confirm(prompt, token);
                active.ImportTextAsync = ImportAsync;
                active.ImportImageAsync = ImportImageAsync;
                active.ImageSyncEnabled = store.Settings.SyncImages;
                int pairedBefore = active.PairedDevices.Count;
                active.SessionReady += (_, _, _) => { SetStatus("同步已连接"); };
                active.SessionClosed += _ => Notify();
                active.PeerAuthenticated += peerId =>
                {
                    lock (viewGate) rejectedEndpoints.RemoveWhere(k => k.StartsWith(peerId + "|", StringComparison.OrdinalIgnoreCase));
                };
                active.PairingChanged += () =>
                {
                    int nowCount = active.PairedDevices.Count;
                    if (nowCount > pairedBefore)
                    {
                        lock (viewGate)
                        {
                            foreach (var peer in active.PairedDevices)
                                rejectedEndpoints.RemoveWhere(k => k.StartsWith(peer.DeviceId + "|", StringComparison.OrdinalIgnoreCase));
                        }
                        SetStatus("配对完成");
                    }
                    pairedBefore = nowCount;
                    Notify();
                };
                active.Diagnostic += code => { if (!ct.IsCancellationRequested) SetStatus(code == "pair_failed" ? "配对未完成，请核对数字后重试" : "连接已断开，等待重连"); };
                listening = active.ListenAsync(currentPort, ct);
                _ = ObserveListener(listening, ct);
                discovery = discoveryFactory();
                if(discovery is WindowsDnsSd mdns) mdns.Failed += message => { discoveryWarning="局域网服务发布失败："+message; Notify(); };
                discovery.Found += Found;
                discovery.Removed += Removed;
                try { await discovery.StartAsync(active.Identity.DeviceId, currentName, active.ListeningPort, false, ct); discoveryWarning=null; SetStatus("同步已开启 · 等待已配对设备"); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    await discovery.DisposeAsync(); discovery = null;
                    discoveryWarning="自动发现/发布不可用（"+error.Message+"），可手动输入地址配对"; Notify();
                }
                if(discovery is WindowsDnsSd) { networkStatus=await Task.Run(SyncFirewallInspector.Read,ct);firewallChecked=DateTimeOffset.UtcNow; }
                foreach (var saved in active.LastEndpoints) StartDial(saved.Key, saved.Value.Host, saved.Value.Port);
                AddEndpointHints(active);
                if(discovery is WindowsDnsSd) await SaveNetworkDiagnostics();
                maintenance = Maintain(ct);
                if (!powerSubscribed) { SystemEvents.PowerModeChanged += PowerChanged; powerSubscribed = true; }
            }
            catch (Exception error)
            {
                await StopCore(); System.Diagnostics.Trace.TraceError("Sync could not start: {0}", error.GetType().Name);
                SetStatus(error is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse } ? "端口已被占用，请换一个端口" : "同步没能启动，请关掉再打开试试");
            }
        }
        finally { changes.Release(); Notify(); }
    }

    private async Task ObserveListener(Task task, CancellationToken ct)
    {
        try { await task; } catch (Exception error) { if (!ct.IsCancellationRequested) SetStatus("监听失败（" + error.GetType().Name + "）"); }
    }

    // The caller is the clipboard capture path, never generic history Changed/Add.
    internal async Task ClipboardStoredAsync(ClipItem item, string? foregroundApp = null)
    {
        var active = node;
        if (active is null || !store.Settings.SyncEnabled || !store.Settings.HistoryEnabled || item.Kind != ClipKind.Text || string.IsNullOrWhiteSpace(item.Text)) return;
        string text = item.Text;
        // §4.2: filtered content stays in history but never becomes an event (no sequence, no floor).
        if (SyncContentFilter.TextBlockedReason(text, foregroundApp, Filter) is { } reason) { LastSkipReason = reason; return; }
        LastSkipReason = null;
        if (!await store.FlushAsync()) { SetStatus("历史尚未保存，本次文本未发送"); return; }
        if (active != node || !store.Settings.SyncEnabled || active.PairedDevices.Count == 0) return;
        try { await Task.Run(() => active.SendText(text)); }
        catch (Exception error) { SetStatus("文本未能加入同步队列（" + error.GetType().Name + "）"); }
    }

    // §4.1: called once a new clipboard image entered history; png is the stored PNG.
    internal async Task ClipboardImageStoredAsync(ClipItem item, byte[] png, string? foregroundApp = null)
    {
        var active = node;
        if (active is null || !store.Settings.SyncEnabled || !store.Settings.HistoryEnabled || item.Kind != ClipKind.Image) return;
        try
        {
            var (width, height) = await Task.Run(() => { var image = NativeClipboard.DecodeImage(png); return (image.PixelWidth, image.PixelHeight); });
            if (SyncContentFilter.ImageBlockedReason(png.Length, width, height, foregroundApp, Filter) is { } reason) { LastSkipReason = reason; return; }
            LastSkipReason = null;
            if (!await store.FlushAsync()) { SetStatus("历史尚未保存，本次图片未发送"); return; }
            if (active != node || !store.Settings.SyncEnabled || active.PairedDevices.Count == 0) return;
            await Task.Run(() => active.SendImage(png, width, height));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { SetStatus("图片未能加入同步队列（" + error.GetType().Name + "）"); }
    }

    // §2.4 / §7: the image file and history are durable before this returns and the transport ACKs.
    private async Task ImportImageAsync(IncomingImage incoming, CancellationToken ct)
    {
        await dispatcher.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            HistoryImporting?.Invoke();
            bool newlyImported = !store.Items.Any(item => item.SyncEventId == incoming.EventId);
            bool firstDurableImport = newlyImported || !IsEventPersisted(incoming.EventId);
            if (newlyImported)
            {
                var item = new ClipItem
                {
                    Id = Guid.NewGuid(), Kind = ClipKind.Image, Title = "同步图片", CreatedAt = DateTimeOffset.Now,
                    SyncSourceDeviceName = incoming.DeviceName, SyncEventId = incoming.EventId
                };
                item.ImagePath = store.ImagePathFor(item.Id);
                string path = item.ImagePath, temp = path + ".sync.tmp";
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough)) { stream.Write(incoming.Png); stream.Flush(true); }
                    File.Move(temp, path, true);
                }, ct);
                store.Add(item);
            }
            else store.Save();
            if (!await store.FlushAsync()) throw new IOException("Incoming history could not be persisted.");
            ct.ThrowIfCancellationRequested();
            HistoryImported?.Invoke();
            if (firstDurableImport && store.Items.Any(item => item.SyncEventId == incoming.EventId) && store.Settings.SyncWriteReceivedToClipboard && WriteReceivedImageAsync is { } write)
            {
                if (!await write(incoming.Png, ct)) SetStatus("图片已收录，但未能自动写入剪贴板");
            }
        }, DispatcherPriority.Normal, ct).Task.Unwrap().WaitAsync(ct);
    }

    private async Task ImportAsync(IncomingText incoming, CancellationToken ct)
    {
        // Cancellation releases a network worker even if the dispatcher is exiting.
        await dispatcher.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            HistoryImporting?.Invoke();
            bool newlyImported = !store.Items.Any(item => item.SyncEventId == incoming.EventId);
            bool firstDurableImport=newlyImported || !IsEventPersisted(incoming.EventId);
            if (newlyImported)
                store.Add(new ClipItem
                {
                    Kind = ClipKind.Text, Text = incoming.Text, Title = incoming.Text.Trim(),
                    CreatedAt = DateTimeOffset.Now, SyncSourceDeviceName = incoming.DeviceName, SyncEventId = incoming.EventId
                });
            // A failed first save can leave this event only in memory. Replay must
            // retry that snapshot instead of mistaking its in-memory ID for durability.
            if (!newlyImported) store.Save();
            if (!await store.FlushAsync()) throw new IOException("Incoming history could not be persisted.");
            ct.ThrowIfCancellationRequested();
            HistoryImported?.Invoke();
            // A saved event ID also guards the crash/reconnect gap between history and
            // transport-state commits: retrying it must never replace a newer clipboard.
            if (firstDurableImport && store.Items.Any(item => item.SyncEventId == incoming.EventId) && store.Settings.SyncWriteReceivedToClipboard && WriteReceivedClipboardAsync is { } write)
            {
                if (!await write(incoming.Text, ct)) SetStatus("文本已收录，但未能自动写入剪贴板");
            }
        }, DispatcherPriority.Normal, ct).Task.Unwrap().WaitAsync(ct);
    }

    private bool IsEventPersisted(Guid eventId)
    {
        try
        {
            using var input=File.OpenRead(store.HistoryPath);
            using var json=System.Text.Json.JsonDocument.Parse(input);
            return json.RootElement.EnumerateArray().Any(item=>item.TryGetProperty("SyncEventId",out var id) && id.ValueKind==System.Text.Json.JsonValueKind.String && id.TryGetGuid(out var value) && value==eventId);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    public Task OpenPairingAsync() => RunOnWorker(OpenPairingCoreAsync);
    private async Task OpenPairingCoreAsync()
    {
        var active = node ?? throw new InvalidOperationException("请先开启同步。");
        active.OpenPairingWindow();
        if (discovery is not null)
        {
            try { await discovery.SetPairingAsync(true,running!.Token); }
            catch(Exception error) { discoveryWarning="配对服务发布失败（"+error.Message+"），可手动输入本机地址配对"; }
        }
        SetStatus("配对模式已开启，5 分钟内有效");
    }

    public Task ClosePairingAsync() => RunOnWorker(ClosePairingCoreAsync);
    private async Task ClosePairingCoreAsync()
    {
        node?.ClosePairingWindow();
        if (discovery is not null && running is not null) await discovery.SetPairingAsync(false, running.Token);
        Notify();
    }

    public Task PairAsync(string host, int port, CancellationToken ct) => RunOnWorker(() => PairCoreAsync(host,port,ct));
    private async Task PairCoreAsync(string host, int port, CancellationToken ct)
    {
        var active = node ?? throw new InvalidOperationException("请先开启同步。");
        var started = DateTimeOffset.UtcNow;
        await active.PairAsync(host, port, ct);
        var paired = active.PairedDevices.Where(p => p.PairedAtUtc >= started).OrderByDescending(p => p.PairedAtUtc).FirstOrDefault();
        if (paired is not null)
        {
            active.RememberEndpoint(paired.DeviceId, host, port);
            lock (viewGate) rejectedEndpoints.Remove(Key(paired.DeviceId, host, port));
            StartDial(paired.DeviceId, host, port);
        }
        SetStatus("配对完成");
    }

    public Task RemoveAsync(Guid peer) => RunOnWorker(() => RemoveCoreAsync(peer));
    private async Task RemoveCoreAsync(Guid peer)
    {
        await changes.WaitAsync();
        try
        {
            lock (viewGate) rejectedEndpoints.RemoveWhere(k => k.StartsWith(peer + "|", StringComparison.OrdinalIgnoreCase));
            var active = node;
            if (active is null)
            {
                await Task.Run(() =>
                {
                    TransportCatalog.RemovePeer(Path.Combine(store.DirectoryPath, "sync"), peer);
                    offlinePeers = TransportCatalog.ReadPeers(Path.Combine(store.DirectoryPath, "sync"));
                });
                Notify(); return;
            }
            if (dials.TryRemove(peer, out var dial)) { dial.Cancel(); try { await dial.Task; } catch (OperationCanceledException) { } }
            active.RemovePeer(peer);
            SetStatus("已移除设备并清理其待发事件");
        }
        finally { changes.Release(); }
    }

    // Paired devices' last addresses get unicast discovery even when their multicast reception is broken.
    private void AddEndpointHints(TransportNode active)
    {
        if (discovery is not WindowsDnsSd mdns) return;
        foreach (var saved in active.LastEndpoints)
            if (System.Net.IPAddress.TryParse(saved.Value.Host, out var address)) mdns.AddUnicastHint(address);
    }

    private static string Key(Guid id, string host, int port) => id + "|" + host + "|" + port;
    private void Found(DiscoveredDevice value)
    {
        if (node is null || running?.IsCancellationRequested != false) return;
        lock (viewGate)
        {
            if (discovered.Count >= 256 && !discovered.ContainsKey(value.InstanceName)) return;
            discovered[value.InstanceName] = value;
        }
        // TXT id is only an address hint. ConnectPeerAsync additionally binds the
        // actual TLS pin and Hello to this expected already-paired UUID.
        if (Snapshot.Peers.Any(p => p.DeviceId == value.DeviceId)) _ = Task.Run(() => StartDial(value.DeviceId, value.Host, value.Port));
        Notify();
    }
    private void Removed(string instance) { lock (viewGate) discovered.Remove(instance); Notify(); }

    private void StartDial(Guid peer, string host, int port)
    {
        var active = node; var lifetime = running;
        if (active is null || lifetime is null || lifetime.IsCancellationRequested || active.PairedDevices.All(p => p.DeviceId != peer) || active.IsConnected(peer)) return;
        lock (viewGate) if (rejectedEndpoints.Contains(Key(peer, host, port))) return;
        if (dials.TryGetValue(peer, out var old))
        {
            if (old.Host == host && old.Port == port) return;
            old.Cancel(); return; // Maintenance will pick up the refreshed service after it drains.
        }
        var dial = new Dial(host, port, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
        if (!dials.TryAdd(peer, dial)) { dial.Stop.Dispose(); return; }
        dial.Task = RunDial();
        async Task RunDial()
        {
            void Authenticated(Guid actual)
            { if (actual == peer) active.RememberEndpoint(peer, host, port); }
            active.PeerAuthenticated += Authenticated;
            try { await active.ConnectPeerAsync(peer, host, port, dial.Stop.Token); }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception error) when (error is System.Security.Authentication.AuthenticationException or AuthenticationFailure || error.GetType().Name == "ProtocolException")
            {
                lock (viewGate) rejectedEndpoints.Add(Key(peer, host, port));
                SetStatus("连接未通过身份或协议校验（" + error.GetType().Name + "），请检查对端");
            }
            catch (Exception error)
            {
                SetStatus("连接暂时中断（" + error.GetType().Name + "），稍后将重试");
            }
            finally
            {
                active.PeerAuthenticated -= Authenticated;
                if (dials.TryGetValue(peer, out var current) && current == dial) dials.TryRemove(peer, out _);
                dial.Stop.Dispose(); Notify();
            }
        }
    }
    private sealed class Dial(string host, int port, CancellationTokenSource stop)
    { public string Host { get; } = host; public int Port { get; } = port; public CancellationTokenSource Stop { get; } = stop; public Task Task { get; set; } = Task.CompletedTask; public void Cancel() { try { Stop.Cancel(); } catch (ObjectDisposedException) { } } }

    private async Task Maintain(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                var active = node;
                if (active is null) return;
                if(discovery is WindowsDnsSd { IsPublishing:false }) { await discovery.DisposeAsync(); discovery=null; }
                if(discovery is null)
                {
                    var retry=discoveryFactory(); retry.Found+=Found; retry.Removed+=Removed;
                    if(retry is WindowsDnsSd mdns) mdns.Failed+=message=>{discoveryWarning="局域网服务发布失败："+message; Notify();};
                    try { await retry.StartAsync(active.Identity.DeviceId,currentName,active.ListeningPort,active.PairingEnabled,ct); discovery=retry; discoveryWarning=null; }
                    catch(Exception error) when(error is not OperationCanceledException) { await retry.DisposeAsync(); discoveryWarning="自动发现/发布不可用（"+error.Message+"），将重试"; Notify(); }
                }
                if (discovery is not null) await discovery.SetPairingAsync(active.PairingEnabled, ct);
                AddEndpointHints(active);
                if(discovery is WindowsDnsSd && DateTimeOffset.UtcNow-firewallChecked>TimeSpan.FromSeconds(30)) { networkStatus=await Task.Run(SyncFirewallInspector.Read,ct);firewallChecked=DateTimeOffset.UtcNow; }
                if(discovery is WindowsDnsSd) await SaveNetworkDiagnostics();
                var visible = DiscoveredDevices;
                foreach (var device in visible) if (active.PairedDevices.Any(p => p.DeviceId == device.DeviceId)) StartDial(device.DeviceId, device.Host, device.Port);
                foreach (var saved in active.LastEndpoints)
                    if (visible.All(d => d.DeviceId != saved.Key)) StartDial(saved.Key, saved.Value.Host, saved.Value.Port);
                Notify();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { SetStatus("自动发现暂不可用（" + error.GetType().Name + "）"); }
    }

    private async Task SaveNetworkDiagnostics()
    {
        var directory=Path.Combine(store.DirectoryPath,"sync");
        if(!Directory.Exists(directory)) return;
        PublishView();
        var snapshot=new { atUtc=DateTimeOffset.UtcNow,running=Running,publication=PublicationStatus,browse=BrowseStatus,network=NetworkStatus,discovery=(discovery as WindowsDnsSd)?.Diagnostics };
        try
        {
            await Task.Run(()=>
            {
                string path=Path.Combine(directory,"network-status.json");
                File.WriteAllText(path+".tmp",System.Text.Json.JsonSerializer.Serialize(snapshot));
                File.Move(path+".tmp",path,true);
            });
        }
        catch(IOException) { } catch(UnauthorizedAccessException) { }
    }

    private async void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        try
        {
            await HandlePowerModeAsync(e.Mode);
        }
        catch (Exception error) { SetStatus("恢复同步失败（" + error.GetType().Name + "）"); }
    }

    internal async Task HandlePowerModeAsync(PowerModes mode)
    {
        if (mode == PowerModes.Suspend) await StopAsync();
        else if (mode == PowerModes.Resume && store.Settings.SyncEnabled) await ApplyAsync();
    }

    public void CancelForExit() { try { running?.Cancel(); } catch (ObjectDisposedException) { } node?.CancelConnections(); }

    public Task StopAsync() => RunOnWorker(StopSerializedAsync);
    private async Task StopSerializedAsync() { await changes.WaitAsync(); try { await StopCore(); } finally { changes.Release(); } }
    private async Task StopCore()
    {
        // Keep the power subscription while suspended so Resume can restart enabled sync.
        running?.Cancel(); node?.CancelConnections();
        string? shutdownWarning = null;
        if (discovery is not null)
        {
            try { await discovery.DisposeAsync(); }
            catch (Exception error) { shutdownWarning = error.GetType().Name; }
            finally { discovery = null; }
        }
        var active = node;
        if (active is not null) { offlinePeers = active.PairedDevices; await active.DisposeAsync(); node = null; }
        if (listening is not null) { try { await listening; } catch (Exception) { } listening = null; }
        if (maintenance is not null) { await maintenance; maintenance = null; }
        await Task.WhenAll(dials.Values.Select(d => d.Task)); dials.Clear();
        running?.Dispose(); running = null;
        lock (viewGate) discovered.Clear();
        if (!store.Settings.SyncEnabled && powerSubscribed) { SystemEvents.PowerModeChanged -= PowerChanged; powerSubscribed = false; }
        networkStatus="网络诊断：同步已关闭";
        await SaveNetworkDiagnostics();
        SetStatus(shutdownWarning is null ? "同步已关闭" : "同步连接已关闭，服务发现撤销报告错误（" + shutdownWarning + "）");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        Interlocked.Exchange(ref notificationsStopped,1);
        if (powerSubscribed) { SystemEvents.PowerModeChanged -= PowerChanged; powerSubscribed = false; }
    }
}
