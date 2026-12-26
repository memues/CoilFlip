using NAudio.CoreAudioApi;
using OrbitSoundCapture;

// Synthetic MMDevice property sets only. These are capability combinations,
// not vendor model numbers or evidence that a physical device produces audio.
internal static class EndpointSimulation
{
    private const string Blocked = "Rejected";
    private const string EndpointId = "simulated-endpoint";
    private static string Pin(int kind) => $"DFF2{kind:X4}-F70F-11D0-B917-00A0C9223196";

    private sealed record Bus(string Family, string Controller, bool StandardLine, bool ExtraInputs);
    private static readonly Bus[] Buses =
    [
        new("Realtek HDA", @"{1}.HDAUDIO\FUNC_01&VEN_10EC&DEV_1234\SIM", true, true),
        new("Other HDA", @"HDAUDIO\FUNC_01&VEN_111D&DEV_1234\SIM", true, true),
        new("Intel Audio", @"INTELAUDIO\FUNC_01&VEN_8086&DEV_1234\SIM", true, true),
        new("PCI audio", @"PCI\VEN_1102&DEV_1234\SIM", true, true),
        // Windows can expose an ordinary USB Line In. This does not make
        // the adapter's headphone output a reversible Realtek jack.
        new("USB audio", @"{1}.USB\VID_1234&PID_5678\SIM", true, false),
        new("Bluetooth", @"BTHENUM\SIM", false, false),
        new("Virtual audio", @"ROOT\MEDIA\SIM", false, false)
    ];

    private static readonly (DataFlow Flow, DeviceState State)[] States =
    [
        (DataFlow.Capture, DeviceState.Active), (DataFlow.Capture, DeviceState.Unplugged),
        (DataFlow.Capture, DeviceState.Disabled), (DataFlow.Capture, DeviceState.NotPresent),
        (DataFlow.Render, DeviceState.Active)
    ];

    private static readonly JackInfo Front = new(0x00ff00, 1, 2, 0, 0, true, true);
    private static readonly JackInfo BuiltIn = new(0, 7, 9, 1, 1, true, false);

