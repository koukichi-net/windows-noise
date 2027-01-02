namespace RadioNoise.Dsp;

/// <summary>点火、電力線、空電、接点のインパルス性雑音 p[n](仕様 5.6 節)。</summary>
internal sealed class ImpulseNoise
{
    private const int StaticSlots = 4;
    private readonly double _fs;
    private readonly Rng _rng;

    private double _ignition, _ignitionPeriod, _ignitionCountdown;
    private double _powerLine, _mainsPeriod, _mainsPosition, _arcStart, _arcEnd, _arcCountdown;
    private double _staticRate, _staticLevel, _staticCountdown;
    private readonly double[] _staticEnvelope = new double[StaticSlots];
    private readonly double[] _staticDecay = new double[StaticSlots];
    private bool _staticActive;
    private double _contactRate, _burstLevel, _contactLevel, _contactCountdown, _burstRemaining, _burstCountdown;

    public double I, Q;

    public ImpulseNoise(double fs, Rng rng)
    {
        _fs = fs;
        _rng = rng;
        _staticCountdown = rng.NextExponential();
        _contactCountdown = rng.NextExponential();
    }

    public void Apply(RadioParameters p)
    {
        bool on = p.NoiseAmount > 0;
        double scaleDb = -20 + 0.3 * p.NoiseAmount;
        double Level(double db) => on && db > 0 ? Db.ToAmplitude(db + scaleDb) : 0;

        _ignition = Level(p.IgnitionDb);
        _ignitionPeriod = _fs * 120 / (p.IgnitionRpm * Math.Round(p.IgnitionCylinders));
        _powerLine = Level(p.PowerLineDb);
        _mainsPeriod = _fs / (2 * p.MainsHz);
        _staticLevel = Level(p.StaticDb);
        _staticRate = _staticLevel > 0 ? p.StaticRate / _fs : 0;
        _contactLevel = Level(p.ContactDb);
        _contactRate = _contactLevel > 0 ? p.ContactRate / _fs : 0;
    }

    /// <summary>空電のバーストを 1 回起こす(偶発イベント)。</summary>
    public void TriggerStatic(double db) => AddStatic(Db.ToAmplitude(db));

    /// <summary>接点ノイズの群れを起こす(偶発イベント)。</summary>
    public void TriggerContact(double seconds, double db)
    {
        _burstRemaining = seconds * _fs;
        _burstLevel = Db.ToAmplitude(db);
    }

    public void Step()
    {
        I = Q = 0;
        if (_ignition > 0 && --_ignitionCountdown <= 0)
        {
            // 平均周期を保つため、揺らぎは前の点からの間隔に掛ける。
            _ignitionCountdown += _ignitionPeriod * _rng.Range(0.95, 1.05);
            if (_ignitionCountdown <= 0)
                _ignitionCountdown = _ignitionPeriod;
            AddImpulse(_ignition * Db.ToAmplitude(3 * _rng.NextGaussian()));
        }
        if (_powerLine > 0)
            StepPowerLine();
        if (_staticRate > 0 || _staticActive)
            StepStatic();
        if (_contactRate > 0 || _burstRemaining > 0)
            StepContact();
    }

