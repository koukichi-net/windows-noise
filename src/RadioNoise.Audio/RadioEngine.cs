using System.Runtime.InteropServices;
using RadioNoise.Dsp;

namespace RadioNoise.Audio;

public enum EngineState { Stopped, Starting, Running, Stopping, WaitingForDevice, Failed }

public enum EngineError { None, NoInput, NoOutput, MicrophoneDenied, DeviceLost, DeviceBusy, Unknown }

public sealed record EngineStatus(EngineState State, EngineError Error = EngineError.None, string Detail = "");

/// <param name="InputId">null は既定のマイク。既定の変更に追従する。</param>
/// <param name="OutputId">仮想マイクの出力先。</param>
/// <param name="MonitorId">モニター用デバイス。null はモニターなし。</param>
public sealed record EngineConfig(string? InputId, string? OutputId, string? MonitorId, bool RawCapture, bool LowLatency);

/// <summary>マイク、信号処理、出力をつなぎ、デバイスの変化に合わせて作り直す。</summary>
public sealed class RadioEngine : IDisposable
{
    private const int InternalRate = 48000;
    private const int MaxRestarts = 3;
    private const int RestartDelayMs = 1000;
    private const int StopTimeoutMs = 2500;
    private const int StableSeconds = 10;
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int DeviceInvalidated = unchecked((int)0x88890004);
    private const int DeviceInUse = unchecked((int)0x8889000A);
    private const int ElementNotFound = unchecked((int)0x80070490);

    private readonly AudioDevices _devices;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly float[] _output = new float[4096];
    private EngineConfig _config = new(null, null, null, false, false);
    private CaptureStream? _capture;
    private RenderStream? _sink, _monitor;
    private float _monitorGain = 0.25f;
    private bool _wanted;
    private int _restarts;
    private long _startedAt;
    private volatile EngineStatus _status = new(EngineState.Stopped);

    public RadioEngine(AudioDevices devices)
    {
        _devices = devices;
        _devices.Changed += OnDevicesChanged;
    }

    public RadioProcessor Processor { get; } = new(InternalRate);

    public EngineStatus Status => _status;

    /// <summary>状態が変わった。任意のスレッドから呼ばれる。</summary>
    public event Action<EngineStatus>? StatusChanged;

    public int Underruns => (_sink?.Underruns ?? 0) + (_monitor?.Underruns ?? 0);

    public int Overruns => (_sink?.Overruns ?? 0) + (_monitor?.Overruns ?? 0);

    /// <summary>出力バッファーの目標残量(ミリ秒)。動いていなければ 0。</summary>
    public double BufferTargetMs => _sink?.TargetMs ?? 0;

    /// <summary>マイクから出力先までの遅延(ミリ秒)。動いていなければ 0。</summary>
    public double LatencyMs => _sink is { } sink && _capture is { } capture
        ? capture.PeriodFrames * 1000.0 / capture.SampleRate + sink.BufferedMs
        : 0;

    public void SetMonitorGain(double db)
    {
        _monitorGain = (float)Math.Pow(10, db / 20);
        if (_monitor is { } monitor)
            monitor.Gain = _monitorGain;
    }