    public static void Run(Action<string, string, string, string, bool> check)
    {
        void Case(string family, string scenario, string expected, string actual) =>
            check(family, scenario, expected, actual, expected == actual);

        // Exercise the narrower legacy path with real localized line names.
        // Two independent sources of evidence are required for an automatic
        // choice: Windows endpoint identity and physical connection status.
        (string Kind, JackInfo[] Ports, string Result)[] lines =
        [
            ("front green", [Front], "Green line"),
            ("rear blue", [Front with { ColorRef = 0x0000ff, GeoLocation = 1 }], "Line"),
            ("sensor off", [Front with { PresenceDetection = false }], "Manual line"),
            ("unknown sensor", [Front with { PresenceDetection = null }], "Manual line"),
            ("absent plug", [Front with { Connected = false }], Blocked),
            ("empty topology", [], "Manual line"),
            ("multiple pins", [Front, Front with { GeoLocation = 1 }], Blocked)
        ];
        foreach (var bus in Buses)
        foreach (var name in new[] { "Line In", "Ön Hat Girişi", "Line-Eingang", "Entrée ligne", "Entrada de línea",
                                     "Линейный вход", "线路输入", "ライン入力", "라인 입력" })
        foreach (var (kind, ports, result) in lines)
        foreach (var (flow, state) in States)
        {
            string expected = bus.StandardLine && flow == DataFlow.Capture && state == DeviceState.Active ? result : Blocked;
            bool eligible = LineInput.Eligible(flow, state, 2u, Pin(0x1fe3), bus.Controller, $"{name} (HD Audio)",
                name, "HD Audio", () => ports);
            string actual = Blocked;
            if (eligible)
            {
                var report = JackInspector.Report(JackInspector.Rows(name, EndpointId, state, ports, bus.Controller));
                if (report.Ports.Any(p => p.CanUse && p.InputId == EndpointId))
                {
                    var selected = report.PreferredInput([new Endpoint(EndpointId, name, false)]);
                    actual = selected switch
                    {
                        null => "Manual line",
                        { Id: EndpointId, RequireGreen: true } => "Green line",
                        { Id: EndpointId } => "Line",
                        _ => "Wrong ID"
                    };
                }
            }
            Case(bus.Family, $"Line / {name} / {kind} / {flow} / {state}", expected, actual);
        }

        // Each row is an independent form factor and KS pin pairing. Mismatched
        // descriptions must not gain access from the connector alone.
        (string Name, int Form, int Node, string Role)[] types =
        [
            ("AUX", 2, 0x1fe1, "Analog in"), ("Analog unknown", 10, 0x1fe1, "Analog in"),
            ("Tape", 2, 0x20e7, "Analog in"), ("Phono", 2, 0x20e8, "Analog in"),
            ("External microphone", 4, 0x1be1, "Mic jack"), ("Headset", 5, 0x1de2, "Headset mic"),
            ("Personal microphone", 5, 0x1be3, "Headset mic"),
            ("Speaker", 1, 0x1ce1, "Speaker feed"), ("Headphone", 3, 0x1ce2, "Headphone feed"),
            ("Array", 4, 0x1be5, Blocked), ("Wrong form", 4, 0x1fe1, Blocked),
            ("Digital pin", 2, 0x1fe2, Blocked), ("Output form", 1, 0x1be1, Blocked)
        ];
        (string Kind, int Code)[] connectors =
        [
            ("3.5 mm", 1), ("6.35 mm", 2), ("RCA", 4), ("Other analog", 7),
            ("DIN", 8), ("XLR", 9), ("Combo", 11)
        ];
        (string Placement, JackInfo Port, bool CanSuggest)[] placements =
        [
            ("Front", Front, true),
            ("Rear", Front with { GeoLocation = 1, ColorRef = 0x0000ff }, true),
            ("Dock", Front with { GenLocation = 2, GeoLocation = 3 }, true),
            ("No sensor", Front with { PresenceDetection = false }, false),
            ("Sensor unknown", Front with { PresenceDetection = null }, false)
        ];
        foreach (var bus in Buses)
        foreach (var (name, form, node, role) in types)
        {
            foreach (var (kind, connector) in connectors)
            foreach (var (placement, port, suggest) in placements)
            foreach (var (flow, state) in States)
            {
                var input = AnalogInput.Identify(flow, state, form, Pin(node), bus.Controller,
                    name, name, "HD Audio", [port with { ConnectionType = connector }]);
                string expected = !bus.ExtraInputs || role == Blocked || flow != DataFlow.Capture || state != DeviceState.Active
                    ? Blocked : role + (suggest && role == "Analog in" ? " / auto" : " / manual");
                Case(bus.Family, $"{name} / {placement} / {kind} / {flow} / {state}", expected, Describe(input));
            }

            foreach (var (situation, ports) in new (string, JackInfo[])[]
            {
                ("Missing", []), ("Ambiguous", [Front, Front]), ("Shared", [Front with { PortConnection = 2 }]),
                ("Unplugged", [Front with { Connected = false }]), ("Internal", [BuiltIn]),
                ("Invalid location", [Front with { GeoLocation = -1 }]), ("Optical", [Front with { ConnectionType = 5 }]),
                ("HDMI", [Front with { ConnectionType = 6 }]), ("Unknown type", [Front with { ConnectionType = 0 }])
            })
            {
                var input = AnalogInput.Identify(DataFlow.Capture, DeviceState.Active, (uint)form, Pin(node),
                    bus.Controller, name, name, "HD Audio", ports);
                string expected = bus.ExtraInputs && situation == "Internal" && role == "Speaker feed"
                    ? "Speaker feed / manual" : Blocked;
                Case(bus.Family, $"{name} / {situation} topology", expected, Describe(input));
            }
        }

        foreach (var bus in Buses)
        foreach (var text in new[] { "HDMI", "DisplayPort", "S/PDIF", "Stereo Mix", "Geri Döngü", "Sanal Ses",
                                     "Webcam", "Virtual Cable", "Bluetooth", "Loopback", "Mikrofon", "Line Out" })
        {
            var label = $"Line In ({text})";
            bool accepted = LineInput.Eligible(DataFlow.Capture, DeviceState.Active, 2, Pin(0x1fe3),
                bus.Controller, label, "Line In", "Audio", () => [Front]);
            Case(bus.Family, $"Conflicting line name / {text}", Blocked, accepted ? "Line" : Blocked);
            var aux = AnalogInput.Identify(DataFlow.Capture, DeviceState.Active, 2, Pin(0x1fe1),
                bus.Controller, label, "AUX", "Audio", [Front]);
            Case(bus.Family, $"Conflicting auxiliary name / {text}", Blocked, Describe(aux));
        }

        foreach (var bus in Buses)
        {
            foreach (string digital in new[] { "HDMI", "DisplayPort", "S/PDIF" })
            foreach (bool inAdapter in new[] { false, true })
            {
                bool accepted = LineInput.Eligible(DataFlow.Capture, DeviceState.Active, 2, Pin(0x1fe3),
                    bus.Controller, "Line In", inAdapter ? "Line In" : $"Line In ({digital})",
                    inAdapter ? $"Audio {digital}" : "Audio", () => [Front]);
                Case(bus.Family, $"Digital {digital} in {(inAdapter ? "adapter" : "description")}", Blocked, accepted ? "Line" : Blocked);
            }
            foreach (int type in new[] { 5, 6 })
            {
                bool accepted = LineInput.Eligible(DataFlow.Capture, DeviceState.Active, 2, Pin(0x1fe3),
                    bus.Controller, "Line In", "Line In", "Audio", () => [Front with { ConnectionType = type }]);
                Case(bus.Family, $"Line identity on digital connector {type}", Blocked, accepted ? "Line" : Blocked);
            }
        }

        foreach (var (family, form) in new[] { ("HDMI", 9), ("DisplayPort", 9), ("S/PDIF", 8) })
        foreach (var bus in Buses)
        foreach (var (flow, state) in States)
        {
            var input = AnalogInput.Identify(flow, state, form, Pin(0x1fe2), bus.Controller,
                family, family, "Digital Audio", [Front with { ConnectionType = 6 }]);
            bool line = LineInput.Eligible(flow, state, form, Pin(0x1fe2), bus.Controller, family, family, "Digital Audio");
            Case(family, $"Digital / {bus.Family} / {flow} / {state}", Blocked, line ? "Line" : Describe(input));
        }
    }

    private static string Describe(AnalogInput? input)
    {
        if (input == null) return Blocked;
        var endpoint = LineInput.AdditionalEndpoint(EndpointId, "Simulated", input);
        var row = JackInspector.AdditionalRow(EndpointId, "Simulated", input);
        if (!row.CanUse || row.InputId != endpoint.SelectionId || row.SpeakerFeed != input.IsIntegrated ||
            !endpoint.LocalOnly || endpoint.SelectionId == EndpointId || endpoint.OpenDirect != null)
            return "Invalid routing";
        var selected = JackInspector.Report([row]).PreferredInput([endpoint]);
        if (selected != null && selected.SelectionId != endpoint.SelectionId) return "Wrong ID";
        if (endpoint.ManualOnly != (selected == null)) return "Wrong selection policy";
        return row.Role + (selected == null ? " / manual" : " / auto");
    }
}
