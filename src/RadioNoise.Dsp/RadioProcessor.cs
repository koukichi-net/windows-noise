using System.Diagnostics;

namespace RadioNoise.Dsp;

/// <summary>
/// 仮想無線リンク(送信機、伝搬路、受信機)。<see cref="Process"/> は 1 本の音声スレッドからだけ呼ぶ。
/// それ以外の公開メソッドは、どのスレッドからでも呼べる。
/// </summary>
public sealed class RadioProcessor
{
    private const double ModeFadeMs = 10;
    private const int ControlInterval = 32;
    private const int MaxDelay = 8192; // 2 のべき乗。先読み 100 ms と処理遅延の合計より長い

    private readonly double _fs;
    private readonly KeyingController _keying;
    private readonly Transmitter _transmitter;
    private readonly Channel _channel;
    private readonly Receiver _receiver;
    private readonly OutputStage _output;
    private readonly SituationDirector _situation;
    private readonly Rng _eventRng;
    private readonly PseudoVoice _testVoice;
    private readonly PhraseSource _phrases;
    private readonly ulong _deckSeed;
    private readonly float[] _inputDelay = new float[MaxDelay];
    private readonly double _fadeStep;

    private RadioParameters _pending = RadioParameters.Default;
    private RadioParameters _current = RadioParameters.Default;
    private RadioMode _mode;
    private bool _switchingMode;
    private double _fade = 1;
    private int _position, _lookahead, _dryDelay, _control;
    private bool _skipping;
    private ModeSpec _spec;

    private bool _pttDown;
    private int _pttPresses, _handledPresses, _testRequest, _testRemaining;
    private bool _toggled, _stopping, _resetRequested;
    private float _inputPeak, _outputPeak;
    private double _inputPower, _outputPower, _load;
    private volatile bool _finished;
    private volatile bool _metersEnabled = true;

    // ほかのスレッドからの要求。0 は要求なし。
    private int _scenarioNow = -1;
    private int _scenarioRequest, _doublingRequest;
    private bool _doublingDown, _doublingWasDown, _batteryRequested;
    private PhraseDeck? _pendingDeck;

