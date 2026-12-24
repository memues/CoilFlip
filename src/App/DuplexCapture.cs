using System.Diagnostics;
using System.IO;

namespace OrbitSoundCapture;

/// <summary>
/// Captures a verified analog input and an expressly chosen playback reference.
/// Only the processed mono input leaves this operation.
/// </summary>
internal static class DuplexCapture
{
    public static async Task<ReductionResult> RunAsync(Endpoint input, Endpoint output, int channel,
        int seconds, IProgress<double>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (seconds is < 2 or > 60) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (channel is < LineInput.AutoChannel or >= LineInput.MaxChannels)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (string.IsNullOrWhiteSpace(input.Id) || string.IsNullOrWhiteSpace(output.Id) ||
            string.Equals(input.Id, output.Id, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a physical Line In and a separate playback device.");
        token.ThrowIfCancellationRequested();

        // Device validation, worker joins and offline processing all run off the UI thread.
        return await Task.Run(async () =>
        {
            int channels = LineInput.Describe(input).Channels;
            if (channels is < 1 or > LineInput.MaxChannels || channel >= channels)
                throw new InvalidOperationException("The selected Line In channel is unavailable.");
            _ = WasapiEngine.Format(output.Id);
            token.ThrowIfCancellationRequested();
            int frames = seconds * Sound.Rate;
            var signal = new FrameBuffer(frames);
            var reference = new FrameBuffer(frames);
            try
            {
                using (var line = new LineInput())
                using (var loopback = new WasapiEngine())
                {
                    Exception? failure = null;
                    void Fail(Exception error) => Interlocked.CompareExchange(ref failure, error, null);
                    line.Failed += Fail;
                    loopback.Failed += Fail;
                    progress?.Report(0);
                    token.ThrowIfCancellationRequested();
                    var clock = Stopwatch.StartNew();
                    line.Start(input, signal.Append, channel);
                    token.ThrowIfCancellationRequested();
                    loopback.Start(output.Id, reference.Append);

                    // Each source has its own clock. Stop each worker as soon as
                    // its requested duration is full, even if the other stalls.
                    bool lineDone = false, referenceDone = false;
                    int lastCount = 0;
                    long lastProgress = 0;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Volatile.Read(ref failure) is Exception error) throw error;
                        if (!lineDone && signal.Count == frames)
                        {
                            line.Stop();
                            lineDone = true;
                        }
                        if (!referenceDone && reference.Count == frames)
                        {
                            loopback.Stop();
                            referenceDone = true;
                        }
                        if (line.Interruptions != 0)
                            throw new IOException("Line In was interrupted. Repeat the recording.");
                        if (lineDone && referenceDone) break;
                        int count = Math.Min(signal.Count, reference.Count);
                        long now = clock.ElapsedMilliseconds;
                        if (now > (seconds + 3) * 1000L || now - lastProgress > 3000)
                            throw new TimeoutException("Line In or the playback reference stopped responding.");
                        if (count != lastCount)
                        {
                            lastProgress = now;
                            lastCount = count;
                            if (count < frames) progress?.Report(count / (double)frames);
                        }
                        await Task.Delay(25, token).ConfigureAwait(false);
                    }
                    if (Volatile.Read(ref failure) is Exception finalError) throw finalError;
                }
                token.ThrowIfCancellationRequested();
                progress?.Report(1);
                var result = PlaybackReduction.Reduce(signal.Samples, reference.Samples, token);
                if (result.Applied) return result;
                Array.Clear(result.Samples);
                return result with { Samples = [] };
            }
            finally
            {
                // Both producers have joined before these buffers are cleared.
                Array.Clear(signal.Samples);
                Array.Clear(reference.Samples);
            }
        }, token).ConfigureAwait(false);
    }

    // Each buffer has a single producer. Publish the count after copying the audio.
    internal sealed class FrameBuffer(int frames)
    {
        private int count;
        internal float[] Samples { get; } = new float[frames];
        internal int Count => Volatile.Read(ref count);

        internal void Append(float[] block)
        {
            try
            {
                int offset = count;
                int n = Math.Min(Samples.Length - offset, block.Length);
                block.AsSpan(0, n).CopyTo(Samples.AsSpan(offset));
                Volatile.Write(ref count, offset + n);
            }
            finally { Array.Clear(block); }
        }
    }
}
