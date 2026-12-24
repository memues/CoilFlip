using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OrbitSoundCapture;

/// <summary>One user-selected USB serial port and one bounded OVB1 accelerometer capture.</summary>
public sealed class VibrationReader : IDisposable
{
    private enum Phase { New, Connecting, Ready, Running, Closed }
    private readonly object gate = new();
    private readonly SerialPort serial;
    private VibrationProtocol? decoder;
    private Phase phase;
    private volatile bool stopping;

    /// <summary>Await after Stop for cleanup, or after Start for validated recording completion.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Copy the original 4 kHz ADC samples. Available after Stop and Completion, even after disposal.</summary>
    public ushort[] Snapshot()
    {
        lock (gate) return decoder?.Snapshot() ?? [];
    }

    // Enumeration never opens a device or sends a probe.
    public static string[] Ports() => SerialPort.GetPortNames()
        .Where(IsPortName).Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool IsPortName(string? name) =>
        name is { Length: >= 4 and <= 8 } && name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
        name[3] != '0' && name.AsSpan(3).IndexOfAnyExceptInRange('0', '9') == -1;

    public VibrationReader(string port)
    {
        if (!IsPortName(port)) throw new ArgumentException("Select a valid COM port.", nameof(port));
        serial = new SerialPort(port, 115200, Parity.None, 8, StopBits.One)
        {
            DtrEnable = true,
            ReadBufferSize = 32_768,
            ReadTimeout = 50,
            WriteTimeout = 100,
            Encoding = Encoding.ASCII
        };
    }

    /// <summary>Blocking handshake. Call on a worker and request cancellation with Stop.</summary>
    public void Connect()
    {
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            CheckStop();
            if (phase != Phase.New) throw new InvalidOperationException("The sensor connection has already started.");
            // A stop during handshake must await release of the COM handle before retrying.
            Completion = opening.Task;
            phase = Phase.Connecting;
        }
        try
        {
            serial.Open();
            CheckStop();
            serial.DiscardInBuffer();
            serial.Write("INFO\n");
            var expected = Encoding.ASCII.GetBytes(VibrationProtocol.Info);
            var response = new byte[expected.Length];
            ReadExactly(response, 0, response.Length, Stopwatch.StartNew(), 2000);
            if (!response.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("No OVB1-compatible vibration board was found on this port.");
            lock (gate)
            {
                CheckStop();
                phase = Phase.Ready;
            }
            opening.SetResult();
        }
        catch (Exception ex)
        {
            try { ClosePort(); }
            finally { opening.SetCanceled(); }
            if (stopping) throw new OperationCanceledException("Sensor connection canceled.", ex);
            if (ex is UnauthorizedAccessException)
                throw new IOException("The COM port is busy or access was denied.", ex);
            throw;
        }
    }

    /// <summary>Deliver owned 20 ms mono blocks on the reader thread. Keep the callback short
    /// and never synchronously dispatch to the UI. Completion also checks the final status.</summary>
    public void Start(int milliseconds, Action<float[]> onMono)
    {
        ArgumentNullException.ThrowIfNull(onMono);
        var capture = new VibrationProtocol(milliseconds);
        lock (gate)
        {
            CheckStop();
            if (phase != Phase.Ready) throw new InvalidOperationException("Connect to the vibration board first.");
            try
            {
                serial.Write("START " + milliseconds.ToString(CultureInfo.InvariantCulture) + "\n");
                decoder = capture;
                phase = Phase.Running;
                var timer = Stopwatch.StartNew();
                var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Completion = result.Task;
                _ = Task.Run(() =>
                {
                    try
                    {
                        Receive(capture, onMono, timer, milliseconds + 2000);
                        result.SetResult();
                    }
                    catch (OperationCanceledException) { result.SetCanceled(); }
                    catch (Exception ex)
                    {
                        result.SetException(ex);
                        _ = result.Task.Exception; // The window might have closed before awaiting it.
                    }
                });
            }
            catch
            {
                ClosePort();
                throw;
            }
        }
    }

    private void Receive(VibrationProtocol capture, Action<float[]> onMono, Stopwatch timer, int timeout)
    {
        try
        {
            var frame = new byte[VibrationProtocol.MaxFrameSize];
            while (!capture.Finished)
            {
                long deadline = Math.Min(timer.ElapsedMilliseconds + 2000, timeout);
                ReadExactly(frame, 0, VibrationProtocol.HeaderSize, timer, deadline);
                int length = VibrationProtocol.FrameLength(frame);
                ReadExactly(frame, VibrationProtocol.HeaderSize, length, timer, deadline);
                lock (gate)
                {
                    CheckStop();
                    var block = capture.Accept(frame.AsSpan(0, length));
                    if (block.Length != 0) onMono(block);
                }
            }
        }
        finally
        {
            try
            {
                if (!capture.Finished) serial.Write("STOP\n");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException) { }
            finally { ClosePort(); }
        }
    }

    private void ReadExactly(byte[] buffer, int offset, int end, Stopwatch timer, long deadline)
    {
        while (offset < end)
        {
            CheckStop();
            if (timer.ElapsedMilliseconds >= deadline)
                throw new TimeoutException("The vibration board did not respond. Check the COM port and OVB1 firmware.");
            try
            {
                int n = serial.Read(buffer, offset, end - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            catch (TimeoutException) { /* 50 ms polling interval keeps cancellation responsive. */ }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                CheckStop();
                throw new IOException("The vibration board was disconnected.", ex);
            }
        }
    }

    private void CheckStop()
    {
        if (stopping) throw new OperationCanceledException("Vibration measurement canceled.");
    }

    private void ClosePort()
    {
        lock (gate) phase = Phase.Closed;
        try { serial.Dispose(); }
        catch (IOException) { /* The USB device may have been removed. */ }
    }

    public void Stop()
    {
        lock (gate)
        {
            stopping = true;
            // A connecting or running worker owns the port until its cleanup block.
            if (phase is Phase.New or Phase.Ready) ClosePort();
        }
    }

    public void Dispose() => Stop();
}
