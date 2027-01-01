namespace RadioNoise.Dsp;

/// <summary>スピーカーの音色、原音の混合、音量、リミッター(仕様 5.8 節)。</summary>
internal sealed class OutputStage
{
    public const double Ceiling = 0.8912509381337456; // -1 dBFS

    private Biquad _high, _peak, _low;
    private Smoothed _toneMix, _drive, _dryMix, _gain;
    private readonly LookaheadLimiter _limiter;

    public OutputStage(double fs)
    {
        _high.SetHighPass(fs, 350, Math.Sqrt(0.5));
        _peak.SetPeaking(fs, 1500, 1.2, 5);
        _low.SetLowPass(fs, 3200, Math.Sqrt(0.5));
        _toneMix = _dryMix = new Smoothed(fs, 0);
        _drive = _gain = new Smoothed(fs, 1);
        _limiter = new LookaheadLimiter(fs, Ceiling);
    }

    /// <summary>加工前の声も混ぜるか。</summary>
    public bool UsesDry { get; private set; }

    public void Apply(RadioParameters p, bool snap)
    {
        _toneMix.SetTarget(p.SpeakerTone ? 1 : 0);
        _drive.SetTarget(Db.ToAmplitude(p.SpeakerDriveDb));
        _dryMix.SetTarget(p.DryMixPercent / 100);
        _gain.SetTarget(Db.ToAmplitude(p.OutputGainDb));
        UsesDry = p.DryMixPercent > 0;
        if (snap)
        {
            _toneMix.Snap();
            _drive.Snap();
            _dryMix.Snap();
            _gain.Snap();
        }
    }

    public void Reset()
    {
        _high.Reset();
        _peak.Reset();
        _low.Reset();
        _limiter.Reset();
    }

    public double Step(double wet, double dry, double fade)
    {
        double toned = _low.Process(_peak.Process(_high.Process(wet)));
        double drive = _drive.Next();
        // tanh(x·d)/√d。駆動量を上げると、小さい音は持ち上がり、大きい音は潰れる。
        if (toned != 0)
            toned = Math.Tanh(toned * drive) / Math.Sqrt(drive);
        double y = wet + (toned - wet) * _toneMix.Next();
        y = (y + (dry - y) * _dryMix.Next()) * _gain.Next() * fade;
        return _limiter.Process(y);
    }
}

/// <summary>先読み 1 ms のピークリミッター。</summary>
internal sealed class LookaheadLimiter
{
    private readonly int _window;
    private readonly double _ceiling, _release;
    private readonly double[] _delay, _average, _minValue;
    private readonly long[] _minIndex;
    private int _position, _head, _count;
    private long _n;
    private double _held = 1, _sum;

    public LookaheadLimiter(double fs, double ceiling)
    {
        _window = (int)Math.Round(fs / 1000);
        _ceiling = ceiling;
        _release = 1 - Math.Exp(-1000.0 / (50 * fs));
        _delay = new double[_window];
        _average = new double[_window];
        _minValue = new double[_window + 1];
        _minIndex = new long[_window + 1];
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_delay);
        Array.Fill(_average, 1);
        _sum = _window;
        _held = 1;
        _head = _count = _position = 0;
    }

    public double Process(double x)
    {
        double a = Math.Abs(x);
        double required = a > _ceiling ? _ceiling / a : 1;

        // 先読み区間の最小値を単調キューで求める。
        int capacity = _minValue.Length;
        _n++;
        if (_count > 0 && _minIndex[_head] <= _n - _window)
        {
            _head = (_head + 1) % capacity;
            _count--;
        }
        while (_count > 0 && _minValue[(_head + _count - 1) % capacity] >= required)
            _count--;
        int tail = (_head + _count) % capacity;
        _minValue[tail] = required;
        _minIndex[tail] = _n;
        _count++;
        double minimum = _minValue[_head];

        _held = minimum < _held ? minimum : _held + (minimum - _held) * _release;
        if (_held > 1 - 1e-9)
            _held = 1;

        _sum += _held - _average[_position];
        _average[_position] = _held;
        double delayed;
        _delay[_position] = x;
        _position = (_position + 1) % _window;
        delayed = _delay[_position];
        return Math.Clamp(delayed * (_sum / _window), -_ceiling, _ceiling);
    }
}
