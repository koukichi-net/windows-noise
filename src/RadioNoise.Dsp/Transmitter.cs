namespace RadioNoise.Dsp;

/// <summary>送信機の音声処理と変調(仕様 5.4 節、5.5 節)。</summary>
internal sealed class Transmitter
{
    private const double CtcssAmplitude = 0.12;
    // 実効値の目標は -12 dBFS。-20 dBFS では、話し声が背景ノイズやスケルチテールより 10 dB 以上小さくなった。
    private const double AgcTargetPower = 0.0631;
    private const double AgcMaxGain = 10; // +20 dB
    private const double AgcMinGain = 0.1;

    private readonly double _fs;
    private readonly Rng _rng;
    private readonly Butterworth _highPass, _splatter;
    private readonly FirHistory _hilbertHistory = new(FirDesign.HilbertTaps);
    private readonly float[] _hilbertTaps = FirDesign.Hilbert();
    private readonly double _agcAttack, _agcRelease;
    private Biquad _micTone, _preEmphasis;
    private Smoothed _inputGain, _depth, _micToneMix, _agcMix, _ctcssLevel, _alternatorLevel;
    private double _agcPower = AgcTargetPower;
    private double _ctcssHz, _ctcssPhase, _alternatorPhase, _alternatorHz = 900, _alternatorTarget = 900;
    private int _alternatorCountdown;
    private double _phase;
    private ModeSpec _spec;
    private bool _isSsb;

    public Transmitter(double fs, Rng rng)
    {
        _fs = fs;
        _rng = rng;
        _highPass = Butterworth.HighPass(fs, 300, 4);
        _splatter = Butterworth.LowPass(fs, 3000, 5);
        _micTone.SetPeaking(fs, 1800, 1, 4);
        _preEmphasis.SetEmphasis(fs, 300, 3000);
        _agcAttack = 1 - Math.Exp(-1000.0 / (5 * fs));
        _agcRelease = 1 - Math.Exp(-1000.0 / (400 * fs));
        _inputGain = _depth = new Smoothed(fs, 1);
        _micToneMix = _agcMix = _ctcssLevel = _alternatorLevel = new Smoothed(fs, 0);
    }

    /// <summary>変調器への入力(絶対値 1 以下)。</summary>
    public double ModulatorInput { get; private set; }

    public bool LimiterActive { get; private set; }

    /// <summary>電池切れの演出で変調を浅くする倍率。</summary>
    public double DepthGain { get; set; } = 1;

    /// <summary>電池切れの演出による搬送波の周波数のずれ(Hz)。</summary>
    public double CarrierOffsetHz { get; set; }

    public double I { get; private set; }

    public double Q { get; private set; }

    public void Apply(RadioParameters p, ModeSpec spec, bool snap)
    {
        _spec = spec;
        _isSsb = p.Mode == RadioMode.Ssb;
        _inputGain.SetTarget(Db.ToAmplitude(p.InputGainDb));
        _depth.SetTarget(Db.ToAmplitude(p.ModulationDepthDb));
        _micToneMix.SetTarget(p.MicTone ? 1 : 0);
        _agcMix.SetTarget(p.MicAgc ? 1 : 0);
        _ctcssLevel.SetTarget(p.Ctcss && spec.IsFm ? CtcssAmplitude : 0);
        _ctcssHz = p.CtcssHz;
        _alternatorLevel.SetTarget(p.Alternator ? Db.ToAmplitude(p.AlternatorLevelDb) : 0);
        if (snap)
        {
            _inputGain.Snap();
            _depth.Snap();
            _micToneMix.Snap();
            _agcMix.Snap();
            _ctcssLevel.Snap();
            _alternatorLevel.Snap();
        }
    }

    /// <param name="keepAgc">待機からの復帰で、前の送信で決まった AGC の利得を引き継ぐ。</param>
    public void Reset(bool keepAgc = false)
    {
        _highPass.Reset();
        _splatter.Reset();
        _micTone.Reset();
        _preEmphasis.Reset();
        _hilbertHistory.Reset();
        if (!keepAgc)
            _agcPower = AgcTargetPower;
        _phase = 0;
        I = Q = ModulatorInput = 0;
    }

