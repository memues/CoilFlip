using static OrbitSoundCapture.LocalEnhancer;

namespace OrbitSoundCapture;

public sealed record ReductionResult(float[] Samples, bool Applied, string Summary,
    int DelaySamples = 0, int? SecondaryDelaySamples = null);

/// <summary>
/// Offline echo reduction for two concurrently acquired 48 kHz mono streams.
/// The reference only estimates the component shared with a real Line In.
/// A missing or unrelated reference must not produce a synthetic recording.
/// </summary>
public static class PlaybackReduction
{
    private const int Rate = Sound.Rate, Step = 8, Radius = 18;

    public static ReductionResult Reduce(float[] input, float[] reference, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(reference);
        token.ThrowIfCancellationRequested();
        if (input.Length is < 2 * Rate or > 60 * Rate || reference.Length is < 2 * Rate or > 60 * Rate)
            throw new ArgumentException("Use 2 to 60 seconds of 48 kHz mono audio per source.");
        ReductionResult Skip(string reason) => new((float[])input.Clone(), false, reason);
        double before = Energy(input), playback = Energy(reference);
        if (before < 1e-12 * input.Length) return Skip("No usable Line In signal. Check the connection.");
        if (playback < 1e-12 * reference.Length) return Skip("No playback detected. Play sound on the selected output.");
        int? delay = EstimateDelay(input, reference, token);
        if (delay == null) return Skip("No reliable playback match. Try a longer take with varied audio.");

        var output = new float[input.Length];
        try
        {
            CancelEcho(input, reference, delay.Value, output, token);
            Finish(input, output, token);
            token.ThrowIfCancellationRequested();
            double after = Energy(output);
            if (after >= before * .995)
            {
                Array.Clear(output);
                return Skip("No consistent playback component could be reduced.");
            }
            // A local output and a cast copy can arrive at distinct times.
            // Require a stronger match on the residual and a separate delay.
            // Never keep subtracting progressively weaker correlations.
            int? second = null;
            if (after > .005 * before && EstimateDelay(output, reference, token, .14) is int other &&
                Math.Abs(other - delay.Value) > Rate / 4)
            {
                var candidate = new float[input.Length];
                try
                {
                    CancelEcho(output, reference, other, candidate, token);
                    Finish(output, candidate, token);
                    double reduced = Energy(candidate);
                    if (reduced < after * .98)
                    {
                        (output, candidate) = (candidate, output);
                        after = reduced;
                        second = other;
                    }
                }
                finally { Array.Clear(candidate); }
            }
            token.ThrowIfCancellationRequested();
            double change = 10 * Math.Log10(Math.Max(after / before, 1e-12));
            string delays = second is int lag
                ? FormattableString.Invariant($"Estimated delays {delay.Value * 1000d / Rate:0.0} and {lag * 1000d / Rate:0.0} ms")
                : FormattableString.Invariant($"Estimated delay {delay.Value * 1000d / Rate:0.0} ms");
            return new(output, true, delays + FormattableString.Invariant($" · Total level change {change:0.0} dB"), delay.Value, second);
        }
        catch
        {
            Array.Clear(output);
            throw;
        }
    }

    private static double Energy(float[] signal)
    {
        double power = 0;
        foreach (float sample in signal)
        {
            if (!float.IsFinite(sample) || Math.Abs(sample) > 1)
                throw new ArgumentException("Audio contains invalid or out-of-range samples.");
            power += (double)sample * sample;
        }
        return power;
    }

    // Average groups of eight before cross-correlation. Remove DC so a constant
    // voltage cannot masquerade as an aligned reference. Normalize by the full
    // energy of both signals to penalize accidental matches at very short overlaps.
    private static double Decimate(float[] samples, double[] result)
    {
        double dc = 0, energy = 0;
        for (int i = 0; i < samples.Length / Step; i++)
        {
            double average = 0;
            for (int j = 0; j < Step; j++) average += samples[Step * i + j] / Step;
            if (i == 0) dc = average;
            double ac = average - dc;
            dc += .05 * ac;
            result[i] = ac;
            energy += ac * ac;
        }
        return energy;
    }

