using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace OrbitSoundCapture;

// The COM callback must return immediately. Device enumeration happens on
// the next idle UI tick and can never start or redirect an active capture.
internal sealed class EndpointChanges : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator devices = new();
    private int pending;
    private EndpointChanges() { }

    internal static EndpointChanges? Listen()
    {
        EndpointChanges? listener = null;
        try
        {
            listener = new();
            if (listener.devices.RegisterEndpointNotificationCallback(listener) == 0) return listener;
        }
        catch (Exception) { /* Windows Audio may not be running. Manual refresh still works. */ }
        listener?.devices.Dispose();
        return null;
    }

    internal bool Consume() => Interlocked.Exchange(ref pending, 0) != 0;
    private void Notify() => Interlocked.Exchange(ref pending, 1);
    public void OnDeviceStateChanged(string id, DeviceState state) => Notify();
    public void OnDeviceAdded(string id) => Notify();
    public void OnDeviceRemoved(string id) => Notify();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }

    public void Dispose()
    {
        try { devices.UnregisterEndpointNotificationCallback(this); }
        catch (System.Runtime.InteropServices.COMException) { }
        finally { devices.Dispose(); }
    }
}
