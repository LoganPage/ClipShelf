using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;
internal static class SyncReceiptTests
{
    internal static async Task RunAsync(string root,List<Guid> keys,Action<bool,string> check)
    {
        var store=new HistoryStore(Path.Combine(root,"receipt-view"),deferredPersistence:true);
        store.Settings.SyncEnabled=true;store.Settings.SyncPort=0;store.Settings.MaxItems=300;
        store.Settings.HistoryEnabled=false;store.Settings.WatchScreenshots=false;store.Settings.LaunchAtLogin=false;
        for(int i=0;i<40;i++)store.Add(new(){Text="receipt fixture "+i,CreatedAt=DateTimeOffset.Now.AddMinutes(-i-1)});
        await store.FlushAsync();
        var view=new MainWindow(store,demo:true) { Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,SuppressApplicationShutdownForDiagnostics=true };
        view.Show();await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var list=(ListBox)view.FindName("HistoryList");
        await using var service=new SyncService(store,view.Dispatcher,()=>new SyncProductTests.FakeDiscovery());
        await service.ApplyAsync();keys.Add(service.DeviceId!.Value);
        await using var peer=new TransportNode(Path.Combine(root,"receipt-peer"),"Receipt peer");keys.Add(peer.Identity.DeviceId);
        service.Confirm=(_,_)=>Task.FromResult(true);peer.Confirm=(_,_)=>Task.FromResult(true);
        await service.OpenPairingAsync();await peer.PairAsync("127.0.0.1",service.ListeningPort);await service.ClosePairingAsync();
        using var stop=new CancellationTokenSource();
        Task connection=peer.ConnectOnceAsync("127.0.0.1",service.ListeningPort,stop.Token);
        async Task Until(Func<bool> test)
        { using var limit=new CancellationTokenSource(8000);while(!test())await Task.Delay(20,limit.Token); }
        int receipts=0;bool durableBeforeAck=false;
        service.HistoryImporting+=view.PrepareReceivedText;
        service.HistoryImported+=()=>
        {
            var disk=new HistoryStore(store.DirectoryPath);
            durableBeforeAck=disk.Items.Any(i=>i.Text=="new received row") && peer.AcknowledgedThrough(service.DeviceId!.Value)==0 && service.Node!.ReceivedThrough(peer.Identity.DeviceId)==0;
            receipts++;view.RefreshReceivedText();
        };
        try
        {
            await Until(()=>service.IsConnected(peer.Identity.DeviceId));
            peer.SendText("new received row");await Until(()=>peer.AcknowledgedThrough(service.DeviceId!.Value)==1);
            await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var scroller=Find<ScrollViewer>(list)!;
            check(durableBeforeAck,"Incoming history is readable from disk before transport watermark and sender ACK");
            check(receipts==1 && list.Items.Cast<ClipItem>().Any(i=>i.Text=="new received row"),"Received text refreshes live history without reopening window");
            check(scroller.VerticalOffset<1 && ((ClipItem)list.Items[0]).Text=="new received row","Newest view remains at top and immediately shows incoming row");
            scroller.ScrollToVerticalOffset(200);await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            double previous=scroller.VerticalOffset;
            peer.SendText("received while browsing older rows");await Until(()=>peer.AcknowledgedThrough(service.DeviceId!.Value)==2);
            await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            check(previous>0 && scroller.VerticalOffset>=previous,"Receiving does not force a deliberately scrolled view to top");
            string retained=store.HistoryPath+".held";File.Move(store.HistoryPath,retained);Directory.CreateDirectory(store.HistoryPath);
            peer.SendText("retry after disk failure");await Until(()=>store.LastError is not null);
            await Until(()=>!service.IsConnected(peer.Identity.DeviceId));
            try{await connection;}catch(Exception){}
            check(peer.AcknowledgedThrough(service.DeviceId!.Value)==2 && service.Node!.ReceivedThrough(peer.Identity.DeviceId)==2,"Failed disk write sends no new ACK and advances no receive watermark");
            Directory.Delete(store.HistoryPath);File.Move(retained,store.HistoryPath);
            connection=peer.ConnectOnceAsync("127.0.0.1",service.ListeningPort,stop.Token);
            await Until(()=>peer.AcknowledgedThrough(service.DeviceId!.Value)==3);
            check(new HistoryStore(store.DirectoryPath).Items.Count(i=>i.Text=="retry after disk failure")==1,"Replay retries in-memory-only history save before ACK without duplicating record");
            var duplicate=peer.SendText("new received row");await Until(()=>peer.AcknowledgedThrough(service.DeviceId!.Value)==4);
            await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            check(store.Items.Count(i=>i.Text=="new received row")==1 && list.Items.Cast<ClipItem>().Single(i=>i.Text=="new received row").SyncEventId==duplicate.EventId,"Text dedup replacement immediately refreshes live row event metadata");
        }
        finally
        {
            stop.Cancel();try{await connection;}catch(Exception){}
            await service.StopAsync();view.Quit();await Until(()=>!view.IsVisible);
        }
    }
    private static T? Find<T>(DependencyObject parent) where T:DependencyObject
    { for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);i++){var child=System.Windows.Media.VisualTreeHelper.GetChild(parent,i);if(child is T found)return found;if(Find<T>(child) is T nested)return nested;}return null; }
}
