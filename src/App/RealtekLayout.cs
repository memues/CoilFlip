namespace OrbitSoundCapture;

// The topology reader deliberately exposes no pin, mixer or stream writes.
internal interface IHdaReader
{
    uint Parameter(uint node, uint id);
    uint Get(uint node, uint verb, uint payload = 0);
}

internal sealed record AnalogRoute(uint Adc, uint Stage, uint AdcGain, bool Selector, uint[] Sources)
{
    public int IndexOf(uint node) => Array.IndexOf(Sources, node);
}

// Intel HD Audio widget capabilities and connection lists describe the physical
// route. Neither the product name nor the order of the Windows endpoints does.
internal sealed record RealtekLayout(IReadOnlyList<uint> Converters, IReadOnlyList<AnalogRoute> Routes, uint[] Pins)
{
    internal uint[] PlaybackConverters { get; init; } = [];
    private const uint Stereo = 1, InAmp = 2, OutAmp = 4, AmpOverride = 8, FormatOverride = 16;
    private const uint Connections = 0x100, Digital = 0x200, ChannelExtension = 0xe000;
    private static uint Kind(uint wc) => (wc >> 20) & 15;
    private static bool AnalogStereo(uint wc) => (wc & (Digital | Stereo | ChannelExtension)) == Stereo;

    // Intel HD Audio §7.3.4.9. A front panel can be wired to the ADC
    // without a jack switch. Check plug detection separately at selection.
    internal static bool BidirectionalPin(uint caps)
    {
        const uint inputOutput = 0x30, display = 0x08000000 | 0x01000000 | 0x80;
        // Switching to input selects Hi-Z. Any supported bias generator
        // must explicitly allow it to be turned off.
        return (caps & (inputOutput | display)) == inputOutput &&
            ((caps & 0xff00) == 0 || (caps & 0x100) != 0);
    }

    // Connection entries are in hardware order. An unknown or incomplete list
    // is unusable, since even one skipped entry would change the amplifier index.
    internal static uint[] Sources(IHdaReader h, uint node, uint first, uint end)
    {
        uint info = h.Parameter(node, 0x0e);
        int count = (int)(info & 127);
        if (info > 255 || count is 0 or > 16) return [];
        int width = (info & 128) == 0 ? 8 : 16;
        uint range = 1u << (width - 1), mask = range - 1;
        var entries = new List<uint>(count);
        uint block = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % (32 / width) == 0) block = h.Get(node, 0xf02, (uint)i);
            uint id = block & mask;
            bool expand = (block & range) != 0;
            block >>= width;
            if (id < first || id >= end || (expand && (entries.Count == 0 || id <= entries[^1]))) return [];
            for (uint n = expand ? entries[^1] + 1 : id; n <= id; n++)
            {
                if (n == node || entries.Count >= 16 || entries.Contains(n)) return [];
                entries.Add(n);
            }
        }
        return [.. entries];
    }

    internal static RealtekLayout Read(IHdaReader h, uint group)
    {
        uint span = h.Parameter(group, 4);
        uint first = span >> 16, end = first + (span & 255);
        if (group is 0 or > 127 || (h.Parameter(group, 5) & 255) != 1 || (span & 0xff00) != 0 ||
            first <= group || end <= first || end > 128)
            throw new InvalidOperationException("Invalid Realtek audio function group.");
        var wc = new uint[end];
        var converters = new List<uint>();
        var playback = new List<uint>();
        var pins = new HashSet<uint>();
        for (uint n = first; n < end; n++)
        {
            uint caps = wc[n] = h.Parameter(n, 9);
            if (caps == uint.MaxValue) throw new InvalidOperationException("Could not read Realtek widgets.");
            if (Kind(caps) == 1 && (caps & Digital) == 0) converters.Add(n);
            if (Kind(caps) == 0 && (caps & Digital) == 0) playback.Add(n);
            if (Kind(caps) != 4 || !AnalogStereo(caps)) continue;
            if (BidirectionalPin(h.Parameter(n, 12))) pins.Add(n);
        }
        uint Amp(uint id) => h.Parameter((wc[id] & AmpOverride) != 0 ? id : group, 13);
        var routes = new List<AnalogRoute>();
        foreach (uint adc in converters)
        {
            if (!AnalogStereo(wc[adc]) || (wc[adc] & (InAmp | Connections)) != (InAmp | Connections)) continue;
            uint formatNode = (wc[adc] & FormatOverride) == 0 ? group : adc;
            uint pcm = h.Parameter(formatNode, 10), formats = h.Parameter(formatNode, 11);
            if (pcm == uint.MaxValue || formats == uint.MaxValue || (pcm & 0x20040) != 0x20040 ||
                (formats & 1) == 0) continue; // 16-bit, 48 kHz PCM
            uint amp = Amp(adc), gain = amp & 127;
            if ((amp & 0x80000000) == 0 || amp == uint.MaxValue || gain > ((amp >> 8) & 127)) continue;
            var inputs = Sources(h, adc, first, end);
            if (inputs.Length != 1) continue;
            uint stage = inputs[0];
            if (pins.Contains(stage))
            {
                routes.Add(new(adc, 0, gain, false, inputs));
                continue;
            }
            if (!AnalogStereo(wc[stage]) || (wc[stage] & (OutAmp | Connections)) != Connections) continue;
            bool selector = Kind(wc[stage]) == 3 && (wc[stage] & InAmp) == 0;
            bool mixer = Kind(wc[stage]) == 2 && (wc[stage] & InAmp) != 0 && Amp(stage) == 0x80000000;
            if (!selector && !mixer) continue;
            uint[] sources = Sources(h, stage, first, end);
            if (sources.Contains(adc) || !sources.Any(pins.Contains)) continue;
            routes.Add(new(adc, stage, gain, selector, sources));
        }
        return new(converters, routes, routes.SelectMany(r => r.Sources).Where(pins.Contains).Distinct().Order().ToArray())
            { PlaybackConverters = [.. playback] };
    }

    // The driver chooses which ADC belongs to the line filter. Accept exactly
    // one newly running stereo stream, and never infer the ADC from its node ID.
    internal AnalogRoute RunningRoute(IHdaReader h, uint pin, out uint tag)
    {
        uint active = 0;
        tag = 0;
        foreach (uint adc in Converters)
        {
            uint current = h.Get(adc, 0xf06);
            if (current == 0) continue;
            if (active != 0 || current is < 0x10 or > 0xf0 || (current & 15) != 0)
                throw new InvalidOperationException("The Realtek recording path is ambiguous.");
            active = adc;
            tag = current;
        }
        return Routes.SingleOrDefault(r => r.Adc == active && r.IndexOf(pin) >= 0)
            ?? throw new InvalidOperationException("The active Realtek converter cannot record from this jack.");
    }
}
