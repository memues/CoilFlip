using System.Buffers.Binary;
using System.IO;
using NAudio.Wave;
using OrbitSoundCapture;

// Pure in-memory PCM and IEEE float exercises. No endpoint or audio client is created.
internal static class FormatSimulation
{
    private const int TargetRate = 48000;
    private const int TargetFrames = TargetRate / 25; // 40 ms, integral at each tested rate
    private static readonly int[] Packets = [1, 63, 127, 2, 509, 37, 256];

    internal static void Run(Action<string, string, string, string, bool> check)
    {
        int[] rates = [8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000, 384000];
        int[] layouts = [1, 2, 3, 4, 6, 8];
        foreach (int rate in rates)
        foreach (int channels in layouts)
        {
            foreach (int bits in new[] { 8, 16, 24, 32 })
                Exercise(new WaveFormat(rate, bits, channels), false, "PCM", check);
            foreach (int bits in new[] { 32, 64 })
                Exercise(Format(WaveFormatEncoding.IeeeFloat, rate, bits, channels), true, "Float", check);
        }

        foreach (int rate in new[] { 44100, 48000, 96000 })
        {
            foreach (int channels in new[] { 2, 6, 8 })
            {
                Exercise(new WaveFormatExtensible(rate, 24, channels), false, "Extensible PCM", check);
                Exercise(new WaveFormatExtensible(rate, 32, channels), true, "Extensible float", check);
            }
            Exercise(new WaveFormat(rate, 16, 16), false, "PCM", check);
            Exercise(Format(WaveFormatEncoding.IeeeFloat, rate, 64, 64), true, "Float", check);
        }

        RejectInvalid(check);
    }

    private static WaveFormat Format(WaveFormatEncoding encoding, int rate, int bits, int channels)
    {
        int stride = channels * (bits / 8);
        return WaveFormat.CreateCustomFormat(encoding, rate, channels, rate * stride, stride, bits);
    }

    // Give every channel a distinct waveform. Wrong channel offsets, sign extension,
    // downmix weights, packet-edge discontinuities and gain errors affect the error score.
    private static double Tone(int channel, double seconds) =>
        (.35 + .03 * (channel % 7)) * Math.Sin(Math.Tau * (225 + 25 * channel) * seconds + .4 * channel);

    private static void Encode(Span<byte> target, bool floating, double value)
    {
        if (floating)
        {
            if (target.Length == 4) BinaryPrimitives.WriteSingleLittleEndian(target, (float)value);
            else BinaryPrimitives.WriteDoubleLittleEndian(target, value);
            return;
        }
        int sample = (int)Math.Round(value * (1L << (target.Length * 8 - 1)));
        if (target.Length == 1) target[0] = (byte)(128 + sample);
        else
            for (int i = 0; i < target.Length; i++)
                target[i] = unchecked((byte)(sample >> (8 * i)));
    }

    private static void Exercise(WaveFormat format, bool floating, string encoding,
        Action<string, string, string, string, bool> check)
    {
        int rate = format.SampleRate, channels = format.Channels, width = format.BitsPerSample / 8;
        int frames = rate / 25;
        byte[] data = new byte[frames * format.BlockAlign];
        for (int frame = 0; frame < frames; frame++)
        for (int channel = 0; channel < channels; channel++)
            Encode(data.AsSpan((frame * channels + channel) * width, width), floating, Tone(channel, frame / (double)rate));

        string description = FormattableString.Invariant($"{format.BitsPerSample}-bit, {rate} Hz, {channels} ch");
        void RunPath(int selected)
        {
            bool mix = selected < 0;
            string scenario = description + (mix ? ", mean of all channels" : FormattableString.Invariant($", channel {selected + 1}"));
            string actual;
            try
            {
                var result = new List<float>(TargetFrames);
                var capture = mix ? null : new LineInput.ChannelStream(format, selected, result.AddRange);
                var downmix = mix ? new WasapiEngine.MonoStream(format, result.AddRange) : null;
                for (int offset = 0, index = 0; offset < frames; index++)
                {
                    int count = Math.Min(frames - offset, Packets[index % Packets.Length]);
                    var packet = data.AsSpan(offset * format.BlockAlign, count * format.BlockAlign);
                    if (mix) downmix!.Push(packet);
                    else capture!.Push(packet);
                    offset += count;
                }
                if (mix) downmix!.Finish();
                else capture!.Finish();
                actual = Compare(result, selected, channels, width);
            }
            catch (Exception ex)
            {
                actual = ex.GetType().Name;
            }
            check(encoding + (mix ? " downmix" : " capture"), scenario, "matched", actual, actual == "matched");
        }

        RunPath(0);
        if (channels > 2) RunPath(channels / 2);
        if (channels > 1) RunPath(channels - 1);
        RunPath(-1);
    }