    private static int? EstimateDelay(float[] input, float[] reference, CancellationToken token, double minScore = .09)
    {
        int n = 1;
        while (n < (input.Length + reference.Length) / Step) n *= 2;
        double[] yr = new double[n], yi = new double[n], xr = new double[n], xi = new double[n];
        double scale = Math.Sqrt(Decimate(input, yr) * Decimate(reference, xr));
        if (scale <= 1e-12) return null;
        var fft = new FourierPlan(n);
        fft.Transform(yr, yi, false, token);
        fft.Transform(xr, xi, false, token);
        for (int k = 0; k < n; k++)
            (yr[k], yi[k]) = (yr[k] * xr[k] + yi[k] * xi[k], yi[k] * xr[k] - yr[k] * xi[k]);
        fft.Transform(yr, yi, true, token);
        int low = -Rate / 4, high = Math.Min(28 * Rate / 10, input.Length - Rate / 2);
        double best = 0;
        int coarse = 0;
        for (int d = low / Step; d <= high / Step; d++)
        {
            double score = Math.Abs(yr[(d + n) % n]) / (n * scale);
            if (score > best) (best, coarse) = (score, d * Step);
        }
        if (best < minScore) return null;

        // Resolve the nearest full-rate sample, including inverted polarity.
        best = 0;
        int delay = coarse;
        for (int d = Math.Max(low, coarse - Step); d <= Math.Min(high, coarse + Step); d++)
        {
            token.ThrowIfCancellationRequested();
            int end = Math.Min(input.Length, reference.Length + d);
            double cross = 0;
            for (int i = Math.Max(0, d); i < end; i++) cross += (double)input[i] * reference[i - d];
            if (Math.Abs(cross) > best) (best, delay) = (Math.Abs(cross), d);
        }
        return delay;
    }

    private sealed class Frame
    {
        public readonly Spectrum Input = new(1), Reference = new(1);
    }

    // Fit a local complex transfer function per frequency using a moving window
    // of 37 overlapping frames. Only a bounded ring is needed for a 60 s take.
    private static void CancelEcho(float[] input, float[] reference, int delay, float[] output, CancellationToken token)
    {
        const int count = Radius * 2 + 1;
        var ring = Enumerable.Range(0, count).Select(_ => new Frame()).ToArray();
        var residual = new Spectrum(1);
        double[] xx = new double[Bins], yy = new double[Bins], cr = new double[Bins], ci = new double[Bins];
        double[] envelope = new double[Bins];
        void Accumulate(Frame frame, int direction)
        {
            var x = frame.Reference;
            var y = frame.Input;
            for (int k = 0; k < Bins; k++)
            {
                xx[k] += direction * x.Power[k];
                yy[k] += direction * y.Power[k];
                cr[k] += direction * (y.Real[k] * x.Real[k] + y.Imag[k] * x.Imag[k]);
                ci[k] += direction * (y.Imag[k] * x.Real[k] - y.Real[k] * x.Imag[k]);
                envelope[k] += direction * Math.Sqrt(x.Power[k] * y.Power[k]);
            }
        }

        const int first = Hop - Size;
        int frames = (input.Length - first + Hop - 1) / Hop;
        for (int index = 0; index < frames + Radius; index++)
        {
            token.ThrowIfCancellationRequested();
            var slot = ring[index % count];
            if (index >= count) Accumulate(slot, -1);
            if (index < frames)
            {
                int start = first + index * Hop;
                slot.Input.Analyze(input, start);
                slot.Reference.Analyze(reference, start - delay);
                Accumulate(slot, 1);
            }
            if (index < Radius) continue;
            int center = index - Radius;
            var x = ring[center % count].Reference;
            var y = ring[center % count].Input;
            double totalReference = xx.Sum();
            for (int k = 0; k < Bins; k++)
            {
                double re = y.Real[k], im = y.Imag[k];
                if (xx[k] > 1e-14 && yy[k] > 1e-14 && x.Power[k] > 0)
                {
                    double coherence = (cr[k] * cr[k] + ci[k] * ci[k]) / (xx[k] * yy[k]);
                    double weight = Math.Clamp((coherence - .18) / .48, 0, 1) / xx[k];
                    double a = re - weight * (cr[k] * x.Real[k] - ci[k] * x.Imag[k]);
                    double b = im - weight * (cr[k] * x.Imag[k] + ci[k] * x.Real[k]);
                    // A changed path or unrelated sound can make the prediction
                    // worse. Never increase a bin or fill an empty one.
                    if (a * a + b * b < y.Power[k]) (re, im) = (a, b);
                    // Reverberation can leave a narrow tone after subtraction.
                    // Even as phase drifts, a matching amplitude envelope can
                    // identify strong playback tones. Retain a floor because an
                    // independent source can overlap in frequency and time.
                    if (totalReference > 1e-12)
                    {
                        double prominence = xx[k] * Bins / totalReference;
                        double agreement = envelope[k] / Math.Sqrt(xx[k] * yy[k]);
                        double strength = Math.Max(
                            Math.Clamp((prominence - 6) / 15, 0, 1) * Math.Clamp((coherence - .2) / .4, 0, 1),
                            Math.Clamp((prominence - 10) / 18, 0, 1) * Math.Clamp((agreement - .55) / .27, 0, 1));
                        double gain = 1 - .92 * strength;
                        re *= gain;
                        im *= gain;
                    }
                }
                residual.Real[k] = re;
                residual.Imag[k] = im;
                if (k > 0 && k < Size / 2)
                {
                    residual.Real[Size - k] = re;
                    residual.Imag[Size - k] = -im;
                }
            }
            residual.OverlapAdd(output, first + center * Hop);
        }
    }
}
