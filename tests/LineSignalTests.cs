namespace OrbitSoundCapture;

public static class LineSignalTests
{
    private const int Rate = 48_000;

    public static void Run()
    {
        Throws<ArgumentNullException>(() => LineSignal.Report(null!));
        Throws<ArgumentNullException>(() => LineSignal.Boost(null!, 0));
        Throws<ArgumentOutOfRangeException>(() => LineSignal.Boost([], -1));
        Throws<ArgumentOutOfRangeException>(() => LineSignal.Boost([], 61));

        Report([], "Inconclusive", "5 s");
        Report(new float[5 * Rate - 1], "Inconclusive", "5 s");
        Report(new float[5 * Rate], "Failed", "≤−120");
        Report(Enumerable.Repeat(0.1f, 5 * Rate).ToArray(), "Failed", "≤−120");
        Report(Trial(0.001, 0.001), "Failed", "No clear increase");
        Report(Trial(0.001, 0.002), "Inconclusive", "limited");
        Report(Trial(0.001, 0.01), "Passed", "+20.0 dB");
        Report(Trial(0, 0.00001), "Inconclusive", "weak");
        Report(Trial(0, 0.001), "Passed", "≤−120");
        Report(Trial(0.001, 1.2), "Inconclusive", "Clipping");
        foreach (int f in new[] { 50, 60, 100, 120 })
            Report(Trial(0.0001, 0.02, f), "Inconclusive", "50/60 Hz");

        var transient = Trial(0.0001, 0.0001);
        transient[3 * Rate] = 0.9f;
        Report(transient, "Failed", "No clear increase");
        var unstable = Trial(0.0001, 0.1);
        for (int i = Rate; i < 2 * Rate; i++) unstable[i] *= 100;
        Report(unstable, "Inconclusive", "unstable");
        var malformed = Trial(0.0001, 0.01);
        malformed[7512] = float.NaN;
        Report(malformed, "Inconclusive", "Invalid");
        var sustained = Trial(0.001, 0.01);
        string first = LineSignal.Report(sustained);
        Check(LineSignal.Report([.. sustained, float.NaN, 1.0f]) == first, "ignore data after five seconds");
        CheckTrialPair(unstable, malformed);
        CheckRecommendations();

        float[] dry = [-0.95f, 0, 0.002f, 1.1f, float.NaN, float.PositiveInfinity];
        var bypass = LineSignal.Boost(dry, 0);
        Check(!ReferenceEquals(dry, bypass) && bypass.SequenceEqual(new[] { -0.95f, 0, 0.002f, 1.1f, 0, 0 }),
            "unity bypass sanitizes non-finite values");
        Check(LineSignal.Boost([], 40).Length == 0, "empty gain");
        Check(LineSignal.Boost(new float[Rate], 60).All(v => v == 0), "silent gain");
        Check(LineSignal.Boost(Enumerable.Repeat(0.03f, Rate).ToArray(), 60).All(v => v == 0),
            "constant offset produces no onset");
        float[] invalid = [float.NaN, -float.MaxValue, float.MaxValue, float.NegativeInfinity, 0];
        Check(LineSignal.Boost(invalid, 60).All(v => float.IsFinite(v) && Math.Abs(v) <= 0.8f),
            "extreme peaks stay finite");

        var tone = Tone(0.001, 1000);
        var copy = (float[])tone.Clone();
        var gained = LineSignal.Boost(tone, 20);
        double ratio = Rms(gained) / Rms(tone);
        Check(tone.SequenceEqual(copy) && gained.Length == tone.Length, "input unchanged and duration retained");
        Check(ratio is > 9.5 and <= 10.01 && gained.Max(x => Math.Abs(x)) <= 0.010001f,
            "20 dB gain stays within setting");
        var crest = Enumerable.Range(0, Rate).Select(i => (float)(0.001 * Math.Cos(Math.Tau * 1000 * i / Rate))).ToArray();
        Check(Rms(LineSignal.Boost(crest, 20)) / Rms(crest) is > 9.5 and <= 10.01,
            "initial crest does not reduce gain");
        var gap = (float[])tone.Clone();
        Array.Clear(gap, 12000, 8000);
        Check(LineSignal.Boost(gap, 40).AsSpan(12000, 8000).IndexOfAnyExcept(0f) == -1,
            "digital silence stays silent");
        Check(Rms(LineSignal.Boost(Tone(0.001, 5), 20)) < Rms(gained) * 0.2, "low-frequency rolloff");
        var capped = LineSignal.Boost(tone, 60);
        Check(capped.Max(x => Math.Abs(x)) is > 0.7999f and <= 0.8f, "global peak ceiling");
        var twoLevels = Tone(0.01, 1000);
        for (int i = Rate / 2; i < Rate; i++) twoLevels[i] *= 0.1f;
        var both = LineSignal.Boost(twoLevels, 60);
        double balance = Rms(both[..(Rate / 2)]) / Rms(both[(Rate / 2)..]);
        Check(balance is > 9.99 and < 10.01, "global gain preserves level changes");
        Console.WriteLine("PASS   line-input level check, hum, clipping, weak signals and bounded gain");
    }

