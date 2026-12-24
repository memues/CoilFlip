using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OrbitSoundCapture;

public static class VibrationTests
{
    public static void Run()
    {
        foreach (int ms in new[] { -20, 0, 19, 21, 60020 })
            Reject<ArgumentOutOfRangeException>(() => new VibrationProtocol(ms));
        _ = new VibrationProtocol(60000);
        Check(VibrationProtocol.Info == "OVB1 4000 80\n", "handshake");

        // Independent known answers computed with Python struct.pack('<4sIHH', ...)
        // followed by little-endian 16-bit samples and zlib.crc32(header + payload).
        ushort[] dc = Enumerable.Repeat((ushort)2311, 80).ToArray();
        var flat = new VibrationProtocol(40);
        Check(flat.Accept(Frame(0, 0xA0C0437A, dc)).All(v => v == 0), "DC startup");
        Check(flat.Accept(Frame(80, 0xC9497A29, dc)).All(v => v == 0), "DC across packets");
        Check(!flat.Finished && flat.Count == 160, "requires terminal packet");
        var end = Frame(160, 0xA0611D09);
        Check(flat.Accept(end).Length == 0 && flat.Finished, "end confirmation");
        Reject<InvalidDataException>(() => flat.Accept(end));

        ushort[] cycle = [2048, 2063, 2077, 2088, 2096, 2098, 2096, 2088, 2077, 2063,
                          2048, 2033, 2019, 2008, 2000, 1998, 2000, 2008, 2019, 2033];
        var tone = Enumerable.Range(0, 80).Select(i => cycle[i % 20]).ToArray();
        var first = Frame(0, 0x87EF33A7, tone);
        var second = Frame(80, 0xEE660AF4, tone);
        Check(VibrationProtocol.FrameLength(first.AsSpan(0, 12)) == 176 &&
              VibrationProtocol.FrameLength(end.AsSpan(0, 12)) == 16, "frame lengths");
        var decoder = new VibrationProtocol(40);
        var a = decoder.Accept(first);
        Check(decoder.Snapshot().SequenceEqual(tone), "only validated raw samples before completion");
        var b = decoder.Accept(second);
        Check(a.Length == 960 && b.Length == 960 && a[0] == 0, "48 kHz output count");
        Check(Math.Abs(b[0] - a[^1]) < .02, "no reset at block boundary");
        double sine = 0, cosine = 0;
        for (int i = 0; i < b.Length; i++)
        {
            double angle = Math.Tau * 200 * i / 48000;
            sine += b[i] * Math.Sin(angle);
            cosine += b[i] * Math.Cos(angle);
        }
        double amplitude = 2 * Math.Sqrt(sine * sine + cosine * cosine) / b.Length;
        Check(amplitude is > .47 and < .52, "200 Hz amplitude at 50 ADC counts");
        decoder.Accept(end);
        Check(decoder.Finished, "tone complete");
        var adc = decoder.Snapshot();
        Check(adc.SequenceEqual(tone.Concat(tone)), "unchanged ADC samples across frames");
        adc[0] = 0;
        Check(decoder.Snapshot()[0] == 2048, "snapshot ownership");

        var swing = Enumerable.Range(0, 80).Select(i => (ushort)((i & 1) * 4095)).ToArray();
        var loud = new VibrationProtocol(20).Accept(Frame(0, 0x9D18C1FE, swing));
        Check(loud.All(v => float.IsFinite(v) && Math.Abs(v) <= 1), "finite full-scale result");

        var corrupt = first.ToArray();
        corrupt[20] ^= 1;
        var magic = first.ToArray();
        magic[0] = 0;
        var wrongSize = first.ToArray();
        wrongSize[8] = 79;
        var overflow = tone.ToArray();
        overflow[^1] = 4096;
        foreach (var bad in new[] { first[..5], first[..175], magic, wrongSize, corrupt, second,
            Frame(0, 0x099B669C, overflow), Frame(0, 0x0A2CFA85) })
        {
            var test = new VibrationProtocol(20);
            Reject<InvalidDataException>(() => test.Accept(bad));
            Check(test.Count == 0 && !test.Finished && test.Snapshot().Length == 0, "do not advance on invalid packet");
            Check(test.Accept(first).SequenceEqual(a), "failed packet preserves filter state");
        }
        var final = new VibrationProtocol(20);
        final.Accept(first);
        Reject<InvalidDataException>(() => final.Accept(first));  // duplicate
        Reject<InvalidDataException>(() => final.Accept(second)); // excess samples
        uint[] crc = [0x5F0A0943, 0x46113802, 0x6D3C6BC1, 0x74275A80, 0x3B66CC47, 0x227DFD06];
        for (ushort status = 1; status < crc.Length; status++)
            Reject<InvalidDataException>(() => final.Accept(Frame(80, crc[status], status: status)));
        Check(!final.Finished, "error status must not finish");
        final.Accept(Frame(80, crc[0]));
        Check(final.Finished, "valid terminal status");
        TestAdcCsv();
        Console.WriteLine("PASS   OVB1 framing, CRC, terminal status, DC rejection and 48 kHz interpolation");
    }

    private static void TestAdcCsv()
    {
        var folder = Directory.CreateTempSubdirectory("OrbitAdcTests-");
        string path = Path.Combine(folder.FullName, "sensor.csv");
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            File.WriteAllText(path, "original");
            Reject<ArgumentException>(() => AdcCsv.Save(path, []));
            Reject<InvalidDataException>(() => AdcCsv.Save(path, [2048, 4096]));
            Check(File.ReadAllText(path) == "original", "invalid ADC data preserves existing CSV");

            var samples = new ushort[4001];
            samples[1] = 4095;
            samples[3999] = 123;
            samples[4000] = 2048;
            AdcCsv.Save(path, samples);
            var lines = File.ReadAllLines(path);
            Check(lines.Length == 4002 && lines[0] == "sample,seconds,adc_12bit", "CSV header and sample count");
            Check(lines[1] == "0,0.00000,0" && lines[2] == "1,0.00025,4095", "CSV index and ADC limits");
            Check(lines[4000] == "3999,0.99975,123" && lines[4001] == "4000,1.00000,2048",
                "CSV 4 kHz time base and invariant decimals");
            Check(folder.GetFiles().Length == 1, "CSV temporary file cleanup");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            File.Delete(path);
            folder.Delete();
        }
        Console.WriteLine("PASS   raw 12-bit ADC CSV, timing and atomic replacement");
    }

    private static byte[] Frame(uint index, uint crc, ushort[]? samples = null, ushort status = 0)
    {
        samples ??= [];
        var frame = new byte[16 + 2 * samples.Length];
        "OVB1"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), index);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), (ushort)samples.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(10), status);
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(12 + 2 * i), samples[i]);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(frame.Length - 4), crc);
        return frame;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("OVB1 test failed: " + name);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