    private void AddImpulse(double amplitude)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * _rng.NextDouble());
        I += amplitude * cos;
        Q += amplitude * sin;
    }

    private void StepPowerLine()
    {
        if (--_mainsPosition <= 0)
        {
            _mainsPosition += _mainsPeriod;
            if (_mainsPosition <= 0)
                _mainsPosition = _mainsPeriod;
            _arcStart = _mainsPosition;
            _arcEnd = _arcStart - _rng.Range(0.001, 0.003) * _fs;
            _arcCountdown = _rng.NextExponential() * _fs / 5000;
        }
        if (_mainsPosition > _arcEnd && --_arcCountdown <= 0)
        {
            _arcCountdown = _rng.NextExponential() * _fs / 5000;
            AddImpulse(_powerLine * _rng.Range(0.5, 1.5));
        }
    }

    private void AddStatic(double peak)
    {
        int slot = 0;
        for (int i = 1; i < StaticSlots; i++)
            if (_staticEnvelope[i] < _staticEnvelope[slot])
                slot = i;
        _staticEnvelope[slot] = peak;
        _staticDecay[slot] = Math.Exp(-1 / (_rng.Range(0.03, 0.3) * _fs));
        _staticActive = true;
    }

    private void StepStatic()
    {
        _staticCountdown -= _staticRate;
        if (_staticCountdown <= 0)
        {
            _staticCountdown = _rng.NextExponential();
            // ピークはパレート分布(α = 1.5)。極端な値は +20 dB で止める。
            AddStatic(_staticLevel * 0.5 * Math.Min(10, Math.Pow(1 - _rng.NextDouble(), -1 / 1.5)));
        }

        double envelope = 0;
        for (int i = 0; i < StaticSlots; i++)
        {
            double e = _staticEnvelope[i];
            if (e == 0)
                continue;
            envelope += e;
            e *= _staticDecay[i];
            _staticEnvelope[i] = e < 0.01 ? 0 : e;
        }
        _staticActive = envelope > 0;
        if (_staticActive)
        {
            var (a, b) = _rng.NextGaussianPair();
            // 空電は一様でなく「バリバリ」と割れるので、振幅にも粗い揺らぎを付ける。
            double crackle = envelope * Math.Sqrt(0.5) * (_rng.NextDouble() < 0.15 ? 2.2 : 0.5);
            I += a * crackle;
            Q += b * crackle;
        }
    }

    private void StepContact()
    {
        _contactCountdown -= _contactRate;
        if (_contactCountdown <= 0)
        {
            _contactCountdown = _rng.NextExponential();
            if (_rng.NextDouble() < 0.5)
                AddImpulse(_contactLevel);
            else
            {
                _burstRemaining = _rng.Range(0.02, 0.2) * _fs;
                _burstLevel = _contactLevel;
            }
        }
        if (_burstRemaining > 0)
        {
            _burstRemaining--;
            if (--_burstCountdown <= 0)
            {
                _burstCountdown = _rng.NextExponential() * _fs / 800;
                AddImpulse(_burstLevel * _rng.Range(0.3, 1.2));
            }
        }
    }
}

/// <summary>
/// 混信波の動作条件。音声スレッドで作っても確保が起きないよう、<see cref="InterfererParameters"/> とは別の構造体にする。
/// </summary>
internal readonly record struct InterfererSettings(
    InterfererKind Kind, double DesiredToUndesiredDb, double OffsetHz, bool IndependentFading = false,
    bool Intermittent = false, double MeanOnSeconds = 0, double MeanOffSeconds = 0,
    double SweepRangeHz = 0, double SweepRateHz = 0, bool SuppressedCarrier = false,
    double DirectToScattered = 0)
{
    public static InterfererSettings From(InterfererParameters p) => new(
        p.Kind, p.DesiredToUndesiredDb, p.OffsetHz, p.IndependentFading,
        p.Intermittent, p.MeanOnSeconds, p.MeanOffSeconds, p.SweepRangeHz, p.SweepRateHz);
}

/// <summary>混信波 1 つ(仕様 5.6 節)。</summary>
internal sealed class Interferer
{
    /// <summary>片側の側波帯の実効値を 1 にする利得。声の実効値はおよそ 0.22。</summary>
    private const double SidebandGain = 6.4;

    private readonly double _fs;
    private readonly Rng _rng;
    private readonly PseudoVoice _voice;
    private readonly PhraseSource _source;
    private readonly PhraseVoice _phrase;
    private readonly RayleighProcess _rayleigh;
    private InterfererSettings _p;
    private InterpolatedGain _fade;
    private Smoothed _level, _offset;
    private double _phase, _sweepPhase, _deviation, _doppler, _toggleCountdown, _envelope;
    private bool _on, _triggered, _usesPhrases, _repeats, _keyed;
    private double _triggerRemaining, _gapRemaining;
    private double _testPhase;

