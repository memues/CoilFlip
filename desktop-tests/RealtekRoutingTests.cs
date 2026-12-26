using OrbitSoundCapture;

// Simulated control registers only. The IDs and gain deliberately differ from the test PC.
internal static class RealtekRoutingTests
{
    private const uint Pin = 0x21, Stage = 0x35, Adc = 0x12, Other = 0x0d;
    private const uint Config = 0x01014010, OldGain = 0x83, Gain = 0x19;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Realtek routing test failed · " + message);
    }

    private static void Reject(Action act, string message)
    {
        try { act(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Realtek routing accepted " + message);
    }

    private sealed class Registers(bool selector) : IHdaControl
    {
        public uint Control = 0x40, Sense = 0x80000000, Level = OldGain, Selection = 2;
        public uint PinConfig = Config, PinCaps = 0x1003e, Tag, OtherTag, PlaybackTag, Writes;
        public bool NoSense;
        public uint? ChangeOnPlaybackCheck;
        private uint ReadPlaybackTag()
        {
            if (ChangeOnPlaybackCheck is uint next) Control = next;
            return PlaybackTag;
        }
        public readonly uint[] Mixer = [0x80, 0x80, 0x80];

        public uint Parameter(uint node, uint id) => (node, id) switch
        {
            (Pin, 12) => PinCaps, (Adc, 9) => 0x10010b, (Adc, 13) => 0x80002f19,
            _ => throw new Exception("Unexpected parameter")
        };

        public uint Get(uint node, uint verb, uint payload = 0) => (node, verb) switch
        {
            (Pin, 0xf1c) => PinConfig, (Pin, 0xf09) when !NoSense => Sense, (Pin, 0xf07) => Control,
            (Adc, 0xf06) => Tag, (Other, 0xf06) => OtherTag,
            (2, 0xf06) => ReadPlaybackTag(),
            (Adc, 0xb) => Level,
            (Stage, 0xf01) when selector => Selection,
            (Stage, 0xb) when !selector => Mixer[payload & 15],
            _ => throw new Exception("Unexpected register read")
        };

        public void Set(uint node, uint verb, uint payload)
        {
            Writes++;
            if ((node, verb, payload) == (Pin, 0x707u, 0x20u)) { Control = payload; return; }
            if ((node, verb, payload) == (Pin, 0x707u, 0x40u) && PinConfig == 0x90170110 && Tag == 0)
            { Control = payload; return; }
            Check(verb != 3 || (payload & 0xf000) == 0x7000, "paired input gain");
            if (node == Adc && verb == 3) { Level = payload & 255; return; }
            Check((Level & 128) != 0 && node == Stage, "route changes only on a muted ADC");
            if (selector && verb == 0x701) Selection = payload;
            else if (!selector && verb == 3) Mixer[(payload >> 8) & 15] = payload & 255;
            else throw new Exception("Unexpected register write");
        }

        public RealtekJack Jack() => new(new("synthetic", 0x10ec1220, 0x12345678, 0x1011),
            0, 1, Pin, PinConfig, AnalogJacks.NeedsManualSelection(PinConfig, PinCaps),
            AnalogJacks.SpeakerCandidate(Pin, PinConfig, PinCaps));

        public RealtekRouting Routing(RealtekJack? jack = null, bool boost = false)
        {
            var route = new AnalogRoute(Adc, Stage, Gain, selector, [0x1a, Pin, 0x18]);
            return new(this, new RealtekLayout([Other, Adc], [route], [Pin]) { PlaybackConverters = [2] }, jack ?? Jack(), boost);
        }
    }

    private static void FrontPanels()
    {
        const uint front = 0x02214020;
        foreach (var (config, caps) in new[] { (front, 0x30u), (front | 0x100, 0x1003eu) })
        {
            // Unwired jack switches must not be read, even if the codec has a sense pin.
            var h = new Registers(false) { PinConfig = config, PinCaps = caps, NoSense = true, Control = 0xc0 };
            var jack = h.Jack();
            var endpoint = jack.Endpoint();
            Check(jack.Available(h) && endpoint is { ManualOnly: true, IsDefault: false, OpenDirect: not null } &&
                endpoint.Label.Contains("Front green") && endpoint.Label.Contains("plug unknown"),
                "case panel without plug detection is always manual");
            Check(!AnalogJacks.Eligible(Pin, config, caps, 0x80000000, 0xc0),
                "a stale sense cannot auto-select an unsensed panel");
            var route = h.Routing();
            route.Prepare();
            Check(h.Writes == 0, "discovery and preparation only read registers");
            route.SwitchJack();
            h.Tag = 0x40;
            route.Select();
            route.Verify();
            Check(h.Mixer is [0x80, 0, 0x80] && !AnalogJacks.WasConverted(jack), "manual pin isolated without tracking a plug");
            h.Control = 0xc0;
            Reject(route.Verify, "driver reset the panel output");
            h.Control = 0x20;
            h.PinCaps &= ~0x20u;
            Reject(route.Verify, "input capability lost");
            h.PinCaps = caps;
            h.PinConfig = 0x90170110;
            Reject(route.Verify, "jack changed to an integrated speaker");
            route.Release();
            h.Tag = 0;
            route.RestoreGain();
            Check(h.Level == OldGain && h.Mixer.All(level => level == 128), "panel routed down cleanly");
        }

        var unplugged = new Registers(false) { PinConfig = front, Sense = 0 };
        Reject(unplugged.Routing().Prepare, "empty sensed front panel");
        Check(!AnalogJacks.Eligible(Pin, front, 0x34, 0, 0x40, manualOnly: true) && unplugged.Writes == 0,
            "manual mode cannot override an unplugged sensor");
        var changed = new Registers(false) { PinConfig = front, PinCaps = 0x30 };
        var stale = changed.Routing();
        stale.Prepare();
        string oldId = changed.Jack().Endpoint().Id;
        changed.PinCaps = 0x34;
        Reject(stale.SwitchJack, "a change of sense capability during setup");
        Check(changed.Writes == 0 && changed.Jack().Endpoint().Id != oldId, "changed capability requires reselection");

        foreach (uint bad in new uint[] { 0x90170110, 0xc2214020, 0x41214020, 0x11214020, 0x32214020,
            0x02444020, 0x02054020, 0x02064020, 0x02a19020, 0x02214000 })
            Check(!AnalogJacks.Eligible(Pin, bad, 0x30, 0, 0x40, manualOnly: true),
                $"unsafe manual pin {bad:x8}");
        foreach (uint type in new uint[] { 1, 2, 4, 7, 8, 9, 11 })
        {
            var dock = new Registers(false) { PinConfig = 0x22004020 | (type << 16) };
            Check(dock.Jack().Available(dock) && dock.Jack().Endpoint().Label.Contains("Dock"),
                $"external analog connector {type}");
        }
        Check(AnalogJacks.Eligible(Pin, 0x09214020, 0x34, 0x80000000, 0x40), "drive-bay panel");
        Console.WriteLine("PASS  external panels, dock jacks and manual selection without plug sensing");
    }

    private static void UnconfirmedHeadphones()
    {
        Check(RealtekRouting.HeadphoneGain(0x80023f17, 23) == 55 &&
              RealtekRouting.HeadphoneGain(0x80022717, 23) == 39 &&
              RealtekRouting.HeadphoneGain(0x80023f16, 23) == 23 &&
              RealtekRouting.HeadphoneGain(uint.MaxValue, 23) == 23,
              "headphone preamp respects HDA step size, hardware limits and invalid caps");
        foreach (bool boost in new[] { false, true })
        foreach (var (config, caps, control) in new[] { (0x02214020u, 0x1373eu, 0xc0u), (0x01014010u, 0x1003eu, 0x40u) })
        {
            var h = new Registers(false) { PinConfig = config, PinCaps = caps, Sense = 0, Control = control };
            var normal = h.Jack();
            var jack = normal.WithPlugStatus(h);
            Check(jack.InspectEndpoint(h) is { InInputMode: false, ManualOnly: true } output &&
                !output.Label.Contains("not detected", StringComparison.OrdinalIgnoreCase), "manual jack label is neutral");
            Check(!normal.Available(h) && jack.Available(h) && jack.Endpoint().Id != normal.Endpoint().Id &&
                jack.Endpoint() is { ManualOnly: true, PlugNotDetected: true, LocalOnly: true },
                "only an explicit, separate manual selection can use a jack with no plug reported");
            Check((jack.Endpoint().OpenBoosted != null) == (config == 0x02214020), "boost offered only on headphone pin");
            var route = h.Routing(jack, boost);
            h.PlaybackTag = 0x10;
            Reject(route.Prepare, "manual test during playback");
            h.PlaybackTag = 0;
            route.Prepare();
            h.Sense = 0x80000000;
            Reject(route.SwitchJack, "sensor changed while confirming");
            Check(h.Writes == 0 && normal.WithPlugStatus(h) == normal, "no writes on plug change");
            Check(normal.InspectEndpoint(h) is { InInputMode: false, ManualOnly: false } &&
                jack.InspectEndpoint(h) == null, "sensed output replaces the previous manual status");
            h.Sense = 0;
            route.SwitchJack();
            Check(jack.InspectEndpoint(h) is { InInputMode: true, ManualOnly: true } active &&
                active.SelectionId == jack.Endpoint().SelectionId, "hardware readback determines input mode on the same jack");
            h.Tag = 0x30;
            route.Select();
            route.Verify();
            Check(h.Level == (boost && config == 0x02214020 ? 0x2fu : Gain),
                "only the confirmed passive headphone role gets extra capture gain");
            h.Sense = uint.MaxValue;
            Reject(route.Verify, "failed sensor read while recording");
            route.Release();
            h.Tag = 0;
            route.RestoreGain();
            Check(h.Level == OldGain && h.Control == 0x20 && !AnalogJacks.WasConverted(jack),
                "manual check never fabricates a connected jack");
        }
        foreach (uint config in new uint[] { 0x02a19040, 0x0181303f, 0x90170110, 0x02214000, 0x02215020, 0x02254020 })
        {
            var h = new Registers(false) { PinConfig = config, Sense = 0 };
            Check(!h.Jack().WithPlugStatus(h).PlugNotDetected, "no manual check for unrelated pins");
        }
        var invalid = new Registers(false) { PinConfig = 0x02214020, Sense = uint.MaxValue };
        Check(!invalid.Jack().WithPlugStatus(invalid).PlugNotDetected, "invalid sense cannot grant access");
        invalid.Sense = 0;
        invalid.PinCaps = 0x14;
        Check(!invalid.Jack().WithPlugStatus(invalid).PlugNotDetected, "non-reversible jack excluded");
        Console.WriteLine("PASS  manual green jack with zero sense, playback, pin changes and isolation");
    }

    private static void BuiltInSpeakers()
    {
        const uint speaker = 0x90170110;
        var h = new Registers(false) { PinConfig = speaker, PinCaps = 0x30, NoSense = true };
        var pin = h.Jack();
        Check(pin.FixedSpeaker && pin.Available(h) &&
            pin.Endpoint() is { ManualOnly: true, TemporarySpeaker: true, LocalOnly: true },
            "built-in analog speaker requires explicit local choice");
        foreach (uint caps in new uint[] { 0x10, 0x20, 0x34, 0x70, 0xb0, 0x3730, 0x10030, uint.MaxValue })
            Check(!AnalogJacks.SpeakerCandidate(Pin, speaker, caps), "amplifier, bias or unsuitable pin");
        foreach (uint config in new uint[] { 0xd0170110, 0x90170100, 0x90a70110, 0x90150110, 0x40170110 })
            Check(!AnalogJacks.SpeakerCandidate(Pin, config, 0x30), "wrong speaker identity");

        var route = h.Routing();
        h.PlaybackTag = 0x20;
        Reject(route.Prepare, "speaker in use");
        Check(h.Writes == 0, "busy speaker left untouched");
        h.PlaybackTag = 0;
        route.Prepare();
        foreach (uint next in new uint[] { 0x20, 0xc0 })
        {
            h.ChangeOnPlaybackCheck = next;
            Reject(route.SwitchJack, "speaker changed by the driver during startup");
            route.RestoreSpeaker();
            Check(h.Writes == 0 && h.Control == next, "never claim or overwrite a driver change");
            h.Control = 0x40;
        }
        h.ChangeOnPlaybackCheck = null;
        Console.WriteLine("PASS  driver changes during speaker setup abort before any write");
        h.PlaybackTag = 0x20;
        Reject(route.SwitchJack, "playback started after discovery");
        h.PlaybackTag = 0;
        route.SwitchJack();
        Check(h.Control == 0x20, "temporary high impedance input");
        route.RestoreSpeaker(); // Simulated stream-open failure before ADC selection.
        Check(h.Control == 0x40, "failed start restores output");

        route = h.Routing();
        route.Prepare();
        route.SwitchJack();
        h.Tag = 0x50;
        route.Select();
        route.Verify();
        h.PlaybackTag = 0x20;
        Reject(route.Verify, "playback contention during capture");
        route.Release();
        Reject(route.RestoreSpeaker, "restore while capture is still active");
        h.Tag = h.PlaybackTag = 0;
        route.RestoreGain();
        h.Control = 0xc0;
        Reject(route.RestoreSpeaker, "independent driver change");
        Check(h.Control == 0xc0, "foreign state preserved");
        h.Control = 0x20;
        route.RestoreSpeaker();
        uint count = h.Writes;
        route.RestoreSpeaker();
        Check(h.Writes == count && h.Control == 0x40 && h.Level == OldGain, "idempotent speaker restore");
        Console.WriteLine("PASS  integrated speaker capability, idle checks, isolated recording and restoration");
    }

    public static void Run()
    {
        BuiltInSpeakers();
        UnconfirmedHeadphones();
        FrontPanels();
        foreach (bool selector in new[] { false, true })
        {
            var h = new Registers(selector) { OtherTag = 0x30 };
            var route = h.Routing();
            Reject(route.Prepare, "another active converter");
            h.OtherTag = 0;
            route.Prepare();
            h.Tag = 0x40;
            Reject(route.SwitchJack, "a converter activated during setup");
            Check(h.Writes == 0, "no writes before idle and jack validation");
            h.Tag = 0;
            route.SwitchJack();
            h.Tag = 0x50;
            if (!selector) h.Mixer[0] = 0; // The driver enables its usual line source.
            route.Select();
            route.Verify();
            Check(h.Level == Gain && h.Control == 0x20 &&
                (selector ? h.Selection == 1 : h.Mixer is [0x80, 0, 0x80]), "isolate selected pin");

            h.Tag = 0x60;
            Reject(route.Verify, "changed stream");
            uint writes = h.Writes;
            route.Release();
            route.RestoreGain();
            Check(h.Writes == writes, "foreign stream left untouched");
            h.Tag = 0x50;
            h.Sense = 0;
            Reject(route.Verify, "unplugged jack");
            route.Release();
            Check((h.Level & 128) != 0 && h.Selection == 2 && h.Mixer.All(x => x == 128), "release source");
            h.Tag = 0;
            route.RestoreGain();
            Check(h.Level == OldGain && h.Control == 0x20, "restore gain and leave pin in input mode");
        }
        Console.WriteLine("PASS  Realtek mixer and selector routing, stream ownership and release");
    }
}
