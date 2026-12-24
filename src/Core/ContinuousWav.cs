using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace OrbitSoundCapture;

/// <summary>
/// Continuous 48 kHz mono PCM16 recording. A single writer owns a bounded PCM buffer.
/// Counters and the current filename are available to the UI without waiting on disk I/O.
/// </summary>
public sealed class ContinuousWav : IDisposable
{
    private const int Rate = 48_000, HeaderSize = 44;
    private const int MaxSegmentFrames = Rate * 60 * 60 * 6; // Six hours, under 2 GiB including RIFF.
    private readonly object gate = new();
    private readonly byte[] pcm = new byte[8192];
    private readonly string firstPath;
    private readonly double gain;
    private readonly int segmentFrames;
    private SafeFileHandle? handle;
    private long frames;
    private int fileCount, ordinal, inFile;
    private string currentPath = "";
    private bool disposed;

    public long Frames => Volatile.Read(ref frames);
    public int FileCount => Volatile.Read(ref fileCount);
    public string CurrentPath => Volatile.Read(ref currentPath);

    public ContinuousWav(string path, int gainDb = 0) : this(path, gainDb, MaxSegmentFrames) { }

    /// <summary>Use a smaller segment size for short independent files or tests.</summary>
    public ContinuousWav(string path, int gainDb, int segmentFrames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (gainDb is < 0 or > 60) throw new ArgumentOutOfRangeException(nameof(gainDb));
        if (segmentFrames is < 1 or > MaxSegmentFrames) throw new ArgumentOutOfRangeException(nameof(segmentFrames));
        this.segmentFrames = segmentFrames;
        gain = Math.Pow(10, gainDb / 20d);
        firstPath = Path.GetFullPath(path);
        OpenNext();
    }

    private void OpenNext()
    {
        while (true)
        {
            int number = checked(++ordinal);
            string path = number == 1 ? firstPath : Path.Combine(Path.GetDirectoryName(firstPath)!,
                FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(firstPath)}.{number:D3}.wav"));
            SafeFileHandle next;
            try { next = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
            catch (IOException) when (number > 1 && File.Exists(path)) { continue; }
            catch (IOException ex) when (File.Exists(path))
            {
                throw new IOException("This file already exists. Choose another name for the recording.", ex);
            }

            try { WriteHeader(next, 0); }
            catch { next.Dispose(); throw; }
            handle = next;
            inFile = 0;
            Volatile.Write(ref currentPath, path);
            Volatile.Write(ref fileCount, fileCount + 1);
            return;
        }
    }

    public void Append(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                for (int offset = 0; offset < samples.Length;)
                {
                    if (inFile == segmentFrames)
                    {
                        CloseCurrent();
                        OpenNext();
                    }
                    int n = Math.Min(samples.Length - offset, pcm.Length / 2);
                    n = Math.Min(n, Math.Min(segmentFrames - inFile, Rate - inFile % Rate));
                    for (int i = 0; i < n; i++)
                    {
                        float value = samples[offset + i];
                        double scaled = float.IsFinite(value) ? value * gain * 32768d : 0;
                        short sample = (short)Math.Clamp(Math.Round(scaled), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), sample);
                    }
                    RandomAccess.Write(handle!, pcm.AsSpan(0, n * 2), HeaderSize + 2L * inFile);
                    offset += n;
                    inFile += n;
                    Volatile.Write(ref frames, frames + n);

                    // The last complete second stays playable even if the process exits abruptly.
                    if (inFile % Rate == 0) WriteHeader(handle!, inFile);
                    if (inFile % (10 * Rate) == 0) RandomAccess.FlushToDisk(handle!);
                }
            }
            catch (Exception ex)
            {
                disposed = true;
                Array.Clear(pcm);
                // A failing write may have committed a partial block. Preserve the last complete prefix.
                if (handle != null)
                {
                    try { RandomAccess.SetLength(handle, HeaderSize + 2L * inFile); }
                    catch (IOException) { }
                    finally
                    {
                        try { CloseCurrent(); }
                        catch (IOException) { }
                    }
                }
                throw new IOException("WAV recording stopped. Check the available disk space and the recording folder.", ex);
            }
        }
    }

    private static void WriteHeader(SafeFileHandle file, int count)
    {
        int dataBytes = checked(count * 2);
        Span<byte> header = stackalloc byte[HeaderSize];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
        RandomAccess.Write(file, header, 0);
    }

    private void CloseCurrent()
    {
        var file = handle;
        handle = null;
        if (file == null) return;
        using (file)
        {
            WriteHeader(file, inFile);
            RandomAccess.FlushToDisk(file);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Array.Clear(pcm);
            CloseCurrent();
        }
    }
}
