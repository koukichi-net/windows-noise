namespace RadioNoise.Dsp;

/// <summary>電波の伝搬路(仕様 5.6 節)。雑音の大きさを固定し、信号の振幅で CNR を決める。</summary>
internal sealed class Channel
{
    private const int ControlInterval = 32;
    private const int DelayLength = 256; // 2 のべき乗。3 ms(144 サンプル)より長い

    private readonly double _fs;
    private readonly Rng _rng;
    private readonly Fading _fading;
    private readonly Interferer[] _interferers;
    private readonly RayleighProcess _secondPath;
    private readonly ImpulseNoise _impulses;
    private readonly double[] _delayI = new double[DelayLength], _delayQ = new double[DelayLength];
    private InterpolatedGain _gain, _secondGain;
    private Smoothed _amplitude, _multipath, _delay;
    private double _secondDoppler;
    private int _control, _position;

    public Channel(double fs, Rng rng, PhraseSource phrases)
    {
        _fs = fs;
        _rng = rng;
        _fading = new Fading(rng);
        _secondPath = new RayleighProcess(rng);
        _impulses = new ImpulseNoise(fs, rng);
        Interferer1 = new Interferer(fs, rng, phrases);
        Interferer2 = new Interferer(fs, rng, phrases);
        EventInterferer = new Interferer(fs, rng, phrases);
        DoublingInterferer = new Interferer(fs, rng, phrases);
        _interferers = [Interferer1, Interferer2, EventInterferer, DoublingInterferer];
        _amplitude = _multipath = new Smoothed(fs, 0);
        _delay = new Smoothed(fs, 48, 30);
        _gain.Snap(1, 0);
    }

    public Interferer Interferer1 { get; }

    public Interferer Interferer2 { get; }

    /// <summary>偶発イベント(P5)専用の混信波。</summary>
    public Interferer EventInterferer { get; }

    /// <summary>同時送信(P10)専用の混信波。</summary>
    public Interferer DoublingInterferer { get; }

    public ImpulseNoise Impulses => _impulses;

    public bool HasInterference => Interferer1.Active || Interferer2.Active || EventInterferer.Active || DoublingInterferer.Active;

    public double I { get; private set; }

    public double Q { get; private set; }

    /// <summary>フェージングを含む瞬時の利得の電力。</summary>
    public double GainPower => _gain.I * _gain.I + _gain.Q * _gain.Q;

    public void Apply(RadioParameters p, ModeSpec spec, bool snap)
    {
        _fading.Apply(p);
        _impulses.Apply(p);
        _amplitude.SetTarget(Math.Sqrt(Db.ToPower(p.CnrDb) * spec.NoiseBandwidthHz / _fs) / spec.ReferenceLevel);
        _multipath.SetTarget(p.MultipathLevel);
        _delay.SetTarget(p.MultipathDelayMs * _fs / 1000);
        _secondDoppler = p.MultipathDopplerHz;
        Interferer1.Apply(InterfererSettings.From(p.Interferer1), p.InterferenceEnabled, spec, p.DopplerHz, snap);
        Interferer2.Apply(InterfererSettings.From(p.Interferer2), p.InterferenceEnabled, spec, p.DopplerHz, snap);
        if (snap)
        {
            _amplitude.Snap();
            _multipath.Snap();
            _delay.Snap();
        }
    }

    public void Reset()
    {
        Array.Clear(_delayI);
        Array.Clear(_delayQ);
    }

    public void Step(double si, double sq, SituationDirector situation)
    {
        double multipath = _multipath.Next();
        if (_control-- <= 0)
        {
            _control = ControlInterval - 1;
            double dt = ControlInterval / _fs;
            var g = _fading.Step(dt, situation);
            _gain.SetTarget(g.I, g.Q, ControlInterval);
            if (multipath > 0)
            {
                var g2 = _secondPath.Step(_secondDoppler, dt);
                _secondGain.SetTarget(g2.I, g2.Q, ControlInterval);
            }
            foreach (var interferer in _interferers)
                if (interferer.Active)
                    interferer.StepControl(ControlInterval);
        }
        _gain.Next();

        _position = (_position + 1) & (DelayLength - 1);
        _delayI[_position] = si;
        _delayQ[_position] = sq;
        double delay = _delay.Next();
        if (multipath > 0)
        {
            _secondGain.Next();
            int whole = (int)delay;
            double fraction = delay - whole;
            int a = (_position - whole) & (DelayLength - 1), b = (a - 1) & (DelayLength - 1);
            double di = _delayI[a] + (_delayI[b] - _delayI[a]) * fraction;
            double dq = _delayQ[a] + (_delayQ[b] - _delayQ[a]) * fraction;
            si += multipath * (di * _secondGain.I - dq * _secondGain.Q);
            sq += multipath * (di * _secondGain.Q + dq * _secondGain.I);
        }

        double amplitude = _amplitude.Next();
        double i = amplitude * (si * _gain.I - sq * _gain.Q);
        double q = amplitude * (si * _gain.Q + sq * _gain.I);

        foreach (var interferer in _interferers)
        {
            if (!interferer.Active)
                continue;
            interferer.Step(amplitude);
            i += interferer.I;
            q += interferer.Q;
        }

        _impulses.Step();
        var (wi, wq) = _rng.NextGaussianPair();
        I = i + _impulses.I + wi * Math.Sqrt(0.5);
        Q = q + _impulses.Q + wq * Math.Sqrt(0.5);
    }
}
