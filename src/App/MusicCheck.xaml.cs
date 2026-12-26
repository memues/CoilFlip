using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace OrbitSoundCapture;

public partial class MusicCheck : Window
{
    private const int Rate = Sound.Rate;
    private readonly Endpoint input, output;
    private readonly int channel;
    private readonly float volume;
    private readonly float[] take = new float[11 * Rate];
    private readonly LineInput line = new();
    private readonly WasapiEngine player = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private readonly Stopwatch time = new();
    private int count;
    private float[]? heard;
    private enum Phase { Ready, Quiet, Melody, Gap, Replay, Done, Failed, Closed }
    private Phase phase;
    public string Summary { get; private set; } = "";
    public bool Completed { get; private set; }
    public event Action<string>? StageChanged;

    public MusicCheck(Endpoint input, Endpoint output, int channel, float volume, bool mono = false)
    {
        InitializeComponent();
        this.input = input;
        this.output = output;
        this.channel = channel;
        this.volume = Math.Clamp(volume, .01f, .5f);
        Route.Text = "MUSIC TEST     /     INPUT     /     " +
            (mono ? "MONO" : LineInput.ChannelName(channel).ToUpperInvariant());
        SourceText.Text = "Input  ·  " + input.Label;
        OutputText.Text = "Output  ·  " + output.Label;
        line.Failed += Fail;
        timer.Tick += Tick;
    }

    private void View(Phase next, string title, string text)
    {
        phase = next;
        Heading.Text = title;
        Prompt.Text = text;
        Progress.Value = 0;
        StageChanged?.Invoke(title + " · " + text);
        time.Restart();
    }

    private void Clicked(object sender, RoutedEventArgs e)
    {
        if (phase is not (Phase.Ready or Phase.Done)) return;
        Start.IsEnabled = false;
        Dismiss.Content = "Stop and close";
        try
        {
            if (phase == Phase.Done) Replay();
            else
            {
                View(Phase.Quiet, "1 / 3    Recording input", "Measuring background noise. Keep the speaker still.");
                line.Start(input, block =>
                {
                    int at = count;
                    int n = Math.Min(block.Length, take.Length - at);
                    block.AsSpan(0, n).CopyTo(take.AsSpan(at));
                    Volatile.Write(ref count, at + n);
                }, channel);
            }
            timer.Start();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Tick(object? sender, EventArgs e)
    {
        int n = Volatile.Read(ref count);
        double seconds = time.Elapsed.TotalSeconds;
        try
        {
            if (player.PlaybackError != null) throw player.PlaybackError;
            switch (phase)
            {
                case Phase.Quiet:
                    Progress.Value = Math.Min(1, (double)n / Rate);
                    if (seconds > 4) throw new IOException("The selected input did not start in time.");
                    if (n < Rate) return;
                    View(Phase.Melody, "2 / 3    Playing the melody", "Recording through the selected input. A short pause follows the melody.");
                    player.Play(Sound.Example(), output.Id, volume);
                    break;
                case Phase.Melody:
                    Progress.Value = Math.Clamp((n - Rate) / (10d * Rate), 0, 1);
                    if (seconds > 13) throw new IOException("The input recording did not finish in time.");
                    if (n < take.Length) return;
                    line.Stop();
                    player.Stop();
                    var match = MelodyCheck.Analyze(take);
                    Summary = line.Interruptions > 0 ? $"Audio interruptions · {line.Interruptions}. Match inconclusive." :
                        match.Matches == 0 ? "No clear note matches." :
                        string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $"Matched {match.Matches} of 16 notes. Level change {match.RiseDb:+0.0;-0.0;0} dB.") +
                        (match.Matches < 12 ? " Weak match." : "");
                    // Reference audio is never mixed into the captured buffer. Use only the real
                    // input, filtered below 30 Hz with peak-limited gain, for the second playback.
                    heard = LineSignal.Boost(take, 60);
                    Array.Clear(take);
                    View(Phase.Gap, "Recording stopped", "Next, you’ll hear only the input recording. " + Summary);
                    break;
                case Phase.Gap:
                    if (seconds >= 1.1) Replay();
                    break;
                case Phase.Replay:
                    Progress.Value = Math.Min(1, seconds / 11);
                    if (seconds > 15) throw new IOException("The playback device did not respond.");
                    if (player.Playing) return;
                    if (seconds < 10) throw new IOException("Playback ended early.");
                    player.Stop();
                    timer.Stop();
                    Completed = true;
                    View(Phase.Done, "Playback complete", Summary + " You can replay the recording until you close this window.");
                    Progress.Value = 1;
                    Start.Content = "Replay recording";
                    Start.IsEnabled = true;
                    Dismiss.Content = "Close";
                    break;
            }
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Replay()
    {
        View(Phase.Replay, "3 / 3    Playing the input recording", "The input is closed. You’re hearing only the recording. " + Summary);
        player.Play(heard!, output.Id, volume * .72f);
    }

    private void Fail(Exception error)
    {
        if (phase == Phase.Closed) return;
        timer.Stop();
        line.Stop();
        player.Stop();
        ClearBuffers();
        Summary = error.Message;
        View(Phase.Failed, "Test stopped", Summary);
        Dismiss.Content = "Close";
    }

    private void ClearBuffers()
    {
        Array.Clear(take);
        if (heard != null) Array.Clear(heard);
    }
    private void Exit(object sender, RoutedEventArgs e) => Close();
    private void OnKey(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        phase = Phase.Closed;
        timer.Stop();
        line.Dispose();
        player.Dispose();
        ClearBuffers();
    }
}
