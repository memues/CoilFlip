namespace OrbitSoundCapture;

public static class EnhancerTests
{
    private const int Rate = 48_000;

    public static void Run()
    {
        float[] shortClip = [-0.25f, 0, 0.75f];
        float[] bypass = LocalEnhancer.Process(shortClip, 0);
        Check(!ReferenceEquals(bypass, shortClip) && bypass.SequenceEqual(shortClip), "unity and ownership");
        Check(LocalEnhancer.Process([], 1).Length == 0, "empty recording");
        Check(LocalEnhancer.Process(shortClip, 1).SequenceEqual(shortClip), "short recording");
        Check(LocalEnhancer.Process(new float[Rate], 1).All(v => v == 0), "silent recording");
        Throws<ArgumentNullException>(() => LocalEnhancer.Process(null!, 1));
        foreach (double value in new[] { -0.01, 1.1, double.NaN, double.PositiveInfinity })
            Throws<ArgumentOutOfRangeException>(() => LocalEnhancer.Process(shortClip, value));
        Throws<OperationCanceledException>(() =>
            LocalEnhancer.Process(shortClip, 0, new CancellationToken(true)));
        Throws<OperationCanceledException>(() =>
            LocalEnhancer.Process(shortClip, 1, new CancellationToken(true)));

        float[] loud = Make(t => 1.5 * Tone(400, t));
        loud[0] = float.NaN;
        loud[^1] = float.NegativeInfinity;
        var limited = LocalEnhancer.Process(loud, 0.9);
        Check(limited.Length == loud.Length && limited.All(v => float.IsFinite(v) && Math.Abs(v) <= 1),
            "finite full-scale output");
        Check(limited.Max() > 0.9, "headroom trim retains level");

        // A coherent musical bass note next to mains and a sustained chord
        // should survive, even without a noise-only lead-in.
        foreach (double f in new[] { 49.0, 55.0, 440.0 })
        {
            float[] note = Make(t => 0.2 * Tone(f, t));
            var kept = LocalEnhancer.Process(note, 1);
            Check(Snr(note, kept) > 40, $"sustained note at {f} Hz");
        }
        float[] chord = Make(t => 0.15 * (Tone(220, t) + Tone(277.18, t) + Tone(329.6, t)));
        Check(Snr(chord, LocalEnhancer.Process(chord, 1)) > 35, "chord and phase");
        foreach (double f in new[] { 50.0, 60.0 })
        {
            float[] hum = Make(t => 0.02 * Tone(f, t) + 0.006 * Tone(2 * f, t));
            Check(Reduction(hum, LocalEnhancer.Process(hum, 1)) > 11, $"coherent {f} Hz hum");
        }

        var random = new Random(281);
        float[] floor = Make(_ => 0.005 * (random.NextDouble() + random.NextDouble() +
            random.NextDouble() + random.NextDouble() - 2) * Math.Sqrt(3));
        double noiseDrop = Reduction(floor, LocalEnhancer.Process(floor, 1));
        Check(noiseDrop > 8 && noiseDrop < 16, "bounded stationary noise reduction");

        // Quiet synthetic voiced syllables with changing pitch, level and gaps.
        float[] clean = Make(t =>
        {
            if (t < 0.4 || t is > 1.23 and < 1.6 || t > 2.7) return 0;
            double cycles = 157 * t + 3 * Tone(0.73, t);
            double envelope = 0.2 + 0.8 * Math.Pow(Math.Sin(18 * t), 2);
            return 0.015 * envelope * (Tone(1, cycles) + 0.5 * Tone(2, cycles) +
                0.35 * Tone(4, cycles) + 0.22 * Tone(8, cycles) + 0.15 * Tone(14, cycles));
        });
        var dry = LocalEnhancer.Process(clean, 1);
        Check(Snr(clean, dry) > 25, "clean changing pitch");
        Check(dry.AsSpan(0, Rate * 4 / 10).IndexOfAnyExcept(0f) == -1, "no sound in digital gaps");
        float[] mixed = clean.Zip(floor, (a, b) => a + b).ToArray();
        var original = (float[])mixed.Clone();
        float[] wet = LocalEnhancer.Process(mixed, 1);
        float[] half = LocalEnhancer.Process(mixed, 0.5);
        Check(original.SequenceEqual(mixed), "caller buffer left unchanged");
        Check(wet.SequenceEqual(LocalEnhancer.Process(mixed, 1)), "deterministic processing");
        double before = Snr(clean, mixed), after = Snr(clean, wet);
        Check(after - before > 6 && Snr(clean, half) > before && Snr(clean, half) < after,
            "quiet harmonic signal SNR and strength response");
        Console.WriteLine($"PASS   local DSP, synthetic noise reduction {noiseDrop:F1} dB, " +
            $"quiet harmonic SNR {before:F1} → {after:F1} dB");
        TestVibrationSpectrum();
    }

