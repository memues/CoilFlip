using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace OrbitSoundCapture;

/// <summary>User-initiated, audio-only publisher. Construction validates without touching the network.</summary>
public sealed class AudioCast : IDisposable
{
    private readonly string destination, scheme;
    private readonly float gain;
    private readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(300)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
    });
    private Process? process;
    private Task? feeder;
    private volatile bool stopping, sending;
    private string? failure;
    private int pending;
    private long progress;
    public string Target { get; }
    public bool Sending => sending && Failure == null && !stopping;
    public string? Failure
    {
        get
        {
            var last = Interlocked.Read(ref progress);
            if (!stopping && last != 0 && Environment.TickCount64 - last > 18_000)
                Fail("Could not connect to the destination or the stream stalled.");
            return Volatile.Read(ref failure);
        }
    }

    public AudioCast(string url, string? secret = null, int gainDb = 0)
    {
        if (gainDb is < 0 or > 60) throw new ArgumentOutOfRangeException(nameof(gainDb));
        gain = MathF.Pow(10, gainDb / 20f);
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048 || url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            url.IndexOfAny(['\\', '#', '"', '<', '>']) >= 0 ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("srt" or "rtmp" or "rtmps") ||
            uri.UserInfo.Length != 0 || string.IsNullOrEmpty(uri.Host) || uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic ||
            uri.Port == 0 || uri.Host.Contains('%'))
            throw new ArgumentException("Enter a valid SRT, RTMPS or RTMP URL. Leave out any username or password.");
        scheme = uri.Scheme;
        var host = uri.IdnHost;
        if (uri.HostNameType == UriHostNameType.IPv6) host = $"[{host}]";
        int port = uri.Port > 0 ? uri.Port : scheme == "rtmps" ? 443 : 1935;
        Target = $"{scheme}://{host}:{port}";
        if (scheme == "srt")
        {
            if (uri.Port <= 0 || uri.AbsolutePath is not ("" or "/") || uri.Query.Length != 0)
                throw new ArgumentException("Use srt://host:port for SRT. Enter the passphrase separately.");
            destination = Target + "?mode=caller&transtype=live&latency=200000&connect_timeout=5000&pkt_size=1316";
            if (!string.IsNullOrEmpty(secret))
            {
                if (!Regex.IsMatch(secret, @"\A[A-Za-z0-9_.~-]{10,64}\z"))
                    throw new ArgumentException("Use 10 to 64 characters for the SRT passphrase. Allowed characters are ASCII letters, digits and -_.~");
                destination += "&pbkeylen=32&enforced_encryption=1&passphrase=" + secret;
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(secret) || uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
                throw new ArgumentException("Enter the full RTMP or RTMPS URL, including the stream key. Leave the SRT passphrase blank.");
            destination = Target + uri.PathAndQuery;
        }
    }

    private static string Encoder()
    {
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string folder = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            string file = Path.Combine(folder, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException("FFmpeg was not found. Check that it is installed and on PATH.");
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(stopping, this);
        if (process != null) throw new InvalidOperationException("The stream has already started.");
        var info = new ProcessStartInfo(Encoder())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment.Remove("FFREPORT");
        void Add(params string[] args) { foreach (string arg in args) info.ArgumentList.Add(arg); }
        Add("-nostdin", "-nostats", "-hide_banner", "-loglevel", "error", "-stats_period", "0.5",
            "-progress", "pipe:1", "-probesize", "32", "-analyzeduration", "0", "-f", "f32le", "-ar", "48000",
            "-ac", "1", "-i", "pipe:0", "-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", "128k",
            "-flush_packets", "1", "-rw_timeout", "6000000");
        if (scheme == "srt") Add("-f", "mpegts");
        else
        {
            if (scheme == "rtmps") Add("-tls_verify", "1");
            Add("-flvflags", "no_duration_filesize", "-f", "flv");
        }
        Add(destination);
        var child = new Process { StartInfo = info, EnableRaisingEvents = true };
        child.Exited += (_, _) => Fail("FFmpeg stopped. Check the destination, network connection and server permissions.");
        child.OutputDataReceived += (_, data) =>
        {
            if (data.Data?.StartsWith("out_time_us=", StringComparison.Ordinal) == true &&
                long.TryParse(data.Data.AsSpan(12), out var position) && position > 0)
            {
                Interlocked.Exchange(ref progress, Environment.TickCount64);
                sending = true;
            }
        };
        // FFmpeg can repeat the full publishing URL on error. Never forward it.
        child.ErrorDataReceived += (_, _) => { };
        try
        {
            if (!child.Start()) throw new IOException();
            process = child;
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            Interlocked.Exchange(ref progress, Environment.TickCount64);
            feeder = Task.Run(() => FeedAsync(child));
        }
        catch
        {
            Dispose();
            child.Dispose();
            throw new IOException("Could not start FFmpeg.");
        }
    }

    private void Fail(string reason)
    {
        if (!stopping) Interlocked.CompareExchange(ref failure, reason, null);
    }

    public void Append(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ObjectDisposedException.ThrowIf(stopping, this);
        if (process == null) throw new InvalidOperationException("Start the stream first.");
        if (Failure is string error) throw new IOException(error);
        if (samples.Length == 0) return;
        if (Interlocked.Add(ref pending, samples.Length) > 3 * Sound.Rate)
        {
            Fail("The streaming queue is full. Check your network connection.");
            throw new IOException(Failure);
        }
        var data = new byte[checked(samples.Length * 4)];
        for (int i = 0; i < samples.Length; i++)
        {
            float v = float.IsFinite(samples[i]) ? Math.Clamp(samples[i] * gain, -1, 1) : 0;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4 * i), v);
        }
        if (!queue.Writer.TryWrite(data))
        {
            Array.Clear(data);
            Fail("The stream stalled or the network is too slow.");
            throw new IOException(Failure);
        }
    }

    private async Task FeedAsync(Process child)
    {
        try
        {
            await using var pipe = child.StandardInput.BaseStream;
            await foreach (var data in queue.Reader.ReadAllAsync())
            {
                try { await pipe.WriteAsync(data); }
                finally
                {
                    Interlocked.Add(ref pending, -data.Length / 4);
                    Array.Clear(data);
                }
            }
        }
        catch { Fail("Audio transmission stopped. Check the destination and FFmpeg protocol support."); }
    }

    public void Dispose()
    {
        if (stopping) return;
        stopping = true;
        queue.Writer.TryComplete();
        var child = process;
        if (child == null) return;
        try
        {
            if (!child.WaitForExit(1800))
            {
                try { child.Kill(); } catch (InvalidOperationException) { }
                child.WaitForExit(1200);
            }
            feeder?.Wait(1000);
        }
        finally
        {
            child.Dispose();
            while (queue.Reader.TryRead(out var item)) Array.Clear(item);
        }
    }
}
