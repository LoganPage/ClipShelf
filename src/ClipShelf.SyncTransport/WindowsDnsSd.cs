using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Makaretu.Dns;

namespace ClipShelf.SyncTransport;

public sealed record DiscoveredDevice(string InstanceName, Guid DeviceId, string DeviceName, string Host, int Port, bool Pairing, DateTimeOffset SeenAtUtc);
public sealed record DiscoveryStatus(bool Publishing,long Announcements,long Queries,long ExternalQueries,long ExternalAnswers,long Matches,string? ReceiveError,int UnicastPeers=0);
public interface IDiscoveryStatusSource
{
    DiscoveryStatus Diagnostics { get; }
}
public interface IServiceDiscovery : IAsyncDisposable
{
    event Action<DiscoveredDevice>? Found;
    event Action<string>? Removed;
    Task StartAsync(Guid id, string name, int port, bool pairing, CancellationToken ct);
    Task SetPairingAsync(bool pairing, CancellationToken ct);
}

// RFC 6762/6763 on the application's own sockets. No persistent OS registrations:
// exit closes the responder, orderly stop sends goodbye, crash cache TTL is <=30s.
public sealed class WindowsDnsSd : IServiceDiscovery, IDiscoveryStatusSource
{
    internal const string ServiceType = "_clipshelf-sync._tcp.local";
    private readonly object gate = new();
    private readonly Func<IMdnsTransport> factory;
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, ResourceRecord> records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,DateTimeOffset> expires=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,long> followUps=new(StringComparer.OrdinalIgnoreCase);
    // On-link IPv4 addresses of other ClipShelf responders/browsers. Some hosts (seen with a Mac on Wi-Fi)
    // send mDNS multicast but never receive ours; they still answer and accept unicast on port 5353.
    private readonly Dictionary<IPAddress,long> hints=new();
    private readonly Dictionary<IPAddress,long> unicastReplies=new();
    private readonly SemaphoreSlim wake=new(0);
    private const int MaxHints=32;
    private static readonly TimeSpan HintLifetime=TimeSpan.FromMinutes(10);
    internal TimeSpan BrowseInterval { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan PairingBrowseInterval { get; set; } = TimeSpan.FromSeconds(3);
    // RFC 6762 8.3: announce at least twice, one second apart. Delays are relative to the previous send.
    internal TimeSpan[] AnnouncementRepeats { get; set; } = [TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(2)];
    private int generation;
    private long announcements,queries,externalQueries,externalAnswers,matches;
    public DiscoveryStatus Diagnostics { get { lock(gate) return new(publishing,announcements,queries,externalQueries,externalAnswers,matches,wire?.ReceiveError,hints.Count); } }
    public IReadOnlyList<IPAddress> LocalIPv4Addresses { get { lock(gate) return wire?.Addresses.Where(a=>a.AddressFamily==AddressFamily.InterNetwork).ToArray() ?? []; } }
    private IMdnsTransport? wire;
    private Task? maintenance;
    private Guid id;
    private string name = "", label = "";
    private int port;
    private bool pair, publishing, disposed;
    public event Action<DiscoveredDevice>? Found;
    public event Action<string>? Removed;
    public event Action<string>? Failed;
    internal Action<string>? TraceForTest { get; set; }
    public bool IsPublishing { get { lock(gate) return publishing; } }
    public bool IsBrowsing { get { lock(gate) return wire is not null; } }
    public string? RegisteredInstanceName { get { lock(gate) return publishing ? label+"."+ServiceType : null; } }
    public WindowsDnsSd() : this(() => new MdnsTransport()) { }
    internal WindowsDnsSd(Func<IMdnsTransport> factory) { this.factory = factory; }

    internal static string InstanceLabel(string value, int limit=63)
    {
        var b = new StringBuilder(); int bytes=0;
        foreach(var rune in value.EnumerateRunes()) { if(bytes+rune.Utf8SequenceLength>limit) break; b.Append(rune); bytes+=rune.Utf8SequenceLength; }
        return b.ToString().Replace("\\", "\\\\").Replace(".", "\\.");
    }
    public async Task StartAsync(Guid deviceId, string deviceName, int servicePort, bool pairing, CancellationToken ct)
    {
        if(deviceId==Guid.Empty || servicePort is <1 or >65535) throw new ArgumentException("Invalid discovery identity or port.");
        lock(gate) { id=deviceId; name=deviceName; label=InstanceLabel(name); port=servicePort; pair=pairing; }
        await BrowseOnlyAsync(ct);
        try
        {
            // Probe before advertising. Collisions observed by Answer also rename later.
            wire!.Query(label+"."+ServiceType);
            await Task.Delay(750,ct);
            lock(gate) { ct.ThrowIfCancellationRequested(); publishing=true; Announce(); _=Repeat(++generation); }
        }
        catch { await DisposeAsync(); throw; }
    }
    public Task BrowseOnlyAsync(CancellationToken ct)
    {
        lock(gate)
        {
            ct.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(disposed,this);
            if(wire is not null) throw new InvalidOperationException("Discovery already started.");
            wire=factory();
            try { wire.Start(Answer,Query); wire.Query(ServiceType); queries++; maintenance=Maintain(); }
            catch { wire.Dispose(); wire=null; throw; }
        }
        return Task.CompletedTask;
    }
    public Task SetPairingAsync(bool value,CancellationToken ct)
    {
        lock(gate)
        {
            ct.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(disposed,this);
            if(value==pair) return Task.CompletedTask;
            pair=value;
            int current=++generation;
            if(publishing) Announce();
            // Opening pairing searches at once instead of waiting for the next browse cycle.
            if(value && wire is not null) Browse();
            if(wake.CurrentCount==0) wake.Release();
            if(publishing) _=Repeat(current);
        }
        return Task.CompletedTask;
    }
    private void Announce()
    {
        var message=Announcement(false); wire!.Send(message); announcements++;
        foreach(var address in hints.Keys.ToArray()) UnicastAnnounce(address,message,force:true);
    }
    private void Browse()
    {
        wire!.Query(ServiceType); queries++;
        foreach(var address in hints.Keys.ToArray()) Unicast(()=>wire.Query(ServiceType,new IPEndPoint(address,5353)));
    }
    // Unicast is a supplement to multicast: its failure never stops the responder.
    private static void Unicast(Action send) { try { send(); } catch(IOException) { } catch(SocketException) { } }
    private void UnicastAnnounce(IPAddress address,Message? message=null,bool force=false)
    {
        long now=Environment.TickCount64;
        if(!force && unicastReplies.TryGetValue(address,out long before) && now-before<1000) return;
        if(unicastReplies.Count>=256) unicastReplies.Clear();
        unicastReplies[address]=now;
        Unicast(()=>wire!.SendUnicast(message ?? Announcement(false),new IPEndPoint(address,5353)));
    }
    public void AddUnicastHint(IPAddress address) { lock(gate) { if(!disposed && wire is not null) Learn(address); } }
    private void Learn(IPAddress address)
    {
        if(address.AddressFamily!=AddressFamily.InterNetwork || IPAddress.IsLoopback(address) || !IsExternal(address) || !wire!.IsOnLink(address)) return;
        bool fresh=!hints.ContainsKey(address);
        if(fresh && hints.Count>=MaxHints) hints.Remove(hints.MinBy(h=>h.Value).Key);
        hints[address]=Environment.TickCount64;
        if(!fresh) return;
        Unicast(()=>wire!.Query(ServiceType,new IPEndPoint(address,5353))); queries++;
        if(publishing) UnicastAnnounce(address);
    }
    private async Task Repeat(int current)
    {
        try
        {
            foreach(var delay in AnnouncementRepeats)
            {
                await Task.Delay(delay,stop.Token);
                lock(gate) { if(disposed || !publishing || current!=generation) return; Announce(); if(pair) Browse(); }
            }
        }
        catch(OperationCanceledException) { }
        catch(ObjectDisposedException) { }
        catch(Exception e) { Failed?.Invoke("mDNS announce: "+e.Message); }
    }
    private Message Announcement(bool goodbye)
    {
        var fqdn=label+"."+ServiceType;
        var host="clipshelf-"+id.ToString("N")+".local";
        var ttl=goodbye ? TimeSpan.Zero : TimeSpan.FromSeconds(30);
        var message=new Message { QR=true, AA=true };
        message.Answers.Add(new PTRRecord { Name=ServiceType, DomainName=fqdn, TTL=ttl });
        message.Answers.Add(new SRVRecord { Name=fqdn, Target=host, Port=(ushort)port, TTL=ttl });
        var txt=new TXTRecord { Name=fqdn, TTL=ttl }; txt.Strings.Add("v=1"); txt.Strings.Add("id="+id.ToString("D"));
        if(pair) txt.Strings.Add("pair=1"); message.Answers.Add(txt);
        foreach(var address in wire!.Addresses)
        {
            var rr=AddressRecord.Create(host,address); rr.TTL=ttl; message.Answers.Add(rr);
        }
        // Unique records must flush earlier TXT/addresses when pairing or NIC changes.
        foreach(var rr in message.Answers.Where(r=>r is not PTRRecord)) rr.Class=(DnsClass)((ushort)DnsClass.IN | 0x8000);
        return message;
    }
    private void Query(MdnsMessageEventArgs query)
    {
        lock(gate)
        {
            if(disposed || wire is null) return;
            if(!query.Message.Questions.Any(q=>q.Name.Equals(new DomainName(ServiceType)) || q.Name.Equals(new DomainName(label+"."+ServiceType)) || q.Name.Equals(new DomainName("clipshelf-"+id.ToString("N")+".local")))) return;
            var source=query.RemoteEndPoint.Address;
            bool external=IsExternal(source);
            // A full mDNS querier (port 5353) for our type is another ClipShelf: remember it for unicast fallback.
            if(external && query.RemoteEndPoint.Port==5353) Learn(source);
            if(!publishing) return;
            try
            {
                if(external) externalQueries++;
                bool multicastReply=query.RemoteEndPoint.Port==5353 && query.Message.Questions.All(q=>((ushort)q.Class&0x8000)==0);
                var message=Announcement(false); wire.Send(message,query); announcements++;
                // The multicast reply may never reach this querier; a unicast copy to its port 5353 does.
                if(multicastReply && external && hints.ContainsKey(source)) UnicastAnnounce(source,message);
            }
            catch(Exception e) { Failed?.Invoke("mDNS response: "+e.Message); }
        }
    }
    private void Answer(MdnsMessageEventArgs answer)
    {
        lock(gate)
        {
            if(disposed) return;
            var source=answer.RemoteEndPoint.Address;
            if(IsExternal(source)) externalAnswers++;
            Expire();
            var incoming=answer.Message.Answers.Concat(answer.Message.AdditionalRecords).ToArray();
            if(answer.RemoteEndPoint.Port==5353 && incoming.Any(r=>r.Name.ToString().TrimEnd('.').EndsWith(ServiceType,StringComparison.OrdinalIgnoreCase))) Learn(source);
            static string RecordKey(ResourceRecord r) => r switch
            {
                AddressRecord a => $"{r.Name}|{r.Type}|{a.Address}",
                PTRRecord p => $"{r.Name}|{r.Type}|{p.DomainName}",
                _ => $"{r.Name}|{r.Type}"
            };
            foreach(var r in incoming)
            {
                string key=RecordKey(r);
                if(r.TTL==TimeSpan.Zero) { records.Remove(key); expires.Remove(key); if(r is PTRRecord p && p.Name.ToString().TrimEnd('.')==ServiceType) Removed?.Invoke(p.DomainName.ToString().TrimEnd('.')); }
                else if(records.Count<2048 || records.ContainsKey(key)) { records[key]=r; expires[key]=DateTimeOffset.UtcNow.AddSeconds(Math.Min(120,r.TTL.TotalSeconds)); }
            }
            var touched=incoming.Select(r=>r.Name.ToString()).Concat(incoming.OfType<PTRRecord>().Select(r=>r.DomainName.ToString())).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var txt in records.Values.OfType<TXTRecord>().ToArray())
            {
                string fqdn=txt.Name.ToString().TrimEnd('.');
                var cachedSrv=records.GetValueOrDefault(fqdn+"|"+DnsType.SRV) as SRVRecord;
                if(!touched.Contains(txt.Name.ToString()) && (cachedSrv is null || !touched.Contains(cachedSrv.Target.ToString()))) continue;
                if(txt.Strings.Count>32) continue;
                if(!fqdn.EndsWith("."+ServiceType,StringComparison.OrdinalIgnoreCase) || txt.TTL==TimeSpan.Zero) continue;
                var props=txt.Strings.Select(s=>s.Split('=',2)).Where(x=>x.Length==2).GroupBy(x=>x[0]).ToDictionary(g=>g.Key,g=>g.Last()[1]);
                if(props.GetValueOrDefault("v")!="1" || !Guid.TryParseExact(props.GetValueOrDefault("id"),"D",out Guid peer) || peer==Guid.Empty || peer==id || props.GetValueOrDefault("id")!=peer.ToString("D")) continue;
                if(txt.Name.Equals(new DomainName(label+"."+ServiceType)) && id!=Guid.Empty)
                {
                    // Another peer already owns this instance label: rename ours without sending goodbye for theirs.
                    label=InstanceLabel(name,52)+" ("+id.ToString("N")[..8]+")";
                    if(publishing) { wire!.Send(Announcement(false)); announcements++; }
                }
                var srv=records.GetValueOrDefault(fqdn+"|"+DnsType.SRV) as SRVRecord;
                if(srv is null || srv.Port==0) { FollowUp(fqdn,source); continue; }
                var address=records.Values.OfType<AddressRecord>()
                    .Where(a=>a.Name.Equals(srv.Target) && !(a.Address.IsIPv6LinkLocal && a.Address.ScopeId==0 && !answer.RemoteEndPoint.Address.IsIPv6LinkLocal))
                    .OrderBy(a=>wire?.IsOnLink(a.Address)==true ? 0 : 1)
                    .ThenBy(a=>a.Address.Equals(source) ? 0 : 1)
                    .ThenBy(a=>a.Address.AddressFamily==AddressFamily.InterNetwork ? 0 : 1)
                    .FirstOrDefault()?.Address;
                // The sender is a link-local discovery hint; TLS validates the identity.
                if(address is null) FollowUp(srv.Target.ToString(),source);
                address ??= answer.RemoteEndPoint.Address;
                if(address.IsIPv6LinkLocal && address.ScopeId==0 && answer.RemoteEndPoint.Address.IsIPv6LinkLocal)
                    address=new IPAddress(address.GetAddressBytes(),answer.RemoteEndPoint.Address.ScopeId);
                string display=txt.Name.Labels.First();
                matches++;
                Found?.Invoke(new(fqdn,peer,display,address.ToString(),srv.Port,props.GetValueOrDefault("pair")=="1",DateTimeOffset.UtcNow));
            }
            // Split DNS answers are common: request SRV/TXT/A together when PTR arrives.
            foreach(var ptr in incoming.OfType<PTRRecord>().Where(p=>p.TTL>TimeSpan.Zero && p.Name.ToString().TrimEnd('.')==ServiceType))
                if(!incoming.OfType<TXTRecord>().Any(t=>t.Name.Equals(ptr.DomainName))) FollowUp(ptr.DomainName.ToString(),source);
        }
    }
    private bool IsExternal(IPAddress address)=>!IPAddress.IsLoopback(address) && wire is not null && !wire.Addresses.Any(a=>a.Equals(address));
    private void FollowUp(string name,IPAddress source)
    {
        long now=Environment.TickCount64;
        if(followUps.TryGetValue(name,out long before) && now-before<1000) return;
        if(followUps.Count>=512) followUps.Clear();
        followUps[name]=now;wire!.Query(name);queries++;
        // Ask the responder that sent the partial answer directly as well.
        if(hints.ContainsKey(source)) Unicast(()=>wire.Query(name,new IPEndPoint(source,5353)));
    }
    private void Expire()
    {
        foreach(var entry in expires.Where(e=>e.Value<=DateTimeOffset.UtcNow).ToArray())
        {
            if(records.Remove(entry.Key,out var rr) && rr is TXTRecord && rr.Name.ToString().EndsWith(ServiceType,StringComparison.OrdinalIgnoreCase)) Removed?.Invoke(rr.Name.ToString().TrimEnd('.'));
            expires.Remove(entry.Key);
        }
        long cutoff=Environment.TickCount64-(long)HintLifetime.TotalMilliseconds;
        foreach(var old in hints.Where(h=>h.Value<cutoff).Select(h=>h.Key).ToArray()) hints.Remove(old);
    }
    private async Task Maintain()
    {
        try
        {
            while(true)
            {
                TimeSpan interval; lock(gate) interval=pair ? PairingBrowseInterval : BrowseInterval;
                // A pairing change wakes the loop so the shorter interval applies at once; that change already browsed.
                if(await wake.WaitAsync(interval,stop.Token)) continue;
                lock(gate) { if(disposed) return; Expire(); Browse(); if(publishing) Announce(); }
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception e) { lock(gate) publishing=false; Failed?.Invoke("mDNS refresh: "+e.Message); }
    }
    public async ValueTask DisposeAsync()
    {
        Task? drain; Exception? goodbyeError=null;
        lock(gate)
        {
            if(disposed) return; disposed=true; stop.Cancel(); drain=maintenance;
            try
            {
                if(publishing)
                {
                    var goodbye=Announcement(true); wire!.Send(goodbye); wire.Send(goodbye);
                    foreach(var address in hints.Keys) Unicast(()=>wire.SendUnicast(goodbye,new IPEndPoint(address,5353)));
                }
            }
            catch(Exception error) { goodbyeError=error; }
            finally { publishing=false; wire?.Dispose(); wire=null; records.Clear(); hints.Clear(); }
        }
        if(drain is not null) await drain;
        stop.Dispose();
        if(goodbyeError is not null) throw new IOException("mDNS goodbye failed; responder closed and cache expires within 30s.",goodbyeError);
    }
}

internal interface IMdnsTransport : IDisposable
{
    IEnumerable<IPAddress> Addresses { get; }
    string? ReceiveError => null;
    void Start(Action<MdnsMessageEventArgs> answer,Action<MdnsMessageEventArgs> query);
    void Query(string name,IPEndPoint? destination=null);
    void Send(Message message,MdnsMessageEventArgs? query=null);
    void SendUnicast(Message message,IPEndPoint destination);
    bool IsOnLink(IPAddress address);
}

internal sealed class MdnsMessageEventArgs
{
    public Message Message { get; set; } = new();
    public IPEndPoint RemoteEndPoint { get; set; } = new(IPAddress.None,0);
}
