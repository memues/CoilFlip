using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace OrbitSoundCapture;

public sealed record Endpoint(string Id, string Label, bool IsDefault)
{
    internal bool RequireGreen { get; init; }
    internal bool RequireRealtekLine { get; init; }
    internal bool ManualOnly { get; init; }
    internal bool PlugNotDetected { get; init; }
    // Direction can change without any change to the plug sensor or the selected jack.
    internal bool InInputMode { get; init; }
    internal AnalogInput? Analog { get; init; }
    internal bool TemporarySpeaker { get; init; }
    internal bool BuiltInSpeaker => TemporarySpeaker || Analog?.IsIntegrated == true;
    internal bool LocalOnly => OpenDirect != null || Analog != null;
    // A driver may retain its Windows endpoint ID when a user changes a jack's
    // role. Never let a saved Line In selection become a microphone selection.
    internal string SelectionId => Analog is { } a
        ? FormattableString.Invariant($"analog/{a.Role}/{a.Pin:N}/{a.Port.GeoLocation}/{a.Port.GenLocation}/{a.Port.PortConnection}/{a.Port.ConnectionType}/{a.Port.ColorRef}/{a.Port.PresenceDetection}/{a.Controller}/{Id}")
        : Id;
    // Desktop-only capability. IDs, endpoint names and CLI arguments cannot grant it.
    internal Func<IDirectLine>? OpenDirect { get; init; }
    internal Func<IDirectLine>? OpenBoosted { get; init; }
    public override string ToString() => Label;
}

/// <summary>
/// Control from the UI thread. Capture runs on a dedicated thread. Its callback owns each
/// block and must return promptly without synchronously dispatching to the UI.
/// </summary>
public sealed class WasapiEngine : IDisposable
{
    public const int Rate = 48_000;
    private Capture? capture;
    private MMDevice? output;
    private WasapiOut? player;
    private bool disposed;
    public event Action<Exception>? Failed;
    public bool Running => capture?.Worker.IsAlive == true;
    public bool Playing => PlaybackError == null && player?.PlaybackState == PlaybackState.Playing;
    public Exception? PlaybackError { get; private set; }

