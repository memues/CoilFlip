using System.Windows;

namespace OrbitSoundCapture;

internal partial class CapturePrompt : Window
{
    // A system warning sound can activate the very playback device that
    // must be idle when capture starts. Keep confirmation on screen only.
    internal static bool Confirm(Window owner, Endpoint input, bool test, out bool boost)
    {
        var dialog = new CapturePrompt(input, test) { Owner = owner };
        bool confirmed = dialog.ShowDialog() == true;
        boost = confirmed && input.OpenBoosted != null && dialog.Boost.IsChecked == true;
        return confirmed;
    }

    internal CapturePrompt(Endpoint input, bool test)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        bool speaker = input.TemporarySpeaker;
        Heading.Text = speaker ? "Experimental speaker pickup" : "Check headphone connection";
        Title = Heading.Text + "  ·  CoilFlip";
        SourceLabel.Text = input.Label;
        Duration.Text = test ? "5-second test  ·  Press Esc to stop" : "Record for up to 60 seconds  ·  Press Esc to stop";
        Connection.Text = speaker
            ? "Use the built-in speaker as a temporary input? It cannot play audio during recording."
            : "Confirm that passive headphones are connected to this exact jack. Never connect a powered output.";
        AfterCapture.Text = speaker
            ? "CoilFlip will try to restore playback when you stop. If the driver interrupts this, restart the audio device."
            : "The jack stays in input mode after recording. Stop recording before unplugging.";
        if (input.OpenBoosted != null) Boost.Visibility = Visibility.Visible;
        Start.Content = test ? "Start 5 s test" : "Start recording";
    }

    private void StartClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
