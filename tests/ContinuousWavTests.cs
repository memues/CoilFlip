using System.Buffers.Binary;

namespace OrbitSoundCapture;

public static class ContinuousWavTests
{
    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("Orbit-Stream-");
        string PathFor(string file) => Path.Combine(folder.FullName, file);
        string blocked = PathFor("fail.002.wav");
        try
        {
            string path = PathFor("ses.wav");
            string existing = PathFor("ses.002.wav");
            File.WriteAllText(existing, "untouched");
            Throws<IOException>(() => new ContinuousWav(existing));
            Throws<ArgumentOutOfRangeException>(() => new ContinuousWav(path, -1));
            Throws<ArgumentOutOfRangeException>(() => new ContinuousWav(path, 61));
            Throws<ArgumentOutOfRangeException>(() => new ContinuousWav(path, 0, 0));
            Throws<ArgumentOutOfRangeException>(() => new ContinuousWav(path, 0, int.MaxValue));
            Throws<IOException>(() => new ContinuousWav(PathFor("missing/file.wav")));
            Check(!File.Exists(path), "validation before file creation");

            using (var wav = new ContinuousWav(path, 0, 4))
            {
                wav.Append([]);
                Check(wav.Frames == 0 && wav.FileCount == 1 && wav.CurrentPath == path, "initial status");
                wav.Append([-.5f, .5f]);
                wav.Append([float.NaN, float.PositiveInfinity]);
                Check(wav.Frames == 4 && wav.FileCount == 1, "no empty trailing file");
                wav.Append([-2, 1, .25f, -.25f, .125f, -.125f]);
                Check(wav.Frames == 10 && wav.FileCount == 3 && wav.CurrentPath == PathFor("ses.004.wav"),
                    "rollover in the middle of a callback, skip collisions");
                wav.Dispose();
                Throws<ObjectDisposedException>(() => wav.Append([1]));
            }
            Check(File.ReadAllText(existing) == "untouched", "pre-existing numbered file");
            Samples(path, [-16384, 16384, 0, 0]);
            Samples(PathFor("ses.003.wav"), [-32768, 32767, 8192, -8192]);
            Samples(PathFor("ses.004.wav"), [4096, -4096]);

            using (var gain = new ContinuousWav(PathFor("gain.wav"), 20))
                gain.Append([.05f, -.2f, float.MaxValue, float.NegativeInfinity]);
            Samples(PathFor("gain.wav"), [16384, -32768, 32767, 0]);
            using (var gain = new ContinuousWav(PathFor("max.wav"), 60))
                gain.Append([.0005f, -.0005f]);
            Samples(PathFor("max.wav"), [16384, -16384]);

            string longFile = PathFor("long.wav");
            using (var wav = new ContinuousWav(longFile))
            {
                var second = new float[48_000];
                for (int i = 1; i <= 11; i++)
                {
                    wav.Append(second);
                    Header(longFile, i * 48_000);
                }
                wav.Append([.5f, -.5f, 1]);
                Header(longFile, 11 * 48_000);
                Check(wav.Frames == 11 * 48_000 + 3, "visible sample count between checkpoints");
            }
            Header(longFile, 11 * 48_000 + 3);

            Directory.CreateDirectory(blocked);
            using (var wav = new ContinuousWav(PathFor("fail.wav"), 0, 2))
            {
                Throws<IOException>(() => wav.Append([1, -1, 1]));
                Throws<ObjectDisposedException>(() => wav.Append([1]));
                Check(wav.FileCount == 1 && wav.Frames == 2, "retain status on inaccessible continuation");
                Samples(wav.CurrentPath, [32767, -32768]);
            }
        }
        finally
        {
            if (Directory.Exists(blocked)) Directory.Delete(blocked);
            foreach (var file in folder.EnumerateFiles()) file.Delete();
            folder.Delete();
        }
        Console.WriteLine("PASS  continuous WAV checkpoints, fixed gain, splitting and failure recovery");
    }

    private static void Header(string path, int samples)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var header = new byte[44];
        file.ReadExactly(header);
        int I32(int i) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(i));
        short I16(int i) => BinaryPrimitives.ReadInt16LittleEndian(header.AsSpan(i));
        Check(header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && I32(4) == 36 + samples * 2 &&
            header.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8) && I32(16) == 16 && I16(20) == 1 &&
            I16(22) == 1 && I32(24) == 48000 && I32(28) == 96000 && I16(32) == 2 && I16(34) == 16 &&
            header.AsSpan(36, 4).SequenceEqual("data"u8) && I32(40) == samples * 2 &&
            file.Length >= 44 + 2L * samples, "valid PCM header");
    }

    private static void Samples(string path, short[] expected)
    {
        Header(path, expected.Length);
        byte[] bytes = File.ReadAllBytes(path);
        Check(bytes.Length == 44 + 2 * expected.Length, "exact segment length");
        for (int i = 0; i < expected.Length; i++)
            Check(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + 2 * i)) == expected[i], "PCM sample");
    }

    private static void Check(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException("Continuous WAV test failed: " + test);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
