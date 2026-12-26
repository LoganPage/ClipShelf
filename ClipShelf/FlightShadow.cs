using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

/// <summary>
/// The shadow of a flying window. It is the system's own, taken from the screen (within 3 of 255 at every size tried): corners of a
/// fixed size, sides stretched between them; deeper for the active window.
/// </summary>
internal sealed class FlightShadow : FrameworkElement
{
    /// <summary>How far it reaches past the window.</summary>
    internal const double Reach = 72, ReachBelow = 96;
    internal const double Inside = 24;
    private static readonly Lazy<ImageSource[,]> Active = new(() => Cut("active")), Resting = new(() => Cut("resting"));
    private Rect place;
    private double strength;
    private bool active;
    internal double Strength => strength;

    internal FlightShadow() { IsHitTestVisible = false; RenderOptions.SetEdgeMode(this, EdgeMode.Aliased); }

    internal void Cast(Rect around, double much, bool deep)
    {
        much = Math.Clamp(much, 0, 1); if (around == place && much == strength && deep == active || much == 0 && strength == 0) return;
        place = around; strength = much; active = deep; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (strength <= 0 || place.Width < 1 || place.Height < 1) return;
        double inX = Math.Min(Inside, place.Width / 2), inY = Math.Min(Inside, place.Height / 2); var parts = (active ? Active : Resting).Value;
        double[] x = [place.Left - Reach, place.Left + inX, place.Right - inX, place.Right + Reach], y = [place.Top - Reach, place.Top + inY, place.Bottom - inY, place.Bottom + ReachBelow];
        drawing.PushOpacity(strength);
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++)
            if ((row != 1 || column != 1) && x[column + 1] > x[column] && y[row + 1] > y[row])
                drawing.DrawImage(parts[row, column], new Rect(new Point(x[column], y[row]), new Point(x[column + 1], y[row + 1])));
        drawing.Pop();
    }

    /// <summary>Black, as deep as the shadow is at each point, at twice the size.</summary>
    internal static (byte[] Pixels, int Wide, int High) Pixels(string name)
    {
        // The file holds only how black each point is, at twice the size.
        var file = new BitmapImage(new Uri($"pack://application:,,,/ClipShelf;component/Assets/shadow-{name}.png")); var grey = new FormatConvertedBitmap(file, PixelFormats.Gray8, null, 0);
        int wide = grey.PixelWidth, high = grey.PixelHeight; var deep = new byte[wide * high]; grey.CopyPixels(deep, wide, 0); var pixels = new byte[deep.Length * 4]; for (int at = 0; at < deep.Length; at++) pixels[at * 4 + 3] = deep[at];
        return (pixels, wide, high);
    }

    private static ImageSource[,] Cut(string name)
    {
        var (pixels, wide, high) = Pixels(name);
        var whole = BitmapSource.Create(wide, high, 96, 96, PixelFormats.Pbgra32, null, pixels, wide * 4); whole.Freeze();
        const int side = (int)((Reach + Inside) * 2), foot = (int)((ReachBelow + Inside) * 2);
        int[] across = [0, side, wide - side, wide], down = [0, side, high - foot, high]; var parts = new ImageSource[3, 3];
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) { var part = new CachedBitmap(new CroppedBitmap(whole, new Int32Rect(across[column], down[row], across[column + 1] - across[column], down[row + 1] - down[row])), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); part.Freeze(); parts[row, column] = part; }
        return parts;
    }
}

/// <summary>
/// Carries the shadow in a clear window of its own, under the picture. The system's shadow cannot fade: it is there or not. So this one
/// is made exactly the same, and the two change places so that both take effect in the same refresh.
/// </summary>
internal sealed class ShadowSheet : IDisposable
{
    private readonly FlightShadow shadow = new();
    private readonly System.Windows.Controls.Canvas sky = new();
    private Window? window;
    private Rect field;
    private double scale = 1;
    /// <summary>This one is seen, not the system's.</summary>
    internal bool Ours { get; private set; }
    internal double Strength => Ours ? shadow.Strength : 0;
    internal Window? Window => window;

    /// <summary>Under <paramref name="picture"/>, wide enough for a shadow anywhere in <paramref name="way"/> (pixels on the screen).</summary>
    internal void Stand(Window picture, Rect way, double scale)
    {
        this.scale = scale; if (window is null) { sky.Children.Add(shadow); window = DockFlight.Make(sky); window.IsHitTestVisible = false; }
        way = new Rect(new Point(way.Left - FlightShadow.Reach * scale, way.Top - FlightShadow.Reach * scale), new Point(way.Right + FlightShadow.Reach * scale, way.Bottom + FlightShadow.ReachBelow * scale));
        field = new Rect(Math.Floor(way.X), Math.Floor(way.Y), Math.Ceiling(way.Width) + 1, Math.Ceiling(way.Height) + 1); window.Topmost = picture.Topmost;
        Lift(picture);
    }

    internal void Lift(Window picture)
    {
        if (window is null) return; nint own = new WindowInteropHelper(window).EnsureHandle(); SetWindowLong(own, -20, GetWindowLong(own, -20) | 0x20);
        void Set() => SetWindowPos(own, new WindowInteropHelper(picture).Handle, Ours ? (int)field.X : Away, (int)field.Y, (int)field.Width, (int)field.Height, 0x10);
        Set(); if (!window.IsVisible) { window.Show(); Set(); }
    }

    /// <param name="around">The window it belongs to, in pixels on the screen.</param>
    internal void Cast(Rect around, double much, bool active) => shadow.Cast(new Rect((around.X - field.X) / scale, (around.Y - field.Y) / scale, around.Width / scale, around.Height / scale), much, active);

    /// <summary>Changes over: <paramref name="window"/> hides the real window, or shows it, in the same refresh.</summary>
    internal void Hand(bool ours, Action<Action<nint, int, int>?> window)
    {
        // Filmed on a screen: cloaking both leaves one refresh with no shadow or with two. Moving this one, then switching the window, never did.
        window((real, x, y) => { _ = DwmFlush(); Ours = ours; Put(); if (real != 0) SetWindowPos(real, 0, x, y, 0, 0, 0x1 | 0x4 | 0x10); });
    }

    internal void Hide() { Ours = false; Put(); shadow.Cast(default, 0, false); window?.Hide(); }
    private const int Away = -30000; // Drawn all the time, only not where anyone looks.
    private void Put() { if (window is not null) SetWindowPos(new WindowInteropHelper(window).EnsureHandle(), 0, Ours ? (int)field.X : Away, (int)field.Y, 0, 0, 0x1 | 0x4 | 0x10); }
    public void Dispose() { window?.Close(); window = null; Ours = false; }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
}
