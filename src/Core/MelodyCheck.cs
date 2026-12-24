namespace OrbitSoundCapture;

/// <summary>Looks for the known sequence of Sound.Example in a 48 kHz mono recording.</summary>
public static class MelodyCheck
{
    private const int Rate = 48_000, Step = Rate / 100, Decimation = 6;
    private const int WindowSize = 12 * Step / Decimation;
    private static readonly int[] Keys = [53, 57, 60, 62, 64, 65, 67, 69, 72, 76];
    // Index into Keys, one attack every 500 ms. No reference audio is mixed in.
    private static readonly int[] Pattern = [1, 4, 7, 8, 9, 8, 4, 6, 0, 2, 5, 7, 2, 3, 4, 1];
    private static readonly double[] Coefficients = Keys.Select(key =>
        2 * Math.Cos(Math.Tau * 440 * Math.Pow(2, (key - 69) / 12.0) * Decimation / Rate)).ToArray();
    private static readonly double[] Window = Enumerable.Range(0, WindowSize)
        .Select(i => 0.5 - 0.5 * Math.Cos(Math.Tau * i / WindowSize)).ToArray();

    /// <summary>
    /// Returns matching attacks out of 16, estimated onset from the recording
    /// start, and the AC level change over the initial 600 ms. All zeros mean
    /// insufficient data or no matching attacks. This cannot identify the route
    /// by which the recording received the signal.
    /// </summary>
    public static (int Matches, double DelaySeconds, double RiseDb) Analyze(float[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        int last = Math.Min(290, data.Length / Step - 800);
        if (last < 70) return default;
        var input = data.AsSpan(0, (last + 800) * Step);
        var power = Measure(input, out var levels, out var maxima);
        int matches = 0, bestStart = 0;
        double bestScore = 0;
        for (int start = 70; start <= last; start++)
        {
            int count = 0;
            double score = 0;
            for (int i = 0; i < Pattern.Length; i++)
            {
                int k = Pattern[i], attack = start + 50 * i;
                // The strongest 120 ms Hann projection of these decaying
                // notes is centered roughly 30 ms after the attack.
                int frame = attack - 3;
                double pitch = power[frame, k];
                if (pitch < 1e-12 || pitch < 0.055 * levels[frame]) continue;
                if (pitch < 2 * power[attack - 14, k] || pitch < 1.5 * power[attack + 30, k])
                    continue; // Reject a persistent tone or a note without an attack.

                bool distinct = true;
                for (int j = 0; j < Keys.Length; j++)
                {
                    if (j == k) continue;
                    // Allow a strong second harmonic from the playback path.
                    double margin = Keys[j] - Keys[k] == 12 ? 0.25 : 1.6;
                    if (pitch < margin * power[frame, j]) { distinct = false; break; }
                }
                if (!distinct) continue;
                count++;
                score += Math.Sqrt(pitch / maxima[k]);
            }
            if (count > matches || (count == matches && score > bestScore))
            {
                matches = count;
                bestScore = score;
                bestStart = start;
            }
        }
        if (matches == 0) return default;
        double reference = AcPower(input[..(60 * Step)]);
        double during = AcPower(input.Slice(bestStart * Step, 8 * Rate));
        return (matches, bestStart / 100.0, 10 * Math.Log10(during / reference));
    }

    private static double[,] Measure(ReadOnlySpan<float> input, out double[] levels, out double[] maxima)
    {
        // Block averaging reduces the cost of projections below 660 Hz.
        // A 100 Hz high-pass keeps slow movement and DC out of the pitch test.
        double[] reduced = new double[input.Length / Decimation];
        double previous = 0, y = 0;
        double pole = Math.Exp(-Math.Tau * 100 * Decimation / Rate);
        for (int i = 0; i < reduced.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < Decimation; j++) sum += Finite(input[i * Decimation + j]);
            double x = sum / Decimation;
            y = pole * y + x - previous;
            previous = x;
            reduced[i] = y;
        }

        const int stride = Step / Decimation;
        int frames = 1 + (reduced.Length - WindowSize) / stride;
        levels = new double[frames];
        maxima = new double[Keys.Length];
        double[,] power = new double[frames, Keys.Length];
        Span<double> windowed = stackalloc double[WindowSize];
        for (int frame = 0; frame < frames; frame++)
        {
            double energy = 0;
            for (int j = 0; j < WindowSize; j++)
            {
                double x = reduced[frame * stride + j];
                windowed[j] = x * Window[j];
                energy += x * windowed[j];
            }
            levels[frame] = 2 * energy / WindowSize;
            for (int k = 0; k < Keys.Length; k++)
            {
                double c = Coefficients[k], u = 0, v = 0;
                foreach (double x in windowed)
                {
                    double s = x + c * u - v;
                    v = u;
                    u = s;
                }
                double p = 16 * (u * u + v * v - c * u * v) / (WindowSize * WindowSize);
                power[frame, k] = p;
                maxima[k] = Math.Max(maxima[k], p);
            }
        }
        return power;
    }

    private static double AcPower(ReadOnlySpan<float> x)
    {
        double sum = 0, energy = 0;
        foreach (float value in x) sum += Finite(value);
        double mean = sum / x.Length;
        foreach (float value in x)
        {
            double v = Finite(value) - mean;
            energy += v * v;
        }
        return Math.Max(1e-12, energy / x.Length);
    }

    private static double Finite(float value) => float.IsFinite(value) ? value : 0;
}
