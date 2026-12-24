using NAudio.CoreAudioApi;

namespace OrbitSoundCapture;

internal sealed record JackRow(string DeviceName, string Location, string ColorName, string ColorHex,
    string Role, string Status, bool CanUse, string? InputId, bool ConfirmedGreen = false,
    bool RearGreen = false, bool ConfirmedRealtekLine = false);

internal enum SpeakerConnection { Unknown, External, Integrated, Shared }

internal sealed record SpeakerOutput(DeviceState State, SpeakerConnection Connection)
{
    // EPxcPortConnection in the Windows SDK. An integrated port describes
    // the render endpoint only. No input is inferred from its name or location.
    internal static SpeakerOutput Inspect(DeviceState state, IReadOnlyList<JackInfo> jacks)
    {
        var kind = jacks.Count == 0 || jacks.Any(p => p.PortConnection is < 0 or > 2)
            ? SpeakerConnection.Unknown
            : jacks.Any(p => p.PortConnection == 2) ||
              (jacks.Any(p => p.PortConnection == 1) && jacks.Any(p => p.PortConnection == 0))
            ? SpeakerConnection.Shared
            : jacks.All(p => p.PortConnection == 1)
            ? SpeakerConnection.Integrated : SpeakerConnection.External;
        return new(state, kind);
    }
}

internal sealed record JackReport(string Summary, IReadOnlyList<JackRow> Ports, string? PreferredGreenId = null)
{
    internal IReadOnlyList<SpeakerOutput> Speakers { get; init; } = [];

    internal string SpeakerSummary
    {
        get
        {
            var active = Speakers.Where(p => p.State == DeviceState.Active).Select(p => p.Connection).ToList();
            if (active.Contains(SpeakerConnection.Integrated))
                return "Integrated speaker output detected. No recording path from that speaker is confirmed.";
            if (active.Contains(SpeakerConnection.Shared))
                return "An output serves integrated speakers and a jack. This does not identify a speaker input.";
            if (active.Contains(SpeakerConnection.Unknown))
                return "Speaker location unknown. The driver did not identify all connectors.";
            return active.Count == 0
                ? "No active speaker output identified. Built-in speaker support is unknown."
                : "Only external speaker jacks identified on active outputs. No built-in speaker confirmed.";
        }
    }

    internal string RearSummary
    {
        get
        {
            var rear = Ports.Where(p => p.RearGreen).ToArray();
            if (rear.Length == 0) return "No rear green 3.5 mm jack identified.";
            if (!rear.Any(p => p.Role == "Line In"))
                return "Windows lists rear green only as an output. Check the Speaker tab for compatible analog inputs.";
            if (!rear.Any(p => p.ConfirmedGreen)) return "No confirmed rear green Line In connection.";
            if (rear.Count(p => p.ConfirmedGreen) > 1) return "Multiple connected rear green inputs. Choose by ID.";
            return rear.Any(p => p.Role == "Output")
                ? "Input and output roles appear in the rear list. Same-socket operation is unverified."
                : "A rear green Line In is connected. No matching output is listed.";
        }
    }

    // Validate the same endpoint in a fresh device list. Never use list order
    // or the Windows default recording device to break a tie.
    internal Endpoint? PreferredGreen(IReadOnlyList<Endpoint> devices)
    {
        if (string.IsNullOrWhiteSpace(PreferredGreenId)) return null;
        var matches = devices.Where(d => d.Id == PreferredGreenId).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] with { RequireGreen = true } : null;
    }

    // Desktop fallback only. Do not resolve an ambiguous green selection by
    // choosing a different color, or silently replace a stale preferred endpoint.
    internal Endpoint? PreferredRealtekLine(IReadOnlyList<Endpoint> devices)
    {
        if (PreferredGreenId != null || Ports.Any(p => p.CanUse && p.ColorName == "Green")) return null;
        var candidates = Ports.Where(p => p.CanUse && p.ConfirmedRealtekLine).Take(2).ToArray();
        if (candidates is not [{ InputId: string id }] || string.IsNullOrWhiteSpace(id)) return null;
        var matches = devices.Where(d => d.Id == id).Take(2).ToArray();
        return matches is [{ OpenDirect: null } input] ? input with { RequireRealtekLine = true } : null;
    }

    internal bool GreenOutputOnly => Ports.Any(p => p.ColorName == "Green" && p.Role == "Output")
        && !Ports.Any(p => p.ColorName == "Green" && p.Role == "Line In");
}

