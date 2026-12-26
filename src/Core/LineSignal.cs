using System.Globalization;

namespace OrbitSoundCapture;

/// <summary>Offline checks and playback gain for mono 48 kHz line input.</summary>
public static class LineSignal
{
    private const int Rate = 48_000, Frame = Rate / 10;
    private const int QuietFrames = 20, TrialFrames = 30;
    private const int TrialLength = (QuietFrames + TrialFrames) * Frame;
    private const double LeadDb = 6;
    private const double FloorDb = -120;
    private static readonly double[] HumCoefficients = new[] { 50, 60, 100, 120 }
        .Select(hz => 2 * Math.Cos(Math.Tau * hz / Rate)).ToArray();

    private enum Verdict { Invalid, Clipping, Silent, Hum, Unstable, Flat, Weak, Limited, Passed }

    private readonly record struct Measurement(double Baseline, double Level, Verdict Result, bool BaselineHum)
    {
        public double Rise => Level - Baseline;
        public double Score => Result == Verdict.Passed ? Rise : double.NegativeInfinity;
    }

    /// <summary>
    /// Compares the first two quiet seconds with the next three test seconds.
    /// A pass indicates a level increase only. The signal's origin is unknown.
    /// </summary>
    public static string Report(float[] samples) => Report(samples, out _);

    public static string Report(float[] samples, out bool passed)
    {
        passed = false;
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length < TrialLength)
        {
            string level = samples.Length == 0 ? "—" : Db(Analyze(samples).Level);
            return $"Inconclusive · {level} dBFS · Record 5 s. Stay quiet for 2 s, then hum for 3 s.";
        }

