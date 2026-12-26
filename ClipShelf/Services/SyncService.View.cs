using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;

public sealed partial class SyncService
{
    // UI bindings read one immutable snapshot. They never enter network/store locks.
    private sealed record View(string Status,string Publication,string Browse,string Network,
        bool Running,long PairingUntil,Guid? DeviceId,int Port,
        IReadOnlyList<PairedDevice> Peers,IReadOnlyList<DiscoveredDevice> Discovered,Guid[] Connected,string[] LocalAddresses);
    private View view=new("同步已关闭","发布：未运行","浏览：未运行","网络诊断：同步已关闭",false,0,null,0,Array.Empty<PairedDevice>(),Array.Empty<DiscoveredDevice>(),Array.Empty<Guid>(),Array.Empty<string>());
    private readonly object snapshotGate=new();
    private int viewDirty,viewWorkerQueued,notificationsStopped;
    private View Snapshot=>Volatile.Read(ref view);
    public string Status=>Snapshot.Status;
    public string PublicationStatus=>Snapshot.Publication;
    public string BrowseStatus=>Snapshot.Browse;
    public string NetworkStatus=>Snapshot.Network;
    public bool Running=>Snapshot.Running;
    public bool PairingEnabled=>Snapshot.PairingUntil>Environment.TickCount64;
    public TimeSpan PairingRemaining=>TimeSpan.FromMilliseconds(Math.Max(0,Snapshot.PairingUntil-Environment.TickCount64));
    public Guid? DeviceId=>Snapshot.DeviceId;
    public int ListeningPort=>Snapshot.Port;
    public IReadOnlyList<PairedDevice> PairedDevices=>Snapshot.Peers;
    public IReadOnlyList<DiscoveredDevice> DiscoveredDevices=>Snapshot.Discovered;
    public bool IsConnected(Guid id)=>Snapshot.Connected.Contains(id);
    public IReadOnlyList<string> LocalAddresses=>Snapshot.LocalAddresses;

    private Task RunOnWorker(Func<Task> operation)=>Task.Run(async()=>
    {
        try { await operation().ConfigureAwait(false); }
        finally { PublishView();Notify(); }
    });
    private void PublishView()
    {
        lock(snapshotGate)
        {
            var active=node;
            IReadOnlyList<PairedDevice> peers=offlinePeers;
            int port=0;long pairingUntil=0;
            try
            {
                peers=active?.PairedDevices ?? offlinePeers;
                port=active?.ListeningPort ?? 0;
                if(active?.PairingEnabled==true) pairingUntil=Environment.TickCount64+(long)active.PairingRemaining.TotalMilliseconds;
            }
            catch(Exception error) when(error is ObjectDisposedException or InvalidOperationException or SocketException)
            { active=null;port=0; }
            var connected=active is null ? Array.Empty<Guid>() : peers.Where(p=>active.IsConnected(p.DeviceId)).Select(p=>p.DeviceId).ToArray();
            DiscoveredDevice[] visible;string text;
            lock(viewGate)
            {
                visible=discovered.Values.Where(d=>d.SeenAtUtc>DateTimeOffset.UtcNow.AddMinutes(-2)).ToArray();
                text=status+(discoveryWarning is null ? "" : " · "+discoveryWarning);
            }
            var discoveryState=(discovery as IDiscoveryStatusSource)?.Diagnostics;
            string publication=discoveryState is null ? discovery is null ? "发布：未运行" : "发布：已启动" :
                $"发布：{(discoveryState.Publishing?"运行中":"未就绪")}，公告已发送 {discoveryState.Announcements} 次，收到外部查询 {discoveryState.ExternalQueries} 次"+(discoveryState.ExternalQueries==0?"（对端可见性未确认）":"");
            string browse=discoveryState is null ? discovery is null ? "浏览：未运行" : "浏览：已启动" :
                $"浏览：已发查询 {discoveryState.Queries} 次，收到外部应答 {discoveryState.ExternalAnswers} 次，识别设备 {visible.Length} 台"+(discoveryState.UnicastPeers>0?$"，单播兜底 {discoveryState.UnicastPeers} 台":"")+(discoveryState.ReceiveError is string receiveError?" · "+receiveError:discoveryState.ExternalAnswers==0?"（尚无外部应答，可能无设备或组播被阻断）":"");
            string[] local=(discovery as WindowsDnsSd)?.LocalIPv4Addresses.Select(a=>a.ToString()).ToArray() ?? Array.Empty<string>();
            Volatile.Write(ref view,new(text,publication,browse,networkStatus,active is not null && port>0,pairingUntil,active?.Identity.DeviceId,port,peers,visible,connected,local));
        }
    }
    private void Notify()
    {
        if(Volatile.Read(ref notificationsStopped)!=0 || dispatcher.HasShutdownStarted)return;
        Interlocked.Exchange(ref viewDirty,1);
        if(Interlocked.CompareExchange(ref viewWorkerQueued,1,0)!=0)return;
        _=Task.Run(async()=>
        {
            try
            {
                while(Interlocked.Exchange(ref viewDirty,0)!=0 && Volatile.Read(ref notificationsStopped)==0)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    PublishView();
                    if(dispatcher.HasShutdownStarted)break;
                    await dispatcher.InvokeAsync(()=>Changed?.Invoke(),DispatcherPriority.Background).Task.ConfigureAwait(false);
                }
            }
            catch(TaskCanceledException) { }
            catch(InvalidOperationException) when(dispatcher.HasShutdownStarted) { }
            catch(Exception error) { Trace.TraceError("Sync view refresh failed: {0}",error.GetType().Name); }
            finally
            {
                Interlocked.Exchange(ref viewWorkerQueued,0);
                if(Volatile.Read(ref viewDirty)!=0 && Volatile.Read(ref notificationsStopped)==0)Notify();
            }
        });
    }
}