    public RadioProcessor(int sampleRate = 48000, ulong seed = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(sampleRate, 48000);
        _fs = sampleRate;
        if (seed == 0)
            seed = (ulong)Stopwatch.GetTimestamp() | 1;
        var rng = new Rng(seed);
        _keying = new KeyingController(_fs, rng);
        _transmitter = new Transmitter(_fs, rng);
        _phrases = new PhraseSource(seed ^ 0xE7037ED1A0B428DB);
        _deckSeed = seed ^ 0x8EBC6AF09C88C6E3;
        _channel = new Channel(_fs, rng, _phrases);
        _receiver = new Receiver(_fs);
        _output = new OutputStage(_fs);
        _eventRng = new Rng(seed ^ 0xA0761D6478BD642F);
        _situation = new SituationDirector(_eventRng);
        _testVoice = new PseudoVoice(_fs, new Rng(seed ^ 0x5DEECE66D));
        _fadeStep = 1000.0 / (ModeFadeMs * _fs);
        // シナリオの一覧を、音声スレッドで初めて使うときに作らせない。
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Scenario).TypeHandle);
        _mode = _current.Mode;
        Apply(_current, snap: true);
        _receiver.Reset();
    }

    public RadioMeters Meters { get; } = new();

    /// <summary>false の間は、表示用の計算を省く。</summary>
    public bool MetersEnabled { get => _metersEnabled; set => _metersEnabled = value; }

    internal SituationDirector Situation => _situation;

    internal KeyingController Keying => _keying;

    internal Transmitter Transmitter => _transmitter;

    internal Channel Channel => _channel;

    internal Receiver Receiver => _receiver;

    /// <summary>次の <see cref="Process"/> から使うパラメーターを渡す。</summary>
    public void SetParameters(RadioParameters p) => Volatile.Write(ref _pending, p.Clamped());

    /// <summary>他局の声に使うフレーズを渡す。渡すまでは、言葉のない疑似音声で代用する。</summary>
    public void SetPhraseBank(PhraseBank bank) => Volatile.Write(ref _pendingDeck, new PhraseDeck(bank, _deckSeed));

    public void SetPttPressed(bool pressed)
    {
        if (pressed && !Volatile.Read(ref _pttDown))
            Interlocked.Increment(ref _pttPresses);
        Volatile.Write(ref _pttDown, pressed);
    }

    /// <summary>マイクの代わりに内蔵の疑似音声を、指定した長さだけ送信する。</summary>
    public void StartTestTransmission(double seconds = 3) =>
        Volatile.Write(ref _testRequest, (int)(seconds * _fs));

    public void StartScenario(ScenarioId id) => Volatile.Write(ref _scenarioRequest, (int)id + 1);

    /// <summary>実行中のシナリオ。なければ null。</summary>
    public ScenarioId? CurrentScenario => Volatile.Read(ref _scenarioNow) is >= 0 and var id ? (ScenarioId)id : null;

    public void StopScenario() => Volatile.Write(ref _scenarioRequest, -1);

    /// <summary>押している間、別の局との同時送信を発生させる。</summary>
    public void SetDoublingPressed(bool pressed) => Volatile.Write(ref _doublingDown, pressed);

    /// <summary>同時送信を 1 回だけ発生させる(画面のボタン用)。フレーズを 1 つ流す。疑似音声なら指定した長さだけ流す。</summary>
    public void TriggerDoubling(double seconds = 1.5) => Volatile.Write(ref _doublingRequest, (int)(seconds * _fs));

    /// <summary>電池切れの演出を始める、または解除する。</summary>
    public void SetBatteryLow(bool active) => Volatile.Write(ref _batteryRequested, active);

    /// <summary>
    /// 処理を止める前に呼ぶ。送信中なら終了音とテールまで進める。
    /// <see cref="IsFinished"/> が true になるまで <see cref="Process"/> を続けてから止める。
    /// </summary>
    public void RequestStop()
    {
        _finished = false;
        Volatile.Write(ref _stopping, true);
    }

    public bool IsFinished => _finished;

    /// <summary>次の <see cref="Process"/> の先頭で、内部状態を初期化する。</summary>
    public void Reset() => Volatile.Write(ref _resetRequested, true);

    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (output.Length != input.Length)
            throw new ArgumentException("Input and output must have the same length.");
        if (input.IsEmpty)
            return;
        long started = Stopwatch.GetTimestamp();
        ReadControls();

        bool pttDown = Volatile.Read(ref _pttDown), stopping = Volatile.Read(ref _stopping), meters = _metersEnabled;
        for (int n = 0; n < input.Length; n++)
        {
            float x = input[n];
            if (!float.IsFinite(x))
                x = 0;
            if (meters)
                MeasureInput(x);
            output[n] = Step(x, pttDown, stopping);
            if (meters)
                MeasureOutput(output[n]);
        }

        if (stopping)
            _finished = _keying.IsOff && (_receiver.IsClosed || (_receiver.SquelchOpen && !_receiver.InTail));

        Volatile.Write(ref _scenarioNow, _situation.ActiveScenario is { } scenario ? (int)scenario.Id : -1);

        double seconds = input.Length / _fs;
        double load = Stopwatch.GetElapsedTime(started).TotalSeconds / seconds * 100;
        _load += (load - _load) * Math.Min(1, seconds * 2);
        Meters.LoadPercent = (float)_load;
        if (meters)
            PublishMeters(seconds);
    }

    private void ReadControls()
    {
        if (Volatile.Read(ref _pendingDeck) is { } deck)
            _phrases.Deck = deck;

        if (Volatile.Read(ref _resetRequested))
        {
            Volatile.Write(ref _resetRequested, false);
            Volatile.Write(ref _stopping, false);
            _finished = false;
            _toggled = false;
            _testRemaining = 0;
            Array.Clear(_inputDelay);
            _keying.Reset();
            _situation.Reset();
            _batteryRequested = false;
            ResetLink();
            _current = Volatile.Read(ref _pending);
            _mode = _current.Mode;
            _switchingMode = false;
            _fade = 1;
            Apply(_current, snap: true);
        }

        int presses = Volatile.Read(ref _pttPresses);
        if (((presses - _handledPresses) & 1) != 0)
            _toggled = !_toggled;
        _handledPresses = presses;

        int test = Interlocked.Exchange(ref _testRequest, 0);
        if (test > 0)
            _testRemaining = test;

        int scenario = Interlocked.Exchange(ref _scenarioRequest, 0);
        if (scenario > 0)
            _situation.StartScenario((ScenarioId)(scenario - 1));
        else if (scenario < 0)
            _situation.StopScenario();
        _situation.SetBatteryLow(Volatile.Read(ref _batteryRequested));

        bool doublingDown = Volatile.Read(ref _doublingDown);
        int doubling = Interlocked.Exchange(ref _doublingRequest, 0);
        if (doublingDown && !_doublingWasDown)
            StartDoubling(double.PositiveInfinity);
        else if (!doublingDown && _doublingWasDown)
            _channel.DoublingInterferer.Release();
        else if (doubling > 0 && !doublingDown)
            StartDoubling(doubling / _fs);
        _doublingWasDown = doublingDown;

        var pending = Volatile.Read(ref _pending);
        if (!ReferenceEquals(pending, _current))
        {
            _current = pending;
            if (pending.Mode != _mode)
                _switchingMode = true;
            Apply(pending, snap: false);
        }
    }

    private void Apply(RadioParameters p, bool snap)
    {
        // 方式の切り替え中は、フェードアウトが終わるまで前の方式のまま動かす。
        if (!snap && p.Mode != _mode)
            return;
        var spec = _spec = ModeSpec.For(p.Mode);
        _situation.Apply(p);
        _phrases.Categories = p.ActivePhrases;
        _keying.Apply(p);
        _transmitter.Apply(p, spec, snap);
        _channel.Apply(p, spec, snap);
        _receiver.Apply(p, spec, snap);
        _output.Apply(p, snap);
        // 先読みは VOX のためのものなので、ほかの方式では遅延を増やさない。
        _lookahead = p.Keying == KeyingMode.Vox ? (int)(p.VoxLookaheadMs * _fs / 1000) : 0;
        int processing = FirDesign.IfTaps / 2 + 24 + (p.Mode == RadioMode.Ssb ? FirDesign.HilbertTaps / 2 : 0);
        _dryDelay = _lookahead + processing;
    }

    /// <summary>
    /// 割り込む局の周波数のずれ。SSB ではずれた分だけ声の高さが変わり、言葉が聞き取れなくなるので、
    /// 相手が同調し直した程度の小さなずれにする。
    /// </summary>
    private double VoiceOffset(double min, double max)
    {
        if (_current.Mode == RadioMode.Ssb)
            (min, max) = (20, 150);
        return _eventRng.Range(min, max) * (_eventRng.NextDouble() < 0.5 ? -1 : 1);
    }

    private void StartDoubling(double seconds)
    {
        double offset = VoiceOffset(300, 1500);
        _channel.DoublingInterferer.Trigger(new InterfererSettings(
            Kind: _spec.IsFm ? InterfererKind.VoiceFm : InterfererKind.VoiceAm,
            DesiredToUndesiredDb: _current.DoublingDuDb + _eventRng.Range(-3, 3),
            OffsetHz: offset,
            IndependentFading: true,
            DirectToScattered: 10, // 途切れると言葉が聞き取れないので、揺れを浅くする
            SuppressedCarrier: _current.Mode == RadioMode.Ssb), _spec, _current.DopplerHz, seconds);
    }

    private void StartEvent(RandomEvent e)
    {
        switch (e)
        {
            case RandomEvent.Lightning:
                _channel.Impulses.TriggerStatic(_eventRng.Range(25, 35));
                break;
            case RandomEvent.Contact:
                _channel.Impulses.TriggerContact(_eventRng.Range(0.1, 0.3), _eventRng.Range(20, 30));
                break;
            case RandomEvent.BreakIn:
                _channel.EventInterferer.Trigger(new InterfererSettings(
                    Kind: _spec.IsFm ? InterfererKind.VoiceFm : InterfererKind.VoiceAm,
                    DesiredToUndesiredDb: _eventRng.Range(0, 6),
                    OffsetHz: VoiceOffset(0, 400),
                    SuppressedCarrier: _current.Mode == RadioMode.Ssb), _spec, _current.DopplerHz, _eventRng.Range(1, 3));
                break;
            case RandomEvent.Beat:
                _channel.EventInterferer.Trigger(new InterfererSettings(
                    Kind: InterfererKind.Carrier,
                    DesiredToUndesiredDb: _eventRng.Range(3, 10),
                    OffsetHz: _eventRng.Range(500, 2000)), _spec, _current.DopplerHz, _eventRng.Range(0.3, 1));
                break;
        }
    }

    /// <summary>ゆっくり変わる量を 32 サンプルごとに更新する。</summary>
    private void StepControl()
    {
        _situation.Step(ControlInterval / _fs, _keying.CarrierOn, _keying.OnAirSeconds);
        _transmitter.DepthGain = _situation.DepthGain;
        _transmitter.CarrierOffsetHz = _situation.CarrierOffsetHz;
        _keying.Inhibited = _situation.BatteryDead;
        if (_situation.BatteryBeep && _keying.State == TxState.Talking)
            _keying.PlayDoubleBeep(1800, 40, 60);
        if (_situation.Triggered is { } e)
            StartEvent(e);
    }

    private void ResetLink()
    {
        _transmitter.Reset();
        _channel.Reset();
        _receiver.Reset();
        _output.Reset();
    }

    private float Step(float x, bool pttDown, bool stopping)
    {
        bool testing = _testRemaining > 0;
        if (testing)
        {
            _testRemaining--;
            x = (float)_testVoice.Next();
        }
        _position = (_position + 1) & (MaxDelay - 1);
        _inputDelay[_position] = x;
        if (_control-- <= 0)
        {
            _control = ControlInterval - 1;
            StepControl();
        }
        _keying.Step(x, pttDown, _toggled, testing, stopping);

        if (_switchingMode)
        {
            _fade -= _fadeStep;
            if (_fade <= 0)
            {
                _fade = 0;
                _switchingMode = false;
                _mode = _current.Mode;
                ResetLink();
                Apply(_current, snap: true);
            }
        }
        else if (_fade < 1)
        {
            _fade = Math.Min(1, _fade + _fadeStep);
        }

        double wet = 0;
        // 搬送波がなく、スケルチが閉じ、混信もなければ、受信機の出力は必ず無音になる。
        // 待機中の負荷を下げるため、その間は電波の計算を省く。
        if (!_keying.IsOff || !_receiver.IsClosed || _channel.HasInterference)
        {
            if (_skipping)
            {
                _skipping = false;
                _transmitter.Reset(keepAgc: true);
                _channel.Reset();
                _receiver.Reset();
            }
            double mic = _inputDelay[(_position - _lookahead) & (MaxDelay - 1)];
            _transmitter.Step(mic, _keying);
            _channel.Step(_transmitter.I, _transmitter.Q, _situation);
            wet = _receiver.Step(_channel.I, _channel.Q, _keying.CarrierCut, _keying.CarrierOn);
        }
        else
        {
            _skipping = true;
        }
        double dry = _output.UsesDry ? _inputDelay[(_position - _dryDelay) & (MaxDelay - 1)] : 0;
        return (float)_output.Step(wet, dry, _fade);
    }

    private void MeasureInput(float x)
    {
        float a = Math.Abs(x);
        if (a > _inputPeak)
            _inputPeak = a;
        _inputPower += ((double)x * x - _inputPower) * 0.0004;
    }

    private void MeasureOutput(float y)
    {
        float a = Math.Abs(y);
        if (a > _outputPeak)
            _outputPeak = a;
        _outputPower += ((double)y * y - _outputPower) * 0.0004;
    }

    private void PublishMeters(double seconds)
    {
        // ピークは毎秒 20 dB の速さで戻す。
        float decay = (float)Db.ToAmplitude(-20 * seconds);
        Meters.InputPeakDb = (float)Db.FromAmplitude(_inputPeak);
        Meters.InputRmsDb = (float)Db.FromPower(_inputPower);
        Meters.OutputPeakDb = (float)Db.FromAmplitude(_outputPeak);
        Meters.OutputRmsDb = (float)Db.FromPower(_outputPower);
        _inputPeak = _inputPeak < 1e-6f ? 0 : _inputPeak * decay;
        _outputPeak = _outputPeak < 1e-6f ? 0 : _outputPeak * decay;
        if (_inputPower < 1e-15) _inputPower = 0;
        if (_outputPower < 1e-15) _outputPower = 0;

        bool idle = _keying.IsOff && _receiver.IsClosed && !_channel.HasInterference;
        double rssi = idle ? 0 : _receiver.RssiAboveNoiseDb;
        Meters.RssiDb = (float)rssi;
        Meters.SMeter = RadioMeters.SMeterFromDb(rssi);
        Meters.InstantCnrDb = (float)(_current.CnrDb + Db.FromPower(_channel.GainPower));
        Meters.SquelchOpen = _receiver.SquelchOpen;
        Meters.LimiterActive = !_keying.IsOff && _transmitter.LimiterActive;
        Meters.TxState = _keying.IsOff && _receiver.InTail ? TxState.Tail : _keying.State;
        Meters.TimeoutRemainingSeconds = (float)_keying.TimeoutRemainingSeconds;
        Meters.TimedOut = _keying.TimedOut;
        Meters.Battery = _situation.BatteryActive ? (float)_situation.Battery : -1;
        Meters.ScenarioProgress = (float)_situation.ScenarioProgress;
    }
}
