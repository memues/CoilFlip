using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OrbitSoundCapture;

/// <summary>A user-selected physical input with interleaved stereo PCM16 at 48 kHz.</summary>
internal interface IDirectLine : IDisposable
{
    int BufferSize { get; }
    void Open();
    int Read(byte[] buffer);
}

/// <summary>Capture the selected analog endpoint. Never open the default recording endpoint.</summary>
public sealed class LineInput : IDisposable
{
    public const int AutoChannel = -1;
    public const int MaxChannels = 64;

    public static string ChannelName(int index) => index switch
    {
        AutoChannel => "Auto (first pair)",
        0 => "Left",
        1 => "Right",
        >= 2 and < MaxChannels => $"Channel {index + 1}",
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    private static readonly Guid LineJack = new("DFF21FE3-F70F-11D0-B917-00A0C9223196");
    private static readonly string[] Excluded = new[]
    {
        "hdmi", "displayport", "spdif",
        "mic", "mikrofon", "headset", "headphone", "earphone", "kulaklik", "handsfree",
        "stereomix", "karistirici", "karisim", "mix", "whatyouhear", "whatuhear",
        "loopback", "geridongu", "virtual", "sanal", "cable", "voicemeeter", "voicemod",
        "broadcast", "streaming", "webcam", "camera", "kamera", "bluetooth", "speaker", "hoparlor",
        "line out", "line-level out", "output", "hat çıkışı", "ses çıkışı", "line-ausgang", "sortie ligne",
        "salida de línea", "saída de linha", "uscita linea", "линейный выход", "线路输出", "ライン出力",
        "mikro", "virtuell", "virtuel", "virtuaal", "wirtual", "schleife", "mezclaestereo",
        "микрофон", "микшер", "гарнитур", "виртуал", "麦克风", "麥克風", "虚拟", "虛擬", "混音",
        "マイク", "仮想", "ステレオミキサー", "ループバック", "마이크", "가상", "스테레오믹스", "ميكروفون"
    }.Select(Normalize).ToArray();
    private static readonly HashSet<string> LineNames = new(new[]
    {
        "Line", "Line In", "Line Input", "Line Inputs", "Line Connector", "Line Level In", "Line Level Input",
        "Analog Line In", "Analog Line Input", "Stereo Line In", "Stereo Line Input", "Rear Line In",
        "Rear Panel Line In", "Rear Panel Line Input", "Front Panel Line In", "Front Panel Line Input",
        "Line In Rear Panel", "Line In Front Panel", "External Line In", "External Line Input",
        "Line In L/R", "Analog Line In L/R", "Line In Left", "Line In Right", "Line In Stereo",
        "Rear Line Input", "Front Line In", "Front Line Input", "Line In Rear", "Line In Front",
        "Hat Girişi", "Hat Giriş", "Arka Hat Girişi", "Ön Hat Girişi", "Hat Girişi Arka", "Hat Girişi Ön",
        "Line-Eingang", "Line-Eingang hinten", "Line-Eingang vorne", "Line-Eingang vorn",
        "Entrée ligne", "Entrée de ligne", "Entrée ligne arrière", "Entrée ligne avant", "Entrada de línea",
        "Entrada de línea trasera", "Entrada de línea frontal", "Entrada de linha traseira",
        "Entrada de linha frontal", "Arka panel hat girişi", "Ön panel hat girişi",
        "Entrada línea", "Entrada de linha", "Ingresso linea", "Ingresso di linea", "Lijningang",
        "Linjeingång", "Linje inn", "Linjeindgang", "Linjatulo", "Wejście liniowe", "Linkový vstup",
        "Vonalbemenet", "Είσοδος γραμμής", "Линейный вход", "Лінійний вхід", "مدخل الخط",
        "Liniový vstup", "Intrare linie", "Lijninvoer", "Linjeinngang",
        "Vhod za linijo", "Ulaz linije", "Линеен вход", "Линейный вход на задней панели",
        "线路输入", "線路輸入", "线路输入端口", "音源輸入", "ライン入力", "ライン イン", "라인 입력", "라인 인"
    }.Select(Normalize), StringComparer.Ordinal);
    private static readonly string[] GreenJackLabels = new[]
    {
        "Green", "Green Jack", "Green Connector", "Rear Green", "Rear Green Jack", "Front Green Jack",
        "Green Port", "Rear Green Port", "Front Green Port", "Lime", "Lime Jack", "Rear Lime Jack",
        "Yeşil", "Yeşil Jak", "Yeşil Soket", "Arka Yeşil Jak", "Ön Yeşil Jak",
        "Grüne Buchse", "Prise verte", "Conector verde", "Presa verde", "Зелёный разъём",
        "绿色插孔", "綠色插孔", "緑色ジャック"
    }.Select(Normalize).ToArray();

    private Session? current;
    private bool disposed;
    public bool Running => current?.Worker.IsAlive == true;
    public event Action<Exception>? Failed;

    internal static string Normalize(string text)
    {
        var chars = text.Normalize(NormalizationForm.FormKD).ToLowerInvariant().Replace('ı', 'i');
        return new string(chars.Where(char.IsLetterOrDigit).ToArray()).Normalize(NormalizationForm.FormC);
    }

    internal static bool ConflictingLineLabels(string name, string desc, string model) =>
        Excluded.Any(term => name.Contains(term) || desc.Contains(term) || model.Contains(term));

    // An explicit Line In name may have a color qualifier after retasking.
    private static bool IsLineName(string text)
    {
        static string Part(string value) => Regex.Replace(Normalize(value), @"^\d+|\d+$", "");
        static bool NamedLine(string value) => value != "line" && LineNames.Contains(value);

        var parts = text.Normalize(NormalizationForm.FormKC).Split('(', ')');
        string name = Part(parts[0]);
        if (LineNames.Contains(name)) return true;
        foreach (string jack in GreenJackLabels)
        {
            if (name == jack && parts.Length >= 3 && NamedLine(Part(parts[1]))) return true;
            if (name.StartsWith(jack, StringComparison.Ordinal) && NamedLine(name[jack.Length..])) return true;
            if (name.EndsWith(jack, StringComparison.Ordinal) && NamedLine(name[..^jack.Length])) return true;
        }
        return false;
    }

    internal static bool HardwareController(string? controller) =>
        controller != null && Regex.IsMatch(controller, @"^(?:\{\d+\}\.)?(?:(?:HD|INTEL)AUDIO\\FUNC_01&VEN_[0-9A-F]{4}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}|PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool RealtekController(string? controller) =>
        controller != null && Regex.IsMatch(controller, @"^(?:\{\d+\}\.)?(?:HD|INTEL)AUDIO\\FUNC_01&VEN_10EC&DEV_[0-9A-F]{4}(?:[&\\]|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Interpret an exact jack name only after Windows identifies a single
    // connected analog Line In. Remove just the adapter and connector qualifiers.
    private static bool MatchesJackColor(string value, string model, string color)
    {
        if (value.EndsWith(model, StringComparison.Ordinal)) value = value[..^model.Length];
        if (LineNames.Contains(value)) return true;
        value = Regex.Replace(value, @"^(?:frontpanel|rearpanel|front|rear|arkapanel|onpanel|arka|on)|(?:connector|jack|port|jak|soket)$", "");
        return color switch
        {
            "Green" => value is "green" or "lime" or "yesil",
            "Blue" => value is "blue" or "lightblue" or "mavi" or "acikmavi",
            "Black" => value is "black" or "siyah",
            "Gray" => value is "gray" or "grey" or "gri",
            "Orange" => value is "orange" or "turuncu",
            "Pink" => value is "pink" or "pembe",
            "White" => value is "white" or "beyaz",
            _ => false
        };
    }

    internal static bool Eligible(DataFlow flow, DeviceState state, object? formFactor, string? jack,
        string? controller, string? label, string? description, string? adapter,
        Func<IReadOnlyList<JackInfo>>? topology = null) =>
        state == DeviceState.Active && HasLineIdentity(flow, formFactor, jack, controller, label,
            description, adapter, topology);

    // Also used for inactive devices in Jack check. This alone never grants access.
    private static bool HasLineIdentity(DataFlow flow, object? formFactor, string? jack,
        string? controller, string? label, string? description, string? adapter,
        Func<IReadOnlyList<JackInfo>>? topology)
    {
        if (flow != DataFlow.Capture || formFactor is not (2u or 2) ||
            !Guid.TryParse(jack, out var pin) || pin != LineJack || !HardwareController(controller) ||
            string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(description) ||
            string.IsNullOrWhiteSpace(adapter)) return false;

        var name = Normalize(label);
        var desc = Normalize(description);
        var model = Normalize(adapter);
        if (ConflictingLineLabels(name, desc, model)) return false;
        bool realtek = RealtekController(controller);
        // A USB interface may expose its own analog line input. A Realtek HDA
        // endpoint carrying a USB label has conflicting controller metadata.
        if (realtek && (name.Contains("usb") || desc.Contains("usb") || model.Contains("usb")))
            return false;
        bool named = IsLineName(label), described = IsLineName(description);
        // EPcxConnectionType: optical and other digital connections contradict
        // an analog Line In label. Missing topology still permits manual use.
        if (named && described) return topology == null || !topology().Any(p => p.ConnectionType is 5 or 6);

        // Some drivers expose only the color after reassignment. Require an
        // exact alias, a physical line pin and independent adapter confirmation.
        bool GreenAlias(string value) => GreenJackLabels.Any(alias =>
            value == alias || value == alias + model);
        bool green = (named || GreenAlias(name)) && (described || GreenAlias(desc));
        if (topology == null || (!green && !realtek)) return false;
        var ports = topology();
        if (green && JackInspector.IsSingleGreenJack(ports)) return true;
        if (!JackInspector.ConfirmedRealtekLine(controller, ports)) return false;
        string color = JackInspector.ColorName(ports[0].ColorRef);
        return MatchesJackColor(name, model, color) && MatchesJackColor(desc, model, color);
    }

    internal static bool MatchesLine(MMDevice device, IReadOnlyList<JackInfo>? diagnosticPorts = null)
    {
        var properties = device.Properties;
        var form = properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor]?.Value;
        if (form is not (2u or 2)) return false;
        var jack = properties[PropertyKeys.PKEY_AudioEndpoint_JackSubType]?.Value as string;
        var controller = properties[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value as string;
        var desc = properties[PropertyKeys.PKEY_Device_DeviceDesc]?.Value as string;
        var adapter = device.DeviceFriendlyName;
        var label = device.FriendlyName;
        if (diagnosticPorts != null)
            return HasLineIdentity(device.DataFlow, form, jack, controller, label, desc, adapter, () => diagnosticPorts);
        return Eligible(device.DataFlow, device.State, form, jack, controller, label, desc, adapter,
            () => JackTopology.Read(device.ID));
    }

    // This more general path always requires independent topology evidence.
    // Do not widen the old string-ID API, default green selection or streaming.
    internal static AnalogInput? ReadAnalog(MMDevice device, IReadOnlyList<JackInfo> ports)
    {
        var p = device.Properties;
        return AnalogInput.Identify(device.DataFlow, device.State,
            p[PropertyKeys.PKEY_AudioEndpoint_FormFactor]?.Value,
            p[PropertyKeys.PKEY_AudioEndpoint_JackSubType]?.Value as string,
            p[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value as string, device.FriendlyName,
            p[PropertyKeys.PKEY_Device_DeviceDesc]?.Value as string, device.DeviceFriendlyName, ports);
    }

    internal static Endpoint AdditionalEndpoint(string id, string name, AnalogInput input) =>
        new(id, $"{input.Role} · {input.Location} · {name}", false)
        {
            Analog = input,
            ManualOnly = input.IsMicrophone || input.IsTransducer || input.Port.PresenceDetection != true
        };

    private static bool Verified(MMDevice device, Endpoint input)
    {
        try
        {
            if (device.ID != input.Id || device.DataFlow != DataFlow.Capture || device.State != DeviceState.Active)
                return false;
            if (input.Analog != null)
                return !input.RequireGreen && !input.RequireRealtekLine &&
                    ReadAnalog(device, JackTopology.Read(device.ID)) == input.Analog;
            var ports = JackTopology.Read(device.ID);
            if (ports is [{ PresenceDetection: true, Connected: false }]) return false;
            if (input.RequireGreen && !JackInspector.ConfirmedGreen(ports)) return false;
            if (input.RequireRealtekLine && !JackInspector.ConfirmedRealtekLine(
                device.Properties[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value as string, ports)) return false;
            return MatchesLine(device, ports);
        }
        catch (Exception) { return false; } // No positive identification, no access.
    }

    public static IReadOnlyList<Endpoint> Devices() => Enumerate(false);
    internal static IReadOnlyList<Endpoint> AnalogDevices() => Enumerate(true);

    private static IReadOnlyList<Endpoint> Enumerate(bool includeAnalog)
    {
        var result = new List<Endpoint>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    try
                    {
                        string id = device.ID;
                        string name = device.FriendlyName;
                        var ports = JackTopology.Read(id);
                        if (MatchesLine(device, ports))
                        {
                            if (ports is [{ PresenceDetection: true, Connected: false }]) continue;
                            string label = ports is [var port] ? $"Line In · {JackInspector.Location(port)} · {name}" : name;
                            result.Add(new(id, label, false));
                        }
                        else if (includeAnalog && ReadAnalog(device, ports) is { } analog)
                            result.Add(AdditionalEndpoint(id, name, analog));
                    }
                    catch (Exception) { /* A removed or unreadable endpoint does not hide other jacks. */ }
                }
            }
            return result.OrderBy(e => e.Label).ToArray();
        }
        catch (Exception ex) { throw Error(ex); }
    }

    private static MMDevice Resolve(Endpoint input)
    {
        if (string.IsNullOrWhiteSpace(input.Id)) throw new ArgumentException("Select an analog input.", nameof(input));
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            if (Verified(device, input)) return device;
            device.Dispose();
        }
        throw new InvalidOperationException("The selected analog input is unavailable. Check the connection and refresh.");
    }

    public static string Format(string id) => Describe(id).Description;

    public static (string Description, int Channels) Describe(string id, bool requireGreen = false) =>
        Describe(new Endpoint(id, "", false) { RequireGreen = requireGreen });

    internal static (string Description, int Channels) Describe(Endpoint input)
    {
        if (input.OpenDirect != null) return ("48 kHz · 2 ch · 16-bit", 2);
        try
        {
            using var device = Resolve(input);
            using var client = device.AudioClient;
            var format = client.MixFormat;
            string khz = (format.SampleRate / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
            return ($"{khz} kHz · {format.Channels} ch · {format.BitsPerSample}-bit", format.Channels);
        }
        catch (Exception ex) { throw Error(ex); }
    }

    // Control on the UI thread. The callback receives owned arrays on a worker thread.
    public void Start(string id, Action<float[]> onMono, int channel = 0) =>
        StartStream(new(id, "", false), onMono, channel, null);

    internal void Start(Endpoint input, Action<float[]> onMono, int channel) =>
        StartStream(input, onMono, channel, null);

    internal void StartPair(Endpoint input, Action<float[]> left, Action<float[]> right)
    {
        ArgumentNullException.ThrowIfNull(right);
        StartStream(input, left, 0, right);
    }

    // Both channels from the same packet and clock. Used only for a user-initiated stereo comparison.
    public void StartPair(string id, Action<float[]> left, Action<float[]> right, bool requireGreen = false)
    {
        ArgumentNullException.ThrowIfNull(right);
        StartStream(new(id, "", false) { RequireGreen = requireGreen }, left, 0, right);
    }

    public int Interruptions { get; private set; }
    internal Exception? LastError { get; private set; }

    private void StartStream(Endpoint input, Action<float[]> onMono, int channel, Action<float[]>? right)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (string.IsNullOrWhiteSpace(input.Id)) throw new ArgumentException("Select an analog input.", nameof(input));
        var direct = input.OpenDirect;
        ArgumentNullException.ThrowIfNull(onMono);
        if (channel is < AutoChannel or >= MaxChannels) throw new ArgumentOutOfRangeException(nameof(channel));
        if (direct != null && channel > 1) throw new ArgumentOutOfRangeException(nameof(channel));
        Stop();
        Interruptions = 0;
        LastError = null;
        var context = SynchronizationContext.Current;
        var session = new Session(input);
        session.Worker = new Thread(() =>
        {
            try
            {
                if (direct != null) session.RunDirect(direct, channel, onMono, right);
                else session.Run(channel, onMono, right, () => Interruptions++);
            }
            catch (Exception ex)
            {
                // Stop joins the thread after clearing current. Surface a failure
                // during teardown (notably speaker restoration) even in that case.
                session.Failure = Error(ex);
                void Report(object? _)
                {
                    if (ReferenceEquals(current, session)) Failed?.Invoke(session.Failure);
                }
                if (context == null) ThreadPool.QueueUserWorkItem(Report);
                else context.Post(Report, null);
            }
        }) { IsBackground = true, Name = "Line In", Priority = ThreadPriority.AboveNormal };
        if (direct != null) session.Worker.SetApartmentState(ApartmentState.STA);
        current = session;
        session.Worker.Start();
    }

    private sealed class Session(Endpoint input)
    {
        public Thread Worker = null!;
        public Exception? Failure;
        public volatile bool StopRequested;

        public void RunDirect(Func<IDirectLine> create, int channel, Action<float[]> send, Action<float[]>? right)
        {
            if (StopRequested) return;
            using var source = create();
            source.Open();
            var bytes = new byte[source.BufferSize];
            var format = new WaveFormat(48_000, 16, 2);
            var auto = channel == AutoChannel ? new AutoPair(send) : null;
            var first = new ChannelStream(format, Math.Max(0, channel), auto == null ? send : auto.Left);
            if (auto != null) right = auto.Right;
            var second = right == null ? null : new ChannelStream(format, 1, right);
            try
            {
                while (!StopRequested)
                {
                    Thread.Sleep(8);
                    if (StopRequested) break;
                    int n = source.Read(bytes);
                    if (n == 0 || StopRequested) continue;
                    var block = bytes.AsSpan(0, n);
                    first.Push(block);
                    second?.Push(block);
                }
                first.Finish();
                second?.Finish();
                auto?.Finish();
            }
            finally { Array.Clear(bytes); }
        }

        public void Run(int channel, Action<float[]> send, Action<float[]>? right, Action discontinuity)
        {
            if (StopRequested) return;
            using var device = Resolve(input);
            using var client = device.AudioClient;
            var format = client.MixFormat;
            // Auto uses only the first pair, or the sole mono channel. Both
            // resamplers see identical packet boundaries and share a clock.
            var auto = channel == AutoChannel && format.Channels >= 2 ? new AutoPair(send) : null;
            var stream = new ChannelStream(format, Math.Max(0, channel), auto == null ? send : auto.Left);
            if (auto != null) right = auto.Right;
            var other = right == null ? null : new ChannelStream(format, 1, right);
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None,
                TimeSpan.FromMilliseconds(500).Ticks, 0, format, Guid.Empty);
            var packets = client.AudioCaptureClient;
            var bytes = new byte[checked(client.BufferSize * format.BlockAlign)];
            if (StopRequested) return;
            if (!Verified(device, input))
                throw new InvalidOperationException("The selected analog input has changed.");
            client.Start();
            try
            {
                var clock = Stopwatch.StartNew();
                long lastPacket = 0, checkedAt = 0;
                bool first = true;
                while (!StopRequested)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastPacket > 1000) throw new TimeoutException("The selected input stopped sending data.");
                    if (now - checkedAt >= 500)
                    {
                        // Re-read current endpoint properties in case the jack was reassigned.
                        if (!Verified(device, input))
                            throw new InvalidOperationException("The selected input changed or was unplugged.");
                        checkedAt = now;
                    }
                    if (packets.GetNextPacketSize() == 0) { Thread.Sleep(6); continue; }
                    var ptr = packets.GetBuffer(out int frames, out var status);
                    if (frames == 0) continue;
                    bool silent = (status & AudioClientBufferFlags.Silent) != 0;
                    int length = checked(frames * format.BlockAlign);
                    try
                    {
                        if (!silent) Marshal.Copy(ptr, bytes, 0, length);
                    }
                    finally { packets.ReleaseBuffer(frames); }
                    // Do not replace missing frames. An interrupted take is marked inconclusive.
                    if (!first && (status & AudioClientBufferFlags.DataDiscontinuity) != 0) discontinuity();
                    first = false;
                    lastPacket = now;
                    if (silent) stream.Silence(frames, other);
                    else
                    {
                        stream.Push(bytes.AsSpan(0, length));
                        other?.Push(bytes.AsSpan(0, length));
                    }
                }
            }
            finally { client.Stop(); }
            stream.Finish();
            other?.Finish();
            auto?.Finish();
        }
    }

    // Extract only the selected channel's bytes before conversion. The shared mono
    // resampler never sees the other channel and no missing packets are synthesized.
    internal sealed class ChannelStream
    {
        private readonly WasapiEngine.MonoStream mono;
        private readonly int stride, width, offset, silentChunk;
        private byte[] selected = [];

        public ChannelStream(WaveFormat source, int channel, Action<float[]> send)
        {
            var format = source.AsStandardWaveFormat();
            if (format.Channels is < 1 or > MaxChannels || channel < 0 || channel >= format.Channels)
                throw new InvalidDataException("The selected Line In channel is unavailable. Check the input format.");
            stride = format.BlockAlign;
            width = format.BitsPerSample / 8;
            offset = channel * width;
            if (stride != width * format.Channels || width == 0)
                throw new InvalidDataException("Unsupported Line In audio format.");
            var single = WaveFormat.CreateCustomFormat(format.Encoding, format.SampleRate, 1,
                checked(format.SampleRate * width), width, format.BitsPerSample);
            mono = new WasapiEngine.MonoStream(single, send);
            silentChunk = format.SampleRate / 20;
        }

        public void Push(ReadOnlySpan<byte> packet)
        {
            if (packet.Length % stride != 0) throw new InvalidDataException("Incomplete Line In audio packet.");
            if (stride == width) { mono.Push(packet); return; }
            int count = packet.Length / stride;
            if (selected.Length < count * width) selected = new byte[count * width];
            for (int i = 0; i < count; i++)
                packet.Slice(i * stride + offset, width).CopyTo(selected.AsSpan(i * width));
            mono.Push(selected.AsSpan(0, count * width));
        }

        public void Silence(int frames, ChannelStream? other)
        {
            // MonoStream splits silence into 50 ms chunks. Pair each left
            // callback with its right counterpart before sending the next.
            while (frames > 0)
            {
                int n = Math.Min(frames, silentChunk);
                mono.Silence(n);
                other?.mono.Silence(n);
                frames -= n;
            }
        }

        public void Finish() => mono.Finish();
    }

    public void Stop()
    {
        var session = Interlocked.Exchange(ref current, null);
        if (session == null) return;
        session.StopRequested = true;
        if (session.Worker != Thread.CurrentThread && session.Worker.IsAlive) session.Worker.Join();
        LastError = session.Failure;
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
    }

    private static Exception Error(Exception ex) => ex switch
    {
        InvalidDataException or InvalidOperationException or TimeoutException or ArgumentException => ex,
        _ => new IOException($"The analog input could not be opened or was disconnected (0x{ex.HResult:X8}).", ex)
    };
}
