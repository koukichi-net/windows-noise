using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace RadioNoise.Audio;

public sealed record AudioDevice(string Id, string Name);

/// <summary>音声エンドポイントの列挙と、追加、削除、既定の変更の監視。</summary>
public sealed class AudioDevices : IDisposable
{
    private const string VirtualCableName = "CABLE Input";
    private const int NotificationDelayMs = 300;

    private readonly IMMDeviceEnumerator _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
    private readonly NotificationClient _client;
    private readonly Timer _timer;
    private bool _disposed;

    public AudioDevices()
    {
        _timer = new Timer(_ => Changed?.Invoke(this, EventArgs.Empty));
        _client = new NotificationClient(this);
        _enumerator.RegisterEndpointNotificationCallback(_client);
    }

    /// <summary>デバイスの構成が変わった。続けて届く通知は 1 回にまとめる。スレッドプールから呼ばれる。</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<AudioDevice> Capture() => List(EDataFlow.eCapture);

    public IReadOnlyList<AudioDevice> Render() => List(EDataFlow.eRender);

    public string? DefaultCaptureId() => DefaultId(EDataFlow.eCapture);

    /// <summary>VB-CABLE の再生側。見つからなければ null。</summary>
    public AudioDevice? FindVirtualCable() =>
        Render().FirstOrDefault(d => d.Name.Contains(VirtualCableName, StringComparison.OrdinalIgnoreCase));

    private List<AudioDevice> List(EDataFlow flow)
    {
        var result = new List<AudioDevice>();
        _enumerator.EnumAudioEndpoints(flow, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection);
        collection.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
        {
            try
            {
                collection.Item(i, out var device);
                result.Add(new AudioDevice(GetId(device), GetName(device)));
            }
            catch (COMException)
            {
                // 列挙の途中で外されたデバイス。
            }
        }
        return result;
    }

    private string? DefaultId(EDataFlow flow)
    {
        try
        {
            _enumerator.GetDefaultAudioEndpoint(flow, ERole.eConsole, out var device);
            return GetId(device);
        }
        catch (COMException)
        {
            return null;
        }
    }

    internal IMMDevice Open(string id)
    {
        unsafe
        {
            fixed (char* p = id)
            {
                _enumerator.GetDevice(p, out var device);
                return device;
            }
        }
    }

    private static unsafe string GetId(IMMDevice device)
    {
        PWSTR id;
        device.GetId(&id);
        try
        {
            return id.ToString();
        }
        finally
        {
            PInvoke.CoTaskMemFree(id.Value);
        }
    }

    private static unsafe string GetName(IMMDevice device)
    {
        device.OpenPropertyStore(STGM.STGM_READ, out IPropertyStore store);
        var key = PInvoke.PKEY_Device_FriendlyName;
        store.GetValue(&key, out var value);
        try
        {
            return value.pwszVal.ToString() ?? "";
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _enumerator.UnregisterEndpointNotificationCallback(_client);
        _timer.Dispose();
    }

    private void Notify()
    {
        if (!_disposed)
            _timer.Change(NotificationDelayMs, Timeout.Infinite);
    }

    // 通知の中からデバイスの API を呼ぶと固まることがあるので、タイマーを動かすだけにする。
    private sealed class NotificationClient(AudioDevices owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState) => owner.Notify();
        public void OnDeviceAdded(PCWSTR pwstrDeviceId) => owner.Notify();
        public void OnDeviceRemoved(PCWSTR pwstrDeviceId) => owner.Notify();
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId) => owner.Notify();
        public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key) { }
    }
}
