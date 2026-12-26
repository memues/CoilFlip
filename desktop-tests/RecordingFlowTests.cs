using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OrbitSoundCapture;

// Exercise the regular desktop recording worker, buttons and WAV exporter.
// No physical capture, playback, file picker or user audio.
internal static class RecordingFlowTests
{
    private sealed class Stereo(bool flat) : IDirectLine
    {
        public int BufferSize => 12000 * 4;
        private int frame;
        public void Open() { }
        public void Dispose() { }
        public int Read(byte[] data)
        {
            if (frame >= 5 * Sound.Rate) return 0;
            for (int i = 0; i < BufferSize; i += 4, frame++)
            {
                // A much louder but stationary left tone would dominate an Auto mix.
                var left = flat ? 7 : 900 * Math.Sin(Math.Tau * 730 * frame / Sound.Rate);
                var right = flat ? 7 : frame < 2 * Sound.Rate ? 0 : 8 * Math.Sin(Math.Tau * 440 * frame / Sound.Rate);
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i), (short)left);
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i + 2), (short)right);
            }
            return BufferSize;
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Recording flow · " + message);
        Console.WriteLine("PASS  " + message);
    }

    private static void WaitFor(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || clock.Elapsed.TotalSeconds > 8) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        if (!ready()) throw new TimeoutException("Synthetic recording timed out.");
    }

    public static void Run()
    {
        bool flat = false, fail = false;
        var input = new Endpoint("synthetic", "Synthetic stereo", false)
        {
            OpenDirect = () => fail ? throw new InvalidOperationException("Synthetic input busy") : new Stereo(flat)
        };
        var prompt = new CapturePrompt(input with
            { PlugNotDetected = true, ManualOnly = true, OpenBoosted = input.OpenDirect }, true);
        Require(prompt.Dismiss.IsCancel && prompt.Dismiss.IsDefault && !prompt.Start.IsDefault &&
            prompt.Boost.Visibility == Visibility.Visible && prompt.Boost.IsChecked == false &&
            prompt.SourceLabel.Text == input.Label && prompt.Duration.Text.Contains("5-second"),
            "silent test prompt defaults to cancel and identifies the input");
        prompt.Close();
        var window = new MainWindow(() => JackInspector.Report([]), () => [], LineInput.Describe, () => [input]);
        new WindowInteropHelper(window).EnsureHandle();
        void Invoke(string name, params object[] args) =>
            typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string path = Path.Combine(Path.GetTempPath(), $"coilflip-synthetic-{Guid.NewGuid():N}.wav");
        try
        {
            Click(window.Pause);
            WaitFor(() => window.Save.IsEnabled);
            Require(window.LineChannel.SelectedItem is "Right" && window.Message.Text.Contains("Passed") &&
                window.Message.Text.Contains("flat"), "5 s Auto test selects the responsive side over louder stationary noise");
            Invoke("ProcessSelection", path);
            WaitFor(() => window.Save.IsEnabled);
            var wav = File.ReadAllBytes(path);
            Require(wav.Length == 44 + 5 * Sound.Rate * 2 &&
                wav.AsSpan(44, 2 * Sound.Rate * 2).IndexOfAnyExcept((byte)0) < 0 &&
                wav.AsSpan(44 + 2 * Sound.Rate * 2).IndexOfAnyExcept((byte)0) >= 0,
                "5 s mono WAV preserves quiet lead-in and audible right-side response");
            Invoke("Forget");
            flat = true;
            window.LineChannel.SelectedIndex = 0;
            Click(window.Pause);
            WaitFor(() => window.Save.IsEnabled);
            Require(window.Status.Text == "No clear response" && window.LineChannel.SelectedIndex == 0,
                "constant input cannot pass or select a fixed channel");
            Invoke("Forget");
            Click(window.Record);
            WaitFor(() => window.ClockText.Text != Sound.Clock(0));
            Click(window.Stop);
            Require(window.Status.Text == "No signal", "constant input cannot masquerade as an audible recording");
            Invoke("Forget");
            fail = true;
            Click(window.Record);
            WaitFor(() => window.Status.Text == "No recording");
            window.RefreshConnectedInputs();
            Require(window.Message.Text == "Synthetic input busy" && window.Status.Text == "No recording" &&
                !window.Save.IsEnabled, "automatic device refresh preserves the recording failure");
        }
        finally
        {
            if (window.Stop.IsEnabled) Click(window.Stop);
            Invoke("Forget");
            window.Close();
            File.Delete(path);
        }
    }
}
