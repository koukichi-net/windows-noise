namespace RadioNoise.Dsp;

public enum TxState { Idle, RampUp, StartTone, Talking, TimeoutTone, EndTone, CarrierHold, Tail }

/// <summary>VOX の検出と、送信の開始から終了までの状態遷移(仕様 5.3 節、7.3 節)。</summary>
internal sealed class KeyingController
{
    private const double HysteresisDb = 6;
    private const double ClickDecayMs = 8;
    private const double WarningLeadSeconds = 10;

    /// <summary>
    /// 声が止んでから実効値が終了しきい値を下回るまでの、検出器のおおよその遅れ。
    /// 保持時間からこの分を差し引き、声の終わりから数えた長さに近づける。
    /// </summary>
    private const double DetectorLagMs = 25;

    private readonly double _fs;
    private readonly Butterworth _voxHigh, _voxLow;
    private readonly ToneSequencer _tone;
    private readonly double _voxCoefficient, _clickDecay, _gateStep;
    private double _voxPower, _voxOn, _voxOff;
    private int _voxQuietSamples, _voxHoldSamples;
    private bool _voxKeyed;

    private KeyingMode _mode;
    private double _clickOffset;
    private StartTone _startTone;
    private EndTone _endTone;
    private double _customHz, _customMs, _toneLevel;
    private int _holdSamples, _remaining;

    private long _onAirSamples, _limitSamples, _warningSamples;
    private int _penaltySamples, _penaltyRemaining;

    public KeyingController(double fs, Rng rng)
    {
        _fs = fs;
        _voxHigh = Butterworth.HighPass(fs, 300, 2);
        _voxLow = Butterworth.LowPass(fs, 3000, 2);
        _tone = new ToneSequencer(fs, rng);
        _voxCoefficient = 1 - Math.Exp(-1000.0 / (10 * fs));
        _clickDecay = Math.Exp(-1000.0 / (ClickDecayMs * fs));
        _gateStep = 1000.0 / (3 * fs);
    }

    public TxState State { get; private set; }

    /// <summary>搬送波の包絡(0 から 1)。</summary>
    public double Carrier { get; private set; }

    /// <summary>送信開始時の周波数のずれ(Hz)。</summary>
    public double FrequencyOffset { get; private set; }

    /// <summary>マイクの音声を通すゲート(0 から 1)。</summary>
    public double VoiceGate { get; private set; }

    public double Tone { get; private set; }

    /// <summary>VOX のしきい値を超える声があるか。マイク AGC の固定に使う。</summary>
    public bool VoiceActive { get; private set; }

    /// <summary>このサンプルで搬送波を切り始めたか。</summary>
    public bool CarrierCut { get; private set; }

    public bool CarrierOn => State != TxState.Idle;

    /// <summary>搬送波が完全に止まっていて、計算を省いてよいか。</summary>
    public bool IsOff => State == TxState.Idle && Carrier == 0;

    /// <summary>電池切れなどで送信を禁止する。送信中なら搬送波をすぐに断つ。</summary>
    public bool Inhibited { get; set; }

    /// <summary>送信時間の制限で止めた後、キーが離されるのを待っているか。</summary>
    public bool TimedOut { get; private set; }

    /// <summary>この送信を始めてからの秒数。</summary>
    public double OnAirSeconds => _onAirSamples / _fs;

    /// <summary>送信時間の残り(秒)。制限がなければ負の値。</summary>
    public double TimeoutRemainingSeconds =>
        _limitSamples == 0 ? -1 : Math.Max(0, _limitSamples - _onAirSamples) / _fs;

    private int Ms(double ms) => (int)Math.Round(ms * _fs / 1000);

    public void Apply(RadioParameters p)
    {
        _mode = p.Keying;
        _voxOn = Db.ToPower(p.VoxThresholdDb);
        _voxOff = Db.ToPower(p.VoxThresholdDb - HysteresisDb);
        _voxHoldSamples = Ms(p.VoxHoldMs - DetectorLagMs);
        _clickOffset = p.KeyClick ? p.KeyClickOffsetHz : 0;
        // クインダートーンは開始と終了で 1 組。
        _startTone = p.EndTone == EndTone.Quindar ? StartTone.Quindar : p.StartTone;
        _endTone = p.EndTone;
        _customHz = p.CustomEndToneHz;
        _customMs = p.CustomEndToneMs;
        _toneLevel = p.ToneLevelPercent / 100;
        _holdSamples = Ms(p.CarrierHoldMs);
        _limitSamples = p.TimeoutEnabled ? (long)(p.TimeoutSeconds * _fs) : 0;
        _warningSamples = p.TimeoutEnabled && p.TimeoutWarning
            ? _limitSamples - (long)(WarningLeadSeconds * _fs)
            : 0;
        _penaltySamples = (int)(p.TimeoutPenaltySeconds * _fs);
    }

    public void Reset()
    {
        _voxHigh.Reset();
        _voxLow.Reset();
        _tone.Stop();
        _voxPower = 0;
        _voxKeyed = false;
        _voxQuietSamples = 0;
        _onAirSamples = 0;
        _penaltyRemaining = 0;
        State = TxState.Idle;
        Carrier = VoiceGate = Tone = FrequencyOffset = 0;
        CarrierCut = VoiceActive = TimedOut = false;
    }