/// <summary>Combines Windows endpoint roles with the physical jacks reported by the adapter.</summary>
internal static class JackInspector
{
    // KSJACK_DESCRIPTION uses 0x00RRGGBB for the physical connector.
    internal static string ColorName(uint raw)
    {
        int r = (int)(raw >> 16) & 255, g = (int)(raw >> 8) & 255, b = (int)raw & 255;
        if (raw == 0 || raw > 0xffffff) return "Unknown color";
        if (g >= 80 && g >= r + 36 && g >= b + 36) return "Green";
        if (b >= 80 && b >= r + 36 && b >= g + 12) return "Blue";
        if (r >= 160 && b >= 90 && r >= g + 25 && r >= b + 15) return "Pink";
        if (r >= 160 && g >= 60 && b < 80 && r >= g + 40) return "Orange";
        if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 16)
            return r < 60 ? "Black" : r > 218 ? "White" : "Gray";
        return $"#{raw:X6}";
    }

    private static bool AnalogJack(JackInfo port) => port.PortConnection is 0 or 2 &&
        port.ConnectionType is 1 or 2 or 4 or 7 or 8 or 9 or 11;

    internal static bool IsSingleGreenJack(IReadOnlyList<JackInfo> ports) =>
        ports is [{ ConnectionType: 1, PortConnection: 0 } port] &&
        ColorName(port.ColorRef) == "Green" && (port.PresenceDetection != true || port.Connected);

    internal static bool ConfirmedGreen(IReadOnlyList<JackInfo> ports) =>
        IsSingleGreenJack(ports) && ports[0] is { PresenceDetection: true, Connected: true };

    internal static bool ConfirmedRealtekLine(string? controller, IReadOnlyList<JackInfo> ports) =>
        LineInput.RealtekController(controller) &&
        ports is [{ ConnectionType: 1, PortConnection: 0, PresenceDetection: true, Connected: true }];

    private static string Location(JackInfo port)
    {
        string location = port.GeoLocation switch
        {
            1 or 7 => "Rear", 2 => "Front", 3 => "Left", 4 => "Right", 5 => "Top", 6 => "Bottom",
            _ => "Location unknown"
        };
        string type = port.ConnectionType switch
        {
            1 => "3.5 mm", 2 => "6.35 mm", 4 => "RCA", 8 => "DIN", 9 => "XLR", 11 => "Combo", _ => "Analog"
        };
        return $"{location} · {type}";
    }

    // An input ID is issued for the endpoint, never an assumed channel of a shared connector.
    internal static IEnumerable<JackRow> Rows(string deviceName, string? verifiedLineId, DeviceState state,
        IReadOnlyList<JackInfo> ports, string? controller = null)
    {
        bool line = verifiedLineId != null;
        if (ports.Count == 0 && line && state != DeviceState.NotPresent)
        {
            bool active = state == DeviceState.Active;
            yield return new(deviceName, "Jack data unavailable", "Unknown color", "#878798", "Line In",
                active ? "Active" : state == DeviceState.Disabled ? "Disabled" : "Unavailable", active,
                active ? verifiedLineId : null);
        }
        foreach (var port in ports.Where(AnalogJack))
        {
            bool detected = port.PresenceDetection == true;
            bool shared = line && ports.Count != 1;
            bool usable = line && state == DeviceState.Active && !shared && (!detected || port.Connected);
            string status = state switch
            {
                DeviceState.Disabled => "Disabled",
                DeviceState.Unplugged => "Unplugged",
                _ when detected && !port.Connected => "Unplugged",
                _ when state != DeviceState.Active => "Unavailable",
                _ when shared => "Shared input",
                _ when !detected => "Active · plug unknown",
                _ => "Connected"
            };
            var color = ColorName(port.ColorRef);
            yield return new(deviceName, Location(port), color,
                color == "Unknown color" ? "#878798" : $"#{port.ColorRef:X6}", line ? "Line In" : "Output",
                status, usable, usable ? verifiedLineId : null, usable && ConfirmedGreen(ports),
                color == "Green" && port is { ConnectionType: 1, PortConnection: 0, GeoLocation: 1 or 7 },
                usable && ConfirmedRealtekLine(controller, ports));
        }
    }

    internal static JackReport Report(IEnumerable<JackRow> source)
    {
        var rows = source.OrderByDescending(r => r.ColorName == "Green").ThenByDescending(r => r.CanUse)
            .ThenBy(r => r.DeviceName).ThenBy(r => r.Location).ToArray();
        var green = rows.Where(r => r.ColorName == "Green").ToArray();
        var candidates = green.Where(r => r.CanUse).ToArray();
        var preferred = candidates is [{ ConfirmedGreen: true, InputId: string id }] ? id : null;
        string summary = preferred != null
            ? "One connected green Line In is available. CoilFlip prefers this jack by default."
            : candidates.Length > 1
            ? "Multiple green inputs are available. Choose the one you connected."
            : candidates.Length == 1
            ? "A green input is listed but the connection is unconfirmed. Check the jack and select it manually."
            : green.Any(r => r.Role == "Line In")
            ? "A green Line In is listed but unavailable for individual selection."
            : green.Length != 0
            ? "Windows reports the green jacks as outputs. The Speaker tab checks for supported analog inputs."
            : "No green Line In identified. Some drivers do not report jack colors.";
        return new(summary, rows, preferred);
    }

    internal static JackReport Scan()
    {
        var rows = new List<JackRow>();
        var speakers = new List<SpeakerOutput>();
        using var enumerator = new MMDeviceEnumerator();
        // Some HD Audio drivers report unplugged analog pins as NotPresent.
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.All))
        {
            using (device)
            {
                try
                {
                    var properties = device.Properties;
                    var form = properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor]?.Value;
                    bool input = device.DataFlow == DataFlow.Capture;
                    if (input ? form is not (2u or 2) : form is not (1u or 1 or 2u or 2 or 3u or 3)) continue;
                    var controller = properties[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value as string;
                    bool hardware = LineInput.HardwareController(controller);
                    bool speaker = !input && form is (1u or 1) && device.State != DeviceState.NotPresent;
                    if (!hardware && !speaker) continue;
                    string id = device.ID;
                    var ports = JackTopology.Read(id);
                    if (speaker)
                        speakers.Add(hardware ? SpeakerOutput.Inspect(device.State, ports)
                            : new SpeakerOutput(device.State, SpeakerConnection.Unknown));
                    if (!hardware) continue;
                    if (input && !LineInput.MatchesLine(device, ports)) continue;
                    rows.AddRange(Rows(device.FriendlyName, input ? id : null, device.State, ports, controller));
                }
                catch (Exception)
                {
                    // Endpoint removal and driver property failures must not imply an input.
                    continue;
                }
            }
        }
        return Report(rows) with { Speakers = speakers };
    }
}
