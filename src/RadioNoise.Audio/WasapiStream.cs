using System.Runtime.InteropServices;
using RadioNoise.Dsp;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace RadioNoise.Audio;

/// <summary>共有モード、イベント駆動の WASAPI ストリーム。1 本につき 1 スレッドを使う。</summary>
internal abstract class WasapiStream : IDisposable
{
    private const uint StreamFlagsEventCallback = 0x00040000;
    private const ushort FormatPcm = 1, FormatFloat = 3, FormatExtensible = 0xFFFE;
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");

    private readonly AudioDevices _devices;
    private readonly string _name;
    private readonly bool _raw, _lowLatency;
    private readonly AutoResetEvent _wake = new(false);
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private volatile bool _stopping;

    protected WasapiStream(AudioDevices devices, string endpointId, string name, bool raw, bool lowLatency)
    {
        _devices = devices;
        EndpointId = endpointId;
        _name = name;
        _raw = raw;
        _lowLatency = lowLatency;
    }

    public string EndpointId { get; }

    public int SampleRate { get; private set; }

    /// <summary>1 周期のフレーム数。</summary>
    public int PeriodFrames { get; private set; }

    /// <summary>デバイス側の遅延(ミリ秒)。</summary>
    public double DeviceLatencyMs { get; private set; }

    /// <summary>動作中にデバイスが使えなくなった。スレッドプールから呼ばれる。</summary>
    public event Action<WasapiStream, Exception>? Faulted;

    protected IAudioClient Client { get; private set; } = null!;

    protected int Channels { get; private set; }

    protected PcmFormat Format { get; private set; }

    protected int BufferFrames { get; private set; }

