using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OrbitSoundCapture;

public partial class JackWindow : Window
{
    private readonly Func<JackReport> scan;
    private readonly Func<(IReadOnlyList<Endpoint> Devices, string Status)>? analogStatus;
    private SpeakerOutput? playback;
    public string? SelectedInputId { get; private set; }
    public string? SelectedOutputId { get; private set; }

    public JackWindow() : this(JackInspector.Scan, AnalogJacks.Inspect) { }

    internal JackWindow(JackReport sample) : this(() => sample) { }

    internal JackWindow(Func<JackReport> scan,
        Func<(IReadOnlyList<Endpoint> Devices, string Status)>? analogStatus = null)
    {
        this.scan = scan;
        this.analogStatus = analogStatus;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        ReadPorts();
    }

    private void ReadPorts()
    {
        JackReport report;
        try { report = scan(); }
        catch (Exception)
        {
            report = new JackReport("Windows could not read the jack information.", []);
        }
        Ports.SelectedIndex = -1;
        var rows = new List<JackRow>();
        Summary.Text = report.Ports.Any(p => p.CanUse && p.Role != "Line In")
            ? "Select an input below. Recording starts only when you press Record or run a test."
            : report.Summary;
        RearNote.Text = report.RearSummary;
        RearNote.Visibility = report.Ports.Any(p => p.RearGreen) ? Visibility.Visible : Visibility.Collapsed;
        SpeakerNote.Text = report.SpeakerSummary;
        playback = report.BuiltInPlayback;
        UsePlayback.Visibility = playback == null ? Visibility.Collapsed : Visibility.Visible;
        UsePlayback.ToolTip = playback?.Name;
        if (analogStatus != null)
        {
            var (devices, status) = analogStatus();
            foreach (var input in devices)
                rows.Add(input.TemporarySpeaker
                    ? new(input.Label, "Temporary", "Integrated", "#87EDDA", "Speaker pickup",
                        "Experimental", true, input.SelectionId)
                    : new(input.Label, "Realtek", "Switchable", "#87EDDA", input.InInputMode ? "Input mode" : "Output → Input",
                        input.PlugNotDetected ? "Check connection" : input.ManualOnly ? "Plug unknown" : "Plug detected",
                        true, input.SelectionId, ConfirmConnection: input.PlugNotDetected));
            if (devices.Any(d => d.TemporarySpeaker))
                SpeakerNote.Text = "A temporary Realtek input path is available. Stop PC playback and try the 5 s test. The wiring may still block pickup.";
            RealtekNote.Text = devices.Count == 0 ? status : devices.Any(d => d.InInputMode) ?
                "Input mode means the jack is already configured for recording. Use the 5 s test to check the signal." :
                devices.All(d => d.PlugNotDetected) ? "Choose the green jack you connected, then select Use input." :
                "Switchable outputs change direction when you start a recording or test.";
            if (devices.Count > 0 && devices.All(d => d.PlugNotDetected))
                Summary.Text = "Check that the selected jack matches your plug. You can choose a different jack below.";
            RealtekNote.Visibility = Visibility.Visible;
        }
        rows.AddRange(report.Ports);
        Ports.ItemsSource = rows;
        int available = rows.Count(CanSelect);
        Count.Text = $"{available} selectable input{(available == 1 ? "" : "s")}";
        EmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Details.ScrollToTop();
        UpdateSelection();
    }

    internal void HighlightInput(string selectionId)
    {
        var matches = Ports.Items.OfType<JackRow>().Where(row => CanSelect(row) && row.InputId == selectionId).Take(2).ToArray();
        Ports.SelectedItem = matches is [var current] ? current : null;
        if (Ports.SelectedItem != null) Ports.ScrollIntoView(Ports.SelectedItem);
    }

    private static bool CanSelect(JackRow? port) =>
        port is { CanUse: true } && !string.IsNullOrWhiteSpace(port.InputId);

    private void UpdateSelection()
    {
        var port = Ports.SelectedItem as JackRow;
        UseLineIn.IsEnabled = CanSelect(port);
        string hint = port switch
        {
            null when Ports.Items.OfType<JackRow>().Any(CanSelect) => "Choose a recording input.",
            null => "No verified analog input available.",
            { SpeakerFeed: true } => "Test the speaker feed with PC playback stopped.",
            { ConfirmConnection: true } => "Check the headphone connection. Recording requires confirmation.",
            { Role: "Input mode" } => "Choose Use input, then run the 5 s test to check your signal.",
            { Role: "Speaker pickup" } => "Test nearby sound with PC playback off. Stop restores speaker mode.",
            { Role: "Output → Input" } => "Recording leaves this output in input mode. Use passive headphones only.",
            _ when UseLineIn.IsEnabled => "Press “Use input” to select this device on the main screen.",
            _ => "Windows does not offer this connection as a separate input."
        };
        SelectionHint.Text = hint + " This check records no audio.";
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => ReadPorts();
    private void PortChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void DismissClick(object sender, RoutedEventArgs e) => Close();

    private void PlaybackClick(object sender, RoutedEventArgs e)
    {
        if (playback?.OutputId is not string id) return;
        SelectedOutputId = id;
        DialogResult = true;
    }

    private void UseClick(object sender, RoutedEventArgs e)
    {
        if (Ports.SelectedItem is not JackRow port || !CanSelect(port)) return;
        SelectedInputId = port.InputId;
        DialogResult = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F5) ReadPorts();
        else if (e.Key == Key.Enter && Ports.IsKeyboardFocusWithin && UseLineIn.IsEnabled)
            UseClick(sender, e);
        else return;
        e.Handled = true;
    }
}