    private static void CheckTrialPair(float[] unstable, float[] malformed)
    {
        var silent = new float[5 * Rate];
        Throws<ArgumentNullException>(() => LineSignal.CompareTrial(null!, silent));
        Throws<ArgumentNullException>(() => LineSignal.CompareTrial(silent, null!));
        Throws<ArgumentException>(() => LineSignal.CompareTrial(silent[..^1], silent));
        Throws<ArgumentException>(() => LineSignal.CompareTrial(silent, [.. silent, 0f]));

        static void Pair(float[] left, float[] right, int expected, bool passed, string diagnostic)
        {
            var result = LineSignal.CompareTrial(left, right);
            string text = result.Summary;
            Check(result.Channel == expected && result.Passed == passed &&
                text.StartsWith("Passed", StringComparison.Ordinal) == passed &&
                text.Contains(expected == 0 ? "Left" : "Right") && text.Contains(diagnostic) &&
                text.Contains("dBFS") && text.Count(c => c == '→') == 2 && text.Length <= 110 &&
                !text.Contains('\n'), text);
        }

        var quietRise = Trial(0, 0.0001);
        var original = (float[])quietRise.Clone();
        var loudFlat = Trial(0.1, 0.1);
        Pair(loudFlat, quietRise, 1, true, "L −23.0→−23.0 flat · R ≤−120→−83.0 clear rise");
        Pair(quietRise, Trial(0.01, 0.1), 0, true, "clear rise");
        Pair(quietRise, quietRise, 0, true, "clear rise");
        Pair(loudFlat, Trial(0, 0.00001), 1, false, "too weak");
        Pair(Trial(0.001, 0.002), loudFlat, 0, false, "small rise");
        Pair(silent, loudFlat, 1, false, "Check the plug");
        Pair(silent, silent, 0, false, "silent");
        Pair(unstable, loudFlat, 1, false, "unstable");
        Pair(malformed, quietRise, 1, true, "invalid");
        Pair(Trial(0, 1.2), silent, 1, false, "clipping");
        Pair(Trial(0, 0.1, 60), quietRise, 1, true, "mains hum");
        var noisy = Trial(0, 0.1);
        Trial(0.0001, 0, 50).AsSpan(0, 2 * Rate).CopyTo(noisy);
        Pair(loudFlat, noisy, 0, false, "mains hum");
        Check(quietRise.SequenceEqual(original), "five-second comparison leaves audio unchanged");
        Console.WriteLine("PASS   independent five-second channel levels, relative rise and artifact rejection");
    }

