using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace OrbitSoundCapture;

public partial class MainWindow : Window
{
    private enum State { Idle, Connecting, Recording, Paused, Finalizing, Processing, Saving, Playing, Inspecting }
    private State state;
    private readonly WasapiEngine engine = new();
    private readonly LineInput line = new();
    private readonly Func<JackReport> scanJacks;
    private readonly Func<IReadOnlyList<Endpoint>> listInputs;
    private readonly Func<Endpoint, (string Description, int Channels)> describeInput;
    private readonly Func<IReadOnlyList<Endpoint>>? listDirectInputs;
    private bool DirectSelected => LineMode && Inputs.SelectedItem is Endpoint { OpenDirect: not null };
    private bool SpeakerTest => LineMode && Inputs.SelectedItem is Endpoint { TemporarySpeaker: true };
    private bool CheckPlug => LineMode && Inputs.SelectedItem is Endpoint { PlugNotDetected: true };
    private bool LimitedCapture => SpeakerTest || CheckPlug;
    private bool LocalOnly => LineMode && Inputs.SelectedItem is Endpoint { LocalOnly: true };
    private bool HasAnalogJacks => LineMode && Inputs.Items.OfType<Endpoint>().Any(input => input.OpenDirect != null);
    private JackReport? jackReport;
    private bool lineTake, lineCheck, secondPhase;
    private StereoTrial? stereoTrial;
    private string? resultWarning;
    private bool keepFailure;
    private ContinuousWav? continuous;
    private int lineChannels;
    private int SelectedChannel => lineChannels == 1 ? 0 : LineChannel.SelectedIndex - 1;
    private bool UnlimitedMode => LineMode && !LimitedCapture && Unlimited.IsChecked == true;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private VibrationReader? device;
    private Take? take;
    private ushort[] adc = [];
    private bool rawUnsaved;
    private double levelFraction;
    private Meter meter = new();
    private CancellationTokenSource? cancel;
    private bool initialized, changing, closing, dirty;
    private string sourceName = "", filePrefix = "coilflip";
    private int first, length;
    private float maxPeak;
    private bool Physical => Vibration.IsChecked == true;
    private bool LineMode => Headphones.IsChecked == true;
    private bool IsRecording => state is State.Recording or State.Paused or State.Connecting;
    private bool Idle => state == State.Idle;
    private bool HasTake => take is { Count: > 0 };
    private static Brush Paint(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    public MainWindow() : this(JackInspector.Scan, LineInput.AnalogDevices, LineInput.Describe,
        Environment.GetCommandLineArgs().Contains("--self-test") ? null : AnalogJacks.Discover)
    {
        if (listDirectInputs == null) return;
        var plugs = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        EndpointChanges? changes = null;
        Loaded += (_, _) =>
        {
            changes ??= EndpointChanges.Listen();
            plugs.Start();
        };
        Closed += (_, _) => { plugs.Stop(); changes?.Dispose(); };
        plugs.Tick += (_, _) =>
        {
            if (!IsActive || !LineMode || !Idle || changing || closing || Inputs.IsDropDownOpen) return;
            // Standard Line In may appear even when vendor controls are unavailable.
            var direct = listDirectInputs();
            var previous = Inputs.Items.OfType<Endpoint>().Where(d => d.OpenDirect != null);
            if (changes?.Consume() != true && SameJackStates(previous, direct)) return;
            RefreshConnectedInputs(direct);
        };
    }

    internal MainWindow(Func<JackReport> scan, Func<IReadOnlyList<Endpoint>> inputs,
        Func<Endpoint, (string Description, int Channels)> describe, Func<IReadOnlyList<Endpoint>>? directInputs = null)
    {
        scanJacks = scan;
        listInputs = inputs;
        describeInput = describe;
        listDirectInputs = directInputs;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        SensorKind.Items.Add("Accelerometer · ADXL335");
        SensorKind.Items.Add("Resistance · Bridge circuit");
        SensorKind.SelectedIndex = 0;
        ConfigureChannels(0);
        Speakers.SelectionChanged += (_, _) => { if (initialized && !changing && Idle) Enable(); };
        Wave.SelectionChanged += SelectRange;
        timer.Tick += MeterTick;
        void ReportFailure(Exception ex)
        {
            if (closing) return;
            if (Dispatcher.CheckAccess()) EndRecording(ex.Message);
            else Dispatcher.BeginInvoke(() => EndRecording(ex.Message));
        }
        engine.Failed += ReportFailure;
        line.Failed += ReportFailure;
        SourceInitialized += (_, _) => { initialized = true; RefreshDevices(startup: true); };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && IsRecording && continuous == null)
                EndRecording("Recording stopped when the window was minimized.");
        };
    }

    private void SwitchSource(object sender, RoutedEventArgs e)
    {
        if (initialized && Idle && !changing) RefreshDevices(sourceChanged: true);
    }
    private void OnRefresh(object sender, RoutedEventArgs e) => RefreshDevices();

    internal static bool SameJackStates(IEnumerable<Endpoint> previous, IEnumerable<Endpoint> current) =>
        previous.Select(d => (d.SelectionId, d.InInputMode)).SequenceEqual(
            current.Select(d => (d.SelectionId, d.InInputMode)));

    internal void RefreshConnectedInputs(IReadOnlyList<Endpoint>? snapshot = null)
    {
        if (closing || changing || !Idle || !LineMode) return;
        var connected = Inputs.Items.OfType<Endpoint>().Select(input => input.SelectionId).ToHashSet(StringComparer.Ordinal);
        RefreshDevices(previouslyConnected: connected, snapshot: snapshot);
    }

    internal static Endpoint? ChooseInput(Endpoint? prior, Endpoint? preferred, IReadOnlyList<Endpoint> normal,
        IReadOnlyList<Endpoint> direct, IReadOnlySet<string>? previouslyConnected = null)
    {
        // Only a physical plug change gives a new jack priority over a manual choice.
        var sensed = direct.Where(d => !d.ManualOnly);
        if (previouslyConnected != null)
        {
            if (sensed.FirstOrDefault(d => !previouslyConnected.Contains(d.SelectionId)) is Endpoint added)
                return added;
            if (preferred is { ManualOnly: false } && !previouslyConnected.Contains(preferred.SelectionId))
                return preferred;
        }
        if (prior == null) return sensed.FirstOrDefault() ?? (preferred?.ManualOnly == false ? preferred : null);
        if (prior.OpenDirect != null)
            return direct.SingleOrDefault(d => d.SelectionId == prior.SelectionId && d.ManualOnly == prior.ManualOnly) ??
                (previouslyConnected == null || prior.ManualOnly ? null : sensed.FirstOrDefault());
        if (prior.RequireGreen || prior.RequireRealtekLine)
            return preferred?.SelectionId == prior.SelectionId && prior.RequireGreen == preferred.RequireGreen &&
                prior.RequireRealtekLine == preferred.RequireRealtekLine ? preferred : null;
        return normal.SingleOrDefault(d => d.SelectionId == prior.SelectionId && d.Analog == prior.Analog);
    }

    // A jack already routed to input can be a useful starting choice when the
    // panel's sense wire is missing. Keep the original endpoint and all its
    // confirmation requirements. Never infer a plug from the pin direction.
    internal static Endpoint? StartupJack(IReadOnlyList<Endpoint> direct, JackReport? report)
    {
        if (report == null || report.Ports.Any(p => p.CanUse && p.ConfirmedLine)) return null;
        var candidates = direct.Where(d => d is
        {
            OpenDirect: not null, InInputMode: true, PlugNotDetected: true, ManualOnly: true,
            TemporarySpeaker: false, Analog: null
        }).Take(2).ToArray();
        return candidates is [var jack] ? jack : null;
    }

    private void RefreshDevices(bool sourceChanged = false, IReadOnlySet<string>? previouslyConnected = null,
        IReadOnlyList<Endpoint>? snapshot = null, string? requestedOutput = null, bool startup = false)
    {
        if (!Idle) return;
        changing = true;
        var previous = sourceChanged ? null : Inputs.SelectedItem;
        var monitor = Speakers.SelectedItem as Endpoint;
        Inputs.Items.Clear();
        Speakers.Items.Clear();
        SensorKind.Visibility = Physical ? Visibility.Visible : Visibility.Collapsed;
        LineControls.Visibility = LineMode ? Visibility.Visible : Visibility.Collapsed;
        JackHelp.Visibility = LineControls.Visibility;
        ReduceButton.Visibility = LineControls.Visibility;
        Unlimited.Visibility = LineMode ? Visibility.Visible : Visibility.Collapsed;
        Compare.Visibility = LineMode ? Visibility.Visible : Visibility.Collapsed;
        ExampleHint.Text = LineMode ? "10-second test. No audio is saved." : "Try it without a recording device.";
        string? problem = null;
        try
        {
            var outputs = WasapiEngine.Devices();
            foreach (var endpoint in outputs)
            {
                Speakers.Items.Add(endpoint);
                if (!Physical && !LineMode) Inputs.Items.Add(endpoint);
            }
            Speakers.SelectedIndex = monitor != null && Speakers.Items.Contains(monitor)
                ? Speakers.Items.IndexOf(monitor) : (Speakers.Items.Count == 0 ? -1 : 0);
        }
        catch (Exception error) { problem = error.Message; }
        if (Physical)
        {
            try { foreach (string port in VibrationReader.Ports()) Inputs.Items.Add(port); }
            catch (Exception error) { problem = error.Message; }
        }
        jackReport = null;
        if (LineMode)
        {
            try { jackReport = scanJacks(); }
            catch (Exception) { /* Keep verified manual selection available without jack metadata. */ }
            IReadOnlyList<Endpoint> devices = [], direct = [];
            try { devices = listInputs(); }
            catch (Exception error) { problem = error.Message; }
            try { direct = snapshot ?? listDirectInputs?.Invoke() ?? []; }
            catch (Exception error) { problem = error.Message; }
            try
            {
                var preferred = jackReport?.PreferredInput(devices);
                if (jackReport != null)
                {
                    var added = previouslyConnected == null ? null :
                        jackReport.ConnectedLine(devices, id => !previouslyConnected.Contains(id));
                    if (added != null) preferred = added;
                    else if (previous is Endpoint prior && (prior.RequireGreen || prior.RequireRealtekLine))
                        preferred = jackReport.ConnectedLine(devices, id => id == prior.SelectionId);
                }
                var selected = ChooseInput(previous as Endpoint, preferred, devices, direct, previouslyConnected);
                if (startup && selected == null && problem == null)
                    selected = StartupJack(direct, jackReport);
                foreach (var input in direct) Inputs.Items.Add(input);
                foreach (var input in devices)
                    Inputs.Items.Add(input.SelectionId == selected?.SelectionId ? selected : input);
                Inputs.SelectedItem = selected;
            }
            catch (Exception error) { problem = error.Message; }
        }
        else if (!Physical && requestedOutput != null)
        {
            Inputs.SelectedItem = Inputs.Items.OfType<Endpoint>().SingleOrDefault(d => d.Id == requestedOutput);
            if (Inputs.SelectedIndex < 0) problem = "The selected speaker output is no longer available.";
        }
        else if (previous != null && Inputs.Items.Contains(previous)) Inputs.SelectedItem = previous;
        else if (!Physical && !LineMode && Inputs.Items.Count > 0) Inputs.SelectedIndex = 0;
        changing = false;
        UpdateSource(newInput: (previous as Endpoint)?.SelectionId != (Inputs.SelectedItem as Endpoint)?.SelectionId,
            automatic: previouslyConnected != null);
        if (problem != null && !keepFailure && take == null) Note(problem, true);
        else if (startup && CheckPlug)
            Note("Auto-selected the jack already in input mode. Check the plug or choose another input from the list. Use passive headphones only.");
    }

    private void InputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && !changing && Idle) UpdateSource(newInput: true);
    }

    private void DurationChanged(object sender, RoutedEventArgs e)
    {
        if (initialized && Idle && !changing) UpdateSource();
    }

    internal void ConfigureChannels(int count)
    {
        if (count is < 0 or > LineInput.MaxChannels) count = 0;
        if (lineChannels != count || LineChannel.Items.Count == 0)
        {
            LineChannel.Items.Clear();
            if (count == 1) LineChannel.Items.Add("Mono");
            else
            {
                LineChannel.Items.Add("Auto");
                for (int index = 0; index < Math.Max(2, count); index++)
                    LineChannel.Items.Add(LineInput.ChannelName(index));
            }
            LineChannel.SelectedIndex = 0;
        }
        lineChannels = count;
        LineChannel.IsEnabled = count > 1;
        ExampleHint.Text = count == 1 ? "For mono input, use the 5 s test." :
            "10-second test. No audio is saved.";
    }

    private void UpdateSource(bool newInput = false, bool automatic = false)
    {
        if (!automatic) keepFailure = false;
        PortHint.Visibility = (Physical || LineMode) && Inputs.SelectedIndex < 0 ? Visibility.Visible : Visibility.Collapsed;
        PortHint.Text = LineMode ? (Inputs.Items.Count > 0 ? "Choose a recording input" : "No active input found") : "Select the Pico port";
        if (LineMode)
        {
            int channels = 0;
            InputHint.Text = Inputs.Items.Count == 0 ? "Open Jack check to inspect your audio ports." :
                "Choose an analog input by location and type.";
            if (Inputs.Items.Count > 0 && Inputs.Items.OfType<Endpoint>().All(d => d.PlugNotDetected))
                InputHint.Text = "Select the green jack you connected, then try the 5 s test.";
            else if (Inputs.Items.OfType<Endpoint>().Any(d => d.TemporarySpeaker))
                InputHint.Text = "Select Built-in speaker for an experimental test with playback off.";
            else if (Inputs.Items.OfType<Endpoint>().Any(d => d.BuiltInSpeaker))
                InputHint.Text = "Choose Speaker feed to test the laptop with PC playback stopped.";
            else if (Inputs.Items.OfType<Endpoint>().Any(d => d.Analog != null))
                InputHint.Text = "Select an input. Mic jacks need a compatible microphone or headset.";
            else if (HasAnalogJacks)
                InputHint.Text = "Select the jack you connected. Some front panels cannot detect a plug.";
            else if (jackReport?.BuiltInPlayback != null)
                InputHint.Text = "For laptop playback, select Audio output. Jack check shows input support.";
            else if (jackReport?.GreenOutputOnly == true)
                InputHint.Text = "Windows lists green as playback only.\nUse Jack check to inspect the ports.";
            else if (jackReport?.Ports.Any(p => p.ColorName == "Green" && p.CanUse) == true)
                InputHint.Text = "Check the connection and choose a Line In manually.";
            if (Inputs.SelectedItem is Endpoint input)
            {
                try
                {
                    var format = describeInput(input);
                    channels = format.Channels;
                    InputHint.Text = SpeakerTest ? "Temporary input · stop PC playback first. Check playback after Stop." :
                        input.Analog is { } analog ? AnalogHint(analog) :
                        DirectSelected ? DirectHint(input) :
                        input.RequireRealtekLine ? "Realtek Line In · selected by default\n" + format.Description :
                        input.RequireGreen ? "Green Line In · selected by default\n" + format.Description :
                        format.Description + "\n" + (channels == 1 ? "Mono input selected automatically." :
                        "Auto checks the first pair. You can also select a fixed channel.");
                }
                catch (Exception ex) { InputHint.Text = ex.Message; }
            }
            ConfigureChannels(channels);
            if (newInput) LineChannel.SelectedIndex = 0;
            if (DirectSelected)
            {
                if (!CanPlay(Speakers.SelectedItem as Endpoint))
                    Speakers.SelectedItem = Speakers.Items.OfType<Endpoint>().FirstOrDefault(CanPlay);
            }
            LineChannel.ToolTip = LocalOnly ? "Auto follows one side at a time. Choose Left or Right for a fixed channel." :
                "Auto follows one side of the first pair at a time. Choose a fixed channel for streaming.";
        }
        else if (Physical)
        {
            InputHint.Text = Inputs.Items.Count == 0 ? "No serial device found. Connect the Pico via USB and refresh." :
                "Choose the COM port for your Pico running OVB1. Limit of 60 seconds.";
        }
        else
        {
            InputHint.Text = "No active audio output found. Connect a device and refresh.";
            if (Inputs.SelectedItem is Endpoint endpoint)
            {
                try { InputHint.Text = (endpoint.IsDefault ? "Default output" : "Selected output") +
                    " · PC audio only\n" + WasapiEngine.Format(endpoint.Id); }
                catch (Exception ex) { InputHint.Text = ex.Message; }
            }
        }
        if (take == null && !keepFailure)
        {
            Selection.Text = Physical ? "4 kHz   /   12-bit ADC   /   60 s" :
                UnlimitedMode ? "48 kHz   /   Mono   /   Unlimited" :
                LineMode ? "48 kHz   /   Mono   /   60 s" : "48 kHz   /   Mono   /   16-bit PCM";
            if (LineMode && Inputs.Items.Count == 0) StatusView("Waiting for an input", "#FFC773");
            else StatusView(Inputs.SelectedIndex < 0 || (LineMode && lineChannels <= 0) ? "Select a device" : "Ready to record");
            Wave.Display([], 10, false);
            Note(LineMode && Inputs.SelectedIndex < 0 ?
                "Choose an analog input or open Jack check. To record what apps play through the speakers, select Audio output." :
                UnlimitedMode ? "Unfiltered WAV uses about 346 MB per hour. Recording continues when minimized. Press Esc to stop." :
                SpeakerTest ? "Experimental built-in speaker pickup. Try the 5 s test with PC playback off. Board wiring may prevent a signal." :
                CheckPlug ? "Verify passive headphones are in this jack. Stop PC playback before testing. Never connect a powered output." :
                DirectSelected ? "Use passive headphones only. Choose Start recording or 5 s test. A driver reset can switch this jack back to playback." :
                LineMode && Inputs.SelectedItem is Endpoint { Analog.IsTransducer: true } ?
                    "Stop PC playback. Use the 5 s test and make a nearby sound only when prompted. A speaker feed may be a copy of PC audio." :
                LineMode && Inputs.SelectedItem is Endpoint { Analog.IsMicrophone: true } ?
                    "This jack records an external microphone. Use a compatible mic or headset. Keep playback volume low." :
                LineMode ? "For the 5 s test, stay quiet for 2 seconds, then hum near the selected speaker for 3 seconds. Audio stays in memory." : Physical ?
                "You need an external sensor and a Pico to measure vibrations on the case or monitor stand. Keep noise reduction off for the original signal." :
                "This records digital audio from every app using this output. Room sounds are excluded. Each recording can last up to 15 minutes.");
        }
        Enable();
    }

    private static string DirectHint(Endpoint input) => (input.InInputMode, input.ManualOnly, input.PlugNotDetected) switch
    {
        (true, false, _) => "Input mode · Plug detected. Try the 5 s test to check the signal.",
        (true, true, _) => "Input mode · Check the connection, then try the 5 s test.",
        (false, false, _) => "Plug detected. Recording switches this jack to input and leaves it there.",
        (false, true, true) => "Check the connection. Recording switches this jack to input and leaves it there.",
        _ => "Plug unknown. Recording switches this jack to input and leaves it there."
    };

    private static string AnalogHint(AnalogInput analog) => analog switch
    {
        { IsTransducer: true } => "Driver feed · may carry playback only. Test with PC audio stopped.",
        { IsMicrophone: true } => "External mic input · may supply bias voltage. Use a compatible mic.",
        { Port.PresenceDetection: true } => "Connected analog input · " + analog.Location,
        _ => "Plug detection unavailable. Check the connection before recording."
    };

    // The same Realtek adapter can still advertise an output after its jack
    // changes direction. Check controller metadata instead of the display name.
    private bool CanPlay(Endpoint? output)
    {
        if (output == null) return false;
        if (!DirectSelected || SpeakerTest) return true;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var endpoint = devices.GetDevice(output.Id);
            return endpoint.ID == output.Id && endpoint.DataFlow == DataFlow.Render && endpoint.State == DeviceState.Active &&
                endpoint.Properties[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value is string controller &&
                !string.IsNullOrWhiteSpace(controller) &&
                !LineInput.RealtekController(controller);
        }
        catch (Exception) { return false; }
    }

    private void SliderChange(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GainValue != null && Gain != null) GainValue.Text = Gain.Value == 0 ? "0 dB" : $"+{Gain.Value:0} dB";
        if (VolumeValue != null && Volume != null) VolumeValue.Text = $"{Volume.Value:0}%";
        if (StrengthValue != null && Strength != null)
            StrengthValue.Text = Strength.Value == 0 ? "Off" : $"{Strength.Value:0}%";
    }

    private void Enable()
    {
        bool idle = Idle, ready = idle && HasTake;
        Record.IsEnabled = idle && Inputs.SelectedIndex >= 0 && (!LineMode || lineChannels > 0);
        bool canTest = LineMode && !LimitedCapture && Record.IsEnabled;
        Unlimited.Visibility = LineMode && !LimitedCapture ? Visibility.Visible : Visibility.Collapsed;
        Compare.IsEnabled = canTest && lineChannels >= 2;
        bool playback = idle && CanPlay(Speakers.SelectedItem as Endpoint);
        Music.IsEnabled = canTest && playback;
        ReduceButton.IsEnabled = canTest && playback;
        PlaybackHint.Visibility = DirectSelected && Speakers.SelectedIndex < 0 ? Visibility.Visible : Visibility.Collapsed;
        string? playbackHint = DirectSelected && !SpeakerTest && !playback && idle ? "Choose a separate playback device, such as USB or HDMI." : null;
        Listen.ToolTip = playbackHint;
        if (SpeakerTest) playbackHint = "Built-in speaker pickup requires silent playback. Use the 5 s test.";
        if (CheckPlug) playbackHint = "Check the physical connection and use the 5 s test.";
        Music.ToolTip = playbackHint;
        ReduceButton.ToolTip = playbackHint ?? "Select an analog input and a playback device to reduce matching audio in a short test.";
        BroadcastButton.IsEnabled = LineMode && Record.IsEnabled && !LocalOnly;
        BroadcastButton.ToolTip = LocalOnly ? "This source is for local recording and tests only." :
            "Select a physical Line In first. Stream to your own SRT, RTMPS or RTMP receiver.";
        JackHelp.IsEnabled = idle && LineMode;
        PatreonButton.IsEnabled = idle;
        Record.Content = Physical ? "Start measuring" : UnlimitedMode ? "Record to WAV" : "Start recording";
        Pause.IsEnabled = LineMode ? Record.IsEnabled : !Physical && state is State.Recording or State.Paused;
        Pause.Content = LineMode ? "5 s test" : state == State.Paused ? "Resume" : "Pause";
        bool showGain = lineTake || (LineMode && take == null);
        BoostControls.Visibility = showGain ? Visibility.Visible : Visibility.Collapsed;
        FilterHint.Visibility = showGain ? Visibility.Collapsed : Visibility.Visible;
        LevelTitle.Text = lineTake && state != State.Playing ? "RAW SIGNAL LEVEL" : "SIGNAL LEVEL";
        Stop.IsEnabled = IsRecording || state is State.Playing or State.Processing;
        SourceControls.IsEnabled = Refresh.IsEnabled = Example.IsEnabled = HelpButton.IsEnabled = FanButton.IsEnabled = idle;
        Raw.Visibility = adc.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Raw.IsEnabled = ready;
        MonitorControls.IsEnabled = idle;
        FilterSettings.IsEnabled = idle && (!UnlimitedMode || HasTake);
        Listen.IsEnabled = ready && playback;
        Save.IsEnabled = ClearTake.IsEnabled = SelectAll.IsEnabled = ready;
        Wave.AllowSelection(ready);
        const string name = "CoilFlip";
        Title = state != State.Recording ? name : (continuous != null ? "● Unlimited recording  ·  " : "● Recording  ·  ") + name;
    }

    private void StatusView(string title, string color = "#81EBD0")
    {
        Status.Text = title;
        Led.Fill = Paint(color);
    }

    private void Note(string text, bool warning = false)
    {
        Message.Text = text;
        MessageBoxArea.Background = Paint(warning ? "#FFF3DB" : "#F2F0FD");
        Message.Foreground = Paint(warning ? "#774715" : "#514580");
    }

    private void Level(float value)
    {
        int range = lineTake ? 120 : 60;
        Db.Text = (value > 0 ? $"{20 * Math.Log10(value):0.0}" : "−∞") + " dBFS";
        levelFraction = Math.Clamp((range + 20 * Math.Log10(Math.Max(.000001, value))) / range, 0, 1);
        Bar.Width = ((FrameworkElement)Bar.Parent).ActualWidth * levelFraction;
        Bar.Background = Paint(value >= .9999 ? "#FF858C" : value > .8 ? "#FFC773" : "#82EAD4");
    }

    private void AdjustMeter(object sender, SizeChangedEventArgs e) => Bar.Width = e.NewSize.Width * levelFraction;

    private async void InspectFan(object sender, RoutedEventArgs e)
    {
        if (!Idle) return;
        state = State.Inspecting;
        Enable();
        Note("Reading the fan speed of your AMD graphics card…");
        try
        {
            var executable = Environment.ProcessPath ?? throw new IOException();
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CoilFlip.dll"));
            start.ArgumentList.Add("--fan-check");
            using var child = Process.Start(start) ?? throw new IOException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                throw;
            }
            string result = (await child.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
            if (child.ExitCode != 0 || result.Length == 0) throw new IOException();
            Note(result);
        }
        catch (Exception) { Note("Fan speed unavailable. This feature requires a compatible AMD graphics driver.", true); }
        finally { state = State.Idle; Enable(); }
    }

    private bool DiscardAllowed()
    {
        if (!dirty && !rawUnsaved) return true;
        string reason = rawUnsaved ? "You haven’t saved the raw ADC readings as a CSV file." : "You haven’t saved the full, unfiltered recording.";
        return MessageBox.Show(this, reason + " Discard the temporary recording?",
            "Unsaved data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void Forget()
    {
        stereoTrial?.Dispose();
        stereoTrial = null;
        resultWarning = null;
        keepFailure = false;
        take?.Dispose();
        take = null;
        lineTake = lineCheck = secondPhase = false;
        adc = [];
        rawUnsaved = false;
        Wave.ToolTip = null;
        dirty = false;
        meter = new();
        first = length = 0;
        maxPeak = 0;
        ClockText.Text = Sound.Clock(0);
        Level(0);
        Selection.Text = "48 kHz   /   Mono   /   16-bit PCM";
        Strength.Value = 0;
        Wave.Display([], 10, false);
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        if (!Idle || !DiscardAllowed()) return;
        Forget();
        UpdateSource();
    }

    private void PatreonClick(object sender, RoutedEventArgs e)
    {
        const string page = "https://www.patreon.com/gargamelus";
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { Note("Could not open the browser. " + page, true); }
    }

    private void StreamClick(object sender, RoutedEventArgs e)
    {
        if (!LineMode || !Idle || LocalOnly || Inputs.SelectedItem is not Endpoint input || lineChannels == 0) return;
        if (SelectedChannel == LineInput.AutoChannel)
        {
            Note("Choose a fixed channel before starting a live stream. Then click Live stream again.");
            LineChannel.Focus();
            LineChannel.IsDropDownOpen = true;
            return;
        }
        new StreamingWindow(input, SelectedChannel, lineChannels == 1) { Owner = this }.ShowDialog();
    }

    private void MusicClick(object sender, RoutedEventArgs e)
    {
        if (!LineMode || !Idle || LimitedCapture || Inputs.SelectedItem is not Endpoint input ||
            Speakers.SelectedItem is not Endpoint output || !CanPlay(output)) return;
        new MusicCheck(input, output, SelectedChannel, (float)Volume.Value / 100, lineChannels == 1) { Owner = this }.ShowDialog();
    }

    private void ReduceClick(object sender, RoutedEventArgs e)
    {
        if (!Idle || !LineMode || LimitedCapture || lineChannels < 1 || Inputs.SelectedItem is not Endpoint input ||
            Speakers.SelectedItem is not Endpoint output || !CanPlay(output)) return;
        var dialog = new ReduceWindow(input, output, SelectedChannel, (float)Volume.Value / 100, lineChannels == 1)
            { Owner = this };
        dialog.Gain.Value = Gain.Value;
        dialog.ShowDialog();
    }

    private void CompareClick(object sender, RoutedEventArgs e)
    {
        if (!LineMode || !Idle || LimitedCapture || Inputs.SelectedItem is not Endpoint input) return;
        var check = new ChannelCheck(input) { Owner = this };
        if (check.ShowDialog() == true && check.SelectedChannel is int choice &&
            Inputs.SelectedItem is Endpoint current && input.Id == current.Id && lineChannels >= 2)
            LineChannel.SelectedIndex = choice + 1;
    }

    private void LoadDemo(object sender, RoutedEventArgs e)
    {
        if (!Idle || !DiscardAllowed()) return;
        Forget();
        try
        {
            filePrefix = "coilflip-sample";
            sourceName = "Sample recording";
            var data = Sound.Example();
            take = new Take();
            take.Append(data);
            meter.Push(data);
            FinalizeTake(null, true);
        }
        catch (Exception ex) { Failure(ex); }
    }

    private void Failure(Exception ex)
    {
        timer.Stop();
        engine.Stop();
        line.Stop();
        device?.Dispose();
        device = null;
        state = State.Idle;
        Forget();
        StatusView("Could not open recording", "#FFC773");
        keepFailure = true;
        Note(ex.Message, true);
        Enable();
    }

    private void RecordClick(object sender, RoutedEventArgs e)
    {
        if (UnlimitedMode) StartContinuous();
        else BeginTake(false);
    }

    private void StartContinuous()
    {
        if (!Idle || LimitedCapture || Inputs.SelectedItem is not Endpoint input || lineChannels < 1) return;
        var picker = new SaveFileDialog
        {
            Title = "Unlimited recording · Choose a new WAV file",
            Filter = "WAV · 48 kHz mono 16-bit PCM|*.wav",
            FileName = $"coilflip-{DateTime.Now:yyyyMMdd-HHmmss}.wav",
            OverwritePrompt = false
        };
        if (picker.ShowDialog(this) != true) return;
        if (File.Exists(picker.FileName))
        {
            Note("The file already exists. Choose a new name for this recording.", true);
            return;
        }
        if (!DiscardAllowed()) return;
        try
        {
            var target = new ContinuousWav(picker.FileName);
            continuous = target;
            Forget();
            lineTake = true;
            var levels = meter;
            state = State.Recording;
            Enable();
            StatusView("Unlimited recording", "#FF8089");
            Note("Recording continues when minimized. Press Esc to stop. File · " + Path.GetFileName(picker.FileName));
            line.Start(input, block => { target.Append(block); levels.Push(block); }, SelectedChannel);
            timer.Start();
        }
        catch (Exception ex)
        {
            if (continuous != null) FinishContinuous(ex.Message);
            else Note(ex.Message, true);
        }
    }

    internal static string LongClock(long frames)
    {
        long seconds = frames / Sound.Rate;
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    private void FinishContinuous(string? reason)
    {
        timer.Stop();
        state = State.Finalizing;
        var target = continuous!;
        continuous = null;
        line.Stop();
        try { target.Dispose(); }
        catch (Exception error) { reason ??= error.Message; }
        if (line.Interruptions > 0) reason ??= $"The input reported {line.Interruptions} interruption{(line.Interruptions == 1 ? "" : "s")}.";
        if (target.Frames == 0) reason ??= "No audio samples received from the selected input.";
        state = State.Idle;
        lineTake = false;
        ClockText.Text = LongClock(target.Frames);
        Level(0);
        StatusView(reason == null ? "WAV saved" : "Recording stopped", reason == null ? "#81EBD0" : "#FFC773");
        Selection.Text = $"{target.FileCount} WAV  /  {ClockText.Text}";
        Wave.Display([], 10, false);
        Note((reason == null ? "Unlimited recording finished." : reason) + " Last file · " + target.CurrentPath, reason != null);
        Enable();
    }

    private void BeginTake(bool test)
    {
        var requested = Inputs.SelectedItem;
        if (!Idle || requested == null || (test && !LineMode) || !DiscardAllowed()) return;
        if (!Idle || closing || !ReferenceEquals(requested, Inputs.SelectedItem)) return;
        bool boost = false;
        if (LimitedCapture && !CapturePrompt.Confirm(this, (Endpoint)requested, test, out boost)) return;
        if (!Idle || closing || !ReferenceEquals(requested, Inputs.SelectedItem)) return;
        double strength = Strength.Value;
        Forget();
        Strength.Value = strength;
        try
        {
            take = LineMode ? new Take(test ? 5 : 60) : new Take();
            dirty = true;
            Wave.Display(new float[600], 10, true);
            if (LineMode)
            {
                lineTake = true;
                lineCheck = test;
                filePrefix = test ? "coilflip-input-test" : SpeakerTest ? "coilflip-speaker" : "coilflip-input";
                var input = (Endpoint)Inputs.SelectedItem;
                if (boost && input.OpenBoosted != null) input = input with { OpenDirect = input.OpenBoosted };
                sourceName = input.Label + " · " + (lineChannels == 1 ? "Mono" : LineInput.ChannelName(SelectedChannel));
                StartLine(input);
            }
            else if (Physical)
            {
                sourceName = SensorKind.SelectedIndex == 0 ? "Accelerometer" : "Resistance bridge";
                filePrefix = SensorKind.SelectedIndex == 0 ? "coilflip-acceleration" : "coilflip-resistance";
                StartSensor((string)Inputs.SelectedItem);
            }
            else
            {
                filePrefix = "coilflip-output";
                var output = (Endpoint)Inputs.SelectedItem;
                sourceName = output.Label;
                StartAudio(output);
            }
        }
        catch (Exception ex) { Failure(ex); }
    }

    private void StartLine(Endpoint input)
    {
        var target = take!;
        var levels = meter;
        int limit = (lineCheck ? 5 : 60) * Sound.Rate;
        state = State.Recording;
        StatusView(lineCheck ? "1 / 2   Stay quiet" : SpeakerTest ? "Recording built-in speaker" : input.Analog is { } analog ?
            "Recording · " + analog.Role : DirectSelected ? "Recording analog input" : "Recording Line In", "#FF8089");
        Note(lineCheck ? "Keep the speaker still for 2 seconds. Wait for the prompt to hum." :
            sourceName + " · Press Esc to stop recording.");
        Selection.Text = lineCheck ? "2 s of silence   /   3 s of humming" : "Last 10 s   /   Up to 60 s";
        Enable();
        void Receive(float[] block)
        {
            int room = limit - target.Count;
            if (room <= 0) return;
            var part = block.Length <= room ? block : block[..room];
            target.Append(part);
            levels.Push(part);
            if (target.Count == limit)
                Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(target, take) && state == State.Recording) EndRecording();
                });
        }
        if (lineCheck && SelectedChannel == LineInput.AutoChannel && lineChannels >= 2)
        {
            stereoTrial = new StereoTrial(Receive);
            line.StartPair(input, stereoTrial.Left, stereoTrial.Right);
        }
        else line.Start(input, Receive, SelectedChannel);
        timer.Start();
    }

    private void StartAudio(Endpoint output)
    {
        var target = take!;
        var levels = meter;
        state = State.Recording;
        engine.Start(output.Id, block => { target.Append(block); levels.Push(block); });
        StatusView("Recording audio output", "#FF8089");
        Note("Source · " + output.Label + ". Press Esc to stop.");
        Selection.Text = "Last 10 s   /   Up to 15 min";
        timer.Start();
        Enable();
    }

    private async void StartSensor(string port)
    {
        VibrationReader? local = null;
        try
        {
            state = State.Connecting;
            Enable();
            StatusView("Checking Pico", "#FFC773");
            Note("Looking for an OVB1 device on the selected serial port.");
            var target = take!;
            var levels = meter;
            device = local = new VibrationReader(port);
            await Task.Run(local.Connect);
            if (local != device || closing) return;
            local.Start(60_000, block => { target.Append(block); levels.Push(block); });
            state = State.Recording;
            Enable();
            StatusView("Measuring vibration", "#FF8089");
            Selection.Text = "4,000 samples/s   /   Up to 60 s";
            Note($"{sourceName} · {port}. Keep the sensor still. Select Stop to keep all verified readings so far.");
            timer.Start();
            await local.Completion;
            if (device == local && !closing) EndRecording();
        }
        catch (Exception ex)
        {
            if (local == device && !closing) EndRecording(ex.Message);
        }
        finally { local?.Dispose(); }
    }

    private void PauseClick(object sender, RoutedEventArgs e)
    {
        if (LineMode) { BeginTake(true); return; }
        if (Physical) return;
        if (state == State.Recording)
        {
            engine.Stop();
            state = State.Paused;
            StatusView("Paused", "#FFC773");
            Note("Capture paused. Select Resume to continue the same recording.");
            Level(0);
            Enable();
        }
        else if (state == State.Paused)
        {
            try { StartAudio((Endpoint)Inputs.SelectedItem); }
            catch (Exception ex) { EndRecording(ex.Message); }
        }
    }

    private void MeterTick(object? sender, EventArgs e)
    {
        if (state == State.Recording && continuous != null)
        {
            var live = meter.Snapshot();
            Level(live.Current);
            Wave.Display(live.Points, 10, true);
            long frames = continuous.Frames;
            ClockText.Text = LongClock(frames);
            Selection.Text = $"Part {continuous.FileCount}  /  {frames * 2d / 1e6:0.0} MB  /  Unlimited";
            return;
        }
        if (state != State.Recording || take == null) return;
        var s = meter.Snapshot();
        ClockText.Text = Sound.Clock(take.Count / (double)Sound.Rate);
        Level(s.Current);
        Wave.Display(s.Points, 10, true);
        if (lineCheck && !secondPhase && take.Count >= 2 * Sound.Rate)
        {
            secondPhase = true;
            StatusView("2 / 2   Hum now", "#FF8089");
            Note("Hum close to the selected speaker. Keep it still.");
        }
        if (take.Full) EndRecording("The recording reached the 15-minute limit.");
    }

    private async void EndRecording(string? reason = null)
    {
        if (!IsRecording) return;
        if (continuous != null) { FinishContinuous(reason); return; }
        timer.Stop();
        state = State.Finalizing;
        Enable();
        engine.Stop();
        line.Stop();
        if (lineTake && line.LastError != null) reason = line.LastError.Message;
        if (lineTake && line.Interruptions > 0)
            reason ??= $"The input reported {line.Interruptions} interruption{(line.Interruptions == 1 ? "" : "s")}. Results may be unreliable.";
        var current = device;
        device = null;
        if (current != null)
        {
            current.Stop();
            try { await current.Completion; }
            catch (OperationCanceledException) { }
            catch (Exception error) { reason ??= error.Message; }
            adc = current.Snapshot();
            rawUnsaved = adc.Length > 0;
            current.Dispose();
        }
        if (closing) return;
        try
        {
            (bool Passed, string Summary)? comparison = null;
            if (stereoTrial is { } trial)
            {
                stereoTrial = null;
                using (trial)
                {
                    if (reason == null && trial.Finish() is { } result)
                    {
                        take!.Dispose();
                        take = new Take(5);
                        take.Append(result.Samples);
                        meter = new Meter();
                        meter.Push(result.Samples);
                        comparison = (result.Passed, result.Summary);
                        string side = LineInput.ChannelName(result.Channel);
                        sourceName = ((Endpoint)Inputs.SelectedItem).Label + " · " + side;
                        // Remember an actual response for the next local recording.
                        // The user can still choose Auto or a fixed channel.
                        if (result.Passed) LineChannel.SelectedIndex = result.Channel + 1;
                    }
                }
            }
            if (take == null || take.Count == 0)
            {
                Forget();
                state = State.Idle;
                StatusView("No recording", "#FFC773");
                keepFailure = true;
                Note(reason ?? "No data received. Check the device and try again.", true);
                Enable();
                return;
            }
            FinalizeTake(reason, false, comparison);
        }
        catch (Exception ex) { Failure(ex); }
    }

    private void FinalizeTake(string? reason, bool example, (bool Passed, string Summary)? comparison = null)
    {
        take!.Seal();
        var s = meter.Snapshot();
        maxPeak = s.Peak;
        Level(maxPeak);
        double sec = take.Count / (double)Sound.Rate;
        ClockText.Text = Sound.Clock(sec);
        Wave.Display(take.Envelope(2500), sec, false);
        state = State.Idle;
        SelectRange(0, 1);
        resultWarning = reason == null ? null : "Recording stopped";
        if (reason != null) Note(reason + " The portion already recorded is available.", true);
        else if (lineCheck)
        {
            if (take.Count < 5 * Sound.Rate)
            {
                resultWarning = "Test stopped";
                Note("The test ended early. A comparison requires 5 seconds of audio.", true);
            }
            else if (comparison is { } test)
            {
                if (!test.Passed) resultWarning = "No clear response";
                Note(test.Summary + (test.Passed ? " · Channel selected" :
                    DirectSelected ? " · Check wiring or try Line In." : " · Check the plug and retry."), !test.Passed);
            }
            else
            {
                string report = LineSignal.Report(take.Read(0, 5 * Sound.Rate), out bool passed);
                if (!passed) resultWarning = "No clear response";
                Note(report, resultWarning != null);
            }
        }
        else if (lineTake)
        {
            if (s.Peak <= 0 || LineSignal.Analyze(take.Read(0, take.Count)).Level <= -120)
            {
                resultWarning = "No signal";
                Note("No changing signal reached this input. Check the jack and channel, then run the 5 s test.", true);
            }
            else if (s.Clipped > 0) Note("Input reached full scale. The signal may be clipped.", true);
            else if (Gain.Value == Gain.Maximum)
                Note("Gain is at maximum. Start with low speaker volume. Lower the gain to reduce background noise in playback and WAV export.");
            else Note("If the recording sounds quiet, raise the gain a little and play it again. Gain also raises background noise.");
        }
        else if (adc.Length > 0)
        {
            if (adc.Any(x => x is 0 or 4095))
                Note("The sensor reached the ADC limit. Check the connection and amplifier gain.", true);
            else if (adc.Max() - adc.Min() < 3)
                Note("The signal is almost constant. Check the sensor connection and mounting.", true);
            else
            {
                var frequency = VibrationSpectrum.DominantHz(adc);
                string peak = frequency is double hz ? $"Dominant frequency · {hz:0.#} Hz."
                    : adc.Length < 4096 ? "Frequency analysis requires at least 1.024 seconds." : "No distinct peak detected.";
                string detail = s.Clipped > 0 ? "Playback signal clipped. Save the raw readings with Raw CSV." : "Select Raw CSV to save all readings.";
                Note($"{sourceName} · {adc.Length:N0} samples. {peak} {detail}", s.Clipped > 0);
            }
        }
        else if (s.Peak < .00001f) Note("No signal detected. Check that audio is playing on the selected output.", true);
        else if (s.Clipped > 0) Note("Some samples reached full scale. Lower the source volume and record again.", true);
        else if (example) Note("This is a synthetic sample. Drag across the waveform to select a range, adjust noise reduction and press Play.");
        else Note("Recording complete. Drag across the waveform to select a section, then play or save it.");
        ShowTakeStatus();
        Wave.ToolTip = sourceName + " · Peak " + Db.Text;
        Enable();
    }

    private void ShowTakeStatus()
    {
        if (resultWarning != null) StatusView(resultWarning, "#FFC773");
        else StatusView(filePrefix == "coilflip-sample" ? "Sample recording" : "Recording ready");
    }

    private void SelectFull(object sender, RoutedEventArgs e) => Wave.All();

    private void SelectRange(double from, double to)
    {
        if (take == null) return;
        (first, length) = Sound.Clip(take.Count, from, to);
        string a = Sound.Clock(first / (double)Sound.Rate);
        string b = Sound.Clock((first + length) / (double)Sound.Rate);
        Selection.Text = $"{a}  —  {b}    /    {length / (double)Sound.Rate:0.##} s";
    }

    private void ListenClick(object sender, RoutedEventArgs e)
    {
        if (CanPlay(Speakers.SelectedItem as Endpoint)) ProcessSelection(null);
    }

    private async void ExportCsv(object sender, RoutedEventArgs e)
    {
        if (!Idle || adc.Length == 0) return;
        var save = new SaveFileDialog
        {
            Title = "Save all readings",
            Filter = "Raw ADC readings · 4 kHz|*.csv",
            FileName = $"{filePrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };
        if (save.ShowDialog(this) != true) return;
        state = State.Saving;
        Enable();
        StatusView("Saving readings");
        try
        {
            await Task.Run(() => AdcCsv.Save(save.FileName, adc));
            rawUnsaved = false;
            Note($"Saved all readings · {Path.GetFileName(save.FileName)}" +
                (dirty ? " The audio is still unsaved." : ""));
        }
        catch (Exception ex) { Note(ex.Message, true); }
        finally { state = State.Idle; StatusView("Recording ready"); Enable(); }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (!Idle || !HasTake) return;
        var save = new SaveFileDialog
        {
            Title = "Save selected audio",
            Filter = "WAV · 48 kHz mono 16-bit PCM|*.wav",
            FileName = $"{filePrefix}-{DateTime.Now:yyyyMMdd-HHmmss}{(lineTake && Gain.Value > 0 ? $"-{Gain.Value:0}dB" : "")}{(Strength.Value > 0 ? "-filtered" : "")}.wav"
        };
        if (save.ShowDialog(this) == true) ProcessSelection(save.FileName);
    }

    private async void ProcessSelection(string? destination)
    {
        if (!Idle || take == null || length < 1) return;
        var source = take;
        double amount = Strength.Value / 100;
        int gain = lineTake ? (int)Gain.Value : 0;
        state = State.Processing;
        cancel = new CancellationTokenSource();
        var token = cancel.Token;
        Enable();
        StatusView(amount > 0 ? "Analyzing locally" : "Preparing");
        try
        {
            var data = await Task.Run(() =>
            {
                var input = source.Read(first, length);
                token.ThrowIfCancellationRequested();
                if (gain > 0) input = LineSignal.Boost(input, gain);
                return amount == 0 ? input : LocalEnhancer.Process(input, amount, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (destination != null)
            {
                state = State.Saving;
                Enable();
                StatusView("Saving");
                await Task.Run(() => Take.SaveWav(destination, data));
                bool all = first == 0 && length == source.Count && amount == 0 && gain == 0;
                if (all) dirty = false;
                Note("Saved · " + Path.GetFileName(destination) +
                    (!all && dirty ? "  The full original recording is still unsaved." : "") +
                    (rawUnsaved ? " Use Raw CSV to save the original ADC readings." : ""));
            }
            else
            {
                state = State.Playing;
                Enable();
                StatusView("Playing");
                engine.Play(data, ((Endpoint?)Speakers.SelectedItem)?.Id, (float)(Volume.Value / 100));
                var clock = Stopwatch.StartNew();
                while (engine.Playing)
                {
                    await Task.Delay(40, token);
                    int at = Math.Min(length, (int)(clock.Elapsed.TotalSeconds * Sound.Rate));
                    ClockText.Text = Sound.Clock((first + at) / (double)Sound.Rate);
                    Wave.Move((first + at) / (double)source.Count);
                    float p = 0;
                    for (int i = Math.Max(0, at - 2000); i < at; i++) p = Math.Max(p, Math.Abs(data[i]));
                    Level(p);
                    if (clock.Elapsed.TotalSeconds > data.Length / (double)Sound.Rate + 3)
                        throw new IOException("The playback device did not respond.");
                }
                if (engine.PlaybackError != null) throw engine.PlaybackError;
            }
        }
        catch (OperationCanceledException) { Note("Operation stopped. Your recording is still available."); }
        catch (Exception ex) { Note(ex.Message, true); }
        finally
        {
            engine.Stop();
            cancel?.Dispose();
            cancel = null;
            state = State.Idle;
            Wave.Move(-1);
            Level(maxPeak);
            ClockText.Text = Sound.Clock(source.Count / (double)Sound.Rate);
            ShowTakeStatus();
            Enable();
        }
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        if (IsRecording) EndRecording();
        else if (state == State.Playing || state == State.Processing)
        {
            cancel?.Cancel();
            engine.Stop();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !Stop.IsEnabled) return;
        StopClick(Stop, e);
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!Idle)
        {
            e.Cancel = true;
            StopClick(Stop, new RoutedEventArgs());
            return;
        }
        if (!DiscardAllowed()) { e.Cancel = true; return; }
        closing = true;
        timer.Stop();
        device?.Dispose();
        line.Dispose();
        engine.Dispose();
        take?.Dispose();
    }

    private void ShowJackCheck(object sender, RoutedEventArgs e)
    {
        if (closing || !Idle || !LineMode) return;
        var dialog = new JackWindow { Owner = this };
        if (Inputs.SelectedItem is Endpoint current) dialog.HighlightInput(current.SelectionId);
        if (dialog.ShowDialog() != true) return;
        if (dialog.SelectedInputId is string id) SelectCheckedLineIn(id);
        else if (dialog.SelectedOutputId is string output) SelectCheckedPlayback(output);
    }

    internal void SelectCheckedPlayback(string outputId)
    {
        if (closing || !Idle || !LineMode) return;
        try
        {
            if (scanJacks().BuiltInPlayback?.OutputId != outputId)
            {
                Note("The speaker output changed. Run Jack check again.", true);
                return;
            }
        }
        catch (Exception) { Note("Windows could not verify the speaker output.", true); return; }
        changing = true;
        try { SystemSound.IsChecked = true; }
        finally { changing = false; }
        RefreshDevices(sourceChanged: true, requestedOutput: outputId);
    }

    internal void SelectCheckedLineIn(string inputId)
    {
        if (closing || !Idle || !LineMode) return;
        // Recheck the physical source. Never substitute the default device.
        string? problem = null;
        changing = true;
        try
        {
            Inputs.Items.Clear();
            jackReport = scanJacks();
            var devices = listInputs();
            var direct = listDirectInputs?.Invoke() ?? [];
            foreach (var input in direct) Inputs.Items.Add(input);
            foreach (var input in devices) Inputs.Items.Add(input);
            var match = direct.Concat(devices).SingleOrDefault(input => input.SelectionId == inputId);
            if (match != null && (match.OpenDirect != null ||
                jackReport.Ports.Any(row => row.CanUse && row.InputId == inputId)))
                Inputs.SelectedItem = match;
        }
        catch (Exception ex) { problem = ex.Message; }
        finally { changing = false; }

        UpdateSource(newInput: true);
        if (problem != null || Inputs.SelectedItem is not Endpoint selected || selected.SelectionId != inputId || lineChannels <= 0)
        {
            Inputs.SelectedIndex = -1;
            Note(problem ?? "The selected input is no longer available. Check the connection and run Jack check again.", true);
        }
    }

    private void Help(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            "Use your own test audio. Never record or stream other people.\n\n" +
            "Speaker\nCoilFlip prefers a detected jack. At startup it can also select a single green jack already in input mode. Check your connection and change the selection in the list or Jack check. Select mic jacks manually. Never connect a power amplifier output.\n\n" +
            "Built-in speakers\nAudio output records PC playback. To check for nearby sound, stop playback and try the 5 s test on a listed speaker input. The experimental Realtek option temporarily switches the speaker to input. Stop restores playback if the route is unchanged.\n\n" +
            "Realtek external jacks\nA recording or test switches a supported output to input and stops playback there. Use passive headphones only. It stays an input after Stop. A driver reset may restore playback.\n\n" +
            "Unlimited recording\nRecord directly to WAV files, even when minimized. Allow about 346 MB per hour. A new file starts every 6 hours. Press Esc to stop.\n\n" +
            "Reduce playback\nUse an analog input and playback device together. The reference includes every app playing on that output. Only the reduced result can be saved.\n\n" +
            "Audio output\nSelect a monitor or sound card output. Recording starts on request and captures all apps playing on that output. It excludes room sounds and screen images.\n\n" +
            "Vibration\nConnect an external accelerometer or amplified resistance bridge to an OVB1 board. Select only its COM port. Raw CSV saves all readings. Fan speed shows a single reading on supported AMD graphics cards.\n\n" +
            "Editing\nStop recording, drag across the waveform, then select Play or Save WAV. Try noise reduction if needed. It can weaken mechanical tones.\n\n" +
            "Press Esc to stop. Timed recordings stop when minimized.",
            "CoilFlip", MessageBoxButton.OK, MessageBoxImage.Information);
}
