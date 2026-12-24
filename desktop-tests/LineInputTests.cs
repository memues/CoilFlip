using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OrbitSoundCapture;

/// <summary>Fabricated metadata and audio buffers only. Never accesses Windows endpoints.</summary>
public static class LineInputTests
{
    public static void Run()
    {
        const string line = "{DFF21FE3-F70F-11D0-B917-00A0C9223196}";
        const string hda = @"{1}.HDAUDIO\FUNC_01&VEN_10EC&DEV_0001\TEST";
        static bool Allowed(string? label = "Line In (High Definition Audio Device)", string? desc = "Line In",
            string? model = "High Definition Audio Device", string? controller = hda, string? jack = line,
            int form = 2, DeviceState state = DeviceState.Active, DataFlow flow = DataFlow.Capture) =>
            LineInput.Eligible(flow, state, (uint)form, jack, controller, label, desc, model);

        Check(Allowed(), "active HDA line input");
        Check(Allowed("Hat Girişi (USB Audio Device)", "Hat Girişi", "USB Audio Device",
            @"{1}.USB\VID_1234&PID_5678\TEST"), "Turkish USB line input");
        Check(Allowed("Rear Line-In (Realtek Audio)", "Rear Line-In"), "rear analog jack");
        foreach (string alias in new[] { "Rear Panel Line In", "Arka panel hat girişi", "Line In L/R",
                     "Entrée ligne arrière", "Line-Eingang vorne", "Entrada de línea trasera", "音源輸入", "ライン イン" })
            Check(Allowed($"{alias} (HD Audio)", alias), $"localized physical line name {alias}");
        // A color never establishes direction or overrides the driver's active role.
        foreach (var lineName in new[] { "Line In (Green Jack)", "Green Jack (Line In)", "Rear Green Jack - Line Input",
            "Line In - Green", "Yeşil Jak – Hat Girişi", "Hat Girişi (Yeşil Jak)", "Arka Yeşil Jak (Hat Girişi)",
            "Grüne Buchse (Line-Eingang)", "Prise verte – Entrée ligne", "绿色插孔（线路输入）" })
        {
            string label = $"{lineName} (Realtek Audio)";
            Check(Allowed(label, lineName), $"driver-exposed line jack {lineName}");
            Check(!Allowed(label, lineName, flow: DataFlow.Render), "green output is never an input");
            Check(!Allowed(label, lineName, form: 4), "green microphone form factor");
            Check(!Allowed(label, lineName, jack: "{DFF21BE1-F70F-11D0-B917-00A0C9223196}"), "wrong jack pin");
            Check(!Allowed(label, lineName, controller: @"ROOT\MEDIA\0000"), "green software device");
            Check(!Allowed(label, lineName, state: DeviceState.Unplugged), "inactive green jack");
        }
        foreach (var name in new[] { "Green", "Green Jack", "Yeşil Soket", "Rear Green Jack (Speakers)",
            "Green Jack (Line Out)", "Green Jack (Line In) (Line Out)", "Line In (Green Output)", "Line In (Green / Mic)",
            "Yeşil Jak (Hat Girişi / Mikrofon)", "Hat Girişi (Yeşil Hat Çıkışı)", "Green Jack (Stereo Mix)" })
            Check(!Allowed(name) && !Allowed(desc: name), $"ambiguous or conflicting jack {name}");
        Check(Allowed("2- Line (USB Audio CODEC)", "Line", "USB Audio CODEC",
            @"USB\VID_1234&PID_5678\TEST"), "numbered USB line endpoint");
        Check(Allowed("Line Input 1/2 (Audio Interface)", "Line Input 1/2",
            controller: @"PCI\VEN_1234&DEV_0001\TEST"), "numbered line pair");
        foreach (var localized in new[] { "Ön Hat Girişi", "Line-Eingang", "Entrée ligne", "Entrada de línea",
            "Entrada de linha", "Ingresso linea", "Lijningang", "Linjeingång", "Wejście liniowe",
            "Линейный вход", "Лінійний вхід", "Είσοδος γραμμής", "مدخل الخط", "线路输入", "線路輸入",
            "ライン入力", "라인 입력" })
            Check(Allowed($"{localized} (USB Audio Device)", localized, "USB Audio Device", @"USB\VID_1234&PID_5678\TEST") &&
                Allowed($"{localized} (Realtek Audio)", localized, "Realtek Audio"), $"line alias {localized}");
        Check(!Allowed("Line In (USB Audio Device)", "Line In", "Realtek Audio"),
            "inconsistent USB label on a Realtek HDA controller");
        foreach (var state in new[] { DeviceState.NotPresent, DeviceState.Disabled, DeviceState.Unplugged })
            Check(!Allowed(state: state), "inactive endpoint");
        Check(!Allowed(flow: DataFlow.Render) && !Allowed(flow: DataFlow.All), "wrong direction");
        foreach (int form in new[] { 0, 1, 3, 4, 5, 6, 7, 8, 9, 10, 255 })
            Check(!Allowed(form: form), "non-line form factor");
        Check(!Allowed(jack: null) && !Allowed(jack: "{DFF21BE1-F70F-11D0-B917-00A0C9223196}"), "jack identity");
        Check(!Allowed(controller: null) && !Allowed(controller: @"{1}.ROOT\MEDIA\0000"), "software controller");
        Check(!Allowed(null) && !Allowed(desc: null) && !Allowed(model: null), "incomplete identification");
        Check(!Allowed("Line Internal") && !Allowed("Line In / Auxiliary"), "ambiguous source");
        foreach (string name in new[] { "Microphone", "Mikrofon", "USB Mic", "Line In / MIC", "Kulaklık",
            "Headset", "Stereo Mix", "Stereo Karışımı", "Virtual Audio", "Sanal Ses", "Loopback",
            "Geri Döngü", "What U Hear", "VB-Audio Cable", "VoiceMeeter", "Webcam", "Микрофон",
            "虚拟", "麦克风", "ループバック", "マイク", "마이크", "ميكروفون" })
        {
            Check(!Allowed($"Line In ({name})"), $"unsafe label {name}");
            Check(!Allowed(desc: name) && !Allowed(model: name), $"renamed source {name}");
        }

        var green = new JackInfo(0x00ff00, 1, 1, 0, 0, true, true);
        var blue = green with { ColorRef = 0x0000ff };
        static bool GreenInput(JackInfo[] ports, string alias = "Green Jack", string? suffix = null,
            DeviceState state = DeviceState.Active, DataFlow flow = DataFlow.Capture, int form = 2,
            string? pin = line, string hardware = hda) =>
            LineInput.Eligible(flow, state, form, pin, hardware, alias + (suffix ?? " (Realtek Audio)"),
                alias, "Realtek Audio", () => ports);

        foreach (var alias in new[] { "Green Jack", "Rear Green Port", "Lime Jack", "Yeşil Jak", "Grüne Buchse" })
            Check(GreenInput([green], alias), $"single green hardware pin with alias {alias}");
        Check(!GreenInput([]) && !GreenInput([blue]) && !GreenInput([green, blue]) &&
            !GreenInput([green with { Connected = false }]) && !GreenInput([green with { ColorRef = 0 }]) &&
            !GreenInput([green with { ConnectionType = 5 }]) && !GreenInput([green with { PortConnection = 1 }]),
            "color aliases require a single matching physical jack");
        Check(!GreenInput([green], flow: DataFlow.Render) && !GreenInput([green], form: 4) &&
            !GreenInput([green], state: DeviceState.Disabled) && !GreenInput([green], pin: null) &&
            !GreenInput([green], hardware: @"ROOT\MEDIA\0000"), "topology never overrides role or identity");
        foreach (string suffix in new[] { " (Line Out)", " (Stereo Mix)", " (Microphone)", " (Unknown)" })
            Check(!GreenInput([green], suffix: suffix), $"reject conflicting green label {suffix}");
        var render = JackInspector.Rows("Speakers", null, DeviceState.Active, [green]).Single();
        var missing = JackInspector.Rows("Line In", "blue", DeviceState.NotPresent, [blue with { Connected = false }]).Single();
        Check(render is { ColorName: "Green", Role: "Output", CanUse: false, InputId: null, Status: "Connected" } &&
            missing is { ColorName: "Blue", Role: "Line In", CanUse: false, InputId: null, Status: "Unplugged" } &&
            JackInspector.Report([render, missing]).Summary.Contains("as outputs"), "output-only rear green jack");
        var retasked = JackInspector.Rows("Green Jack", "verified", DeviceState.Active, [green]).Single();
        var front = JackInspector.Rows("Line In", "front", DeviceState.Active,
            [green with { GeoLocation = 2 }]).Single();
        var panel = JackInspector.Rows("Panel", "panel", DeviceState.Active,
            [green with { GeoLocation = 7 }]).Single();
        Check(retasked.RearGreen && panel.RearGreen && !front.RearGreen &&
            JackInspector.Report([render, front]).RearSummary.Contains("only as an output") &&
            JackInspector.Report([render, panel]).RearSummary.Contains("unverified"),
            "a green front input never confirms rear pickup or simultaneous operation");
        var builtIn = green with { PortConnection = 1, ConnectionType = 7, ColorRef = 0 };
        var shared = green with { PortConnection = 2 };
        SpeakerConnection Kind(params JackInfo[] jacks) =>
            SpeakerOutput.Inspect(DeviceState.Active, jacks).Connection;
        Check(Kind() == SpeakerConnection.Unknown && Kind(green) == SpeakerConnection.External &&
            Kind(builtIn) == SpeakerConnection.Integrated && Kind(shared) == SpeakerConnection.Shared &&
            Kind(green, builtIn) == SpeakerConnection.Shared &&
            Kind(green with { PortConnection = 3 }) == SpeakerConnection.Unknown,
            "integrated, shared, external and incomplete speaker metadata");
        var laptop = JackInspector.Report(JackInspector.Rows("Speakers", null, DeviceState.Active, [builtIn]))
            with { Speakers = [SpeakerOutput.Inspect(DeviceState.Active, [builtIn])] };
        Check(laptop.SpeakerSummary.StartsWith("Integrated") && laptop.Ports.Count == 0 &&
            laptop.PreferredGreenId == null && !JackInspector.Rows("Speakers", null, DeviceState.Active, [shared])
                .Any(p => p.RearGreen || p.CanUse), "internal speakers never create an input ID");
        Check(retasked is { CanUse: true, InputId: "verified", Location: "Rear · 3.5 mm" } &&
            JackInspector.Report([render, retasked]).PreferredGreenId == "verified", "active retasked input");
        var defaultReport = JackInspector.Report([missing, retasked]);
        var selected = new Endpoint("verified", "Line In", false);
        var other = new Endpoint("other", "Line In", false);
        Check(defaultReport.PreferredGreen([other, selected]) is { Id: "verified", RequireGreen: true } &&
            defaultReport.PreferredGreen([other]) == null && defaultReport.PreferredGreen([selected, selected]) == null,
            "the preferred input must match exactly once by ID");
        Check(JackInspector.Report([retasked, retasked with { InputId = "other" }]).PreferredGreenId == null,
            "ambiguous green inputs require manual selection");
        foreach (var unknown in new[] { green with { PresenceDetection = null }, green with { PresenceDetection = false },
                     green with { Connected = false }, green with { PortConnection = 2 },
                     green with { ColorRef = 0 }, green with { ConnectionType = 11 }, blue })
            Check(JackInspector.Report(JackInspector.Rows("Green Jack", "verified", DeviceState.Active,
                [unknown])).PreferredGreenId == null, "no inferred preference from a name or incomplete hardware metadata");
        foreach (string controller in new[] { @"HDAUDIO\FUNC_01&VEN_1234&DEV_5678", @"{1}.INTELAUDIO\FUNC_01&VEN_1234",
                     @"PCI\VEN_1234&DEV_5678", @"USB\VID_1234&PID_5678" })
            Check(GreenInput([green], hardware: controller), "vendor-independent green line identity");
        Check(JackInspector.Report([render, missing]).GreenOutputOnly &&
            !JackInspector.Report([retasked, render]).GreenOutputOnly, "output warning distinguishes capture roles");
        foreach (var state in new[] { DeviceState.Unplugged, DeviceState.Disabled, DeviceState.NotPresent })
            Check(JackInspector.Rows("Line In", "id", state, [green]).Single() is { InputId: null, CanUse: false },
                "disabled or missing jacks offer no ID");
        Check(!JackInspector.Rows("Line In", "id", DeviceState.Active, [green with { Connected = false }]).Single().CanUse &&
            JackInspector.Rows("Line In", "id", DeviceState.Active, [green, blue]).All(r => !r.CanUse),
            "unplugged and shared jacks cannot be individually selected");
        Check(JackInspector.Rows("Line In", "id", DeviceState.Active, [green with { PresenceDetection = null }])
            .Single().Status.Contains("plug unknown"), "presence cannot be assumed");
        Check(JackInspector.Rows("Line In", "id", DeviceState.Active, []).Single().ColorName == "Unknown color" &&
            !JackInspector.Rows("HDMI", null, DeviceState.Active, [green with { ConnectionType = 6 }]).Any(),
            "missing or digital jack data cannot imply green");

        CheckRealtekLines();

        float[] interleaved = [1f, -.25f, .5f, -.5f, .125f, -.75f];
        for (int channel = 0; channel < 2; channel++)
        {
            var blocks = new List<float[]>();
            var stream = new LineInput.ChannelStream(new WaveFormatExtensible(48000, 32, 2), channel, blocks.Add);
            stream.Push(MemoryMarshal.AsBytes(interleaved.AsSpan(0, 2)));
            stream.Push(MemoryMarshal.AsBytes(interleaved.AsSpan(2)));
            stream.Finish();
            var expected = interleaved.Where((_, i) => i % 2 == channel);
            Check(blocks.SelectMany(b => b).SequenceEqual(expected), "preserve selected float channel");
            Reject(() => stream.Push(new byte[7]));
        }

        var mono = new List<float[]>();
        var pcm = new LineInput.ChannelStream(new WaveFormat(48000, 16, 1), 0, mono.Add);
        pcm.Push([0x00, 0x40, 0x00, 0xC0]);
        pcm.Finish();
        Check(mono.Single().SequenceEqual(new[] { .5f, -.5f }), "signed mono PCM");
        Reject(() => new LineInput.ChannelStream(new WaveFormat(48000, 16, 1), 1, mono.Add));
        Reject(() => new LineInput.ChannelStream(new WaveFormat(48000, 16, 2), -1, mono.Add));
        Reject(() => new LineInput.ChannelStream(new WaveFormat(48000, 16, 6), 6, mono.Add));
        Reject(() => new LineInput.ChannelStream(new WaveFormat(48000, 16, 65), 0, mono.Add));

        foreach (int channels in new[] { 3, 4, 6, 8, 16, 64 })
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels);
            var data = Enumerable.Repeat(-1f, 8 * channels).ToArray();
            for (int frame = 0; frame < 8; frame++)
            {
                data[frame * channels] = frame / 8f;
                data[frame * channels + 1] = -frame / 8f;
            }
            for (int ch = 0; ch < channels; ch++)
            {
                var values = new List<float>();
                var stream = new LineInput.ChannelStream(format, ch, values.AddRange);
                stream.Push(MemoryMarshal.AsBytes(data.AsSpan(0, 3 * channels)));
                stream.Push(MemoryMarshal.AsBytes(data.AsSpan(3 * channels)));
                stream.Finish();
                Check(values.SequenceEqual(data.Where((_, i) => i % channels == ch)),
                    $"isolate channel {ch} of {channels}");
            }
        }

        // Right channel is silent, left channel has a full-scale alternating pattern.
        var stereo = new short[44100 * 2];
        for (int i = 0; i < stereo.Length; i += 2) stereo[i] = i % 4 == 0 ? short.MaxValue : short.MinValue;
        var converted = new List<float[]>();
        var right = new LineInput.ChannelStream(new WaveFormat(44100, 16, 2), 1, converted.Add);
        for (int i = 0; i < stereo.Length; i += 882)
            right.Push(MemoryMarshal.AsBytes(stereo.AsSpan(i, 882)));
        right.Finish();
        Check(converted.Sum(b => b.Length) == 48000 && converted.All(b => b.All(x => x == 0)),
            "resampling cannot introduce the other channel");
    }

    private static void CheckRealtekLines()
    {
        const string hda = @"{1}.HDAUDIO\FUNC_01&VEN_10EC&DEV_0892&SUBSYS_12345678&REV_1003\TEST";
        const string intel = @"intelaudio\func_01&ven_10ec&dev_0295\test";
        const string line = "{DFF21FE3-F70F-11D0-B917-00A0C9223196}";
        const string adapter = "Realtek(R) Audio";
        var blue = new JackInfo(0x019fff, 1, 1, 0, 0, true, true);
        var green = blue with { ColorRef = 0x00ff00 };
        var endpoint = new Endpoint("rt", "Blue Jack", false);
        var spare = new Endpoint("other", "Other Line In", false);

        static bool Allowed(JackInfo[] ports, string alias = "Blue Jack", string? controller = hda,
            string? desc = null, string model = adapter, string? subtype = line, int form = 2,
            DataFlow flow = DataFlow.Capture, DeviceState state = DeviceState.Active) =>
            LineInput.Eligible(flow, state, form, subtype, controller, $"{alias} ({model})", desc ?? alias, model, () => ports);
        static JackRow Row(JackInfo port, string? controller = hda, string id = "rt",
            DeviceState state = DeviceState.Active) =>
            JackInspector.Rows("Line In", id, state, [port], controller).Single();

        foreach (var (raw, alias) in new (uint, string)[]
        {
            (0x019fff, "Rear Blue Jack"), (0x019fff, "Light Blue"), (0x019fff, "Arka Açık Mavi Jak"),
            (0x111111, "Black Port"), (0x111111, "Arka Siyah Soket"),
            (0x808080, "Front Panel Grey Connector"), (0x808080, "Gri Jak"),
            (0xff8000, "Orange"), (0xff8000, "Ön Turuncu Jak"),
            (0xff80bf, "Pink Jack"), (0xff80bf, "Pembe Soket"),
            (0xffffff, "White Jack"), (0xffffff, "Beyaz")
        })
        {
            var port = blue with { ColorRef = raw };
            Check(Allowed([port], alias, hda) && Allowed([port], alias, intel), $"confirmed Realtek {alias}");
            Check(!Allowed([green], alias) && !Allowed([port, green], alias), $"mismatched or shared {alias}");
        }
        Check(Allowed([blue], desc: "Hat Girişi") && Allowed([blue], "Line In", desc: "Mavi Jak"),
            "line name with a matching jack alias");
        Check(!Allowed([], "Blue Jack") && !Allowed([blue], "Blue Jack", desc: "Orange") &&
            !Allowed([blue], "Blue Jack (Unknown)") && !Allowed([blue], "Blue Jack (Microphone)") &&
            !Allowed([blue], "Blue Jack", desc: "Output") && !Allowed([blue], form: 4) &&
            !Allowed([blue], flow: DataFlow.Render) && !Allowed([blue], subtype: null) &&
            !Allowed([blue], model: "Realtek HDMI Audio") && !Allowed([blue], model: "Realtek USB Audio"),
            "color aliases cannot override identity checks");
        foreach (var controller in new string?[] { null, @"USB\VID_0BDA&PID_1234", @"PCI\VEN_10EC&DEV_0892",
                     @"ROOT\HDAUDIO\FUNC_01&VEN_10EC&DEV_0892", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_08921",
                     @"HDAUDIO\FUNC_01&VEN_10ECF&DEV_0892", @"HDAUDIO\FUNC_01&VEN_8086&DEV_280B" })
            Check(!Allowed([blue], controller: controller) &&
                JackInspector.Report([Row(blue, controller)]).PreferredRealtekLine([endpoint]) == null,
                "only Realtek HDA or Intel Audio line controllers can use the fallback");
        foreach (var port in new[] { blue with { PresenceDetection = null }, blue with { PresenceDetection = false },
                     blue with { Connected = false }, blue with { PortConnection = 1 },
                     blue with { PortConnection = 2 }, blue with { ConnectionType = 11 }, blue with { ConnectionType = 6 } })
            Check(!Allowed([port]) && JackInspector.Report(JackInspector.Rows("Line In", "rt", DeviceState.Active,
                [port], hda)).PreferredRealtekLine([endpoint]) == null, "require a confirmed physical 3.5 mm plug");
        foreach (var state in new[] { DeviceState.Disabled, DeviceState.NotPresent, DeviceState.Unplugged })
            Check(!Allowed([blue], state: state) &&
                JackInspector.Report([Row(blue, state: state)]).PreferredRealtekLine([endpoint]) == null,
                "never choose an inactive Realtek line");
        var report = JackInspector.Report([Row(blue, intel)]);
        Check(report.PreferredRealtekLine([spare, endpoint]) is
                { Id: "rt", RequireGreen: false, RequireRealtekLine: true, OpenDirect: null } &&
            report.PreferredGreen([endpoint]) == null && !endpoint.RequireRealtekLine,
            "one independently verified line gets a fresh check, CLI green is unchanged");
        Check(report.PreferredRealtekLine([spare]) == null &&
            report.PreferredRealtekLine([endpoint, endpoint]) == null &&
            JackInspector.Report([Row(blue), Row(blue, intel, "other")]).PreferredRealtekLine([endpoint, spare]) == null &&
            JackInspector.Report([Row(blue), Row(green, intel, "other")]).PreferredRealtekLine([endpoint, spare]) == null,
            "no fallback for stale, ambiguous or green selections");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected channel rejection.");
    }

    private static void Check(bool valid, string test)
    {
        if (!valid) throw new InvalidOperationException($"Line input test failed ({test}).");
    }
}
