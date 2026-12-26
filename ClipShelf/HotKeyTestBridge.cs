using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ClipShelf;

// Used only by --self-test --test-hotkey-pipe. No clipboard/history payloads cross
// this pipe; production integrations never install these delegates.
internal sealed class HotKeyTestBridge : IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly StreamReader reader;
    private readonly StreamWriter writer;
    private HotKeyTestBridge(string name)
    {
        pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        try
        {
            pipe.Connect(5000);
            reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
        WindowsIntegration.RegisterHotKeyForTest = (handle, id, modifiers, key) => Request("register", handle, id, modifiers, key);
        WindowsIntegration.UnregisterHotKeyForTest = (handle, id) => Request("unregister", handle, id, 0, 0);
    }
    internal static HotKeyTestBridge? AttachFromArguments()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--test-hotkey-pipe");
        return index < 0 || index + 1 >= args.Length ? null : new HotKeyTestBridge(args[index + 1]);
    }
    private bool Request(string operation, nint handle, int id, uint modifiers, uint key)
    {
        try
        {
            writer.WriteLine(JsonSerializer.Serialize(new { operation, handle = handle.ToInt64(), id, modifiers, key }));
            return reader.ReadLine() == "true";
        }
        catch (IOException) { return false; }
    }
    public void Dispose()
    {
        WindowsIntegration.RegisterHotKeyForTest = null;
        WindowsIntegration.UnregisterHotKeyForTest = null;
        try { writer.WriteLine("{\"operation\":\"exit\"}"); } catch (IOException) { }
        try { writer.Dispose(); } catch (IOException) { }
        reader.Dispose(); pipe.Dispose();
    }
}
