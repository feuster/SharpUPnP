namespace Upnp.App.MediaPlayer;

/// <summary>
/// The levels of a piece of sound in logarithmic bands. The same rule is in the web page (visualizer in
/// <c>app.js</c>): change both.
/// </summary>
public static class Spectrum
{
    public const int Bands = 16;
    public const int Samples = 2048;
    private const double Lowest = 40, Highest = 16000;
    // What is this far below full scale shows nothing.
    private const double Floor = -60;

    /// <summary>
    /// <paramref name="levels"/> gets a value from 0 to 1 per band, the loudest frequency in it counting.
    /// </summary>
    /// <param name="samples"><see cref="Samples"/> values from -1 to 1.</param>
    public static void Levels(ReadOnlySpan<float> samples, int rate, Span<float> levels)
    {
        Span<double> re = stackalloc double[Samples], im = stackalloc double[Samples];
        for (var i = 0; i < Samples; i++)
        {
            // Hann's window, and no step at the ends.
            re[i] = samples[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Samples));
            im[i] = 0;
        }
        Transform(re, im);
        for (var band = 0; band < Bands; band++)
        {
            var from = Bin(band, rate);
            var to = Math.Max(from + 1, Bin(band + 1, rate));
            double most = 0;
            for (var k = from; k < to && k < Samples / 2; k++) most = Math.Max(most, re[k] * re[k] + im[k] * im[k]);
            // A sine at full scale is 0 dB: the window halves it, and half of it is in each half of the spectrum.
            var decibel = 20 * Math.Log10(Math.Sqrt(most) * 4 / Samples + 1e-12);
            levels[band] = (float)Math.Clamp(1 - decibel / Floor, 0, 1);
        }
    }

    private static int Bin(int band, int rate) =>
        (int)Math.Round(Lowest * Math.Pow(Highest / Lowest, (double)band / Bands) * Samples / rate);

    // Radix 2, in place.
    private static void Transform(Span<double> re, Span<double> im)
    {
        for (int i = 1, j = 0; i < re.Length; i++)
        {
            var bit = re.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j |= bit;
            if (i >= j) continue;
            (re[i], re[j]) = (re[j], re[i]);
            (im[i], im[j]) = (im[j], im[i]);
        }
        for (var size = 2; size <= re.Length; size <<= 1)
        {
            var (stepRe, stepIm) = (Math.Cos(-2 * Math.PI / size), Math.Sin(-2 * Math.PI / size));
            for (var start = 0; start < re.Length; start += size)
            {
                double turnRe = 1, turnIm = 0;
                for (int a = start, b = start + size / 2; a < start + size / 2; a++, b++)
                {
                    var (x, y) = (re[b] * turnRe - im[b] * turnIm, re[b] * turnIm + im[b] * turnRe);
                    (re[b], im[b]) = (re[a] - x, im[a] - y);
                    (re[a], im[a]) = (re[a] + x, im[a] + y);
                    (turnRe, turnIm) = (turnRe * stepRe - turnIm * stepIm, turnRe * stepIm + turnIm * stepRe);
                }
            }
        }
    }
}

/// <summary>
/// What is drawn: bars that jump up and sink slowly, their peaks, and the rows of the moments before. All by the
/// time that has passed, not by the pictures drawn.
/// </summary>
public sealed class SpectrumMotion
{
    public const int Rows = 16;
    // Of the full height per second.
    private const float Fall = 1.6f, PeakFall = .5f;
    private const double PeakHold = .5, RowEvery = .08;

    private readonly float[,] _rows = new float[Rows, Spectrum.Bands];
    private readonly double[] _held = new double[Spectrum.Bands];
    private double _since;

    public float[] Bars { get; } = new float[Spectrum.Bands];
    public float[] Peaks { get; } = new float[Spectrum.Bands];

    /// <summary>Row 0 is now.</summary>
    public float Row(int row, int band) => row == 0 ? Bars[band] : _rows[row, band];

    public void Step(ReadOnlySpan<float> levels, double seconds)
    {
        _since += seconds;
        if (_since >= RowEvery)
        {
            _since = 0;
            for (var row = Rows - 1; row > 0; row--)
                for (var band = 0; band < Spectrum.Bands; band++)
                    _rows[row, band] = row == 1 ? Bars[band] : _rows[row - 1, band];
        }
        for (var band = 0; band < Spectrum.Bands; band++)
        {
            Bars[band] = Math.Max(levels[band], Bars[band] - (float)(Fall * seconds));
            if (Bars[band] >= Peaks[band]) (Peaks[band], _held[band]) = (Bars[band], PeakHold);
            else if ((_held[band] -= seconds) <= 0) Peaks[band] = Math.Max(Bars[band], Peaks[band] - (float)(PeakFall * seconds));
        }
    }
}
