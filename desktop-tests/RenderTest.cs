using System.Diagnostics;
using System.Runtime.InteropServices;
namespace OrbitSoundCapture;

/// <summary>Explicit, short, local render check. Never runs during CI or startup.</summary>
internal static class RenderTest
{
    public static int Run(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("Choose a render endpoint.");
        var output = WasapiEngine.Devices().Single(e => e.Label.Contains(label, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Render endpoint {output.Label} · {WasapiEngine.Format(output.Id)}");
        var data = new List<float>();
        var reference = new float[Sound.Rate * 5 / 2];
        double phase = 0;
        for (int i = 0; i < reference.Length; i++)
        {
            double t = i / (double)Sound.Rate;
            double f = 360 + 310 * t + 60 * Math.Sin(1.9 * t * t);
            phase += Math.Tau * f / Sound.Rate;
            reference[i] = (float)(Math.Sin(phase) * .095 * Math.Min(1,
                Math.Min(i, reference.Length - 1 - i) / 3000.0));
        }
        Exception? err = null;
        using var capture = new WasapiEngine();
        using var playback = new WasapiEngine();
        capture.Failed += e => err = e;
        var watch = Stopwatch.StartNew();
        try
        {
            capture.Start(output.Id, samples => data.AddRange(samples));
            Thread.Sleep(150);
            if (err != null) throw err;
            playback.Play(reference, output.Id, 1);
            while (playback.Playing && watch.Elapsed.TotalMilliseconds < 2800) Thread.Sleep(10);
            if (playback.PlaybackError != null) throw playback.PlaybackError;
            Thread.Sleep(120);
        }
        finally { capture.Stop(); playback.Stop(); }
        if (err != null) throw err;
        double best = 0;
        int lag = -1, count = 2 * Sound.Rate;
        for (int offset = 0; offset <= Math.Min(data.Count - count, Sound.Rate / 2); offset++)
        {
            double xx = 0, yy = 0, xy = 0;
            for (int i = 0; i < count; i += 31)
            {
                double x = reference[i], y = data[offset + i];
                xx += x * x;
                yy += y * y;
                xy += x * y;
            }
            double r = xy / Math.Sqrt(1e-20 + xx * yy);
            if (r > best) { best = r; lag = offset; }
        }
        Console.WriteLine($"Frames = {data.Count}, peak = {data.Select(Math.Abs).DefaultIfEmpty().Max():F4}, alignment = {1000.0 * lag / Sound.Rate:F1} ms, r = {best:F4}");
        CollectionsMarshal.AsSpan(data).Clear();
        return best >= .70 ? 0 : 1;
    }
}
