namespace RadioNoise.Dsp;

/// <summary>受信機(仕様 5.7 節)。</summary>
internal sealed class Receiver
{
    private const double SquelchGapCnrDb = 3;

    // 無変調の搬送波で実測した、CNR(0、2、4 … 24 dB)とスケルチ用ノイズ帯域のレベル(dB)の対応。
    private static readonly double[] NarrowNoise =
        [-8.1, -9.3, -11.1, -13.3, -15.6, -17.8, -19.9, -22.0, -24.0, -26.0, -28.0, -30.0, -32.0];
    private static readonly double[] WideNoise =
        [-8.9, -10.1, -11.8, -14.0, -16.2, -18.3, -20.4, -22.4, -24.5, -26.5, -28.5, -30.5, -32.5];

    private const double MinimumFadeTailMs = 40;
    private const double SsbHangMs = 1000;

    private readonly double _fs;
    private readonly FirHistory _historyI = new(FirDesign.IfTaps), _historyQ = new(FirDesign.IfTaps);
    private readonly float[][] _tapsReal, _tapsImaginary;
    private readonly Butterworth?[] _squelchHigh, _squelchLow;
    private readonly Butterworth[] _audioLow;
    private readonly Butterworth _audioHigh, _audioHighLeaky;
    private readonly double _rssiCoefficient, _noiseCoefficient, _agcAttack, _agcTailRelease, _gateStep;
    private Biquad _deEmphasis, _dcBlock;
    private Smoothed _leakMix, _tuning, _tailLevel;

    private ModeSpec _spec;
    private int _modeIndex;
    private bool _isSsb, _forcedOpen, _toneSquelch, _transmitsTone;
    private double _openThreshold, _closeThreshold, _noiseFloor;
    private double _agcRelease, _agcEnvelope, _agcMinimum;
    private double _previousI, _previousQ, _tuningPhase;
    private double _noiseLevel = 1, _squelchPower;
    private int _openCount, _closeCount, _openSamples, _tailSamples, _fadeSamples;
    private int _tailRemaining, _ignoreSamples;
    private bool _open;
    private double _gate;

    public Receiver(double fs)
    {
        _fs = fs;
        int modes = Enum.GetValues<RadioMode>().Length;
        _tapsReal = new float[modes][];
        _tapsImaginary = new float[modes][];
        _audioLow = new Butterworth[modes];
        _squelchHigh = new Butterworth?[modes];
        _squelchLow = new Butterworth?[modes];
        for (int m = 0; m < modes; m++)
        {
            var spec = ModeSpec.For((RadioMode)m);
            var h = FirDesign.LowPass(fs, spec.IfCutoffHz, FirDesign.IfTaps);
            bool ssb = (RadioMode)m == RadioMode.Ssb;
            double w = ssb ? 2 * Math.PI * 1500 / fs : 0;
            _tapsReal[m] = new float[h.Length];
            _tapsImaginary[m] = new float[h.Length];
            for (int i = 0; i < h.Length; i++)
            {
                double t = i - (h.Length - 1) / 2.0;
                _tapsReal[m][i] = (float)(h[i] * Math.Cos(w * t));
                _tapsImaginary[m][i] = (float)(h[i] * Math.Sin(w * t));
            }
            if (spec.IsFm)
            {
                _squelchHigh[m] = Butterworth.HighPass(fs, spec.SquelchLowHz, 4);
                _squelchLow[m] = Butterworth.LowPass(fs, spec.SquelchHighHz, 4);
            }
            _audioLow[m] = Butterworth.LowPass(fs, spec.AudioHighHz, 4);
        }
        _audioHigh = Butterworth.HighPass(fs, 300, 4);
        _audioHighLeaky = Butterworth.HighPass(fs, 300, 2);
        _deEmphasis.SetEmphasis(fs, double.PositiveInfinity, 300);
        _dcBlock.SetFirstOrderHighPass(fs, 20);
        _rssiCoefficient = Coefficient(50);
        _noiseCoefficient = Coefficient(5);
        _agcAttack = Coefficient(3);
        // テールの間に背景ノイズが聞こえるよう、利得を速く持ち上げる。
        _agcTailRelease = Coefficient(10);
        _gateStep = 1000.0 / (2 * fs);
        _openSamples = Ms(15);
        _leakMix = new Smoothed(fs, 0);
        _tuning = new Smoothed(fs, 0);
        _tailLevel = new Smoothed(fs, 1, 0.5);
    }

