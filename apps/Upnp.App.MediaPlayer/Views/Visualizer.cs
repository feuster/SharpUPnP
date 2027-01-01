using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace Upnp.App.MediaPlayer.Views;

/// <summary>
/// Draws the levels of what plays: a turning field of bars, frequencies across and the moments before behind, or flat
/// bars with their peaks. The page draws the same (<c>app.js</c>): change both.
/// </summary>
public sealed class Visualizer : Control
{
    private const int Bands = Spectrum.Bands, Rows = SpectrumMotion.Rows;
    private const double Tilt = .5, Distance = 30, Height3D = 7, Half = .38;

    private static readonly IBrush[,,] Faces = MakeFaces();
    private static readonly IBrush[] Flat = [.. Enumerable.Range(0, Bands).Select(band => Brush(Hue(band), 1))];

    private readonly SpectrumMotion _motion = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly float[] _levels = new float[Bands];
    private readonly (double Depth, int Row, int Band)[] _order = new (double, int, int)[Bands * Rows];
    private readonly bool _still = !Animates();
    private long _last;
    private double _turn, _turned;

    public ISound? Sound { get; set; }
    public bool Bars { get; set; }

    public Visualizer() => _timer.Tick += (_, _) => Step();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty) return;
        _last = Stopwatch.GetTimestamp();
        if (IsVisible) _timer.Start();
        else _timer.Stop();
    }

    private void Step()
    {
        var seconds = Math.Min(.2, Stopwatch.GetElapsedTime(_last).TotalSeconds);
        _last = Stopwatch.GetTimestamp();
        // Nothing to see while minimised; the analysis goes on.
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized }) return;
        var heard = Sound?.TryLevels(_levels) == true;
        if (!heard) Array.Clear(_levels);
        // Paused and sunk to the floor: nothing moves, and nothing is drawn again.
        if (!heard && _motion.Peaks.All(peak => peak <= 0) && Enumerable.Range(0, Bands)
            .All(band => _motion.Row(Rows - 1, band) <= 0)) return;
        _motion.Step(_levels, seconds);
        if (heard && !_still)
        {
            // To and fro: the front never turns away.
            _turned += seconds;
            _turn = .6 * Math.Sin(_turned / 8);
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (Bars) DrawBars(context);
        else DrawField(context);
    }

    private void DrawBars(DrawingContext context)
    {
        var width = Bounds.Width * .9 / Bands;
        var height = Bounds.Height * .8;
        var floor = Bounds.Height * .9;
        for (var band = 0; band < Bands; band++)
        {
            var x = Bounds.Width * .05 + band * width;
            var bar = _motion.Bars[band] * height;
            context.FillRectangle(Flat[band], new Rect(x, floor - bar, width * .8, bar));
            context.FillRectangle(Brushes.White, new Rect(x, floor - _motion.Peaks[band] * height - 3, width * .8, 3));
        }
    }

    private void DrawField(DrawingContext context)
    {
        var (sin, cos) = Math.SinCos(_turn);
        var (down, level) = Math.SinCos(Tilt);
        // The turned field with full bars is about 30 wide and 17 high.
        var scale = Math.Min(Bounds.Width / 30, Bounds.Height / 17) * Distance;
        var centre = new Point(Bounds.Width / 2, Bounds.Height * .55);
        // The newest row in front.
        Point Place(double x, double y, double z)
        {
            var across = x * cos - z * sin;
            var into = x * sin + z * cos;
            var up = y * level + into * down;
            var far = Distance + into * level - y * down;
            return new(centre.X + across * scale / far, centre.Y - up * scale / far);
        }

        for (var row = 0; row < Rows; row++)
            for (var band = 0; band < Bands; band++)
                _order[row * Bands + band] = ((band - 7.5) * sin + (row - 7.5) * cos, row, band);
        // The far ones first.
        Array.Sort(_order, (a, b) => b.Depth.CompareTo(a.Depth));

        foreach (var (_, row, band) in _order)
        {
            double x = band - 7.5, z = row - 7.5, h = .06 + _motion.Row(row, band) * Height3D;
            var side = sin >= 0 ? x + Half : x - Half;
            // The face towards the front of the field.
            var front = cos >= 0 ? z - Half : z + Half;
            Face(context, Faces[band, row, 1], Place(x - Half, 0, front), Place(x + Half, 0, front),
                Place(x + Half, h, front), Place(x - Half, h, front));
            if (Math.Abs(sin) > .02)
                Face(context, Faces[band, row, 2], Place(side, 0, z - Half), Place(side, 0, z + Half),
                    Place(side, h, z + Half), Place(side, h, z - Half));
            Face(context, Faces[band, row, 0], Place(x - Half, h, z - Half), Place(x + Half, h, z - Half),
                Place(x + Half, h, z + Half), Place(x - Half, h, z + Half));
        }
    }

    private static void Face(DrawingContext context, IBrush brush, Point a, Point b, Point c, Point d)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(a, true);
            path.LineTo(b);
            path.LineTo(c);
            path.LineTo(d);
            path.EndFigure(true);
        }
        context.DrawGeometry(brush, null, geometry);
    }

    // From blue in the deep to red in the high ones.
    private static double Hue(int band) => 220 - 220.0 * band / (Bands - 1);

    private static ImmutableSolidColorBrush Brush(double hue, double light) =>
        new(new HsvColor(1, hue, .85, light).ToRgb());

    // Top, front and side of a bar, darker towards the back.
    private static IBrush[,,] MakeFaces()
    {
        var faces = new IBrush[Bands, Rows, 3];
        double[] shade = [1, .72, .5];
        for (var band = 0; band < Bands; band++)
            for (var row = 0; row < Rows; row++)
                for (var face = 0; face < 3; face++)
                    faces[band, row, face] = Brush(Hue(band), shade[face] * (1 - .6 * row / Rows));
        return faces;
    }

    // Windows can be told to show no animations; elsewhere there is no one place to ask.
    private static bool Animates()
    {
        if (!OperatingSystem.IsWindows()) return true;
        var animates = 1;
        return !SystemParametersInfo(0x1042, 0, ref animates, 0) || animates != 0;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref int value, uint change);
}
