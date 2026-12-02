using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPanel11;

// Endpoint notifications only signal a refresh; enumeration never runs in a COM callback.
internal sealed class EndpointMonitor : IMMNotificationClient
{
    private readonly AudioWorker worker = new();
    private MMDeviceEnumerator? enumerator;
    private volatile bool closing;
    private long notifications;
    public event Action? Changed;
    public long NotificationCount => Interlocked.Read(ref notifications);
    public Task StartAsync() => worker.InvokeAsync(() =>
    {
        if (enumerator != null) return;
        enumerator = new MMDeviceEnumerator(); enumerator.RegisterEndpointNotificationCallback(this);
    });
    public Task<List<Endpoint>> ReadAsync() => worker.InvokeAsync(() => new AudioService().Read());
    private void Signal()
    {
        if (closing) return;
        Interlocked.Increment(ref notifications);
        try { Changed?.Invoke(); } catch (ObjectDisposedException) { }
    }
    public void OnDeviceStateChanged(string id, DeviceState state) => Signal();
    public void OnDeviceAdded(string id) => Signal();
    public void OnDeviceRemoved(string id) => Signal();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id) => Signal();
    public void OnPropertyValueChanged(string id, PropertyKey key) => Signal();
    public async Task CloseAsync()
    {
        closing = true;
        await worker.InvokeAsync(() =>
        {
            if (enumerator == null) return;
            try { enumerator.UnregisterEndpointNotificationCallback(this); }
            finally { enumerator.Dispose(); enumerator = null; }
        });
        worker.Dispose();
    }
}
