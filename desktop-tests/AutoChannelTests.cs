using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace OrbitSoundCapture;

internal static class AutoChannelTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Auto channel test failed · " + message);
    }

    private static float[] Tone(int frequency, double amplitude, int n) =>
        Enumerable.Range(0, n).Select(i => (float)(amplitude * Math.Sin(Math.Tau * frequency * i / 48000))).ToArray();

    private static float[] Route(float[] left, float[] right, int packet = 713)
    {
        var result = new List<float>();
        var auto = new AutoPair(result.AddRange);
        for (int i = 0; i < left.Length; i += packet)
        {
            int end = Math.Min(i + packet, left.Length);
            auto.Left(left[i..end]);
            auto.Right(right[i..end]);
        }
        auto.Finish();
        Check(result.Count == left.Length, "exact number of frames");
        return result.ToArray();
    }

    public static void Run()
    {
        const int n = 48000 + 327;
        var tone = Tone(440, .001, n);
        var quiet = new float[n];
        Check(Route(quiet, tone).SequenceEqual(tone), "right only and partial final frame");
        Check(Route(tone, quiet, 12000).SequenceEqual(tone), "left only with large packets");
        Check(Route(quiet, quiet).All(x => x == 0), "no manufactured sound");
        Check(Route(tone, tone.Select(x => -x).ToArray()).SequenceEqual(tone), "no cancellation");
        Check(Route(Tone(60, .15, n), tone).SequenceEqual(tone), "reject louder mains hum");
        Check(Route(Tone(400, 1, n), tone).SequenceEqual(tone), "reject overloaded side");
        Check(Route(tone, Tone(800, .0009, n)).SequenceEqual(tone), "stable selection");
        var moved = Route([..tone[..24000], ..quiet[24000..]], [..quiet[..24000], ..tone[24000..]]);
        Check(moved.Take(24000).SequenceEqual(tone.Take(24000)) &&
            moved.Skip(24240).SequenceEqual(tone.Skip(24240)), "switch to remaining signal");
        var broken = new AutoPair(_ => { });
        broken.Left([1f, 0f]);
        try { broken.Right([0f]); throw new InvalidOperationException("Unmatched packets accepted."); }
        catch (InvalidDataException) { }

        // The already published mono sample is the only signal. Simulate an
        // unconnected opposite channel, then repeat with reversed polarity.
        using (var reader = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "line-in.wav")))
        {
            Check(reader.WaveFormat is { Channels: 1, BitsPerSample: 16, SampleRate: 48000 }, "fixture format");
            var bytes = new byte[reader.Length];
            reader.ReadExactly(bytes);
            var sample = MemoryMarshal.Cast<byte, short>(bytes).ToArray().Select(x => x / 32768f).ToArray();
            var silent = new float[sample.Length];
            var inverse = sample.Select(x => -x).ToArray();
            foreach (var routed in new[] { Route(silent, sample), Route(sample, silent), Route(sample, inverse) })
            {
                Check(routed.SequenceEqual(sample), "preserve the released headphone take");
                Check(MelodyCheck.Analyze(routed).Matches == 13, "preserve all 13 matched notes");
            }
            Console.WriteLine("PASS  published Line In take, 13/16 notes with left, right and inverted-pair routing");
            var clean = PlaybackReduction.Reduce(sample, Sound.Example());
            Check(clean.Applied && Math.Abs(clean.DelaySamples - 112800) < 480, "align published melody");
            var remaining = MelodyCheck.Analyze(clean.Samples);
            Check(clean.SecondaryDelaySamples is int secondary && Math.Abs(secondary - 55752) < 480 &&
                remaining.Matches <= 4, "reduce both delayed copies in the archived test");
            double projection = 0, original = 0;
            var reference = Sound.Example();
            for (int i = 0; i < reference.Length; i++)
            {
                projection += clean.Samples[clean.DelaySamples + i] * reference[i];
                original += sample[clean.DelaySamples + i] * reference[i];
            }
            double change = 20 * Math.Log10(Math.Abs(projection / original));
            Console.WriteLine($"Published test after reduction · {clean.Summary} · aligned projection {change:F1} dB · {remaining.Matches}/16 note matches at {remaining.DelaySeconds:F2} s");
            Check(change < -3, "reduce the aligned component of the archived headphone sample");
        }

        foreach (int rate in new[] { 8000, 16000, 22050, 32000, 44100, 48000, 88200, 96000, 176400, 192000, 384000 })
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
            var stereo = new float[rate * 2];
            for (int i = 0; i < rate; i++) stereo[i * 2 + 1] = (float)(.01 * Math.Sin(Math.Tau * 440 * i / rate));
            var output = new List<float>();
            var auto = new AutoPair(output.AddRange);
            var left = new LineInput.ChannelStream(format, 0, auto.Left);
            var right = new LineInput.ChannelStream(format, 1, auto.Right);
            // One silent WASAPI packet can span several mono callbacks.
            // Auto must preserve its duration and resume on the sounding side.
            left.Silence(rate / 10, right);
            for (int i = 0; i < stereo.Length; i += 1482)
            {
                var packet = MemoryMarshal.AsBytes(stereo.AsSpan(i, Math.Min(1482, stereo.Length - i)));
                left.Push(packet);
                right.Push(packet);
            }
            left.Finish();
            right.Finish();
            auto.Finish();
            Check(output.Count == Sound.Rate + Sound.Rate / 10 && output.All(float.IsFinite) &&
                output.Take(Sound.Rate / 20).All(x => x == 0) &&
                output.Skip(Sound.Rate / 10).Average(x => Math.Abs(x)) is > .005f and < .008f,
                $"Auto resumes after 100 ms of silence at {rate} Hz");
        }

        foreach (int bits in new[] { 8, 16, 24, 32 })
        {
            var format = new WaveFormat(48000, bits, 8);
            var samples = new List<float>();
            var last = new LineInput.ChannelStream(format, 7, samples.AddRange);
            byte[] frame = new byte[format.BlockAlign];
            frame[^1] = bits == 8 ? (byte)192 : (byte)64;
            last.Push(frame);
            last.Finish();
            Check(samples.Single() == 0.5f, $"isolate channel 8 of PCM {bits}");
        }
    }
}
