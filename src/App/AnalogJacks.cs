using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OrbitSoundCapture;

internal sealed record RealtekJack(RealtekFilter Filter, uint Address, uint Group, uint Node, uint Config,
    bool ManualOnly = false, bool FixedSpeaker = false)
{
    internal bool PlugNotDetected { get; private init; }
    internal bool CanBoost => PlugNotDetected && !FixedSpeaker && ((Config >> 12) & 0xfff) == 0x214;

    // Some case harnesses carry audio but leave the sense line open even though
    // the codec advertises a presence sensor. Only the exact zero reading on a
    // wired, reversible green headphone/line output can offer a manual check.
    private bool CanCheckPlug(IHdaReader h, uint caps) =>
        !FixedSpeaker && Node is >= 2 and <= 127 && (Config >> 24) is 1 or 2 &&
        ((Config >> 20) & 15) is 0 or 2 && ((Config >> 12) & 255) == 0x14 &&
        (Config & 0xf0) != 0 && !AnalogJacks.NeedsManualSelection(Config, caps) &&
        RealtekLayout.BidirectionalPin(caps) && h.Get(Node, 0xf09) == 0;

    internal RealtekJack WithPlugStatus(IHdaReader h) =>
        !ManualOnly && CanCheckPlug(h, h.Parameter(Node, 12))
            ? this with { ManualOnly = true, PlugNotDetected = true } : this;

    internal bool Available(IHdaReader h, bool requireInput = false) =>
        Available(h, requireInput, out _);

    // Display the same pin control reading used to validate the route. Do not
    // store it in the jack identity, since changing direction keeps the same jack.
    internal Endpoint? InspectEndpoint(IHdaReader h) =>
        Available(h, false, out bool inputMode) ? Endpoint() with { InInputMode = inputMode } : null;

    private bool Available(IHdaReader h, bool requireInput, out bool inputMode)
    {
        inputMode = false;
        if (h.Get(Node, 0xf1c) != Config) return false;
        uint caps = h.Parameter(Node, 12);
        if (FixedSpeaker)
            return ManualOnly && AnalogJacks.SpeakerCandidate(Node, Config, caps) &&
                h.Get(Node, 0xf07) == (requireInput ? 0x20u : 0x40u);
        if (PlugNotDetected ? !ManualOnly || !CanCheckPlug(h, caps) :
            ManualOnly != AnalogJacks.NeedsManualSelection(Config, caps)) return false;
        uint control = h.Get(Node, 0xf07);
        inputMode = control == 0x20;
        if (PlugNotDetected) return inputMode || (!requireInput && control is 0x40 or 0xc0);
        return (!requireInput || control == 0x20) &&
            AnalogJacks.Eligible(Node, Config, caps, ManualOnly ? 0 : h.Get(Node, 0xf09), control,
                requireInput || AnalogJacks.WasConverted(this), ManualOnly);
    }

    private string Panel => ((Config >> 24) & 15) switch
    {
        1 or 7 => "Rear", 2 => "Front", 3 => "Left", 4 => "Right", 5 => "Top", 6 => "Bottom",
        9 => "Drive bay", _ => "External"
    };

    private string Connector => ((Config >> 16) & 15) switch
    {
        2 => " 6.35 mm", 4 => " RCA", 7 => " analog", 8 => " DIN", 9 => " XLR", 11 => " combo", _ => ""
    };

    private string Color => ((Config >> 12) & 15) switch
    {
        1 => "black", 2 => "grey", 3 => "blue", 4 => "green", 5 => "red", 6 => "orange",
        7 => "yellow", 8 => "purple", 9 => "pink", 14 => "white", _ => $"jack {Node:x2}"
    };

    internal int Priority => (Panel, Color) switch
    {
        ("Rear", "green") => 0, ("Front", "green") => 1, (_, "green") => 2, _ => 3
    };

    internal Endpoint Endpoint()
    {
        string model = Filter.Codec == 0x10ec0897 ? "ALC897" : $"HDA {Filter.Codec & 0xffff:X4}";
        string id = $"coilflip:realtek/{Filter.Codec:x8}/{Filter.Subsystem:x8}/{Filter.Revision:x4}/{Address}/{Group}/{Node:x2}/{Config:x8}";
        if (FixedSpeaker)
            return new(id + "/speaker", $"Built-in speaker · Realtek {model} · experimental", false)
            {
                ManualOnly = true, TemporarySpeaker = true, OpenDirect = () => new AnalogCapture(this)
            };
        string location = (Config & 0x20000000) == 0 ? Panel : $"Dock · {Panel}";
        string label = $"{location} {Color}{Connector} · Realtek {model}";
        if (PlugNotDetected)
            return new(id + "/check-plug", label, false)
            {
                ManualOnly = true, PlugNotDetected = true, OpenDirect = () => new AnalogCapture(this),
                OpenBoosted = CanBoost ? () => new AnalogCapture(this, boost: true) : null
            };
        return new(ManualOnly ? id + "/manual" : id, ManualOnly ? label + " · plug unknown" : label, false)
        {
            ManualOnly = this.ManualOnly, OpenDirect = () => new AnalogCapture(this)
        };
    }
}

