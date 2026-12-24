namespace OrbitSoundCapture;

public static class Sound
{
    public const int Rate = 48000;

    // Deterministic original test signal. No device access.
    public static float[] Example()
    {
        int[] keys = [57, 64, 69, 72, 76, 72, 64, 67, 53, 60, 65, 69, 60, 62, 64, 57];
        float[] data = new float[8 * Rate];
        var noise = new Random(454);
        for (int i = 0; i < data.Length; i++)
        {
            int j = i / (Rate / 2);
            double t = i % (Rate / 2) / (double)Rate;
            double w = Math.Tau * 440 * Math.Pow(2, (keys[j] - 69) / 12d) * t;
            double env = Math.Min(1, t * 95) * Math.Min(1, (.5 - t) * 20) * Math.Exp(-6 * t);
            double note = .36 * Math.Sin(w) + .10 * Math.Sin(2.003 * w) + .052 * Math.Sin(3 * w);
            data[i] = (float)(note * env * (.76 + .21 * Math.Cos(j * 2.42)) + .026 * (noise.NextDouble() - .5));
        }
        return data;
    }

    public static string Clock(double seconds)
    {
        TimeSpan t = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 3600));
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}";
    }

    public static string Db(float peak) => peak < .00001 ? "−∞" : $"{20 * Math.Log10(peak):0.0}";

    public static (int Start, int Length) Clip(int total, double from, double to)
    {
        if (total < 0 || !double.IsFinite(from) || !double.IsFinite(to)) throw new ArgumentOutOfRangeException();
        int start = (int)Math.Round(total * Math.Clamp(Math.Min(from, to), 0, 1));
        int end = (int)Math.Round(total * Math.Clamp(Math.Max(from, to), 0, 1));
        return end - start < Math.Min(total, Rate / 20) ? (0, total) : (start, end - start);
    }
}

/// <summary>Bounded, ten-second display history. Disk recording is independent of the UI refresh rate.</summary>
public sealed class Meter
{
    const int Frames = Sound.Rate / 60;
    private readonly float[] history = new float[600];
    private int position, n;
    private float bucket, peak;
    private long clipped;
    private readonly object gate = new();

    public void Push(float[] block)
    {
        lock (gate)
        {
            foreach (float sample in block)
            {
                float v = float.IsFinite(sample) ? Math.Abs(sample) : 0;
                if (v >= .9999f) clipped++;
                bucket = Math.Max(v, bucket);
                peak = Math.Max(peak, v);
                if (++n < Frames) continue;
                history[position] = bucket;
                position = (position + 1) % history.Length;
                bucket = 0;
                n = 0;
            }
        }
    }

    public (float[] Points, float Peak, float Current, long Clipped) Snapshot()
    {
        lock (gate)
        {
            var a = new float[history.Length];
            Array.Copy(history, position, a, 0, a.Length - position);
            Array.Copy(history, 0, a, a.Length - position, position);
            return (a, peak, Math.Max(bucket, Math.Max(a[^1], Math.Max(a[^2], a[^3]))), clipped);
        }
    }
}
