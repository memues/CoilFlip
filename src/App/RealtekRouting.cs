namespace OrbitSoundCapture;

// Set operations are confined to the user-started recording thread.
internal interface IHdaControl : IHdaReader
{
    void Set(uint node, uint verb, uint payload);
}

internal sealed class RealtekRouting(IHdaControl h, RealtekLayout layout, RealtekJack jack, bool boost = false)
{
    private const uint Mute = 0x80;
    private readonly Dictionary<uint, (uint Gain, uint Selection)> prior = [];
    private uint tag;
    private AnalogRoute? active;
    private bool selected;
    private bool switchedSpeaker;

    private void RequireSilentPlayback()
    {
        if (!jack.FixedSpeaker && !jack.PlugNotDetected) return;
        Require(layout.PlaybackConverters.Length > 0 &&
            layout.PlaybackConverters.All(dac => h.Get(dac, 0xf06) == 0),
            jack.FixedSpeaker ? "Stop PC playback before testing the built-in speaker." :
                "Stop Realtek playback before testing the unconfirmed jack.");
    }

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private uint Level(uint node, uint index)
    {
        uint l = h.Get(node, 0xb, 0x2000 | index), r = h.Get(node, 0xb, index);
        Require(l == r && l <= 255, "The Realtek input has unsupported or unequal channel levels.");
        return l;
    }

    private void SetLevel(uint node, uint index, uint level)
    {
        Require(index < 16 && level <= 255, "Invalid Realtek input channel.");
        h.Set(node, 3, 0x7000 | (index << 8) | level);
        Require(Level(node, index) == level, "Realtek did not accept the recording level.");
    }

    private void RequireIdle() =>
        Require(layout.Converters.All(adc => h.Get(adc, 0xf06) == 0),
            "Realtek capture is busy. Close other recording apps first.");

    private void RequireJack() =>
        Require(layout.Pins.Contains(jack.Node) && jack.Available(h), "The selected jack changed. Check the connection.");

    internal void Prepare()
    {
        RequireIdle();
        RequireJack();
        if (jack.FixedSpeaker)
            Require(AnalogJacks.SingleSpeaker(layout, jack, h), "The integrated speaker path is ambiguous.");
        RequireSilentPlayback();
        foreach (var route in layout.Routes.Where(r => r.IndexOf(jack.Node) >= 0))
        {
            uint level = Level(route.Adc, 0);
            uint max = (h.Parameter((h.Parameter(route.Adc, 9) & 8) != 0 ? route.Adc : jack.Group, 13) >> 8) & 127;
            if ((level & 127) > max) continue;
            uint selector = 0;
            if (route.Selector)
            {
                selector = h.Get(route.Stage, 0xf01);
                if (selector >= route.Sources.Length) continue;
            }
            else if (route.Stage != 0 && !AllMuted(route)) continue;
            prior.Add(route.Adc, (level, selector));
        }
        Require(prior.Count > 0, "No idle Realtek recording path could be verified.");
    }

    internal void SwitchJack()
    {
        Require(prior.Count > 0, "Realtek recording was not prepared.");
        RequireIdle();
        RequireJack();
        RequireSilentPlayback();
        uint control = h.Get(jack.Node, 0xf07);
        Require(!jack.FixedSpeaker || control == 0x40, "The built-in speaker changed during setup.");
        Require(!jack.PlugNotDetected || control is 0x40 or 0xc0 or 0x20, "The headphone jack changed during setup.");
        if (control != 0x20)
        {
            switchedSpeaker = jack.FixedSpeaker;
            h.Set(jack.Node, 0x707, 0x20);
        }
        CheckDirection();
        AnalogJacks.MarkConverted(jack);
    }

    private bool AllMuted(AnalogRoute route)
    {
        for (uint i = 0; i < route.Sources.Length; i++)
            if (Level(route.Stage, i) != Mute) return false;
        return true;
    }

    private void CheckDirection()
    {
        RequireSilentPlayback();
        Require(jack.Available(h, requireInput: true),
            "The selected jack was unplugged or changed direction. Check the connection.");
    }