    /// <param name="input">先読みの遅延を掛ける前の入力。</param>
    /// <param name="pttDown">PTT(押している間)の状態。</param>
    /// <param name="pttToggled">PTT(切り替え)の状態。</param>
    /// <param name="forced">テスト送信中。</param>
    /// <param name="stopping">処理の停止前。すべてのキーイングをオフとして扱う。</param>
    public void Step(double input, bool pttDown, bool pttToggled, bool forced, bool stopping)
    {
        UpdateVox(input);
        bool requested = !stopping && (forced || _mode switch
        {
            KeyingMode.Vox => _voxKeyed,
            KeyingMode.PttHold => pttDown,
            KeyingMode.PttToggle => pttToggled,
            _ => true,
        });
        if (TimedOut && !requested && State == TxState.Idle)
        {
            TimedOut = false;
            _penaltyRemaining = _penaltySamples;
        }
        else if (_penaltyRemaining > 0)
        {
            _penaltyRemaining--;
        }
        bool keyed = requested && !TimedOut && !Inhibited && _penaltyRemaining == 0;

        CarrierCut = false;
        if (State != TxState.Idle)
            StepOnAir(keyed);
        else if (keyed && Carrier == 0)
        {
            State = TxState.RampUp;
            FrequencyOffset = _clickOffset;
            _onAirSamples = 0;
            _tone.Stop();
        }

        Carrier = Math.Clamp(Carrier + (CarrierOn ? 500.0 : -1000.0) / _fs, 0, 1);
        FrequencyOffset = Math.Abs(FrequencyOffset) < 0.01 ? 0 : FrequencyOffset * _clickDecay;

        bool voice = State == TxState.Talking || (State == TxState.RampUp && _startTone == StartTone.None);
        VoiceGate = Math.Clamp(VoiceGate + (voice ? _gateStep : -_gateStep), 0, 1);
        Tone = _tone.Active ? _tone.Next(abort: State is TxState.CarrierHold or TxState.Idle) : 0;
    }

    private void StepOnAir(bool keyed)
    {
        _onAirSamples++;
        if (Inhibited)
        {
            CutCarrier();
            return;
        }
        if (_limitSamples > 0 && State == TxState.Talking)
        {
            if (_onAirSamples == _warningSamples)
                PlayDoubleBeep(1400, 60, 60);
            if (_onAirSamples >= _limitSamples)
            {
                TimedOut = true;
                State = TxState.TimeoutTone;
                _tone.Begin(_toneLevel);
                _tone.Add(600, 300);
                return;
            }
        }

        switch (State)
        {
            case TxState.RampUp when Carrier >= 1:
                State = BeginStartTone() ? TxState.StartTone : TxState.Talking;
                break;
            case TxState.StartTone when !_tone.Active:
                State = TxState.Talking;
                break;
            case TxState.Talking when !keyed:
            case TxState.TimeoutTone when !_tone.Active:
                if (BeginEndTone())
                    State = TxState.EndTone;
                else
                    BeginHold();
                break;
            case TxState.EndTone or TxState.CarrierHold when keyed:
                _tone.Stop();
                State = TxState.Talking;
                break;
            case TxState.EndTone when !_tone.Active:
                BeginHold();
                break;
            case TxState.CarrierHold when _remaining-- <= 0:
                CutCarrier();
                break;
        }
    }

    /// <summary>送信中に、音声に重ねて短い警告音を 2 回送る。</summary>
    public void PlayDoubleBeep(double hz, double ms, double gapMs)
    {
        _tone.Begin(_toneLevel);
        _tone.Add(hz, ms);
        _tone.Add(0, gapMs);
        _tone.Add(hz, ms);
    }

    private void UpdateVox(double input)
    {
        double x = _voxLow.Process(_voxHigh.Process(input));
        _voxPower += (x * x - _voxPower) * _voxCoefficient;
        if (_voxPower < 1e-16)
            _voxPower = 0;
        if (_voxPower > _voxOn)
        {
            VoiceActive = true;
            _voxKeyed = true;
            _voxQuietSamples = 0;
        }
        else if (_voxPower < _voxOff)
        {
            VoiceActive = false;
            if (_voxKeyed && ++_voxQuietSamples >= _voxHoldSamples)
                _voxKeyed = false;
        }
        else
        {
            _voxQuietSamples = 0;
        }
    }

    private void BeginHold()
    {
        State = TxState.CarrierHold;
        _remaining = _holdSamples;
    }

    private void CutCarrier()
    {
        State = TxState.Idle;
        CarrierCut = true;
    }

    private bool BeginStartTone()
    {
        if (_startTone == StartTone.None)
            return false;
        _tone.Begin(_toneLevel, data: _startTone == StartTone.DataBurst);
        switch (_startTone)
        {
            case StartTone.Beep: _tone.Add(1000, 80); break;
            case StartTone.Quindar: _tone.Add(2525, 250); break;
            case StartTone.DataBurst: _tone.Add(1200, 150); break;
        }
        return true;
    }

    private bool BeginEndTone()
    {
        if (_endTone == EndTone.None)
            return false;
        _tone.Begin(_toneLevel);
        switch (_endTone)
        {
            case EndTone.Beep: _tone.Add(1000, 80); break;
            case EndTone.HighBeep: _tone.Add(1750, 60); break;
            case EndTone.TwoToneDown: _tone.Add(1200, 50); _tone.Add(900, 50); break;
            case EndTone.TwoToneUp: _tone.Add(900, 50); _tone.Add(1200, 50); break;
            case EndTone.Quindar: _tone.Add(2475, 250); break;
            case EndTone.Custom: _tone.Add(_customHz, _customMs); break;
        }
        return true;
    }
}
