using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ClipShelf.SyncTransport;
using SyncProtocolContract;

internal static class Draft3Tests
{
    public static async Task Run(string root, List<Guid> keyIds, Action<bool,string> check)
    {
        void Reject(Action action, string name)
        {
            bool rejected=false; try { action(); } catch(Exception e) when(e is ProtocolException or AuthenticationFailure) { rejected=true; }
            check(rejected,name);
        }
        TransportNode Node(string name, TransportTiming? timing=null)
        {
            var node=new TransportNode(Path.Combine(root,name),name,timing??TransportTiming.Default);
            keyIds.Add(node.Identity.DeviceId); return node;
        }
        using(var state=new StateStore(Path.Combine(root,"draft3-peers")))
        {
            var peers=new List<PairedDevice>();
            for(int i=0;i<64;i++)
            {
                var peer=new PairedDevice(Guid.NewGuid(),"peer "+i,PairingMath.Hex(System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(i))),DateTimeOffset.UtcNow);
                peers.Add(peer);state.Pair(peer);
            }
            check(state.Peers.Count==64,"draft-3 permits 64 paired devices");
            Reject(()=>state.Pair(new(Guid.NewGuid(),"65th",new string('f',64),DateTimeOffset.UtcNow)),"draft-3 refuses 65th peer without changing trust");
            state.Pair(peers[0] with { Fingerprint=new string('e',64) });
            check(state.Peers.Count==64 && state.Peers.Single(p=>p.DeviceId==peers[0].DeviceId).Fingerprint==new string('e',64),"re-pair replaces a pin even at capacity");
        }
        string gapDir=Path.Combine(root,"draft3-metadata");Directory.CreateDirectory(gapDir);
        var seed=new StoredState(); Guid origin=Guid.NewGuid();
        var records=new List<SequenceRecord>();
        for(ulong seq=2;seq<=4097;seq++) records.Add(new(origin,seq,Guid.NewGuid(),ContentHash.Compute("gap")));
        seed.SeenEvents=records.ToList();seed.InboundWatermarks[origin]=0;
        File.WriteAllBytes(Path.Combine(gapDir,"sync-state.json"),JsonSerializer.SerializeToUtf8Bytes(seed));
        using(var state=new StateStore(gapDir))
        {
            var now=DateTimeOffset.UtcNow;
            var extra=new TextEventMessage(Guid.NewGuid(),now,Guid.NewGuid(),origin,4098,now,ContentHash.Compute("extra"),"extra");
            Reject(()=>state.ShouldImport(extra),"4096 unresolved gap records refuse import before application callback");
            Reject(()=>state.Receive(extra),"4096 unresolved gap records cannot be evicted or ACKed");
            check(state.Inbound(origin)==0,"capacity failure leaves durable continuous watermark unchanged");
            var one=extra with { EventId=Guid.NewGuid(),Sequence=1 };
            state.Receive(one);
            check(state.Inbound(origin)==4097,"filling a gap releases capacity without discarding pending records");
            var evicted=extra with { EventId=records[0].EventId,Sequence=2,ContentHash=ContentHash.Compute("gap"),Text="gap" };
            check(!state.ShouldImport(evicted) && !state.Receive(evicted) && state.Inbound(origin)==4097,"evicted replay is ignored and current ACK watermark retained");
            var retained=records[1];
            Reject(()=>state.Receive(evicted with { EventId=retained.EventId,Sequence=retained.Sequence,Text="changed",ContentHash=ContentHash.Compute("changed") }),"retained event identity still detects conflicting content");
            Reject(()=>state.Receive(evicted with { EventId=Guid.NewGuid(),Sequence=retained.Sequence }),"retained sequence still detects conflicting event identity");
        }
        using(var state=new StateStore(Path.Combine(root,"draft3-remove")))
        {
            Guid a=Guid.NewGuid(),b=Guid.NewGuid();
            state.Pair(new(a,"A",new string('a',64),DateTimeOffset.UtcNow));
            state.Queue("only A needs this");
            state.Pair(new(b,"B",new string('b',64),DateTimeOffset.UtcNow));
            state.Queue("A and B both need this");
            state.RemovePeer(a);
            check(state.Pending(0).Length==1 && ((TextEventMessage)ProtocolCodec.Decode(state.Pending(0)[0])).Sequence==2,"removal drops only exclusively retained events and preserves another peer's pending event");
            state.RemovePeer(b);check(state.Pending(0).Length==0,"removal of last peer drains exclusive outbox");
        }
        string catalogDir=Path.Combine(root,"draft3-off-catalog"); Guid catalogPeer=Guid.NewGuid(),catalogIdentity;
        using(var state=new StateStore(catalogDir))
        {
            catalogIdentity=state.DeviceId;
            state.Pair(new(catalogPeer,"offline catalog peer",new string('c',64),DateTimeOffset.UtcNow));
            state.Queue("only this offline peer needs it");
        }
        check(TransportCatalog.ReadPeers(catalogDir).Single().DeviceId==catalogPeer &&
            !System.Security.Cryptography.CngKey.Exists("ClipShelf.SyncTransport.v1."+catalogIdentity.ToString("D")),"disabled settings catalog reads paired devices without opening an identity key");
        TransportCatalog.RemovePeer(catalogDir,catalogPeer);
        using(var state=new StateStore(catalogDir)) check(state.Peers.Count==0 && state.Pending(0).Length==0,"disabled settings can remove trust and its exclusive pending events");