    public static IReadOnlyList<Endpoint> Devices()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var preferred = enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : null;
            string? defaultId = preferred?.ID;
            var result = new List<Endpoint>();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    string id = device.ID;
                    result.Add(new(id, device.FriendlyName, id == defaultId));
                }
            }
            return result.OrderByDescending(e => e.IsDefault).ThenBy(e => e.Label).ToArray();
        }
        catch (Exception ex) { throw AudioError(ex); }
    }

    // Resolve IDs strictly against currently active render endpoints. A stale or
    // unexpected identifier may never select another endpoint or trigger a fallback.
    private static MMDevice RenderDevice(string id)
    {
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (device.ID == id && device.DataFlow == DataFlow.Render && device.State == DeviceState.Active)
                return device;
            device.Dispose();
        }
        throw new InvalidOperationException("The selected audio output is unavailable. Refresh the device list.");
    }

    public static string Format(string id)
    {
        try
        {
            using var device = RenderDevice(id);
            using var client = device.AudioClient;
            var format = client.MixFormat;
            string khz = (format.SampleRate / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
            return $"{khz} kHz · {format.Channels} ch · {format.BitsPerSample}-bit";
        }
        catch (Exception ex) { throw AudioError(ex); }
    }

    public void Start(string id, Action<float[]> onMono)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Select an audio output.", nameof(id));
        ArgumentNullException.ThrowIfNull(onMono);
        Stop();
        var context = SynchronizationContext.Current;
        var session = new Capture();
        session.Worker = new Thread(() =>
        {
            try { session.Run(id, onMono); }
            catch (Exception ex)
            {
                void Report(object? _)
                {
                    if (ReferenceEquals(capture, session)) Failed?.Invoke(AudioError(ex));
                }
                if (context != null) context.Post(Report, null);
                else ThreadPool.QueueUserWorkItem(Report);
            }
        }) { IsBackground = true, Name = "WASAPI" };
        capture = session;
        session.Worker.Start();
    }

    private sealed class Capture
    {
        public Thread Worker = null!;
        public volatile bool StopRequested;

        public void Run(string id, Action<float[]> onMono)
        {
            if (StopRequested) return;
            using var device = RenderDevice(id);
            using var client = device.AudioClient;
            var format = client.MixFormat;
            var converter = new MonoStream(format, onMono);
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, TimeSpan.FromMilliseconds(100).Ticks,
                0, format, Guid.Empty);
            var packets = client.AudioCaptureClient;
            var bytes = new byte[checked(client.BufferSize * format.BlockAlign)];
            if (StopRequested) return;

            // WASAPI timestamps are QPC converted to 100 ns ticks. Preserve gaps when
            // a render endpoint stops supplying packets during silent intervals.
            long origin = ClockTicks();
            client.Start();
            try
            {
                while (!StopRequested)
                {
                    while (!StopRequested && packets.GetNextPacketSize() > 0)
                    {
                        var ptr = packets.GetBuffer(out int frames, out var status, out _, out long stamp);
                        if (frames == 0) break;
                        bool silent = (status & AudioClientBufferFlags.Silent) != 0;
                        int size = checked(frames * format.BlockAlign);
                        try
                        {
                            if (!silent) Marshal.Copy(ptr, bytes, 0, size);
                        }
                        finally { packets.ReleaseBuffer(frames); }

                        if ((status & AudioClientBufferFlags.TimestampError) == 0 &&
                            stamp > origin && stamp <= ClockTicks())
                            converter.PadTo(stamp - origin, 20);
                        if (silent) converter.Silence(frames);
                        else converter.Push(bytes.AsSpan(0, size));
                    }
                    converter.PadTo(ClockTicks() - origin - TimeSpan.TicksPerMillisecond * 60, 20);
                    if (!StopRequested) Thread.Sleep(6);
                }
            }
            finally { client.Stop(); }
            converter.PadTo(ClockTicks() - origin, 10);
            converter.Finish();
        }

        private static long ClockTicks() =>
            (long)(Stopwatch.GetTimestamp() * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
    }

    public void Play(float[] mono, string? outputId, float volume)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (mono.Length == 0) throw new ArgumentException("There is no audio to play.", nameof(mono));
        if (!float.IsFinite(volume) || volume is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(volume));
        Stop();
        PlaybackError = null;
        try
        {
            if (string.IsNullOrEmpty(outputId))
            {
                using var enumerator = new MMDeviceEnumerator();
                output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            else output = RenderDevice(outputId);
            if (output.DataFlow != DataFlow.Render || output.State != DeviceState.Active)
                throw new InvalidOperationException("The selected audio output is unavailable. Refresh the device list.");
            player = new WasapiOut(output, AudioClientShareMode.Shared, true, 40);
            player.PlaybackStopped += PlaybackStopped;
            player.Init(new Samples(mono, volume).ToWaveProvider());
            player.Play();
        }
        catch (Exception ex)
        {
            Stop();
            throw AudioError(ex);
        }
    }

    private void PlaybackStopped(object? sender, StoppedEventArgs args)
    {
        if (ReferenceEquals(sender, player) && args.Exception != null) PlaybackError = AudioError(args.Exception);
    }

    private sealed class Samples(float[] mono, float volume) : ISampleProvider
    {
        private int position;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1);
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, mono.Length - position);
            for (int i = 0; i < n; i++) buffer[offset + i] = Limit(mono[position++] * volume);
            return n;
        }
    }

    public void Stop()
    {
        var session = Interlocked.Exchange(ref capture, null);
        if (session != null)
        {
            session.StopRequested = true;
            if (session.Worker != Thread.CurrentThread && session.Worker.IsAlive) session.Worker.Join();
        }
        var old = player;
        player = null;
        try
        {
            if (old != null)
            {
                old.PlaybackStopped -= PlaybackStopped;
                old.Dispose();
            }
        }
        finally
        {
            output?.Dispose();
            output = null;
        }
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
    }

    private static Exception AudioError(Exception ex)
    {
        if (ex is InvalidDataException or InvalidOperationException) return ex;
        string message = (uint)ex.HResult switch
        {
            0x80070005 => "Access to this audio device was denied.",
            0x88890004 or 0x80070490 => "The audio device was disconnected or changed. Refresh the device list.",
            0x8889000A => "Another application is using this audio device in exclusive mode.",
            0x88890010 => "The Windows Audio service is not running.",
            _ => $"The audio stream could not start or was interrupted. Check the device (0x{ex.HResult:X8})."
        };
        return new IOException(message, ex);
    }

    private static float Limit(float value) => float.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;

    // The endpoint uses its native shared-mode mix format. Keep a single resampler for
    // the stream so packet boundaries never reset filter history or fractional phase.
    internal sealed class MonoStream
    {
        private readonly WaveFormat format;
        private readonly Action<float[]> send;
        private readonly WdlResampler? resampler;
        private long received, emitted;

        public MonoStream(WaveFormat source, Action<float[]> send)
        {
            format = source.AsStandardWaveFormat();
            this.send = send;
            bool supported = format.Encoding switch
            {
                WaveFormatEncoding.IeeeFloat => format.BitsPerSample is 32 or 64,
                WaveFormatEncoding.Pcm => format.BitsPerSample is 8 or 16 or 24 or 32,
                _ => false
            };
            if (!supported || format.Channels is < 1 or > 64 || format.SampleRate is < 8_000 or > 384_000 ||
                format.BlockAlign != format.Channels * format.BitsPerSample / 8)
                throw new InvalidDataException("Unsupported audio sample format.");
            if (format.SampleRate == Rate) return;
            resampler = new WdlResampler();
            resampler.SetMode(false, 0, true, 64, 32);
            resampler.SetFeedMode(true);
            resampler.SetRates(format.SampleRate, Rate);
        }

        public void Push(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length % format.BlockAlign != 0) throw new InvalidDataException("Incomplete audio packet.");
            var mono = new float[bytes.Length / format.BlockAlign];
            int width = format.BitsPerSample / 8;
            bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat;
            for (int i = 0; i < mono.Length; i++)
            {
                double sum = 0;
                for (int ch = 0; ch < format.Channels; ch++)
                {
                    float value = width switch
                    {
                        1 => (bytes[0] - 128) / 128f,
                        2 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
                        3 => (bytes[0] | bytes[1] << 8 | (sbyte)bytes[2] << 16) / 8388608f,
                        4 when floating => BinaryPrimitives.ReadSingleLittleEndian(bytes),
                        4 => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
                        _ => (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes)
                    };
                    if (float.IsFinite(value)) sum += value;
                    bytes = bytes[width..];
                }
                mono[i] = Limit((float)(sum / format.Channels));
            }
            Convert(mono);
        }

        public void PadTo(long ticks, int toleranceMs)
        {
            long gap = (long)Math.Round(ticks * (format.SampleRate / (double)TimeSpan.TicksPerSecond)) - received;
            if (gap < toleranceMs * format.SampleRate / 1000) return;
            if (gap > 2 * format.SampleRate) throw new InvalidDataException("The audio stream was interrupted for too long.");
            Silence((int)gap);
        }

        public void Silence(int frames)
        {
            while (frames > 0)
            {
                int n = Math.Min(frames, format.SampleRate / 20);
                Convert(new float[n]);
                frames -= n;
            }
        }

        public void Finish()
        {
            if (resampler != null) Convert([], flush: true);
        }

        private void Convert(float[] mono, bool flush = false)
        {
            received += mono.Length;
            if (resampler != null)
            {
                int remaining = checked((int)(Math.Round(received * (double)Rate / format.SampleRate) - emitted));
                // Feed the filter tail explicitly. Its output is capped at the rounded
                // duration of actual input, including half-sample boundary cases.
                int frames = flush ? 64 : mono.Length;
                resampler.ResamplePrepare(frames, 1, out var input, out int offset);
                if (flush) Array.Clear(input, offset, frames);
                else mono.CopyTo(input, offset);
                var output = new float[remaining];
                int n = resampler.ResampleOut(output, 0, frames, remaining, 1);
                Array.Resize(ref output, n);
                for (int i = 0; i < n; i++) output[i] = Limit(output[i]);
                mono = output;
            }
            emitted += mono.Length;
            if (mono.Length != 0) send(mono);
        }
    }
}
