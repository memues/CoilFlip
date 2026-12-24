using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OrbitSoundCapture;

internal sealed record JackInfo(uint ColorRef, int ConnectionType, int GeoLocation, int GenLocation,
    int PortConnection, bool Connected, bool? PresenceDetection);

/// <summary>Reads the adapter's jack metadata without opening an audio stream or changing the device.</summary>
internal static class JackTopology
{
    private const uint InProcessServer = 1, AllContexts = 23, PresenceDetect = 1;
    private static readonly Guid EnumeratorId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    // The endpoint's sole connector links to an adapter IPart. Only the adapter
    // can report physical jack details. A driver may expose neither description.
    internal static IReadOnlyList<JackInfo> Read(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId) || endpointId.Contains('\0')) return [];

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? endpoint = null;
        IDeviceTopology? topology = null;
        IConnector? from = null, adapter = null;
        object? primary = null, secondary = null;
        try
        {
            // NAudio may already hold the enumerator's COM wrapper. Ask for
            // the interface directly, without assuming a specific wrapper class.
            var type = Type.GetTypeFromCLSID(EnumeratorId);
            if (type == null || (enumerator = Activator.CreateInstance(type) as IMMDeviceEnumerator) == null)
                return [];
            var topologyId = typeof(IDeviceTopology).GUID;
            var jackId = typeof(IKsJackDescription).GUID;
            if (enumerator.GetDevice(endpointId, out endpoint) != 0 || endpoint == null ||
                endpoint.Activate(ref topologyId, AllContexts, IntPtr.Zero, out topology) != 0 || topology == null ||
                topology.GetConnector(0, out from) != 0 || from == null ||
                from.GetConnectedTo(out adapter) != 0 || adapter is not IPart part ||
                part.Activate(InProcessServer, ref jackId, out primary) != 0 ||
                primary is not IKsJackDescription jacks || jacks.GetJackCount(out uint count) != 0 ||
                count is 0 or > 64) return [];

            var capabilitiesId = typeof(IKsJackDescription2).GUID;
            var capabilities = part.Activate(InProcessServer, ref capabilitiesId, out secondary) == 0
                ? secondary as IKsJackDescription2 : null;
            var result = new List<JackInfo>((int)count);
            for (uint index = 0; index < count; index++)
            {
                if (jacks.GetJackDescription(index, out var jack) != 0) return [];
                bool? detection = capabilities != null && capabilities.GetJackDescription2(index, out var info) == 0
                    ? (info.JackCapabilities & PresenceDetect) != 0 : null;
                // Without presence detection, a driver may always return TRUE.
                result.Add(new JackInfo(jack.Color, jack.ConnectionType, jack.GeoLocation, jack.GenLocation,
                    jack.PortConnection, jack.IsConnected != 0, detection));
            }
            return result;
        }
        catch (Exception e) when (e is ExternalException or InvalidCastException or InvalidComObjectException
            or ArgumentException or PlatformNotSupportedException)
        {
            return [];
        }
        finally
        {
            // Release once per acquired COM reference. The IPart cast aliases adapter.
            Release(secondary);
            Release(primary);
            Release(adapter);
            Release(from);
            Release(topology);
            Release(endpoint);
            Release(enumerator);
        }
    }

    private static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    // Windows SDK devicetopology.h. NAudio.Wasapi 2.2.1 declares the native
    // KSJACK_DESCRIPTION output as a string. Use its real 28-byte layout here.
    [StructLayout(LayoutKind.Sequential)]
    private struct JackDescription
    {
        public uint ChannelMapping, Color;
        public int ConnectionType, GeoLocation, GenLocation, PortConnection, IsConnected;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JackDescription2
    {
        public uint DeviceStateInfo, JackCapabilities;
    }

    // Interface prefixes in SDK vtable order. Unused slots are never invoked.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IntPtr endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, out IDeviceTopology? topology);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector? connector);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ReservedConnectTo(IntPtr connector);
        [PreserveSig] int ReservedDisconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IConnector? connector);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPart
    {
        [PreserveSig] int GetName(out IntPtr name);
        [PreserveSig] int GetLocalId(out uint id);
        [PreserveSig] int GetGlobalId(out IntPtr id);
        [PreserveSig] int GetPartType(out int type);
        [PreserveSig] int GetSubType(out Guid subtype);
        [PreserveSig] int GetControlInterfaceCount(out uint count);
        [PreserveSig] int GetControlInterface(uint index, out IntPtr control);
        [PreserveSig] int EnumPartsIncoming(out IntPtr parts);
        [PreserveSig] int EnumPartsOutgoing(out IntPtr parts);
        [PreserveSig] int GetTopologyObject(out IntPtr topology);
        [PreserveSig] int Activate(uint context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("4509F757-2D46-4637-8E62-CE7DB944F57B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsJackDescription
    {
        [PreserveSig] int GetJackCount(out uint count);
        [PreserveSig] int GetJackDescription(uint index, out JackDescription description);
    }

    [ComImport, Guid("478F3A9B-E0C9-4827-9228-6F5505FFE76A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsJackDescription2
    {
        [PreserveSig] int GetJackCount(out uint count);
        [PreserveSig] int GetJackDescription2(uint index, out JackDescription2 description);
    }
}
