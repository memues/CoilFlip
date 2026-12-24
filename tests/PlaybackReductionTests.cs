using OrbitSoundCapture;

internal static class PlaybackReductionTests
{
    private static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
        Console.WriteLine("PASS  " + what);
    }

    private static double Error(float[] measured, float[] target) =>
        measured.Zip(target, (a, b) => (a - b) * (double)(a - b)).Sum();

    public static void Run()
    {
        const int rate = Sound.Rate, length = 4 * rate;
        float[] desired = new float[length], reference = new float[length], silence = new float[length];
        var random = new Random(18);
        for (int i = 0; i < length; i++)
        {
            desired[i] = i > rate && i < length - rate / 2
                ? (float)(.04 * Math.Sin(Math.Tau * i * 1234 / rate)) : 0;
            reference[i] = (float)(.35 * (random.NextDouble() - .5));
        }
        foreach (int lag in new[] { 1389, -771, 0 })
        {
            float[] mixture = (float[])desired.Clone();
            for (int i = 0; i < length; i++)
            {
                int j = i - lag;
                if (j >= 0 && j < length) mixture[i] -= .66f * reference[j];
                if (j >= 37 && j < length + 37) mixture[i] += .16f * reference[j - 37];
            }
            float[] original = (float[])mixture.Clone();
            var result = PlaybackReduction.Reduce(mixture, reference);
            double improvement = 10 * Math.Log10(Error(mixture, desired) / Error(result.Samples, desired));
            double preserved = result.Samples.Zip(desired, (a, b) => a * b).Sum() / desired.Sum(x => x * x);
            Check(result.Applied && result.DelaySamples == lag && mixture.SequenceEqual(original) &&
                result.Samples.All(x => float.IsFinite(x) && Math.Abs(x) <= 1) &&
                improvement > 14 && Math.Abs(1 - preserved) < .05,
                $"inverted echo at {lag} samples, error reduction {improvement:F1} dB, target amplitude {preserved:P1}");
        }
        float[] twoPaths = (float[])desired.Clone();
        for (int i = 140; i < length; i++)
        {
            twoPaths[i] += .7f * reference[i - 140];
            if (i >= 41105) twoPaths[i] -= .4f * reference[i - 41105];
        }
        var dual = PlaybackReduction.Reduce(twoPaths, reference);
        double benefit = 10 * Math.Log10(Error(twoPaths, desired) / Error(dual.Samples, desired));
        Check(dual.Applied && dual.DelaySamples == 140 && dual.SecondaryDelaySamples == 41105 && benefit > 10,
            $"two distinct playback paths, error reduction {benefit:F1} dB");
        var unrelated = PlaybackReduction.Reduce(desired, reference);
        Check(!unrelated.Applied && desired.SequenceEqual(unrelated.Samples) && unrelated.Samples != desired,
            "unrelated playback cannot qualify a result");
        Check(!PlaybackReduction.Reduce(desired, silence).Applied &&
            !PlaybackReduction.Reduce(silence, reference).Applied, "no signal invented from either source alone");
        var tune = Sound.Example();
        var mix = desired.Zip(tune, (a, b) => a + b).ToArray();
        var music = PlaybackReduction.Reduce(mix, tune[..length]);
        double gain = music.Samples.Zip(desired, (a, b) => a * b).Sum() / desired.Sum(x => x * x);
        double improvementDb = 10 * Math.Log10(Error(mix, desired) / Error(music.Samples, desired));
        Check(music.Applied && improvementDb > 10 && Math.Abs(1 - gain) < .08,
            $"melody with an independent tone, error reduction {improvementDb:F1} dB, target amplitude {gain:P1}");
        var echo = (float[])reference.Clone();
        Array.Clear(echo, rate, rate);
        var gap = PlaybackReduction.Reduce(echo, reference);
        Check(gap.Applied && !gap.Samples.AsSpan(rate, rate).ContainsAnyExcept(0f), "preserve exact input silence");
        try { PlaybackReduction.Reduce(desired, reference, new CancellationToken(true)); throw new Exception(); }
        catch (OperationCanceledException) { Check(true, "playback reduction cancellation"); }
        try { PlaybackReduction.Reduce([], reference); throw new Exception(); }
        catch (ArgumentException) { Check(true, "reject incomplete input"); }
        desired[0] = float.NaN;
        try { PlaybackReduction.Reduce(desired, reference); throw new Exception(); }
        catch (ArgumentException) { Check(true, "nonfinite input rejected"); }
    }
}