        string closedStateDir=Path.Combine(root,"draft3-closed-state");
        using(var closedState=new StateStore(closedStateDir))
        {
            closedState.Queue("committed before shutdown");closedState.Dispose();
            byte[] before=File.ReadAllBytes(Path.Combine(closedStateDir,"sync-state.json"));
            bool rejected=false;try { closedState.Queue("must not touch released state"); } catch(ObjectDisposedException) { rejected=true; }
            check(rejected && before.SequenceEqual(File.ReadAllBytes(Path.Combine(closedStateDir,"sync-state.json"))),"shutdown prevents late clipboard work from writing after the state lease is released");
        }
        await using(var closedNode=Node("draft3-closed-node"))
        {
            await closedNode.DisposeAsync();bool rejected=false;
            try { closedNode.SendText("late callback"); } catch(ObjectDisposedException) { rejected=true; }
            check(rejected,"disposed transport rejects late sends before accessing its state");
        }

        check(TransportTiming.Default.PairExchange==TimeSpan.FromSeconds(60) && TransportTiming.Default.PairConfirmation==TimeSpan.FromSeconds(60) && TransportTiming.Default.HandshakeHello==TimeSpan.FromSeconds(15),"draft-3 default timeout budgets are 60/60/15 seconds");

        var scaled=new TransportTiming(TimeSpan.FromSeconds(2),TimeSpan.FromMilliseconds(500),TimeSpan.FromSeconds(2));
        await using(var a=Node("draft3-time-A"))
        await using(var b=Node("draft3-time-B",scaled))
        {
            a.Confirm=(_,_)=>Task.FromResult(true);
            b.Confirm=async (_,ct)=>{await Task.Delay(750,ct);return true;};
            b.OpenPairingWindow();Task listen=b.ListenAsync(0);
            await a.PairAsync("127.0.0.1",b.ListeningPort);
            check(a.PairedDevices.Count==1 && b.PairedDevices.Count==1,"pair confirmation gets independent budget after exchange deadline ends");

            // Authenticate but never send commit: exchange deadline must emit abort.
            var (client,stream)=await Raw(a,b.ListeningPort,"clipshelf-pair/1");
            using(client) using(stream)
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var abort=JsonDocument.Parse(await Wire.ReadAsync(stream,4096,timeout.Token));
                check(abort.RootElement.GetProperty("type").GetString()=="pair-abort","pair exchange timeout sends pair-abort");
            }
            await b.DisposeAsync();await listen;
        }
        await using(var a=Node("draft3-confirm-A"))
        await using(var b=Node("draft3-confirm-B",scaled with {PairConfirmation=TimeSpan.FromMilliseconds(300)}))
        {
            a.Confirm=(_,_)=>Task.FromResult(true);
            b.Confirm=async (_,ct)=>{await Task.Delay(Timeout.Infinite,ct);return false;};
            b.OpenPairingWindow();Task listen=b.ListenAsync(0);
            bool rejected=false;
            try { await a.PairAsync("127.0.0.1",b.ListeningPort); } catch(Exception e) when(e is IOException or OperationCanceledException) { rejected=true; }
            check(rejected && a.PairedDevices.Count==0 && b.PairedDevices.Count==0,"pair confirmation timeout aborts without persisting trust");
            await b.DisposeAsync();await listen;
        }
        await using(var client=Node("draft3-expected-client"))
        await using(var intended=Node("draft3-expected-intended"))
        await using(var other=Node("draft3-expected-other"))
        {
            client.Store.Pair(new(intended.Identity.DeviceId,intended.DeviceName,intended.Identity.Fingerprint,DateTimeOffset.UtcNow));
            client.Store.Pair(new(other.Identity.DeviceId,other.DeviceName,other.Identity.Fingerprint,DateTimeOffset.UtcNow));
            other.Store.Pair(new(client.Identity.DeviceId,client.DeviceName,client.Identity.Fingerprint,DateTimeOffset.UtcNow));
            Task listening=other.ListenAsync(0);
            bool rejected=false;
            try { await client.ConnectPeerAsync(intended.Identity.DeviceId,"127.0.0.1",other.ListeningPort).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch(AuthenticationFailure) { rejected=true; }
            check(rejected && client.PairedDevices.Count==2,"discovered TXT id cannot redirect a connection to a different already-paired TLS identity");
            await other.DisposeAsync();await listening;
        }
        await using(var a=Node("draft3-hello-A"))
        await using(var b=Node("draft3-hello-B",scaled with {HandshakeHello=TimeSpan.FromMilliseconds(650)}))
        {
            a.Store.Pair(new(b.Identity.DeviceId,b.DeviceName,b.Identity.Fingerprint,DateTimeOffset.UtcNow));
            b.Store.Pair(new(a.Identity.DeviceId,a.DeviceName,a.Identity.Fingerprint,DateTimeOffset.UtcNow));
            Task listen=b.ListenAsync(0);
            using var client=new TcpClient();await client.ConnectAsync("127.0.0.1",b.ListeningPort);
            await Task.Delay(400); // consumes part of the same TCP-established budget
            using var stream=new SslStream(client.GetStream(),false,(_,cert,_,_)=>cert is not null);
            await stream.AuthenticateAsClientAsync(Options(a,"clipshelf-sync/1"));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            _=await Wire.ReadAsync(stream,ProtocolConstants.MaxFrameBytes,timeout.Token); // server Hello
            await Task.Delay(350);
            bool closed=false;
            try { _=await Wire.ReadAsync(stream,4096,timeout.Token); } catch(IOException) { closed=true; }
            check(closed,"TLS plus peer Hello share a single connection-established timeout budget");
            await b.DisposeAsync();await listen;
        }
    }
    private static SslClientAuthenticationOptions Options(TransportNode node,string alpn)=>new()
    {
        TargetHost="clipshelf",ClientCertificates=new X509CertificateCollection {node.Identity.Certificate},
        EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,ApplicationProtocols=[new(alpn)]
    };
    private static async Task<(TcpClient,SslStream)> Raw(TransportNode node,int port,string alpn)
    {
        var client=new TcpClient();await client.ConnectAsync("127.0.0.1",port);
        var stream=new SslStream(client.GetStream(),false,(_,cert,_,_)=>cert is not null);
        await stream.AuthenticateAsClientAsync(Options(node,alpn));return(client,stream);
    }
}
