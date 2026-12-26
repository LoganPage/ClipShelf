using ClipShelf.SyncTransport;
using System.Text;
Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);


string[] arguments = args;
string? Option(string name)
{
    int i = Array.IndexOf(arguments, name);
    if (i < 0) return null;
    if (i + 1 >= arguments.Length || arguments[i + 1].StartsWith("--")) throw new ArgumentException("Missing option value.");
    return arguments[i + 1];
}
if (args.Length == 0 || args.Contains("--help"))
{
    Console.WriteLine("ClipShelf transport v1 (independent of the product)\n" +
        "identity | listen [--port 53127] [--pair] | pair --host HOST [--port 53127] | connect --host HOST [--port 53127] | send --text TEXT\n" +
        "Global: --state-dir DIR --name NAME\n" +
        "listen/connect: enter text lines to send; during pairing enter y or n. Ctrl+C exits.\n" +
        "send queues an offline event; it requires that no other process is using the same state directory.");
    return 0;
}
try
{
    string directory = Option("--state-dir") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipShelf.TransportV1");
    string name = Option("--name") ?? Environment.MachineName;
    int port = int.Parse(Option("--port") ?? "53127", System.Globalization.CultureInfo.InvariantCulture);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    await using var node = new TransportNode(directory, name);
    node.Received += e => Console.WriteLine($"RECV {e.OriginDeviceId:D} {e.Sequence} {e.EventId:D} {e.ContentHash}");
    node.SessionReady += (peer, tls, cipher) => Console.WriteLine($"READY {peer:D} {tls} {cipher}");
    node.Diagnostic += code => Console.Error.WriteLine(code);
    object inputGate = new();
    TaskCompletionSource<bool>? confirmation = null;
    node.Confirm = async (prompt, ct) =>
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (inputGate)
        {
            if (confirmation is not null) throw new InvalidOperationException("Another pairing prompt is active.");
            confirmation = decision;
        }
        // Do not print remote display names: they can contain terminal control characters.
        Console.WriteLine($"PAIR {prompt.Code} {prompt.PeerDeviceId:D} {prompt.PeerFingerprint}  Match on both devices? y/n");
        try { return await decision.Task.WaitAsync(ct); }
        finally { lock (inputGate) if (confirmation == decision) confirmation = null; }
    };
    async Task InputLoop()
    {
        while (!stop.IsCancellationRequested)
        {
            string? line = await Console.In.ReadLineAsync(stop.Token);
            if (line is null) return; // Daemon/listener may still serve when stdin is closed.
            TaskCompletionSource<bool>? prompt;
            lock (inputGate) prompt = confirmation;
            if (prompt is not null)
            {
                if (line is "y" or "n") prompt.TrySetResult(line == "y");
                else Console.Error.WriteLine("Enter y or n.");
                continue;
            }
            if (args[0] == "pair") continue;
            try { var e = node.SendText(line); Console.WriteLine($"QUEUED {e.Sequence} {e.EventId:D} {e.ContentHash}"); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException || e.GetType().Name == "ProtocolException")
            { Console.Error.WriteLine("text_rejected"); }
        }
    }
    Task? input = null;
    try
    {
        switch (args[0])
        {
            case "identity": Console.WriteLine($"deviceId={node.Identity.DeviceId:D}\nfingerprint={node.Identity.Fingerprint}"); break;
            case "send":
                var item = node.SendText(Option("--text") ?? throw new ArgumentException("--text required."));
                Console.WriteLine($"QUEUED {item.Sequence} {item.EventId:D} {item.ContentHash}"); break;
            case "listen":
                if (args.Contains("--pair")) node.OpenPairingWindow();
                Task listening = node.ListenAsync(port, stop.Token);
                Console.WriteLine($"LISTEN {node.ListeningPort}");
                input = Task.Run(InputLoop);
                await listening; break;
            case "pair":
                input = Task.Run(InputLoop);
                await node.PairAsync(Option("--host") ?? throw new ArgumentException("--host required."), port, stop.Token);
                Console.WriteLine("PAIRED"); break;
            case "connect":
                input = Task.Run(InputLoop);
                await node.ConnectAsync(Option("--host") ?? throw new ArgumentException("--host required."), port, stop.Token); break;
            default: throw new ArgumentException("Unknown command; use --help.");
        }
    }
    finally
    {
        stop.Cancel();
        // Input cancellation can be platform-dependent; do not block shutdown on a console reader.
        if (input?.IsCompleted == true) try { await input; } catch (OperationCanceledException) { }
    }
    return 0;
}
catch (OperationCanceledException) { return 0; }
catch (Exception e)
{
    // Exception messages may contain supplied text/remote data. Print only the error type.
    Console.Error.WriteLine($"FAILED {e.GetType().Name}");
    return 1;
}