    /// <summary>デバイスを開いて動かす。開けなければ例外を投げる。</summary>
    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = _name };
        _thread.Start();
        _opened.Task.GetAwaiter().GetResult();
    }

    public void Stop()
    {
        _stopping = true;
        _wake.Set();
        if (_thread is { } thread && thread != Thread.CurrentThread)
            thread.Join();
    }

    public virtual void Dispose()
    {
        Stop();
        _wake.Dispose();
    }

    /// <summary>形式が決まった後、動かし始める前に呼ばれる。</summary>
    protected abstract void Prepare();

    /// <summary>1 周期ごとに音声スレッドから呼ばれる。</summary>
    protected abstract void OnPeriod();

    protected unsafe T GetService<T>() where T : class
    {
        Guid iid = typeof(T).GUID;
        Client.GetService(&iid, out void* service);
        try
        {
            return (T)Marshal.GetObjectForIUnknown((nint)service);
        }
        finally
        {
            Marshal.Release((nint)service);
        }
    }

    private void Run()
    {
        try
        {
            Open();
            Prepare();
            Client.Start();
        }
        catch (Exception e)
        {
            Client = null!;
            _opened.SetException(e);
            return;
        }

        uint taskIndex = 0;
        using var task = PInvoke.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
        _opened.SetResult();
        try
        {
            while (!_stopping)
            {
                // 通常はイベントで起きる。時間切れは、デバイスが黙って止まったことを見つけるためのもの。
                if (!_wake.WaitOne(2000))
                    Client.GetCurrentPadding(out _);
                else if (!_stopping)
                    OnPeriod();
            }
        }
        catch (Exception e)
        {
            if (!_stopping)
                ThreadPool.QueueUserWorkItem(_ => Faulted?.Invoke(this, e));
        }

        try
        {
            Client.Stop();
        }
        catch (COMException)
        {
            // 外されたデバイスは止められない。
        }
    }

    private unsafe void Open()
    {
        var device = _devices.Open(EndpointId);
        Client = Activate(device);
        SetProperties(Client);

        WAVEFORMATEX* format;
        Client.GetMixFormat(&format);
        try
        {
            ReadFormat(format);
            if (!_lowLatency || !TryInitializeLowLatency(format))
            {
                long period;
                Client.GetDevicePeriod(&period, null);
                Client.Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, StreamFlagsEventCallback, 0, 0, format, null);
                PeriodFrames = (int)Math.Round(period * SampleRate / 1e7);
            }
        }
        finally
        {
            PInvoke.CoTaskMemFree(format);
        }

        Client.GetBufferSize(out uint frames);
        BufferFrames = (int)frames;
        Client.GetStreamLatency(out long latency);
        DeviceLatencyMs = latency / 1e4;
        Client.SetEventHandle(new HANDLE(_wake.SafeWaitHandle.DangerousGetHandle()));
    }

    private static unsafe IAudioClient Activate(IMMDevice device)
    {
        Guid iid = typeof(IAudioClient).GUID;
        device.Activate(&iid, CLSCTX.CLSCTX_ALL, null, out object client);
        return (IAudioClient)client;
    }

    private unsafe void SetProperties(IAudioClient client)
    {
        // AudioCategory_Communications にすると、Windows の「通信アクティビティ」の設定で
        // ゲームなどの音が小さくなることがあるので使わない。
        var properties = new AudioClientProperties
        {
            cbSize = (uint)sizeof(AudioClientProperties),
            eCategory = AUDIO_STREAM_CATEGORY.AudioCategory_Other,
            Options = _raw ? AUDCLNT_STREAMOPTIONS.AUDCLNT_STREAMOPTIONS_RAW : AUDCLNT_STREAMOPTIONS.AUDCLNT_STREAMOPTIONS_NONE,
        };
        var client2 = (IAudioClient2)client;
        try
        {
            client2.SetClientProperties(&properties);
        }
        catch (COMException) when (_raw)
        {
            // RAW に対応していないデバイス。
            properties.Options = AUDCLNT_STREAMOPTIONS.AUDCLNT_STREAMOPTIONS_NONE;
            client2.SetClientProperties(&properties);
        }
    }

    private unsafe bool TryInitializeLowLatency(WAVEFORMATEX* format)
    {
        try
        {
            var client3 = (IAudioClient3)Client;
            client3.GetSharedModeEnginePeriod(format, out _, out _, out uint minimum, out _);
            client3.InitializeSharedAudioStream(StreamFlagsEventCallback, minimum, format, null);
            PeriodFrames = (int)minimum;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            // 失敗したクライアントは使い回せないことがあるので、作り直す。
            Client = Activate(_devices.Open(EndpointId));
            SetProperties(Client);
            return false;
        }
    }

    private unsafe void ReadFormat(WAVEFORMATEX* format)
    {
        SampleRate = (int)format->nSamplesPerSec;
        Channels = format->nChannels;
        int bits = format->wBitsPerSample;
        ushort tag = format->wFormatTag;
        bool isFloat = tag == FormatFloat, isPcm = tag == FormatPcm;
        if (tag == FormatExtensible)
        {
            Guid sub = ((WAVEFORMATEXTENSIBLE*)format)->SubFormat;
            isFloat = sub == FloatSubFormat;
            isPcm = sub == PcmSubFormat;
        }
        Format = (isFloat, isPcm, bits) switch
        {
            (true, _, 32) => PcmFormat.Float32,
            (_, true, 16) => PcmFormat.Int16,
            (_, true, 24) => PcmFormat.Int24,
            (_, true, 32) => PcmFormat.Int32,
            _ => throw new NotSupportedException($"Unsupported mix format: tag {tag}, {bits} bits"),
        };
    }
}