    private static string Compare(List<float> result, int selected, int channels, int width)
    {
        if (result.Count != TargetFrames) return "wrong duration";
        if (result.Any(x => !float.IsFinite(x) || Math.Abs(x) > 1)) return "invalid amplitude";

        // Independently sample the analytic waveform at the target clock. Exclude
        // only the start/end transient of the resampling filter, never packet edges.
        const int margin = 288;
        double sum = 0;
        for (int i = margin; i < TargetFrames - margin; i++)
        {
            double seconds = i / (double)TargetRate;
            double ideal = 0;
            if (selected >= 0) ideal = Tone(selected, seconds);
            else
            {
                for (int c = 0; c < channels; c++) ideal += Tone(c, seconds);
                ideal /= channels;
            }
            double delta = result[i] - ideal;
            sum += delta * delta;
        }
        double rmsError = Math.Sqrt(sum / (TargetFrames - 2 * margin));
        return rmsError <= (width == 1 ? .005 : .001) ? "matched" : "waveform mismatch";
    }

    private static void RejectInvalid(Action<string, string, string, string, bool> check)
    {
        void Reject(string scenario, Action attempt)
        {
            string actual = "accepted";
            try { attempt(); }
            catch (InvalidDataException) { actual = "rejected"; }
            catch (Exception ex) { actual = ex.GetType().Name; }
            check("Invalid audio format", scenario, "rejected", actual, actual == "rejected");
        }

        var stereo = new WaveFormat(48000, 16, 2);
        Reject("PCM16 stereo, channel below zero", () => new LineInput.ChannelStream(stereo, -1, _ => { }));
        Reject("PCM16 stereo, third channel", () => new LineInput.ChannelStream(stereo, 2, _ => { }));
        foreach (var (name, format) in new (string, WaveFormat)[]
        {
            ("PCM16, 7999 Hz", new WaveFormat(7999, 16, 2)),
            ("PCM16, 384001 Hz", new WaveFormat(384001, 16, 2)),
            ("PCM16, 65 channels", new WaveFormat(48000, 16, 65)),
            ("PCM64", Format(WaveFormatEncoding.Pcm, 48000, 64, 2)),
            ("IEEE float16", Format(WaveFormatEncoding.IeeeFloat, 48000, 16, 2)),
            ("A-law", Format(WaveFormatEncoding.ALaw, 48000, 8, 2)),
            ("PCM16 stereo, malformed stride", WaveFormat.CreateCustomFormat(WaveFormatEncoding.Pcm, 48000, 2, 288000, 6, 16))
        })
        {
            Reject(name + ", capture", () => new LineInput.ChannelStream(format, 0, _ => { }));
            Reject(name + ", downmix", () => new WasapiEngine.MonoStream(format, _ => { }));
        }
        Reject("PCM16 stereo, partial frame, capture", () => new LineInput.ChannelStream(stereo, 1, _ => { }).Push(new byte[7]));
        Reject("PCM16 stereo, partial frame, downmix", () => new WasapiEngine.MonoStream(stereo, _ => { }).Push(new byte[7]));
    }
}
