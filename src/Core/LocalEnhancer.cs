namespace OrbitSoundCapture;

/// <summary>
/// Offline, single-channel noise reduction for 48 kHz PCM. Learns from this
/// recording alone. No source audio is retained between calls.
/// </summary>
public static class LocalEnhancer
{
    private const int Rate = 48_000, AnalysisHop = Size / 2;
    internal const int Size = 2048, Bins = Size / 2 + 1, Hop = Size / 4;
    private const double Epsilon = 1e-18;
    private static readonly double[] Window = new double[Size];
    private static readonly FourierPlan Plan = new(Size);

    static LocalEnhancer()
    {
        for (int i = 0; i < Size; i++)
        {
            double phase = Math.Tau * i / Size;
            Window[i] = 0.5 - 0.5 * Math.Cos(phase);
        }
    }

    /// <summary>
    /// Returns a new array of identical length. Strength is in [0,1].
    /// Zero bypasses filtering. Non-finite samples are treated as silence.
    /// </summary>
    public static float[] Process(float[] mono, double strength, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(mono);
        if (!double.IsFinite(strength) || strength is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(strength));
        token.ThrowIfCancellationRequested();
        float[] output = new float[mono.Length];
        // Floating-point audio can exceed full scale. Apply a single trim
        // instead of hard-clipping individual peaks before spectral analysis.
        double trim = strength > 0 ? 1.0 / Math.Max(1f, Peak(mono, token)) : 1;
        var model = strength > 0 ? NoiseModel.Fit(mono, trim, token) : null;
        if (model is null)
        {
            for (int i = 0; i < mono.Length; i++)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                output[i] = (float)(Sample(mono[i]) * trim);
            }
            return output;
        }

        var fft = new Spectrum(trim);
        double[] floor = LearnFloor(mono, model, fft, token);
        var prior = new double[Bins];
        var target = new double[Bins];
        var gains = new double[Bins];
        Array.Fill(prior, 1.0);
        Array.Fill(gains, 0.18);

        // Include every partial window at both edges. The sum of four squared
        // periodic Hann windows is 3/2 everywhere, even for very short tails.
        for (long start = Hop - Size; start < mono.Length; start += Hop)
        {
            token.ThrowIfCancellationRequested();
            fft.Analyze(mono, (int)start);
            for (int k = 0; k < Bins; k++)
            {
                double ratio = Smooth(fft.Power, k) / (floor[k] + Epsilon);
                // Fast opening protects consonants. The longer estimate reduces
                // random gain spikes in a stationary bed of noise.
                prior[k] = 0.68 * prior[k] + 0.32 * Math.Min(40, ratio);
                double snr = Math.Max(0, Math.Max(prior[k] - 1.3, ratio - 3.5));
                target[k] = Math.Max(0.18, snr / (1 + snr));
            }
            for (int k = 0; k < Bins; k++)
            {
                double wanted = Smooth(target, k);
                double step = wanted > gains[k] ? 0.85 : 0.36;
                gains[k] += step * (wanted - gains[k]);
                fft.Attenuate(k, 1 - strength * (1 - gains[k]));
            }
            fft.OverlapAdd(output, (int)start);
        }