    public void Step(double mic, KeyingController keying)
    {
        double x = mic * _inputGain.Next();

        // 語間で利得が上がらないよう、声がある間だけ追従する。
        if (keying.VoiceActive)
        {
            double power = x * x;
            _agcPower += (power - _agcPower) * (power > _agcPower ? _agcAttack : _agcRelease);
        }
        double agcGain = Math.Clamp(Math.Sqrt(AgcTargetPower / Math.Max(_agcPower, 1e-12)), AgcMinGain, AgcMaxGain);
        x *= 1 + (agcGain - 1) * _agcMix.Next();

        x = _highPass.Process(x);
        x += (_micTone.Process(x) - x) * _micToneMix.Next();
        if (_spec.IsFm)
            x = _preEmphasis.Process(x);

        x *= _depth.Next() * DepthGain;
        LimiterActive = Math.Abs(x) > 0.7;
        x = _splatter.Process(SoftClip(x));

        double ctcssLevel = _ctcssLevel.Next();
        double alternatorLevel = _alternatorLevel.Next();
        double m = x * keying.VoiceGate * (1 - ctcssLevel - alternatorLevel) + keying.Tone;
        if (ctcssLevel > 0)
        {
            _ctcssPhase += 2 * Math.PI * _ctcssHz / _fs;
            if (_ctcssPhase > Math.PI)
                _ctcssPhase -= 2 * Math.PI;
            m += Math.Sin(_ctcssPhase) * ctcssLevel;
        }
        if (alternatorLevel > 0)
            m += NextAlternator() * alternatorLevel;
        // フィルターの行き過ぎと加算分で偏移の上限を超えないようにする。
        m = Math.Clamp(m, -1, 1);
        ModulatorInput = m;

        double e = keying.Carrier;
        double offset = keying.FrequencyOffset + CarrierOffsetHz;
        if (_isSsb)
        {
            _hilbertHistory.Push(m);
            double md = _hilbertHistory[FirDesign.HilbertTaps / 2];
            double mh = _hilbertHistory.Dot(_hilbertTaps);
            AdvancePhase(offset);
            var (sin, cos) = Math.SinCos(_phase);
            I = e * (md * cos - mh * sin);
            Q = e * (md * sin + mh * cos);
        }
        else
        {
            AdvancePhase(offset + (_spec.IsFm ? _spec.DeviationHz * m : 0));
            var (sin, cos) = Math.SinCos(_phase);
            double amplitude = _spec.IsFm ? e : e * (1 + 0.9 * m) / 1.9;
            I = amplitude * cos;
            Q = amplitude * sin;
        }
    }

    private void AdvancePhase(double hz)
    {
        _phase += 2 * Math.PI * hz / _fs;
        if (_phase > Math.PI)
            _phase -= 2 * Math.PI;
        else if (_phase < -Math.PI)
            _phase += 2 * Math.PI;
    }

    private double NextAlternator()
    {
        if (_alternatorCountdown-- <= 0)
        {
            _alternatorCountdown = (int)(_fs * _rng.Range(1, 4));
            _alternatorTarget = _rng.Range(300, 2000);
        }
        _alternatorHz += (_alternatorTarget - _alternatorHz) * (1.0 / _fs);
        _alternatorPhase += _alternatorHz / _fs;
        if (_alternatorPhase >= 1)
            _alternatorPhase -= 1;
        return 2 * _alternatorPhase - 1;
    }

    /// <summary>±0.7 まで線形、そこから ±1.0 へ滑らかに飽和する。</summary>
    internal static double SoftClip(double x)
    {
        const double knee = 0.7, range = 1 - knee;
        double a = Math.Abs(x);
        return a <= knee ? x : Math.CopySign(knee + range * Math.Tanh((a - knee) / range), x);
    }
}
