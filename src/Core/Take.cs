using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OrbitSoundCapture;

/// <summary>One 48 kHz mono recording. Short analog inputs can stay entirely in memory.</summary>
public sealed class Take : IDisposable
{
    private const int Rate = 48_000;
    public const int MaxFrames = Rate * 900;
    private readonly object gate = new();
    private readonly float[] block = new float[8192];
    private readonly Stream spool;
    private int count;
    private bool ready, disposed;

    public int Count => Volatile.Read(ref count);
    public bool Full => Count == MaxFrames;

    public Take(int memorySeconds = 0)
    {
        if (memorySeconds is < 0 or > 60) throw new ArgumentOutOfRangeException(nameof(memorySeconds));
        if (memorySeconds != 0)
        {
            spool = new MemoryStream(checked(memorySeconds * Rate * sizeof(float)));
            return;
        }
        // Create and request deletion in the same open, with no shared read access.
        string path = Path.Combine(Path.GetTempPath(), "coilflip-" + Path.GetRandomFileName());
        spool = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    /// <summary>Keep only the prefix that fits. Later callbacks at the time limit are harmless.</summary>
    public void Append(float[] mono)
    {
        ArgumentNullException.ThrowIfNull(mono);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (ready) throw new InvalidOperationException("Cannot add samples to a finished recording.");
            int length = Math.Min(mono.Length, MaxFrames - count);
            try
            {
                for (int offset = 0; offset < length; offset += block.Length)
                {
                    int n = Math.Min(block.Length, length - offset);
                    for (int j = 0; j < n; j++)
                    {
                        float v = mono[offset + j];
                        block[j] = float.IsFinite(v) ? v : 0;
                    }
                    spool.Write(MemoryMarshal.AsBytes(block.AsSpan(0, n)));
                }
                Volatile.Write(ref count, count + length);
            }
            catch { Dispose(); throw; }
        }
    }

    public void Seal()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (ready) return;
            try { spool.Flush(); }
            catch { Dispose(); throw; }
            ready = true;
        }
    }

    private void RequireSealed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ready) throw new InvalidOperationException("Stop recording first.");
    }

    private void ReadInto(int first, Span<float> samples)
    {
        try
        {
            spool.Position = (long)first * sizeof(float);
            spool.ReadExactly(MemoryMarshal.AsBytes(samples));
        }
        catch { Dispose(); throw; }
    }

    public float[] Read(int first, int count)
    {
        lock (gate)
        {
            RequireSealed();
            if (first < 0 || first > this.count) throw new ArgumentOutOfRangeException(nameof(first));
            if (count < 0 || count > this.count - first) throw new ArgumentOutOfRangeException(nameof(count));
            var result = new float[count];
            ReadInto(first, result);
            return result;
        }
    }

    public float[] Envelope(int bins)
    {
        lock (gate)
        {
            RequireSealed();
            if (bins is < 1 or > MaxFrames) throw new ArgumentOutOfRangeException(nameof(bins));
            var peaks = new float[bins];
            for (int first = 0; first < count; first += block.Length)
            {
                int n = Math.Min(block.Length, count - first);
                ReadInto(first, block.AsSpan(0, n));
                for (int j = 0; j < n; j++)
                {
                    int bin = (int)((long)(first + j) * bins / count);
                    peaks[bin] = Math.Max(peaks[bin], Math.Abs(block[j]));
                }
            }
            return peaks;
        }
    }

    /// <summary>Write a complete PCM16 file next to the destination before replacing it.</summary>
    public static void SaveWav(string path, float[] mono)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(mono);
        if (mono.Length == 0) throw new ArgumentException("No audio to save.", nameof(mono));
        int dataBytes = checked(mono.Length * sizeof(short));
        string destination = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(destination) ?? throw new ArgumentException("Enter a file name.", nameof(path));
        string staging = Path.Combine(folder, "coilflip-" + Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
                writer.Write("RIFF"u8);
                writer.Write(checked(36 + dataBytes));
                writer.Write("WAVEfmt "u8);
                writer.Write(16);             // PCM format chunk length
                writer.Write((short)1);       // Linear PCM
                writer.Write((short)1);       // Mono
                writer.Write(Rate);
                writer.Write(Rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(dataBytes);

                Span<byte> pcm = stackalloc byte[8192];
                for (int first = 0; first < mono.Length; first += pcm.Length / 2)
                {
                    int n = Math.Min(pcm.Length / 2, mono.Length - first);
                    for (int j = 0; j < n; j++)
                    {
                        float v = mono[first + j];
                        float scaled = float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) * 32768f : 0;
                        short sample = (short)Math.Clamp(MathF.Round(scaled), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(pcm[(2 * j)..], sample);
                    }
                    writer.Write(pcm[..(n * 2)]);
                }
                writer.Flush();
                output.Flush(flushToDisk: true);
            }
            File.Move(staging, destination, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(staging);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Array.Clear(block);
            if (spool is MemoryStream memory) Array.Clear(memory.GetBuffer());
            spool.Dispose();
        }
    }
}