    /// <summary>デバイスの設定を変える。動作中なら開き直す。</summary>
    public async Task ConfigureAsync(EngineConfig config)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (config == _config)
                return;
            _config = config;
            if (_wanted)
            {
                _restarts = 0;
                CloseStreams();
                await Task.Run(OpenStreams).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_wanted)
                return;
            _wanted = true;
            _restarts = 0;
            await Task.Run(OpenStreams).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>送信中なら、終了音とスケルチテールを送り終えてから止める。</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _wanted = false;
            if (_status.State == EngineState.Running)
            {
                SetStatus(new(EngineState.Stopping));
                Processor.RequestStop();
                for (int waited = 0; waited < StopTimeoutMs && !Processor.IsFinished; waited += 20)
                    await Task.Delay(20).ConfigureAwait(false);
                // 出力側のバッファーに残った分が鳴り終わるのを待つ。
                await Task.Delay(60).ConfigureAwait(false);
            }
            CloseStreams();
            SetStatus(new(EngineState.Stopped));
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OpenStreams()
    {
        SetStatus(new(EngineState.Starting));
        bool openingCapture = false;
        try
        {
            string? input = _config.InputId ?? _devices.DefaultCaptureId();
            if (input is null || _devices.Capture().All(d => d.Id != input))
            {
                SetStatus(new(EngineState.WaitingForDevice, EngineError.NoInput));
                return;
            }
            var outputs = _devices.Render();
            if (_config.OutputId is not { } output || outputs.All(d => d.Id != output))
            {
                SetStatus(new(EngineState.WaitingForDevice, EngineError.NoOutput));
                return;
            }

            _sink = new RenderStream(_devices, output, "Radio output", _config.LowLatency);
            _sink.Faulted += OnFaulted;
            _sink.Start();

            // モニターは補助なので、開けなくても本体は動かす。
            if (_config.MonitorId is { } monitorId && monitorId != output && outputs.Any(d => d.Id == monitorId))
            {
                var monitor = new RenderStream(_devices, monitorId, "Radio monitor", _config.LowLatency) { Gain = _monitorGain };
                try
                {
                    monitor.Start();
                    monitor.Faulted += OnFaulted;
                    _monitor = monitor;
                }
                catch (Exception e) when (e is COMException or UnauthorizedAccessException or NotSupportedException or FileNotFoundException)
                {
                    monitor.Dispose();
                }
            }

            Processor.Reset();
            openingCapture = true;
            _capture = new CaptureStream(_devices, input, _config.RawCapture, _config.LowLatency, OnCaptured);
            _capture.Faulted += OnFaulted;
            _capture.Start();
            _startedAt = Environment.TickCount64;
            SetStatus(new(EngineState.Running));
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or NotSupportedException or FileNotFoundException or InvalidCastException)
        {
            CloseStreams();
            var error = e.HResult switch
            {
                AccessDenied when openingCapture => EngineError.MicrophoneDenied,
                DeviceInvalidated or ElementNotFound => EngineError.DeviceLost,
                DeviceInUse => EngineError.DeviceBusy,
                _ => EngineError.Unknown,
            };
            SetStatus(new(error == EngineError.DeviceLost ? EngineState.WaitingForDevice : EngineState.Failed,
                error, $"{e.Message} (0x{e.HResult:X8})"));
        }
    }

    private void CloseStreams()
    {
        // 入力を先に止め、書き込みがなくなってから出力を止める。
        _capture?.Dispose();
        _capture = null;
        _monitor?.Dispose();
        _monitor = null;
        _sink?.Dispose();
        _sink = null;
    }

    // キャプチャのスレッドから呼ばれる。
    private void OnCaptured(ReadOnlySpan<float> input)
    {
        while (!input.IsEmpty)
        {
            int count = Math.Min(input.Length, _output.Length);
            var output = _output.AsSpan(0, count);
            Processor.Process(input[..count], output);
            _sink!.Write(output);
            _monitor?.Write(output);
            input = input[count..];
        }
    }

    private async void OnFaulted(WasapiStream stream, Exception e)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 閉じた後に届いた通知は無視する。
            if (!_wanted || (stream != _capture && stream != _sink && stream != _monitor))
                return;
            CloseStreams();
            if (Environment.TickCount64 - _startedAt > StableSeconds * 1000)
                _restarts = 0;
            while (_wanted && _restarts < MaxRestarts)
            {
                _restarts++;
                SetStatus(new(EngineState.Starting, EngineError.DeviceLost));
                await Task.Delay(RestartDelayMs).ConfigureAwait(false);
                OpenStreams();
                if (_status.State is EngineState.Running or EngineState.WaitingForDevice)
                    return;
            }
            SetStatus(new(EngineState.Failed, EngineError.DeviceLost, $"{e.Message} (0x{e.HResult:X8})"));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async void OnDevicesChanged(object? sender, EventArgs e)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_wanted)
                return;
            if (_status.State == EngineState.WaitingForDevice)
            {
                _restarts = 0;
                OpenStreams();
            }
            else if (_status.State == EngineState.Running && _config.InputId is null &&
                _devices.DefaultCaptureId() is { } id && id != _capture?.EndpointId)
            {
                CloseStreams();
                OpenStreams();
            }
        }
        catch (COMException)
        {
            // 構成が変わる途中。次の通知でやり直す。
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SetStatus(EngineStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        _devices.Changed -= OnDevicesChanged;
        _wanted = false;
        _gate.Wait();
        CloseStreams();
        _gate.Release();
    }
}
