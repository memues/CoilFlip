using NAudio.CoreAudioApi;
using OrbitSoundCapture;

// Fabricated Windows endpoint and jack descriptions only. No device is opened.
internal static class AnalogInputTests
{
    public static void Run()
    {
        const string mic = "{DFF21BE1-F70F-11D0-B917-00A0C9223196}";
        const string personal = "{DFF21BE3-F70F-11D0-B917-00A0C9223196}";
        const string headset = "{DFF21DE2-F70F-11D0-B917-00A0C9223196}";
        const string array = "{DFF21BE5-F70F-11D0-B917-00A0C9223196}";
        const string line = "{DFF21FE3-F70F-11D0-B917-00A0C9223196}";
        const string aux = "{DFF21FE1-F70F-11D0-B917-00A0C9223196}";
        const string digital = "{DFF21FE2-F70F-11D0-B917-00A0C9223196}";
        const string speaker = "{DFF21CE1-F70F-11D0-B917-00A0C9223196}";
        const string headphones = "{DFF21CE2-F70F-11D0-B917-00A0C9223196}";
        const string hda = @"{1}.HDAUDIO\FUNC_01&VEN_111D&DEV_1234\TEST";
        var front = new JackInfo(0xff66bb, 1, 2, 0, 0, true, true);
        var builtIn = new JackInfo(0, 7, 9, 1, 1, true, false);
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception("Analog input · " + message);
        }
        static AnalogInput? Input(JackInfo[] ports, int form = 4, string? pin = mic, string? name = "Front panel",
            string? hardware = hda, string? desc = "Analog", string? model = "HD Audio",
            DeviceState state = DeviceState.Active, DataFlow flow = DataFlow.Capture) =>
            AnalogInput.Identify(flow, state, (uint)form, pin, hardware, name, desc, model, ports);

        Check(Input([front], name: "Ön Panel Mikrofon", desc: "Mikrofon") is
            { IsMicrophone: true, IsIntegrated: false, IsTransducer: false, Location: "Front · 3.5 mm" },
            "front-panel mic on a non-Realtek codec");
        var combo = front with { ConnectionType = 11, GeoLocation = 3 };
        Check(Input([combo], 5, headset) is { IsMicrophone: true, Role: "Headset mic" } &&
              Input([combo], 4, personal) is { IsMicrophone: true } &&
              Input([combo], 5, personal) is { IsMicrophone: true },
            "headset jack and personal microphone pins");
        foreach (var type in new[] { 1, 2, 4, 7, 8, 9, 11 })
        {
            var jack = front with { ConnectionType = type, PresenceDetection = null };
            Check(Input([jack], 2, line, "AUX", @"PCI\VEN_1102&DEV_1234\TEST") is
                { IsMicrophone: false, IsTransducer: false, Port.PresenceDetection: null },
                $"physical analog connector type {type} without detection");
        }
        Check(Input([front], 10, aux, "Aux", @"INTELAUDIO\FUNC_01&VEN_1234&DEV_1234\TEST") != null &&
              Input([front], 10, line) == null && Input([front], 2, digital) == null,
            "unknown form requires an explicit analog connector pin");

        var feed = AnalogInput.Identify(DataFlow.Capture, DeviceState.Active, 1, speaker, hda,
            "Built-in speakers", "Speaker", "HD Audio", [builtIn]);
        Check(feed is { IsTransducer: true, IsIntegrated: true, IsMicrophone: false, Role: "Speaker feed" } &&
              Input([front], 3, headphones) is { IsTransducer: true, IsIntegrated: false } &&
              Input([front], 1, speaker) is { IsTransducer: true, IsIntegrated: false },
            "explicit speaker and headphone capture feeds");
        Check(Input([builtIn], 1, speaker, flow: DataFlow.Render) == null &&
              Input([builtIn], 1, speaker, "Speakers (Loopback)") == null &&
              Input([builtIn], 1, speaker, desc: "Microphone") == null &&
              Input([builtIn], 3, headphones) == null && Input([builtIn], 2, line) == null &&
              Input([builtIn]) == null && Input([front], 4, array) == null &&
              Input([front], name: "Internal Microphone") == null,
            "integrated output, loopback, built-in mic and microphone array rejection");
        Check(Input([]) == null && Input([front, combo]) == null &&
              Input([front with { PortConnection = 2 }]) == null &&
              Input([front with { Connected = false }]) == null &&
              Input([front with { Connected = false, PresenceDetection = null }]) == null &&
              Input([front with { GenLocation = 1 }]) == null && Input([front with { GeoLocation = 11 }]) == null,
            "missing, shared, unplugged and contradictory ports");
        foreach (var type in new[] { -1, 0, 3, 5, 6, 10, 12 })
            Check(Input([front with { ConnectionType = type }]) == null, $"non-analog connector {type}");
        foreach (string hardware in new[] { @"{1}.USB\VID_10EC&PID_1234", @"ROOT\MEDIA\0001", @"BTHENUM\TEST" })
            Check(Input([front], hardware: hardware) == null, $"unrelated controller {hardware}");
        foreach (string conflict in new[] { "HDMI", "USB input", "Stereo Mix", "Stereo Karışımı", "Virtual",
                     "Geri Döngü", "What U Hear", "Loopback", "Bluetooth", "S/PDIF", "Microphone Array" })
            Check(Input([front], name: conflict) == null && Input([front], desc: conflict) == null &&
                  Input([front], model: conflict) == null, $"conflicting name {conflict}");
        foreach (string conflict in new[] { "Line Out", "Hat Çıkışı", "Mic", "Mikrofon", "Headset", "Headphones" })
            Check(Input([front], 2, line, conflict) == null && Input([front], 2, aux, desc: conflict) == null,
                $"line and auxiliary paths reject {conflict}");
        foreach (var state in new[] { DeviceState.Disabled, DeviceState.NotPresent, DeviceState.Unplugged })
            Check(Input([front], state: state) == null, $"inactive endpoint {state}");
        Check(Input([front], flow: DataFlow.All) == null && Input([front], 2, mic) == null &&
              Input([front], 4, line) == null && Input([front], pin: null) == null &&
              Input([front], hardware: null) == null && Input([front], model: null) == null,
            "missing metadata, flow and form mismatch");
        Check(Input([front]) != Input([front with { GeoLocation = 1 }]) &&
              Input([front]) != Input([front], pin: personal),
            "selection identity includes the exact jack and pin");
        foreach (var path in new[] { Input([front]), feed, Input([front], 3, headphones),
                                     Input([front with { PresenceDetection = false }], 2, line) })
        {
            var endpoint = LineInput.AdditionalEndpoint("same-id", "Analog", path!);
            var row = JackInspector.AdditionalRow("same-id", "Analog", path!);
            Check(endpoint.ManualOnly && endpoint.LocalOnly && row.InputId == endpoint.SelectionId &&
                endpoint.SelectionId != endpoint.Id && JackInspector.Report([row]).PreferredInput([endpoint]) == null,
                "mic jacks, speaker feeds and unsensed connectors require explicit selection");
        }
        Console.WriteLine("PASS  explicit front-panel, external analog and speaker capture endpoint identities");
    }
}
