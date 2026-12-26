using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClipShelf;

/// <summary>Notes each moment the system really put a new picture on the screen, for a probe. It reads no pixels.</summary>
internal sealed class ScreenBeat : IDisposable
{
    private readonly nint device, context, copy; private readonly Thread thread; private volatile bool done;
    /// <summary>Milliseconds on the Stopwatch clock, and how many pictures that one stands for.</summary>
    internal List<(double At, uint Count)> Beats { get; } = new();
    internal static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    internal ScreenBeat(int x, int y)
    {
        var kind = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref kind, out nint factory)); int trouble = 0;
        for (uint a = 0; copy == 0 && Call<Enumerate>(factory, 12)(factory, a, out nint adapter) == 0; a++)
        {
            for (uint o = 0; copy == 0 && Call<Enumerate>(adapter, 7)(adapter, o, out nint output) == 0; o++)
            {
                nint about = Marshal.AllocHGlobal(256); Call<Describe>(output, 7)(output, about); int left = Marshal.ReadInt32(about, 64), top = Marshal.ReadInt32(about, 68), right = Marshal.ReadInt32(about, 72), bottom = Marshal.ReadInt32(about, 76); Marshal.FreeHGlobal(about);
                if (x >= left && x < right && y >= top && y < bottom && D3D11CreateDevice(adapter, 0, 0, 0x20, 0, 0, 7, out device, out _, out context) >= 0)
                {
                    var one = new Guid("00cddea8-939b-4b83-a340-a685226666cc"); Marshal.QueryInterface(output, ref one, out nint better); trouble = Call<Duplicate>(better, 22)(better, device, out copy); Marshal.Release(better);
                }
                Marshal.Release(output);
            }
            Marshal.Release(adapter);
        }
        Marshal.Release(factory); if (copy == 0) throw new InvalidOperationException($"no copy of the screen ({trouble:X})");
        var acquire = Call<Acquire>(copy, 8); var release = Call<Release>(copy, 14);
        thread = new Thread(() =>
        {
            while (!done) { if (acquire(copy, 50, out var info, out nint picture) != 0) continue; if (info.Presented != 0) lock (Beats) Beats.Add((info.Presented * 1000d / Stopwatch.Frequency, info.Count)); if (picture != 0) { if (Look is { } spot) Read(picture, spot); Marshal.Release(picture); } release(copy); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; thread.Start();
    }

    /// <summary>A line of points to be read in every picture: from this one, 64 to the right.</summary>
    internal (int X, int Y)? Look { get; set; }
    internal List<(double At, byte[] Line)> Seen { get; } = new();
    private nint sheet;
    private void Read(nint picture, (int X, int Y) spot)
    {
        var kind = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); if (Marshal.QueryInterface(picture, ref kind, out nint texture) < 0) return;
        if (sheet == 0) { var told = new Texture { Width = 64, Height = 1, Levels = 1, Layers = 1, Format = 87, Samples = 1, Usage = 3, Access = 0x20000 }; Call<Create>(device, 5)(device, ref told, 0, out sheet); }
        var box = new Box { Left = spot.X, Top = spot.Y, Right = spot.X + 64, Bottom = spot.Y + 1, Back = 1 }; Call<CopyPart>(context, 46)(context, sheet, 0, 0, 0, 0, texture, 0, ref box);
        if (Call<Map>(context, 14)(context, sheet, 0, 1, 0, out var mapped) == 0) { var pixels = new byte[256]; Marshal.Copy(mapped.Data, pixels, 0, 256); Call<Unmap>(context, 15)(context, sheet, 0); lock (Beats) Seen.Add((Now, Enumerable.Range(0, 64).Select(at => pixels[at * 4 + 1]).ToArray())); }
        Marshal.Release(texture);
    }
    private delegate int Create(nint self, ref Texture told, nint data, out nint made); private delegate void CopyPart(nint self, nint to, uint part, uint x, uint y, uint z, nint from, uint piece, ref Box box);
    private delegate int Map(nint self, nint what, uint part, int kind, uint flags, out Mapped mapped); private delegate void Unmap(nint self, nint what, uint part);
    [StructLayout(LayoutKind.Sequential)] private struct Texture { public uint Width, Height, Levels, Layers, Format, Samples, Quality, Usage, Bind, Access, Misc; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Sequential)] private struct Mapped { public nint Data; public uint Row, Depth; }

    internal string Between(double from, double to)
    {
        (double At, uint Count)[] mine; lock (Beats) mine = Beats.Where(one => one.At >= from && one.At <= to).ToArray(); if (mine.Length < 2) return $"{mine.Length} pictures";
        var gaps = mine.Zip(mine.Skip(1), (one, next) => (next.At - one.At) / Math.Max(1, next.Count)).ToArray(); long all = mine.Skip(1).Sum(one => (long)one.Count); double over = mine[^1].At - mine[0].At;
        return $"{all + 1} pictures over {over:0} ms = {all * 1000 / over:0} a second, first after {mine[0].At - from:0}, longest {gaps.Max():0.0}; {string.Join(' ', gaps.Select(gap => gap.ToString("0.0")))}";
    }

    public void Dispose() { done = true; thread.Join(1000); Marshal.Release(copy); Marshal.Release(context); Marshal.Release(device); }

    private static T Call<T>(nint item, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(item), slot * nint.Size));
    private delegate int Enumerate(nint self, uint index, out nint made); private delegate int Describe(nint self, nint about); private delegate int Duplicate(nint self, nint device, out nint made);
    private delegate int Acquire(nint self, uint wait, out Info info, out nint picture); private delegate int Release(nint self);
    [StructLayout(LayoutKind.Sequential)] private struct Info { public long Presented, Mouse; public uint Count; public int Coalesced, Masked, X, Y, Visible; public uint Metadata, Shape; }
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid kind, out nint made);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint levels, uint count, uint version, out nint device, out int level, out nint context);
}