/// <summary>Read-only discovery. The selected jack changes direction only during a user-started test or recording.</summary>
internal static class AnalogJacks
{
    // Remember a shared surround jack only for the current connection.
    private static readonly ConcurrentDictionary<RealtekJack, byte> converted = new();
    internal static void MarkConverted(RealtekJack jack)
    {
        if (!jack.ManualOnly) converted[jack] = 0;
    }
    internal static bool WasConverted(RealtekJack jack) => converted.ContainsKey(jack);
    internal static bool Plugged(uint sense) => sense != uint.MaxValue && (sense & 0x80000000) != 0;

    // HDA §7.3.3.31, tables 109–114. Keep both port connectivity bits
    // in the location check to exclude fixed, disconnected and shared pins.
    internal static bool External(uint config) =>
        (config >> 24) is (<= 7 or 9 or >= 0x20 and <= 0x26) &&
        ((config >> 16) & 15) is 1 or 2 or 4 or 7 or 8 or 9 or 11;

    // The case harness may omit the presence wire even when the codec supports it.
    internal static bool NeedsManualSelection(uint config, uint caps) => (config & 0x100) != 0 || (caps & 4) == 0;

    // Fixed internal, speaker, other analog, real association. Exclude shared
    // ports, digital/BTL outputs, EAPD amplifier control, presence pins and bias.
    // This proves a codec capability only. Board wiring can still block pickup.
    internal static bool SpeakerCandidate(uint node, uint config, uint caps) =>
        node is >= 2 and <= 127 && (config >> 24) is >= 0x90 and <= 0x96 &&
        ((config >> 16) & 255) == 0x17 && (config & 0xf0) != 0 &&
        (caps & ~0x0bu) == 0x30;

