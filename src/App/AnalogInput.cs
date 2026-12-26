using NAudio.CoreAudioApi;

namespace OrbitSoundCapture;

/// <summary>An explicitly selected Windows capture path, identified independently of its display name.</summary>
internal sealed record AnalogInput(string Role, JackInfo Port, string Controller, Guid Pin)
{
    // KSNODETYPE_* in ksmedia.h. HEADSET_MICROPHONE aliases PERSONAL_MICROPHONE.
    private static Guid Node(ushort id) => new($"DFF2{id:X4}-F70F-11D0-B917-00A0C9223196");
    private static readonly Guid[] Microphones =
        [Node(0x1be1), Node(0x1be2), Node(0x1be3), Node(0x1be4)]; // Excludes both array types.
    private static readonly Guid Headset = Node(0x1de2);
    private static readonly Guid[] Speakers =
        [Node(0x1ce1), Node(0x1ce4), Node(0x1ce5), Node(0x1ce6), Node(0x1ce7)];
    private static readonly Guid Headphones = Node(0x1ce2);
    private static readonly Guid Analog = Node(0x1fe1);
    private static readonly Guid[] LinePins =
        [Node(0x1fe3), Node(0x1fe4), Node(0x20e7), Node(0x20e8)]; // Line, legacy, analog tape, phono.

    internal bool IsMicrophone => Pin == Headset || Microphones.Contains(Pin);
    internal bool IsTransducer => Pin == Headphones || Speakers.Contains(Pin);
    internal bool IsIntegrated => Port.PortConnection == 1;
    internal string Location => IsIntegrated ? "Built-in speaker" : JackInspector.Location(Port);

    // A label can contradict the hardware metadata, but can never grant capture.
    private static readonly string[] Excluded = new[]
    {
        "usb", "bluetooth", "handsfree", "hdmi", "displayport", "spdif", "optical", "digital audio", "digital output",
        "virtual", "sanal", "cable", "voicemeeter", "voicemod", "streaming", "broadcast", "webcam", "camera", "kamera",
        "loopback", "stereo mix", "wave out", "monitor of", "what u hear", "what you hear",
        "geri döngü", "stereo karışımı", "karıştırıcı", "schleife", "mezcla estéreo",
        "виртуал", "микшер", "虚拟", "虛擬", "混音", "仮想", "ループバック", "스테레오믹스", "가상",
        "mic array", "microphone array", "mikrofon dizisi", "array mic"
    }.Select(LineInput.Normalize).ToArray();

    internal static AnalogInput? Identify(DataFlow flow, DeviceState state, object? formFactor,
        string? jack, string? controller, string? label, string? description, string? adapter,
        IReadOnlyList<JackInfo> ports)
    {
        // KSJACK_DESCRIPTION reports IsConnected=true even without a plug sensor.
        // In that case this is only a manual choice, never evidence of a new plug.
        if (flow != DataFlow.Capture || state != DeviceState.Active ||
            !Guid.TryParse(jack, out Guid pin) || controller == null || !LineInput.HardwareController(controller) ||
            controller.Contains(@"USB\", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(adapter) ||
            ports is not [{ Connected: true, PortConnection: 0 or 1, ConnectionType: 1 or 2 or 4 or 7 or 8 or 9 or 11,
                GeoLocation: >= 0 and <= 14 and not (11 or 13), GenLocation: >= 0 and <= 3 } port])
            return null;

        bool integrated = port.PortConnection == 1;
        if (integrated ? port.ConnectionType != 7 || port.GenLocation > 1 || !Speakers.Contains(pin)
                       : port.GenLocation == 1 || port.GeoLocation == 9)
            return null;

        // Pair the EndpointFormFactor (mmdeviceapi.h) with the exact pin category.
        // A driver can expose an ANALOG_CONNECTOR as UnknownFormFactor. It must
        // already be active and have a single physical analog jack like all others.
        // The speaker pin may carry a playback reference only.
        string? role = formFactor switch
        {
            4 or 4u or 5 or 5u when pin == Headset || Microphones.Contains(pin) =>
                formFactor is 5 or 5u || pin == Headset ? "Headset mic" : "Mic jack",
            2 or 2u when LinePins.Contains(pin) => "Analog in",
            2 or 2u or 10 or 10u when pin == Analog => "Analog in",
            1 or 1u when Speakers.Contains(pin) => "Speaker feed",
            3 or 3u when pin == Headphones => "Headphone feed",
            _ => null
        };
        if (role == null) return null;

        var path = new AnalogInput(role, port, controller, pin);
        var name = LineInput.Normalize(label);
        var desc = LineInput.Normalize(description);
        var model = LineInput.Normalize(adapter);
        if (name.Length == 0 || desc.Length == 0 || model.Length == 0 ||
            Excluded.Any(term => name.Contains(term) || desc.Contains(term) || model.Contains(term))) return null;
        if (!path.IsMicrophone && !path.IsTransducer && LineInput.ConflictingLineLabels(name, desc, model)) return null;
        static bool BuiltIn(string text) => text.Contains("builtin") || text.Contains("internal") ||
            text.Contains("integrated") || text.Contains("dahili");
        static bool Microphone(string text) => text.Contains("microphone") || text.Contains("mikrofon") ||
            text.Contains("headsetmic") || text is "mic" or "micin";
        if (path.IsMicrophone && (BuiltIn(name) || BuiltIn(desc))) return null;
        if (path.IsTransducer && (Microphone(name) || Microphone(desc))) return null;
        return path;
    }
}
