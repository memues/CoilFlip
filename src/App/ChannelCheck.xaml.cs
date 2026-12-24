using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace OrbitSoundCapture;

public partial class ChannelCheck : Window
{
    private const int Rate = Sound.Rate, Frames = 10 * Rate;
    private readonly Endpoint input;
    private readonly LineInput line = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly float[] left = new float[Frames], right = new float[Frames];
    private int leftCount, rightCount, step;
    private bool started, finished;
    private int? recommended;
    public int? SelectedChannel { get; private set; }

    public ChannelCheck(Endpoint input)
    {
        InitializeComponent();
        this.input = input;
        SourceText.Text = input.Label;
        timer.Tick += Tick;
        line.Failed += ex => Finish(ex.Message);
    }

    private void Clicked(object sender, RoutedEventArgs e)
    {
        if (started || finished) { Close(); return; }
        started = true;
        Start.Content = "Cancel test";
        Heading.Text = "1 / 4    Stay quiet";
        Prompt.Text = "Measuring background noise for 2 seconds. Keep the speakers still.";
        try
        {
            line.StartPair(input, samples => Copy(samples, left, ref leftCount),
                samples => Copy(samples, right, ref rightCount));
            timer.Start();
        }
        catch (Exception ex) { Finish(ex.Message); }
    }

    private static void Copy(float[] data, float[] target, ref int position)
    {
        int offset = position;
        int n = Math.Min(data.Length, Frames - offset);
        data.AsSpan(0, n).CopyTo(target.AsSpan(offset));
        Volatile.Write(ref position, offset + n);
    }

    private void Tick(object? sender, EventArgs e)
    {
        int count = Math.Min(Volatile.Read(ref leftCount), Volatile.Read(ref rightCount));
        Progress.Value = count;
        if (count >= Frames) { Finish(null); return; }
        int next = (count / Rate) switch { >= 7 => 3, >= 5 => 2, >= 2 => 1, _ => 0 };
        if (next == step) return;
        step = next;
        (Heading.Text, Prompt.Text) = step switch
        {
            1 => ("2 / 4    Left channel", "Say “ah” for 3 seconds toward the left earpiece or your single speaker."),
            2 => ("3 / 4    Stay quiet", "Stay quiet for 2 seconds. For headphones, move to the right earpiece. Keep a single speaker in place."),
            _ => ("4 / 4    Right channel", "Repeat the same “ah” for 3 seconds toward the right earpiece or the same single speaker. The test ends automatically.")
        };
    }

    private void Finish(string? error)
    {
        if (finished) return;
        finished = true;
        timer.Stop();
        try
        {
            line.Stop();
            if (line.Interruptions > 0) error ??= "The input was interrupted. Run the comparison again.";
            if (leftCount != Frames || rightCount != Frames) error ??= "The test ended early. Run the full 10-second comparison.";
            ShowComparison(left, right, error);
        }
        catch (Exception ex) { ShowComparison(left, right, ex.Message); }
        finally { Array.Clear(left); Array.Clear(right); }
    }

    internal void ShowComparison(float[] leftSamples, float[] rightSamples, string? error = null)
    {
        finished = true;
        recommended = null;
        UseChannel.IsEnabled = false;
        UseChannel.Visibility = GuidancePanel.Visibility = Visibility.Collapsed;
        Start.Content = "Close";
        Prompt.FontSize = 14;
        Prompt.LineHeight = 20;
        if (error != null || leftSamples.Length != Frames || rightSamples.Length != Frames)
        {
            Heading.Text = "Test stopped";
            Prompt.Text = error ?? "The comparison requires 10 seconds of audio on both channels.";
            return;
        }

        var choice = LineSignal.Recommend(leftSamples, rightSamples);
        // Show both inputs during both prompts so crossed wiring is visible.
        Prompt.Text = "First prompt · Left input · " + Report(leftSamples, 0) +
            "\nFirst prompt · Right input · " + Report(rightSamples, 0) +
            "\nSecond prompt · Left input · " + Report(leftSamples, 5 * Rate) +
            "\nSecond prompt · Right input · " + Report(rightSamples, 5 * Rate);
        Heading.Text = "Test complete";
        Progress.Value = Frames;
        Guidance.Text = choice.Guidance;
        GuidancePanel.Visibility = Visibility.Visible;
        if (choice.Channel is not (0 or 1)) return;

        recommended = choice.Channel;
        UseChannel.Content = recommended == 0 ? "Use Left" : "Use Right";
        UseChannel.Visibility = Visibility.Visible;
        UseChannel.IsEnabled = true;
    }

    private void AcceptChannel(object sender, RoutedEventArgs e)
    {
        if (!finished || !UseChannel.IsEnabled || recommended == null) return;
        SelectedChannel = recommended;
        DialogResult = true;
    }

    private static string Report(float[] data, int offset)
    {
        var part = data.AsSpan(offset, 5 * Rate).ToArray();
        try { return LineSignal.Report(part); }
        finally { Array.Clear(part); }
    }

    private void OnKey(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        finished = true;
        timer.Stop();
        line.Dispose();
        Array.Clear(left);
        Array.Clear(right);
    }
}