    internal static bool MatchesSpeaker(RealtekFilter filter, IReadOnlyList<SpeakerOutput> speakers)
    {
        var matches = speakers.Where(s => s is { State: NAudio.CoreAudioApi.DeviceState.Active,
            Connection: SpeakerConnection.Integrated } && LineInput.RealtekController(s.Controller)).ToArray();
        if (matches is not [{ Controller: string controller }]) return false;
        // Match the controller instance, not just the Realtek model.
        if (controller.StartsWith("{1}.", StringComparison.Ordinal)) controller = controller[4..];
        return controller.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) &&
            filter.Path.StartsWith(@"\\?\" + controller.Replace('\\', '#') + "#", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool SingleSpeaker(RealtekLayout layout, RealtekJack jack, IHdaReader reader) =>
        jack.FixedSpeaker && layout.PlaybackConverters.Length > 0 &&
        layout.Pins.Where(pin => SpeakerCandidate(pin, reader.Get(pin, 0xf1c), reader.Parameter(pin, 12)))
            .SequenceEqual([jack.Node]);

    internal static bool Eligible(uint node, uint config, uint caps, uint sense, uint control,
        bool converted = false, bool manualOnly = false)
    {
        if (node is < 2 or > 127 || !External(config) || !RealtekLayout.BidirectionalPin(caps) ||
            NeedsManualSelection(config, caps) != manualOnly || (!manualOnly && !Plugged(sense)))
            return false;
        uint role = (config >> 20) & 15;
        bool playback = role is 0 or 1 or 2;
        // A shared input requires a sensed connection to track the same plug.
        // Do not infer wiring for unsensed pins with an uninitialized association.
        if (manualOnly && (!playback || (config & 0xf0) == 0)) return false;
        if (control is 0x40 or 0xc0) return playback || role is 8 or 9 or 10;
        return control == 0x20 && (playback || (converted && role is 8 or 9 or 10));
    }

    internal static IReadOnlyList<Endpoint> Discover() => Inspect().Devices;

    internal static (IReadOnlyList<Endpoint> Devices, string Status) Inspect()
    {
        const string fallback = "No switchable Realtek output detected. Check the available Windows analog inputs.";
        if (!Environment.Is64BitProcess) return ([], fallback);
        try
        {
            using var codec = new RealtekCodec();
            var layout = codec.Inspect();
            var routed = layout.Pins.Select(codec.Jack).ToArray();
            var external = routed.Where(jack => External(jack.Config)).ToArray();
            var candidates = external.Select(jack => jack.WithPlugStatus(codec)).ToList();
            if (routed.Where(j => j.FixedSpeaker).ToArray() is [var speaker] &&
                SingleSpeaker(layout, speaker, codec) &&
                MatchesSpeaker(speaker.Filter, JackInspector.Scan().Speakers))
                candidates.Add(speaker);
            var jacks = candidates
                .OrderBy(jack => jack.PlugNotDetected).ThenBy(jack => jack.ManualOnly)
                .ThenBy(jack => jack.PlugNotDetected ? -jack.Priority : jack.Priority)
                .Select(jack => (Jack: jack, Device: jack.InspectEndpoint(codec)))
                .Where(pair => pair.Device != null).ToArray();
            foreach (var previous in converted.Keys)
                if (!jacks.Any(pair => pair.Jack == previous)) converted.TryRemove(previous, out _);
            var devices = jacks.Select(pair => pair.Device!).ToArray();
            string status = devices.Length != 0
                ? "Listed in Speaker · " + string.Join(", ", devices.Select(d => d.Label))
                : external.Any(j => ((j.Config >> 20) & 15) is 0 or 1 or 2)
                ? "Connect passive headphones to a compatible Realtek output, then refresh."
                : fallback;
            return (devices, status);
        }
        catch (Exception)
        {
            // Windows inputs remain available without vendor controls or a supported graph.
            converted.Clear();
            return ([], fallback);
        }
    }
}

internal sealed class RealtekCodec : IHdaControl, IDisposable
{
    private IHda h = null!;
    private RealtekFilter filter = null!;
    private uint address, group;
    public uint Parameter(uint node, uint id) => h.SendParameter(address, node, id);
    public uint Get(uint node, uint verb, uint payload = 0) => h.SendVerb(address, node, verb, payload);
    public void Set(uint node, uint verb, uint payload) => h.SendVerb(address, node, verb, payload);
    internal RealtekJack Jack(uint node)
    {
        uint config = Get(node, 0xf1c);
        uint caps = Parameter(node, 12);
        return new(filter, address, group, node, config, AnalogJacks.NeedsManualSelection(config, caps),
            AnalogJacks.SpeakerCandidate(node, config, caps));
    }

