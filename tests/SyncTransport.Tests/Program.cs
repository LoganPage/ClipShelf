using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ClipShelf.SyncTransport;
using SyncProtocolContract;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    passed++; Console.WriteLine("PASS " + name);
}
async Task Eventually(Func<bool> test, string name)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    while (!test()) await Task.Delay(20, timeout.Token);
    Check(true, name);
}
async Task Rejects(Func<Task> action, string name)
{
    bool rejected = false;
    try { await action().WaitAsync(TimeSpan.FromSeconds(8)); }
    catch (Exception e) when (e is IOException or AuthenticationException or ProtocolException) { rejected = true; }
    Check(rejected, name);
}
string temp = Path.Combine(Path.GetTempPath(), "ClipShelf.Transport.Tests." + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
var keyIds = new List<Guid>();
TransportNode Node(string name)
{
    var node = new TransportNode(Path.Combine(temp, name), name); keyIds.Add(node.Identity.DeviceId); return node;
}
async Task<(TcpClient, SslStream)> Raw(TransportNode identity, int port, string alpn, SslProtocols enabled = SslProtocols.Tls12 | SslProtocols.Tls13)
{
    var client = new TcpClient();
    try
    {
        await client.ConnectAsync("127.0.0.1", port);
        var stream = new SslStream(client.GetStream(), false, (_, cert, _, _) => cert is not null);
        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "clipshelf", ClientCertificates = new X509CertificateCollection { identity.Identity.Certificate },
                EnabledSslProtocols = enabled, ApplicationProtocols = [new(alpn)]
            });
            return (client, stream);
        }
        catch { stream.Dispose(); throw; }
    }
    catch { client.Dispose(); throw; }
}
async Task SendPair(SslStream stream, object value) => await Wire.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(value), 4096, default);
async Task<JsonElement> ReadPair(SslStream stream)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    return JsonDocument.Parse(await Wire.ReadAsync(stream, 4096, timeout.Token)).RootElement.Clone();
}
try
{
    if(args.Contains("--dns-goodbye-legacy")) {
        // Explicit repair command only: withdraw the three user-reported records.
        // TTL zero is a goodbye, never a discoverable test publication.
        using var repair=new MdnsTransport(); repair.Start(_=>{},_=>{});
        foreach(string suffix in new[]{"53825c0d","9075adef","fc6153ef"}) {
            string full="ClipShelf collision test "+suffix+"(1)._clipshelf-sync._tcp.local";
            var goodbye=new Makaretu.Dns.Message { QR=true, AA=true };
            goodbye.Answers.Add(new Makaretu.Dns.PTRRecord { Name=WindowsDnsSd.ServiceType,DomainName=full,TTL=TimeSpan.Zero });
            goodbye.Answers.Add(new Makaretu.Dns.SRVRecord { Name=full,Target=Environment.MachineName+".local",Port=53130,TTL=TimeSpan.Zero });
            goodbye.Answers.Add(new Makaretu.Dns.TXTRecord { Name=full,TTL=TimeSpan.Zero });
            repair.Send(goodbye);await Task.Delay(200);repair.Send(goodbye);
            Console.WriteLine("GOODBYE TTL=0 "+full);
        }
        return 0;
    }
    if (args.Contains("--dns-browse")) {
        await using var browser = new WindowsDnsSd();
        browser.Found += d => Console.WriteLine(JsonSerializer.Serialize(d));
        browser.Removed += name => Console.WriteLine("REMOVED "+name);
        await browser.BrowseOnlyAsync(default);
        // Optional on-link unicast hint, as the product adds for peers it has seen or paired with.
        int hintAt=Array.IndexOf(args,"--hint"); if(hintAt>=0 && hintAt+1<args.Length) browser.AddUnicastHint(System.Net.IPAddress.Parse(args[hintAt+1]));
        await Task.Delay(TimeSpan.FromSeconds(15)); Console.WriteLine(JsonSerializer.Serialize(browser.Diagnostics)); return 0;
    }
    if (args.Contains("--image-sync")) { await ImageSyncTests.Run(Node, Check, Eventually, temp); Console.WriteLine($"ALL {passed} CHECKS PASSED"); return 0; }
    if (args.Contains("--dns-smoke")) { await DnsSmoke.Run(Check,args.Contains("--collision")); if(!args.Contains("--collision")) await DnsSmoke.UnicastFallback(Check); return 0; }
    var vectors = new[]
    {
        (new string('1',64),new string('2',64),"11111111-1111-4111-8111-111111111111","22222222-2222-4222-8222-222222222222",new string('a',64),new string('b',64),"e0e77a507412b120f6ede61f62295b1a7b2ff19d3dcc8f7253e51663470c888e","8743b01ec48b9b2a33d7bb3d97046e34774b2655e7693f4e4f2b80aa088884f4","360158"),
        (new string('2',64),new string('1',64),"22222222-2222-4222-8222-222222222222","11111111-1111-4111-8111-111111111111",new string('b',64),new string('a',64),"4ca14526b2751b640d549ce7caf8ac39438592211a0ec370064d57666a682ad6","215bfba4cd09b864565468cf64b51dcb133fba85de5cb7c5acd61c141776b8b5","676324"),
        ("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f","202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f","0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d","f0e1d2c3-b4a5-4968-8776-5a4b3c2d1e0f","404142434445464748494a4b4c4d4e4f505152535455565758595a5b5c5d5e5f","606162636465666768696a6b6c6d6e6f707172737475767778797a7b7c7d7e7f","ca2a4fe727faaecf16ecd130a86e0885c5540c05375340445071c0657555fd42","8dca6aa9672e16a3daf81cd6979eefbbe1b4009373d5eab4fa67309f440cea1c","853033")
    };
    for (int i = 0; i < vectors.Length; i++)
    {
        var (fpI,fpR,idI,idR,nI,nR,commit,digest,code) = vectors[i];
        var nonceI = Convert.FromHexString(nI); var nonceR = Convert.FromHexString(nR);
        var actual = PairingMath.Compute(fpI,fpR,Guid.Parse(idI),Guid.Parse(idR),nonceI,nonceR);
        Check(PairingMath.Commitment(nonceI) == commit, $"vector {i+1} commitment");
        Check(actual.Digest == digest, $"vector {i+1} digest");
        Check(actual.Code == code, $"vector {i+1} code");
    }

    await using (var a = Node("A"))
    {
        bool prePairRejected=false;
        try { a.SendText("before pairing"); } catch(InvalidOperationException) { prePairRejected=true; }
        Check(prePairRejected,"public API refuses pre-pair capture");
        var b = Node("B");
        Task? listening = null;
        try
        {
            string? codeA = null, codeB = null;
            a.Confirm = (p, _) => { codeA = p.Code; return Task.FromResult(true); };
            b.Confirm = (p, _) => { codeB = p.Code; return Task.FromResult(true); };
            b.OpenPairingWindow(); listening = b.ListenAsync(0); int port = b.ListeningPort;
            await a.PairAsync("127.0.0.1", port);
            await Eventually(() => b.PairedDevices.Count == 1, "pairing persisted at both endpoints");
            Check(codeA is not null && codeA == codeB, "actual TLS certificates produce matching SAS");
            Check(a.PairedDevices.Single().Fingerprint == b.Identity.Fingerprint, "pin is actual SPKI fingerprint");
            var certificateReader = new System.Formats.Asn1.AsnReader(a.Identity.Certificate.RawData,System.Formats.Asn1.AsnEncodingRules.DER);
            var certificateSequence = certificateReader.ReadSequence();
            var tbs = certificateSequence.ReadSequence();
            if(tbs.PeekTag().TagClass==System.Formats.Asn1.TagClass.ContextSpecific) tbs.ReadEncodedValue();
            tbs.ReadIntegerBytes(); tbs.ReadSequence(); tbs.ReadSequence();
            var validity=tbs.ReadSequence();
            Check(validity.PeekTag().HasSameClassAndValue(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.UniversalTagNumber.UtcTime)),"RFC 5280 notBefore before 2050 uses UTCTime");
            validity.ReadUtcTime();
            Check(validity.PeekTag().HasSameClassAndValue(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.UniversalTagNumber.UtcTime)),"RFC 5280 notAfter before 2050 uses UTCTime");
            validity.ReadUtcTime(); validity.ThrowIfNotEmpty(); certificateReader.ThrowIfNotEmpty();
            using (var cng = System.Security.Cryptography.CngKey.Open("ClipShelf.SyncTransport.v1." + a.Identity.DeviceId.ToString("D")))
                Check(cng.ExportPolicy == System.Security.Cryptography.CngExportPolicies.None, "CNG private key nonexportable");
            using var connectionStop = new CancellationTokenSource();
            Task connection = a.ConnectAsync("127.0.0.1", port, connectionStop.Token);
            await Eventually(() => a.ActiveSessions == 1 && b.ActiveSessions == 1, "mutual TLS sync established");
            var text = a.SendText("回环\r\nUnicode 🧪 e\u0301");
            await Eventually(() => a.AcknowledgedThrough(b.Identity.DeviceId) == 1, "text persisted then ACK received");
            Check(b.ReceivedThrough(a.Identity.DeviceId) == 1, "continuous receive watermark");
            Guid peerId = b.Identity.DeviceId; string oldFp = b.Identity.Fingerprint;
            await b.DisposeAsync(); await listening;
            await Eventually(() => a.ActiveSessions == 0, "disconnect observed");
            var offline = a.SendText("queued while disconnected");
            Check(offline.Sequence == 2, "offline sequence reserved on disk");
            b = Node("B");
            Check(b.Identity.DeviceId == peerId && b.Identity.Fingerprint == oldFp, "identity survives restart");
            Check(b.ReceivedThrough(a.Identity.DeviceId) == 1, "inbound watermark survives restart");
            listening = b.ListenAsync(port);
            await Eventually(() => a.AcknowledgedThrough(peerId) == 2, "automatic reconnect replays offline event and receives ACK");
            Check(b.ReceivedThrough(a.Identity.DeviceId) == 2, "replayed event persisted");
            connectionStop.Cancel(); try { await connection; } catch (OperationCanceledException) { }
            await Eventually(() => a.ActiveSessions == 0 && b.ActiveSessions == 0, "cancellation closes sessions");

            // Overflow while disconnected: only the most recent 500 survive. The real
            // session must send floor=7 before events 8..507, then progress to 508 live.
            for (int i = 0; i < 505; i++) a.SendText("overflow payload " + i);
            using (var replayStop = new CancellationTokenSource())
            {
                Task replay = a.ConnectOnceAsync("127.0.0.1", port, replayStop.Token);
                await Eventually(() => a.AcknowledgedThrough(peerId) == 507, "draft-2 overflow reconnect crosses discarded gap");
                Check(b.ReceivedThrough(a.Identity.DeviceId) == 507, "floor and replay form continuous watermark");
                a.SendText("after gap");
                await Eventually(() => a.AcknowledgedThrough(peerId) == 508, "new events continue after skipped gap");
                replayStop.Cancel(); try { await replay; } catch (OperationCanceledException) { }
            }
            await Eventually(() => b.ActiveSessions == 0, "replay session closed");
            string inboundState = File.ReadAllText(Path.Combine(temp,"B","sync-state.json"));
            Check(!inboundState.Contains("overflow payload") && !inboundState.Contains("InboundEvents") && !inboundState.Contains("Text\":"), "inbound state retains metadata without text");

            // Both devices dial concurrently; the surviving TCP connection must be the
            // one initiated by the lexicographically smaller SPKI fingerprint.
            Task aListening = a.ListenAsync(0);
            using(var dualStop = new CancellationTokenSource())
            {
                Task dialA=a.ConnectOnceAsync("127.0.0.1",port,dualStop.Token);
                Task dialB=b.ConnectOnceAsync("127.0.0.1",a.ListeningPort,dualStop.Token);
                bool aPreferred=string.CompareOrdinal(a.Identity.Fingerprint,b.Identity.Fingerprint)<0;
                await Eventually(()=>a.SessionInitiatedByLocal(b.Identity.Fingerprint)==aPreferred && b.SessionInitiatedByLocal(a.Identity.Fingerprint)==!aPreferred,"simultaneous connections select smaller fingerprint initiator");
                a.SendText("tie breaker survived");
                await Eventually(()=>a.AcknowledgedThrough(peerId)==509,"selected connection remains functional");
                dualStop.Cancel();
                foreach(Task dial in new[]{dialA,dialB})
                    try { await dial; } catch(Exception e) when(e is IOException or OperationCanceledException or ObjectDisposedException) { }
            }
            await Eventually(()=>a.ActiveSessions==0 && b.ActiveSessions==0,"dual connection cancellation drains sessions");

            async Task<(TcpClient, SslStream)> RawSync()
            {
                var (c,s) = await Raw(a,port,"clipshelf-sync/1");
                await Wire.WriteAsync(s,ProtocolCodec.Encode(new HelloMessage(Guid.NewGuid(),DateTimeOffset.UtcNow,a.Identity.DeviceId,"test","1",[1],["text"])),ProtocolConstants.MaxFrameBytes,default);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                _ = await Wire.ReadAsync(s,ProtocolConstants.MaxFrameBytes,timeout.Token);
                _ = await Wire.ReadAsync(s,ProtocolConstants.MaxFrameBytes,timeout.Token);
                await Wire.WriteAsync(s,ProtocolCodec.Encode(new AckMessage(Guid.NewGuid(),DateTimeOffset.UtcNow,b.Identity.DeviceId,0)),ProtocolConstants.MaxFrameBytes,timeout.Token);
                return (c,s);
            }
            object[] badFloors =
            [
                new {transport=1,type="sequence-floor",originDeviceId=Guid.NewGuid().ToString("D"),floor=600},
                new {transport=2,type="sequence-floor",originDeviceId=a.Identity.DeviceId.ToString("D"),floor=600},
                new {transport=1,type="unknown",originDeviceId=a.Identity.DeviceId.ToString("D"),floor=600},
                new {transport=1,type="sequence-floor",originDeviceId=a.Identity.DeviceId.ToString("D"),floor=-1},
                new {transport=1,type="sequence-floor",originDeviceId=a.Identity.DeviceId.ToString("D"),floor="600"}
            ];
            for(int i=0;i<badFloors.Length;i++)
            {
                var (c,s) = await RawSync();
                using(c) using(s)
                {
                    await Wire.WriteAsync(s,JsonSerializer.SerializeToUtf8Bytes(badFloors[i]),4096,default);
                    await Rejects(async () => { _ = await Wire.ReadAsync(s,4096,default); }, "invalid transport control closes TLS " + i);
                }
                await Eventually(()=>b.ActiveSessions==0,"bad control released session " + i);
            }
            {
                var (c,s) = await RawSync();
                using(c) using(s)
                {
                    // B has never issued a text event, hence nextSequence=1.
                    await Wire.WriteAsync(s,ProtocolCodec.Encode(new AckMessage(Guid.NewGuid(),DateTimeOffset.UtcNow,b.Identity.DeviceId,1)),ProtocolConstants.MaxFrameBytes,default);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var error=ProtocolCodec.Decode(await Wire.ReadAsync(s,ProtocolConstants.MaxFrameBytes,timeout.Token));
                    Check(error is ErrorMessage {Code:"sequence_conflict"},"ACK at nextSequence returns sequence_conflict");
                    await Rejects(async()=>{_ = await Wire.ReadAsync(s,4096,timeout.Token);},"impossible ACK disconnects");
                }
                await Eventually(()=>b.ActiveSessions==0,"impossible ACK released session");
            }

            // Pinned certificate, forged Hello identity: exact protocol error, then EOF.
            var (rawClient, raw) = await Raw(a, port, "clipshelf-sync/1");
            using (rawClient) using (raw)
            {
                await Wire.WriteAsync(raw, ProtocolCodec.Encode(new HelloMessage(Guid.NewGuid(),DateTimeOffset.UtcNow,Guid.NewGuid(),"forged","1",[1],["text"])),ProtocolConstants.MaxFrameBytes,default);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                _ = ProtocolCodec.Decode(await Wire.ReadAsync(raw,ProtocolConstants.MaxFrameBytes,timeout.Token));
                var error = ProtocolCodec.Decode(await Wire.ReadAsync(raw,ProtocolConstants.MaxFrameBytes,timeout.Token));
                Check(error is ErrorMessage { Code: "invalid_device_id" }, "forged Hello returns invalid_device_id");
                await Rejects(async () => { _ = await Wire.ReadAsync(raw,ProtocolConstants.MaxFrameBytes,timeout.Token); }, "forged Hello connection closed");
            }

            await using var stranger = Node("stranger");
            // Pair mode is still closed after restart: TLS must reject an unpaired certificate.
            await Rejects(async () => { var (c,s) = await Raw(stranger, port, "clipshelf-sync/1"); using(c) using(s) { _ = await Wire.ReadAsync(s,4096,default); } }, "unpaired sync fingerprint rejected without application data");
            await Rejects(async () => { var (c,s) = await Raw(stranger,port,"clipshelf-pair/1"); using(c) using(s) { _=await Wire.ReadAsync(s,4096,default); } }, "closed pairing window rejects unknown self-signed pairing certificate");
            b.OpenPairingWindow();
            Check(b.PairingRemaining>TimeSpan.FromMinutes(4),"pairing countdown follows active monotonic five minute window");
            for (int i = 0; i < 3; i++)
            {
                var protocol = i==0 ? SslProtocols.Tls12 : SslProtocols.Tls13;
                var (c,s) = await Raw(stranger,port,"clipshelf-pair/1",protocol);
                Check(s.SslProtocol==protocol,"unknown certificate accepted inside pairing window over "+protocol);
                using(c) using(s)
                {
                    await SendPair(s,new {type="pair-commit",pairingVersion=1,deviceId=stranger.Identity.DeviceId.ToString("D"),deviceName="test",commitment=new string('0',64)});
                    Check((await ReadPair(s)).GetProperty("type").GetString()=="pair-nonce", "commit precedes responder nonce " + i);
                    await SendPair(s,new {type="pair-reveal",nonce=new string('1',64)});
                    Check((await ReadPair(s)).GetProperty("type").GetString()=="pair-abort", "commitment mismatch abort " + i);
                    await Rejects(async () => { _ = await Wire.ReadAsync(s,4096,default); }, "commitment mismatch closes connection " + i);
                }
            }
            await Eventually(() => !b.PairingEnabled, "three failures close pairing window");
            Check(b.PairedDevices.All(p=>p.DeviceId!=stranger.Identity.DeviceId), "failed pairing never persists pin");
        }
        finally { await b.DisposeAsync(); if (listening is not null) await listening; }
    }

    // Atomic rollback and restart sequence safety, using the same production store/codec/sequence rules.
    string storeDir = Path.Combine(temp,"store");
    Guid storeId;
    using (var store = new StateStore(storeDir))
    {
        storeId = store.DeviceId;
        var first = store.Queue("first");
        Check(first.Sequence == 1,"first sequence");
        store.BeforeReplaceForTest = () => throw new IOException("injected disk failure");
        await Rejects(() => { store.Queue("not committed"); return Task.CompletedTask; },"atomic replace failure propagates");
        store.BeforeReplaceForTest = null;
        Check(store.Queue("second").Sequence == 2,"failed write rolls back memory and sequence");
        Guid origin = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        TextEventMessage Event(ulong seq) => new(Guid.NewGuid(),now,Guid.NewGuid(),origin,seq,now,ContentHash.Compute("data"),"data");
        var two = Event(2); var one = Event(1);
        store.Receive(two); Check(store.Inbound(origin)==0,"gap does not advance ACK");
        Check(store.ShouldImport(one) && !store.ShouldImport(two),"ShouldImport allows missing gap sequence and skips duplicate");
        store.Receive(one); Check(store.Inbound(origin)==2,"filled gap advances continuous ACK");
        Check(!store.ShouldImport(one) && !store.Receive(two),"same event deduplicated");
        bool bomRejected = false;
        try { TransportControl.Decode(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}' }); }
        catch (ProtocolException error) when (error.Code == "invalid_message") { bomRejected = true; }
        Check(bomRejected, "UTF-8 BOM frame rejected with protocol error");
        bool badJsonRejected = false;
        try { TransportControl.Decode(System.Text.Encoding.UTF8.GetBytes("{not-json")); }
        catch (ProtocolException error) when (error.Code == "invalid_message") { badJsonRejected = true; }
        Check(badJsonRejected, "malformed JSON frame rejected with protocol error");
        var four=Event(4); store.Receive(four);
        Check(store.AdvanceFloor(origin,3) && store.Inbound(origin)==4,"floor merges already received continuous suffix");
        Check(!store.AdvanceFloor(origin,2),"stale floor ignored without watermark change");
        await Rejects(() => { store.Receive(two with {ContentHash=ContentHash.Compute("other"),Text="other"}); return Task.CompletedTask; },"conflicting event rejected");
        for(int i=0;i<505;i++) store.Queue("bounded");
        Check(store.Pending(0).Length==500,"outbox bounded at 500");
        Check(store.Outbox(0).Floor==7,"retained outbox computes sequence floor");
        Check(store.Outbox(507,0).Floor==7,"live eviction notifies even when events were already written but unacknowledged");
        Check(store.Outbox(507,0,7).Floor is null,"same floor not repeatedly emitted");
        using var key = new System.Security.Cryptography.ECDsaCng(System.Security.Cryptography.CngKey.Open("ClipShelf.SyncTransport.v1." + keyIds[0].ToString("D")));
        bool nonexportable=false;
        try { key.ExportPkcs8PrivateKey(); } catch(System.Security.Cryptography.CryptographicException) { nonexportable=true; }
        Check(nonexportable,"private key export actually rejected");
    }
    using (var store = new StateStore(storeDir))
    {
        Check(store.DeviceId==storeId,"state identity retained");
        Check(store.Queue("after restart").Sequence==508,"restart never reuses issued sequence");
    }
    string storeFile=Path.Combine(storeDir,"sync-state.json");
    var aged=JsonSerializer.Deserialize<StoredState>(File.ReadAllBytes(storeFile))!;
    foreach(Guid id in aged.QueuedAtUtc.Keys.ToArray()) aged.QueuedAtUtc[id]=DateTimeOffset.UtcNow.AddDays(-8);
    File.WriteAllBytes(storeFile,JsonSerializer.SerializeToUtf8Bytes(aged));
    using(var expired=new StateStore(storeDir))
    {
        var batch=expired.Outbox(0);
        Check(batch.Events.Length==0 && batch.Floor==508,"seven-day expiry with empty outbox emits last-issued sequence floor");
        Check(expired.Queue("after expiration").Sequence==509,"expiration does not recycle sequence");
    }

    using(var pairingFloor=new StateStore(Path.Combine(temp,"pairing-floor")))
    {
        pairingFloor.Queue("older event for an existing peer");
        Guid newPeer=Guid.NewGuid();
        pairingFloor.Pair(new(newPeer,"new peer",new string('a',64),DateTimeOffset.UtcNow));
        pairingFloor.Queue("newly captured after pairing");
        var batch=pairingFloor.Outbox(0,peer:newPeer);
        Check(batch.Floor==1 && batch.Events.Length==1 && ((TextEventMessage)ProtocolCodec.Decode(batch.Events[0])).Sequence==2,"new peer gets post-pair captures only with a sequence floor");
    }

    string boundedDir=Path.Combine(temp,"bounded"); Directory.CreateDirectory(boundedDir);
    Guid boundedOrigin=Guid.NewGuid();
    var seed=new StoredState();
    seed.InboundWatermarks[boundedOrigin]=8192;
    for(ulong n=1;n<=8192;n++) seed.SeenEvents.Add(new(boundedOrigin,n,Guid.NewGuid(),ContentHash.Compute("received")));
    File.WriteAllBytes(Path.Combine(boundedDir,"sync-state.json"),JsonSerializer.SerializeToUtf8Bytes(seed));
    using(var bounded=new StateStore(boundedDir))
    {
        var now=DateTimeOffset.UtcNow;
        bounded.Receive(new TextEventMessage(Guid.NewGuid(),now,Guid.NewGuid(),boundedOrigin,8193,now,ContentHash.Compute("never retain this text"),"never retain this text"));
    }
    var boundedState=JsonSerializer.Deserialize<StoredState>(File.ReadAllBytes(Path.Combine(boundedDir,"sync-state.json")))!;
    Check(boundedState.SeenEvents.Count==4096,"draft-3 metadata retention bounded at 4096 and exceeds 2000 IDs");
    Check(!File.ReadAllText(Path.Combine(boundedDir,"sync-state.json")).Contains("never retain this text"),"bounded inbound checkpoint contains no plaintext payload");
    Check(new FileInfo(Path.Combine(boundedDir,"sync-state.json")).Length<StateStore.MaxStateBytes,"state file below explicit byte cap");

    for(int i=0;i<12;i++) Check(TransportNode.ReconnectDelay(i).TotalSeconds is > 0 and <=60,"bounded reconnect jitter " + i);
    await Draft3Tests.Run(temp,keyIds,Check);
    await ImageSyncTests.Run(Node, Check, Eventually, temp);
    await using(var cliPeer=Node("CLI-peer"))
        await CliSmoke.Run(cliPeer,Path.Combine(temp,"CLI-client"),keyIds,Check);
    Console.WriteLine($"ALL {passed} CHECKS PASSED");
    return 0;
}
catch(Exception e) { Console.Error.WriteLine(e); return 1; }
finally
{
    // Delete only keys allocated by this test run, never product or CLI keys.
    foreach(Guid id in keyIds.Distinct())
    {
        string name="ClipShelf.SyncTransport.v1." + id.ToString("D");
        if(System.Security.Cryptography.CngKey.Exists(name))
            using(var key=System.Security.Cryptography.CngKey.Open(name)) key.Delete();
    }
    Directory.Delete(temp,true);
}