/// <summary>実マイクからの入力。48 kHz モノラルに変換して渡す。</summary>
internal sealed class CaptureStream(AudioDevices devices, string endpointId, bool raw, bool lowLatency, CaptureStream.Callback callback)
    : WasapiStream(devices, endpointId, "Radio capture", raw, lowLatency)
{
    private const int InternalRate = 48000;
    private const int ChunkFrames = 480;
    private const uint BufferFlagsSilent = 2;

    public delegate void Callback(ReadOnlySpan<float> mono48k);

    private IAudioCaptureClient _capture = null!;
    private RateConverter? _converter;
    private readonly float[] _mono = new float[ChunkFrames];
    private float[] _converted = [];

    protected override void Prepare()
    {
        _capture = GetService<IAudioCaptureClient>();
        if (SampleRate != InternalRate)
        {
            _converter = new RateConverter(SampleRate, InternalRate);
            _converted = new float[RateConverter.MaxOutput(ChunkFrames, SampleRate, InternalRate)];
        }
    }

    protected override unsafe void OnPeriod()
    {
        int frameBytes = Channels * PcmConverter.BytesPerSample(Format);
        _capture.GetNextPacketSize(out uint packet);
        while (packet > 0)
        {
            byte* data;
            _capture.GetBuffer(&data, out uint frames, out uint flags, null, null);
            for (int offset = 0; offset < frames; offset += ChunkFrames)
            {
                var mono = _mono.AsSpan(0, Math.Min(ChunkFrames, (int)frames - offset));
                if ((flags & BufferFlagsSilent) != 0)
                    mono.Clear();
                else
                    PcmConverter.ToMono(new ReadOnlySpan<byte>(data + offset * frameBytes, mono.Length * frameBytes), Format, Channels, mono);

                if (_converter is null)
                    callback(mono);
                else
                    callback(_converted.AsSpan(0, _converter.Convert(mono, _converted)));
            }
            _capture.ReleaseBuffer(frames);
            _capture.GetNextPacketSize(out packet);
        }
    }
}

/// <summary>加工後の音声の出力先(仕様 4.3 節)。ほかの出力方式へ差し替えられるようにする。</summary>
public interface IAudioSink : IDisposable
{
    string EndpointId { get; }
    int SampleRate { get; }
    void Start();
    void Stop();
    /// <summary>音声スレッドから呼ばれる。ブロックしてはならない。</summary>
    void Write(ReadOnlySpan<float> mono48k);
}

/// <summary>再生エンドポイントへの出力。入力とのクロックのずれを補正する。</summary>
internal sealed class RenderStream(AudioDevices devices, string endpointId, string name, bool lowLatency)
    : WasapiStream(devices, endpointId, name, raw: false, lowLatency), IAudioSink
{
    private const int InternalRate = 48000;
    private const int InitialTargetLimit = InternalRate / 50; // 20 ms
    private const int MaxTargetSamples = InternalRate / 25; // 40 ms

    private IAudioRenderClient _render = null!;
    private DriftCompensatingBuffer? _buffer;
    private float[] _mono = [];
    private float _gain = 1;
    private int _padding;

    public float Gain { get => Volatile.Read(ref _gain); set => Volatile.Write(ref _gain, value); }

    public int Underruns => _buffer?.Underruns ?? 0;

    public int Overruns => _buffer?.Overruns ?? 0;

    /// <summary>残量の目標(ミリ秒)。音が途切れると増える。</summary>
    public double TargetMs => (_buffer?.Target ?? 0) * 1000.0 / InternalRate;

    /// <summary>バッファーにたまっている音声の長さ(ミリ秒)。</summary>
    public double BufferedMs => _buffer is { } b
        ? b.SmoothedLevel * 1000 / InternalRate + Volatile.Read(ref _padding) * 1000.0 / SampleRate
        : 0;

    protected override void Prepare()
    {
        _render = GetService<IAudioRenderClient>();
        _mono = new float[BufferFrames];
        int period = (int)Math.Ceiling((double)PeriodFrames * InternalRate / SampleRate);
        int target = Math.Min(period * 2, InitialTargetLimit);
        _buffer = new DriftCompensatingBuffer(InternalRate, SampleRate, target, MaxTargetSamples);
        // 始めに 1 周期分の無音を入れておく。
        Fill(Math.Min(PeriodFrames, BufferFrames));
    }

    protected override void OnPeriod()
    {
        Client.GetCurrentPadding(out uint padding);
        Volatile.Write(ref _padding, (int)padding);
        int free = BufferFrames - (int)padding;
        if (free > 0)
            Fill(free);
    }

    private unsafe void Fill(int frames)
    {
        byte* data;
        _render.GetBuffer((uint)frames, &data);
        var mono = _mono.AsSpan(0, frames);
        _buffer!.Read(mono);
        int bytes = frames * Channels * PcmConverter.BytesPerSample(Format);
        PcmConverter.FromMono(mono, Format, Channels, Gain, new Span<byte>(data, bytes));
        _render.ReleaseBuffer((uint)frames, 0);
    }

    public void Write(ReadOnlySpan<float> mono48k) => _buffer!.Write(mono48k);
}
