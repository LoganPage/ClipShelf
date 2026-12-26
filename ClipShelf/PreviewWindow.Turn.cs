using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace ClipShelf;

/// <summary>Going to another record: the last one stays in sight until the next is there, then one passes into the other.</summary>
public sealed partial class PreviewWindow
{
    private const int TurnPatience = 300; // Milliseconds for the content; a slow one is waited for in the open.
    private PreviewGlide? glide;
    private bool holding, noGlide;
    private int turnedFor = -1, turnVersion;
    internal PreviewGlide? Glide => glide;

    /// <summary>Gets the motion ready while nothing moves, so the first change does not wait for it.</summary>
    private async Task WarmTurn()
    {
        if (!Fits || !MotionPolicy.Allows(MotionDomain.Overlay)) return;
        for (int wait = 0; wait < 40 && flight is { Landed: false }; wait++) await Task.Delay(50);
        await Task.Delay(100); await Dispatcher.InvokeAsync(() => { if (!closing && IsVisible && glide is null && !noGlide) noGlide = (glide = PreviewGlide.Open(this)) is null; }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>True while the change has to wait for the picture that will cover it; it is made as soon as that stands.</summary>
    private bool TurnsFirst()
    {
        if (turnedFor < 0 && lastRecordIndex == session.Index) return false; // Still the record it was opened with.
        if (turnedFor == session.Index || lastRecordIndex == session.Index && session.Loading) return false;
        if (noGlide || !Fits || !IsLoaded || !IsVisible || WindowState != WindowState.Normal || flight is { Landed: false } || !MotionPolicy.Allows(MotionDomain.Overlay)) return false;
        glide ??= PreviewGlide.Open(this); if (glide is null) { noGlide = true; return false; }
        turnedFor = session.Index; holding = true; _ = TurnAsync(glide, ++turnVersion); return true;
    }

    private async Task TurnAsync(PreviewGlide mine, int version)
    {
        try
        {
            bool covered = await mine.Cover(); if (closing || version != turnVersion) return;
            holding = false; Update(); if (!covered || version != turnVersion) return;
            long began = Stopwatch.GetTimestamp(); while (!ShowsCurrent && Stopwatch.GetElapsedTime(began).TotalMilliseconds < TurnPatience) { await Task.Delay(8); if (closing || version != turnVersion) return; }
            bool late = !ShowsCurrent; if (late) turnedFor = int.MaxValue; // Its content will come by a turn of its own.
            await mine.Go();
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            if (closing) return; noGlide = true; holding = false; try { mine.Leave(); } catch (Exception again) when (again is COMException or InvalidOperationException) { } Update();
        }
    }
}
