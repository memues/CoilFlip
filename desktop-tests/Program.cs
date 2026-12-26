using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OrbitSoundCapture;

internal static class Program
{
    private static MainWindow window = null!;
    private static T Element<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
    private static Button ButtonOf(string name) => Element<Button>(name);
    private static void Click(string name) => ButtonOf(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException(text);
        Console.WriteLine("PASS  " + text);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--simulate-audio"]) return AudioSimulation.Run(null);
        if (args is ["--simulate-audio", var csv]) return AudioSimulation.Run(csv);
        if (args is ["--live-output-test", var label]) return RenderTest.Run(label);
        if (args is ["--inspect-analog"])
        {
            var scan = AnalogJacks.Inspect();
            Console.WriteLine("Read-only analog scan (no capture) · " + scan.Status);
            foreach (var input in scan.Devices.Where(d => !d.TemporarySpeaker))
                Console.WriteLine($"{input.Label} · {(input.InInputMode ? "Input mode" : "Output → Input")} · " +
                    (input.PlugNotDetected ? "Check connection" : input.ManualOnly ? "Plug unknown" : "Plug detected"));
            if (Environment.Is64BitProcess)
            {
                using var codec = new RealtekCodec();
                var layout = codec.Inspect();
                foreach (var pin in layout.Pins)
                {
                    var jack = codec.Jack(pin);
                    if (!AnalogJacks.External(jack.Config)) continue;
                    var sense = jack.ManualOnly ? "unknown" : $"{codec.Get(pin, 0xf09):x8}";
                    Console.WriteLine($"Pin {pin:x2} · {jack.Endpoint().Label} · config {jack.Config:x8} · " +
                        $"caps {codec.Parameter(pin, 12):x8} · direction {codec.Get(pin, 0xf07):x2} · sense {sense}");
                    if (jack.WithPlugStatus(codec) is { PlugNotDetected: true } manual && manual.Available(codec))
                    {
                        var route = new RealtekRouting(codec, layout, manual);
                        try { route.Prepare(); Console.WriteLine("  Idle recording path verified. No hardware changes."); }
                        catch (InvalidOperationException ex) { Console.WriteLine("  " + ex.Message); }
                    }
                }
            }
            return 0;
        }
        ConverterTests.Run();
        LineInputTests.Run();
        AnalogInputTests.Run();
        AutoChannelTests.Run();
        RealtekFilterTests.Run();
        RealtekLayoutTests.Run();
        RealtekRoutingTests.Run();
        Check(true, "Realtek device matching, codec layouts, stream selection and isolation");
        RearGreenTests.Run();
        Check(true, "automatic channel selection and resampling");
        Check(true, "synthetic audio conversions");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr-TR");
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Check(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" && $"{1.5:F1}" == "1.5",
            "English UI and decimal separator on a Turkish system");
        app.InitializeComponent();
        window = new MainWindow(() => JackInspector.Report([]), () => [], _ => throw new InvalidOperationException());
        app.MainWindow = window;
        app.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                new WindowInteropHelper(window).EnsureHandle();
                Check(window.Title == "CoilFlip", "application name");
                Check(ButtonOf("Example").Content is "Open sample" && ButtonOf("Record").Content is "Start recording"
                    && ButtonOf("Save").Content is "Save WAV" && ButtonOf("BroadcastButton").Content is "Live stream",
                    "English recording, sample and streaming controls");
                Check(Element<TextBlock>("PersonalUse").Text == "Use your own test audio." &&
                    ButtonOf("JackHelp") is { Visibility: Visibility.Visible, Content: "Jack check", IsEnabled: true },
                    "privacy reminder and jack check");
                Check(!ButtonOf("Save").IsEnabled && !ButtonOf("Stop").IsEnabled, "silent launch");
                Check(Element<RadioButton>("Headphones").IsChecked == true, "passive headphone panel is initial source");
                Check(Element<ComboBox>("Inputs").SelectedIndex < 0 && !ButtonOf("Record").IsEnabled &&
                    !ButtonOf("Pause").IsEnabled, "no capture or automatic fallback without a verified green input");
                Check(Element<ComboBox>("LineChannel").SelectedItem is "Auto", "auto channel");
                var volume = Element<Slider>("Volume");
                var gain = Element<Slider>("Gain");
                Check(volume.Value == volume.Maximum && volume.Value == 100 &&
                    Element<TextBlock>("VolumeValue").Text == "100%", "playback volume starts at 100%");
                Check(gain.Value == gain.Maximum && gain.Value == 60 &&
                    Element<TextBlock>("GainValue").Text == "+60 dB", "post-recording gain starts at +60 dB");
                Check(!ButtonOf("Compare").IsEnabled, "stereo test needs an explicit endpoint");
                window.ConfigureChannels(1);
                var channel = Element<ComboBox>("LineChannel");
                Check(channel.SelectedIndex == 0 && !channel.IsEnabled && channel.Items.Count == 1, "automatic mono routing");
                window.ConfigureChannels(6);
                Check(channel.IsEnabled && channel.Items.Count == 7 && channel.SelectedItem is "Auto" &&
                    channel.Items[6] is "Channel 6", "auto and all channels on multichannel inputs");
                window.ConfigureChannels(64);
                Check(channel.Items[64] is "Channel 64", "all 64 supported channels");
                window.ConfigureChannels(0);
                var unlimited = Element<CheckBox>("Unlimited");
                Check(unlimited.IsChecked == false && MainWindow.LongClock(127L * 3600 * 48000) == "127:00:00",
                    "unlimited is opt-in, long duration display");
                unlimited.IsChecked = true;
                Check(!ButtonOf("Record").IsEnabled && Element<TextBlock>("Selection").Text.Contains("Unlimited"),
                    "unlimited still needs explicit input");
                unlimited.IsChecked = false;
                var comparison = new ChannelCheck(new Endpoint("test", "Line In", false));
                new WindowInteropHelper(comparison).EnsureHandle();
                Check(((Button)comparison.FindName("Start")).Content.ToString() == "Start", "idle stereo dialog");
                if (args.Length == 1) RenderDialog(comparison, args[0], "channels");
                float[] quiet = new float[10 * Sound.Rate], signal = new float[10 * Sound.Rate];
                for (int i = 7 * Sound.Rate; i < signal.Length; i++)
                    signal[i] = (float)(0.01 * Math.Sin(Math.Tau * 440 * i / Sound.Rate));
                comparison.ShowComparison(quiet, signal);
                Check(comparison.UseChannel is { Content: "Use Right", IsEnabled: true } && comparison.SelectedChannel == null,
                    "a recommended input needs explicit confirmation");
                comparison.ShowComparison(quiet, quiet);
                Check(!comparison.UseChannel.IsEnabled && comparison.SelectedChannel == null, "no silent channel recommendation");
                comparison.ShowComparison(signal, quiet, "Interrupted");
                Check(!comparison.UseChannel.IsEnabled, "no interrupted channel recommendation");
                comparison.Close();
                Check(!ButtonOf("Music").IsEnabled, "music test requires a selected line input");
                var probe = new MusicCheck(new Endpoint("input", "Line In", false),
                    new Endpoint("output", "Test", false), LineInput.AutoChannel, (float)volume.Value / 100);
                new WindowInteropHelper(probe).EnsureHandle();
                Check(!probe.Completed && ((Button)probe.FindName("Start")).IsEnabled, "music test starts only on request");
                Check(((Button)probe.FindName("Start")).Content is "Start music test", "English music test");
                if (args.Length == 1) RenderDialog(probe, args[0], "music");
                probe.Close();
                Check(!ButtonOf("ReduceButton").IsEnabled, "no live reduction without a selected Line In");
                var reduce = new ReduceWindow(new Endpoint("input", "Line In · Blue", false),
                    new Endpoint("output", "Headphones · Green", false), LineInput.AutoChannel, (float)volume.Value / 100);
                new WindowInteropHelper(reduce).EnsureHandle();
                Check(reduce.Gain.Value == gain.Value && reduce.GainText.Text == "+60 dB",
                    "reduction dialog starts at maximum post-recording gain");
                Check(reduce.Start.IsEnabled && reduce.Status.Text == "Ready" && !reduce.Play.IsEnabled &&
                    !reduce.Save.IsEnabled && reduce.Duration.SelectedItem is "10 seconds", "idle reduction dialog");
                if (args.Length == 1) RenderDialog(reduce, args[0], "reduce");
                float[] rejected = [.3f, .4f];
                reduce.ShowReduction(rejected, false, "No match");
                Check(!reduce.Play.IsEnabled && !reduce.Save.IsEnabled && rejected.All(x => x == 0), "no unfiltered export");
                float[] accepted = [.5f, .2f];
                reduce.ShowReduction(accepted, true, "Reduced");
                Check(reduce.Play.IsEnabled && reduce.Save.IsEnabled && !reduce.Start.IsEnabled, "processed preview and export");
                reduce.Close();
                Check(accepted.All(x => x == 0), "close clears processed audio");
                var frame = new DuplexCapture.FrameBuffer(3);
                float[] block = [3, 4];
                frame.Append([1, 2]);
                frame.Append(block);
                Check(frame.Count == 3 && frame.Samples.SequenceEqual(new float[] { 1, 2, 3 }) && block.All(x => x == 0),
                    "duplex buffers stop at the requested duration");
                try
                {
                    DuplexCapture.RunAsync(new Endpoint("in", "Line In", false), new Endpoint("out", "Output", false),
                        0, 4, null, new CancellationToken(true)).GetAwaiter().GetResult();
                    throw new Exception("Expected cancellation.");
                }
                catch (OperationCanceledException) { Check(true, "cancel before device access"); }
                Check(!ButtonOf("BroadcastButton").IsEnabled, "no broadcast without an explicit input");
                var streaming = new StreamingWindow(new Endpoint("test", "Line In", false), 0);
                new WindowInteropHelper(streaming).EnsureHandle();
                Check(!((Button)streaming.FindName("Start")).IsEnabled, "streaming requires a destination");
                Check(((Button)streaming.FindName("Start")).Content is "Start streaming", "English streaming dialog");
                if (args.Length == 1) RenderDialog(streaming, args[0], "streaming");
                streaming.Close();
                CheckJackDialog(args);
                CheckGreenDefault(args);
                CheckRealtekDefault();
                CheckAnalogSelection();
                CheckStartupJack(args);
                RecordingFlowTests.Run();
                CheckPanelAndSpeakerChoices(args);
                Element<RadioButton>("Vibration").IsChecked = true;
                Check(Element<ComboBox>("Inputs").SelectedIndex < 0 && !ButtonOf("Record").IsEnabled,
                    "no automatic serial access");
                Check(Element<TextBlock>("PortHint").Visibility == Visibility.Visible, "serial port prompt");
                Check(Element<TextBlock>("Selection").Text.StartsWith("4 kHz"), "raw sensor resolution");
                if (args.Length == 1) AnonymizeOutput();
                if (args.Length == 1) Render(Path.Combine(args[0], "hardware.png"));
                Element<RadioButton>("SystemSound").IsChecked = true;
                Check(Element<TextBlock>("Selection").Text.StartsWith("48 kHz"), "audio output resolution");
                Element<RadioButton>("Headphones").IsChecked = true;
                if (args.Length == 1) AnonymizeOutput();
                Click("Example");
                Check(Element<StackPanel>("BoostControls").Visibility == Visibility.Collapsed, "demo bypasses line input gain");
                Check(ButtonOf("Raw").Visibility == Visibility.Collapsed, "no ADC data for a demo");
                Check(ButtonOf("Save").IsEnabled && ButtonOf("SelectAll").IsEnabled, "example loaded");
                typeof(MainWindow).GetMethod("SelectRange", BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(window, [.25, .75]);
                Check(Element<TextBlock>("Selection").Text.StartsWith("00:02.0"), "selection timing");
                Click("SelectAll");
                Check(Element<TextBlock>("Selection").Text.StartsWith("00:00.0"), "selection reset");
                Element<Slider>("Strength").Value = 40;
                if (args.Length == 1) Render(Path.Combine(args[0], "sample.png"));
                Click("ClearTake");
                Check(!ButtonOf("Save").IsEnabled, "clear take");
                Check(volume.Value == 100 && gain.Value == 60, "clearing a sample keeps the maximum defaults");
                volume.Value = 28;
                gain.Value = 12;
                Click("Example");
                Click("ClearTake");
                Check(volume.Value == 28 && Element<TextBlock>("VolumeValue").Text == "28%" &&
                    gain.Value == 12 && Element<TextBlock>("GainValue").Text == "+12 dB",
                    "manual playback and gain settings survive loading and clearing a take");
                gain.Value = 0;
                Check(Element<TextBlock>("GainValue").Text == "0 dB", "unboosted output remains selectable");
                window.SelectCheckedLineIn("missing");
                Check(Element<ComboBox>("Inputs").SelectedIndex < 0 && !ButtonOf("Record").IsEnabled &&
                    !ButtonOf("Stop").IsEnabled, "stale jack selection never falls back or records");
                window.Close();
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static void CheckRealtekDefault()
    {
        var original = window;
        var blue = new JackInfo(0x019fff, 1, 1, 0, 0, true, true);
        const string hardware = @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887\TEST";
        Endpoint[] inputs = [];
        Endpoint[] direct = [];
        var report = JackInspector.Report([]);
        window = new MainWindow(() => report, () => inputs, _ => ("48 kHz · 2 ch · 16-bit", 2), () => direct);
        new WindowInteropHelper(window).EnsureHandle();
        var box = Element<ComboBox>("Inputs");
        Check(box.SelectedIndex < 0, "no Realtek fallback until a plug is confirmed");
        report = JackInspector.Report(JackInspector.Rows("Blue Jack", "blue",
            NAudio.CoreAudioApi.DeviceState.Active, [blue], hardware));
        inputs = [new("blue", "Blue Jack", false)];
        window.RefreshConnectedInputs();
        Check(box.SelectedItem is Endpoint { RequireRealtekLine: true, Id: "blue" } &&
            ButtonOf("Record").IsEnabled && !ButtonOf("Stop").IsEnabled, "Realtek Windows Line In selected while idle");
        Click("Refresh");
        Check(box.SelectedItem is Endpoint { RequireRealtekLine: true }, "manual refresh preserves line checks");
        var front = blue with { GeoLocation = 2 };
        report = JackInspector.Report(report.Ports.Concat(JackInspector.Rows("Front panel", "front",
            NAudio.CoreAudioApi.DeviceState.Active, [front], hardware)));
        inputs = [inputs[0], new("front", "Front panel", false)];
        window.RefreshConnectedInputs();
        Check(box.SelectedItem is Endpoint { RequireRealtekLine: true, Id: "front" } && !ButtonOf("Stop").IsEnabled,
            "one newly connected Windows front input wins with a rear input still connected");
        Click("Refresh");
        Check(box.SelectedItem is Endpoint { RequireRealtekLine: true, Id: "front" },
            "front line selection remains verified across refresh");
        report = JackInspector.Report([]);
        window.RefreshConnectedInputs();
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "loss of Realtek plug evidence clears selection");
        direct = [RearGreenTests.Front];
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, RearGreenTests.Front) && !ButtonOf("BroadcastButton").IsEnabled,
            "new Realtek output takes priority and is local only");
        window.Close();
        window = original;
    }

    private static void CheckAnalogSelection()
    {
        var original = window;
        int opens = 0;
        IDirectLine UnexpectedOpen()
        {
            Interlocked.Increment(ref opens);
            throw new InvalidOperationException("Selection must not activate a jack.");
        }
        var rear = RearGreenTests.Rear with { OpenDirect = UnexpectedOpen };
        var front = RearGreenTests.Front with { OpenDirect = UnexpectedOpen };
        Endpoint[] plugged = [rear];
        window = new MainWindow(() => JackInspector.Report([]), () => [], LineInput.Describe, () => plugged);
        new WindowInteropHelper(window).EnsureHandle();
        var box = Element<ComboBox>("Inputs");
        var channels = Element<ComboBox>("LineChannel");
        Check(box.Items.Count == 1 && Equals(box.SelectedItem, rear) && ButtonOf("Record").IsEnabled &&
            ButtonOf("Compare").IsEnabled && !ButtonOf("BroadcastButton").IsEnabled &&
            !ButtonOf("Stop").IsEnabled && !ButtonOf("Save").IsEnabled && opens == 0,
            "connected rear jack selected on launch with no capture or streaming");
        Check(channels.IsEnabled && channels.SelectedItem is "Auto" &&
            channels.Items.Cast<string>().SequenceEqual(["Auto", "Left", "Right"]), "direct stereo channels");
        plugged = [rear, front];
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, front) && !ButtonOf("BroadcastButton").IsEnabled &&
            !ButtonOf("Stop").IsEnabled, "new front jack wins while idle");
        box.SelectedItem = rear;
        Click("Refresh");
        Check(Equals(box.SelectedItem, rear), "manual refresh retains a selected jack");
        plugged = [front];
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, front), "unplugging the selected jack leaves the connected input");
        plugged = [];
        window.RefreshConnectedInputs();
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "unplugging both clears selection");
        plugged = [front, rear];
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, front), "first detected jack wins simultaneous connections");
        plugged = [rear];
        Click("Refresh");
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled && opens == 0,
            "manual refresh never substitutes a disconnected input or starts capture");
        window.Close();
        window = original;
    }

    private static void CheckStartupJack(string[] args)
    {
        var original = window;
        int opens = 0;
        IDirectLine UnexpectedOpen()
        {
            opens++;
            throw new InvalidOperationException("Choosing an input must not access audio.");
        }
        var front = new Endpoint("front/check-plug", "Front green · Realtek ALC897", false)
        {
            OpenDirect = UnexpectedOpen, InInputMode = true, PlugNotDetected = true, ManualOnly = true
        };
        var rear = front with { Id = "rear/check-plug", Label = "Rear green · Realtek ALC897", InInputMode = false };
        var sensed = rear with { Id = "rear", ManualOnly = false, PlugNotDetected = false };
        var report = JackInspector.Report([]);
        Endpoint[] direct = [rear, front];
        window = new MainWindow(() => report, () => [], LineInput.Describe, () => direct);
        new WindowInteropHelper(window).EnsureHandle();
        var box = Element<ComboBox>("Inputs");
        Check(Equals(box.SelectedItem, front) && box.IsEnabled && box.Items.Count == 2 &&
            ButtonOf("Record").IsEnabled && ButtonOf("Pause").IsEnabled && !ButtonOf("Stop").IsEnabled &&
            Element<TextBlock>("Message").Text.Contains("Auto-selected") && opens == 0,
            "startup selects the sole green input regardless of list order, without capture");
        Check(!ButtonOf("BroadcastButton").IsEnabled && !ButtonOf("Music").IsEnabled &&
            Element<CheckBox>("Unlimited").Visibility == Visibility.Collapsed &&
            box.SelectedItem is Endpoint { PlugNotDetected: true, ManualOnly: true },
            "preselection preserves the confirmation and local recording limits");
        if (args.Length == 1)
        {
            AnonymizeOutput();
            Render(Path.Combine(args[0], "startup.png"));
        }
        var dialog = new JackWindow(() => report, () => (direct, ""));
        new WindowInteropHelper(dialog).EnsureHandle();
        dialog.HighlightInput(front.SelectionId);
        Check(dialog.Ports.SelectedIndex == 1 && dialog.UseLineIn.IsEnabled, "Jack check mirrors the selected input by ID");
        dialog.HighlightInput("removed");
        Check(dialog.Ports.SelectedIndex < 0 && !dialog.UseLineIn.IsEnabled, "stale choice never highlights a different jack");
        dialog.Close();
        box.SelectedItem = rear;
        Click("Refresh");
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, rear) && opens == 0, "changing the startup choice survives manual and automatic refresh");
        direct = [front];
        window.RefreshConnectedInputs();
        Click("Refresh");
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled,
            "startup suggestion cannot substitute for a removed manual choice");
        window.Close();
        Check(MainWindow.StartupJack([rear, front with { TemporarySpeaker = true }], report) == null &&
            MainWindow.StartupJack([front, rear with { InInputMode = true }], report) == null &&
            MainWindow.StartupJack([rear], report) == null && MainWindow.StartupJack([front], null) == null,
            "ambiguous, built-in, output-only and unverifiable startup candidates stay unselected");
        direct = [front, sensed];
        window = new MainWindow(() => report, () => [], LineInput.Describe, () => direct);
        new WindowInteropHelper(window).EnsureHandle();
        Check(Equals(Element<ComboBox>("Inputs").SelectedItem, sensed), "detected jack wins over an unconfirmed input");
        window.Close();
        var line = new Endpoint("verified", "Line In", false);
        report = JackInspector.Report(JackInspector.Rows("Line In", line.Id, NAudio.CoreAudioApi.DeviceState.Active,
            [new JackInfo(0x00ff00, 1, 1, 0, 0, true, true)]));
        window = new MainWindow(() => report, () => [line], _ => ("Stereo", 2), () => [front]);
        new WindowInteropHelper(window).EnsureHandle();
        Check(Element<ComboBox>("Inputs").SelectedItem is Endpoint { Id: "verified", RequireGreen: true } &&
            MainWindow.StartupJack([front], report) == null && opens == 0,
            "verified Windows line wins over an unconfirmed input");
        window.Close();
        window = original;
    }

    private static void CheckPanelAndSpeakerChoices(string[] args)
    {
        var original = window;
        const string hda = @"{1}.HDAUDIO\FUNC_01&VEN_10EC&DEV_0295&SUBSYS_12345678&REV_1011\4&123&0&0001";
        var filter = new RealtekFilter(@"\\?\hdaudio#func_01&ven_10ec&dev_0295&subsys_12345678&rev_1011#4&123&0&0001#{demo}",
            0x10ec0295, 0x12345678, 0x1011);
        var speaker = new SpeakerOutput(NAudio.CoreAudioApi.DeviceState.Active, SpeakerConnection.Integrated,
            "test-speaker", "Laptop speakers") { Controller = hda };
        Check(AnalogJacks.MatchesSpeaker(filter, [speaker]) &&
            !AnalogJacks.MatchesSpeaker(filter, [speaker, speaker]) &&
            !AnalogJacks.MatchesSpeaker(filter, [speaker with { Controller = hda + "2" }]) &&
            !AnalogJacks.MatchesSpeaker(filter, [speaker with { Connection = SpeakerConnection.Shared }]),
            "integrated speakers match a unique controller instance");
        var fixedPin = new RealtekJack(filter, 0, 1, 0x14, 0x90170110, true, true).Endpoint();
        var front = new RealtekJack(filter, 0, 1, 0x1b, 0x02214120, true).Endpoint();
        var port = new JackInfo(0xff66bb, 1, 2, 0, 0, true, true);
        var mic = new AnalogInput("Mic jack", port, hda, new Guid("DFF21BE1-F70F-11D0-B917-00A0C9223196"));
        var aux = new AnalogInput("Analog in", port, hda, new Guid("DFF21FE1-F70F-11D0-B917-00A0C9223196"));
        var micRow = JackInspector.AdditionalRow("front", "Front panel microphone", mic);
        var micInput = LineInput.AdditionalEndpoint("front", "Front panel microphone", mic);
        var auxInput = LineInput.AdditionalEndpoint("front", "Front panel auxiliary input", aux);
        Endpoint[] inputs = [micInput];
        Endpoint[] direct = [front, fixedPin];
        var report = JackInspector.Report([micRow]) with { Speakers = [speaker] };
        window = new MainWindow(() => report, () => inputs, d => d.Analog?.IsMicrophone == true ?
            ("Mono", 1) : ("Stereo", 2), () => direct);
        new WindowInteropHelper(window).EnsureHandle();
        var box = Element<ComboBox>("Inputs");
        Check(box.Items.Count == 3 && box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled,
            "no automatic selection for unsensed front, built-in speaker or mic");
        window.RefreshConnectedInputs();
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "manual sources remain idle on refresh");
        window.SelectCheckedLineIn(micInput.SelectionId);
        Check(Equals(box.SelectedItem, micInput) && ButtonOf("Record").IsEnabled &&
            !ButtonOf("BroadcastButton").IsEnabled && !ButtonOf("Compare").IsEnabled &&
            Element<TextBlock>("InputHint").Text.Contains("mic"), "external microphone explicitly selected and identified");
        inputs = [auxInput];
        report = JackInspector.Report([JackInspector.AdditionalRow("front", "Front AUX", aux)]) with { Speakers = [speaker] };
        Click("Refresh");
        Check(box.SelectedIndex < 0, "same ID with changed pin cannot silently replace the microphone");
        window.SelectCheckedLineIn(micInput.SelectionId);
        Check(box.SelectedIndex < 0, "stale selection from Jack check rejected");
        Click("Refresh");
        Check(Equals(box.SelectedItem, auxInput) && !ButtonOf("BroadcastButton").IsEnabled,
            "confirmed front auxiliary input can be preferred");
        window.SelectCheckedLineIn(front.SelectionId);
        Check(Equals(box.SelectedItem, front) && ButtonOf("Record").IsEnabled &&
            Element<TextBlock>("InputHint").Text.Contains("Plug unknown"), "unsensed front selectable by hand");
        Element<CheckBox>("Unlimited").IsChecked = true;
        window.SelectCheckedLineIn(fixedPin.SelectionId);
        Check(Equals(box.SelectedItem, fixedPin) && !ButtonOf("BroadcastButton").IsEnabled &&
            !ButtonOf("Compare").IsEnabled && !ButtonOf("Music").IsEnabled && !ButtonOf("ReduceButton").IsEnabled &&
            ButtonOf("Record").Content is "Start recording" && ButtonOf("Pause").IsEnabled &&
            Element<CheckBox>("Unlimited").Visibility == Visibility.Collapsed && !ButtonOf("Stop").IsEnabled,
            "built-in experiment stays idle, time limited, local and separate from playback");
        if (args.Length == 1)
        {
            AnonymizeOutput();
            Render(Path.Combine(args[0], "speaker-experiment.png"));
        }
        var dialog = new JackWindow(() => report, () => (direct, ""));
        new WindowInteropHelper(dialog).EnsureHandle();
        Check(dialog.Ports.Items.Count == 3 && dialog.UsePlayback.Visibility == Visibility.Visible &&
            dialog.SpeakerNote.Text.Contains("temporary") && dialog.Ports.SelectedIndex < 0,
            "physical speaker pickup and PC playback have separate explicit controls");
        if (args.Length == 1) RenderDialog(dialog, args[0], "front-panel");
        dialog.Close();
        var manualFront = new Endpoint("front-check", "Front green · Realtek ALC897", false)
        {
            PlugNotDetected = true, ManualOnly = true, OpenDirect = () => throw new Exception("Opened during selection")
        };
        direct = [manualFront, manualFront with { Id = "rear-check", Label = "Rear green · Realtek ALC897" }];
        inputs = [];
        report = JackInspector.Report([]);
        window.RefreshConnectedInputs();
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "no automatic capture for missing plug signals");
        window.SelectCheckedLineIn(manualFront.Id);
        Check(Equals(box.SelectedItem, manualFront) && ButtonOf("Pause").IsEnabled && ButtonOf("Record").IsEnabled &&
            !ButtonOf("Compare").IsEnabled && !ButtonOf("Music").IsEnabled && !ButtonOf("BroadcastButton").IsEnabled &&
            !ButtonOf("ReduceButton").IsEnabled && Element<CheckBox>("Unlimited").Visibility == Visibility.Collapsed,
            "confirmed jack selection offers bounded recording and a 5 s test only");
        Check(Element<TextBlock>("InputHint").Text.StartsWith("Check the connection"), "unconfirmed output offers manual switching");
        var switched = manualFront with { InInputMode = true };
        Check(!MainWindow.SameJackStates(direct, [switched, direct[1]]) &&
            MainWindow.SameJackStates(direct, [manualFront with { }, direct[1]]),
            "polling catches direction changes on the same jack");
        direct[0] = switched;
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, switched) && Element<TextBlock>("InputHint").Text.StartsWith("Input mode · Check")
            && !ButtonOf("Stop").IsEnabled, "input mode preserves manual selection without claiming plug presence");
        var check = new JackWindow(() => report, () => (direct, ""));
        new WindowInteropHelper(check).EnsureHandle();
        Check(check.Ports.Items.Count == 2 && check.RealtekNote.Text.Contains("Input mode") &&
            check.Ports.Items[0] is JackRow { Role: "Input mode", Status: "Check connection" } &&
            check.Ports.Items[1] is JackRow { Role: "Output → Input", Status: "Check connection" } &&
            !check.UseLineIn.IsEnabled, "manual rows distinguish input mode and a switchable output");
        check.HighlightInput(switched.SelectionId);
        Check(check.UseLineIn.IsEnabled && check.SelectionHint.Text.Contains("confirmation"),
            "manual jack check explains confirmation");
        if (args.Length == 1) RenderDialog(check, args[0], "check-plug");
        check.Close();
        direct[0] = switched with { Id = "front", ManualOnly = false, PlugNotDetected = false };
        window.RefreshConnectedInputs();
        Check(Equals(box.SelectedItem, direct[0]) && Element<TextBlock>("InputHint").Text.Contains("Plug detected"),
            "sensor confirmation replaces the manual status");
        var sensed = new JackWindow(() => report, () => (direct, ""));
        Check(sensed.Ports.Items[0] is JackRow { Role: "Input mode", Status: "Plug detected", ConfirmConnection: false },
            "jack check reports a confirmed plug separately from direction");
        sensed.Close();
        report = report with { Speakers = [speaker] };
        window.SelectCheckedPlayback("removed");
        Check(Element<RadioButton>("Headphones").IsChecked == true, "stale playback shortcut cannot switch modes");
        window.SelectCheckedPlayback("test-speaker");
        Check(Element<RadioButton>("SystemSound").IsChecked == true && box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled,
            "missing output cannot be replaced by Windows default playback");
        window.Close();
        window = original;
    }

    private static void CheckGreenDefault(string[] args)
    {
        var original = window;
        var green = new JackInfo(0x00ff00, 1, 1, 0, 0, true, true);
        var blue = green with { ColorRef = 0x0000ff };
        var active = NAudio.CoreAudioApi.DeviceState.Active;
        JackRow Port(string id, JackInfo jack) => JackInspector.Rows("Line In", id, active, [jack]).Single();
        var report = JackInspector.Report([Port("blue", blue), Port("green", green)]);
        Endpoint[] inputs = [new("blue", "Line In · Blue", false), new("green", "Line In · Green", false)];
        window = new MainWindow(() => report, () => inputs, _ => ("48 kHz · 2 ch · 24-bit", 2));
        new WindowInteropHelper(window).EnsureHandle();
        var box = Element<ComboBox>("Inputs");
        Check(box.SelectedItem is Endpoint { Id: "green", RequireGreen: true } &&
            ButtonOf("Record").IsEnabled && !ButtonOf("Stop").IsEnabled &&
            !ButtonOf("Save").IsEnabled && Element<TextBlock>("InputHint").Text.Contains("selected by default"),
            "green preselection is visible and idle");
        if (args.Length == 1)
        {
            AnonymizeOutput();
            Render(Path.Combine(args[0], "line.png"));
        }
        box.SelectedIndex = 0;
        Click("Refresh");
        Check(box.SelectedItem is Endpoint { Id: "blue" }, "refresh respects the chosen blue input");
        inputs = [inputs[1]];
        Click("Refresh");
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "a removed manual choice never silently changes");
        Click("Refresh");
        Check(box.SelectedItem is Endpoint { Id: "green", RequireGreen: true }, "refresh can find a new green input");
        report = JackInspector.Report([Port("green", blue)]);
        Click("Refresh");
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled, "same ID with a changed jack loses preference");
        report = JackInspector.Report([Port("green", green), Port("second", green)]);
        Click("Refresh");
        Check(box.SelectedIndex < 0, "two green ports require a choice");
        inputs = [];
        report = JackInspector.Report(JackInspector.Rows("Speakers", null, active, [green]));
        Click("Refresh");
        Check(box.SelectedIndex < 0 && !ButtonOf("Record").IsEnabled &&
            Element<TextBlock>("InputHint").Text.Contains("playback only"), "output-only jack warning");
        window.Close();
        window = original;
    }

    private static void CheckJackDialog(string[] args)
    {
        var green = new JackInfo(0x00ff00, 1, 1, 0, 0, true, true);
        var sample = JackInspector.Report([
            .. JackInspector.Rows("Speakers", null, NAudio.CoreAudioApi.DeviceState.Active, [green]),
            .. JackInspector.Rows("Line In", "demo", NAudio.CoreAudioApi.DeviceState.Active,
                [green with { ColorRef = 0x5499ff }])
        ]);
        var dialog = new JackWindow(sample with
        {
            Speakers = [new SpeakerOutput(NAudio.CoreAudioApi.DeviceState.Active, SpeakerConnection.Integrated)]
        });
        new WindowInteropHelper(dialog).EnsureHandle();
        Check(dialog.SpeakerNote.Text.StartsWith("Integrated") && dialog.RearNote.Text.Contains("only as an output"),
            "rear and integrated speaker status shown separately");
        Check(!dialog.UseLineIn.IsEnabled && dialog.Ports.SelectedIndex == -1, "no implicit jack selection");
        dialog.Ports.SelectedIndex = 0;
        Check(!dialog.UseLineIn.IsEnabled, "a connected output remains unavailable");
        dialog.Ports.SelectedIndex = 1;
        Check(dialog.UseLineIn.IsEnabled && dialog.SelectedInputId == null, "an input still needs confirmation");
        if (args.Length == 1) RenderDialog(dialog, args[0], "jacks");
        dialog.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!dialog.UseLineIn.IsEnabled && dialog.Ports.SelectedIndex == -1, "refresh clears a stale jack");
        dialog.Close();
        var empty = new JackWindow(JackInspector.Report([]));
        new WindowInteropHelper(empty).EnsureHandle();
        Check(empty.EmptyState.Visibility == Visibility.Visible && !empty.UseLineIn.IsEnabled, "empty jack list");
        empty.Close();
    }

    private static void AnonymizeOutput()
    {
        // Documentation screenshots must not contain the machine's device names.
        var outputs = Element<ComboBox>("Speakers");
        outputs.Items.Clear();
        outputs.Items.Add(new Endpoint("example", "Monitor · HDMI", true));
        outputs.SelectedIndex = 0;
    }

    private static void RenderDialog(Window dialog, string folder, string name)
    {
        var panel = (FrameworkElement)dialog.Content;
        int width = (int)dialog.Width - 16;
        panel.Measure(new Size(width, double.PositiveInfinity));
        int height = dialog.SizeToContent == SizeToContent.Height
            ? (int)Math.Ceiling(panel.DesiredSize.Height) : (int)dialog.Height - 39;
        Render(Path.Combine(folder, name + ".png"), panel, width, height, dialog.Background);
    }

    private static void Render(string path, FrameworkElement? panel = null, int w = 1044, int h = 785, Brush? background = null)
    {
        panel ??= (FrameworkElement)window.Content;
        panel.Measure(new Size(w,h));
        panel.Arrange(new Rect(0,0,w,h));
        panel.UpdateLayout();
        var target = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        if (background != null)
        {
            var surface = new DrawingVisual();
            using (var drawing = surface.RenderOpen())
                drawing.DrawRectangle(background, null, new Rect(0, 0, w, h));
            target.Render(surface);
        }
        target.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
