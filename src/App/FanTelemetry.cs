using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OrbitSoundCapture;

/// <summary>Optional, single-read diagnostic. Call from the isolated --fan-check process.</summary>
public static class FanTelemetry
{
    private const string Unavailable = "AMD GPU fan speed is unavailable on this system.";

    public static string Read()
    {
        if (!Environment.Is64BitProcess) return Unavailable;
        try
        {
            string path = Path.Combine(Environment.SystemDirectory, "atiadlxx.dll");
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Trusted(path, file.SafeFileHandle.DangerousGetHandle())) return Unavailable;
            var version = FileVersionInfo.GetVersionInfo(path);
            if (version.CompanyName != "Advanced Micro Devices, Inc." || version.OriginalFilename != "ADL")
                return Unavailable;
            // Only System32 can supply the module and its dependencies.
            nint module = LoadLibraryExW(path, 0, 0x800);
            if (module == 0) return Unavailable;
            try { return Query(module); }
            finally { NativeLibrary.Free(module); }
        }
        catch (Exception) { return Unavailable; }
    }

    private static string Query(nint module)
    {
        T Export<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
        var create = Export<Create>("ADL2_Main_Control_Create");
        var destroy = Export<Destroy>("ADL2_Main_Control_Destroy");
        var count = Export<Count>("ADL2_Adapter_NumberOfAdapters_Get");
        var info = Export<Info>("ADL2_Adapter_AdapterInfo_Get");
        var metrics = Export<Metrics>("ADL2_New_QueryPMLogData_Get");
        var allocations = new List<nint>();
        Allocate allocate = size =>
        {
            if (size is <= 0 or > 16_777_216) return 0;
            nint memory = Marshal.AllocHGlobal(size);
            allocations.Add(memory);
            return memory;
        };
        try
        {
            if (create(allocate, 1, out var context) != 0 || context == 0) return Unavailable;
            try
            {
                if (count(context, out int n) != 0 || n is < 1 or > 128) return Unavailable;
                // Windows AdapterInfo layout from AMD ADL adl_structures.h, ADL_MAX_PATH = 256.
                const int stride = 1572, indexOffset = 4, vendorOffset = 276, nameOffset = 280, presentOffset = 792;
                var adapters = new byte[stride * n];
                for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(adapters.AsSpan(i * stride), stride);
                if (info(context, adapters, adapters.Length) != 0) return Unavailable;
                for (int offset = 0; offset < adapters.Length; offset += stride)
                {
                    int vendor = BitConverter.ToInt32(adapters, offset + vendorOffset);
                    if (vendor is not (1002 or 0x1002) || BitConverter.ToInt32(adapters, offset + presentOffset) == 0)
                        continue;
                    int index = BitConverter.ToInt32(adapters, offset + indexOffset);
                    // ADLPMLogDataOutput contains size followed by 256 (supported, value) pairs.
                    const int fanRpm = 14; // PMLOG_FAN_RPM in adl_defines.h
                    var data = new int[1 + 256 * 2];
                    data[0] = data.Length * sizeof(int);
                    if (metrics(context, index, data) != 0 || data[1 + fanRpm * 2] != 1) continue;
                    int rpm = data[2 + fanRpm * 2];
                    if (rpm is < 0 or >= 65535) continue;
                    string name = Encoding.ASCII.GetString(adapters, offset + nameOffset, 256).Split('\0')[0].Trim();
                    if (name.Length == 0 || name.Any(char.IsControl)) name = "AMD";
                    return $"{name} · {rpm} RPM. Fan speed readings contain no audio.";
                }
                return Unavailable;
            }
            finally { destroy(context); }
        }
        finally
        {
            GC.KeepAlive(allocate);
            foreach (var memory in allocations) Marshal.FreeHGlobal(memory);
        }
    }

    private delegate nint Allocate(int size);
    private delegate int Create(Allocate allocate, int connected, out nint context);
    private delegate int Destroy(nint context);
    private delegate int Count(nint context, out int count);
    private delegate int Info(nint context, [In, Out] byte[] adapters, int bytes);
    private delegate int Metrics(nint context, int index, [In, Out] int[] data);

    // Local-only Authenticode verification. No UI, network retrieval or trust-store changes.
    private static bool Trusted(string path, nint handle)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Handle = handle };
        file.Path = Marshal.StringToCoTaskMemUni(path);
        var pin = GCHandle.Alloc(file, GCHandleType.Pinned);
        try
        {
            var request = new TrustData
            {
                Size = Marshal.SizeOf<TrustData>(), Ui = 2, Choice = 1,
                File = pin.AddrOfPinnedObject(), Flags = 0x1000 | 0x10
            };
            return WinVerifyTrust(-1, ref action, ref request) == 0;
        }
        finally
        {
            pin.Free();
            Marshal.FreeCoTaskMem(file.Path);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile { public int Size; public nint Path, Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public nint Policy, Sip;
        public int Ui, Revocation, Choice;
        public nint File;
        public int StateAction;
        public nint State, Url;
        public int Flags, UiContext;
        public nint SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData request);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadLibraryExW(string path, nint reserved, uint flags);
}
