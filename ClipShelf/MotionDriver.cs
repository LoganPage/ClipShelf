using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>A single render-loop owner for all interruptible WPF motion on the UI dispatcher.</summary>
internal sealed class MotionDriver
{
    private sealed class Channel
    {
        internal required WeakReference<DependencyObject> Owner;
        internal required string Name;
        internal required MotionValue Value;
        internal required Action<double> Apply;
        internal Action? Completed;
        internal int Version;
        internal bool Fresh = true;
        internal double Delay;
    }

    // A motion that starts on a frame with heavy layout work (a filter change
    // rebuilding rows) must not spend that stall as its first step, or the
    // first visible frame lands far from the start value.
    private const double FirstStepLimit = 1.0 / 60;
    private const double StallStep = 1.0 / 28;

    private static readonly ConditionalWeakTable<System.Windows.Threading.Dispatcher, MotionDriver> drivers = new();
    internal static MotionDriver Current => drivers.GetValue(Application.Current.Dispatcher, _ => new MotionDriver());

    private readonly List<Channel> channels = new();
    private bool rendering;
    private readonly FrameClock clock = new();
    internal int ActiveCount => channels.Count;
    internal bool IsRendering => rendering;

    internal void Animate(DependencyObject owner, string name, double presentedValue, double target,
        MotionSpec spec, Action<double> apply, Action? completed = null, double delay = 0)
    {
        Channel? channel = channels.FirstOrDefault(candidate => candidate.Name == name
            && candidate.Owner.TryGetTarget(out var existing) && ReferenceEquals(existing, owner));
        if (channel is null)
        {
            channel = new Channel
            {
                Owner = new(owner), Name = name, Value = new MotionValue(presentedValue, spec), Apply = apply
            };
            channels.Add(channel);
        }
        else
        {
            channel.Apply = apply;
        }
        channel.Delay = delay;
        channel.Completed = completed;
        channel.Version++;
        channel.Value.Retarget(target, spec);
        if (!channel.Value.IsActive)
        {
            apply(target);
            channels.Remove(channel);
            completed?.Invoke();
            StopIfIdle();
            return;
        }
        Start();
    }

    internal void Snap(DependencyObject owner, string name, double value, Action<double> apply)
    {
        Cancel(owner, name);
        apply(value);
    }

    internal void Cancel(DependencyObject owner, string? name = null)
    {
        channels.RemoveAll(channel => (!channel.Owner.TryGetTarget(out var existing) || ReferenceEquals(existing, owner))
            && (name is null || channel.Name == name));
        StopIfIdle();
    }

    internal bool HasChannel(DependencyObject owner, string name)
        => channels.Any(channel => channel.Name == name && channel.Owner.TryGetTarget(out var existing) && ReferenceEquals(existing, owner));

    internal bool HasChannels(DependencyObject owner)
        => channels.Any(channel => channel.Owner.TryGetTarget(out var existing) && ReferenceEquals(existing, owner));

    internal void CancelAll()
    {
        channels.Clear();
        StopIfIdle();
    }

    private void Start()
    {
        if (rendering) return;
        clock.Start();
        CompositionTarget.Rendering += OnRendering;
        rendering = true;
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (!clock.TryAdvance(args, out double elapsed)) return;
        // After a stall the panel's motion goes on from where it was seen instead of leaping over the lost time.
        if (RuntimeFeatureSwitches.PanelLayout) elapsed = Math.Min(elapsed, StallStep);
        // Apply callbacks can synchronously change visual state and cancel/retarget other
        // channels. Iterate a stable snapshot and verify ownership before removing.
        foreach (Channel channel in channels.ToArray())
        {
            if (!channels.Contains(channel)) continue;
            if (!channel.Owner.TryGetTarget(out var owner)
                || owner is FrameworkElement element && (!element.IsLoaded || !element.IsVisible))
            {
                channels.Remove(channel);
                if (owner is FrameworkElement hidden && hidden.IsLoaded && !hidden.IsVisible)
                {
                    channel.Value.Snap(channel.Value.Target);
                    channel.Apply(channel.Value.Target);
                    channel.Completed?.Invoke();
                }
                continue;
            }
            int version = channel.Version;
            double step = channel.Fresh ? Math.Min(elapsed, FirstStepLimit) : elapsed;
            channel.Fresh = false;
            step *= RuntimeFeatureSwitches.MotionTimeScale;
            if (channel.Delay > 0)
            {
                // A staggered channel holds its start value; the frame that ends the wait spends the remainder.
                channel.Delay -= step;
                if (channel.Delay >= 0) continue;
                step = -channel.Delay;
                channel.Delay = 0;
            }
            double value = channel.Value.Advance(step);
            channel.Apply(value);
            if (!channels.Contains(channel) || channel.Value.IsActive || version != channel.Version) continue;
            channels.Remove(channel);
            channel.Completed?.Invoke();
        }
        StopIfIdle();
    }

    private void StopIfIdle()
    {
        if (!rendering || channels.Count != 0) return;
        CompositionTarget.Rendering -= OnRendering;
        rendering = false;
    }
}