    private static double NoiseAtCnr(double[] table, double cnr)
    {
        double x = Math.Clamp(cnr / 2, 0, table.Length - 1.001);
        int i = (int)x;
        return table[i] + (table[i + 1] - table[i]) * (x - i);
    }

    private double Coefficient(double ms) => 1 - Math.Exp(-1000.0 / (ms * _fs));

    private int Ms(double ms) => (int)Math.Round(ms * _fs / 1000);

    /// <summary>検波出力 d[n](FM は最大偏移で 1)。</summary>
    public double Detected { get; private set; }

    /// <summary>受信電力(雑音の密度を 1/fs とした値)。</summary>
    public double Rssi { get; private set; }

    /// <summary>無信号の雑音に対する受信強度(dB)。</summary>
    public double RssiAboveNoiseDb => Db.FromPower(Rssi / _noiseFloor);

    /// <summary>スケルチ用ノイズ帯域のレベル(dB)。</summary>
    public double SquelchNoiseDb => Db.FromPower(_noiseLevel);

    public bool SquelchOpen => _open || _forcedOpen;

    public bool InTail => _tailRemaining > 0 && SquelchOpen;

    /// <summary>出力が完全に閉じているか。</summary>
    public bool IsClosed => !_open && !_forcedOpen && _gate == 0;

    public void Apply(RadioParameters p, ModeSpec spec, bool snap)
    {
        _spec = spec;
        _modeIndex = (int)p.Mode;
        _isSsb = p.Mode == RadioMode.Ssb;
        _forcedOpen = p.SquelchOpen;
        _toneSquelch = p.ToneSquelch && spec.IsFm;
        _transmitsTone = p.Ctcss && spec.IsFm;
        _noiseFloor = spec.NoiseBandwidthHz / _fs;
        double openCnr = 3 + 0.17 * p.SquelchDepth;
        if (spec.IsFm)
        {
            var table = p.Mode == RadioMode.FmNarrow ? NarrowNoise : WideNoise;
            _openThreshold = Db.ToPower(NoiseAtCnr(table, openCnr));
            _closeThreshold = Db.ToPower(NoiseAtCnr(table, openCnr - SquelchGapCnrDb));
        }
        else
        {
            // 搬送波スケルチは、その CNR での受信電力(信号の平均電力と雑音の和)をしきい値にする。
            _openThreshold = _noiseFloor * (1 + Db.ToPower(openCnr));
            _closeThreshold = _noiseFloor * (1 + Db.ToPower(openCnr - SquelchGapCnrDb));
        }
        _tailSamples = Ms(p.TailMs);
        // 送信中のフェードでは、リバースバーストに相当する「なし」でも短いノイズが出る。
        _fadeSamples = Ms(_isSsb ? SsbHangMs : Math.Max(p.TailMs, MinimumFadeTailMs));
        _agcRelease = Coefficient(p.AgcReleaseMs);
        // 最大利得 40 dB は、信号の強さ 100(CNR 40 dB)の信号を基準にする。雑音の実効値と同じになる。
        _agcMinimum = Math.Sqrt(_noiseFloor);
        _leakMix.SetTarget(p.CtcssLeak ? 1 : 0);
        _tuning.SetTarget(p.TuningOffsetHz);
        TailGain = Db.ToAmplitude(p.TailLevelDb);
        if (snap)
        {
            _leakMix.Snap();
            _tuning.Snap();
        }
    }

    private double TailGain { get; set; } = 0.5;

    public void Reset()
    {
        _historyI.Reset();
        _historyQ.Reset();
        foreach (var f in _squelchHigh)
            f?.Reset();
        foreach (var f in _squelchLow)
            f?.Reset();
        foreach (var f in _audioLow)
            f.Reset();
        _audioHigh.Reset();
        _audioHighLeaky.Reset();
        _deEmphasis.Reset();
        _dcBlock.Reset();
        _previousI = _previousQ = 0;
        _noiseLevel = 1;
        _squelchPower = Rssi = _noiseFloor;
        _agcEnvelope = 0;
        _openCount = _closeCount = _tailRemaining = _ignoreSamples = 0;
        _open = false;
        _gate = 0;
        _tailLevel.SetTarget(1);
        _tailLevel.Snap();
    }

