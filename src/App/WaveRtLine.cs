using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OrbitSoundCapture;

// The endpoint path identifies a candidate. The codec and its recording route
// must still be verified against the live Realtek controls before use.
internal sealed record RealtekFilter(string Path, uint Codec, uint Subsystem, uint Revision);

internal sealed class WaveRtLine : IDisposable
{
    private const string Capture = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
    private const string PathProperty = "{233164c8-1b2c-4c7d-bc68-b671687a2567},1";
    private const string CapturePrefix = "{2}.";
    private static readonly Regex LinePath = new(
        @"\A" + Regex.Escape(CapturePrefix + @"\\?\hdaudio#func_01&ven_10ec&dev_") +
        @"(?<device>[0-9a-f]{4})&subsys_(?<subsystem>[0-9a-f]{8})&rev_(?<revision>[0-9a-f]{4})" +
        @"#[0-9a-z][0-9a-z&_\-]{0,199}" +
        Regex.Escape(@"#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\rtlineinwave") + @"\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const string PinSet = "8C134960-51AD-11CF-878A-94F801C10000";
    private const string StateSet = "1D58C920-AC9B-11CF-A5D6-28DB04C10000";
    private const string RtSet = "A855A48C-2F78-4729-9051-1968746B9EEF";
    private const string AudioSet = "45FFAAA0-6E1B-11D0-BCF2-444553540000";
    private const string Audio = "73647561-0000-0010-8000-00AA00389B71";
    private const string Pcm = "00000001-0000-0010-8000-00AA00389B71";
    private const uint Access = 0xc0000000;

    private static void CheckPrivacy()
    {
        const string consent = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var path in new[] { consent, consent + @"\NonPackaged" })
            {
                using var key = hive.OpenSubKey(path);
                if (string.Equals(key?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Windows audio capture access is disabled.");
            }
    }

    internal static RealtekFilter? ParseFilter(int state, string? path)
    {
        // The blue line jack can be unplugged when a different jack is used.
        if (state is not (1 or 8) || path == null || path.Length > 512 || path.Any(c => !char.IsAscii(c)))
            return null;
        var match = LinePath.Match(path);
        if (!match.Success) return null;
        uint Hex(string field) => uint.Parse(match.Groups[field].ValueSpan,
            NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        uint device = Hex("device"), subsystem = Hex("subsystem"), revision = Hex("revision");
        if (device is 0 or 0xffff || subsystem is 0 or uint.MaxValue || revision == 0xffff)
            return null;
        return new(path[CapturePrefix.Length..], 0x10ec0000u | device, subsystem, revision);
    }

    internal static RealtekFilter SelectFilter(IEnumerable<(int State, string? Path)> endpoints)
    {
        RealtekFilter? result = null;
        foreach (var (state, path) in endpoints)
        {
            if (ParseFilter(state, path) is not { } candidate) continue;
            if (result != null) throw new InvalidOperationException("More than one matching Realtek line filter.");
            result = candidate;
        }
        return result ?? throw new InvalidOperationException("Realtek Line In was not found or is disabled.");
    }

    private static IEnumerable<(int State, string? Path)> CaptureEndpoints()
    {
        using var root = Registry.LocalMachine.OpenSubKey(Capture)
            ?? throw new InvalidOperationException("Windows recording devices are unavailable.");
        foreach (string id in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(id);
            using var props = key?.OpenSubKey("Properties");
            if (key?.GetValue("DeviceState") is not int state || props == null) continue;
            yield return (state, props.GetValue(PathProperty, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
        }
    }

    public static RealtekFilter Find() => SelectFilter(CaptureEndpoints());

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("ksuser.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int KsCreatePin(SafeFileHandle filter, byte[] desc, uint access, out SafeFileHandle pin);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inSize, [In, Out] byte[] output, int outSize, out int received, IntPtr overlapped);
    private static void Put(byte[] dest, int off, int x) { BitConverter.GetBytes(x).CopyTo(dest, off); }
    private static void GuidAt(byte[] dest, int off, string g) { new Guid(g).ToByteArray().CopyTo(dest, off); }
    private static byte[] Io(SafeFileHandle h, string set, int id, int len, int param, int size, int write)
    {
        var req = new byte[size]; GuidAt(req, 0, set); Put(req, 16, id); Put(req, 20, write < 0 ? 1 : 2);
        if (size == 32) Put(req, 24, param);
        if (size == 40) Put(req, 32, param);
        byte[] result = new byte[len]; if (write >= 0) Put(result, 0, write);
        int n;
        if (!DeviceIoControl(h, 0x2f0003, req, req.Length, result, len, out n, IntPtr.Zero)) throw new Win32Exception();
        if (write < 0 && n < len) throw new InvalidOperationException("Realtek returned an incomplete property.");
        return result;
    }
    private int Info(int prop, int id)
    {
        return BitConverter.ToInt32(Io(filter, PinSet, prop, 4, id, prop == 1 ? 24 : 32, -1), 0);
    }
    private static byte[] Format(int id)
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException();
        // x64 KSPIN_CONNECT (72), KSDATAFORMAT (64), WAVEFORMATEXTENSIBLE (40)
        byte[] b = new byte[176];
        GuidAt(b, 0, "1A8766A0-62CE-11CF-A5D6-28DB04C10000"); Put(b, 16, 1);
        GuidAt(b, 24, "4747B320-62CE-11CF-A5D6-28DB04C10000"); Put(b, 48, id);
        Put(b, 64, 0x40000000); Put(b, 68, 1);
        Put(b, 72, 104); Put(b, 80, 4);
        GuidAt(b, 88, Audio); GuidAt(b, 104, Pcm); GuidAt(b, 120, "05589f81-c356-11ce-bf01-00aa0055595a");
        Put(b, 136, 0x0002fffe); Put(b, 140, 48000); Put(b, 144, 192000); Put(b, 148, 0x00100004);
        Put(b, 152, 0x00100016); Put(b, 156, 3); GuidAt(b, 160, Pcm);
        return b;
    }
    private SafeFileHandle filter = null!, pin = null!;
    private IntPtr address;
    public int Length { get; private set; }

    internal static int SelectCapturePin(int count, Func<int, (int Flow, int Communication)> inspect)
    {
        if (count < 1 || count > 64) throw new InvalidOperationException("Invalid Realtek pin count.");
        int pinId = -1;
        for (int i = 0; i < count; i++)
        {
            // KSPIN_DATAFLOW_OUT and KSPIN_COMMUNICATION_SINK or BOTH.
            if (inspect(i) is not (2, 1 or 3)) continue;
            if (pinId >= 0) throw new InvalidOperationException("More than one Realtek capture pin.");
            pinId = i;
        }
        if (pinId < 0) throw new InvalidOperationException("Realtek capture pin unavailable.");
        return pinId;
    }

    public void Prepare(string expectedPath)
    {
        CheckPrivacy();
        var current = Find();
        if (!string.Equals(current.Path, expectedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Realtek hardware changed. Refresh the inputs.");
        filter = CreateFile(current.Path, Access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (filter.IsInvalid) throw new Win32Exception();
        int pinId = SelectCapturePin(Info(1, 0), i => (Info(2, i), Info(7, i)));
        int err = KsCreatePin(filter, Format(pinId), Access, out pin);
        if (err != 0) throw new InvalidOperationException($"Could not open the Realtek line capture pin. Close other audio apps and try again (Windows error {err}).", new Win32Exception(err));
        var buf = Io(pin, RtSet, 1, 16, 49152, 40, -1);
        address = new IntPtr(BitConverter.ToInt64(buf, 0)); Length = BitConverter.ToInt32(buf, 8);
        if (address.ToInt64() <= 0 || Length < 3840 || Length > 1048576 || Length % 4 != 0)
            throw new InvalidOperationException("Unsupported WaveRT buffer.");
    }
    private byte[] Offsets() { return Io(pin, AudioSet, 5, 16, 0, 24, -1); }
    public int State() { return BitConverter.ToInt32(Io(pin, StateSet, 0, 4, 0, 24, -1), 0); }
    private int stage;
    private void Change(int value)
    {
        Io(pin, StateSet, 0, 4, 0, 24, value);
        stage = value;
    }
    public void Run()
    {
        Change(1);
        Change(2);
        Change(3);
    }
    private void Pause()
    {
        if (stage == 3) Change(2);
    }
    public int Position()
    {
        ulong p = BitConverter.ToUInt64(Offsets(), 8);
        return (int)(p % (ulong)Length) & ~3;
    }
    public int Read(ref int from, byte[] data)
    {
        int next = Position();
        int n = (next + Length - from) % Length;
        if (n == 0) return 0;
        int chunk = Math.Min(n, Length - from);
        Thread.MemoryBarrier();
        Marshal.Copy(IntPtr.Add(address, from), data, 0, chunk);
        if (n > chunk) Marshal.Copy(address, data, chunk, n - chunk);
        from = next;
        return n;
    }
    public void Dispose()
    {
        if (pin != null && !pin.IsClosed)
        {
            // The driver may have disconnected. Closing the pin also frees its ring.
            try { Pause(); } catch (Win32Exception) { }
            try { if (stage > 0) Change(0); } catch (Win32Exception) { }
            pin.Dispose();
        }
        filter?.Dispose();
    }
}
