using OrbitSoundCapture;

// A synthetic HDA register bank. No MMDevice, kernel stream or vendor interface
// is opened. The driver allocating and releasing a stream is modeled by a tag.
internal static class CodecSimulation
{
    private const uint Dac = 2, Adc = 8, OtherAdc = 9, Pin = 0x21, Stage = 0x35;
    private const uint OldGain = 0x83, Gain = 0x17, Mute = 0x80;
    private enum PathKind { Direct, Mixer, Selector }
    private enum Mode { Connected, Manual, CheckPlug, Speaker, Unsupported }
    private enum Fault
    {
        None, DigitalAdc, MonoPin, No48k, NoMute, NoPath, BusyCapture, PlaybackBusy,
        ChangedPin, PinWriteIgnored, NoStream, TwoStreams, WrongChannel, ChangedTag, ChangedDirection
    }
    private sealed record Port(string Name, uint Config, uint Caps, uint Control, uint Sense, Mode Mode);
    private sealed record Topology(PathKind Kind, int Count, int Index, bool Wide)
    {
        public override string ToString() => $"{Kind} {Index + 1}/{Count} {(Wide ? 16 : 8)}-bit list";
    }

    private static IEnumerable<Topology> Topologies()
    {
        foreach (bool wide in new[] { false, true })
        {
            yield return new(PathKind.Direct, 1, 0, wide);
            foreach (var kind in new[] { PathKind.Mixer, PathKind.Selector })
            foreach (int n in new[] { 3, 6, 16 })
            foreach (int i in new[] { 0, n / 2, n - 1 })
                yield return new(kind, n, i, wide);
        }
    }

    private sealed class Bank(Topology t, Port p, Fault fault) : IHdaControl
    {
        public uint Config = p.Config, Control = p.Control, Level = OldGain;
        public uint Tag, OtherTag, PlaybackTag;
        public int Writes;
        public uint Selection = (uint)((t.Index + 1) % t.Count);
        public readonly uint[] Mix = Enumerable.Repeat(Mute, t.Count).ToArray();

        public uint Parameter(uint node, uint id) => (node, id) switch
        {
            (1, 4) => 0x2003e, (1, 5) => 1,
            (Dac, 9) => 1, (OtherAdc, 9) => 0x100001,
            (Adc, 9) => fault == Fault.DigitalAdc ? 0x10071bu : 0x10051bu,
            (Adc, 10) => fault == Fault.No48k ? 0x20020u : 0x20040u,
            (Adc, 11) => 1, (Adc, 13) => (fault == Fault.NoMute ? 0u : 0x80000000u) | 0x3f00 | Gain,
            (Adc, 14) => (t.Wide ? 128u : 0u) + 1,
            (Pin, 9) => fault == Fault.MonoPin ? 0x40058cu : 0x40058du,
            (Pin, 12) => p.Caps,
            (Stage, 9) => t.Kind == PathKind.Mixer ? 0x20010bu : 0x300101u,
            (Stage, 13) => 0x80000000, (Stage, 14) => (t.Wide ? 128u : 0u) + (uint)t.Count,
            (_, 9) => 0xf00000, // Other widgets cannot be switched.
            _ => throw new Exception($"Unexpected HDA parameter {node:x}/{id:x}")
        };

        private uint Sources(uint node, int start)
        {
            // Unrelated source widgets occupy 0x10..0x1f, distinct from Pin.
            int width = t.Wide ? 16 : 8;
            int count = node == Adc ? 1 : t.Count;
            uint packed = 0;
            for (int i = start; i < count && i - start < 32 / width; i++)
            {
                uint source = node == Adc && t.Kind != PathKind.Direct ? Stage :
                    i == t.Index && fault != Fault.NoPath ? Pin : (uint)(0x10 + i);
                packed |= source << ((i - start) * width);
            }
            return packed;
        }

