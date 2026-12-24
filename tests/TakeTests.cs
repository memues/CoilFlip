using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace OrbitSoundCapture;

public static class TakeTests
{
    public static void Run()
    {
        using (var memory = new Take(5))
        {
            memory.Append([.001f, .02f, -.003f, .004f]);
            memory.Seal();
            Check(memory.Read(1, 2).SequenceEqual(new[] { .02f, -.003f }), "in-memory line input selection");
            Check(memory.Envelope(2).SequenceEqual(new[] { .02f, .004f }), "in-memory peaks");
        }
        Throws<ArgumentOutOfRangeException>(() => new Take(61));
        using (var empty = new Take())
        {
            empty.Append([]);
            empty.Seal();
            Check(empty.Read(0, 0).Length == 0 && empty.Envelope(3).All(x => x == 0), "empty take");
        }

        using (var take = new Take())
        {
            var first = new[] { -.5f, .25f, .75f };
            take.Append(first);
            first[0] = 1;
            take.Append([-.25f, float.NaN, float.PositiveInfinity, -1.25f, .125f]);
            Check(take.Count == 8 && !take.Full, "count");
            Throws<InvalidOperationException>(() => take.Read(0, 1));
            Throws<InvalidOperationException>(() => take.Envelope(2));
            take.Seal();
            take.Seal();
            Check(take.Read(2, 4).SequenceEqual(new[] { .75f, -.25f, 0f, 0f }), "range across callbacks");
            Check(take.Envelope(4).SequenceEqual(new[] { .5f, .75f, 0f, 1.25f }), "absolute peaks");
            Check(take.Read(0, 1)[0] == -.5f && take.Read(8, 0).Length == 0, "seek after envelope");
            Throws<ArgumentOutOfRangeException>(() => take.Read(-1, 1));
            Throws<ArgumentOutOfRangeException>(() => take.Read(1, int.MaxValue));
            Throws<ArgumentOutOfRangeException>(() => take.Envelope(0));
            Throws<InvalidOperationException>(() => take.Append([1]));
            take.Dispose();
            Throws<ObjectDisposedException>(() => take.Read(0, 1));
        }

        // Reuse the same second. Exercise the full limit without a 15-minute managed array.
        using (var limit = new Take())
        {
            var second = new float[48_000];
            for (int i = 0; i < 899; i++) limit.Append(second);
            limit.Append(new float[47_998]);
            limit.Append([.25f, .5f, .75f]);
            limit.Append([1f]);
            limit.Seal();
            Check(limit.Full && limit.Count == 43_200_000, "15-minute cutoff");
            Check(limit.Read(Take.MaxFrames - 3, 3).SequenceEqual(new[] { 0f, .25f, .5f }), "partial final callback");
            var peaks = limit.Envelope(1301);
            Check(peaks[^1] == .5f && peaks.Sum() == .5f, "long envelope bin arithmetic");
        }

        TestWav();
        Console.WriteLine("PASS   take buffering, cutoff, peak envelope and PCM16 export");
    }

    private static void TestWav()
    {
        var folder = Directory.CreateTempSubdirectory("OrbitTests-");
        string output = Path.Combine(folder.FullName, "sound.wav");
        string blocked = Path.Combine(folder.FullName, "folder.wav");
        try
        {
            File.WriteAllText(output, "original");
            Throws<ArgumentException>(() => Take.SaveWav(output, []));
            Check(File.ReadAllText(output) == "original", "invalid export preserves original");

            var samples = new float[4100];
            samples[0] = -2;
            samples[1] = float.NaN;
            samples[2] = float.NegativeInfinity;
            samples[4095] = 2;
            samples[4096] = .5f;
            samples[^1] = -.5f;
            Take.SaveWav(output, samples);
            byte[] bytes = File.ReadAllBytes(output);
            int Int32(int pos) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos));
            short Int16(int pos) => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(pos));
            Check(bytes.Length == 44 + samples.Length * 2 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                Int32(4) == bytes.Length - 8 && bytes.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8), "RIFF sizes");
            Check(Int32(16) == 16 && Int16(20) == 1 && Int16(22) == 1 && Int32(24) == 48_000 &&
                Int32(28) == 96_000 && Int16(32) == 2 && Int16(34) == 16, "WAV format");
            Check(bytes.AsSpan(36, 4).SequenceEqual("data"u8) && Int32(40) == samples.Length * 2, "data sizes");
            Check(Int16(44) == -32768 && Int16(46) == 0 && Int16(48) == 0 &&
                Int16(44 + 4095 * 2) == 32767 && Int16(44 + 4096 * 2) == 16384 &&
                Int16(bytes.Length - 2) == -16384, "PCM conversion across blocks");

            Directory.CreateDirectory(blocked);
            try
            {
                Take.SaveWav(blocked, samples);
                throw new InvalidOperationException("Export must not replace a directory.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Check(Directory.GetFiles(folder.FullName).Length == 1 && File.Exists(output), "failed export cleanup");
        }
        finally
        {
            File.Delete(output);
            if (Directory.Exists(blocked)) Directory.Delete(blocked);
            folder.Delete();
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Take test failed: " + name);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
