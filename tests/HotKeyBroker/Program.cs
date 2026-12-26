using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

// Real Win32 registration on the interactive station. Never opens a clipboard,
// reads product data, changes startup configuration, or handles user commands.
if (args.Length != 1 || !args[0].StartsWith("ClipShelfHotKeyTest-", StringComparison.Ordinal)) return 2;
using var pipe = new NamedPipeServerStream(args[0], PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
pipe.WaitForConnection();
using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
var windows = new Dictionary<long, nint>();
var registrations = new HashSet<(nint Handle, int Id)>();
try
{
    while (reader.ReadLine() is { } line)
    {
        using var json = JsonDocument.Parse(line); var root = json.RootElement;
        string operation = root.GetProperty("operation").GetString()!;
        if (operation == "exit") break;
        long handle = root.GetProperty("handle").GetInt64(); int id = root.GetProperty("id").GetInt32();
        if (!windows.TryGetValue(handle, out var window))
        {
            window = Native.CreateWindowExW(0, "STATIC", "ClipShelf isolated hotkey test", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
            if (window == 0) throw new IOException("Test hotkey owner creation failed.");
            windows.Add(handle, window);
        }
        bool result;
        if (operation == "register")
        {
            result = Native.RegisterHotKey(window, id, root.GetProperty("modifiers").GetUInt32(), root.GetProperty("key").GetUInt32());
            if (result) registrations.Add((window, id));
        }
        else if (operation == "unregister")
        { result = Native.UnregisterHotKey(window, id); registrations.Remove((window, id)); }
        else result = false;
        writer.WriteLine(result ? "true" : "false");
    }
    return 0;
}
finally
{
    foreach (var entry in registrations) Native.UnregisterHotKey(entry.Handle, entry.Id);
    foreach (var window in windows.Values) Native.DestroyWindow(window);
}
internal static class Native
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] internal static extern nint CreateWindowExW(uint ex, string type, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DestroyWindow(nint window);
}