    private static void TestVibrationSpectrum()
    {
        static ushort[] Adc(int length, Func<double, double> signal) =>
            Enumerable.Range(0, length).Select(i =>
                (ushort)Math.Round(1810 + signal(i / (double)VibrationProtocol.SampleRate))).ToArray();

        Throws<ArgumentNullException>(() => VibrationSpectrum.DominantHz(null!));
        Check(VibrationSpectrum.DominantHz([]) is null, "empty sensor data");
        Check(VibrationSpectrum.DominantHz(Adc(4095, t => 40 * Tone(50, t))) is null, "short sensor capture");
        Check(VibrationSpectrum.DominantHz(Adc(9000, _ => 0)) is null, "sensor DC offset");
        foreach (double f in new[] { 20.0, 50.0, 60.0, 125.0, 213.375, 1799.7, 1800.0 })
        {
            var raw = Adc(4096, t => 32 * Tone(f, t));
            double? peak = VibrationSpectrum.DominantHz(raw);
            Check(peak.HasValue && Math.Abs(peak.Value - f) < 0.04, $"sensor peak at {f} Hz");
        }
        var random = new Random(5109);
        foreach (int length in new[] { 4096, 15421, 240000 })
            Check(VibrationSpectrum.DominantHz(Adc(length, _ => random.Next(-500, 501))) is null,
                "broadband sensor noise");
        foreach (double f in new[] { 8.0, 1910.0 })
            Check(VibrationSpectrum.DominantHz(Adc(16123, t => 50 * Tone(f, t))) is null,
                "sensor peak outside analysis band");
        Check(VibrationSpectrum.DominantHz(Adc(16123, t => 0.8 * Tone(71.4, t))) is null,
            "sub-threshold sensor tone");
        var pair = Adc(4096, t => 32 * Tone(254.39453125, t) + 30 * Tone(125, t));
        Check(VibrationSpectrum.DominantHz(pair) is > 254.35 and < 254.44,
            "stronger off-grid tone beats weaker bin-centered tone");
        var impulse = Adc(4096, _ => 0);
        impulse[2048] = 4095;
        Check(VibrationSpectrum.DominantHz(impulse) is null, "isolated impact");

        // A stronger harmonic is deliberately reported at its actual frequency.
        var mixed = Adc(22123, t => 4 * Tone(101.15, t) + 11 * Tone(202.30, t) +
            random.Next(-18, 19) + 50 * Tone(0.9, t));
        var unchanged = (ushort[])mixed.Clone();
        double? peakHz = VibrationSpectrum.DominantHz(mixed);
        Check(peakHz.HasValue && Math.Abs(peakHz.Value - 202.30) < 0.1, "strong noisy harmonic");
        Check(mixed.SequenceEqual(unchanged), "raw sensor samples untouched");
        mixed[^1] = 4096;
        Check(VibrationSpectrum.DominantHz(mixed) is null, "invalid ADC code in tail");
        Console.WriteLine("PASS   raw vibration spectrum, band limits, noise rejection and sub-bin peaks");
    }

    private static double Tone(double hz, double t) => Math.Sin(Math.Tau * hz * t);

    // Deliberately ends inside a hop.
    private static float[] Make(Func<double, double> f) =>
        Enumerable.Range(0, Rate * 3 + 457).Select(i => (float)f((double)i / Rate)).ToArray();

    private static double Reduction(float[] input, float[] output) =>
        10 * Math.Log10(input.Sum(x => (double)x * x) / output.Sum(x => (double)x * x));

    private static double Snr(float[] target, float[] actual)
    {
        Check(target.Length == actual.Length, "unchanged duration");
        double error = 0, energy = 0;
        for (int i = 0; i < target.Length; i++)
        {
            double diff = target[i] - actual[i];
            error += diff * diff;
            energy += (double)target[i] * target[i];
        }
        return 10 * Math.Log10(energy / Math.Max(1e-20, error));
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("Enhancer test failed: " + what);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