    public double I, Q;

    /// <summary>テスト用。疑似音声の代わりに使う正弦波の周波数。</summary>
    internal double? TestToneHz { get; set; }

    public Interferer(double fs, Rng rng, PhraseSource source)
    {
        _fs = fs;
        _rng = rng;
        _voice = new PseudoVoice(fs, rng);
        _source = source;
        _phrase = new PhraseVoice(fs, source.Rng);
        _rayleigh = new RayleighProcess(rng);
        _level = new Smoothed(fs, 0);
        _offset = new Smoothed(fs, 0);
        _fade.Snap(1, 0);
    }

    public bool Active { get; private set; }

    public double OffsetHz => _p.OffsetHz;

    internal double FadePower => _fade.I * _fade.I + _fade.Q * _fade.Q;

    public void Apply(InterfererSettings p, bool enabled, ModeSpec spec, double dopplerHz, bool snap)
    {
        bool wasActive = Active;
        Active = enabled && p.Kind != InterfererKind.None;
        _p = p;
        if (!Active || !IsVoice)
        {
            _phrase.Stop();
            _gapRemaining = 0;
        }
        if (!_triggered)
            ChooseVoice();
        _deviation = spec.DeviationHz;
        _doppler = Math.Max(0.5, dopplerHz);
        _level.SetTarget(Db.ToAmplitude(-p.DesiredToUndesiredDb) * spec.ReferenceLevel);
        _offset.SetTarget(p.OffsetHz);
        if (snap || !wasActive)
        {
            _level.Snap();
            _offset.Snap();
        }
    }

    /// <summary>
    /// 短時間だけ発生させる(偶発イベント、同時送信)。他局の声は、フレーズを 1 つ最後まで流して止まる。
    /// それ以外は <paramref name="seconds"/> で止まる。無限大なら <see cref="Release"/> まで続け、フレーズは繰り返す。
    /// </summary>
    public void Trigger(InterfererSettings p, ModeSpec spec, double dopplerHz, double seconds)
    {
        _triggered = true;
        _triggerRemaining = seconds * _fs;
        if (!Active && p.IndependentFading)
        {
            var (i, q) = Fade(p, 0);
            _fade.Snap(i, q);
        }
        Apply(p, true, spec, dopplerHz, snap: !Active);
        _phrase.Stop();
        _gapRemaining = 0;
        ChooseVoice();
        _repeats = double.IsPositiveInfinity(seconds);
        if (_usesPhrases)
        {
            _triggerRemaining = double.PositiveInfinity;
            _phrase.Start(_source.Draw());
        }
    }

    public void Release() => _triggerRemaining = 0;

    /// <summary>独立フェージングの利得。DirectToScattered が 0 ならレイリー、大きいほど揺れが浅い。</summary>
    private (double I, double Q) Fade(InterfererSettings p, double dt)
    {
        var (i, q) = _rayleigh.Step(_doppler, dt);
        double scattered = Math.Sqrt(1 / (1 + p.DirectToScattered));
        return (Math.Sqrt(p.DirectToScattered) * scattered + i * scattered, q * scattered);
    }

    private bool IsVoice => _p.Kind is InterfererKind.VoiceFm or InterfererKind.VoiceAm;

    /// <summary>フレーズと疑似音声のどちらを使うかを決める。フレーズの途中では変えない。</summary>
    private void ChooseVoice()
    {
        if (!_phrase.Playing)
            _usesPhrases = IsVoice && _source.Available;
    }

