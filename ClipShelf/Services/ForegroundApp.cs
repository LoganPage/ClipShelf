using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ClipShelf;

// sync-image-and-selective-v1 §4.2: the source app is the executable file name of the process that
// owns the foreground window when the clipboard change is captured. It is an approximation; null when unknown.
internal static class ForegroundApp
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref uint size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    private const uint QueryLimitedInformation = 0x1000;

    internal static string? ExecutableName() => ExecutableNameOfWindow(GetForegroundWindow());

    internal static string? ExecutableNameOfWindow(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0) return null;
        return ExecutableNameOf(pid);
    }

    internal static string? ExecutableNameOf(uint processId) => ExecutablePathOf(processId) is { } path ? Path.GetFileName(path) : null;

    private static string? ExecutablePathOf(uint processId)
    {
        nint process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0) return null;
        try
        {
            var buffer = new StringBuilder(1024); uint size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    private delegate bool EnumWindowsProc(nint window, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    private const uint GwOwner = 4;

    // Candidates for the settings list: apps that currently own a visible top-level window.
    // Single EnumWindows pass instead of Process.GetProcesses() + MainWindowHandle (which enumerates
    // all windows once per process and can stall the UI thread for hundreds of milliseconds).
    internal static IReadOnlyList<string> RunningWindowedApps() => RunningApps().Keys.ToArray();

    /// <summary>The same apps by name, with the file each runs from.</summary>
    internal static IReadOnlyDictionary<string, string> RunningApps()
    {
        var pids = new HashSet<uint>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == 0
                && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid != 0)
            {
                pids.Add(pid);
            }
            return true;
        }, 0);
        var names = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (uint pid in pids)
        {
            if (ExecutablePathOf(pid) is { } path) names.TryAdd(Path.GetFileName(path), path);
        }
        return names;
    }
}