        public uint Get(uint node, uint verb, uint payload = 0) => (node, verb) switch
        {
            (Adc or Stage, 0xf02) => Sources(node, (int)payload),
            (Pin, 0xf1c) => Config, (Pin, 0xf07) => Control,
            (Pin, 0xf09) when (p.Caps & 4) != 0 && (Config & 0x100) == 0 => p.Sense,
            (Adc, 0xf06) => Tag, (OtherAdc, 0xf06) => OtherTag, (Dac, 0xf06) => PlaybackTag,
            (Adc, 0xb) => Level,
            (Stage, 0xb) when t.Kind == PathKind.Mixer => Mix[payload & 15],
            (Stage, 0xf01) when t.Kind == PathKind.Selector => Selection,
            _ => throw new Exception($"Unexpected HDA read {node:x}/{verb:x}")
        };

        public void Set(uint node, uint verb, uint payload)
        {
            Writes++;
            if (node == Pin && verb == 0x707 &&
                (payload == 0x20 || (p.Mode == Mode.Speaker && payload == 0x40)) && Tag == 0)
            {
                if (fault != Fault.PinWriteIgnored) Control = payload;
                return;
            }
            if (node == Adc && verb == 3 && (payload & 0xff00) == 0x7000)
            {
                Level = payload & 255;
                return;
            }
            if (node != Stage || Tag == 0 || (Level & Mute) == 0)
                throw new Exception("Stage written without a muted ADC and owned stream");
            if (t.Kind == PathKind.Selector && verb == 0x701 && payload < t.Count) Selection = payload;
            else if (t.Kind == PathKind.Mixer && verb == 3 && (payload & 0xf000) == 0x7000)
                Mix[(payload >> 8) & 15] = payload & 255;
            else throw new Exception("Unexpected HDA stage write");
        }

        public bool Isolated => Control == 0x20 && Level == Gain && Tag == 0x30 && OtherTag == 0 &&
            (t.Kind != PathKind.Selector || Selection == t.Index) &&
            (t.Kind != PathKind.Mixer || Mix.Select((v, i) => v == (i == t.Index ? 0u : Mute)).All(x => x));
    }

    private static string Exercise(Topology t, Port p, Fault fault)
    {
        var h = new Bank(t, p, fault);
        var graph = RealtekLayout.Read(h, 1);
        if (!graph.Pins.Contains(Pin)) return "no route";
        var jack = new RealtekJack(new("simulated", 0x10ec0000, 0, 0), 0, 1, Pin, p.Config,
            AnalogJacks.NeedsManualSelection(p.Config, p.Caps),
            AnalogJacks.SpeakerCandidate(Pin, p.Config, p.Caps)).WithPlugStatus(h);
        var device = jack.InspectEndpoint(h);
        if (device == null) return "no endpoint";
        if (device.ManualOnly != (p.Mode != Mode.Connected) ||
            device.PlugNotDetected != (p.Mode == Mode.CheckPlug) ||
            device.TemporarySpeaker != (p.Mode == Mode.Speaker) ||
            device.InInputMode != (p.Control == 0x20) || !device.LocalOnly) return "wrong endpoint";

        var routing = new RealtekRouting(h, graph, jack);
        if (fault == Fault.BusyCapture) h.OtherTag = 0x40;
        if (fault == Fault.PlaybackBusy) h.PlaybackTag = 0x10;
        try { routing.Prepare(); }
        catch (InvalidOperationException) { return h.Writes == 0 ? "busy" : "wrote while busy"; }
        if (h.Writes != 0) return "early write";
        if (fault == Fault.ChangedPin) h.Config ^= 0x10;
        try { routing.SwitchJack(); }
        catch (InvalidOperationException) { return h.Writes == 0 ? "stale jack" : "switch rejected"; }

        uint savedSelection = h.Selection;
        h.Tag = fault switch { Fault.NoStream => 0u, Fault.WrongChannel => 0x31u, _ => 0x30u };
        if (fault == Fault.TwoStreams) h.OtherTag = 0x40;
        int beforeSelect = h.Writes;
        string result;
        try
        {
            routing.Select();
            if (!h.Isolated) return "crossfeed";
            routing.Verify();
            if (fault == Fault.ChangedDirection) h.Control = 0x40;
            if (fault == Fault.ChangedTag) h.Tag = 0x50;
            try { routing.Verify(); result = "routed"; }
            catch (InvalidOperationException) { result = "stopped"; }
        }
        catch (InvalidOperationException)
        {
            result = h.Writes == beforeSelect ? "stream rejected" : "setup failed";
        }

        int beforeRelease = h.Writes;
        routing.Release();
        if (fault == Fault.ChangedTag && h.Writes != beforeRelease) return "foreign write";
        h.Tag = h.OtherTag = 0;
        routing.RestoreGain();
        routing.RestoreSpeaker();
        if (h.Control != (p.Mode == Mode.Speaker || fault == Fault.ChangedDirection ? 0x40u : 0x20u))
            return "wrong final direction";
        // If another client took the stream, it owns the gain and stage.
        if (fault != Fault.ChangedTag && (h.Level != OldGain || h.Selection != savedSelection ||
            h.Mix.Any(level => level != Mute))) return "cleanup failed";
        return result;
    }

