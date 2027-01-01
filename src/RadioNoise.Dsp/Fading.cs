namespace RadioNoise.Dsp;

/// <summary>正弦波合成法によるレイリー過程。E|R|² = 1。</summary>
internal sealed class RayleighProcess
{
    private const int Waves = 16;
    private readonly double[] _cosAngle = new double[Waves];
    private readonly double[] _phase = new double[Waves];

    public RayleighProcess(Rng rng)
    {
        for (int i = 0; i < Waves; i++)
        {
            _cosAngle[i] = Math.Cos(2 * Math.PI * (i + rng.NextDouble()) / Waves);
            _phase[i] = rng.Range(0, 2 * Math.PI);
        }
    }

    public (double I, double Q) Step(double dopplerHz, double dt)
    {
        double i = 0, q = 0;
        double w = 2 * Math.PI * dopplerHz * dt;
        for (int n = 0; n < Waves; n++)
        {
            double p = _phase[n] + w * _cosAngle[n];
            if (p > Math.PI) p -= 2 * Math.PI;
            else if (p < -Math.PI) p += 2 * Math.PI;
            _phase[n] = p;
            var (sin, cos) = Math.SinCos(p);
            i += cos;
            q += sin;
        }
        return (i * 0.25, q * 0.25); // 1 / sqrt(16)
    }
}

/// <summary>32 サンプルごとに計算し、その間を線形補間する複素利得。</summary>
internal struct InterpolatedGain
{
    public double I, Q;
    private double _stepI, _stepQ;

    public void Snap(double i, double q)
    {
        I = i;
        Q = q;
        _stepI = _stepQ = 0;
    }

    public void SetTarget(double i, double q, int interval)
    {
        _stepI = (i - I) / interval;
        _stepQ = (q - Q) / interval;
    }

    public void Next()
    {
        I += _stepI;
        Q += _stepQ;
    }
}

/// <summary>目的の信号に掛けるフェージング、遮蔽、QSB(仕様 5.6 節の g[n])。</summary>
internal sealed class Fading
{
    private readonly Rng _rng;
    private readonly RayleighProcess _rayleigh;
    private double _shadow, _qsbPhase, _qsbRate = 1, _moving;
    private double _k, _shadowSeconds, _qsbDepth, _qsbPeriod;

    public Fading(Rng rng)
    {
        _rng = rng;
        _rayleigh = new RayleighProcess(rng);
        _shadow = rng.NextGaussian();
    }

    public void Apply(RadioParameters p)
    {
        _k = RiceanK(p.LineOfSight);
        _shadowSeconds = p.ShadowSeconds;
        _qsbDepth = p.QsbDepthDb;
        _qsbPeriod = p.QsbPeriodSeconds;
    }

    /// <summary>「見通しの良さ」0 から 100 を K = 0 から 20 に対応させる。30 で約 2。</summary>
    public static double RiceanK(double lineOfSight) => 20 * (lineOfSight / 100) * (lineOfSight / 100);

    /// <param name="dt">前回からの秒数。</param>
    /// <param name="situation">シナリオなどを反映した移動の速さ、遮蔽、利得。</param>
    public (double I, double Q) Step(double dt, SituationDirector situation)
    {
        double doppler = situation.DopplerHz, sigma = situation.ShadowSigmaDb;
        // 静止中は利得 1。CNR が設定値どおりになる。切り替えは約 20 ms でつなぐ。
        double target = doppler >= 0.05 ? 1 : 0;
        _moving += Math.Clamp(target - _moving, -dt / 0.02, dt / 0.02);
        double i = 1, q = 0;
        if (_moving > 0)
        {
            var r = _rayleigh.Step(doppler, dt);
            double direct = Math.Sqrt(_k / (_k + 1)), scattered = Math.Sqrt(1 / (_k + 1));
            i += (direct + scattered * r.I - 1) * _moving;
            q = scattered * r.Q * _moving;
        }

        double db = situation.GainDb;
        if (sigma > 0)
        {
            double a = Math.Exp(-dt / _shadowSeconds);
            _shadow = a * _shadow + Math.Sqrt(1 - a * a) * _rng.NextGaussian();
            db += sigma * _shadow;
        }
        if (_qsbDepth > 0)
        {
            _qsbPhase += dt / _qsbPeriod * _qsbRate;
            if (_qsbPhase >= 1)
            {
                _qsbPhase -= 1;
                _qsbRate = 1 / _rng.Range(0.7, 1.3);
            }
            db -= _qsbDepth * (0.5 - 0.5 * Math.Cos(2 * Math.PI * _qsbPhase));
        }
        if (db != 0)
        {
            double gain = Db.ToAmplitude(db);
            i *= gain;
            q *= gain;
        }
        return (i, q);
    }
}
