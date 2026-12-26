using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ClipShelf.SyncTransport;

namespace ClipShelf;

/// <summary>
/// Exchanges text and images with an iPhone through one Shortcut: a tiny HTTP endpoint on the local network.
/// Created only when enabled. Shortcuts cannot present or pin certificates, so the traffic is plain
/// HTTP guarded by a random token; the settings page says so.
/// </summary>
internal sealed class PhoneLinkService : IAsyncDisposable
{
    internal const int MaxTextLength = 200_000;
    private const int MaxHeaderBytes = 16 * 1024, MaxBodyBytes = 2 * 1024 * 1024, MaxImageBytes = 48 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10), ImageTimeout = TimeSpan.FromSeconds(60);
    private readonly HistoryStore store;
    private readonly Dispatcher dispatcher;
    private readonly SemaphoreSlim changes = new(1), exchange = new(1), connections = new(8);
    private CancellationTokenSource? running;
    private TcpListener? listener;
    private Task accepting = Task.CompletedTask;
    private PhoneLinkFile? file;
    private int currentPort;
    private static readonly TimeSpan FetchTime = TimeSpan.FromSeconds(20);
    private PcCopy? pending;
    private PhoneHandover? handover;
    private string? requestedShot;
    private bool textJustReceived, phoneTakesImages;

    internal PhoneLinkService(HistoryStore store, Dispatcher dispatcher) { this.store = store; this.dispatcher = dispatcher; }

    internal event Action? Changed;
    internal event Action? HistoryImporting;
    internal event Action? HistoryImported;
    internal Func<string, CancellationToken, Task<bool>>? WriteClipboardAsync { get; set; }
    internal Func<byte[], CancellationToken, Task<bool>>? WriteImageAsync { get; set; }
    internal string Status { get; private set; } = "手机互传已关闭";
    internal bool Running => listener is not null;
    internal int Port => (listener?.LocalEndpoint as IPEndPoint)?.Port ?? 0;
    /// <summary>Whether a phone has exchanged text since the current address was issued.</summary>
    internal bool PhoneSeen => file is { } saved && (saved.Known ?? saved.LastShot ?? saved.ClipImage) is not null;
    internal string FilePath => Path.Combine(store.DirectoryPath, "phone-link.json");
    /// <summary>The address the phone scans; null while stopped or without a LAN address.</summary>
    internal string? SetupAddress => Running && file is { } saved && LanAddress() is { } ip ? $"http://{ip}:{Port}/c/{saved.Token}" : null;

    private void SetStatus(string text)
    {
        Status = text;
        if (!dispatcher.HasShutdownStarted) _ = dispatcher.InvokeAsync(() => Changed?.Invoke(), DispatcherPriority.Background);
    }

    internal async Task ApplyAsync()
    {
        await changes.WaitAsync().ConfigureAwait(false);
        try
        {
            if (store.Settings.PhoneLinkEnabled && Running && currentPort == store.Settings.PhoneLinkPort) return;
            await StopCore().ConfigureAwait(false);
            if (!store.Settings.PhoneLinkEnabled) { SetStatus("手机互传已关闭"); return; }
            try
            {
                file = PhoneLinkFile.Load(FilePath);
                currentPort = store.Settings.PhoneLinkPort;
                var next = new TcpListener(IPAddress.Any, currentPort);
                next.Start(16);
                listener = next; running = new CancellationTokenSource();
                accepting = AcceptAsync(next, running.Token);
                SetStatus("等待手机连接");
            }
            catch (Exception error) when (error is SocketException or IOException or UnauthorizedAccessException)
            {
                await StopCore().ConfigureAwait(false);
                SetStatus(error is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                    ? "端口已被占用，请换一个端口" : "手机互传未能启动（" + error.GetType().Name + "）");
            }
        }
        finally { changes.Release(); }
    }

    private async Task StopCore()
    {
        running?.Cancel(); listener?.Stop(); listener = null;
        await accepting.ConfigureAwait(false);
        running?.Dispose(); running = null; accepting = Task.CompletedTask;
    }

    /// <summary>Issues a new token, so every phone set up before stops working.</summary>
    internal async Task ResetTokenAsync()
    {
        await exchange.WaitAsync().ConfigureAwait(false);
        try
        {
            var next = new PhoneLinkFile();
            next.Save(FilePath);
            file = next; pending = null; handover = null;
        }
        finally { exchange.Release(); }
        SetStatus("已更换连接地址，请在手机上重新设置");
    }

    /// <summary>A new local copy. Text received from the phone never comes through here.</summary>
    internal Task ClipboardStoredAsync(ClipItem item, string? foregroundApp)
    {
        if (!Running || item.Kind != ClipKind.Text || string.IsNullOrWhiteSpace(item.Text) || item.Text.Length > MaxTextLength) return Task.CompletedTask;
        if (SyncContentFilter.TextBlockedReason(item.Text, foregroundApp, Filter) is null) Volatile.Write(ref pending, PcCopy.FromText(item.Text));
        return Task.CompletedTask;
    }

    internal Task ClipboardImageStoredAsync(ClipItem item, byte[] png, string? foregroundApp)
    {
        if (Running && !AppExcluded(foregroundApp)) Volatile.Write(ref pending, PcCopy.FromImages([PhoneImage.FromPng(png)]));
        return Task.CompletedTask;
    }

    /// <summary>Copied files: only the images among them can go to the phone.</summary>
    internal async Task ClipboardFilesStoredAsync(IReadOnlyList<string> paths, string? foregroundApp)
    {
        if (!Running || AppExcluded(foregroundApp)) return;
        var images = await Task.Run(() => paths.Select(PhoneImage.FromFile).OfType<PhoneImage>().Take(PhoneImage.MaximumCount).ToArray());
        if (images.Length > 0) Volatile.Write(ref pending, PcCopy.FromImages(images));
    }

    private bool AppExcluded(string? foregroundApp) => SyncContentFilter.TextBlockedReason("image", foregroundApp, Filter) is not null;

    private SyncFilterSettings Filter => new(true, false, store.Settings.SyncSkipSensitive, store.Settings.SyncSkipNumericCodes,
        store.Settings.SyncExcludedApps ?? new List<string>(SyncContentFilter.DefaultExcludedApps));

    /// <summary>What the phone reported. Shortcuts from before image support never send SendsImages.</summary>
    internal sealed record Report(string? Text, bool HasItems, bool SendsImages = false, string? Type = null, string? Shot = null, bool TakesImages = false);
    /// <summary>The text to put on the phone's clipboard, and the images the phone should send next.</summary>
    internal sealed record Answer(string? Text, bool Screenshot = false, bool ClipboardImage = false, PcCopy? Images = null);

    /// <summary>One trigger on the phone.</summary>
    internal async Task<Answer> ExchangeAsync(Report report, CancellationToken ct)
    {
        bool screenshot = false; phoneTakesImages = report.TakesImages;
        if (report.SendsImages)
        {
            screenshot = PhoneExchange.WantsScreenshot(report.Shot, file?.LastShot, DateTimeOffset.Now);
            requestedShot = screenshot ? report.Shot : null; textJustReceived = false;
            // Whether the image is new is only known once it arrives, so the clipboard state and pending PC text wait for it.
            if (PhoneExchange.IsClipboardImage(report.Type, report.Text, report.HasItems)) return new(null, screenshot, true);
        }
        return await ExchangeTextAsync(report.Text, report.HasItems, ct).ConfigureAwait(false) with { Screenshot = screenshot };
    }

    /// <summary>The PC copy this phone can take now. Images it was told about but never fetched are offered again.</summary>
    private PcCopy? Offer(PhoneLinkFile saved)
    {
        if (handover is { Left.Count: > 0 } missed && DateTime.UtcNow - missed.Announced > FetchTime)
        {
            handover = null;
            if (!missed.Copy.Album && saved.Known == PhoneExchange.NonText) { saved.Known = missed.Known; saved.DeliveredOver = missed.DeliveredOver; saved.DeliveredImage = missed.DeliveredImage; }
            Interlocked.CompareExchange(ref pending, missed.Copy with { Images = missed.Copy.Images.Where(image => missed.Left.Contains(image.Name)).ToArray() }, null);
        }
        var offered = Volatile.Read(ref pending);
        return offered is { Images.Count: > 0 } && !phoneTakesImages ? null : offered;
    }

    /// <summary>Announces images. A single one replaces the phone's clipboard; an album leaves it alone.</summary>
    private void HandOver(PhoneLinkFile saved, PcCopy copy)
    {
        handover = new(copy, saved.Known, saved.DeliveredOver, saved.DeliveredImage);
        if (copy.Album) return;
        string? signature = null;
        try { signature = PhoneImage.Signature(copy.Images[0].Read()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        saved.DeliveredOver = saved.Known; saved.Known = PhoneExchange.NonText; saved.DeliveredImage = signature;
    }

    private void Fetched(PhoneHandover from, string name)
    {
        bool done; lock (from) done = from.Left.Remove(name) && from.Left.Count == 0;
        if (done) SetStatus($"{DateTime.Now:HH:mm} 已发送 {from.Copy.Images.Count} 张图片到手机");
    }

    private async Task<Answer> ExchangeTextAsync(string? reported, bool hasNonText, CancellationToken ct)
    {
        await exchange.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = file ?? throw new InvalidOperationException("Phone link is not running.");
            var offered = Offer(saved);
            // An album does not touch the phone's clipboard, so a new copy there is no conflict.
            var decision = PhoneExchange.Decide(new(saved.Known, saved.DeliveredOver), reported, hasNonText, offered is { Album: false } ? offered.Key : null);
            bool blocked = false;
            if (decision.Action == PhoneAction.Import)
            {
                blocked = SyncContentFilter.TextBlockedReason(decision.Text!, null, Filter) is not null;
                // The state moves on only after the text is on disk, so a failed import is offered again.
                if (!blocked) { await ImportAsync(decision.Text!, ct).ConfigureAwait(false); textJustReceived = true; }
            }
            bool images = offered is { Album: true } || decision.Action == PhoneAction.Deliver && offered!.Text is null;
            if (images && !offered!.Album) HandOver(saved, offered);
            else
            {
                saved.Known = decision.Next.Known; saved.DeliveredOver = decision.Next.DeliveredOver;
                if (images) HandOver(saved, offered!);
            }
            saved.Save(FilePath);
            // A copy made on the PC while this exchange ran stays pending for the next trigger.
            if (offered is not null) Interlocked.CompareExchange(ref pending, null, offered);
            string time = DateTime.Now.ToString("HH:mm");
            SetStatus(decision.Action switch
            {
                PhoneAction.Import when blocked => $"{time} 已跳过疑似敏感内容",
                PhoneAction.Import => $"{time} 已收到手机文本",
                _ when images => $"{time} 正在发送 {offered!.Images.Count} 张图片到手机",
                _ when !phoneTakesImages && Volatile.Read(ref pending) is { Images.Count: > 0 } => $"{time} 手机上的快捷指令需要更新才能接收图片",
                PhoneAction.Deliver => $"{time} 已发送到手机",
                _ => $"{time} 手机已连接，没有新内容"
            });
            return new(decision.Action == PhoneAction.Deliver && !images ? decision.Text : null, Images: images ? offered : null);
        }
        finally { exchange.Release(); }
    }

    /// <summary>One image from the phone. Answers with the PC copy when its clipboard still holds an image exchanged before.</summary>
    internal async Task<Answer> ReceiveImageAsync(byte[] bytes, string source, CancellationToken ct)
    {
        byte[] png = await Task.Run(() =>
        {
            var image = NativeClipboard.DecodeImage(bytes);
            // The stored PNG has no orientation tag.
            image = TextImagePreviewService.ApplyExifOrientation(image, TextImagePreviewService.ReadExifOrientation(image.Metadata as System.Windows.Media.Imaging.BitmapMetadata));
            return NativeClipboard.IsDecodablePng(bytes) ? bytes : NativeClipboard.EncodePng(image);
        }, ct).ConfigureAwait(false);
        await exchange.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = file ?? throw new InvalidOperationException("Phone link is not running.");
            bool clipboard = source == "clipboard", unchanged = false;
            var offered = clipboard ? Offer(saved) : null; PcCopy? answer = null;
            string hash = Convert.ToHexString(SHA256.HashData(png)), time = DateTime.Now.ToString("HH:mm");
            bool same = clipboard && (hash == saved.ClipImage || saved.DeliveredImage is not null && PhoneImage.Matches(PhoneImage.Signature(png), saved.DeliveredImage));
            if (same && (saved.Known == PhoneExchange.NonText || saved.DeliveredOver == PhoneExchange.NonText))
            {
                unchanged = true;
                bool lost = saved.Known != PhoneExchange.NonText;
                saved.Known = PhoneExchange.NonText; saved.DeliveredOver = null;
                if (!lost && offered is not null)
                {
                    answer = offered;
                    if (offered.Text is null) HandOver(saved, offered);
                    else { saved.Known = PhoneExchange.Hash(offered.Text); saved.DeliveredOver = PhoneExchange.NonText; }
                }
            }
            else
            {
                // Text copied on the phone after the screenshot stays on the PC clipboard.
                await ImportImageAsync(png, source == "screenshot" ? "iPhone 截图" : "iPhone 图片", !(source == "screenshot" && textJustReceived), ct).ConfigureAwait(false);
                if (clipboard) { saved.ClipImage = hash; saved.DeliveredImage = null; saved.Known = PhoneExchange.NonText; saved.DeliveredOver = null; }
                if (source == "screenshot" && requestedShot is { } shot) { saved.LastShot = shot; requestedShot = null; }
                if (offered is { Album: true }) { answer = offered; HandOver(saved, offered); }
            }
            saved.Save(FilePath);
            if (offered is not null) Interlocked.CompareExchange(ref pending, null, offered);
            SetStatus(answer is { Images.Count: > 0 } ? $"{time} 正在发送 {answer.Images.Count} 张图片到手机" : answer is not null ? $"{time} 已发送到手机" : unchanged ? $"{time} 手机已连接，没有新内容" : $"{time} 已收到手机图片");
            return new(answer?.Text, Images: answer is { Images.Count: > 0 } ? answer : null);
        }
        finally { exchange.Release(); }
    }

    private Task ImportImageAsync(byte[] png, string title, bool writeClipboard, CancellationToken ct) => dispatcher.InvokeAsync(async () =>
    {
        HistoryImporting?.Invoke();
        var item = new ClipItem { Id = Guid.NewGuid(), Kind = ClipKind.Image, Title = title, CreatedAt = DateTimeOffset.Now, SyncSourceDeviceName = "iPhone" };
        string path = item.ImagePath = store.ImagePathFor(item.Id);
        await Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path + ".tmp", png); File.Move(path + ".tmp", path, true); }, ct);
        store.Add(item);
        if (!await store.FlushAsync()) throw new IOException("Phone image could not be persisted.");
        HistoryImported?.Invoke();
        if (writeClipboard && store.Settings.PhoneLinkWriteClipboard && WriteImageAsync is { } write) await write(png, ct);
    }, DispatcherPriority.Normal, ct).Task.Unwrap();

    private Task ImportAsync(string text, CancellationToken ct) => dispatcher.InvokeAsync(async () =>
    {
        HistoryImporting?.Invoke();
        store.Add(new ClipItem { Kind = ClipKind.Text, Text = text, Title = text.Trim(), CreatedAt = DateTimeOffset.Now, SyncSourceDeviceName = "iPhone" });
        if (!await store.FlushAsync()) throw new IOException("Phone text could not be persisted.");
        HistoryImported?.Invoke();
        if (store.Settings.PhoneLinkWriteClipboard && WriteClipboardAsync is { } write) await write(text, ct);
    }, DispatcherPriority.Normal, ct).Task.Unwrap();

    private async Task AcceptAsync(TcpListener active, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await active.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (ct.IsCancellationRequested) return; await Task.Delay(200, CancellationToken.None).ConfigureAwait(false); continue; }
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IsLocal(remote.Address) || !connections.Wait(0, CancellationToken.None)) { client.Dispose(); continue; }
            _ = ServeAsync(client, ct);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestTimeout);
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var reply = await RespondAsync(stream, (IPEndPoint)client.Client.LocalEndPoint!, limit, limit.Token).ConfigureAwait(false);
                string head = $"HTTP/1.1 {reply.Status}\r\nContent-Type: {reply.Type}\r\nContent-Length: {reply.Body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n{reply.Extra}Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), limit.Token).ConfigureAwait(false);
                await stream.WriteAsync(reply.Body, limit.Token).ConfigureAwait(false);
                reply.Sent?.Invoke();
                // Closing with unread input resets the connection, and the phone could lose the reply to a refused body.
                client.Client.Shutdown(SocketShutdown.Send);
                byte[] rest = new byte[16 * 1024];
                for (int drained = 0, count; drained < 4 * MaxBodyBytes && (count = await stream.ReadAsync(rest, limit.Token).ConfigureAwait(false)) > 0; drained += count) { }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally { connections.Release(); }
    }

    private sealed record Reply(string Status, string Type, byte[] Body, string Extra = "", Action? Sent = null);
    private static Reply Plain(string status, string text, string extra = "") => new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text), extra);

    private async Task<Reply> RespondAsync(NetworkStream stream, IPEndPoint local, CancellationTokenSource limit, CancellationToken ct)
    {
        byte[] buffer = new byte[MaxHeaderBytes];
        int read = 0, headerEnd;
        while ((headerEnd = buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (read == buffer.Length) return Plain("431 Request Header Fields Too Large", "");
            int count = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (count == 0) return Plain("400 Bad Request", "");
            read += count;
        }
        string[] lines = Encoding.ASCII.GetString(buffer, 0, headerEnd).Split("\r\n");
        string[] request = lines[0].Split(' ');
        if (request.Length != 3) return Plain("400 Bad Request", "");
        string method = request[0], path = request[1];
        // Lets the setup page find out whether the phone can resolve this PC by name. Reveals nothing else.
        if (method == "GET" && path == "/ping") return Plain("200 OK", "ok", "Access-Control-Allow-Origin: *\r\n");
        if (!Authorized(path, out string rest)) return Plain("404 Not Found", "");
        if (method == "GET" && rest == "") return new("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PhoneSetupPage.Html(local.Address.ToString(), Port, HostName, file!.Token, File.Exists(ShortcutPath))));
        if (method == "GET" && rest == "/ClipShelf.shortcut" && File.Exists(ShortcutPath))
            return new("200 OK", "application/octet-stream", await File.ReadAllBytesAsync(ShortcutPath, ct).ConfigureAwait(false), "Content-Disposition: attachment; filename=\"ClipShelf.shortcut\"\r\n");
        if (method == "GET" && rest.StartsWith("/out/", StringComparison.Ordinal))
        {
            if (handover is not { } from || from.Copy.Images.FirstOrDefault(image => image.Name == rest[5..]) is not { } image) return Plain("404 Not Found", "");
            limit.CancelAfter(ImageTimeout);
            try { return new("200 OK", image.ContentType, await Task.Run(image.Read, ct).ConfigureAwait(false), Sent: () => Fetched(from, image.Name)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or FormatException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { SetStatus("电脑图片未能读取（" + error.GetType().Name + "）"); return Plain("404 Not Found", ""); }
        }
        string? source = rest switch { "/image?from=share" => "share", "/image?from=screenshot" => "screenshot", "/image?from=clipboard" => "clipboard", _ => null };
        if (method != "POST" || rest != "" && source is null) return Plain("405 Method Not Allowed", "");

        string? Header(string name) => lines.Skip(1).Where(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)).Select(line => line[(name.Length + 1)..].Trim()).FirstOrDefault();
        int max = source is null ? MaxBodyBytes : MaxImageBytes;
        if (source is not null) limit.CancelAfter(ImageTimeout);
        bool chunked = Header("Transfer-Encoding")?.EndsWith("chunked", StringComparison.OrdinalIgnoreCase) == true;
        int length = 0;
        if (!chunked && (!int.TryParse(Header("Content-Length"), out length) || length < 0)) return Plain("411 Length Required", "");
        if (length > max) return Plain("413 Content Too Large", "");
        if (string.Equals(Header("Expect"), "100-continue", StringComparison.OrdinalIgnoreCase)) await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
        var early = buffer.AsMemory(headerEnd + 4, read - headerEnd - 4);
        byte[]? body = chunked ? await ReadChunkedAsync(stream, early, max, ct).ConfigureAwait(false) : new byte[length];
        if (body is null) return Plain("413 Content Too Large", "");
        if (!chunked)
        {
            int have = Math.Min(length, early.Length);
            early[..have].CopyTo(body);
            await stream.ReadExactlyAsync(body.AsMemory(have), ct).ConfigureAwait(false);
        }
        if (source is not null)
        {
            // Always valid JSON: the Shortcut reads "text" from this reply too.
            try { return Payload(await ReceiveImageAsync(body, source, ct).ConfigureAwait(false)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or FormatException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { SetStatus("手机图片未能保存（" + error.GetType().Name + "）"); return Json(new()); }
        }
        Report report;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return Plain("400 Bad Request", "");
            string? Text(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            report = new(Text("text"), json.RootElement.TryGetProperty("count", out var count) && count.ToString().Trim() is not ("" or "0"),
                json.RootElement.TryGetProperty("shot", out _), Text("type"), Text("shot")?.Trim(), int.TryParse(Text("v"), out int version) && version >= 3);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return Plain("400 Bad Request", ""); }
        if (report.Text?.Length > MaxTextLength) return Plain("413 Content Too Large", "");
        Answer answer;
        try { answer = await ExchangeAsync(report, ct).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { SetStatus("手机文本未能保存（" + error.GetType().Name + "）"); return Plain("500 Internal Server Error", ""); }
        return Payload(answer);

        Reply Payload(Answer result)
        {
            var payload = new Dictionary<string, object>();
            if (result.Text is not null) payload["text"] = result.Text;
            if (result.Screenshot) payload["screenshot"] = "1";
            if (result.ClipboardImage) payload["image"] = "1";
            if (result.Images is { } copy)
            {
                // The phone fetches over the address it already reaches this PC by.
                string host = Header("Host") is { } named && System.Text.RegularExpressions.Regex.IsMatch(named, @"^[A-Za-z0-9.\-]+(:\d{1,5})?$") ? named : $"{local.Address}:{Port}";
                string[] links = copy.Images.Select(image => $"http://{host}/c/{file!.Token}/out/{image.Name}").ToArray();
                if (copy.Album) { payload["album"] = links; payload["notice"] = $"{links.Length} 张电脑图片已存入相册"; }
                else payload["clip"] = links[0];
            }
            return Json(payload);
        }
    }

    private static Reply Json(Dictionary<string, object> payload) => new("200 OK", "application/json; charset=utf-8",
        JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    /// <summary>iOS may stream a file body without announcing its length. Returns null when it exceeds the limit.</summary>
    private static async Task<byte[]?> ReadChunkedAsync(Stream stream, ReadOnlyMemory<byte> early, int max, CancellationToken ct)
    {
        byte[] block = new byte[64 * 1024]; int at = 0, end = early.Length;
        early.CopyTo(block);
        using var body = new MemoryStream();
        async Task FillAsync()
        {
            if (at < end) return;
            at = 0; end = await stream.ReadAsync(block, ct).ConfigureAwait(false);
            if (end == 0) throw new EndOfStreamException();
        }
        async Task<string> LineAsync()
        {
            var line = new StringBuilder();
            while (true)
            {
                await FillAsync().ConfigureAwait(false);
                char next = (char)block[at++];
                if (next == '\n') return line.ToString().TrimEnd('\r');
                if (line.Append(next).Length > 1024) throw new IOException("Chunk header too long.");
            }
        }
        while (true)
        {
            if (!int.TryParse((await LineAsync().ConfigureAwait(false)).Split(';')[0].Trim(), System.Globalization.NumberStyles.AllowHexSpecifier, null, out int size) || size < 0) throw new IOException("Bad chunk size.");
            if (size == 0) { while (await LineAsync().ConfigureAwait(false) != "") { } return body.ToArray(); }
            if (size > max - body.Length) return null;
            while (size > 0)
            {
                await FillAsync().ConfigureAwait(false);
                int count = Math.Min(size, end - at);
                body.Write(block, at, count); at += count; size -= count;
            }
            await LineAsync().ConfigureAwait(false);
        }
    }

    private bool Authorized(string path, out string rest)
    {
        rest = "";
        if (file is not { } saved || !path.StartsWith("/c/", StringComparison.Ordinal) || path.Length < 35) return false;
        rest = path[35..];
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(path[3..35]), Encoding.ASCII.GetBytes(saved.Token));
    }

    /// <summary>
    /// The signed Shortcut offered by the setup page: one placed in the data folder, else the bundled one.
    /// Signing needs a Mac once per release, never for the user. Without a file the page shows the manual steps.
    /// </summary>
    internal string ShortcutPath
    {
        get
        {
            string own = Path.Combine(store.DirectoryPath, "ClipShelf.shortcut");
            return File.Exists(own) ? own : Path.Combine(AppContext.BaseDirectory, "Assets", "ClipShelf.shortcut");
        }
    }
    private static string HostName => Dns.GetHostName().ToLowerInvariant() + ".local";

    internal static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254;
    }

    /// <summary>The physical adapter with a gateway, ahead of virtual switches and VPN tunnels.</summary>
    private static IPAddress? LanAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => (Adapter: n, Properties: n.GetIPProperties()))
                .OrderByDescending(n => n.Properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .ThenByDescending(n => n.Adapter.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
                .SelectMany(n => n.Properties.UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && IsLocal(a) && !IPAddress.IsLoopback(a) && a.GetAddressBytes()[0] != 169);
        }
        catch (NetworkInformationException) { return null; }
    }

    internal void CancelForExit() { try { running?.Cancel(); } catch (ObjectDisposedException) { } }

    public async ValueTask DisposeAsync()
    {
        await changes.WaitAsync().ConfigureAwait(false);
        try { await StopCore().ConfigureAwait(false); }
        finally { changes.Release(); }
    }
}
