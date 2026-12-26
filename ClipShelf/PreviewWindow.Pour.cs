using System;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ClipShelf;

/// <summary>
/// A long text is there at once with its first screens; the rest is laid out below in small steps, between the user's own.
/// Laying out all of it first stopped the whole window for as long as that took.
/// </summary>
public sealed partial class PreviewWindow
{
    private const int FirstPart = 2400;
    private string? pouring;
    private int poured, pourTurn, pourStep;
    private string? numbersWaiting;
    internal bool Pouring => pouring is not null;

    private void PourText(string whole)
    {
        pourTurn++; pouring = null; numbersWaiting = null;
        scroll.VerticalScrollBarVisibility = Fits && whole.Length > FirstPart ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto; // Coming later, the bar would make it all narrower once more.
        if (!Fits || whole.Length <= FirstPart) { textContent.Text = whole; return; }
        pouring = whole; poured = Whole(whole, FirstPart); pourStep = 600; textContent.Text = whole[..poured]; Next(pourTurn);
    }

    /// <summary>Never between two halves of one sign or of one line end.</summary>
    private static int Whole(string text, int at)
    {
        if (at >= text.Length) return text.Length;
        while (at < text.Length && (char.IsLowSurrogate(text[at]) || text[at] == '\n' && text[at - 1] == '\r')) at++;
        return at;
    }

    private void Next(int mine) => Dispatcher.BeginInvoke(() =>
    {
        if (mine != pourTurn || pouring is not { } whole || closing) return;
        // Movement goes first.
        if (flight is { Landed: false } || MotionDriver.Current.HasChannels(textPanel)) { var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) }; wait.Tick += (_, _) => { wait.Stop(); Next(mine); }; wait.Start(); return; }
        long began = Stopwatch.GetTimestamp(); int to = Whole(whole, Math.Min(whole.Length, poured + pourStep));
        textContent.AppendText(whole[poured..to]); poured = to; textContent.UpdateLayout();
        double took = Stopwatch.GetElapsedTime(began).TotalMilliseconds; pourStep = Math.Clamp((int)(pourStep * 8 / Math.Max(1, took)), 200, 6000);
        if (poured >= whole.Length) Poured(); else Next(mine);
    }, DispatcherPriority.Background);

    private void Poured()
    {
        pouring = null; if (numbersWaiting is { } numbers) { numbersWaiting = null; lineNumbers.Text = numbers; }
    }

    /// <summary>For what needs the whole text now: finding, choosing all, going back to where one was.</summary>
    private void PourAll()
    {
        if (pouring is not { } whole) return;
        pourTurn++; textContent.AppendText(whole[poured..]); poured = whole.Length; Poured();
    }

    private void ShowLineNumbers(string numbers)
    {
        numbersWaiting = null; if (pouring is null) { lineNumbers.Text = numbers; return; }
        int lines = 0, at = 0; while (at < numbers.Length && lines < 200) if (numbers[at++] == '\n') lines++;
        lineNumbers.Text = numbers[..at].TrimEnd('\n'); if (at < numbers.Length) numbersWaiting = numbers;
    }
}