    private static void CheckRecommendations()
    {
        Throws<ArgumentNullException>(() => LineSignal.Recommend(null!, []));
        Throws<ArgumentNullException>(() => LineSignal.Recommend([], null!));
        Check(LineSignal.Analyze([]) == (-120d, false, false, false), "empty frame");
        var frame = LineSignal.Analyze(Tone(0.01, 60).AsSpan(0, Rate / 10));
        Check(frame.Hum && !frame.Invalid && !frame.Overload && Math.Abs(frame.Level + 43.01) < 0.01,
            "100 ms input frame level and mains detection");

        var quiet = Trial(0.0001, 0.0001);
        var loud = Trial(0.0001, 0.01);
        var soft = Trial(0.0001, 0.002);
        float[] left = [.. loud, .. quiet];
        float[] right = [.. quiet, .. soft];
        float[] silent = new float[10 * Rate];
        float[] copy = (float[])left.Clone();
        Choice(left, right, 0, "Use Left");
        Choice([.. soft, .. quiet], [.. quiet, .. loud], 1, "Use Right");
        Choice(left, [.. quiet, .. Trial(0.01, 0.06)], 0, "Use Left"); // Louder right, lower rise.
        Choice(right, left, 1, "reversed");
        Choice([.. quiet, .. loud], left, null, "reversed");
        Choice(left, [.. quiet, .. loud], null, "equally");
        Choice(left, [.. quiet, .. Trial(0.0001, 0.009)], null, "equally");
        Choice(left, left, null, "equally");
        Choice(silent, left, 1, "opposite");
        Choice([.. quiet, .. loud], silent, 0, "opposite");
        Choice(silent, [.. loud, .. loud], 1, "both prompts");
        Choice(silent, silent, null, "Neither");
        Choice(left, right[..^1], null, "10-second");
        Choice([], [], null, "10-second");
        Choice(left, [.. quiet, .. Trial(0, 0.00001)], null, "Inconclusive");
        Choice(left, [.. Trial(0.0001, 0.0002), .. quiet], null, "Inconclusive");
        Choice(left, [.. Trial(0.001, 1.2), .. quiet], null, "Clipping");
        foreach (int hz in new[] { 50, 60, 100, 120 })
            Choice(left, [.. quiet, .. Trial(0, 0.01, hz)], null, "hum");
        var noisy = Trial(0.0001, 0.01);
        for (int i = Rate; i < 2 * Rate; i++) noisy[i] *= 100;
        Choice(left, [.. noisy, .. quiet], null, "varied");
        Trial(0.0001, 0, 50).AsSpan(0, 2 * Rate).CopyTo(noisy);
        Choice(left, [.. quiet, .. noisy], null, "hum");
        float[] invalid = (float[])left.Clone();
        invalid[^1] = float.NaN;
        Choice(invalid, right, null, "Invalid");
        Check(left.SequenceEqual(copy), "recommendation leaves audio unchanged");
        Console.WriteLine("PASS   channel comparison, alternate routing, ties and unreliable input");
    }

    private static void Choice(float[] left, float[] right, int? expected, string detail)
    {
        var (channel, guidance) = LineSignal.Recommend(left, right);
        Check(channel == expected && guidance.Contains(detail, StringComparison.Ordinal) && guidance.Length <= 95,
            $"expected {expected} ({detail}), got {channel} ({guidance})");
    }

    private static float[] Trial(double quiet, double active, int frequency = 1000)
    {
        var x = new float[5 * Rate];
        for (int i = 0; i < x.Length; i++)
        {
            double amplitude = i < 2 * Rate ? quiet : active;
            x[i] = (float)(amplitude * Math.Sin(Math.Tau * frequency * i / Rate));
        }
        return x;
    }

    private static float[] Tone(double amplitude, int frequency) =>
        Enumerable.Range(0, Rate).Select(i => (float)(amplitude * Math.Sin(Math.Tau * frequency * i / Rate))).ToArray();

    private static double Rms(float[] x) =>
        Math.Sqrt(x.Skip(x.Length / 2).Average(v => (double)v * v));

    private static void Report(float[] samples, string verdict, string detail)
    {
        string text = LineSignal.Report(samples);
        Check(text.Length <= 125 && !text.Contains('\n') && !text.Contains('\r') && text.Contains("dBFS") &&
              text.StartsWith(verdict, StringComparison.Ordinal) && text.Contains(detail, StringComparison.Ordinal), text);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Line input test failed: " + message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
