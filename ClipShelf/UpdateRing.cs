using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ClipShelf;

/// <summary>
/// The one sign of an update, small beside the source and large in the settings: a ring that fills with the download, with
/// what is due inside it. It turns while nobody can say how long something takes, closes when it is done, and is red when it failed.
/// </summary>
internal sealed class UpdateRing : FrameworkElement
{
    internal static readonly DependencyProperty InkProperty = Brushed("Ink"), TrackProperty = Brushed("Track"), WrongProperty = Brushed("Wrong"), QuietProperty = Brushed("Quiet");
    private static DependencyProperty Brushed(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(UpdateRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private enum Sign { None, Look, Arrow, Number, Tick, Bang }
    // In a field of 16.
    private static readonly Geometry Arrow = Line("M8,4.6 V11.2 M5.2,8.5 L8,11.3 L10.8,8.5"), Look = Line("M7.3,4.6 A2.7,2.7 0 1 1 7.29,4.6 M9.3,9.3 L11.4,11.4"), Bang = Line("M8,4.7 V8.7 M8,11.2 V11.3");
    private static Geometry Line(string data) { var line = Geometry.Parse(data); line.Freeze(); return line; }

    private readonly bool large;
    private readonly FrameClock clock = new();
    private Sign sign = Sign.None, before = Sign.None;
    private double fill, change = 1, angle, shake;
    private bool turning, wrong, ticking;
    internal double Filled => fill;
    internal bool Turning => turning;
    internal string Shown => sign.ToString();

    internal UpdateRing(double size, bool large)
    {
        this.large = large; Width = Height = size; IsHitTestVisible = false; VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(InkProperty, "AccentBrush"); SetResourceReference(TrackProperty, "PanelTrackBrush"); SetResourceReference(WrongProperty, "PanelCloseBrush"); SetResourceReference(QuietProperty, "MutedBrush");
        IsVisibleChanged += (_, _) => Tick(); Unloaded += (_, _) => Tick(false); Loaded += (_, _) => Tick();
    }

    /// <param name="looking">The network is being asked whether there is anything new.</param>
    /// <param name="latest">It was asked, and there is nothing.</param>
    internal void Show(UpdateStep step, double percent, bool looking = false, bool latest = false)
    {
        Sign next = step switch
        {
            UpdateStep.None => latest ? Sign.Tick : Sign.Look, UpdateStep.Offered => Sign.Arrow, UpdateStep.Downloading => large ? Sign.Number : Sign.Arrow,
            UpdateStep.Failed => Sign.Bang, UpdateStep.Ready => Sign.Tick, _ => large ? Sign.None : Sign.Arrow,
        };
        if (looking) next = Sign.Look;
        turning = looking || step is UpdateStep.Checking or UpdateStep.Installing;
        bool failed = step == UpdateStep.Failed; if (failed && !wrong && Moves) MotionDriver.Current.Animate(this, "shake", 1, 0, MotionTokens.Drawer, value => { shake = value; InvalidateVisual(); });
        wrong = failed;
        if (next != sign)
        {
            before = sign; sign = next;
            if (!Moves || before == Sign.None && !IsLoaded) { MotionDriver.Current.Cancel(this, "sign"); change = 1; } else { change = 0; MotionDriver.Current.Animate(this, "sign", 0, 1, MotionTokens.Drawer, value => { change = value; InvalidateVisual(); }); }
        }
        double to = turning || step is UpdateStep.Ready or UpdateStep.Failed || latest ? 1 : step == UpdateStep.Downloading ? Math.Clamp(percent / 100, 0, 1) : 0;
        if (!Moves) { MotionDriver.Current.Cancel(this, "fill"); fill = to; }
        else if (Math.Abs(to - aim) > .0001 || fill != to) MotionDriver.Current.Animate(this, "fill", fill, to, MotionTokens.Drawer, value => { fill = value; InvalidateVisual(); });
        aim = to; Tick(); InvalidateVisual();
    }
    private double aim;
    private bool Moves => IsLoaded && IsVisible && MotionPolicy.Allows(MotionDomain.Overlay);

    private void Tick(bool may = true)
    {
        bool run = may && turning && Moves; if (run == ticking) return; ticking = run;
        if (run) { clock.Start(); CompositionTarget.Rendering += Turn; } else CompositionTarget.Rendering -= Turn;
    }
    private void Turn(object? sender, EventArgs e) { if (!clock.TryAdvance(e, out double seconds)) return; angle = (angle + seconds * 300) % 360; InvalidateVisual(); }

    protected override void OnRender(DrawingContext drawing)
    {
        double size = Math.Min(ActualWidth, ActualHeight), thick = large ? 3 : 1.6, radius = (size - thick) / 2; if (radius <= 0) return;
        var middle = new Point(ActualWidth / 2, ActualHeight / 2); Brush ink = wrong ? (Brush)GetValue(WrongProperty) : (Brush)GetValue(InkProperty), quiet = sign == Sign.Look && !turning ? (Brush)GetValue(QuietProperty) : ink;
        if (ink is null || GetValue(TrackProperty) is not Brush track) return;
        if (shake > 0) drawing.PushTransform(new TranslateTransform(Math.Sin(shake * Math.PI * 5) * shake * size * .08, 0));
        // Small, an offered update is a whole ring in its colour: a grey one would hardly be seen.
        bool whole = !large && sign == Sign.Arrow && aim == 0 && fill < .005;
        drawing.DrawEllipse(null, Round(whole ? ink : track, thick), middle, radius, radius);
        double part = turning ? Math.Min(fill, .28) : fill;
        if (part > .005 && !whole)
        {
            if (part >= .999) drawing.DrawEllipse(null, Round(ink, thick), middle, radius, radius);
            else
            {
                double from = turning ? angle : 0; Point At(double degrees) => new(middle.X + radius * Math.Sin(degrees * Math.PI / 180), middle.Y - radius * Math.Cos(degrees * Math.PI / 180));
                var arc = new StreamGeometry(); using (var draw = arc.Open()) { draw.BeginFigure(At(from), false, false); draw.ArcTo(At(from + part * 360), new Size(radius, radius), 0, part > .5, SweepDirection.Clockwise, true, false); } drawing.DrawGeometry(null, Round(ink, thick), arc);
            }
        }
        if (change < 1) Draw(before, 1 - Math.Min(1, change * 2), 1, 0);
        Draw(sign, Math.Clamp(change * 1.5, 0, 1), change, sign == Sign.Arrow ? (change - 1) * size * .22 : 0);
        if (shake > 0) drawing.Pop();

        void Draw(Sign what, double seen, double drawn, double low)
        {
            if (what == Sign.None || seen <= 0) return;
            double unit = size / (large ? 20 : 16); drawing.PushOpacity(seen); drawing.PushTransform(new TranslateTransform(middle.X, middle.Y + low));
            if (what == Sign.Number)
            {
                var text = new FormattedText($"{Math.Round(fill * 100):0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size * .25, ink, null, TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                drawing.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
            }
            else
            {
                drawing.PushTransform(new ScaleTransform(unit, unit)); drawing.PushTransform(new TranslateTransform(-8, -8));
                var pen = Round(quiet, (large ? 2.2 : 1.5) / unit);
                if (what == Sign.Tick)
                {
                    // Written, not shown: down to the corner, then up.
                    Point a = new(4.9, 8.3), b = new(7.1, 10.5), c = new(11.2, 5.9); double first = Math.Clamp(drawn / .4, 0, 1), second = Math.Clamp((drawn - .4) / .6, 0, 1);
                    drawing.DrawLine(pen, a, a + (b - a) * first); if (second > 0) drawing.DrawLine(pen, b, b + (c - b) * second);
                }
                else drawing.DrawGeometry(null, pen, what == Sign.Arrow ? Arrow : what == Sign.Look ? Look : Bang);
                drawing.Pop(); drawing.Pop();
            }
            drawing.Pop(); drawing.Pop();
        }
    }
    private static Pen Round(Brush brush, double thick) => new(brush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
}
