namespace OrbitSoundCapture;

public static class MelodyCheckTests
{
    public static void Run()
    {
        const int rate = 48000;
        Check(MelodyCheck.Analyze([]) == default, "empty input");
        Check(MelodyCheck.Analyze(new float[11 * rate]) == default, "blank recording");
        Check(MelodyCheck.Analyze(Enumerable.Repeat(0.3f, 11 * rate).ToArray()) == default, "DC only");
        Check(MelodyCheck.Analyze(Sound.Example()) == default, "missing quiet lead-in");

        var notes = Sound.Example();
        foreach (double delay in new[] { 0.70, 1.013, 1.535, 2.90 })
        {
            int start = (int)Math.Round(delay * rate);
            var clip = new float[11 * rate];
            for (int i = 0; i < notes.Length; i++) clip[start + i] = -0.003f * notes[i];
            var original = (float[])clip.Clone();
            var result = MelodyCheck.Analyze(clip);
            Check(result.Matches == 16 && Math.Abs(result.DelaySeconds - delay) < 0.04 &&
                result.RiseDb > 30 && double.IsFinite(result.RiseDb), "complete quiet melody");
            Check(clip.SequenceEqual(original), "unmodified input");
        }

        var random = new Random(991);
        var room = new float[11 * rate];
        for (int i = 0; i < room.Length; i++)
            room[i] = (float)(0.01 + 0.0002 * (random.NextDouble() - 0.5));
        Check(MelodyCheck.Analyze(room).Matches <= 2, "noise alone");
        const int offset = 61_400;
        for (int i = 0; i < notes.Length; i++)
        {
            room[offset + i] += 0.005f * notes[i];
            room[offset + i + 1670] += 0.002f * notes[i];
            room[offset + i + 4390] -= 0.0008f * notes[i];
        }
        var echo = MelodyCheck.Analyze(room);
        Check(echo.Matches >= 14 && Math.Abs(echo.DelaySeconds - offset / (double)rate) < 0.06 &&
            echo.RiseDb is > 7 and < 20, "noisy reflected signal");

        for (int i = 0; i < room.Length; i++)
            room[i] = (float)(0.2 * Math.Sin(Math.Tau * 440 * i / rate));
        Check(MelodyCheck.Analyze(room).Matches <= 1, "persistent single note");
        Array.Fill(room, float.NaN);
        Check(MelodyCheck.Analyze(room) == default, "invalid samples");
        Console.WriteLine("PASS   melody timing, polarity, gain, reflections and negative controls");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Melody test failed: " + name);
    }
}