    internal RealtekLayout Inspect()
    {
        filter = WaveRtLine.Find();
        var type = Type.GetTypeFromCLSID(new Guid("C6606CA5-2108-4CAF-8E52-1953F2DBF716"), true)!;
        h = (IHda)Activator.CreateInstance(type)!;
        ((IRealtek)h).Init(out int ok);
        ((IAudioCount)h).GetDeviceCount(out uint count);
        h.GetCodecAddress(out address, out group);
        if (ok != 1 || count == 0 || address > 14 || group is 0 or > 127 ||
            Parameter(0, 0) != filter.Codec || Get(group, 0xf20) != filter.Subsystem ||
            (Parameter(0, 2) >> 8) != filter.Revision)
            throw new InvalidOperationException("The Realtek controls do not match the Line In device.");
        return RealtekLayout.Read(this, group);
    }

    public void Dispose()
    {
        if (h != null) Marshal.FinalReleaseComObject(h);
    }

    // Minimal dual-interface declarations from the installed Realtek PropSet type library.
    [ComImport, Guid("cf743829-4c33-457d-82cb-a00de3308cd5"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IRealtek
    {
        void ReservedChannelSlot();
        void Init(out int ok);
    }

    [ComImport, Guid("3f8f4aeb-9090-4f5b-98f2-000a08fc4a04"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAudioCount { void GetDeviceCount(out uint count); }

    [ComImport, Guid("48a11455-e534-4e9d-9630-9c71bb97a58f"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IHda
    {
        void GetCodecAddress(out uint cad, out uint fg);
        uint SendVerb(uint cad, uint widget, uint verb, uint payload);
        uint SendParameter(uint cad, uint widget, uint parameter);
    }
}

internal sealed class AnalogCapture(RealtekJack jack, bool boost = false) : IDirectLine
{
    private readonly WaveRtLine stream = new();
    private readonly Stopwatch clock = new();
    private readonly RealtekCodec codec = new();
    private RealtekRouting? routing;
    private int offset;
    private long lastRead, lastVerify;
    private bool disposed;
    public int BufferSize => stream.Length;

    public void Open()
    {
        var layout = codec.Inspect();
        if (!layout.Pins.Contains(jack.Node) || codec.Jack(jack.Node).WithPlugStatus(codec) != jack)
            throw new InvalidOperationException("The selected Realtek device changed. Refresh the inputs.");
        if (jack.FixedSpeaker && !AnalogJacks.MatchesSpeaker(jack.Filter, JackInspector.Scan().Speakers))
            throw new InvalidOperationException("The integrated speaker endpoint changed. Run Jack check again.");
        routing = new RealtekRouting(codec, layout, jack, boost);
        routing.Prepare();
        stream.Prepare(jack.Filter.Path);
        if (stream.State() != 0) throw new InvalidOperationException("The Realtek recording stream is busy.");
        routing.SwitchJack();
        stream.Run();
        Thread.Sleep(80);
        routing.Select();
        Thread.Sleep(75);
        routing.Verify();
        offset = stream.Position();
        clock.Start();
    }

    public int Read(byte[] buffer)
    {
        if (clock.ElapsedMilliseconds - lastVerify >= 100)
        {
            routing!.Verify();
            lastVerify = clock.ElapsedMilliseconds;
        }
        int n = stream.Read(ref offset, buffer);
        long now = clock.ElapsedMilliseconds;
        if ((now - lastRead) * 192 >= BufferSize)
            throw new TimeoutException("Analog capture stalled or overran its buffer. Repeat the recording.");
        if (n > 0) lastRead = now;
        return n;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            try { routing?.Release(); }
            finally
            {
                try { stream.Dispose(); }
                finally
                {
                    try { routing?.RestoreGain(); }
                    finally { routing?.RestoreSpeaker(); }
                }
            }
        }
        finally { codec.Dispose(); }
    }
}
