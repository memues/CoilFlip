using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace OrbitSoundCapture;

/// <summary>All data is synthetic. No endpoint is enumerated or opened.</summary>
public static class ConverterTests
{
    public static void Run()
    {
        foreach (int rate in new[] { 8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 192000 })
            CheckTone(rate);

        foreach (int bits in new[] { 8, 16, 24, 32 })
        {
            var blocks = new List<float[]>();
            var converter = new WasapiEngine.MonoStream(new WaveFormat(48000, bits, 1), blocks.Add);
            var data = new byte[2 * bits / 8];
            if (bits > 8) data[bits / 8 - 1] = 128;
            data[^1] = bits == 8 ? (byte)255 : (byte)127;
            converter.Push(data);
            converter.Finish();
            var mono = blocks.Single();
            Check(mono.Length == 2 && mono[0] == -1 && mono[1] > .99f, $"PCM {bits}");
        }

        var results = new List<float[]>();
        var stream = new WasapiEngine.MonoStream(WaveFormat.CreateIeeeFloatWaveFormat(48000, 1), results.Add);
        float[] invalid = [float.NaN, float.PositiveInfinity, -2, 3];
        stream.Push(MemoryMarshal.AsBytes(invalid.AsSpan()));
        Check(results.Single().SequenceEqual(new float[] { 0, 0, -1, 1 }), "finite output");
        Reject(() => stream.Push(new byte[3]));
        Reject(() => stream.PadTo(3 * TimeSpan.TicksPerSecond, 10));

        foreach (int rate in new[] { 44100, 48000 })
        {
            var blocks = new List<float[]>();
            var clock = new WasapiEngine.MonoStream(new WaveFormat(rate, 16, 1), blocks.Add);
            clock.PadTo(TimeSpan.TicksPerSecond, 20);
            clock.Silence(rate / 2);
            clock.PadTo(2 * TimeSpan.TicksPerSecond, 20);
            clock.Finish();
            Check(blocks.Sum(b => b.Length) == 96000 && blocks.All(b => b.All(x => x == 0)), "idle timeline");
        }

        foreach (var (rate, count) in new[] { (32000, 49), (96000, 15), (192000, 70) })
        {
            int frames = 0;
            var converter = new WasapiEngine.MonoStream(new WaveFormat(rate, 16, 1), b => frames += b.Length);
            for (int i = 0; i < count; i++) converter.Push(new byte[2]);
            converter.Finish();
            Check(frames == (int)Math.Round(count * 48000d / rate), "one-frame packets and tail rounding");
        }
    }

    private static void CheckTone(int rate)
    {
        // Stereo at different gains should yield a 0.5 peak mono sine at 440 Hz.
        var frames = new List<float[]>();
        var converter = new WasapiEngine.MonoStream(new WaveFormatExtensible(rate, 32, 2), frames.Add);
        var source = new float[2 * rate];
        for (int i = 0; i < rate; i++)
        {
            double sample = Math.Sin(Math.Tau * i * 440 / rate);
            source[2 * i] = (float)(sample * .7);
            source[2 * i + 1] = (float)(sample * .3);
        }
        var rng = new Random(600);
        for (int pos = 0; pos < rate;)
        {
            int count = Math.Min(rng.Next(1, 512), rate - pos);
            converter.Push(MemoryMarshal.AsBytes(source.AsSpan(2 * pos, 2 * count)));
            pos += count;
        }
        converter.Finish();
        var mono = frames.SelectMany(a => a).ToArray();
        Check(frames.Distinct().Count() == frames.Count, "owned callback arrays");
        Check(mono.Length == 48000 && mono.All(v => float.IsFinite(v) && Math.Abs(v) <= 1), $"duration at {rate}");
        double squareError = 0;
        for (int i = 500; i < mono.Length - 500; i++)
        {
            double error = mono[i] - .5 * Math.Sin(Math.Tau * i * 440 / 48000);
            squareError += error * error;
        }
        Check(Math.Sqrt(squareError / (mono.Length - 1000)) < .0001, $"phase and gain at {rate}");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected invalid stream rejection.");
    }

    private static void Check(bool valid, string test)
    {
        if (!valid) throw new InvalidOperationException($"Converter test failed ({test}).");
    }
}
