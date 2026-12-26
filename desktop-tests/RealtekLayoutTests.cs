using OrbitSoundCapture;

// Synthetic HDA parameter reads only. The examples describe codec wiring,
// not a claim that any particular Windows driver permits recording.
internal static class RealtekLayoutTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Realtek layout · " + message);
    }

    private sealed class Codec : IHdaReader
    {
        private readonly Dictionary<(uint, uint), uint> parameters = new()
        {
            [(1, 5)] = 1, [(1, 4)] = 0x20025
        };
        private readonly Dictionary<uint, uint[]> connections = new();
        public readonly Dictionary<uint, uint> Streams = new();

        public uint Parameter(uint node, uint id) =>
            parameters.GetValueOrDefault((node, id), id == 9 ? 0xf00000u : 0u);

        public uint Get(uint node, uint verb, uint payload = 0)
        {
            if (verb == 0xf06) return Streams.GetValueOrDefault(node);
            Check(verb == 0xf02, "unexpected verb");
            var sources = connections[node];
            uint packed = 0;
            for (int i = 0; i < 4 && payload + i < sources.Length; i++)
                packed |= sources[payload + i] << (8 * i);
            return packed;
        }

        public void Widget(uint node, uint caps, uint amp, params uint[] sources)
        {
            parameters[(node, 9)] = caps;
            parameters[(node, 13)] = amp;
            parameters[(node, 14)] = (uint)sources.Length;
            connections[node] = sources;
        }

        public void Adc(uint node, uint stage, uint amp, uint pcm = 0x000e0560)
        {
            Widget(node, 0x10051b, amp, stage);
            parameters[(node, 10)] = pcm;
            parameters[(node, 11)] = 1;
        }

        public void Pin(uint node, uint caps)
        {
            Widget(node, 0x40058d, 0, 0x0c);
            parameters[(node, 12)] = caps;
        }
    }

    private static void RejectActive(RealtekLayout layout, Codec codec, uint pin, string message)
    {
        try { layout.RunningRoute(codec, pin, out _); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Realtek layout · " + message);
    }

    private sealed class ListReader(uint length, uint packed) : IHdaReader
    {
        public uint Parameter(uint node, uint id) => id == 14 ? length : throw new InvalidOperationException();
        public uint Get(uint node, uint verb, uint payload = 0) =>
            verb == 0xf02 && payload == 0 ? packed : throw new InvalidOperationException();
    }

    public static void Run()
    {
        static uint[] Decode(uint length, uint packed) =>
            RealtekLayout.Sources(new ListReader(length, packed), 0x22, 2, 0x27);
        Check(Decode(2, 0x9714) is [0x14, 0x15, 0x16, 0x17] &&
            Decode(0x82, 0x80170014) is [0x14, 0x15, 0x16, 0x17], "short and long range entries");
        Check(Decode(1, 0x94).Length == 0 && Decode(2, 0x1414).Length == 0 &&
            Decode(2, 0x9314).Length == 0 && Decode(2, 0xa414).Length == 0 &&
            Decode(1, 0x22).Length == 0 && Decode(1, 0x27).Length == 0, "reject ambiguous indexes");
        // ALC892 example: https://bbs.archlinux.org/viewtopic.php?id=254521
        uint[] full = [0x18, 0x19, 0x1a, 0x1b, 0x1c, 0x1d, 0x14, 0x15, 0x16, 0x17, 0x0b, 0x12];
        var codec = new Codec();
        codec.Adc(8, 0x23, 0x80032e10);
        codec.Adc(9, 0x22, 0x80032e10);
        codec.Widget(0x0a, 0x100711, 0, 0x1f); // Digital input.
        codec.Widget(0x22, 0x20010b, 0x80000000, full);
        codec.Widget(0x23, 0x20010b, 0x80000000, full[..^1]);
        codec.Pin(0x14, 0x1003e);
        codec.Pin(0x1b, 0x1373e);
        var layout = RealtekLayout.Read(codec, 1);
        Check(layout.Converters.Order().SequenceEqual(new uint[] { 8, 9 }), "analog converters only");
        Check(layout.Pins.Order().SequenceEqual(new uint[] { 0x14, 0x1b }), "shared pins appear once");
        var route = layout.Routes.Single(r => r.Adc == 9);
        Check(!route.Selector && route.Stage == 0x22 && route.AdcGain == 0x10 &&
            route.Sources.SequenceEqual(full), "ALC892 mixer order and 0 dB gain");
        Check(layout.Routes.Single(r => r.Adc == 8).Sources.SequenceEqual(full[..^1]), "short final word");
        RejectActive(layout, codec, 0x14, "no running ADC");
        codec.Streams[8] = 0x30;
        Check(layout.RunningRoute(codec, 0x14, out uint tag).Stage == 0x23 && tag == 0x30,
            "driver chose the alternate ADC");
        codec.Streams[9] = 0x10;
        RejectActive(layout, codec, 0x14, "two running ADCs");
        codec.Streams[8] = 0;
        Check(layout.RunningRoute(codec, 0x14, out tag).Stage == 0x22 && tag == 0x10,
            "driver chose the primary ADC");
        codec.Streams[9] = 0x11;
        RejectActive(layout, codec, 0x14, "nonzero stream channel");

        // ALC1150 example: https://bbs.archlinux.org/viewtopic.php?pid=1827856
        uint[] compact = [0x18, 0x19, 0x1a, 0x1b, 0x14, 0x15, 0x16, 0x17, 0x0b];
        codec = new Codec();
        codec.Adc(9, 0x22, 0x80023f17);
        codec.Widget(0x22, 0x20010b, 0x80000000, compact);
        codec.Pin(0x14, 0x1003e);
        route = RealtekLayout.Read(codec, 1).Routes.Single();
        Check(route.AdcGain == 0x17 && route.Sources.SequenceEqual(compact) && route.Sources[4] == 0x14,
            "ALC1150 rear jack uses a different mixer index");

        // An output-only pin must be excluded even when present in the stage's list.
        codec.Pin(0x14, 0x1001c);
        codec.Pin(0x15, 0x34);
        codec.Pin(0x16, 0x30); // No presence detection. The physical path still exists.
        codec.Pin(0x17, 0x20); // Input only.
        codec.Pin(0x18, 0xb4); // Contradictory HDMI capability.
        codec.Pin(0x19, 0x2034); // VRef cannot be switched to Hi-Z.
        Check(RealtekLayout.Read(codec, 1).Pins is [0x15, 0x16], "only bidirectional analog pins reach the ADC");
        Check(!AnalogJacks.Eligible(0x16, 0x02214020, 0x30, 0x80000000, 0xc0),
            "no automatic eligibility without a physical presence switch");
        codec.Widget(0x22, 0x20010b, 0, compact);
        Check(RealtekLayout.Read(codec, 1).Routes.Count == 0, "mixer cannot isolate inputs");

        // Example ALC1220 board: https://bbs.archlinux.org/viewtopic.php?pid=1949255
        codec = new Codec();
        codec.Adc(9, 0x22, 0x80023f17);
        codec.Widget(0x22, 0x20010b, 0x80000000, 0x18, 0x19, 0x1a, 0x1b, 0x1d, 0x15, 0x16, 0x17, 0x12, 0xb);
        codec.Pin(0x14, 0x1001c);
        foreach (uint n in new uint[] { 0x15, 0x16, 0x17 }) codec.Pin(n, 0x34);
        layout = RealtekLayout.Read(codec, 1);
        Check(layout.Pins is [0x15, 0x16, 0x17] && layout.Routes.Single().IndexOf(0x15) == 5,
            "ALC1220 surround path without a bidirectional rear green jack");

        // Synthetic selector, different ADC and stage numbers, nonstandard pin ID.
        codec = new Codec();
        codec.Adc(7, 0x24, 0x80023f17);
        codec.Widget(0x24, 0x300101, 0, 0x12, 0x13, 0x21);
        codec.Pin(0x21, 0x1003e);
        layout = RealtekLayout.Read(codec, 1);
        route = layout.Routes.Single();
        Check(route.Selector && route.Stage == 0x24 && route.Adc == 7 && route.Sources[2] == 0x21 &&
            layout.Pins is [0x21], "selector route");
        codec.Adc(7, 0x24, 0x80023f17, 0x000e0020);
        Check(RealtekLayout.Read(codec, 1).Routes.Count == 0, "44.1 kHz only");

        codec.Adc(7, 0x21, 0x80023f17);
        codec.Pin(0x14, 0x1003e);
        codec.Streams[7] = 0x20;
        layout = RealtekLayout.Read(codec, 1);
        route = layout.RunningRoute(codec, 0x21, out tag);
        Check(route.Stage == 0 && !route.Selector && route.Sources is [0x21] &&
            layout.Pins is [0x21] && tag == 0x20, "pin connected directly to the ADC");
        RejectActive(layout, codec, 0x14, "capable pin not wired to the running ADC");
    }
}
