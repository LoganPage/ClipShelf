using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>Run through tests/run-isolated-windows-tests.py: it copies to the clipboard.</summary>
internal static class PhoneLinkTests
{
    internal static async Task RunAsync(string directory)
    {
        directory = Path.GetFullPath(directory); Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checks = new List<string>(); string? error = null; MainWindow? view = null;
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        async Task Until(Func<bool> test, string name)
        {
            for (int i = 0; i < 400 && !test(); i++) await Task.Delay(20);
            Check(test(), name);
        }
        try
        {
            Decisions(Check);
            string root = Path.Combine(directory, "isolated-" + Guid.NewGuid().ToString("N"));
            var store = new HistoryStore(root, deferredPersistence: true);
            store.Settings.WatchScreenshots = false; store.Settings.LaunchAtLogin = false; store.Settings.PhoneLinkPort = FreePort();
            view = new MainWindow(store, demo: true) { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, SuppressApplicationShutdownForDiagnostics = true };
            view.Show(); await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            view.ConnectIntegration(manageStartup: false);
            await view.ApplyPhoneLinkAsync();
            Check(view.PhoneLink is null && !File.Exists(Path.Combine(root, "phone-link.json")), "Disabled by default: no service, token or socket");

            store.Settings.PhoneLinkEnabled = true; await view.ApplyPhoneLinkAsync();
            var link = view.PhoneLink!;
            store.SaveSettings(); await store.FlushAsync(); var restarted = new HistoryStore(root).Settings;
            Check(restarted.PhoneLinkEnabled && restarted.PhoneLinkPort == store.Settings.PhoneLinkPort, "The phone link stays on after a restart");
            Check(link.Running && link.Port == store.Settings.PhoneLinkPort, "Enabling starts the listener");
            string Token() => JsonDocument.Parse(File.ReadAllText(link.FilePath)).RootElement.GetProperty("Token").GetString()!;
            string Url() => $"http://127.0.0.1:{link.Port}/c/{Token()}";
            using var http = new HttpClient();
            async Task<string?> Send(string? text, object count)
            {
                using var reply = await http.PostAsync(Url(), new StringContent(JsonSerializer.Serialize(new { text, count }), Encoding.UTF8, "application/json"));
                if (reply.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("HTTP " + reply.StatusCode);
                using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
                return json.RootElement.TryGetProperty("text", out var value) ? value.GetString() : null;
            }
            async Task CopyOnPc(string text)
            {
                for (int i = 0; ; i++) { try { Clipboard.SetText(text); break; } catch (Exception) when (i < 8) { await Task.Delay(50); } }
                await Until(() => store.Items.Any(item => item.Text == text), "PC copy captured: " + text);
                await Task.Delay(100);
            }

            string phoneText = "手机复制 😀 \"引号\"\n第二行";
            Check(await Send(phoneText, 1) is null, "New phone text is not answered with PC text");
            var received = store.Items.Single(item => item.Text == phoneText);
            Check(received.SyncSourceDeviceName == "iPhone", "Phone text enters history with its source");
            Check(new HistoryStore(root).Items.Any(item => item.Text == phoneText), "Phone text is on disk before the phone gets its answer");
            Check(Clipboard.GetText().Replace("\r\n", "\n") == phoneText, "Phone text reaches the PC clipboard");
            int before = store.Items.Count;
            Check(await Send(phoneText, "1") is null && store.Items.Count == before, "Same phone clipboard again changes nothing and is not echoed");

            await CopyOnPc("电脑复制 A");
            Check(await Send(phoneText, 1) == "电脑复制 A", "PC copy is delivered on the next trigger");
            Check(await Send("电脑复制 A", 1) is null && store.Items.Count(item => item.Text == "电脑复制 A") == 1, "Delivered text does not come back as a phone copy");

            await CopyOnPc("电脑旧内容");
            Check(await Send("手机新内容", 1) is null, "A new phone copy wins over pending PC text");
            Check(await Send("手机新内容", 1) is null, "Older PC text never overwrites it afterwards");

            store.Settings.PhoneLinkWriteClipboard = false;
            await Send("只进历史", 1);
            Check(store.Items.Any(item => item.Text == "只进历史") && Clipboard.GetText() == "手机新内容", "Clipboard writing can be turned off");

            store.Settings.PhoneLinkWriteClipboard = true;
            await ImagesAsync(Check, CopyOnPc, http, Url, store, link);
            await OutgoingImagesAsync(Check, CopyOnPc, http, Url, store, link, root);
            store.Settings.PhoneLinkWriteClipboard = false;

            string secret = "ghp_" + new string('a', 36);
            await Send(secret, 1);
            Check(store.Items.All(item => item.Text != secret), "Sensitive phone text is not stored");
            await CopyOnPc(secret);
            Check(await Send(secret + "x", 1) is null && await Send(secret + "x", 1) is null, "Sensitive PC text is not delivered");

            async Task<HttpStatusCode> Status(HttpMethod method, string url, HttpContent? body = null)
            { using var reply = await http.SendAsync(new HttpRequestMessage(method, url) { Content = body }); return reply.StatusCode; }
            string origin = $"http://127.0.0.1:{link.Port}";
            Check(await Status(HttpMethod.Post, origin + "/c/" + new string('0', 32), new StringContent("{\"text\":\"x\"}")) == HttpStatusCode.NotFound, "Wrong token is refused");
            Check(await Status(HttpMethod.Get, origin + "/") == HttpStatusCode.NotFound, "Root reveals nothing");
            Check(await Status(HttpMethod.Post, Url(), new StringContent("not json")) == HttpStatusCode.BadRequest, "Malformed body is refused");
            Check(await Status(HttpMethod.Post, Url(), new ByteArrayContent(new byte[3 * 1024 * 1024])) is HttpStatusCode.RequestEntityTooLarge, "Oversized body is refused");
            string page = await http.GetStringAsync(Url());
            Check(page.Contains(Url()) && page.Contains("获取剪贴板") && !page.Contains("{{"), "Setup page carries the connection address and steps");
            byte[] bundled = await http.GetByteArrayAsync(Url() + "/ClipShelf.shortcut");
            Check(Encoding.ASCII.GetString(bundled, 0, 4) == "AEA1" && page.Contains("/ClipShelf.shortcut"), "The bundled shortcut is signed and offered without a Mac");
            File.WriteAllText(Path.Combine(root, "ClipShelf.shortcut"), "signed");
            File.WriteAllText(Path.Combine(directory, "page.html"), (await http.GetStringAsync(Url())).Replace(Token(), new string('0', 32)));
            Check((await http.GetStringAsync(Url())).Contains("安装快捷指令") && await http.GetStringAsync(Url() + "/ClipShelf.shortcut") == "signed", "A signed shortcut is offered when present");
            Check(PhoneLinkService.IsLocal(IPAddress.Parse("192.168.8.2")) && !PhoneLinkService.IsLocal(IPAddress.Parse("8.8.8.8")) && !PhoneLinkService.IsLocal(IPAddress.Parse("172.32.0.1")), "Only private addresses are served");

            string old = Url(); await link.ResetTokenAsync();
            Check(await Status(HttpMethod.Get, old) == HttpStatusCode.NotFound && await Status(HttpMethod.Get, Url()) == HttpStatusCode.OK, "A new address revokes the old one");

            var panel = new SettingsPanel(view);
            var names = Names(panel).ToHashSet();
            Check(new[] { "PhoneLinkEnabledToggle", "PhoneLinkWriteClipboardToggle", "PhoneLinkPortInput", "PhoneLinkSetupButton", "PhoneLinkCode" }.All(names.Contains), "Settings page has the phone link controls");
            Check(SettingsPanel.QrImage(old).PixelWidth > 200, "QR code renders");

            // The guide opens by itself for a first-time user (no phone seen since the address changed), then reopens on request.
            view.OpenSettings(); await Task.Delay(700);
            var shown = (SettingsPanel)view.SettingsContent.Content;
            if (RuntimeFeatureSwitches.PanelLayout) { shown.ShowPage("互传与同步"); await Task.Delay(300); }
            T Part<T>(string name) where T : FrameworkElement => Parts(shown).OfType<T>().First(part => part.Name == name);
            var toggle = Part<CheckBox>("PhoneLinkEnabledToggle"); var steps = Part<StackPanel>("PhoneLinkGuide");
            toggle.IsChecked = false; await Until(() => !link.Running, "The settings switch turns the link off");
            if (RuntimeFeatureSwitches.PanelLayout) { await Task.Delay(500); Check(!Part<Button>("PhoneLinkSetupButton").IsVisible && !steps.IsVisible, "With the link off its options are put away"); }
            else
            {
            Part<Button>("PhoneLinkSetupButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(steps.IsVisible && Part<Image>("PhoneLinkCode").Source is null, "The guide can be read while the link is off, without a code");
            Part<Button>("PhoneLinkSetupButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            toggle.IsChecked = true; await Until(() => steps.IsVisible && Part<Image>("PhoneLinkCode").Source is not null, "Turning the link on for the first time opens the guide with its code");
            shown.UpdateLayout();
            Check(Parts(steps).OfType<FrameworkElement>().Where(part => part.IsVisible).All(part => part.TranslatePoint(new Point(part.ActualWidth, 0), shown).X <= shown.ActualWidth + 1), "The guide fits the settings width");
            Check(Parts(steps).OfType<TextBlock>().First(part => (RuntimeFeatureSwitches.PanelLayout || part.FontWeight == FontWeights.SemiBold) && part.Text.Length > 1 && part.Text[0] < '\uE000').Text.Contains("有 Mac"), "The guide tells Mac owners first that the phone needs no setup");
            Capture(steps, Path.Combine(directory, "guide.png"));
            if (RuntimeFeatureSwitches.PanelLayout)
            {
                // Closed again it rolls up like every fold, the port under it comes to rest in that one motion, and the code is gone.
                var head = Part<Button>("PhoneLinkSetupButton"); var input = Part<TextBox>("PhoneLinkPortInput"); await Task.Delay(1300); Check(Parts(head).OfType<TextBlock>().First().FontWeight == FontWeights.SemiBold, "Open, its name is bold as on every level");
                Check(input.IsVisible, "The port is a field to fill in, not something to open"); double Gap() => input.TranslatePoint(new Point(), head).Y; var way = new List<double>(); EventHandler look = (_, _) => way.Add(Gap()); double was = Gap(); System.Windows.Media.CompositionTarget.Rendering += look;
                head.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(1600); System.Windows.Media.CompositionTarget.Rendering -= look; double rest = Gap(); var last = way.Zip(way.Skip(1), (one, two) => one - two).Reverse().SkipWhile(step => Math.Abs(step) < .01).Take(1).DefaultIfEmpty().Single();
                Check(!steps.IsVisible && Part<Image>("PhoneLinkCode").Source is null && rest < was - 200 && way.Zip(way.Skip(1), (one, two) => one - two).All(step => step > -1.1), $"The guide rolls up again and takes its code away ({was:0} to {rest:0} in {way.Count} pictures)");
                Check(last < 8, $"and the port does not jump once more at the end ({last:0.0})"); Check(Parts(head).OfType<TextBlock>().First().FontWeight == FontWeights.Normal, "Closed, its name is light");
                head.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(300);
            }
            view.CloseSettings(); await Until(() => !steps.IsVisible && Part<Image>("PhoneLinkCode").Source is null, "Leaving settings clears the code");

            int port = link.Port; store.Settings.PhoneLinkEnabled = false; await view.ApplyPhoneLinkAsync();
            bool refused = false; try { using var probe = new TcpClient(); await probe.ConnectAsync("127.0.0.1", port); } catch (SocketException) { refused = true; }
            Check(!link.Running && refused, "Turning it off closes the port");
            using (var busy = new TcpListener(IPAddress.Any, port))
            {
                busy.Start(); store.Settings.PhoneLinkEnabled = true; await view.ApplyPhoneLinkAsync();
                Check(!link.Running && link.Status.Contains("占用"), "A busy port is reported, not fatal");
            }
            await link.DisposeAsync();
        }
        catch (Exception failure) { error = failure.ToString(); }
        File.WriteAllText(Path.Combine(directory, "phone-link-results.json"), JsonSerializer.Serialize(new { passed = error is null, checks, error }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        view?.Integration?.Dispose();
        Application.Current.Shutdown(error is null ? 0 : 1);
    }

    private static async Task ImagesAsync(Action<bool, string> check, Func<string, Task> copyOnPc, HttpClient http, Func<string> url, HistoryStore store, PhoneLinkService link)
    {
        static byte[] Jpeg(int width, int height, byte shade, ushort? orientation = null)
        {
            var pixels = Enumerable.Repeat(shade, width * height * 3).ToArray();
            var image = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, pixels, width * 3);
            System.Windows.Media.Imaging.BitmapMetadata? tag = null;
            if (orientation is { } turned) { tag = new("jpg"); tag.SetQuery("/app1/ifd/{ushort=274}", turned); }
            var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image, null, tag, null));
            using var output = new MemoryStream(); encoder.Save(output); return output.ToArray();
        }
        async Task<Dictionary<string, string>> Post(string address, HttpContent body, bool chunked = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = body };
            if (chunked) request.Headers.TransferEncodingChunked = true;
            using var reply = await http.SendAsync(request);
            check(reply.StatusCode == HttpStatusCode.OK, "Image exchange answers 200");
            return JsonSerializer.Deserialize<Dictionary<string, string>>(await reply.Content.ReadAsStringAsync())!;
        }
        Task<Dictionary<string, string>> Report(string text, string count, string type, string shot) =>
            Post(url(), new StringContent(JsonSerializer.Serialize(new { text, count, type, shot }), Encoding.UTF8, "application/json"));
        Task<Dictionary<string, string>> Send(byte[] image, string from, bool chunked = false) => Post(url() + "/image?from=" + from, new ByteArrayContent(image), chunked);
        ClipItem[] Images() => store.Items.Where(item => item.Kind == ClipKind.Image && item.SyncSourceDeviceName == "iPhone").ToArray();
        static (int, int) Size(ClipItem item) { var image = NativeClipboard.DecodeImage(File.ReadAllBytes(item.ImagePath!)); return (image.PixelWidth, image.PixelHeight); }

        string now = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
        var asked = await Report("只进历史", "1", "文本", now);
        check(asked.ContainsKey("screenshot") && !asked.ContainsKey("image") && !asked.ContainsKey("text"), "A screenshot just taken is asked for");
        await Send(Jpeg(30, 60, 10), "screenshot");
        check(Images().Length == 1 && Size(Images()[0]) == (30, 60) && Images()[0].Title == "iPhone 截图" && File.Exists(Images()[0].ImagePath), "The screenshot enters history with its source");
        check(Clipboard.GetImage()?.PixelWidth == 30, "The screenshot reaches the PC clipboard");
        check(!(await Report("只进历史", "1", "文本", now)).ContainsKey("screenshot"), "The same screenshot is not asked for twice");
        check(!(await Report("只进历史", "1", "文本", DateTimeOffset.Now.AddMinutes(-10).ToString("O"))).ContainsKey("screenshot") && !(await Report("只进历史", "1", "文本", "")).ContainsKey("screenshot"), "Old or missing screenshots are left alone");

        asked = await Report("截图之后复制的文字", "1", "文本", DateTimeOffset.Now.AddSeconds(-5).ToString("O"));
        await Send(Jpeg(31, 60, 20), "screenshot");
        check(asked.ContainsKey("screenshot") && Images().Length == 2 && Clipboard.GetText() == "截图之后复制的文字", "New text and a new screenshot both arrive, and the text keeps the PC clipboard");

        byte[] copied = Jpeg(40, 20, 200);
        check((await Report("IMG_0001.jpeg", "1", "图像", "")).ContainsKey("image") && store.Items.All(item => item.Text != "IMG_0001.jpeg"), "A copied image is asked for instead of its file name");
        check((await Report("", "1", "", "")).ContainsKey("image") && !(await Report("", "1", "PDF", "")).ContainsKey("image") && !(await Report("", "0", "", "")).ContainsKey("image"), "Only image clipboards are asked for");
        await Send(copied, "clipboard", chunked: true);
        check(Images().Length == 3 && Clipboard.GetImage()?.PixelWidth == 40, "A copied image arrives from a chunked upload");
        check((await Send(copied, "clipboard")).Count == 0 && Images().Length == 3, "The same phone image again changes nothing");
        await copyOnPc("图片之后的电脑文字");
        check((await Send(copied, "clipboard")).GetValueOrDefault("text") == "图片之后的电脑文字", "PC text copied after a phone image is delivered");
        check((await Send(copied, "clipboard")).Count == 0 && Images().Length == 3, "A lost delivery does not import the old image again");
        await copyOnPc("会被新图片盖过的电脑文字");
        check((await Send(Jpeg(41, 20, 90), "clipboard")).Count == 0 && (await Report("", "1", "图像", "")).ContainsKey("image"), "A new phone image wins over pending PC text");

        int before = Images().Length;
        await Send(Jpeg(50, 20, 60, 6), "share"); await Send(Jpeg(52, 20, 70), "share", chunked: true);
        check(Images().Length == before + 2 && Images().Any(item => Size(item) == (20, 50)), "Shared photos all arrive, turned upright");
        await Send(Encoding.ASCII.GetBytes("not an image"), "share");
        check(Images().Length == before + 2 && link.Status.Contains("未能保存"), "An unreadable image is reported, not stored");
        using var wrong = await http.PostAsync(url() + "/image?from=elsewhere", new ByteArrayContent(copied));
        check(wrong.StatusCode == HttpStatusCode.MethodNotAllowed, "Unknown image sources are refused");
    }

    private static async Task OutgoingImagesAsync(Action<bool, string> check, Func<string, Task> copyOnPc, HttpClient http, Func<string> url, HistoryStore store, PhoneLinkService link, string root)
    {
        static System.Windows.Media.Imaging.BitmapSource Picture(int width, int height, int seed)
        {
            var pixels = new byte[width * height * 3];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) for (int c = 0; c < 3; c++) pixels[(y * width + x) * 3 + c] = (byte)((x / 20 * 37 + y / 20 * 61 + seed) % 256);
            var image = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, pixels, width * 3); image.Freeze(); return image;
        }
        static byte[] Encode(System.Windows.Media.Imaging.BitmapEncoder encoder, System.Windows.Media.Imaging.BitmapSource image)
        { encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image)); using var output = new MemoryStream(); encoder.Save(output); return output.ToArray(); }
        static byte[] Jpeg(byte[] bytes) => Encode(new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 85 }, NativeClipboard.DecodeImage(bytes));
        async Task<JsonElement> Read(HttpResponseMessage reply) { using (reply) return JsonDocument.Parse(await reply.Content.ReadAsStringAsync()).RootElement.Clone(); }
        async Task<JsonElement> Press(string text, string count = "1", string type = "文本", string v = "3") =>
            await Read(await http.PostAsync(url(), new StringContent(JsonSerializer.Serialize(new { text, count, type, shot = "", v }), Encoding.UTF8, "application/json")));
        async Task<JsonElement> Upload(byte[] image) => await Read(await http.PostAsync(url() + "/image?from=clipboard", new ByteArrayContent(image)));
        static bool Has(JsonElement reply, string name) => reply.TryGetProperty(name, out _);
        async Task CopyImage(System.Windows.Media.Imaging.BitmapSource image)
        {
            int before = store.Items.Count(item => item.Kind == ClipKind.Image);
            for (int i = 0; ; i++) { try { Clipboard.SetImage(image); break; } catch (Exception) when (i < 8) { await Task.Delay(50); } }
            for (int i = 0; i < 200 && store.Items.Count(item => item.Kind == ClipKind.Image) == before; i++) await Task.Delay(20);
            await Task.Delay(200);
        }
        async Task CopyFiles(params string[] paths)
        {
            var list = new System.Collections.Specialized.StringCollection(); list.AddRange(paths);
            for (int i = 0; ; i++) { try { Clipboard.SetFileDropList(list); break; } catch (Exception) when (i < 8) { await Task.Delay(50); } }
            await Task.Delay(900);
        }

        await Press("手机当前文字");
        await CopyImage(Picture(200, 120, 5));
        check(!Has(await Press("手机当前文字", v: ""), "clip") && link.Status.Contains("需要更新"), "An older shortcut is told to update and the image stays waiting");
        var reply = await Press("手机当前文字");
        check(Has(reply, "clip") && !Has(reply, "album") && !Has(reply, "text"), "One PC image is offered for the phone's clipboard");
        byte[] fetched = await http.GetByteArrayAsync(reply.GetProperty("clip").GetString());
        check(NativeClipboard.DecodeImage(fetched) is { PixelWidth: 200, PixelHeight: 120 }, "The phone downloads the image");
        for (int i = 0; i < 50 && !link.Status.Contains("已发送 1 张"); i++) await Task.Delay(20);
        check(link.Status.Contains("已发送 1 张"), "The status reports the finished image");
        int count = store.Items.Count;
        check(Has(await Press("", "1", "图像"), "image") && (await Upload(Jpeg(fetched))).EnumerateObject().Count() == 0 && store.Items.Count == count, "The delivered image does not come back as a phone copy");
        await copyOnPc("图片之后的文字"); count = store.Items.Count;
        check((await Upload(Jpeg(fetched))).GetProperty("text").GetString() == "图片之后的文字" && store.Items.Count == count, "PC text replaces a delivered image");
        await Press("图片之后的文字");
        await Upload(Encode(new System.Windows.Media.Imaging.JpegBitmapEncoder(), Picture(200, 120, 90)));
        check(store.Items.Count == count + 1, "A different phone image of the same size is still imported");

        string folder = Path.Combine(root, "pictures"); Directory.CreateDirectory(folder);
        string a = Path.Combine(folder, "a.png"), b = Path.Combine(folder, "b.jpg"), c = Path.Combine(folder, "c.bmp"), note = Path.Combine(folder, "note.txt");
        File.WriteAllBytes(a, Encode(new System.Windows.Media.Imaging.PngBitmapEncoder(), Picture(60, 40, 1))); File.WriteAllBytes(b, Encode(new System.Windows.Media.Imaging.JpegBitmapEncoder(), Picture(80, 40, 2)));
        File.WriteAllBytes(c, Encode(new System.Windows.Media.Imaging.BmpBitmapEncoder(), Picture(100, 40, 3))); File.WriteAllText(note, "text");
        await CopyFiles(a, b, c, note);
        reply = await Press("手机同时新复制的文字");
        string[] links = reply.GetProperty("album").EnumerateArray().Select(link => link.GetString()!).ToArray();
        check(links.Length == 3 && reply.GetProperty("notice").GetString()!.Contains("3 张") && !Has(reply, "clip") && store.Items.Any(item => item.Text == "手机同时新复制的文字"), "Several image files go to the album while new phone text still arrives");
        var widths = new List<int>(); foreach (string address in links) widths.Add(NativeClipboard.DecodeImage(await http.GetByteArrayAsync(address)).PixelWidth);
        check(widths.SequenceEqual([60, 80, 100]) && links[2].EndsWith(".png"), "Each album image downloads, with formats iOS lacks turned into PNG");
        check((await Press("手机同时新复制的文字")).EnumerateObject().Count() == 0, "An album is offered once");
        await CopyFiles(b);
        check(Has(await Press("手机同时新复制的文字"), "clip"), "A single copied image file goes to the clipboard");
        await CopyFiles(note);
        check((await http.GetAsync(url() + "/out/0000000000000000.png")).StatusCode == HttpStatusCode.NotFound && (await http.GetAsync(url() + "/out/..%2f..%2fsettings.json")).StatusCode == HttpStatusCode.NotFound, "Only offered images can be downloaded");
        check(!Has(await Press("手机同时新复制的文字"), "clip"), "Images still being fetched are not offered twice");
        await Task.Delay(TimeSpan.FromSeconds(21));
        reply = await Press("手机同时新复制的文字");
        check(Has(reply, "clip"), "An image the phone never fetched is offered again");
        await http.GetByteArrayAsync(reply.GetProperty("clip").GetString());
    }

    private static void Decisions(Action<bool, string> check)
    {
        static string H(string text) => PhoneExchange.Hash(text);
        var delivered = PhoneExchange.Decide(new(H("A")), "A", false, "B");
        check(delivered.Action == PhoneAction.Deliver && delivered.Next == new PhoneExchangeState(H("B"), H("A")), "Decision: delivery remembers what it replaced");
        var lost = PhoneExchange.Decide(delivered.Next, "A", false, null);
        check(lost.Action == PhoneAction.None && lost.Next.Known == H("A"), "Decision: a lost delivery is not mistaken for a new phone copy");
        check(PhoneExchange.Decide(new(), "A", false, "A").Action == PhoneAction.None, "Decision: identical text on both sides is settled silently");
        var image = PhoneExchange.Decide(new(H("A")), "", true, "B");
        check(image.Action == PhoneAction.None, "Decision: a freshly copied phone image is not overwritten");
        check(PhoneExchange.Decide(image.Next, "", true, "C").Action == PhoneAction.Deliver, "Decision: a later PC copy still replaces an old image");
        check(PhoneExchange.Decide(new(), null, false, "B").Action == PhoneAction.Deliver, "Decision: an empty phone clipboard accepts PC text");
        check(H("a\r\nb ") == H("a\nb"), "Decision: line endings and outer whitespace are ignored");
    }

    private static IEnumerable<DependencyObject> Parts(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) foreach (var part in Parts(child)) yield return part;
    }
    private static void Capture(FrameworkElement element, string path)
    {
        var visual = new System.Windows.Media.DrawingVisual(); var area = new Rect(0, 0, element.ActualWidth, element.ActualHeight);
        using (var dc = visual.RenderOpen()) { dc.DrawRectangle((System.Windows.Media.Brush)Application.Current.FindResource("BackgroundBrush"), null, area); dc.DrawRectangle(new System.Windows.Media.VisualBrush(element), null, area); }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)area.Width * 2, (int)area.Height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }
    private static IEnumerable<string> Names(DependencyObject root)
    {
        if (root is FrameworkElement { Name.Length: > 0 } element) yield return element.Name;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) foreach (string name in Names(child)) yield return name;
    }
    private static int FreePort() { using var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); return ((IPEndPoint)probe.LocalEndpoint).Port; }
}