        Finish(mono, output, token);
        return output;
    }

    internal static void Finish(float[] mono, float[] output, CancellationToken token)
    {
        // Keep exact digital gaps black despite the overlap of neighboring
        // frames. A lone zero crossing does not constitute a silent interval.
        int run = 0;
        for (int i = 0; i < mono.Length; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            run = Sample(mono[i]) == 0 ? run + 1 : 0;
            if (run == 32) Array.Clear(output, i - 31, 32);
            else if (run > 32) output[i] = 0;
        }
        // Relative attenuation of bins can raise a waveform peak. Only turn
        // the whole result down if necessary. Never boost quiet input.
        float peak = Peak(output, token);
        if (peak > 1)
        {
            float scale = 0.999f / peak;
            for (int i = 0; i < output.Length; i++)
            {
                if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
                output[i] *= scale;
            }
        }
    }

    private static double Sample(float x) => float.IsFinite(x) ? x : 0;

    private static float Peak(float[] audio, CancellationToken token)
    {
        float peak = 0;
        for (int i = 0; i < audio.Length; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            if (float.IsFinite(audio[i])) peak = Math.Max(peak, Math.Abs(audio[i]));
        }
        return peak;
    }

    private static double Smooth(double[] v, int k) =>
        0.5 * v[k] + 0.25 * (v[Math.Max(k - 1, 0)] + v[Math.Min(k + 1, Bins - 1)]);

    private static double Level(float[] audio, int start, double trim)
    {
        double sum = 0;
        for (int i = start; i < start + Size; i++)
        {
            double x = Sample(audio[i]);
            sum += x * x;
        }
        return 10 * Math.Log10(Epsilon + sum * trim * trim / Size);
    }

    // EM on a 1 dB histogram has fixed working memory, even for long files.
    // The quieter Gaussian supplies soft noise labels. A single energy cluster
    // gets a neutral label; spectral stationarity then supplies the evidence.
    private sealed class NoiseModel
    {
        private double meanA, meanB, varianceA = 16, varianceB = 16, mix = 0.5;
        private bool single;

        public double Probability(double db)
        {
            if (single) return 1;
            double a = db - meanA, b = db - meanB;
            double odds = Math.Log((1 - mix) / mix) +
                0.5 * (Math.Log(varianceA / varianceB) + a * a / varianceA - b * b / varianceB);
            return 1 / (1 + Math.Exp(Math.Clamp(odds, -50, 50)));
        }

        public static NoiseModel? Fit(float[] audio, double trim, CancellationToken token)
        {
            const int range = 110;
            int[] histogram = new int[range + 1];
            int total = 0;
            for (int start = 0; start <= audio.Length - Size; start += AnalysisHop)
            {
                token.ThrowIfCancellationRequested();
                double db = Level(audio, start, trim);
                if (db < -range) continue; // Digital silence is not a noise profile.
                histogram[range + (int)Math.Round(db)]++;
                total++;
            }
            if (total < 8) return null;
            int Quantile(double p)
            {
                int count = 0;
                for (int i = 0; i < histogram.Length; i++)
                    if ((count += histogram[i]) >= p * total) return i - range;
                return 0;
            }

            var model = new NoiseModel { meanA = Quantile(0.15), meanB = Quantile(0.85) };
            for (int pass = 0; pass < 14; pass++)
            {
                double wa = 0, wb = 0, xa = 0, xb = 0, xxA = 0, xxB = 0;
                for (int i = 0; i < histogram.Length; i++)
                {
                    if (histogram[i] == 0) continue;
                    double x = i - range, a = histogram[i] * model.Probability(x), b = histogram[i] - a;
                    wa += a; wb += b;
                    xa += a * x; xb += b * x;
                    xxA += a * x * x; xxB += b * x * x;
                }
                if (Math.Min(wa, wb) < 3) { model.single = true; break; }
                model.meanA = xa / wa;
                model.meanB = xb / wb;
                model.varianceA = Math.Max(1, xxA / wa - model.meanA * model.meanA);
                model.varianceB = Math.Max(1, xxB / wb - model.meanB * model.meanB);
                model.mix = wa / total;
            }
            model.single |= model.meanB - model.meanA < 4;
            return model;
        }
    }

    private static double[] LearnFloor(float[] audio, NoiseModel model, Spectrum fft, CancellationToken token)
    {
        double[] sums = new double[Bins], logs = new double[Bins];
        double weight = 0;
        Mains[] probes = [new(50), new(60), new(100), new(120)];
        for (int start = 0; start <= audio.Length - Size; start += AnalysisHop)
        {
            token.ThrowIfCancellationRequested();
            double db = Level(audio, start, fft.Trim);
            fft.Analyze(audio, start);
            foreach (var probe in probes) probe.Observe(fft, start);
            if (db < -110) continue;
            double w = model.Probability(db);
            weight += w;
            for (int k = 0; k < Bins; k++)
            {
                double p = fft.Power[k] + Epsilon;
                sums[k] += w * p;
                logs[k] += w * Math.Log(p);
            }
        }
        var noise = new double[Bins];
        if (weight >= 3)
        {
            for (int k = 0; k < Bins; k++)
            {
                double mean = sums[k] / weight;
                double geometric = Math.Exp(logs[k] / weight);
                // A stable pitched note has almost constant bin power. Random
                // Gaussian noise has geometric/arithmetic mean near 0.56.
                double diffuse = Math.Clamp((0.92 - geometric / mean) / 0.24, 0, 1);
                // Use the quieter flank to avoid treating neighboring
                // sustained notes of a chord as a broadband noise bed.
                double left = k >= 5 ? sums[k - 3] + sums[k - 4] + sums[k - 5] : double.PositiveInfinity;
                double right = k + 5 < Bins ? sums[k + 3] + sums[k + 4] + sums[k + 5] : double.PositiveInfinity;
                double cap = 1.8 * Math.Min(left, right) / (3 * weight);
                noise[k] = diffuse * Math.Min(cap, Math.Min(mean, 1.78 * geometric));
            }
        }
        // Require a coherent fundamental before treating its octave as hum.
        for (int i = 0; i < 2; i++)
            if (probes[i].Apply(noise)) probes[i + 2].Apply(noise);
        var result = new double[Bins];
        for (int k = 0; k < Bins; k++) result[k] = Smooth(noise, k);
        return result;
    }

    // Coherent projection over ~1 s groups distinguishes a mains component
    // from a nearby but differently tuned bass note. Only adjusts the floor.
    private sealed class Mains(double frequency)
    {
        private readonly double bin = frequency * Size / Rate;
        private int n;
        private double re, im, sum, coherent, total;
        private int frames;

        public void Observe(Spectrum fft, int start)
        {
            int k = (int)Math.Round(bin);
            var (sin, cos) = Math.SinCos(Math.Tau * frequency * start / Rate);
            re += fft.Real[k] * cos + fft.Imag[k] * sin;
            im += fft.Imag[k] * cos - fft.Real[k] * sin;
            sum += fft.Power[k];
            if (++n == 47) Commit();
        }

        private void Commit()
        {
            if (n >= 24)
            {
                coherent += (re * re + im * im) / n;
                total += sum;
                frames += n;
            }
            n = 0;
            re = im = sum = 0;
        }

        public bool Apply(double[] noise)
        {
            Commit();
            if (frames == 0 || total < Epsilon || coherent < 0.70 * total) return false;
            double peak = coherent / (frames * Response(bin - Math.Round(bin)));
            for (int k = 0; k < Bins && k <= bin + 2; k++)
                if (Math.Abs(k - bin) < 2)
                    noise[k] = Math.Max(noise[k], peak * Response(k - bin));
            return true;
        }

        // Squared magnitude of the normalized Hann main lobe.
        private static double Response(double x)
        {
            if (Math.Abs(x) < 1e-8) return 1;
            if (Math.Abs(Math.Abs(x) - 1) < 1e-8) return 0.25;
            double a = Math.Sin(Math.PI * x) / (Math.PI * x * (1 - x * x));
            return a * a;
        }
    }

    internal sealed class Spectrum(double trim)
    {
        public double Trim { get; } = trim;
        public readonly double[] Real = new double[Size], Imag = new double[Size], Power = new double[Bins];

        public void Analyze(float[] source, int start)
        {
            Array.Clear(Imag);
            Array.Clear(Real);
            int end = (int)Math.Min(Size, (long)source.Length - start);
            for (int i = Math.Max(0, -start); i < end; i++)
                Real[i] = Trim * Window[i] * Sample(source[start + i]);
            Plan.Transform(Real, Imag, false);
            for (int i = 0; i < Bins; i++) Power[i] = Real[i] * Real[i] + Imag[i] * Imag[i];
        }

        public void Attenuate(int k, double gain)
        {
            Real[k] *= gain;
            Imag[k] *= gain;
            if (k > 0 && k < Size / 2)
            {
                Real[Size - k] = Real[k];
                Imag[Size - k] = -Imag[k];
            }
        }

        public void OverlapAdd(float[] output, int start)
        {
            Plan.Transform(Real, Imag, true);
            int end = (int)Math.Min(Size, (long)output.Length - start);
            for (int i = Math.Max(0, -start); i < end; i++)
                output[start + i] += (float)(Real[i] * Window[i] / (Size * 1.5));
        }
    }
}
