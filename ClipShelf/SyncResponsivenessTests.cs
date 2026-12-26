using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;
internal static class SyncResponsivenessTests
{
    internal sealed class SlowDiscovery : IServiceDiscovery, IDiscoveryStatusSource
    {
        internal readonly ManualResetEventSlim Entered=new();
        internal int StartThread,StopThread;
        internal readonly ManualResetEventSlim StopEntered=new(),ReadEntered=new(),ReleaseRead=new();
        internal volatile bool BlockDiagnostics;
        public DiscoveryStatus Diagnostics
        {
            get { if(BlockDiagnostics) { ReadEntered.Set();ReleaseRead.Wait(3000); } return new(true,1,1,0,0,0,null); }
        }
        public event Action<DiscoveredDevice>? Found;
        public event Action<string>? Removed;
        public Task StartAsync(Guid id,string name,int port,bool pairing,CancellationToken ct)
        { StartThread=Environment.CurrentManagedThreadId;Entered.Set();Thread.Sleep(600);return Task.CompletedTask; }
        public Task SetPairingAsync(bool pairing,CancellationToken ct)=>Task.CompletedTask;
        public ValueTask DisposeAsync() { StopThread=Environment.CurrentManagedThreadId;StopEntered.Set();Thread.Sleep(400);return ValueTask.CompletedTask; }
        internal void Flood(int count) { for(int i=0;i<count;i++)Found?.Invoke(new("fixture",Guid.Parse("11111111-1111-4111-8111-111111111111"),"Fixture","127.0.0.1",53200,false,DateTimeOffset.UtcNow)); }
        internal void Remove()=>Removed?.Invoke("fixture");
    }
    internal static async Task RunAsync(string root,List<Guid> keys,Action<bool,string> check)
    {
        var store=new HistoryStore(Path.Combine(root,"ui-startup"),deferredPersistence:true);
        store.Settings.SyncEnabled=true;store.Settings.SyncPort=0;
        var dispatcher=Application.Current.Dispatcher;int uiThread=Environment.CurrentManagedThreadId;
        var fake=new SlowDiscovery();
        await using var service=new SyncService(store,dispatcher,()=>fake);
        double startupInputMs=0;
        var pulse=Task.Run(async()=>
        {
            if(!fake.Entered.Wait(5000)) throw new TimeoutException("Discovery did not start");
            var watch=Stopwatch.StartNew();
            await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input).Task;
            startupInputMs=watch.Elapsed.TotalMilliseconds;
        });
        await service.ApplyAsync();keys.Add(service.DeviceId!.Value);await pulse;
        check(fake.StartThread!=uiThread,"Slow synchronous discovery startup runs outside UI thread");
        check(startupInputMs<150,"Settings input dispatch stays responsive during 600ms discovery startup");
        await using var peer=new TransportNode(Path.Combine(root,"ui-peer"),"Responsive peer");keys.Add(peer.Identity.DeviceId);
        service.Confirm=(_,_)=>Task.FromResult(true);peer.Confirm=(_,_)=>Task.FromResult(true);
        await service.OpenPairingAsync();await peer.PairAsync("127.0.0.1",service.ListeningPort);await service.ClosePairingAsync();
        using var until=new CancellationTokenSource(8000);
        while(service.PairedDevices.Count==0)await Task.Delay(20,until.Token);
        var owner=new MainWindow(store,demo:true) {Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,SuppressApplicationShutdownForDiagnostics=true};
        owner.InitializeSyncService(service);owner.Show();owner.OpenSettings();
        await dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);await Task.Delay(300);
        var scroller=Find<SmoothScrollViewer>(owner).Single(v=>v.Name=="SettingsScroller");
        var panel=Find<StackPanel>(owner).Single(v=>v.Name=="SyncPairedDevices");
        while(panel.Children.Count==0)await Task.Delay(20,until.Token);
        var originalRow=panel.Children[0];
        int callbacks=0;service.Changed+=()=>callbacks++;
        int beforeCallbacks=callbacks;bool clicked=false,scrolled=false;double uiReadMs=0,stopInputMs=0;
        try
        {
            fake.BlockDiagnostics=true;
            await Task.Run(()=>fake.Flood(1000));
            var probe=Task.Run(async()=>
            {
                if(!fake.ReadEntered.Wait(4000))throw new TimeoutException("Background diagnostics read did not start");
                var watch=Stopwatch.StartNew();
                var input=dispatcher.InvokeAsync(()=>
                {
                    for(int i=0;i<200;i++){_ =service.PublicationStatus;_=service.BrowseStatus;_=service.PairedDevices;_=service.IsConnected(peer.Identity.DeviceId);}
                    var toggle=Find<CheckBox>(owner).Single(c=>c.Name=="SyncWriteReceivedToClipboardToggle");
                    toggle.IsChecked=true;clicked=store.Settings.SyncWriteReceivedToClipboard;
                    double offset=scroller.VerticalOffset;scroller.HandleWheelDelta(-120,directInput:true);scroller.UpdateLayout();scrolled=scroller.VerticalOffset>offset;
                },DispatcherPriority.Input);
                bool completed=await Task.WhenAny(input.Task,Task.Delay(250))==input.Task;
                uiReadMs=watch.Elapsed.TotalMilliseconds;
                fake.ReleaseRead.Set();fake.BlockDiagnostics=false;await input.Task;
                return completed;
            });
            bool free=await probe;
            await Task.Delay(300);
            check(free && uiReadMs<250,"Settings controls and cached status never wait for slow background diagnostic lock");
            check(clicked && scrolled,"Real settings toggle and wheel-scroll remain usable while diagnostics block");
            check(callbacks-beforeCallbacks<12,"One thousand discovery reports coalesce into bounded UI notifications");
            check(ReferenceEquals(originalRow,panel.Children[0]),"Unchanged paired-device rows are retained across status refreshes");
            var stopPulse=Task.Run(async()=>
            {
                if(!fake.StopEntered.Wait(4000))throw new TimeoutException("Discovery stop did not start");
                var watch=Stopwatch.StartNew();await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input).Task;stopInputMs=watch.Elapsed.TotalMilliseconds;
            });
            await service.StopAsync();await stopPulse;
            check(fake.StopThread!=uiThread && stopInputMs<150,"Slow discovery shutdown leaves input dispatcher responsive");
            fake.Entered.Reset();store.Settings.SyncEnabled=true;
            var restart=service.ApplyAsync();
            while(!fake.Entered.IsSet)await Task.Delay(10,until.Token);
            store.Settings.SyncEnabled=false;var disable=service.ApplyAsync();
            await Task.WhenAll(restart,disable);
            check(!service.Running && !service.PairingEnabled,"Disabling during a slow restart wins without leaving a listener running");
        }
        finally
        {
            fake.BlockDiagnostics=false;fake.ReleaseRead.Set();
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(root)!,"sync-ui-latency.json"),JsonSerializer.Serialize(new {startupInputMs,uiReadMs,stopInputMs,notifications=callbacks-beforeCallbacks,clicked,scrolled,startThread=fake.StartThread,stopThread=fake.StopThread,uiThread}));
            owner.Quit();while(owner.IsVisible)await Task.Delay(20,until.Token);
        }
    }
    private static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T hit)yield return hit;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