    public static void Run(Action<string, string, string, string, bool> check)
    {
        const uint present = 0x80000000;
        Port[] ports =
        [
            new("front green", 0x02214020, 0x1373e, 0xc0, present, Mode.Connected),
            new("rear green", 0x01014010, 0x1003e, 0x40, present, Mode.Connected),
            new("side combo", 0x032b4020, 0x34, 0xc0, present, Mode.Connected),
            new("dock RCA", 0x21044020, 0x34, 0x40, present, Mode.Connected),
            new("surround black", 0x01011012, 0x34, 0x40, present, Mode.Connected),
            new("front no sensor", 0x02214020, 0x30, 0xc0, 0, Mode.Manual),
            new("panel ignored sense", 0x02214120, 0x1373e, 0xc0, 0, Mode.Manual),
            new("front zero sense", 0x02214020, 0x1373e, 0xc0, 0, Mode.CheckPlug),
            new("front already input", 0x02214020, 0x1373e, 0x20, 0, Mode.CheckPlug),
            new("rear zero sense", 0x01014010, 0x1003e, 0x40, 0, Mode.CheckPlug),
            new("fixed speaker", 0x90170110, 0x30, 0x40, 0, Mode.Speaker)
        ];
        foreach (var t in Topologies())
        {
            void RunCase(Port p, Fault fault, string expected)
            {
                string actual;
                try { actual = Exercise(t, p, fault); }
                catch (Exception e) { actual = e.GetType().Name + " " + e.Message; }
                check("Realtek HDA", $"{t} / {p.Name} / {fault}", expected, actual, expected == actual);
            }
            foreach (var p in ports)
            foreach (var fault in Enum.GetValues<Fault>())
            {
                if (fault == Fault.PlaybackBusy && p.Mode is not (Mode.Speaker or Mode.CheckPlug)) continue;
                if (fault == Fault.PinWriteIgnored && p.Control == 0x20) continue;
                RunCase(p, fault, fault switch
                {
                    Fault.None => "routed",
                    Fault.DigitalAdc or Fault.MonoPin or Fault.No48k or Fault.NoMute or Fault.NoPath => "no route",
                    Fault.BusyCapture or Fault.PlaybackBusy => "busy",
                    Fault.ChangedPin => "stale jack",
                    Fault.PinWriteIgnored => "switch rejected",
                    Fault.NoStream or Fault.TwoStreams or Fault.WrongChannel => "stream rejected",
                    Fault.ChangedTag or Fault.ChangedDirection => "stopped",
                    _ => throw new ArgumentOutOfRangeException()
                });
            }
            RunCase(new("output only", 0x02214020, 0x14, 0xc0, present, Mode.Unsupported), Fault.None, "no route");
            RunCase(new("HDMI", 0x02444020, 0xb4, 0x40, present, Mode.Unsupported), Fault.None, "no route");
            RunCase(new("no high impedance", 0x02214020, 0x2034, 0xc0, present, Mode.Unsupported), Fault.None, "no route");
            RunCase(new("amplified speaker", 0x90170110, 0x10030, 0x40, 0, Mode.Unsupported), Fault.None, "no endpoint");
            RunCase(new("failed sense", 0x02214020, 0x34, 0xc0, uint.MaxValue, Mode.Unsupported), Fault.None, "no endpoint");
        }
    }
}