    public double Step(double ri, double rq, bool carrierCut, bool carrierOn)
    {
        _historyI.Push(ri);
        _historyQ.Push(rq);
        double i, q;
        var real = _tapsReal[_modeIndex];
        if (_isSsb)
        {
            var imaginary = _tapsImaginary[_modeIndex];
            i = _historyI.Dot(real) - _historyQ.Dot(imaginary);
            q = _historyI.Dot(imaginary) + _historyQ.Dot(real);
        }
        else
        {
            i = _historyI.Dot(real);
            q = _historyQ.Dot(real);
        }
        double power = i * i + q * q;
        Rssi += (power - Rssi) * _rssiCoefficient;

        double audio = _spec.IsFm ? DetectFm(i, q) : DetectAmplitude(i, q, power);
        UpdateSquelch(carrierCut, carrierOn);

        audio = _audioLow[_modeIndex].Process(audio);
        double high = _audioHigh.Process(audio), leaky = _audioHighLeaky.Process(audio);
        audio = high + (leaky - high) * _leakMix.Next();

        _gate = Math.Clamp(_gate + (SquelchOpen ? _gateStep : -_gateStep), 0, 1);
        _tailLevel.SetTarget(_tailRemaining > 0 && !_forcedOpen ? TailGain : 1);
        if (_tailRemaining > 0)
            _tailRemaining--;
        return audio * _tailLevel.Next() * _gate;
    }

    private double DetectFm(double i, double q)
    {
        double re = i * _previousI + q * _previousQ;
        double im = q * _previousI - i * _previousQ;
        _previousI = i;
        _previousQ = q;
        double d = Math.Atan2(im, re) * _fs / (2 * Math.PI * _spec.DeviationHz);
        Detected = d;
        double n = _squelchLow[_modeIndex]!.Process(_squelchHigh[_modeIndex]!.Process(d));
        _noiseLevel += (n * n - _noiseLevel) * _noiseCoefficient;
        return _deEmphasis.Process(d);
    }

    private double DetectAmplitude(double i, double q, double power)
    {
        double magnitude = Math.Sqrt(power);
        _agcEnvelope += (magnitude - _agcEnvelope) * 
            (magnitude > _agcEnvelope ? _agcAttack : _tailRemaining > 0 ? _agcTailRelease : _agcRelease);
        double gain = 1 / Math.Max(_agcEnvelope, _agcMinimum);
        _squelchPower += (power - _squelchPower) * _noiseCoefficient;
        if (!_isSsb)
        {
            Detected = magnitude * gain;
            return _dcBlock.Process(Detected);
        }
        _tuningPhase += 2 * Math.PI * _tuning.Next() / _fs;
        if (_tuningPhase > Math.PI) _tuningPhase -= 2 * Math.PI;
        else if (_tuningPhase < -Math.PI) _tuningPhase += 2 * Math.PI;
        var (sin, cos) = Math.SinCos(_tuningPhase);
        Detected = (i * cos + q * sin) * gain;
        return Detected * 0.7;
    }

    private void UpdateSquelch(bool carrierCut, bool carrierOn)
    {
        if (carrierCut)
        {
            _openCount = _closeCount = 0;
            if (_tailSamples == 0)
            {
                _open = false;
                _noiseLevel = 1;
            }
            else if (_open)
            {
                _tailRemaining = _tailSamples + Ms(20);
            }
            // IF フィルターに残った自局の信号が抜けるまで(約 3 ms)、受信電力を測らない。
            _ignoreSamples = Ms(4);
        }
        else if (carrierOn)
        {
            _tailRemaining = 0;
        }

        if (_ignoreSamples > 0)
        {
            _ignoreSamples--;
            _squelchPower = _noiseFloor;
        }

        bool clear, lost;
        if (_spec.IsFm)
        {
            bool tone = !_toneSquelch || (_transmitsTone && carrierOn);
            clear = _noiseLevel < _openThreshold && tone;
            lost = _noiseLevel > _closeThreshold || !tone;
        }
        else
        {
            clear = _squelchPower > _openThreshold;
            lost = _squelchPower < _closeThreshold;
        }

        if (!_open)
        {
            _openCount = clear ? _openCount + 1 : 0;
            if (_openCount >= _openSamples)
            {
                _open = true;
                _closeCount = 0;
            }
            return;
        }

        // ノイズの揺らぎで一瞬しきい値をまたいでも、数え直しにはしない。
        if (lost)
            _closeCount++;
        else if (clear)
            _closeCount = 0;
        else if (_closeCount > 0)
            _closeCount--;
        if (_closeCount >= (carrierOn ? _fadeSamples : Math.Max(1, _tailSamples)))
        {
            _open = false;
            _openCount = 0;
            _tailRemaining = 0;
        }
    }
}
