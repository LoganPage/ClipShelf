using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// Slides a whole top-level window on the shared spring model (<see cref="MotionValue"/> and
/// <see cref="MotionTokens"/>), paced by the display instead of WPF's render loop.
/// <para>
/// Moving a window from <c>CompositionTarget.Rendering</c> feeds back into WPF's own frame
/// scheduling: measured on a 160 Hz display it ran at an erratic ~70 fps with 60 ms gaps.
/// Here a background thread waits for each DWM composition (<c>DwmFlush</c>, i.e. the display's
/// vsync) and asks the UI thread, at Send priority, to place the window for that vblank. The
/// springs advance by the vblank timestamps, so a skipped frame is a longer step, never a slower
/// slide. All window moves and state stay on the UI thread.
/// </para>
/// </summary>
internal sealed class VsyncWindowSlide
{
    private readonly Dispatcher dispatcher;
    private readonly Action<double, double> apply;
    private MotionValue? x, y;
    private long lastVblank;
    private int generation, framePending;
    private volatile bool pacing;
    private readonly double framePeriod;

    internal VsyncWindowSlide(Dispatcher dispatcher, Action<double, double> apply)
    {
        this.dispatcher = dispatcher; this.apply = apply;
        framePeriod = 1.0 / RefreshRate();
    }

    /// <summary>UI thread only.</summary>
    internal bool IsRunning => x?.IsActive == true || y?.IsActive == true;

    /// <summary>Starts a slide, or retargets a running one from its live position and velocity.</summary>
    internal void AnimateTo(double fromX, double fromY, double toX, double toY, MotionSpec spec)
    {
        dispatcher.VerifyAccess();
        bool fresh = !IsRunning || x is null || y is null;
        if (fresh)
        {
            x = new MotionValue(fromX, spec); y = new MotionValue(fromY, spec);
        }
        x!.Retarget(toX, spec); y!.Retarget(toY, spec);
        if (!IsRunning) { Cancel(); apply(toX, toY); return; }
        if (fresh)
        {
            // Answer the pointer on this frame instead of waiting for the pacer's first vblank.
            apply(x.Advance(framePeriod), y.Advance(framePeriod));
            lastVblank = Stopwatch.GetTimestamp();
            if (!IsRunning) { x = y = null; return; }
        }
        StartPacer();
    }

    internal void Cancel()
    {
        x = y = null;
        pacing = false;
        Interlocked.Increment(ref generation);
    }

    private void StartPacer()
    {
        if (pacing) return;
        pacing = true;
        int current = Interlocked.Increment(ref generation);
        var thread = new Thread(() => Pace(current)) { IsBackground = true, Name = "ClipShelf window slide", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private void Pace(int current)
    {
        long minimum = (long)(Stopwatch.Frequency * framePeriod * 0.5);
        long previous = Stopwatch.GetTimestamp();
        while (pacing && Volatile.Read(ref generation) == current)
        {
            bool flushed;
            try { flushed = DwmFlush() == 0; }
            catch (DllNotFoundException) { flushed = false; }
            catch (EntryPointNotFoundException) { flushed = false; }
            long vblank = Stopwatch.GetTimestamp();
            // DwmFlush can return at once when nothing is queued for composition; never spin faster
            // than the display.
            if (!flushed || vblank - previous < minimum)
            {
                Thread.Sleep(Math.Max(1, (int)(framePeriod * 1000 * 0.75)));
                vblank = Stopwatch.GetTimestamp();
            }
            previous = vblank;
            if (Interlocked.Exchange(ref framePending, 1) == 0)
                dispatcher.BeginInvoke(DispatcherPriority.Send, () => Frame(current, vblank));
        }
    }

    private void Frame(int current, long vblank)
    {
        Volatile.Write(ref framePending, 0);
        if (current != generation || x is null || y is null) return;
        // The first step is one display frame, so a slide starting during heavy work does not
        // spend that stall as its first jump.
        double elapsed = lastVblank == 0 ? framePeriod : Math.Clamp((vblank - lastVblank) / (double)Stopwatch.Frequency, 0, 0.1);
        lastVblank = vblank;
        double nx = x.Advance(elapsed), ny = y.Advance(elapsed);
        apply(nx, ny);
        if (!IsRunning) { x = y = null; pacing = false; }
    }

    /// <summary>The primary composition rate (Hz); 60 when DWM does not report one.</summary>
    internal static double RefreshRate()
    {
        try
        {
            var info = new DwmTimingInfo { cbSize = (uint)Marshal.SizeOf<DwmTimingInfo>() };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 && info.rateRefresh.uiDenominator != 0 && info.rateRefresh.uiNumerator != 0)
                return Math.Clamp((double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator, 30, 500);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return 60;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)] private struct UnsignedRatio { public uint uiNumerator, uiDenominator; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DwmTimingInfo
    {
        public uint cbSize; public UnsignedRatio rateRefresh; public ulong qpcRefreshPeriod; public UnsignedRatio rateCompose;
        public ulong qpcVBlank, cRefresh; public uint cDXRefresh; public ulong qpcCompose, cFrame; public uint cDXPresent;
        public ulong cRefreshFrame, cFrameSubmitted; public uint cDXPresentSubmitted; public ulong cFrameConfirmed; public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed; public uint cDXRefreshConfirmed; public ulong cFramesLate; public uint cFramesOutstanding;
        public ulong cFrameDisplayed, qpcFrameDisplayed, cRefreshFrameDisplayed, cFrameComplete, qpcFrameComplete, cFramePending, qpcFramePending,
            cFramesDisplayed, cFramesComplete, cFramesPending, cFramesAvailable, cFramesDropped, cFramesMissed, cRefreshNextDisplayed,
            cRefreshNextPresented, cRefreshesDisplayed, cRefreshesPresented, cRefreshStarted, cPixelsReceived, cPixelsDrawn, cBuffersEmpty;
    }
    [DllImport("dwmapi.dll")] private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingInfo info);
}