    public void StepControl(int interval)
    {
        if (!_triggered)
            ChooseVoice();
        if (_p.IndependentFading)
        {
            var (i, q) = Fade(_p, interval / _fs);
            _fade.SetTarget(i, q, interval);
        }
        else
        {
            _fade.SetTarget(1, 0, interval);
        }
    }

    /// <param name="amplitude">目的の信号の振幅 a。</param>
    public void Step(double amplitude)
    {
        if (_triggered)
        {
            _on = --_triggerRemaining > 0;
            if (!_on && _envelope == 0)
            {
                Active = false;
                _phrase.Stop();
            }
        }
        else if (_p.Intermittent)
        {
            // 話の途中では切らず、フレーズが終わるまで待つ。
            if (--_toggleCountdown <= 0 && !(_on && _phrase.Playing))
            {
                _on = !_on;
                _toggleCountdown = _rng.NextExponential() * (_on ? _p.MeanOnSeconds : _p.MeanOffSeconds) * _fs;
            }
        }
        else
        {
            _on = true;
        }
        _keyed = _usesPhrases ? StepPhrases() : _on;
        _envelope = Math.Clamp(_envelope + (_keyed ? 500.0 : -500.0) / _fs, 0, 1);
        _fade.Next();
        double level = _level.Next() * amplitude * _envelope;
        double offset = _offset.Next();
        if (_envelope == 0)
        {
            I = Q = 0;
            return;
        }

        switch (_p.Kind)
        {
            case InterfererKind.VoiceFm:
                offset += _deviation * NextAudio(emphasis: true);
                break;
            case InterfererKind.VoiceAm when _p.SuppressedCarrier:
                // 搬送波のない両側波帯。受信機が片側だけを通すので、SSB の局と同じに聞こえる。
                level *= SidebandGain * NextAudio(emphasis: false);
                break;
            case InterfererKind.VoiceAm:
                level *= 1 + 0.9 * NextAudio(emphasis: false);
                break;
            case InterfererKind.SweepingCarrier:
                _sweepPhase += _p.SweepRateHz / _fs;
                if (_sweepPhase >= 1)
                    _sweepPhase -= 1;
                offset += _p.SweepRangeHz * Math.Sin(2 * Math.PI * _sweepPhase);
                break;
        }
        _phase += 2 * Math.PI * offset / _fs;
        if (_phase > Math.PI) _phase -= 2 * Math.PI;
        else if (_phase < -Math.PI) _phase += 2 * Math.PI;
        var (sin, cos) = Math.SinCos(_phase);
        I = level * (cos * _fade.I - sin * _fade.Q);
        Q = level * (cos * _fade.Q + sin * _fade.I);
    }

    /// <summary>フレーズと、その後の間を進める。電波を出している間は true。</summary>
    private bool StepPhrases()
    {
        if (!_on)
        {
            _gapRemaining = 0;
            return false;
        }
        if (_phrase.Playing)
            return true;
        if (_gapRemaining > 0)
        {
            if (--_gapRemaining <= 0)
                _phrase.Start(_source.Draw());
            return false;
        }
        if (_triggered && !_repeats)
        {
            _triggerRemaining = 0;
            return false;
        }
        if (!_keyed)
        {
            _phrase.Start(_source.Draw());
            return _phrase.Playing;
        }
        // 1 つ流し終えた。相手の局は送信を止め、少し間を置く。
        _gapRemaining = (_triggered ? _source.Rng.Range(0.3, 0.8) : _source.Rng.Range(1, 6)) * _fs;
        return false;
    }

    private double NextAudio(bool emphasis)
    {
        if (_usesPhrases)
            return _phrase.Next(emphasis);
        if (TestToneHz is not { } hz)
            return Math.Clamp(_voice.Next() * 1.5, -1, 1);
        _testPhase += 2 * Math.PI * hz / _fs;
        if (_testPhase > Math.PI)
            _testPhase -= 2 * Math.PI;
        return 0.6 * Math.Sin(_testPhase);
    }
}