        var measurement = Measure(samples);
        passed = measurement.Result == Verdict.Passed;
        string verdict = measurement.Result switch
        {
            Verdict.Invalid => "Inconclusive · Invalid samples",
            Verdict.Clipping => "Inconclusive · Clipping risk. Lower the input level.",
            Verdict.Silent => "Failed · Test signal below the measurement limit",
            Verdict.Hum => "Inconclusive · Strong 50/60 Hz hum or second harmonic",
            Verdict.Unstable => "Inconclusive · Baseline is unstable",
            Verdict.Flat => "Failed · No clear increase in level",
            Verdict.Weak => "Inconclusive · Test signal is too weak",
            Verdict.Limited => "Inconclusive · Level increase is limited",
            Verdict.Passed => "Passed · Clear increase in level",
            _ => throw new InvalidOperationException()
        };
        string levels = $"Baseline {Db(measurement.Baseline)} dBFS · Test {Db(measurement.Level)} dBFS";
        // A below-floor reference gives only a lower bound on the change.
        if (measurement.Level > FloorDb && measurement.Baseline > FloorDb)
            levels += $" · Change {(measurement.Rise > 0 ? "+" : "")}{Number(measurement.Rise)} dB";
        return $"{verdict} · {levels}";
    }

    /// <summary>
    /// Compares two simultaneous five-second traces. Channel (0 left, 1 right)
    /// selects the take to review even when neither side passed the level test.
    /// </summary>
    public static (int Channel, bool Passed, string Summary) CompareTrial(float[] left, float[] right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Length != TrialLength) throw new ArgumentException("Expected 5 seconds at 48 kHz.", nameof(left));
        if (right.Length != TrialLength) throw new ArgumentException("Expected 5 seconds at 48 kHz.", nameof(right));

        static Measurement Read(float[] channel)
        {
            var m = Measure(channel);
            return m.BaselineHum && m.Result is not (Verdict.Invalid or Verdict.Clipping)
                ? m with { Result = Verdict.Hum } : m;
        }

        // Compare each side against its own noise floor. Absolute level breaks
        // ties only. An artifact never wins over a clean, even silent, input.
        static (int Quality, double Rise, double Level) Rank(Measurement m) => m.Result switch
        {
            Verdict.Passed => (5, m.Rise, m.Level),
            Verdict.Limited or Verdict.Weak => (4, m.Rise, m.Level),
            Verdict.Flat => (3, m.Rise, m.Level),
            Verdict.Silent => (2, 0, 0),
            Verdict.Hum or Verdict.Unstable => (1, 0, 0),
            Verdict.Clipping => (0, 0, 0),
            _ => (-1, 0, 0)
        };

        static string Describe(Measurement m)
        {
            string result = m.Result switch
            {
                Verdict.Passed => "clear rise",
                Verdict.Limited => "small rise",
                Verdict.Weak => "too weak",
                Verdict.Flat => "flat",
                Verdict.Silent => "silent",
                Verdict.Hum => "mains hum",
                Verdict.Unstable => "unstable",
                Verdict.Clipping => "clipping",
                _ => "invalid"
            };
            return $"{Db(m.Baseline)}→{Db(m.Level)} {result}";
        }

        var l = Read(left);
        var r = Read(right);
        bool useRight = Rank(r).CompareTo(Rank(l)) > 0;
        var best = useRight ? r : l;
        string advice = best.Result switch
        {
            Verdict.Passed => "Passed",
            Verdict.Limited or Verdict.Weak => "Try closer",
            Verdict.Flat or Verdict.Silent => "Check the plug",
            _ => "Inconclusive"
        };
        string side = useRight ? "Right" : "Left";
        return (useRight ? 1 : 0, best.Result == Verdict.Passed,
            $"{advice} · {side} · L {Describe(l)} · R {Describe(r)} (dBFS)");
    }

    /// <summary>
    /// Scores both inputs during each prompt. Returns the input channel (0 left, 1 right),
    /// not the side the user spoke toward. No sample buffers are copied or retained.
    /// </summary>
    public static (int? Channel, string Guidance) Recommend(float[] left, float[] right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Length != 2 * TrialLength || right.Length != 2 * TrialLength)
            return (null, "Repeat the full 10-second test on both channels.");

        // First index = input, second = prompted speaker. A silent opposite input
        // is normal. A contaminated or inconclusive trial prevents a reliable comparison.
        var ll = Measure(left.AsSpan(0, TrialLength));
        var lr = Measure(left.AsSpan(TrialLength));
        var rl = Measure(right.AsSpan(0, TrialLength));
        var rr = Measure(right.AsSpan(TrialLength));
        ReadOnlySpan<Measurement> trials = [ll, lr, rl, rr];
        foreach (var trial in trials)
        {
            if (trial.Result == Verdict.Invalid)
                return (null, "Invalid audio samples. Check the connection and repeat the test.");
            if (trial.Result == Verdict.Clipping)
                return (null, "Clipping risk. Lower the input level and repeat the test.");
            if (trial.Result == Verdict.Hum || trial.BaselineHum)
                return (null, "Strong mains hum. Check the cable and repeat the test.");
            if (trial.Result == Verdict.Unstable)
                return (null, "Background noise varied. Repeat the test in a quiet setting.");
            if (trial.Result is Verdict.Weak or Verdict.Limited)
                return (null, "Inconclusive response. Repeat the test closer to each speaker.");
        }

        double leftScore = Math.Max(ll.Score, lr.Score);
        double rightScore = Math.Max(rl.Score, rr.Score);
        if (double.IsNegativeInfinity(leftScore) && double.IsNegativeInfinity(rightScore))
            return (null, "Neither channel responded clearly. Check the Line In connection.");

        // Require a clear margin in rise above the local noise level. Opposite-side
        // responses can suggest reversed wiring, but do not establish the cause.
        bool reversed = lr.Score > ll.Score + LeadDb && rl.Score > rr.Score + LeadDb;
        if (Math.Abs(leftScore - rightScore) < LeadDb)
            return (null, reversed ? "Channels may be reversed. Both responded about equally."
                : "Both channels responded about equally. Choose either one manually.");

        bool useLeft = leftScore > rightScore;
        int channel = useLeft ? 0 : 1;
        string name = useLeft ? "Left" : "Right";
        if (reversed) return (channel, $"Use {name}. The channels may be reversed.");
        var same = useLeft ? ll : rr;
        var opposite = useLeft ? lr : rl;
        if (opposite.Score > same.Score + LeadDb)
            return (channel, $"Use {name}. It responded most to the opposite speaker.");
        if (opposite.Result == Verdict.Passed && same.Result == Verdict.Passed)
            return (channel, $"Use {name}. It responded during both prompts.");
        return (channel, $"Use {name}. It had the clearest rise above background noise.");
    }

    private static Measurement Measure(ReadOnlySpan<float> samples)
    {
        Span<double> quiet = stackalloc double[QuietFrames];
        Span<double> trial = stackalloc double[TrialFrames];
        Span<double> humLevels = stackalloc double[TrialFrames];
        int quietHum = 0;
        bool invalid = false, overload = false;
        for (int i = 0; i < QuietFrames + TrialFrames; i++)
        {
            var frame = Analyze(samples.Slice(i * Frame, Frame));
            invalid |= frame.Invalid;
            overload |= frame.Overload;
            if (i < QuietFrames)
            {
                quiet[i] = frame.Level;
                if (frame.Hum) quietHum++;
            }
            else
            {
                trial[i - QuietFrames] = frame.Level;
                humLevels[i - QuietFrames] = frame.Hum ? frame.Level : double.NegativeInfinity;
            }
        }

        // The nearest-rank 70th percentile rejects a click or a single transient
        // while allowing gaps in a sustained or repeated stimulus.
        quiet.Sort();
        trial.Sort();
        double baseline = quiet[13], test = trial[20], delta = test - baseline;
        int loud = 0, hum = 0;
        for (int i = 0; i < TrialFrames; i++)
        {
            if (trial[i] >= test - 6) loud++;
            if (humLevels[i] >= test - 6) hum++;
        }

        Verdict verdict = (invalid, overload) switch
        {
            (true, _) => Verdict.Invalid,
            (_, true) => Verdict.Clipping,
            _ when test <= FloorDb => Verdict.Silent,
            _ when 2 * hum >= loud => Verdict.Hum,
            _ when baseline - quiet[3] >= 12 => Verdict.Unstable,
            _ when delta < 4 => Verdict.Flat,
            _ when test < -85 => Verdict.Weak,
            _ when delta < 10 => Verdict.Limited,
            _ => Verdict.Passed
        };
        return new Measurement(baseline, test, verdict, quietHum * 2 >= QuietFrames);
    }

    private static string Db(double value) => value <= FloorDb ? "≤−120" : Number(value);

    private static string Number(double value) =>
        value.ToString("F1", CultureInfo.InvariantCulture).Replace('-', '−');

    /// <summary>Reports AC level in dBFS. Mains detection requires one 100 ms frame at 48 kHz.</summary>
    public static (double Level, bool Hum, bool Overload, bool Invalid) Analyze(ReadOnlySpan<float> x)
    {
        if (x.IsEmpty) return (FloorDb, false, false, false);
        double sum = 0;
        bool invalid = false, overload = false;
        foreach (float v in x)
        {
            if (!float.IsFinite(v)) { invalid = true; continue; }
            if (Math.Abs(v) >= 0.9999f) overload = true;
            sum += v;
        }
        double mean = sum / x.Length;
        double energy = 0;
        foreach (float v in x)
        {
            double centered = float.IsFinite(v) ? v - mean : 0;
            energy += centered * centered;
        }
        double db = 10 * Math.Log10(Math.Max(1e-12, energy / x.Length));
        if (db <= FloorDb || x.Length != Frame || invalid) return (db, false, overload, invalid);

        // A 100 ms frame has integer cycle counts at all four frequencies.
        // Goertzel projections therefore measure disjoint energy components.
        double mainsEnergy = 0;
        foreach (double c in HumCoefficients)
        {
            double u = 0, v = 0;
            foreach (float value in x)
            {
                double s = value - mean + c * u - v;
                v = u;
                u = s;
            }
            mainsEnergy += 2 * (u * u + v * v - c * u * v) / Frame;
        }
        return (db, mainsEnergy > 0.65 * energy, overload, invalid);
    }

    /// <summary>
    /// Applies a 30 Hz high-pass and a single gain across the selection. Positive
    /// settings preserve headroom with a peak ceiling of 0.8. Zero bypasses both.
    /// </summary>
    public static float[] Boost(float[] samples, int decibels)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (decibels is < 0 or > 60) throw new ArgumentOutOfRangeException(nameof(decibels));
        float[] output = new float[samples.Length];
        if (decibels == 0)
        {
            for (int i = 0; i < samples.Length; i++)
                output[i] = float.IsFinite(samples[i]) ? samples[i] : 0;
            return output;
        }

        // Normalize internally for numerical range only. Restore the input
        // scale before applying the requested gain, including for quiet audio.
        double peak = 0;
        foreach (float x in samples)
            if (float.IsFinite(x)) peak = Math.Max(peak, Math.Abs(x));
        if (peak == 0) return output;

        double pole = Math.Exp(-Math.Tau * 30 / Rate);
        double previous = 0, filtered = 0, filteredPeak = 0;
        bool initialized = false;
        for (int i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i]))
            {
                initialized = false;
                filtered = 0;
                continue;
            }
            // Leave long runs of digital silence untouched, including gaps
            // between recorded blocks. Preserve normal isolated zero crossings.
            if (samples[i] == 0 && (i == 0 || samples[i - 1] != 0))
            {
                int end = i + 1;
                while (end < samples.Length && samples[end] == 0) end++;
                if (end - i >= 32)
                {
                    filtered = previous = 0;
                    initialized = true;
                    i = end - 1;
                    continue;
                }
            }
            double x = samples[i] / peak;
            if (!initialized)
            {
                // Estimate DC over the first 100 ms. Treating the first sample
                // as DC can halve the usable gain for a tone starting at a crest.
                int end = i;
                double sum = 0;
                while (end < samples.Length && end - i < Frame && float.IsFinite(samples[end]))
                    sum += samples[end++];
                previous = sum / (end - i) / peak;
                initialized = true;
            }
            filtered = pole * filtered + 0.5 * (1 + pole) * (x - previous);
            previous = x;
            output[i] = (float)filtered;
            filteredPeak = Math.Max(filteredPeak, Math.Abs(output[i]));
        }
        if (filteredPeak == 0) return output;

        double requested = peak * Math.Pow(10, decibels / 20.0);
        double scale = Math.Min(requested, Math.Min(0.8, requested) / filteredPeak);
        for (int i = 0; i < output.Length; i++) output[i] = (float)(output[i] * scale);
        return output;
    }
}
