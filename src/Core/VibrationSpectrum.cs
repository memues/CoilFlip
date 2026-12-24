using System.Numerics;

namespace OrbitSoundCapture;

/// <summary>Estimates a dominant line in the original 4 kHz OVB1 sensor data.</summary>
public static class VibrationSpectrum
{
    private const int Size = 4096, Hop = Size / 2;
    private const double BinHz = VibrationProtocol.SampleRate / (double)Size;
    private const double LowHz = 20, HighHz = 1800, MinPeakCounts = 1.5;
    private static readonly double[] Window = new double[Size];
    private static readonly int[] Reverse = new int[Size];
    private static readonly Complex[] Roots = new Complex[Size / 2];

    static VibrationSpectrum()
    {
        for (int i = 0; i < Size; i++)
        {
            double phase = Math.Tau * i / Size;
            Window[i] = 0.5 - 0.5 * Math.Cos(phase);
            Reverse[i] = (Reverse[i >> 1] >> 1) | ((i & 1) * (Size / 2));
            if (i < Roots.Length) Roots[i] = Complex.FromPolarCoordinates(1, -phase);
        }
    }

    /// <summary>
    /// Returns the strongest sufficiently prominent peak from 20 to 1,800 Hz.
    /// Returns null for less than 1.024 s, invalid ADC codes or no clear peak.
    /// A detected harmonic need not equal the mechanical rotation frequency.
    /// </summary>
    public static double? DominantHz(ushort[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length < Size || samples.AsSpan().ContainsAnyExceptInRange((ushort)0, (ushort)4095))
            return null;

        var data = new Complex[Size];
        var power = new double[Size / 2 + 1];
        int frames = 1 + (samples.Length - Size) / Hop;
        int padding = (samples.Length - Size) % Hop / 2;
        for (int frame = 0; frame < frames; frame++)
        {
            int start = padding + frame * Hop;
            int sum = 0;
            for (int i = 0; i < Size; i++) sum += samples[start + i];
            double mean = sum / (double)Size;
            for (int i = 0; i < Size; i++)
                data[Reverse[i]] = new Complex((samples[start + i] - mean) * Window[i], 0);
            Transform(data);
            for (int k = 0; k < power.Length; k++)
                power[k] += data[k].Real * data[k].Real + data[k].Imaginary * data[k].Imaginary;
        }

        // Welch power sum. Ratios cancel the frame count. The amplitude check
        // below includes it and the Hann window's coherent and noise gains.
        int first = (int)Math.Round(LowHz / BinHz), last = (int)Math.Round(HighHz / BinHz);
        double band = 0;
        for (int k = first; k <= last; k++) band += power[k];
        double required = 20 * band / (last - first + 1);
        double? best = null;
        double bestPower = 0;
        Span<double> nearby = stackalloc double[40];
        for (int k = first; k <= last; k++)
        {
            double p = power[k], left = power[k - 1], right = power[k + 1];
            if (p <= required || p < left || p < right) continue;

            // Three main-lobe bins approximate the sinusoid's peak ADC counts
            // even when a tone sits halfway between FFT bins.
            double peakSquared = (left + p + right) * 16 / (1.5 * Size * Size * frames);
            if (peakSquared < MinPeakCounts * MinPeakCounts || peakSquared <= bestPower) continue;

            // Require local contrast as well as global prominence, so a broad
            // colored noise band cannot easily become a frequency estimate.
            int n = 0;
            for (int d = 3; d <= 22; d++)
            {
                if (k - d > 0) nearby[n++] = power[k - d];
                if (k + d < power.Length) nearby[n++] = power[k + d];
            }
            nearby[..n].Sort();
            if (p < 20 * nearby[n / 2]) continue;

            // The three Hann-lobe magnitudes yield a fractional bin position.
            double a = Math.Sqrt(left), b = Math.Sqrt(p), c = Math.Sqrt(right);
            double hz = BinHz * (k + 2 * (c - a) / (a + 2 * b + c));
            if (hz < LowHz - 0.01 || hz > HighHz + 0.01) continue;
            best = Math.Clamp(hz, LowHz, HighHz);
            bestPower = peakSquared;
        }
        return best;
    }

    // Radix-2 forward FFT on samples already placed in bit-reversed order.
    private static void Transform(Complex[] data)
    {
        for (int width = 2; width <= Size; width *= 2)
        {
            int half = width / 2, step = Size / width;
            for (int block = 0; block < Size; block += width)
            {
                for (int j = 0; j < half; j++)
                {
                    int a = block + j, b = a + half;
                    Complex odd = Roots[j * step] * data[b];
                    data[b] = data[a] - odd;
                    data[a] += odd;
                }
            }
        }
    }
}
