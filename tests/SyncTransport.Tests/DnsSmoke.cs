using ClipShelf.SyncTransport;
using Makaretu.Dns;
using System.Net;

// No OS registration, multicast socket, LAN packet or real pairing advertisement.
internal static class DnsSmoke
{
    internal sealed class FakeWire : IMdnsTransport
    {
        public List<Message> Sent = new();
        public List<(string Name,IPEndPoint? To)> Queries = new();
        public List<(Message Message,IPEndPoint To)> Unicast = new();
        public Action<MdnsMessageEventArgs>? Answer, OnQuery;
        public bool Disposed, FailSend;
        public IEnumerable<IPAddress> Addresses => [IPAddress.Loopback];
        public void Start(Action<MdnsMessageEventArgs> answer, Action<MdnsMessageEventArgs> query) { Answer=answer; OnQuery=query; }
        public void Query(string name,IPEndPoint? destination=null) { lock(Queries) Queries.Add((name,destination)); }
        public void SendUnicast(Message message,IPEndPoint destination) { lock(Unicast) Unicast.Add((message,destination)); }
        public bool IsOnLink(IPAddress address)=>address.ToString().StartsWith("192.0.2.");
        public void Send(Message message, MdnsMessageEventArgs? query=null) { if(FailSend) throw new IOException("injected send failure"); lock(Sent) Sent.Add(message); }
        public void Dispose() { Disposed=true; }
        public void Inject(Message message,IPEndPoint? from=null)=>Answer!(new MdnsMessageEventArgs { Message=message, RemoteEndPoint=from ?? new IPEndPoint(IPAddress.Loopback,5353) });
        public void Ask(string name,IPEndPoint from) { var question=new Message(); question.Questions.Add(new Question { Name=name,Type=DnsType.PTR }); OnQuery!(new MdnsMessageEventArgs { Message=question,RemoteEndPoint=from }); }
        public Message[] S() { lock(Sent) return Sent.ToArray(); }
        public (string Name,IPEndPoint? To)[] Q() { lock(Queries) return Queries.ToArray(); }
        public (Message Message,IPEndPoint To)[] U() { lock(Unicast) return Unicast.ToArray(); }
    }
    // A peer whose multicast reception is broken (the user's Mac) is still found and still finds us via unicast.
    public static async Task UnicastFallback(Action<bool,string> check)
    {
        var wire=new FakeWire();
        var a=new WindowsDnsSd(()=>wire) { PairingBrowseInterval=TimeSpan.FromMilliseconds(150),AnnouncementRepeats=[TimeSpan.FromMilliseconds(100),TimeSpan.FromMilliseconds(100)] };
        var mac=new IPEndPoint(IPAddress.Parse("192.0.2.20"),5353);
        try
        {
            await a.StartAsync(Guid.NewGuid(),"Unicast fixture",53129,false,default);
            await Task.Delay(400);
            check(wire.S().Count(m=>m.Answers.All(r=>r.TTL>TimeSpan.Zero))>=3,"startup announcement is repeated per RFC 6762 instead of sent once");
            wire.Ask(WindowsDnsSd.ServiceType,mac);
            check(a.Diagnostics.UnicastPeers==1,"an on-link mDNS querier for the ClipShelf type becomes a unicast discovery peer");
            check(wire.Q().Any(q=>q.Name==WindowsDnsSd.ServiceType && Equals(q.To,mac)),"new unicast peer is browsed directly on port 5353");
            check(wire.U().Any(u=>Equals(u.To,mac) && u.Message.Answers.OfType<SRVRecord>().Single().Port==53129),"query from a unicast peer is also answered directly to its port 5353");
            wire.Ask(WindowsDnsSd.ServiceType,new IPEndPoint(IPAddress.Parse("192.0.2.30"),40000));
            wire.Ask(WindowsDnsSd.ServiceType,new IPEndPoint(IPAddress.Parse("198.51.100.7"),5353));
            check(a.Diagnostics.UnicastPeers==1,"legacy one-shot queriers and off-link sources are not learned as peers");
            int unicastBefore=wire.U().Length,queriesBefore=wire.Q().Length;
            await a.SetPairingAsync(true,default);
            check(wire.U().Skip(unicastBefore).Any(u=>Equals(u.To,mac) && u.Message.Answers.OfType<TXTRecord>().Single().Strings.Contains("pair=1")),"opening pairing sends pair=1 directly to unicast peers");
            check(wire.Q().Skip(queriesBefore).Any(q=>q.To is null) && wire.Q().Skip(queriesBefore).Any(q=>Equals(q.To,mac)),"opening pairing searches immediately by multicast and unicast");
            await Task.Delay(700);
            check(wire.S().Count(m=>m.Answers.OfType<TXTRecord>().Any(t=>t.Strings.Contains("pair=1")))>=3,"pairing change is announced repeatedly");
            check(wire.Q().Skip(queriesBefore).Count(q=>q.To is null)>=4,"browse runs on the short pairing interval while pairing is open");
            string instance="MacBook Air."+WindowsDnsSd.ServiceType;
            var txtOnly=new Message { QR=true }; var txt=new TXTRecord { Name=instance,TTL=TimeSpan.FromSeconds(4500) }; txt.Strings.Add("v=1"); txt.Strings.Add("id="+Guid.NewGuid()); txt.Strings.Add("pair=1"); txtOnly.Answers.Add(txt);
            wire.Inject(txtOnly,mac);
            check(wire.Q().Any(q=>new DomainName(q.Name).Equals(new DomainName(instance)) && Equals(q.To,mac)),"partial answer from a unicast peer is followed up directly at that peer");
            DiscoveredDevice? found=null; a.Found+=d=>found=d;
            var rest=new Message { QR=true }; rest.Answers.Add(new SRVRecord { Name=instance,Target="MacBook-Air.local",Port=53127,TTL=TimeSpan.FromSeconds(120) });
            rest.Answers.Add(new ARecord { Name="MacBook-Air.local",Address=IPAddress.Parse("192.0.2.20"),TTL=TimeSpan.FromSeconds(120) });
            wire.Inject(rest,mac);
            check(found is { Pairing:true,Host:"192.0.2.20",Port:53127 },"unicast follow-up answer completes the pairing device");
        }
        finally { await a.DisposeAsync(); }
        check(wire.U().Any(u=>Equals(u.To,mac) && u.Message.Answers.All(r=>r.TTL==TimeSpan.Zero)),"shutdown sends goodbye directly to unicast peers");
    }
    public static async Task Run(Action<bool,string> check,bool collision=false)
    {
        var wire=new FakeWire();
        var a=new WindowsDnsSd(()=>wire);
        Guid id=Guid.NewGuid(),peer=Guid.NewGuid();
        try
        {
            await a.StartAsync(id,"Isolated DNS fixture",53129,false,default);
            var first=wire.Sent.Last();
            check(!first.Answers.OfType<TXTRecord>().Single().Strings.Contains("pair=1"),"ordinary announcement contains no pairing flag");
            check(first.Answers.OfType<TXTRecord>().Single().Strings.Contains("id="+id),"announcement includes v1 identity");
            check(first.Answers.All(r=>r.TTL==TimeSpan.FromSeconds(30)),"all crash-stale records have bounded 30 second TTL");
            check(first.Answers.OfType<SRVRecord>().Single().Port==53129,"SRV advertises actual listener port");
            await a.SetPairingAsync(true,default);
            check(wire.Sent.Last().Answers.OfType<TXTRecord>().Single().Strings.Contains("pair=1"),"pairing flag exists only on injected isolated wire");
            await a.SetPairingAsync(false,default);
            check(!wire.Sent.Last().Answers.OfType<TXTRecord>().Single().Strings.Contains("pair=1"),"closing pairing replaces TXT without flag");
            DiscoveredDevice? found=null;string? removed=null;
            a.Found+=d=>found=d; a.Removed+=n=>removed=n;
            var response=new Message { QR=true };
            string fqdn=(collision?"Isolated DNS fixture":"Other isolated fixture")+"."+WindowsDnsSd.ServiceType;
            response.Answers.Add(new PTRRecord { Name=WindowsDnsSd.ServiceType,DomainName=fqdn,TTL=TimeSpan.FromSeconds(30) });
            response.Answers.Add(new SRVRecord { Name=fqdn,Target="peer.local",Port=53130,TTL=TimeSpan.FromSeconds(30) });
            var txt=new TXTRecord { Name=fqdn,TTL=TimeSpan.FromSeconds(30) };txt.Strings.Add("v=1");txt.Strings.Add("id="+peer);response.Answers.Add(txt);
            wire.Inject(response);
            check(found?.DeviceId==peer && found.Port==53130 && !found.Pairing,"wire PTR/SRV/TXT resolves remote endpoint");
            if(collision) check(a.RegisteredInstanceName!.Contains(id.ToString("N")[..8]),"conflicting service label receives UUID suffix");
            string split="Split response."+WindowsDnsSd.ServiceType;
            Guid splitId=Guid.NewGuid();
            var txtPart=new Message { QR=true };var splitTxt=new TXTRecord {Name=split,TTL=TimeSpan.FromSeconds(30)};splitTxt.Strings.Add("v=1");splitTxt.Strings.Add("id="+splitId);txtPart.Answers.Add(splitTxt);
            wire.Inject(txtPart); check(found?.DeviceId!=splitId,"TXT before SRV does not fabricate an endpoint");
            var srvPart=new Message { QR=true };srvPart.Answers.Add(new SRVRecord {Name=split,Target="split.local",Port=53222,TTL=TimeSpan.FromSeconds(30)});wire.Inject(srvPart);
            check(found?.DeviceId==splitId && found.Port==53222,"Later SRV combines previously received TXT into discovered device");
            var addressPart=new Message {QR=true};addressPart.Answers.Add(new ARecord {Name="split.local",Address=IPAddress.Parse("127.0.0.55"),TTL=TimeSpan.FromSeconds(30)});wire.Inject(addressPart);
            check(found?.Host=="127.0.0.55","Separately arriving address corrects endpoint using cached TXT and SRV");
            check(a.Diagnostics.ExternalAnswers==0,"Local loopback browse is never counted as external network evidence");
            var question=new Message();question.Questions.Add(new Question {Name=WindowsDnsSd.ServiceType,Type=DnsType.PTR});
            wire.OnQuery!(new MdnsMessageEventArgs {Message=question,RemoteEndPoint=new IPEndPoint(IPAddress.Parse("192.0.2.10"),5353)});
            check(a.Diagnostics.ExternalQueries==1 && a.Diagnostics.ExternalAnswers==0,"Publication query evidence and browse answer evidence are separate");
            response.Answers[0].TTL=TimeSpan.Zero;wire.Inject(response);
            check(removed is not null && new DomainName(removed).Equals(new DomainName(fqdn)),"goodbye immediately removes discovered instance");
        }
        finally { await a.DisposeAsync(); }
        check(!a.IsPublishing && !a.IsBrowsing && wire.Disposed,"success cleanup closes responder and transport");
        check(wire.Sent.TakeLast(2).All(m=>m.Answers.All(r=>r.TTL==TimeSpan.Zero)),"cleanup emits goodbye for every record twice");
        using(var socketTransport=new MdnsTransport(IPAddress.Loopback))
        using(var client=new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
        {
            var browseQuestion=new TaskCompletionSource<DnsType>(TaskCreationOptions.RunContinuationsAsynchronously);
            socketTransport.Start(_=>{},request=>
            {
                if(request.Message.Questions.Any(q=>q.Name.Equals(new DomainName(WindowsDnsSd.ServiceType)))) { browseQuestion.TrySetResult(request.Message.Questions[0].Type);return; }
                var reply=new Message {QR=true,AA=true};var record=new TXTRecord {Name="isolated.local",TTL=TimeSpan.FromSeconds(30)};record.Strings.Add("v=1");reply.Answers.Add(record);socketTransport.Send(reply,request);
            });
            var request=new Message {Id=17};request.Questions.Add(new Question {Name="isolated.local",Type=DnsType.TXT});
            var bytes=request.ToByteArray();await client.SendAsync(bytes,socketTransport.ReceiveEndpoint!);
            var result=await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));var parsed=new Message();parsed.Read(result.Buffer,0,result.Buffer.Length);
            check(parsed.QR && parsed.Id==17 && parsed.Answers.OfType<TXTRecord>().Any(),"Real isolated UDP receive and legacy unicast response preserve transaction ID");
            socketTransport.Query(WindowsDnsSd.ServiceType);
            check(await browseQuestion.Task.WaitAsync(TimeSpan.FromSeconds(3))==DnsType.PTR,"DNS-SD browsing sends a PTR query rather than a generic ANY probe");
            check(IPAddress.IsLoopback(socketTransport.ReceiveEndpoint!.Address),"Socket fixture binds only loopback and publishes no LAN test instance");
        }
        check(MdnsTransport.Describe(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied)).Contains("系统拒绝"),"System socket access denial produces explicit actionable diagnostic");
        var failedWire=new FakeWire();await using(var b=new WindowsDnsSd(()=>failedWire))
        { using var cancel=new CancellationTokenSource(5); try{await b.StartAsync(Guid.NewGuid(),"Cancelled fixture",53129,false,cancel.Token);}catch(OperationCanceledException){} }
        check(failedWire.Disposed,"cancelled startup closes injected transport without OS registrations");
        var brokenWire=new FakeWire { FailSend=true }; var failed=new WindowsDnsSd(()=>brokenWire);
        try { await failed.StartAsync(Guid.NewGuid(),"Failure fixture",53129,false,default); } catch(IOException) { }
        check(brokenWire.Disposed && !failed.IsPublishing && !failed.IsBrowsing,"failed publication and failed goodbye still close responder");
    }
}
