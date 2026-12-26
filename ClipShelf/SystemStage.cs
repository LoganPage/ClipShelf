using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Vector = System.Windows.Vector;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;

namespace ClipShelf;

/// <summary>What every motion drawn by the system's own compositor needs: its windows, pictures of ours, the shadow.</summary>
internal abstract class SystemStage : IDisposable
{
    private static object? queue; // The compositor wants one on its thread, for as long as that lives.
    private const int Gone = -30000;
    protected readonly Compositor compositor;
    private readonly nint device, context;
    private readonly CompositionGraphicsDevice graphics;
    /// <summary>The numbers everything follows by itself.</summary>
    protected readonly CompositionPropertySet way;

    protected SystemStage()
    {
        if (queue is null && Windows.System.DispatcherQueue.GetForCurrentThread() is null)
        {
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new QueueOptions { Size = 12, Thread = 2 }, out nint controller)); queue = Windows.System.DispatcherQueueController.FromAbi(controller);
        }
        compositor = new Compositor();
        if (D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context) < 0) Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 5, 0, 0x20, 0, 0, 7, out device, out _, out context));
        Marshal.ThrowExceptionForHR(compositor.As<ICompositorInterop>().CreateGraphicsDevice(device, out nint made)); graphics = CompositionGraphicsDevice.FromAbi(made); Marshal.Release(made);
        way = compositor.CreatePropertySet();
    }

    protected void Follow(CompositionObject part, string property, string words) { var told = compositor.CreateExpressionAnimation(words); told.SetReferenceParameter("w", way); part.StartAnimation(property, told); }

    protected CompositionColorBrush Solid(string name) { var color = (Application.Current.TryFindResource(name) as SolidColorBrush)?.Color ?? Colors.Gray; return compositor.CreateColorBrush(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B)); }

    protected CompositionNineGridBrush Shadow(string name)
    {
        var (pixels, wide, high) = FlightShadow.Pixels(name); var held = graphics.CreateDrawingSurface(new Windows.Foundation.Size(wide, high), Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Windows.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned); try { Fill(held, pin.AddrOfPinnedObject(), wide, high); } finally { pin.Free(); }
        var source = compositor.CreateSurfaceBrush(held); source.Stretch = CompositionStretch.Fill; var grid = compositor.CreateNineGridBrush(); grid.Source = source; grid.IsCenterHollow = true;
        float side = (float)((FlightShadow.Reach + FlightShadow.Inside) * 2), foot = (float)((FlightShadow.ReachBelow + FlightShadow.Inside) * 2); grid.SetInsets(side, side, side, foot); return grid;
    }

    protected void Fill(CompositionDrawingSurface target, nint pixels, int wide, int high)
    {
        var drawing = target.As<IDrawingSurfaceInterop>(); var texture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); Marshal.ThrowExceptionForHR(drawing.BeginDraw(0, ref texture, out nint sheet, out var offset));
        try { var box = new Box { Left = offset.X, Top = offset.Y, Right = offset.X + wide, Bottom = offset.Y + high, Back = 1 }; Marshal.GetDelegateForFunctionPointer<UpdateSubresource>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(context), 48 * nint.Size))(context, sheet, 0, ref box, pixels, (uint)wide * 4, 0); }
        finally { Marshal.Release(sheet); Marshal.ThrowExceptionForHR(drawing.EndDraw()); }
    }

    public virtual void Dispose() { graphics.Dispose(); compositor.Dispose(); if (context != 0) Marshal.Release(context); if (device != 0) Marshal.Release(device); }

    /// <summary>Milliseconds spent on drawing a window once more because there is no desktop to take its picture from; none of that on a real one.</summary>
    internal static double Redrawn { get; private set; }
    /// <summary>Takes a picture of a window, wherever it stands, onto a surface of its size. Beside: where the picture lies from the frame that is seen. Null when there is none to be had.</summary>
    protected CompositionSurfaceBrush Unscaled(CompositionDrawingSurface surface) { var brush = compositor.CreateSurfaceBrush(surface); brush.Stretch = CompositionStretch.None; brush.HorizontalAlignmentRatio = brush.VerticalAlignmentRatio = 0; return brush; }

    protected CompositionDrawingSurface? Capture(Window shelf, CompositionDrawingSurface? surface, out Vector beside, Rect frame)
    {
        nint window = new System.Windows.Interop.WindowInteropHelper(shelf).Handle; beside = default; GetWindowRect(window, out var own); int wide = own.Right - own.Left, high = own.Bottom - own.Top; if (wide < 1 || high < 1) return null;
        beside = new Vector(own.Left - frame.Left, own.Top - frame.Top);
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen); var head = new Head { Size = 40, Width = wide, Height = -high, Planes = 1, Bits = 32 }; nint bitmap = CreateDIBSection(memory, ref head, 0, out nint bits, 0, 0), old = SelectObject(memory, bitmap);
        try
        {
            if (bitmap == 0) return null;
            bool seen = false; if (PrintWindow(window, memory, 2)) GdiFlush(); else return null;
            for (int step = 1; step < 64 && !seen; step++) seen = (Marshal.ReadInt32(bits, (int)((long)wide * high * step / 64) * 4) & 0xFFFFFF) != 0;
            if (!seen)
            {
                // Without a desktop the system has no picture; the shelf then draws itself once more.
                long began = System.Diagnostics.Stopwatch.GetTimestamp(); var root = (FrameworkElement)VisualTreeHelper.GetChild(shelf, 0); double scale = VisualTreeHelper.GetDpi(shelf).DpiScaleX; var corner = root.PointToScreen(new Point()); var drawn = new RenderTargetBitmap(wide, high, 96 * scale, 96 * scale, PixelFormats.Pbgra32); drawn.Render(root);
                beside = new Vector(corner.X - frame.Left, corner.Y - frame.Top); drawn.CopyPixels(new Int32Rect(0, 0, wide, high), bits, wide * high * 4, wide * 4); Redrawn += System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            }
            if (surface is null || surface.Size.Width != wide || surface.Size.Height != high)
            {
                surface?.Dispose(); surface = graphics.CreateDrawingSurface(new Windows.Foundation.Size(wide, high), Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Windows.Graphics.DirectX.DirectXAlphaMode.Ignore);
            }
            Fill(surface, bits, wide, high); return surface;
        }
        catch (COMException) { return null; }
        finally { SelectObject(memory, old); if (bitmap != 0) DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, screen); }
    }
    /// <summary>A window that holds nothing but what the compositor draws; presses go through it.</summary>
    protected sealed class Pane : IDisposable
    {
        private static readonly WindowProcedure procedure = (window, message, word, more) => message == 0x84 ? -1 : DefWindowProcW(window, message, word, more);
        private static bool known;
        private readonly DesktopWindowTarget target;
        private Rect field;
        internal nint Handle { get; }
        internal ContainerVisual Root { get; }
        internal bool InPlace { get; private set; }

        internal Pane(Compositor compositor)
        {
            nint own = GetModuleHandleW(null); if (!known) { var kind = new WindowClass { Size = Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(procedure), Instance = own, Name = "ClipShelfStream" }; RegisterClassExW(ref kind); known = true; }
            // Nothing of its own to redirect, seen through and pressed through, above others, never active, in no list of windows.
            Handle = CreateWindowExW(0x00200000 | 0x00080000 | 0x20 | 0x8 | 0x80 | 0x08000000, "ClipShelfStream", "ClipShelf 贴边", unchecked((int)0x80000000), Gone, 0, 1, 1, 0, 0, own, 0); if (Handle == 0) throw new InvalidOperationException("no window");
            Marshal.ThrowExceptionForHR(compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(Handle, true, out nint made)); target = DesktopWindowTarget.FromAbi(made); Marshal.Release(made); target.Root = Root = compositor.CreateContainerVisual();
        }

        internal void Fit(Rect to) { field = to; SetWindowPos(Handle, -1, InPlace ? (int)to.X : Gone, (int)to.Y, (int)to.Width, (int)to.Height, 0x10 | 0x40); }
        internal void Put(bool inPlace, nint under = 0) { InPlace = inPlace; SetWindowPos(Handle, under == 0 ? -1 : under, inPlace ? (int)field.X : Gone, (int)field.Y, 0, 0, 0x1 | 0x10); }
        internal nint Join(nint batch, bool inPlace, nint under) { InPlace = inPlace; return DeferWindowPos(batch, Handle, under, inPlace ? (int)field.X : Gone, (int)field.Y, 0, 0, 0x1 | 0x10); }
        public void Dispose() { target.Dispose(); DestroyWindow(Handle); }
    }

    private delegate nint WindowProcedure(nint window, uint message, nint word, nint more);
    private delegate void UpdateSubresource(nint context, nint resource, uint part, ref Box box, nint pixels, uint row, uint slice);
    [ComImport, Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorInterop { [PreserveSig] int CreateCompositionSurfaceForHandle(nint chain, out nint made); [PreserveSig] int CreateCompositionSurfaceForSwapChain(nint chain, out nint made); [PreserveSig] int CreateGraphicsDevice(nint device, out nint made); }
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop { [PreserveSig] int CreateDesktopWindowTarget(nint window, [MarshalAs(UnmanagedType.Bool)] bool above, out nint made); }
    [ComImport, Guid("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDrawingSurfaceInterop { [PreserveSig] int BeginDraw(nint part, ref Guid kind, out nint made, out Spot offset); [PreserveSig] int EndDraw(); }
    [StructLayout(LayoutKind.Sequential)] private struct Spot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Front, Right, Bottom, Back; }
    [StructLayout(LayoutKind.Sequential)] protected struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct QueueOptions { public int Size, Thread, Apartment; }
    [StructLayout(LayoutKind.Sequential)] private struct Head { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass { public int Size, Style; public nint Procedure; public int Extra, WindowExtra; public nint Instance, Icon, Cursor, Ground; public string? Menu, Name; public nint Small; }
    [DllImport("coremessaging.dll")] private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint levels, uint count, uint version, out nint device, out int level, out nint context);
    [DllImport("dwmapi.dll")] protected static extern int DwmFlush();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WindowClass kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(int extended, string kind, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint more);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint window, uint message, nint word, nint more);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] protected static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] protected static extern nint BeginDeferWindowPos(int count);
    [DllImport("user32.dll")] protected static extern nint DeferWindowPos(nint batch, nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] protected static extern bool EndDeferWindowPos(nint batch);
    [DllImport("user32.dll")] protected static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint context, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint context, ref Head head, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint context, nint item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint context);
}
