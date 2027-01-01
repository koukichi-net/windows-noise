namespace RadioNoise.Dsp;

/// <summary>
/// 内容が聞き取れない声のような信号。のこぎり波をフォルマント共振器に通し、音節状の包絡を付ける。
/// 混信波、テスト送信、CLI の testsignal で使う。
/// </summary>
public sealed class PseudoVoice
{
    private const int ControlInterval = 32;
    private static readonly (double Min, double Max, double Q, double Gain)[] Formants =
    [
        (300, 800, 5, 1.0), (900, 2200, 8, 0.8), (2300, 2900, 10, 0.5), (3200, 3700, 12, 0.25),
    ];

    private readonly double _fs;
    private readonly Rng _rng;
    private readonly Biquad[] _resonators = new Biquad[Formants.Length];
    private readonly double[] _formant = new double[Formants.Length];
    private readonly double[] _formantTarget = new double[Formants.Length];
    private double _pitch = 130, _pitchTarget = 130, _phase;
    private double _envelope, _envelopeTarget;
    private double _syllableRemaining, _formantRemaining;
    private bool _speaking;
    private int _control;

    public PseudoVoice(int sampleRate = 48000, ulong seed = 1) : this(sampleRate, new Rng(seed)) { }

    internal PseudoVoice(double fs, Rng rng)
    {
        _fs = fs;
        _rng = rng;
        for (int i = 0; i < Formants.Length; i++)
            _formant[i] = _formantTarget[i] = (Formants[i].Min + Formants[i].Max) / 2;
    }

    /// <summary>次のサンプル(ピークはおよそ 0.5)。</summary>
    public double Next()
    {
        if (_control-- <= 0)
        {
            _control = ControlInterval - 1;
            UpdateControl();
        }

        _phase += _pitch / _fs;
        if (_phase >= 1)
            _phase -= 1;
        double source = 2 * _phase - 1;
        double y = 0;
        for (int i = 0; i < _resonators.Length; i++)
            y += _resonators[i].Process(source) * Formants[i].Gain;
        _envelope += (_envelopeTarget - _envelope) * 0.0007;
        return Math.Clamp(y * _envelope * 1.6, -1, 1);
    }

    public void Fill(Span<float> destination)
    {
        for (int i = 0; i < destination.Length; i++)
            destination[i] = (float)Next();
    }

    private void UpdateControl()
    {
        double dt = ControlInterval / _fs;
        _syllableRemaining -= dt;
        if (_syllableRemaining <= 0)
        {
            // 音節(3 から 6 Hz の半周期)と短い谷を交互に置き、ときどき長い間を入れる。
            _speaking = !_speaking;
            double half = 0.5 / _rng.Range(3, 6);
            _syllableRemaining = _speaking ? half * 1.3 : half * 0.7;
            if (!_speaking && _rng.NextDouble() < 0.12)
                _syllableRemaining += _rng.Range(0.15, 0.5);
            _envelopeTarget = _speaking ? _rng.Range(0.5, 1.0) : 0.04;
            _pitchTarget = Math.Clamp(_pitchTarget + _rng.NextGaussian() * 15, 90, 220);
        }

        _formantRemaining -= dt;
        if (_formantRemaining <= 0)
        {
            _formantRemaining = 1.0 / _rng.Range(2, 5);
            for (int i = 0; i < Formants.Length; i++)
                _formantTarget[i] = _rng.Range(Formants[i].Min, Formants[i].Max);
        }

        _pitch += (_pitchTarget - _pitch) * 0.01;
        for (int i = 0; i < Formants.Length; i++)
        {
            _formant[i] += (_formantTarget[i] - _formant[i]) * 0.02;
            _resonators[i].SetResonator(_fs, _formant[i], Formants[i].Q);
        }
    }
}
