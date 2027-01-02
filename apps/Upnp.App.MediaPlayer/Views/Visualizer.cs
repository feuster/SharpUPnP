using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace Upnp.App.MediaPlayer.Views;

/// <summary>Notices that pictures come too far apart.</summary>
internal sealed class Pace
{
    private double _time;
    private int _frames;

    public bool Slow { get; private set; }

    /// <param name="milliseconds">Since the picture before.</param>
    public void Add(double milliseconds)
    {
        // A long gap is a window that was away, not a slow computer.
        if (Slow || milliseconds > 500) return;
        _time += milliseconds;
        _frames++;
        if (_time < 3000) return;
        // Some 30 a second are meant; under 14 it is seen to stutter.
        Slow = _time / _frames > 70;
        (_time, _frames) = (0, 0);
    }
}

/// <summary>
/// Draws the levels of what plays: a turning field of bars, frequencies across and the moments before behind, or flat
/// bars with their peaks. Drawn by the render thread, so that nothing of the player waits for it; pictures it has no
/// time for are left out. The page draws the same (<c>app.js</c>): change both.
/// </summary>
public sealed class Visualizer : Control
{
    private const int Bands = Spectrum.Bands, Rows = SpectrumMotion.Rows;
    // The field of a computer that cannot keep up.
    private const int Coarse = 10;
    private const double Tilt = .5, Distance = 30, Height3D = 7, Half = .38;
    // Half the floor, and the height of bars the field is centred for: most are lower than the highest.
    private const double Edge = 7.9, Usual = 4;

    private readonly SpectrumMotion _motion = new();
    private readonly float[] _levels = new float[Bands];
    private readonly Pace _pace = new();
    private readonly bool _still = !Animates();
    private long _last, _drawn;
    private double _turn, _turned;
    // Windows counts such a wait in steps of some 16 ms: this gives about 30 pictures a second.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    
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
        if (_drawn != 0) _pace.Add(Stopwatch.GetElapsedTime(_drawn).TotalMilliseconds);
        _drawn = Stopwatch.GetTimestamp();
        var columns = !Bars && _pace.Slow ? Coarse : Bands;
        var rows = columns == Bands ? Rows : Coarse;
        // A copy: it is drawn on another thread while the levels go on.
        var levels = new float[columns * (Bars ? 2 : rows)];
        for (var column = 0; column < columns; column++)
        {
            if (Bars)
            {
                (levels[column], levels[columns + column]) = (_motion.Bars[column], _motion.Peaks[column]);
                continue;
            }
            for (var row = 0; row < rows; row++)
                for (var band = column * Bands / columns; band < (column + 1) * Bands / columns; band++)
                    levels[row * columns + column] = Math.Max(levels[row * columns + column], _motion.Row(row, band));
        }
        context.Custom(new Picture(new Rect(Bounds.Size), levels, columns, Bars, _turn));
    }

    private sealed class Picture(Rect bounds, float[] levels, int columns, bool bars, double turn) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } skia) return;
            using var lease = skia.Lease();
            using var paint = new SKPaint { IsAntialias = true };
            if (bars) DrawBars(lease.SkCanvas, paint);
            else DrawField(lease.SkCanvas, paint);
        }

        private void DrawBars(SKCanvas canvas, SKPaint paint)
        {
            var width = bounds.Width * .9 / columns;
            var height = bounds.Height * .8;
            var floor = bounds.Height * .9;
            for (var band = 0; band < columns; band++)
            {
                // The gap of a bar is split to both sides, so that the row stands in the middle.
                var x = bounds.Width * .05 + (band + .1) * width;
                var bar = levels[band] * height;
                paint.Color = Colour(band, columns, 1);
                canvas.DrawRect(SKRect.Create((float)x, (float)(floor - bar), (float)(width * .8), (float)bar), paint);
                paint.Color = SKColors.White;
                canvas.DrawRect(SKRect.Create((float)x, (float)(floor - levels[columns + band] * height - 3),
                    (float)(width * .8), 3), paint);
            }
        }

        private void DrawField(SKCanvas canvas, SKPaint paint)
        {
            var rows = levels.Length / columns;
            var (sin, cos) = Math.SinCos(turn);
            var (down, level) = Math.SinCos(Tilt);
            // Centred so, the turned field with full bars is about 30 wide and needs 19.8 of height.
            var scale = Math.Min(bounds.Width / 30, bounds.Height / 19.8) * Distance;
            // Fewer bars fill the same floor.
            var step = (double)Bands / columns;
            var half = Half * step;
            (double X, double Y) Project(double x, double y, double z)
            {
                var across = x * cos - z * sin;
                var into = x * sin + z * cos;
                var far = Distance + into * level - y * down;
                return (across / far, (y * level + into * down) / far);
            }

            // By perspective the turned field is not even around its middle: its outline is put in the middle instead.
            var corners = (from x in new[] { -Edge, Edge }
                           from y in new[] { 0, Usual }
                           from z in new[] { -Edge, Edge }
                           select Project(x, y, z)).ToArray();
            var centre = new Point(
                bounds.Width / 2 - (corners.Min(c => c.X) + corners.Max(c => c.X)) / 2 * scale,
                bounds.Height / 2 + (corners.Min(c => c.Y) + corners.Max(c => c.Y)) / 2 * scale);
            // The newest row in front.
            SKPoint Place(double x, double y, double z)
            {
                var (across, up) = Project(x, y, z);
                return new((float)(centre.X + across * scale), (float)(centre.Y - up * scale));
            }

            // All faces in one call: one by one they cost the processor far more.
            var points = new List<SKPoint>(columns * rows * 18);
            var colours = new List<SKColor>(columns * rows * 18);
            void Face(SKColor colour, SKPoint a, SKPoint b, SKPoint c, SKPoint d)
            {
                points.AddRange([a, b, c, a, c, d]);
                for (var i = 0; i < 6; i++) colours.Add(colour);
            }

            // Where the camera stands, in the field's own terms.
            var eye = -Distance * level * sin;
            double Across(int column) => (column - (columns - 1) / 2.0) * step;
            // In a row the ones further from the camera's side first; the rows from back to front.
            var order = Enumerable.Range(0, columns).OrderByDescending(column => Math.Abs(Across(column) - eye)).ToArray();
            for (var row = rows - 1; row >= 0; row--)
            foreach (var column in order)
            {
                double x = Across(column), z = (row - (rows - 1) / 2.0) * step;
                var h = .06 + levels[row * columns + column] * Height3D;
                var light = 1 - .6 * row / rows;
                var front = z - half;
                Face(Colour(column, columns, .72 * light), Place(x - half, 0, front), Place(x + half, 0, front),
                    Place(x + half, h, front), Place(x - half, h, front));
                // The side that faces the camera: by perspective it depends on where the bar stands.
                double? side = eye < x - half ? x - half : eye > x + half ? x + half : null;
                if (side is { } at)
                    Face(Colour(column, columns, .5 * light), Place(at, 0, z - half), Place(at, 0, z + half),
                        Place(at, h, z + half), Place(at, h, z - half));
                Face(Colour(column, columns, light), Place(x - half, h, z - half), Place(x + half, h, z - half),
                    Place(x + half, h, z + half), Place(x - half, h, z + half));
            }
            using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, [.. points], [.. colours]);
            paint.Color = SKColors.White;
            canvas.DrawVertices(vertices, SKBlendMode.Dst, paint);
        }

        // From blue in the deep to red in the high ones.
        private static SKColor Colour(int column, int columns, double light) =>
            SKColor.FromHsv((float)(220 - 220.0 * column / (columns - 1)), 85, (float)(100 * light));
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
