using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Makaretu.Dns;

namespace ClipShelf.SyncTransport;

// The DNS codec is Makaretu.Dns; socket ownership, binding and errors are explicit.
// Receive on wildcard addresses. Transmit per NIC with TTL/hop-limit 255.
internal sealed class MdnsTransport : IMdnsTransport
{
    private readonly List<UdpClient> sockets=new();
    private readonly List<(UdpClient Socket,IPAddress Address,int Index,IPAddress? Mask)> senders=new();
    private readonly CancellationTokenSource stop=new();
    private readonly IPAddress[]? isolated;
    private readonly int listenPort;
    private Action<MdnsMessageEventArgs>? answer,query;
    private string addressSignature="";
    public string? ReceiveError { get; private set; }
    internal IPEndPoint? ReceiveEndpoint { get; private set; }
    public MdnsTransport() { listenPort=5353; }
    internal MdnsTransport(IPAddress address,int port=0) { isolated=[address]; listenPort=port; }
    private static IEnumerable<NetworkInterface> Interfaces()=>NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up && n.SupportsMulticast && !n.Description.Contains("Virtual",StringComparison.OrdinalIgnoreCase) && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211);
    public IEnumerable<IPAddress> Addresses=>isolated ?? Interfaces().SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address).Where(a=>!IPAddress.IsLoopback(a) && !(a.AddressFamily==AddressFamily.InterNetwork && a.ToString().StartsWith("169.254."))).ToArray();
    public void Start(Action<MdnsMessageEventArgs> onAnswer,Action<MdnsMessageEventArgs> onQuery)
    {
        answer=onAnswer;query=onQuery;
        try
        {
            if(isolated is not null)
            {
                var rx=Open(isolated[0].AddressFamily,new IPEndPoint(isolated[0],listenPort));
                ReceiveEndpoint=(IPEndPoint)rx.Client.LocalEndPoint!;
                senders.Add((rx,isolated[0],0,null)); Listen(rx); return;
            }
            addressSignature=string.Join("|",Addresses.Select(a=>a.ToString()).OrderBy(x=>x));
            var nics=Interfaces().ToArray(); if(nics.Length==0) throw new IOException("浏览：没有可用的局域网接口");
            foreach(var family in new[]{AddressFamily.InterNetwork,AddressFamily.InterNetworkV6})
            {
                var addresses=nics.SelectMany(n=>n.GetIPProperties().UnicastAddresses.Where(a=>a.Address.AddressFamily==family && !IPAddress.IsLoopback(a.Address)).Select(a=>(Address:a.Address,Index:family==AddressFamily.InterNetwork?n.GetIPProperties().GetIPv4Properties()?.Index??0:n.GetIPProperties().GetIPv6Properties()?.Index??0,Mask:family==AddressFamily.InterNetwork?a.IPv4Mask:null))).Where(a=>family!=AddressFamily.InterNetwork || !a.Address.ToString().StartsWith("169.254.")).ToArray();
                if(addresses.Length==0) continue;
                var rx=Open(family,new IPEndPoint(family==AddressFamily.InterNetwork?IPAddress.Any:IPAddress.IPv6Any,5353));
                var joined=new HashSet<int>();
                foreach(var item in addresses)
                {
                    if(joined.Add(item.Index))
                    {
                        if(family==AddressFamily.InterNetwork) rx.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"),item.Address);
                        else rx.JoinMulticastGroup(item.Index,IPAddress.Parse("ff02::fb"));
                    }
                    var tx=Open(family,new IPEndPoint(item.Address,5353));
                    var level=family==AddressFamily.InterNetwork?SocketOptionLevel.IP:SocketOptionLevel.IPv6;
                    tx.Client.SetSocketOption(level,SocketOptionName.MulticastTimeToLive,255);
                    tx.Client.SetSocketOption(level,family==AddressFamily.InterNetwork ? SocketOptionName.IpTimeToLive : SocketOptionName.HopLimit,255);
                    if(family==AddressFamily.InterNetwork) tx.Client.SetSocketOption(level,SocketOptionName.MulticastInterface,item.Address.GetAddressBytes());
                    else tx.Client.SetSocketOption(level,SocketOptionName.MulticastInterface,item.Index);
                    tx.MulticastLoopback=true;senders.Add((tx,item.Address,item.Index,item.Mask));Listen(tx);
                }
                Listen(rx);
            }
            if(senders.Count==0) throw new IOException("发布：没有可用的 mDNS 发送接口");
        }
        catch(Exception e) { Dispose();throw new IOException("发布/浏览 socket 初始化失败："+Describe(e),e); }
    }
    private UdpClient Open(AddressFamily family,IPEndPoint endpoint)
    {
        var socket=new UdpClient(family); sockets.Add(socket);
        socket.ExclusiveAddressUse=false;socket.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
        if(family==AddressFamily.InterNetworkV6) socket.Client.DualMode=false;
        socket.Client.Bind(endpoint);return socket;
    }
    private void Listen(UdpClient socket)=>_=Read(socket);
    private async Task Read(UdpClient socket)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                var packet=await socket.ReceiveAsync(stop.Token); if(packet.Buffer.Length>9000) continue;
                var message=new Message();try{message.Read(packet.Buffer,0,packet.Buffer.Length);}catch{continue;}
                ReceiveError=null;
                if(message.Status!=MessageStatus.NoError || message.Opcode!=MessageOperation.Query) continue;
                var args=new MdnsMessageEventArgs { Message=message,RemoteEndPoint=packet.RemoteEndPoint };
                try { if(message.QR) answer?.Invoke(args);else query?.Invoke(args); }
                catch(Exception e) { ReceiveError="浏览报文处理失败："+Describe(e); }
            }
            catch(OperationCanceledException) { break; }
            catch(ObjectDisposedException) { break; }
            catch(Exception e) { ReceiveError="浏览接收失败："+Describe(e);try{await Task.Delay(250,stop.Token);}catch(OperationCanceledException){break;} }
        }
    }
    internal static string Describe(Exception e)=>e is SocketException s ? (s.SocketErrorCode==SocketError.AccessDenied?"系统拒绝 UDP 5353（AccessDenied），请检查防火墙或组织安全策略":s.SocketErrorCode+" / "+s.ErrorCode) : e.Message;
    // destination=null multicasts; otherwise a direct query to a peer's mDNS port 5353 (RFC 6762 5.5),
    // answered by unicast. Used when a peer's multicast reception is unreliable.
    public void Query(string name,IPEndPoint? destination=null)
    {
        var message=new Message();message.Questions.Add(new Question { Name=name,Type=name.TrimEnd('.').Equals(WindowsDnsSd.ServiceType,StringComparison.OrdinalIgnoreCase)?DnsType.PTR:DnsType.ANY,Class=DnsClass.IN });Transmit(message,destination);
    }
    public void SendUnicast(Message message,IPEndPoint destination)=>Transmit(message,destination);
    public bool IsOnLink(IPAddress address)
    {
        if(isolated is not null) return IPAddress.IsLoopback(address);
        return address.AddressFamily==AddressFamily.InterNetwork && senders.Any(s=>SameSubnet(s.Address,s.Mask,address));
    }
    private static bool SameSubnet(IPAddress local,IPAddress? mask,IPAddress remote)
    {
        if(mask is null || local.AddressFamily!=AddressFamily.InterNetwork || remote.AddressFamily!=AddressFamily.InterNetwork) return false;
        byte[] a=local.GetAddressBytes(),m=mask.GetAddressBytes(),b=remote.GetAddressBytes();
        for(int i=0;i<4;i++) if((a[i]&m[i])!=(b[i]&m[i])) return false;
        return true;
    }
    public void Send(Message message,MdnsMessageEventArgs? request=null)
    {
        bool unicast=request is not null && (request.RemoteEndPoint.Port!=5353 || request.Message.Questions.Any(q=>((ushort)q.Class&0x8000)!=0));
        if(unicast && request!.RemoteEndPoint.Port!=5353)
        {
            message.Id=request.Message.Id;message.Questions.AddRange(request.Message.Questions);
            foreach(var rr in message.Answers) { rr.Class=DnsClass.IN;if(rr.TTL>TimeSpan.FromSeconds(10)) rr.TTL=TimeSpan.FromSeconds(10); }
        }
        Transmit(message,unicast?request!.RemoteEndPoint:null);
    }
    private void Transmit(Message message,IPEndPoint? destination)
    {
        if(isolated is null && addressSignature!=string.Join("|",Addresses.Select(a=>a.ToString()).OrderBy(x=>x))) throw new IOException("局域网接口或地址已变化，正在重新建立发现");
        byte[] bytes=message.ToByteArray(); if(bytes.Length>9000) throw new IOException("mDNS packet exceeds 9000 bytes");
        if(senders.Count==0) throw new IOException("mDNS sender is not started");
        if(destination is not null)
        {
            // Unicast leaves through the interface on the destination's subnet, so its source address is on-link for the peer.
            var match=senders.Where(s=>s.Address.AddressFamily==destination.AddressFamily).OrderBy(s=>SameSubnet(s.Address,s.Mask,destination.Address)?0:1).ToArray();
            if(match.Length==0) return;
            try { match[0].Socket.Send(bytes,bytes.Length,destination); }
            catch(Exception e) { throw new IOException("发送失败："+Describe(e),e); }
            return;
        }
        int sent = 0; Exception? lastError = null;
        foreach(var item in senders)
        {
            var endpoint=isolated is not null ? ReceiveEndpoint! : new IPEndPoint(item.Address.AddressFamily==AddressFamily.InterNetwork?IPAddress.Parse("224.0.0.251"):new IPAddress(IPAddress.Parse("ff02::fb").GetAddressBytes(),item.Index),5353);
            try { item.Socket.Send(bytes,bytes.Length,endpoint); sent++; }
            catch(Exception e) { lastError = e; }
        }
        if(sent == 0 && lastError is not null) throw new IOException("发送失败："+Describe(lastError),lastError);
    }
    public void Dispose() { if(stop.IsCancellationRequested)return;stop.Cancel();foreach(var socket in sockets)socket.Dispose();senders.Clear(); }
}
