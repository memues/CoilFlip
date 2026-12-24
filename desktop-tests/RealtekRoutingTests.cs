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
        public uint Tag, OtherTag, Writes;
        public readonly uint[] Mixer = [0x80, 0x80, 0x80];

        public uint Parameter(uint node, uint id) => (node, id) switch
        {
            (Pin, 12) => 0x1003e, (Adc, 9) => 0x10010b, (Adc, 13) => 0x80002f19,
            _ => throw new Exception("Unexpected parameter")
        };

        public uint Get(uint node, uint verb, uint payload = 0) => (node, verb) switch
        {
            (Pin, 0xf1c) => Config, (Pin, 0xf09) => Sense, (Pin, 0xf07) => Control,
            (Adc, 0xf06) => Tag, (Other, 0xf06) => OtherTag,
            (Adc, 0xb) => Level,
            (Stage, 0xf01) when selector => Selection,
            (Stage, 0xb) when !selector => Mixer[payload & 15],
            _ => throw new Exception("Unexpected register read")
        };

        public void Set(uint node, uint verb, uint payload)
        {
            Writes++;
            if ((node, verb, payload) == (Pin, 0x707u, 0x20u)) { Control = payload; return; }
            Check(verb != 3 || (payload & 0xf000) == 0x7000, "paired input gain");
            if (node == Adc && verb == 3) { Level = payload & 255; return; }
            Check((Level & 128) != 0 && node == Stage, "route changes only on a muted ADC");
            if (selector && verb == 0x701) Selection = payload;
            else if (!selector && verb == 3) Mixer[(payload >> 8) & 15] = payload & 255;
            else throw new Exception("Unexpected register write");
        }

        public RealtekRouting Routing()
        {
            var jack = new RealtekJack(new("synthetic", 0x10ec1220, 0x12345678, 0x1011), 0, 1, Pin, Config);
            var route = new AnalogRoute(Adc, Stage, Gain, selector, [0x1a, Pin, 0x18]);
            return new(this, new RealtekLayout([Other, Adc], [route], [Pin]), jack);
        }
    }

    public static void Run()
    {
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
