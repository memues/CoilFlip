using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OrbitSoundCapture;

public partial class JackWindow : Window
{
    private readonly Func<JackReport> scan;
    private readonly Func<string>? analogStatus;
    public string? SelectedInputId { get; private set; }

    public JackWindow() : this(JackInspector.Scan, () => AnalogJacks.Inspect().Status) { }

    internal JackWindow(JackReport sample) : this(() => sample) { }

    private JackWindow(Func<JackReport> scan, Func<string>? analogStatus = null)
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
        Ports.ItemsSource = report.Ports;
        Summary.Text = report.GreenOutputOnly && report.Ports.Any(p => p.RearGreen)
            ? "Rear green jack" : report.Summary;
        RearNote.Text = report.RearSummary;
        SpeakerNote.Text = report.SpeakerSummary;
        if (analogStatus != null)
        {
            RealtekNote.Text = analogStatus();
            RealtekNote.Visibility = Visibility.Visible;
        }
        int available = report.Ports.Count(CanSelect);
        Count.Text = $"{available} of {report.Ports.Count} available for Line In";
        EmptyState.Visibility = report.Ports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Details.ScrollToTop();
        UpdateSelection();
    }

    private static bool CanSelect(JackRow? port) =>
        port is { CanUse: true } && !string.IsNullOrWhiteSpace(port.InputId);

    private void UpdateSelection()
    {
        var port = Ports.SelectedItem as JackRow;
        UseLineIn.IsEnabled = CanSelect(port);
        string hint = port switch
        {
            null when Ports.Items.OfType<JackRow>().Any(CanSelect) => "Select an active Line In.",
            null => "No verified Line In available.",
            _ when UseLineIn.IsEnabled => "Press “Use Line In” to select this device on the main screen.",
            _ => "This jack is unavailable for Line In."
        };
        SelectionHint.Text = hint + " This check records no audio.";
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => ReadPorts();
    private void PortChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void DismissClick(object sender, RoutedEventArgs e) => Close();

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
