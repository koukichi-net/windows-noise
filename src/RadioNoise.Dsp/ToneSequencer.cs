namespace RadioNoise.Dsp;

/// <summary>開始音、終了音、警告音など、区間の並びとして表した音を作る。</summary>
internal sealed class ToneSequencer
{
    private const int MaxSegments = 4;
    private readonly double _fs;
    private readonly Rng _rng;
    private readonly double[] _hz = new double[MaxSegments];
    private readonly int[] _length = new int[MaxSegments];
    private readonly int _ramp;
    private int _count, _segment, _position;
    private double _phase, _bitPhase, _level, _release;
    private bool _data, _bit;

    public ToneSequencer(double fs, Rng rng)
    {
        _fs = fs;
        _rng = rng;
        _ramp = (int)(0.003 * fs);
    }

    public bool Active { get; private set; }

    public void Begin(double level, bool data = false)
    {
        _count = _segment = _position = 0;
        _phase = _bitPhase = 0;
        _level = level;
        _release = 1;
        _data = data;
        Active = true;
    }

    /// <summary>区間を足す。周波数 0 は無音。</summary>
    public void Add(double hz, double ms)
    {
        _hz[_count] = hz;
        _length[_count++] = (int)Math.Round(ms * _fs / 1000);
    }

    public void Stop() => Active = false;

    /// <param name="abort">途中でやめる。3 ms で消える。</param>
    public double Next(bool abort)
    {
        if (!Active)
            return 0;
        double hz = _hz[_segment];
        int length = _length[_segment];
        if (_data)
        {
            _bitPhase += 1200 / _fs;
            if (_bitPhase >= 1)
            {
                _bitPhase -= 1;
                _bit = (_rng.NextUInt64() & 1) != 0;
            }
            hz = _bit ? 1800 : 1200;
        }
        if (abort)
            _release -= 1.0 / _ramp;

        double y = 0;
        if (hz > 0)
        {
            double ramp = Math.Min(1.0, Math.Min(_position, length - _position) / (double)_ramp);
            y = Math.Sin(_phase) * ramp * Math.Max(0, _release) * _level;
            _phase += 2 * Math.PI * hz / _fs;
            if (_phase > Math.PI)
                _phase -= 2 * Math.PI;
        }
        if (++_position >= length)
        {
            _position = 0;
            if (++_segment >= _count)
                Active = false;
        }
        if (_release <= 0)
            Active = false;
        return y;
    }
}
