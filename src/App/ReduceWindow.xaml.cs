using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace OrbitSoundCapture;

public partial class ReduceWindow : Window
{
    private static readonly int[] Durations = [2, 5, 10, 15, 30, 60];
    private readonly Endpoint input, output;
    private readonly int channel;
    private readonly float volume;
    private CancellationTokenSource? operation;
    private float[]? reduced;
    private bool saving, closing;

    public ReduceWindow(Endpoint input, Endpoint output, int channel, float volume, bool mono = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(output.Id);
        InitializeComponent();
        this.input = input;
        this.output = output;
        this.channel = channel;
        this.volume = Math.Clamp(volume, .01f, .25f);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Route.Text = "LINE IN     /     " + (mono ? "MONO" : LineInput.ChannelName(channel).ToUpperInvariant());
        SourceText.ToolTip = SourceText.Text = input.Label;
        OutputText.ToolTip = OutputText.Text = output.Label;
        foreach (int seconds in Durations) Duration.Items.Add($"{seconds} seconds");
        Duration.SelectedIndex = Array.IndexOf(Durations, 10);
        GainHint.Text = $"Gain affects playback and WAV export. Preview volume is {this.volume:P0}.";
    }

    private void GainChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        GainText.Text = e.NewValue == 0 ? "0 dB" : $"+{e.NewValue:0} dB";

    private void ShowStatus(string text, Brush color)
    {
        Status.Text = text;
        Led.Fill = color;
    }

    private void Controls()
    {
        bool busy = operation != null;
        bool ready = reduced != null;
        Duration.IsEnabled = !busy && !ready;
        Gain.IsEnabled = !busy;
        Start.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        Play.Visibility = Save.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Start.Content = busy ? "Cancel" : "Start recording";
        Start.IsEnabled = !ready && operation?.IsCancellationRequested != true;
        Play.Content = busy && !saving ? "Stop" : "Play";
        Play.IsEnabled = ready && !saving && operation?.IsCancellationRequested != true;
        Save.IsEnabled = ready && !busy;
        Dismiss.IsEnabled = !saving;
    }

    private void Cancel()
    {
        if (operation == null || saving) return;
        operation.Cancel();
        Progress.IsIndeterminate = false;
        ShowStatus("Stopping", Brushes.PeachPuff);
        Controls();
    }

    private void Finish()
    {
        operation?.Dispose();
        operation = null;
        saving = false;
        Progress.IsIndeterminate = false;
        Title = "Reduce playback  ·  CoilFlip";
        Controls();
        if (closing) Close();
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (closing || reduced != null || Duration.SelectedIndex < 0) return;
        if (operation != null) { Cancel(); return; }
        int seconds = Durations[Duration.SelectedIndex];
        var session = operation = new CancellationTokenSource();
        var progress = new Progress<double>(fraction =>
        {
            if (operation != session || session.IsCancellationRequested) return;
            Progress.Value = Math.Clamp(fraction, 0, 1);
            if (fraction >= 1)
            {
                Progress.IsIndeterminate = true;
                Title = "Processing  ·  CoilFlip";
                ShowStatus("Processing", Brushes.PaleTurquoise);
                Notice.Text = "Comparing Line In with the playback reference locally.";
            }
        });
        Controls();
        Progress.Value = 0;
        Title = "● Recording  ·  CoilFlip";
        ShowStatus("Recording", Brushes.LightCoral);
        Notice.Text = $"Recording Line In and the playback reference for {seconds} seconds. Press Esc to cancel.";
        try
        {
            var result = await DuplexCapture.RunAsync(input, output, channel, seconds, progress, session.Token);
            if (session.IsCancellationRequested)
            {
                Array.Clear(result.Samples);
                throw new OperationCanceledException(session.Token);
            }
            ShowReduction(result.Samples, result.Applied, result.Summary);
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Canceled", Brushes.PeachPuff);
            Progress.Value = 0;
            Notice.Text = "Test canceled. No result was kept.";
        }
        catch (Exception ex)
        {
            ShowStatus("Test stopped", Brushes.PeachPuff);
            Progress.Value = 0;
            Notice.Text = ex.Message;
        }
        finally { Finish(); }
    }

    // Take ownership of the samples. Never offer the unchanged source as a reduced result.
    internal void ShowReduction(float[] samples, bool applied, string summary)
    {
        if (reduced != null && reduced != samples) Array.Clear(reduced);
        reduced = applied && samples.Length > 0 ? samples : null;
        if (reduced == null) Array.Clear(samples);
        ShowStatus(reduced == null ? "No reduction" : "Reduced",
            reduced == null ? Brushes.PeachPuff : Brushes.Aquamarine);
        Notice.Text = summary;
        Progress.Value = 1;
        Controls();
    }

    private async void PlayClick(object sender, RoutedEventArgs e)
    {
        if (operation != null) { Cancel(); return; }
        await UseResult(null);
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (closing || operation != null || reduced == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save reduced recording",
            Filter = "WAV · 48 kHz mono 16-bit PCM|*.wav",
            FileName = $"coilflip-reduced-{DateTime.Now:yyyyMMdd-HHmmss}.wav",
            DefaultExt = ".wav",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) == true) await UseResult(dialog.FileName);
    }

    private async Task UseResult(string? destination)
    {
        if (closing || operation != null || reduced == null) return;
        float[] source = reduced, data = source;
        var token = (operation = new CancellationTokenSource()).Token;
        int gain = (int)Gain.Value;
        saving = destination != null;
        Controls();
        ShowStatus(saving ? "Saving" : "Playing", Brushes.PaleTurquoise);
        try
        {
            if (gain > 0) data = await Task.Run(() => LineSignal.Boost(source, gain), token);
            token.ThrowIfCancellationRequested();
            if (destination != null)
            {
                await Task.Run(() => Take.SaveWav(destination, data));
                ShowStatus("WAV saved", Brushes.Aquamarine);
                return;
            }

            using var player = new WasapiEngine();
            player.Play(data, output.Id, volume);
            var watch = Stopwatch.StartNew();
            double seconds = (double)data.Length / Sound.Rate;
            while (player.Playing)
            {
                await Task.Delay(40, token);
                Progress.Value = Math.Min(1, watch.Elapsed.TotalSeconds / seconds);
                if (watch.Elapsed.TotalSeconds > seconds + 3)
                    throw new IOException("The playback device did not respond.");
            }
            if (player.PlaybackError != null) throw player.PlaybackError;
            ShowStatus("Reduced", Brushes.Aquamarine);
        }
        catch (OperationCanceledException) { ShowStatus("Stopped", Brushes.PeachPuff); }
        catch (Exception ex)
        {
            ShowStatus(saving ? "Save failed" : "Playback failed", Brushes.PeachPuff);
            Notice.Text = ex.Message;
        }
        finally
        {
            if (data != source) Array.Clear(data);
            Progress.Value = 1;
            Finish();
        }
    }

    private void DismissClick(object sender, RoutedEventArgs e) => Close();
    private void OnWindowState(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized) Cancel();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (operation != null) Cancel();
        else Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        closing = true;
        // Wait for both devices to stop before releasing buffers and returning to the main window.
        if (operation != null)
        {
            e.Cancel = true;
            Cancel();
            return;
        }
        if (reduced != null) Array.Clear(reduced);
        reduced = null;
    }
}
