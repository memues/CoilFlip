using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OrbitSoundCapture;

internal sealed record RealtekJack(RealtekFilter Filter, uint Address, uint Group, uint Node, uint Config)
{
    internal bool Available(IHdaReader h) => h.Get(Node, 0xf1c) == Config &&
        AnalogJacks.Eligible(Node, Config, h.Parameter(Node, 12), h.Get(Node, 0xf09),
            h.Get(Node, 0xf07), AnalogJacks.WasConverted(this));

    private string Panel => (Config >> 24) switch
    {
        1 or 7 => "Rear", 2 => "Front", 3 => "Left", 4 => "Right", 5 => "Top", 6 => "Bottom", _ => "External"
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
        return new($"coilflip:realtek/{Filter.Codec:x8}/{Filter.Subsystem:x8}/{Filter.Revision:x4}/{Address}/{Group}/{Node:x2}/{Config:x8}",
            $"{Panel} {Color} · Realtek {model}", false) { OpenDirect = () => new AnalogCapture(this) };
    }
}

/// <summary>Read-only discovery. The selected jack changes direction only during a user-started test or recording.</summary>
internal static class AnalogJacks
{
    // Remember a shared surround jack only for the current connection.
    private static readonly ConcurrentDictionary<RealtekJack, byte> converted = new();
    internal static void MarkConverted(RealtekJack jack) => converted[jack] = 0;
    internal static bool WasConverted(RealtekJack jack) => converted.ContainsKey(jack);
    internal static bool Plugged(uint sense) => sense != uint.MaxValue && (sense & 0x80000000) != 0;

    internal static bool External(uint config) =>
        (config >> 24) <= 7 && ((config >> 16) & 15) == 1 && (config & 0x100) == 0;

    internal static bool Eligible(uint node, uint config, uint caps, uint sense, uint control, bool converted = false)
    {
        // External 3.5 mm jack only. No internal speakers, digital outputs, missing presence or biased microphones.
        if (node is < 2 or > 127 || !External(config) || caps == uint.MaxValue ||
            (caps & 0x34) != 0x34 || !Plugged(sense))
            return false;
        uint role = (config >> 20) & 15;
        bool playback = role is 0 or 1 or 2;
        if (control is 0x40 or 0xc0) return playback || role is 8 or 10;
        return control == 0x20 && (playback || (converted && role is 8 or 10));
    }

    internal static IReadOnlyList<Endpoint> Discover() => Inspect().Devices;

    internal static (IReadOnlyList<Endpoint> Devices, string Status) Inspect()
    {
        const string fallback = "No compatible Realtek output detected. Use a verified Windows Line In if available.";
        if (!Environment.Is64BitProcess) return ([], fallback);
        try
        {
            using var codec = new RealtekCodec();
            var layout = codec.Inspect();
            var external = layout.Pins.Select(codec.Jack).Where(jack => External(jack.Config)).ToArray();
            var jacks = external.Where(jack => jack.Available(codec))
                .OrderBy(jack => jack.Priority).ToArray();
            foreach (var previous in converted.Keys)
                if (!jacks.Contains(previous)) converted.TryRemove(previous, out _);
            var devices = jacks.Select(jack => jack.Endpoint()).ToArray();
            string status = devices.Length != 0
                ? "Available in Speaker · " + string.Join(", ", devices.Select(d => d.Label))
                : external.Any(j => ((j.Config >> 20) & 15) is 0 or 1 or 2)
                ? "Connect passive headphones to a compatible Realtek output, then refresh."
                : fallback;
            return (devices, status);
        }
        catch (Exception)
        {
            // Standard Windows Line In remains available without vendor controls or a supported graph.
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
    internal RealtekJack Jack(uint node) => new(filter, address, group, node, Get(node, 0xf1c));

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

internal sealed class AnalogCapture(RealtekJack jack) : IDirectLine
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
        if (!layout.Pins.Contains(jack.Node) || codec.Jack(jack.Node) != jack)
            throw new InvalidOperationException("The selected Realtek device changed. Refresh the inputs.");
        routing = new RealtekRouting(codec, layout, jack);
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
                stream.Dispose();
                routing?.RestoreGain();
            }
        }
        finally { codec.Dispose(); }
    }
}