    // Only the temporary speaker experiment owns a restore. An external jack
    // stays in input mode. Never overwrite a driver change or another capture.
    internal void RestoreSpeaker()
    {
        if (!switchedSpeaker) return;
        if (jack.Available(h)) { switchedSpeaker = false; return; }
        Require(jack.Available(h, requireInput: true) && layout.Converters.All(adc => h.Get(adc, 0xf06) == 0),
            "The speaker route changed. Check playback in Windows before continuing.");
        h.Set(jack.Node, 0x707, 0x40);
        Require(jack.Available(h), "Could not restore built-in playback. Restart the audio device.");
        switchedSpeaker = false;
    }

    private void CheckSource(AnalogRoute route)
    {
        if (route.Stage == 0) return;
        uint index = (uint)route.IndexOf(jack.Node);
        if (route.Selector)
            Require(h.Get(route.Stage, 0xf01) == index, "Realtek changed the source selector.");
        else
            for (uint i = 0; i < route.Sources.Length; i++)
                Require(Level(route.Stage, i) == (index == i ? 0 : Mute),
                    "Realtek changed the selected input. Capture stopped.");
    }

    // Passive headphone drivers can produce less than a single PCM16 step.
    // Only boost the explicitly confirmed green headphone input, never line
    // sources or internal speakers. HDA step size is in quarter-dB units.
    internal static uint HeadphoneGain(uint amp, uint unity)
    {
        uint maximum = (amp >> 8) & 127, step = ((amp >> 16) & 127) + 1;
        if ((amp & 0xff808080u) != 0x80000000u || (amp & 127) != unity || maximum < unity)
            return unity;
        return Math.Min(maximum, unity + 24 * 4 / step);
    }

    internal void Select()
    {
        CheckDirection();
        var route = layout.RunningRoute(h, jack.Node, out tag);
        Require(prior.ContainsKey(route.Adc), "Realtek chose an unavailable recording path.");
        if (boost && jack.CanBoost)
        {
            uint amp = h.Parameter((h.Parameter(route.Adc, 9) & 8) != 0 ? route.Adc : jack.Group, 13);
            route = route with { AdcGain = HeadphoneGain(amp, route.AdcGain) };
        }
        active = route;
        SetLevel(route.Adc, 0, Mute | route.AdcGain);
        uint index = (uint)route.IndexOf(jack.Node);
        if (route.Selector)
        {
            selected = true;
            h.Set(route.Stage, 0x701, index);
        }
        else if (route.Stage != 0)
        {
            // The line driver can enable its usual input when the stream starts.
            // Isolate the requested pin while the converter is still muted.
            for (uint i = 0; i < route.Sources.Length; i++)
                if (i != index && Level(route.Stage, i) != Mute) SetLevel(route.Stage, i, Mute);
            selected = true;
            SetLevel(route.Stage, index, 0);
        }
        CheckSource(route);
        CheckDirection();
        Require(OwnsStream(), "The recording stream changed during setup.");
        SetLevel(route.Adc, 0, route.AdcGain);
    }

    private bool OwnsStream() => active != null &&
        layout.Converters.All(adc => h.Get(adc, 0xf06) == (adc == active.Adc ? tag : 0));

    internal void Verify()
    {
        CheckDirection();
        var route = active ?? throw new InvalidOperationException("No active Realtek recording path.");
        Require(OwnsStream() && Level(route.Adc, 0) == route.AdcGain,
            "Realtek changed the recording path. Check the jack before trying again.");
        CheckSource(route);
    }

    internal void Release()
    {
        if (active is not { } route || !OwnsStream()) return;
        SetLevel(route.Adc, 0, Mute | route.AdcGain);
        if (!selected || route.Stage == 0) return;
        uint index = (uint)route.IndexOf(jack.Node);
        if (route.Selector)
        {
            if (h.Get(route.Stage, 0xf01) == index) h.Set(route.Stage, 0x701, prior[route.Adc].Selection);
        }
        else SetLevel(route.Stage, index, Mute);
    }

    internal void RestoreGain()
    {
        if (active is not { } route || layout.Converters.Any(adc => h.Get(adc, 0xf06) != 0)) return;
        if (route.Stage != 0 && !route.Selector && !AllMuted(route)) return;
        if (route.Selector && h.Get(route.Stage, 0xf01) != prior[route.Adc].Selection) return;
        uint level = Level(route.Adc, 0);
        if (level != prior[route.Adc].Gain && (level & 127) == route.AdcGain)
            SetLevel(route.Adc, 0, prior[route.Adc].Gain);
    }
}
